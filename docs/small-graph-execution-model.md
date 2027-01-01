# Small-graph: outcome-driven execution contract

**Status:** Contract for Milestone 3, settled December 25, 2026. Implemented in Milestone 3, except `goto`, `needs`, operator `next`/`fail` on a stopped Run, and listing stopped Runs in `loops list`; [cli.md](cli.md) describes current behavior. [LADR-001](%20LADRs/LADR-001-outcome-driven-execution.md) records why this direction was chosen, and the [roadmap](roadmap.md) records the order of work.

## 1. Objective

Get the most expressiveness from the fewest concepts, the least YAML, the smallest kernel, and the least operator attention. The happy path reads like a checklist. Exceptional behavior sits beside the Step that owns it.

The kernel owns execution: position, call frames, attempts, pinned definitions, and the Journal. It knows nothing about the domain work. Code, tests, Git, and approval belong to Actions.

## 2. Concepts

| Concept | Meaning |
| --- | --- |
| Action | A definition of executable work, its inputs, and its possible outcomes. |
| Step | One use of an Action in a Sequence, with optional settings and handlers. |
| Sequence | A named, ordered list of Steps. The only target of `call` and `goto`. |
| Flow | A file of Sequences and optional handlers. Execution starts at `main`. |
| Outcome | A named fact reported by an Action, which its definition maps to a `result` and a `state`. |
| Handler | What to do when a Step reports a particular outcome. |
| Run | One durable execution of a Flow, with pinned definitions, a position, and call frames. |
| Open Loop | A Run that has halted or paused and is waiting for the operator. Not a separate record. |

## 3. Factory layout and paths

Every path in a definition is relative to the **factory root**, the folder containing `factory.yaml`.

```text
factory.yaml            # factory-wide handlers; marks the root
flows/code-change.yaml
flows/recovery.yaml
actions/CheckTests.yaml
prompts/repair-tests.md
scripts/check-tests.sh
```

- The kernel walks up from the Flow file to the nearest `factory.yaml`.
- `repair` names a Sequence in the same file. `flows/recovery.yaml#repair` names one in another file.
- A Step named `CheckTests` uses `actions/CheckTests.yaml`.
- File boundaries only organize definitions. A call into another file doesn't create another Run.

## 4. Flows, Steps, and handlers

```yaml
sequences:
  main:
    - WriteTests
    - CheckTests:
        with:
          min-line-rate: 0.85
        retries: 2
        on:
          tests-failed:
            call: repair
            then: retry
    - Commit

  repair:
    - PassTests

on:
  suspected-test-defect:
    call: flows/recovery.yaml#diagnose
    then: retry
```

A Step has three optional settings: `with` (section 6), `retries`, and `on`. A Sequence may also contain a bare `- call: <sequence>` or `- goto: <sequence>`.

### Handlers

A handler contains either:

- `then`, optionally preceded by `call`; or
- `goto` alone.

| `then` | Meaning |
| --- | --- |
| `retry` | Start another attempt of the Step. |
| `resume` | Continue the paused attempt. |
| `next` | Accept the outcome and advance. |
| `fail` | End the whole Run as failed, wherever this Step is. |

The kernel looks for a matching handler on the Step, then in the file containing the Step, then in `factory.yaml`. Steps in a called Sequence use their own file's handlers, not the caller's.

A handler can only do what the outcome's `state` allows (section 5). Retries of `failed` attempts are never automatic.

### Calls and jumps

- `call` pushes a frame and returns when the called Sequence completes. A call returns only on success, so a caller can't catch a failure.
- `goto` replaces the current Sequence and keeps the caller's return point. It only moves forward and doesn't affect retry counts.
- To redo earlier work, `call` a Sequence that does it, then `retry`.
- A Sequence never falls through into another. When `main` completes, the Run completes.

### Retries

- `retries` is set on the Step and defaults to 1. Handlers and Sequences have no limits of their own.
- Each `call` starts its Steps with fresh counts.
- An automatic `retry` consumes one. So does an automatic `resume` after `result: fail`. Other automatic resumes, such as after questions, are unlimited.
- The kernel checks the count before running a handler. When none remain, it skips the handler's `call` and treats the outcome as unhandled.
- The operator's own choices are never limited.

## 5. Outcomes

