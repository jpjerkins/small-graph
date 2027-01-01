# small-graph CLI

The factory runtime loads a Flow with `sequences`, runs its Steps one at a time, and keeps a durable Run (record, Journal, evidence). Vocabulary follows [ubiquitous-language.md](ubiquitous-language.md); scope follows [roadmap.md](roadmap.md); the design contract is [small-graph-execution-model.md](small-graph-execution-model.md).

## Commands

```
small-graph run --flow <flow.yaml> --intent <intent.md> --workspace <dir> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]
small-graph resume <run-id> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]
small-graph retry <run-id> [--runs-dir <dir>] [--reason <text>]
small-graph propose <run-id> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]
small-graph capacity-check [--dir <dir>]
small-graph --help
```

`--runs-dir` is where Run directories live, by default `.small-graph/runs` under the current directory. Progress goes to stdout; errors go to stderr.

### Agent options

| Option | Meaning |
| --- | --- |
| `--agent` | `claude` (default), `codex` or `opencode`. |
| `--harness` | Executable to launch. Default: the agent's name, resolved on `PATH`. |
| `--model` | Model passed to the agent. `run` and `propose` pass it to `claude`, `codex` or `opencode`. |

`run` records these options with the Run. `resume` accepts the syntax but refuses them for a durable Run (exit 3), and `retry` does not accept them.

### Exit codes

For `run`, `resume` and `retry`:

| Code | Meaning |
| --- | --- |
| 0 | The Run completed, or it paused with an outcome whose result is not `fail`. Check the Run status. |
| 1 | The Run halted or paused on a negative outcome, or the command was refused (for example, an unanswered question or a Run in the wrong status). |
| 2 | Runner failure: the Run halted on an attempt in state `failed`. |
| 3 | Invalid usage, Flow or inputs, unknown or legacy Run. |
| 130 | Interrupted (Ctrl+C or SIGTERM) between Steps. An interrupt during a Step fails that attempt and halts the Run (exit 2). |

`capacity-check` has its own codes (below). `propose` has its own codes (below).

## run

`run` requires a Flow file with a top-level `sequences` key. Any other file is refused with exit 3 before a Run is created.

| Option | Required | Meaning |
| --- | --- | --- |
| `--flow` | yes | Flow definition (YAML). |
| `--intent` | yes | The Intent artifact (Markdown). Copied into the Run; Actions get the path to the copy. |
| `--workspace` | yes | The folder the Run starts in. |

```
Run 20270101T143000Z-1a2b started → /work/.small-graph/runs/20270101T143000Z-1a2b
[1/4] WriteTestsV1: pass
...
Run 20270101T143000Z-1a2b completed
```

## Flows with `sequences` (durable Runs)