`result` and `state` answer different questions.

- `result: success | fail | undetermined` is what is known about the work.
- `state: complete | paused | failed` describes the attempt. `failed` means execution broke: a crash, timeout, failed launch, lost process, or an invalid report.

| `state` | If unhandled | Operator's choices |
| --- | --- | --- |
| `complete` | advances on `success`, otherwise the Run halts | `retry`, `next`, `fail` |
| `paused` | the Run pauses | `resume`, `retry`, `fail` |
| `failed` | the Run halts | `retry`, `fail` |

A halted Run has nothing to resume, and a paused Run does. Both are alive at that Step with every call frame kept. `loops list` shows them. The operator's choice settles the loop, with an optional reason saved in the Journal.

An Action may declare `failed` outcomes with `fail` or `undetermined`. If an Action never reported, the kernel records `failed` and `undetermined`. `failed` with `success` is invalid.

`goto` accepts an outcome and moves on, so it's allowed only where `next` is.

### Exit codes

The first matching row applies.

| Condition | Exit code |
| --- | --- |
| The Run completed | 0 |
| The Run was ended by `fail` | 1 |
| The last attempt has `state: failed` | 2 |
| The last result was `fail`, or the attempt completed without `success` | 1 |
| The Run is paused with `undetermined` | 0 |

Usage errors keep the CLI's existing exit code 3.

## 6. Actions

```yaml
# actions/CheckTests.yaml
script: scripts/check-tests.sh
timeout: 15m
parameters:
  test-command:          # no default, so required
  min-line-rate: 0.80
outcomes:
  passed:
    exit-code: 0
    result: success
    state: complete
  tests-failed:
    exit-code: 1
    result: fail
    state: complete
  coverage-low:
    exit-code: 2
    result: fail
    state: complete
```

```yaml
# actions/DiagnoseTestFailure.yaml
prompt: prompts/diagnose-test-failure.md
may-change: []
outcomes:
  test-defect:
    description: A test changed by this Run is defective.
    result: success
    state: complete
    artifacts: [red-check]
  implementation-defect:
    description: The tests are right and the implementation is wrong.
    result: success
    state: complete
  baseline-test-defect:
    description: The defective test existed before this Run.
    result: fail
    state: complete
  inconclusive:
    description: The defect can't be attributed.
    result: undetermined
    state: complete
  questions-raised:
    description: The Intent doesn't settle which side is right.
    result: undetermined
    state: paused
```

An Action has exactly one implementation:

| Field | Runs |
| --- | --- |
| `script` | A file in the factory, pinned with the Run. |
| `command` | A command line. It isn't a path, so there is nothing to pin. |
| `prompt` | An agent, using a prompt file in the factory. |

All of them run in the Run's current folder. `timeout` defaults to 30 minutes.

### Reporting

Every Action ends with one report:

```json
{ "outcome": "test-defect",
  "summary": "SlugTests asserts the wrong separator",
  "artifacts": { "red-check": "red-check.json" } }
```

The Action names the outcome. Its definition supplies `result` and `state`, so an agent can't claim an undeclared combination. A malformed report or undeclared outcome makes the attempt `failed`.

- **Agents** return the report as structured output. The kernel builds the schema from the declared outcomes and their descriptions.
- **Scripts and commands** write the report to a path the kernel provides. With `exit-code`, the kernel writes it for them, and an undeclared exit code makes the attempt `failed`.

### Inputs

Every Action receives the Run ID, the Intent, the current folder, the folder the Run started in, and the Run's past reports. Inside a handler, it also receives the outcome being handled. After that, each kind of input has one route:

| Input | Route |
| --- | --- |
| Fixed by the Flow author | A parameter, set by `with` |
| In a fixed place in the Intent | The Action reads the Intent |
| Needs interpretation, or produced during the Run | An artifact, through `needs` |

Parameters are numbers, booleans, or text of any length, with no expressions or templating. Scripts and commands get them as environment variables, and agents get them in the prompt. The kernel never extracts values from the Intent.

Scripts and commands start in the current folder and receive these environment variables:

| Variable | Value |
| --- | --- |
| `SMALL_GRAPH_REPORT` | Path to write the report to |
| `SMALL_GRAPH_RUN_ID` | The Run ID |
| `SMALL_GRAPH_INTENT` | Path to the Intent |
| `SMALL_GRAPH_START_FOLDER` | The folder the Run started in |
| `SMALL_GRAPH_WITH_<NAME>` | A parameter, with its name in upper case and `-` replaced by `_`. `min-line-rate` becomes `SMALL_GRAPH_WITH_MIN_LINE_RATE`. |

### Artifacts

- An outcome's `artifacts` are its outputs. Each one listed is required. If a file is missing or wasn't written by this attempt, the attempt is `failed`.
- Every paused outcome of an agentic Action also requires `handoff`, without listing it. It covers what was done and what is needed to resolve the pause.
- `needs`, on the Action, lists artifacts it takes as input. Each name finds the most recent artifact with that name in the Run. If there is none, the attempt is `failed` before work starts.
- Artifacts can't change once reported. The kernel stores them with the attempt and doesn't interpret them.
- Work product, such as code, stays in the workspace and isn't an artifact.

### Changing folder

A Run starts in the folder given as its workspace. An Action can move the Run to another folder by naming it in the report:

```json
{ "outcome": "moved",
  "summary": "Later Steps work in an isolated copy",
  "folder": "/path/to/copy" }
```

- The Action's definition must declare `changes-folder: true`. Otherwise, reporting a `folder` makes the attempt `failed`, as does naming one that doesn't exist.
- The folder applies to the whole Run, including after a call returns, until another report changes it.
- The kernel only knows which folder to run in. Why the Run moved, and how the folder was made, belong to the Action.

### File limits

- `may-change` lists the workspace paths an Action may change. Omitting it means no limit, and `[]` means read-only.
- The kernel compares the workspace before and after each attempt. Changes outside the limit make the attempt `failed`. Files the workspace ignores don't count.
- Out-of-bounds changes stay for inspection, and a retry fails until they are undone.
- This detects changes inside the workspace afterwards. It isn't a sandbox.

## 7. Resume and retry

| | Parameters | Artifacts | Also receives |
| --- | --- | --- | --- |
| `resume` | Same | Same versions of `needs` | Its own earlier artifacts, and whatever was reported during the pause |
| `retry` | Same | `needs` is looked up again | Notice of the previous attempt |

`resume` continues the same attempt. It relies on the handoff and artifacts, not on a live process or agent session.

A retry doesn't undo partial work. After a `failed` attempt, the Action must check whether outside effects, such as a push, already happened.

Nothing wakes a paused Run by itself. The operator resumes it.

## 8. Durability

**Pinning.** At Run start, the kernel copies the Flow and everything it can reach: `factory.yaml`, called Flow files, Action definitions, prompts, and scripts. It also records the selected harness and the factory version. The Run uses only those copies.

**Inputs.** Before work starts or resumes, the kernel saves the resolved parameters, the exact version of each artifact in `needs`, and, for agents, the final prompt. The Journal points to this record.

**Position.** One authoritative record holds the Run's continuation, and the kernel updates it atomically. It includes the current folder. Each frame holds its position, the current attempt number, and the retries used.

**Process loss.** If the process is lost between Steps, restart carries on. If it is lost during a Step, restart records that attempt as `failed` and the Run halts. A crashed agent is retried, not resumed.

**Ownership.** Only one process may advance a Run at a time. Actions can't write the Run's authoritative state.

## 9. Rejected at load

- Missing files, unknown Sequences, and paths outside the factory root
- Any `goto` loop, and any Sequence that calls itself, directly or through others. Both checks include handlers, wherever they are inherited from
- Handlers on a Step for outcomes its Action doesn't declare
- `then` or `goto` that the outcome's `state` doesn't allow, or an automatic `retry` of a `failed` outcome
- `failed` with `success`
- Unknown parameters, and required parameters with no value
- An Action with no implementation, or more than one

`on` is always read as text, never as a YAML 1.1 boolean.

## 10. Approval after recovery

`ApproveIfRecovered` is an ordinary Action that reads the Run's past outcomes. The kernel has no special support for it.

| Outcome | `result` / `state` | When |
| --- | --- | --- |
| `not-needed` | `success` / `complete` | Nothing in the Run went wrong |
| `approval-required` | `undetermined` / `paused` | An earlier outcome was `fail`, or completed without `success`, even if later repaired or accepted |
| `approved` | `success` / `complete` | Resumed with a recorded decision that still applies |