- The factory root is the nearest folder at or above the Flow file that contains `factory.yaml`. Step `X` uses `actions/X.yaml`; `script` paths are relative to the root.
- A Flow file holds `sequences` (execution starts at `main`) and optionally `on`. A Step is an Action name, optionally with `with`, `on` and `retries`; `- call: <sequence>` calls a Sequence of the same file, or `file.yaml#sequence` (relative to the factory root), and returns.
- A handler is `<outcome>: { call: <sequence>, then: next|fail|retry }` (`call` is optional). The first match wins: the Step's `on`, then its own file's, then `factory.yaml`'s. `then` applies after the call returns. A `failed` outcome only allows `fail`.
- `retries` (default 1) bounds a Step's automatic retries, afresh in each call. With none left the handler is skipped, call included, and the outcome counts as unhandled.
- Unknown call targets, targets outside the root, recursive calls and Step handlers for undeclared outcomes are refused at load.
- An Action has a `script`, a `command` or a `prompt` (a file relative to the root; its outcomes take no `exit-code`), at least one outcome (`result`, `state`, optional `description` and `exit-code`), and optionally `timeout` (`30s`, `5m`, `1h`; default `30m`) and `parameters`.
- A `with` value may be `{ from: <field> }`: it takes that field from the latest earlier report that has it. An outcome declares the extra fields it reports as `outputs`.
- An outcome may list `artifacts` (files a pause must hand over) and `guidance` (text printed when the Run halts or pauses on it).
- `may-change` lists the workspace files and folders (ending `/`) an Action may change; anything else fails the attempt and is left on disk.
- Every Action gets the earlier reports as a JSON array, each with its outcome's `result` and `state`: in the prompt, or in the file named by `SMALL_GRAPH_PAST_REPORTS`.
- A script or command also gets `SMALL_GRAPH_REPORT`, `SMALL_GRAPH_RUN_ID`, `SMALL_GRAPH_INTENT`, `SMALL_GRAPH_START_FOLDER`, `SMALL_GRAPH_CURRENT_FOLDER` and one `SMALL_GRAPH_WITH_<NAME>` per parameter. If its outcomes declare `exit-code`, the exit status picks the outcome; otherwise it writes `{ "outcome", "summary" }` to `SMALL_GRAPH_REPORT` and that report decides.
- A script or command with `changes-folder: true` may report `"folder": "<existing directory>"`; later Steps run there, while `SMALL_GRAPH_START_FOLDER` stays the workspace.
- `actions/ApproveIfRecovered.yaml` asks `approve` or `decline` if any earlier outcome was not a success (needs `jq` and `git`).
- `success` with `complete` advances when unhandled. A `paused` outcome pauses the Run. Anything else unhandled, or handled with `then: fail`, halts the Run.

Current limits, rejected at load as "not supported yet": `goto` and `needs`.

For example, `code-change-v1`:

```yaml
sequences:
  main:
    - WriteTestsV1
    - PassTestsV1
    - CheckTests
    - VerifyV1
```

## Run directory

```
<runs-dir>/<run-id>/          run-id = UTC yyyyMMddTHHmmssZ-<4 hex>
  run.yaml                    Run record (`format: 2`, atomically rewritten)
  journal.jsonl               append-only Journal
  intent.md                   copy of the Intent at start
  intent.sha256               SHA-256 of that copy
  start.json                  file hashes that changes.md compares against
  definitions/                pinned factory.yaml, Flow files, Actions, prompts and scripts
  jobs/[call-<n>-]<step>-<Action>/attempt-<n>/
    inputs.json, past-reports.json, report.json (a valid report, if any)
    prompt Actions:           changes.md, prompt.md, harness-output.json, stderr.txt
    script/command Actions:   output.txt, reported.json (what the Action wrote)
    pause-<n>/, resume-<n>/   pause artifacts and continuations
```

### Run context

Besides the Run ID, the Intent copy, the folders, the parameters and the earlier reports, a prompt is given:

| Line | Value |
| --- | --- |
| `Changes since Run start` | Path of this attempt's `changes.md`: files added, modified and deleted in the current folder since the Run started (committed or not), or since the Run last moved folder. |
| `Earlier Jobs' evidence` | Path of the Run's `jobs` folder. |
| `Triggering Job's evidence` | Only in a Sequence called by a handler: the Action, its outcome and the folder holding its report. With nested calls, the nearest handled outcome. |
| skill path | Only for an Action with a paused outcome: `$SMALL_GRAPH_HOME/skills/ask-questions/SKILL.md`. If it is missing, the attempt is `failed` and the agent is not called. |

### Intent protection

The Run records the SHA-256 of its copy of the Intent. If after any attempt or continuation that copy is changed or missing, the attempt is `failed` with `Intent modified during Run` and the Run halts (exit 2). `resume` and `retry` make the same check first and, on a mismatch, exit 1 without changing the Run: restore the copy, or start a new Run. The original can change or be deleted without affecting the Run. Runs recorded before this existed skip the check, and have no `changes.md` unless they move folder.

### Run record (`run.yaml`)

`run.yaml` is where the Run continues from. It holds `format: 2`, the Run `id`, `flow`, `workspace`, `currentFolder` (after a folder change), `status` (`running`, `paused`, `halted` or `completed`), the factory version, the agent options, the call frames (Sequence, Step, attempt, retries, pause) and the list of reports so far.

### Journal (`journal.jsonl`)

One JSON object per line, flushed after each. Every line has `at` (ISO-8601 UTC) and `event`.

| Event | Records |
| --- | --- |
| `run.started` | the Run, Flow and workspace |
| `attempt.started` / `attempt.resumed` | Step, Action, attempt and the saved inputs, handoff or answers |
| `attempt.ended` | `outcome`, `result`, `state`, `summary` |
| `attempt.paused` | `outcome` and the pause artifacts |
| `handler.called` / `handler.applied` | the outcome handled, the called Sequence and `then` |
| `run.paused` / `run.halted` / `run.completed` | where and why |
| `run.resumed` / `resume.refused` / `run.retried` | operator actions |

## resume

```
small-graph resume <run-id> [--runs-dir <dir>]
```

Continues a Run that is `paused`, or one that lost its process. A paused Run continues the same attempt: a prompt Action is given its handoff and the answers; a script or command runs again with `SMALL_GRAPH_HANDOFF`, `SMALL_GRAPH_ANSWERS` and `SMALL_GRAPH_PAUSE_ARTIFACTS` (JSON: name to path). A handler with `call` and `then: resume` runs the Sequence first.

A Run whose process was lost between Steps carries on. If it was lost during a Step, that attempt is recorded as `failed` and the Run halts.

A pausing outcome must report `artifacts.handoff` (and `questions` if the outcome lists it).

`resume` is refused with exit 1 when a blocking question has no complete answer, another process is running the Run, or the Run is halted or completed.

A legacy Run (a `run.yaml` with no `format` field) is refused with exit 3, and the message names the git tag `pre-sequences`. See [cutover-pre-sequences.md](cutover-pre-sequences.md).

## retry

```
small-graph retry <run-id> [--runs-dir <dir>] [--reason <text>]
```

Starts a new attempt of the Step where a halted Run stopped, whatever its `retries` limit. The reason is recorded in the Journal. It uses the definitions and agent options saved with the Run, and does not undo partial work. It refuses a Run that is not halted (exit 1), and a legacy Run as `resume` does (exit 3).

## propose

```
small-graph propose <run-id> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]
```

Asks a tool-less Foreman agent who should handle a `halted` or `paused` Run, based on the Run summary, the Intent, the stopping attempt's evidence, the pause files and the outcome's `guidance`. It only reads: nothing in the Run or the workspace changes.

The output is the proposal (recipient: `Intent owner`, `Release Desk` or `operator`; what happened; question; authority; missing information; evidence), then `Next commands:`, built from the Run, not by the agent: `small-graph retry` for a halted Run; for a paused one, the answers file to edit (if it asked questions) and `small-graph resume`.

| Code | Meaning |
| --- | --- |
| 0 | A proposal was printed. |
| 1 | The Run is `running` or `completed`. |
| 2 | The harness failed or returned an invalid proposal. |
| 3 | Invalid usage, unknown or legacy Run (use the git tag `pre-sequences`). |
| 130 | Interrupted. |

## Answering questions

The questions YAML (the path is printed when the Run pauses: `jobs/<job>/attempt-<n>/pause-<n>/questions.yaml`) is canonical. To answer by hand, route each question to the Desk that can answer it, using the handoff for context (anyone answering must not act on its "Next steps" section). Then edit only that question's entry:

```yaml
- id: q1
  status: answered          # open | partial | answered
  recipient: data-desk      # who the question went to
  answer: Postgres          # nonblank when answered
  answered_by: Dana         # who supplied it; nonblank when answered
```

- `answered` needs a nonblank `answer` and `answered_by`.
- `partial` keeps the partial `answer` and counts as open.
- Other questions stay as they are. Answer replies one at a time.
- `resume` proceeds once every `blocking: true` question is `answered`. Open nonblocking questions do not block.
- If an answer changes what the Intent requires, revise the Intent and start a linked follow-up Run instead.