Questions don't trigger approval. The Action records evidence identifying what is up for approval. If that no longer holds on resume, it reports `approval-required` again with fresh evidence. Resuming without a decision asks again. Declining is `fail`.

## 11. Check: `code-change-v4`'s scenarios

v4 supplies scenarios to express, not semantics or numbers to preserve. No Milestone 3 work is installed until all of it is ready.

```yaml
# flows/code-change.yaml
sequences:
  main:
    - MoveToWorktree
    - WriteTests
    - BuildTests:
        on:
          build-failed:
            call: rewrite-tests
            then: retry
    - Commit
    - PassTests
    - CheckTests:
        with:
          test-command: dotnet test
    - Verify:
        on:
          test-defect:
            call: fix-and-check
            then: retry
          implementation-defect:
            call: reimplement
            then: retry
    - Commit
    - ApproveIfRecovered
    - MergeToMain
    - Push
    - CleanUpWorktree

  rewrite-tests:
    - WriteTests

  # Whose defect is it? Returns once any defective test is repaired.
  diagnose:
    - DiagnoseTestFailure:
        on:
          test-defect:
            call: repair-tests
            then: next

  repair-tests:
    - RepairTests
    - CheckRed

  fix:
    - call: diagnose
    - PassTests

  fix-and-check:
    - call: fix
    - CheckTests:
        with:
          test-command: dotnet test

  reimplement:
    - PassTests
    - CheckTests:
        with:
          test-command: dotnet test

on:
  suspected-test-defect:     # from PassTests
    call: diagnose
    then: retry
  tests-failed:              # from CheckTests
    call: fix
    then: retry
```

| v4 scenario | In this contract |
| --- | --- |
| Happy path | `main` advances. `ApproveIfRecovered` reports `not-needed`. |
| Tests don't compile | `BuildTests` calls `rewrite-tests`, then retries. A second failure halts. |
| Implementer suspects a test | `diagnose` repairs the test and proves it RED, then `PassTests` retries. |
| Tests fail after implementation | `fix` diagnoses, repairs any bad test, and reimplements. `CheckTests` retries. |
| Verifier finds a test defect | `fix-and-check`, then `Verify` retries. |
| Verifier finds an implementation defect | `reimplement`, then `Verify` retries. |
| Baseline test defect, or inconclusive diagnosis | Unhandled, so the Run halts inside `diagnose` with its frames kept. |
| Repaired test is RED for the wrong reason | `CheckRed` reports `fail`, and the Run halts there. |
| Diagnosis changes a file | The attempt is `failed`, and the Run halts. |
| Agent raises questions | The Run pauses. On resume, the same attempt continues. |
| Coverage is too low | `coverage-low` is unhandled, so the Run halts. |
| Recovered work reaches publication | `approval-required` pauses the Run. `resume` with a decision continues it. |

Send-back becomes a call that redoes the earlier work, so no backward jump is needed. `MoveToWorktree` and `MergeToMain` declare `changes-folder: true`. Git stays inside those Actions.

Two differences from v4 are deliberate:

- A halted Run stays alive for the operator, where v4 ended it with a separate Open Loop.
- `may-change: [tests/]` lets test repair change any test, where v4 allowed only tests the Run had already touched. Approval still covers the result.

**Recovery is bounded, but more loosely than in v4.** Fresh counts for each call mean limits multiply through nested calls, where v4 had one limit per path for the whole Run. With the default of one retry, the worst case for this Flow is 26 agentic attempts, not counting question rounds. Set `retries: 0` on a Step inside a recovery Sequence to tighten it.

## 12. Cutover

1. Cutover happens once, when all of Milestone 3 is ready.
2. Before installing, use the old version to finish or abandon waiting Runs and close Open Loops, on every machine that has them. Tag the last old commit.
3. Old Run records stay untouched as history. Nothing is migrated.
4. New Run records carry a format version. The new version refuses to continue an old Run and names the tag to use.

## 13. Not included

Parallel Steps, timed wake-ups, backoff, and automatic retry of execution failures are not part of this contract. The last could become an opt-in Step setting for deterministic Actions.