## capacity-check

```
small-graph capacity-check [--dir <dir>]
```

| Option | Required | Meaning |
| --- | --- | --- |
| `--dir` | no | Folder holding only `policy.md`. Default `$SMALL_GRAPH_HOME/capacity`. |

Prints exactly three lines to stdout, in the order `claude`, `codex`, `openrouter`, each `OK|HOLD <sub> <reason> margin=<m>`. If `policy.md` is missing or invalid, all three are `HOLD <sub> policy unusable: <dir>/policy.md: <why> margin=n/a`. Readings: `claude` from one short `claude -p` call (Haiku, under $0.01 each time; needs `claude` on `PATH`, logged in with a Pro/Max subscription), `codex` from `codex app-server`, `openrouter` from the OpenRouter credits API using `OPENROUTER_API_KEY`. See the README's Capacity check section for setup.

| Code | Meaning |
| --- | --- |
| 0 | All three are OK. |
| 1 | At least one is HOLD. |
| 3 | Invalid usage: unknown option, `--dir` without a value, or no `--dir` and `SMALL_GRAPH_HOME` not set (`error: …` and the usage text on stderr). |

Callers treat any non-zero exit as HOLD.

## The provider: `small-graph-dotnet`

`CheckTests`, `CheckRed` and `CheckTestInventory` are performed by a separate CLI, `small-graph-dotnet` (`Providers/DotNet/`), which `small-graph` launches from `PATH` in the current folder; `scripts/install.sh` installs it. It takes one subcommand: `check-tests`, `check-red` or `check-test-inventory`.

| Variable | Meaning |
|----------|---------|
| `SMALL_GRAPH_REPORT` | Path of the JSON report to write; evidence files go in the same folder. All subcommands. |
| `SMALL_GRAPH_WITH_COMMAND` | The `command` parameter. All subcommands. |
| `SMALL_GRAPH_WITH_COVERAGE_DIR` | `check-tests`, required. |
| `SMALL_GRAPH_WITH_MIN_LINE_RATE` | `check-tests`, required, invariant culture. |
| `SMALL_GRAPH_WITH_TEST_NAME` | `check-red`. |
| `SMALL_GRAPH_WITH_EXPECTED_FAILURE` | `check-red`. |
| `SMALL_GRAPH_WITH_BASE_COMMIT` | `check-red`, optional, default `HEAD`. |
| `SMALL_GRAPH_WITH_FROZEN` | `check-test-inventory`, optional, `true` or `false`. |

The `command` parameter does not inherit `SMALL_GRAPH_REPORT` or `SMALL_GRAPH_WITH_*`.

A finished Action writes `{ "outcome", "summary" }` to the report, plus `details` (Markdown, kept in `report.json`) when there is any.

| Subcommand | Exit 0 (`pass`) | Exit 1 (`fail`) |
|------------|-----------------|-----------------|
| `check-tests` | `passed` | `tests-failed`, `coverage-low`, `coverage-unknown` |
| `check-red` | `red-confirmed` | `red-not-confirmed`, `git-failed` |
| `check-test-inventory` | `inventory-kept` | `tests-modified`, `inventory-shrank`, `asserts-decreased`, `listing-failed`, `git-failed` |

When several inventory failures apply, the outcome is the first of `tests-modified`, `inventory-shrank`, `asserts-decreased`, and the summary names them all.

An unknown subcommand, a missing or invalid input, Git or `/bin/sh` failing to start, or a `check-red` command that produces no TRX file writes no report, explains on stderr and exits 2. With no report the attempt is `failed`; the output is in `output.txt`. Each git and test command is printed on a line starting with `$ `, followed by its output. On a timeout or cancellation `small-graph` sends SIGTERM and waits up to 10 seconds; the provider stops its command, removes its temporary worktree, writes no report and exits 2. It is then killed, with its child processes, if still running.

## CheckTests and the coverage threshold

`CheckTests` runs its `command`, then reads every `*.cobertura.xml` under `coverage-dir` and compares the line rate (invariant culture) with `min-line-rate`. With one report, that is its root `line-rate`. With several, it is the share of covered lines in their union: a line is keyed by package name, class filename and line number, and is covered when any report hit it. Assemblies that no test project loads appear in no report and so are not counted. `coverage-dir` is deleted before the command runs, so a stale report can never pass.

| Situation | Outcome |
| --- | --- |
| command exits non-zero | `tests-failed` |
| no report, an unparseable report, or no coverable lines | `coverage-unknown` |
| line rate below the minimum | `coverage-low` |
| otherwise | `passed` |

The shipped default is **0.80 line rate**: the common "good enough" bar, high enough that a test suite which skips whole behaviors is caught, and low enough not to push the agent toward coverage-padding tests. Cobertura is what `coverlet.collector` emits, so no extra tooling is needed.

## CheckRed in v4 recovery

After a test repair, `CheckRed` runs its command in a disposable worktree at the base commit with the changed tests overlaid. The v4 diagnosis reports the exact TRX `test-name` and an expected substring of that test's assertion error (`expected-failure`), and the Flow passes them with `from`.

The overlay is every file under `tests/` or in a folder whose name ends in `.Tests` that differs from the base commit, plus every uncommitted file there; a listed file that no longer exists in the workspace is deleted from the disposable worktree. The default base is the current folder's `HEAD`. A Flow can set `base-commit` to the full ID of a local commit that reproduces a specific defect.

Write VSTest TRX results to the directory in `SMALL_GRAPH_CHECK_RED_RESULTS`. The command must exit nonzero and the TRX must record the named test as failed with the expected text in its error message. A missing result, a different test's failure, or a suite summary alone fails the check. A command that finishes without producing any TRX file is not a verdict: the attempt is `failed`.

## Git Actions

Deterministic Actions with no agent, performed by `small-graph-git`. Each runs in the current folder.

### The provider: `small-graph-git`

The five Actions are performed by a separate CLI, `small-graph-git` (`Providers/Git/`), which `small-graph` launches from `PATH`; `scripts/install.sh` installs it. It takes one subcommand: `commit`, `push`, `move-to-worktree`, `merge-to-main` or `clean-up-worktree`. `merge-to-main` and `clean-up-worktree` work in the start folder, the others in the current folder.

| Variable | Meaning |
|----------|---------|
| `SMALL_GRAPH_REPORT` | Path of the JSON report to write. All subcommands. |
| `SMALL_GRAPH_INTENT` | Path of the Intent. `commit`. |
| `SMALL_GRAPH_START_FOLDER` | The workspace the Run began in. `merge-to-main`, `clean-up-worktree`. |
| `SMALL_GRAPH_RUN_ID` | Run id, also the branch name. All but `push`. |
| `SMALL_GRAPH_WITH_LABEL` | Optional. `commit` adds it to the title as ` (<label>)`; the Flow sets it with `with: { label: ... }`. |

A finished Action writes `{ "outcome", "summary" }` to the report; `move-to-worktree` adds `folder` (the worktree) and `merge-to-main` adds `folder` (the start folder). The Action definitions map `committed`, `pushed`, `moved`, `merged` and `cleaned-up` to success, and `nothing-to-commit`, `merge-conflict` and `git-failed` to `fail`. With no report the attempt is `failed`. Each git command is printed as `$ git <args>`, followed by its output.

### Current folder

A Run starts in `--workspace`. After `MoveToWorktree` passes, every later Step runs in the worktree and the prompt's Current folder line shows it, like `pushd`. After `MergeToMain` passes the Run is back in the original workspace, like `popd`.

### `Commit`

Start from a **clean** tree, because everything changed in the workspace is committed, including changes that existed before the Run.

- **Stages** every added, modified and deleted file git does not ignore, then makes one commit. Anything under `.small-graph/` or `.small-graph-coverage/` is never committed, even when `.gitignore` omits them.
- **Message:** line 1 is the text after `# Intent: ` on the Intent's title line, followed by ` (<label>)` when the Step sets `label`; then a blank line; the Intent text up to its first `## ` heading, trimmed; a blank line; `Run: <run id>`.
- **Outcomes:** `committed` or `nothing-to-commit`; `git-failed` when the workspace is not a git repository, the Intent has no title line, or add or commit fails.

### `Push`

Plain `git push` in the current workspace (no force, remote, branch or `--set-upstream`). `pushed` on exit 0, otherwise `git-failed`. A branch with no upstream just fails.

### `MoveToWorktree`

Finds the default branch: the one `refs/remotes/origin/HEAD` points to, else `main`. Creates branch `<run id>` off the local default branch, checked out at `<workspace>/.small-graph/worktrees/<run id>`, and moves the Run there. `git-failed` (nothing created) when the workspace is not a git repository or the branch or path already exists. Uncommitted changes in the original are not copied.

### `MergeToMain`

Runs `git merge --no-ff --no-edit <run id>` in the original workspace; `merged` includes "already up to date". `git-failed` without merging when the original does not have the default branch checked out (the reason names both branches). On a conflict it runs `git merge --abort` and reports `merge-conflict`. The worktree and branch are kept in every failure.

### `CleanUpWorktree`

In the original workspace runs `git worktree remove <path>` and then `git branch -d <run id>` (never `--force` or `-D`). `git-failed` when the worktree has uncommitted changes or the branch is not merged; what is left is kept. A failed or interrupted Run is never cleaned up automatically.

In the [code-change learning sequence](teaching-goal.md#code-change-learning-sequence), `code-change-v2` adds `Commit` and `Push`, and `code-change-v3` adds worktree isolation, merge, and cleanup. `code-change-v4` builds on those Steps with recovery and conditional approval.

## Agent harnesses

Prompt Actions run through one of three harnesses, in the current folder. The report schema is built from the Action's declared outcomes, and the reply must have `outcome` and `summary`. The prompt is the Action's Markdown file plus a [`## Run context`](#run-context) section.

| `--agent` | Invocation for a Step |
| --- | --- |
| `claude` | `claude -p <prompt> --output-format json --json-schema <schema> [--model <model>] --permission-mode acceptEdits --allowedTools Bash Read Edit Write Glob Grep` |
| `codex` | `codex exec --json --ephemeral --skip-git-repo-check --output-schema <file> --output-last-message <file> [--model <model>] --sandbox workspace-write -- <prompt>` |
| `opencode` | `opencode run --format json [--model <model>] --auto -- <prompt with the schema appended>` |

A harness that cannot start, times out, exits non-zero, reports an error, or returns no valid structured reply makes the attempt `failed`. `harness-output.json` and `stderr.txt` keep what it said.

## Demo

`samples/demo` is a seed workspace (a .NET 10 class library and xunit project, no behavior yet) and `samples/demo-intent.md` asks for a `Slug.From` function. This calls the real `claude`, so run it yourself:

```
WS=$(mktemp -d) && cp -R samples/demo/. "$WS"
small-graph run \
  --flow flows/code-change-v1.yaml --intent samples/demo-intent.md --workspace "$WS"
```

Runs are recorded under `.small-graph/runs` in the current directory. Note that `CheckTests` runs `dotnet test` in the workspace root, which has a single solution (`Demo.slnx`).

## Limitations

- Steps run sequentially.
- `--permission-mode acceptEdits` plus the `Bash` allow-list means the Claude agent can run **arbitrary shell commands** and edit files. Only point the factory at workspaces you are willing to let an agent modify. Nothing sandboxes Claude from the rest of the machine.
- `may-change` checks skip `.git`, `bin`, `obj`, `node_modules`, `.small-graph`, `.small-graph-coverage` and the runs dir. A link to a folder is compared as a link; changes inside its target are not seen through it.
- Unix-oriented: `command` Actions run with `/bin/sh -c`.
