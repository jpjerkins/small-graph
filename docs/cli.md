# small-graph CLI

First working version of the factory runtime. It loads a Flow from YAML, executes its Steps sequentially as Jobs, and records a Run (YAML record, Journal, evidence). Vocabulary follows [ubiquitous-language.md](ubiquitous-language.md); scope follows [roadmap.md](roadmap.md).

## Flows with `sequences` (durable Runs)

A Flow file with a top-level `sequences` key runs on the new engine, described in [small-graph-execution-model.md](small-graph-execution-model.md). Other Flows behave as described in the rest of this page.

```
small-graph run --flow <flow.yaml> --intent <intent.md> --workspace <dir> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]
small-graph resume <run-id> [--runs-dir <dir>]
```

- The factory root is the nearest folder at or above the Flow file that contains `factory.yaml`. Step `X` uses `actions/X.yaml`; `script` paths are relative to the root.
- A Flow file holds `sequences` (execution starts at `main`) and optionally `on`. A Step is an Action name, optionally with `with`, `on` and `retries`; `- call: <sequence>` calls a Sequence of the same file, or `file.yaml#sequence` (relative to the factory root), and returns.
- A handler is `<outcome>: { call: <sequence>, then: next|fail|retry }` (`call` is optional). The first match wins: the Step's `on`, then its own file's, then `factory.yaml`'s. `then` applies after the call returns. A `failed` outcome only allows `fail`.
- `retries` (default 1) bounds a Step's automatic retries, afresh in each call. With none left the handler is skipped, call included, and the outcome counts as unhandled.
- Unknown call targets, targets outside the root, recursive calls and Step handlers for undeclared outcomes are refused at load.
- An Action has a `script`, a `command` or a `prompt` (a file relative to the root; its outcomes take no `exit-code`), at least one outcome (`result`, `state`, optional `description` and `exit-code`), and optionally `timeout` (`30s`, `5m`, `1h`; default `30m`) and `parameters`.
- The Run directory pins the Intent and definitions. `run.yaml` (`format: 2`) records where the Run continues; each attempt keeps `inputs.json`, `report.json` (if valid), `output.txt` and, for an Action that reports itself, what it wrote in `reported.json`.
- The agent options are recorded in `run.yaml` at start; `resume` uses them and refuses overrides.
- A prompt attempt keeps `prompt.md` (exactly what was sent) and the agent must reply with `outcome` and `summary`.
- Every Action gets the earlier reports as a JSON array, each with its outcome's `result` and `state`: in the prompt, or in the file named by `SMALL_GRAPH_PAST_REPORTS`.
- A script or command with `changes-folder: true` may report `"folder": "<existing directory>"`; later Steps run there (`SMALL_GRAPH_CURRENT_FOLDER`), while `SMALL_GRAPH_START_FOLDER` stays the workspace.
- A script or command pauses like a prompt, naming its files in the report's `artifacts`. `resume` runs it again with `SMALL_GRAPH_HANDOFF`, `SMALL_GRAPH_ANSWERS` and `SMALL_GRAPH_PAUSE_ARTIFACTS` (JSON: name to path).
- `actions/ApproveIfRecovered.yaml` asks `approve` or `decline` if any earlier outcome was not a success (needs `jq` and `git`).
- Unhandled, `success` with `complete` advances and anything else halts the Run. `then: fail` halts it with exit code 1.
- `resume` continues a Run that lost its process between Steps. If it was lost during a Step, that attempt is recorded as `failed` and the Run halts.
- A prompt Action outcome with `state: paused` must report `artifacts.handoff` (and `questions` if the outcome lists it). The Run becomes `paused`; edit only `status`, `recipient`, `answer` and `answered_by` in the printed `questions.yaml`, then `resume` to continue the same attempt. A handler with `call` and `then: resume` runs the Sequence first.
- `may-change` lists the workspace files and folders (ending `/`) an Action may change; anything else fails the attempt and is left on disk.
- Exit codes: 0 completed, 1 halted or refused, 2 the last attempt `failed`, 3 invalid usage or definitions, 130 interrupted between Steps.

Current limits, rejected at load as "not supported yet": `goto` and `needs`. `approve` does not apply, and halted Runs do not appear in `loops list`.

## Command

```
small-graph run --flow <flow.yaml> --intent <intent.md> --workspace <dir> [--runs-dir <dir>] [--harness <path-to-claude-executable>]
```

| Option | Required | Meaning |
| --- | --- | --- |
| `--flow` | yes | Flow definition (YAML). Agentic Action prompts are read from `<flow dir>/actions/`. |
| `--intent` | yes | The Intent artifact (Markdown). Copied into the Run; agents get the path to the copy. |
| `--workspace` | yes | Directory the agent works in (cwd of every Job) and that is tracked for changes. |
| `--runs-dir` | no | Where Run directories go. Default `.small-graph/runs` under the current directory. |
| `--harness` | no | Claude Code executable. Default `claude`, resolved on `PATH`. |

Progress goes to stdout, one line per event; errors go to stderr.

```
Run 20261127T143000Z-1a2b started → /work/.small-graph/runs/20261127T143000Z-1a2b
[1/4] /write-tests (agentic) started
[1/4] /write-tests completed: pass in 2m13s — 3 tests written, RED for the right reason
...
Run 20261127T143000Z-1a2b completed: pass
```

The final line is one of `Run <id> completed: pass`, `Run <id> ended: fail at <Action> — <reason>`, `Run <id> failed: Runner failure at <Action> — <reason>`, `Run <id> interrupted`.

### Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Run completed with Outcome `pass`. |
| 1 | A Job completed with Outcome `fail`; the Run ended with evidence recorded. |
| 2 | Runner failure: a Job failed with no valid Outcome (timeout, harness crash or not found, unparseable result, Intent modified during the Run, unexpected exception). |
| 3 | Invalid usage, invalid Flow, or missing inputs. Validated **before** any Run record is created. |
| 130 | Interrupted (Ctrl+C or SIGTERM): the child process tree is killed, the interruption is recorded. |

## resume

```
small-graph resume <run-id> [--runs-dir <dir>] [--harness <path>]
```

Continues a Run whose status is `awaiting_answers`: a Job returned `needs_answers` and wrote a questions YAML and a handoff (see the `ask-questions` skill). `resume` starts a fresh invocation of the same Job, with the same Job id and the next `attempt-<n>` directory, in the preserved workspace. The invocation reads the handoff first, the answered YAML second, then continues.

A Job inside a recovery path can wait too. The pause creates no Open Loop, starts no further Job and spends no recovery attempt; `resume` re-enters the same Step of the same path with the original triggering evidence. `run.yaml` (`awaiting:`) carries what the Run needs to continue, both there and for a later main-sequence wait:

- the entry count of each recovery path, so `max_attempts` applies to the Run as a whole, and any pending `CheckRed` expectation;
- the Jobs behind the recovery report, so `AwaitApproval` with `only_after_recovery: true` still stops the Run and shows the original finding;
- the change-tracking baseline and a confined Job's allowed files. Their originals stay in `jobs/<job-id>/before/` while it waits, so `repair.diff` covers every attempt.

`read_only` and `confine_to` are checked after every attempt, including one that asks for answers; a violation is a Runner failure.

It refuses, exit 1, with one stderr line, when:

- `error: cannot resume <run-id>: blocking question <qid> has no complete answer`
- `error: cannot resume <run-id>: candidate changed since handoff`

Otherwise it uses the exit codes of `run` (0 / 1 / 2 / 130); 0 includes the Run waiting for answers again.

## Answering questions

The questions YAML (`jobs/<job-id>/attempt-<n>/questions-<step-id>-<timestamp>.yaml`) is canonical. To answer by hand, route each question to the Desk that can answer it, using the handoff for context (anyone answering must not act on its "Next steps" section). Then edit only that question's entry:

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

## Flow schema

The shipped Flows use the [`sequences` format](#flows-with-sequences-durable-runs); for example, `code-change-v1`:

```yaml
sequences:
  main:
    - WriteTestsV1
    - PassTestsV1
    - CheckTests
    - VerifyV1
```

The rest of this section describes the legacy `steps:` format.

```yaml
name: my-flow
steps:
  - action: /write-tests
  - action: /pass-tests
  - action: CheckTests
    command: dotnet test --collect:"XPlat Code Coverage" --results-directory .small-graph-coverage
    coverage_dir: .small-graph-coverage
    min_line_rate: 0.80
  - action: /verify
```

| Step field | Applies to | Meaning |
| --- | --- | --- |
| `action` | all, required | Action name. May be used by more than one Step, except as noted below. |
| `timeout_minutes` | all, optional | Positive number. Default 30 (agentic), 15 (`CheckTests`, `CheckCommand`), 5 (`Commit`, `Push`, `MoveToWorktree`, `MergeToMain`, `CleanUpWorktree`). |
| `command` | `CheckTests`, `CheckCommand`, `CheckRed`, `CheckTestInventory`, required | Shell command run with `/bin/sh -c` in the workspace. |
| `coverage_dir` | `CheckTests`, required | Workspace-relative directory searched (recursively) for `*.cobertura.xml`. Deleted before the command runs, so a stale report can never pass. |
| `min_line_rate` | `CheckTests`, required | 0 to 1. |
| `confine_to` | agentic, optional | Workspace-relative folder, or a list, limiting which of the Run's added or modified files the Action may change. An entry containing `*` is a pattern for the whole path, in which `*` also matches `/`: `'*.Tests/*'` covers every folder whose name ends in `.Tests`. Quote it in YAML. |

Rules: names starting with `/` are agentic, and their prompt is `<flow dir>/actions/<name without slash>.md`, which must exist. `CheckTests`, `CheckRed`, `CheckTestInventory`, `CheckCommand`, `Commit`, `Push`, `MoveToWorktree`, `MergeToMain`, `CleanUpWorktree` and `AwaitApproval` are the only deterministic Actions. `MergeToMain` needs an earlier `MoveToWorktree` step and `CleanUpWorktree` an earlier `MergeToMain` step. Anything else is invalid. `MoveToWorktree`, `MergeToMain` and `CleanUpWorktree` may appear only once in the main steps. Step `id`s are unique across the main steps and recovery paths. When an Action is routed by more than one step (steps with `route_on`, main and recovery counted together), each of those steps needs an `id`. The `policy` file must parse as a RulesEngine workflow array, and a rule that names such an Action (`action == "X"` in its `Expression`) must also match on id (`id ==`). Steps must be non-empty. Unknown keys are validation errors (YamlDotNet rejects them; the message is surfaced on stderr, exit 3).

In the legacy example, Outcome `pass` advances the Run and `fail` ends it. A Flow with recovery can route selected Outcomes to a bounded recovery path.

## Run directory

```
<runs-dir>/<run-id>/            run-id = UTC yyyyMMddTHHmmssZ-<4 hex>
  intent.md                     copy of the Intent at start
  run.yaml                      Run record (atomically rewritten at every state change)
  journal.jsonl                 append-only Journal
  jobs/<n>-<action>/            evidence for one Job, e.g. 1-write-tests
    changes.md                  workspace changes since Run start (rewritten after the Job)
    result.md                   Outcome/summary or failure reason (+ details)
    # agentic:       prompt.md, harness-output.json, stderr.txt
    # CheckTests:    command-output.txt, coverage.cobertura.xml (several reports: coverage/<path>)
    # CheckCommand:  command-output.txt
    # Commit, Push, MoveToWorktree, MergeToMain, CleanUpWorktree: command-output.txt
```

### Intent integrity

The sha256 of the original Intent is recorded at start. After **every** Job both the original file and the copy are re-hashed; if either changed, that Job is recorded as failed with reason `Intent modified during Run` (a Runner failure, exit 2).

### Run record (`run.yaml`)

```yaml
id: 20261127T143000Z-1a2b
flow: /abs/flows/code-change-v1.yaml
intent: { path: /abs/intent.md, sha256: ... }
workspace: /abs/workspace   # always the original --workspace
worktree: /abs/workspace/.small-graph/worktrees/<run id>   # only after MoveToWorktree passes; kept after cleanup
status: running | completed | failed | interrupted   # Execution status
outcome: pass | fail        # only when status is completed
started: 2026-11-27T14:30:00.0000000+00:00
ended: ...
reason: ...                 # when the Run is not completed-with-pass
jobs:
  - id: 1-write-tests
    action: /write-tests
    runner: agentic | deterministic
    status: running | completed | failed | interrupted
    outcome: pass | fail    # only when completed
    summary: ...            # when completed
    reason: ...             # when failed or interrupted
    started: ...
    ended: ...
    evidence: jobs/1-write-tests
```

Execution status and Outcome are separate: a completed Job may have Outcome `fail` (exit 1), while a `failed` Job has no Outcome (exit 2).

### Journal (`journal.jsonl`)

One JSON object per line, opened in append mode and flushed after each line. Every line has `at` (ISO-8601 UTC) and `event`. The Journal alone should explain what happened.

| Event | Fields |
| --- | --- |
| `run.started` | `run`, `flow`, `intent_sha256`, `workspace` |
| `job.started` | `job`, `action`, `runner` |
| `harness.result` | `job`, and when the harness reports them: `session_id`, `num_turns`, `total_cost_usd` |
| `job.evidence` | `job`, `files` (run-relative paths written) |
| `workspace.changed` | `job`, `added`, `modified`, `deleted` (since Run start) |
| `job.completed` | `job`, `outcome`, `summary` |
| `job.failed` | `job`, `reason` |
| `job.interrupted` | `job` |
| `run.completed` / `run.failed` / `run.interrupted` | `outcome`, `failed_at`, `reason` |

### Workspace change tracking

At Run start the workspace is snapshotted (relative path to sha256). Before each agentic Job and after every Job, changes since Run start are written to `jobs/<id>/changes.md` and journaled as `workspace.changed`. This is harness-agnostic, so `/verify` can compare the whole change with the Intent. Directories named `.git`, `bin`, `obj`, `node_modules`, `.small-graph`, `.small-graph-coverage`, and the runs dir (when inside the workspace) are skipped.

## The provider: `small-graph-dotnet`

`CheckTests`, `CheckRed` and `CheckTestInventory` are performed by a separate CLI, `small-graph-dotnet` (`Providers/DotNet/`), which `small-graph` launches from `PATH` in the current workspace; `scripts/install.sh` installs it. It takes one subcommand: `check-tests`, `check-red` or `check-test-inventory`.

| Variable | Meaning |
|----------|---------|
| `SMALL_GRAPH_REPORT` | Path of the JSON report to write; evidence files go in the same folder. All subcommands. |
| `SMALL_GRAPH_WITH_COMMAND` | The Step's command. All subcommands. |
| `SMALL_GRAPH_WITH_COVERAGE_DIR` | `check-tests`, required. |
| `SMALL_GRAPH_WITH_MIN_LINE_RATE` | `check-tests`, required, invariant culture. |
| `SMALL_GRAPH_WITH_TEST_NAME` | `check-red`. |
| `SMALL_GRAPH_WITH_EXPECTED_FAILURE` | `check-red`. |
| `SMALL_GRAPH_WITH_BASE_COMMIT` | `check-red`, optional, default `HEAD`. |
| `SMALL_GRAPH_WITH_FROZEN` | `check-test-inventory`, optional, `true` or `false`. |

The Step's command does not inherit `SMALL_GRAPH_REPORT` or `SMALL_GRAPH_WITH_*`.

A finished Action writes `{ "outcome", "summary" }` to the report, plus `details` (Markdown, appended to `result.md`) when there is any.

| Subcommand | Exit 0 (`pass`) | Exit 1 (`fail`) |
|------------|-----------------|-----------------|
| `check-tests` | `passed` | `tests-failed`, `coverage-low`, `coverage-unknown` |
| `check-red` | `red-confirmed` | `red-not-confirmed`, `git-failed` |
| `check-test-inventory` | `inventory-kept` | `tests-modified`, `inventory-shrank`, `asserts-decreased`, `listing-failed`, `git-failed` |

The Job's reason is `test_command_failed` for `tests-failed`, `tests_modified` for `tests-modified`, `test_inventory_shrank` for `inventory-shrank` and `asserts_decreased` for `asserts-decreased`; other outcomes have none. When several inventory failures apply, the outcome is the first of `tests-modified`, `inventory-shrank`, `asserts-decreased`, and the summary names them all.

An unknown subcommand, a missing or invalid input, Git or `/bin/sh` failing to start, or a `check-red` command that produces no TRX file writes no report, explains on stderr and exits 2. Anything but exit 0 or 1 with a valid report is a Runner failure that includes the end of stderr. Each git and Step command is printed on a line starting with `$ `, followed by its output. On a Step timeout or cancellation `small-graph` sends SIGTERM and waits up to 10 seconds; the provider stops its command, removes its temporary worktree, writes no report and exits 2. It is then killed, with its child processes, if still running.

## CheckTests and the coverage threshold

`CheckTests` runs the Flow's `command`, then reads every `*.cobertura.xml` under `coverage_dir` and compares the line rate (invariant culture) with `min_line_rate`. With one report, that is its root `line-rate`. With several, it is the share of covered lines in their union: a line is keyed by package name, class filename and line number, and is covered when any report hit it. Assemblies that no test project loads appear in no report and so are not counted.

| Situation | Result |
| --- | --- |
| command exits non-zero | Completed, Outcome `fail`: `tests failed (exit N)` |
| exit 0, no report found | Completed, `fail`: `no coverage report found` |
| exit 0, report unparseable | Completed, `fail`: `unparseable coverage report ...` (a check that cannot establish coverage is a negative result, not a crash) |
| exit 0, several reports with no lines at all | Completed, `fail`: `no coverable lines in <n> coverage reports` |
| line rate below threshold | Completed, `fail`: `line coverage 0.72 < 0.80` |
| otherwise | Completed, `pass`: `tests passed; line coverage 0.91 ≥ 0.80` |
| cannot start, or timeout | Failed (Runner failure) |

The shipped Flow uses **0.80 line rate**: the common "good enough" bar, high enough that a test suite which skips whole behaviors is caught, and low enough not to push the agent toward coverage-padding tests. Cobertura is what `coverlet.collector` emits, so no extra tooling is needed. Line rate rather than branch rate because it is the simpler, more stable measure. This is a first value, to be revisited from Run evidence.

## CheckCommand

`CheckCommand` gates a Flow on a shell command, such as "it builds". It takes `command` (required, run with `/bin/sh -c` in the current workspace), and optional `timeout_minutes` (default 15), `id` and `route_on`. The combined output goes to `command-output.txt`.

| Situation | Result |
| --- | --- |
| exit 0 | Completed, Outcome `pass`: `command succeeded` |
| command exits non-zero | Completed, `fail` with reason `command_failed`: `command failed (exit N): <last 500 characters of output>` |
| cannot start, or timeout | Failed (Runner failure) |
| cancelled | Interrupted |

## CheckRed in v4 recovery

After a test repair, `CheckRed` runs its command in a disposable worktree at the base commit with the changed tests overlaid. The v4 diagnosis supplies the exact TRX `testName` and an expected substring of that test's assertion error. A custom Flow can supply the pair as `test_name` and `expected_failure` on the `CheckRed` Step.

The overlay is every file under `tests/` or in a folder whose name ends in `.Tests` that differs from the base commit, plus every uncommitted file there; a listed file that no longer exists in the workspace is deleted from the disposable worktree. The default base is the current workspace's `HEAD`. A custom finish Flow can set `base_commit` to the full ID of a local commit that reproduces a specific defect. For example, a test of a new command's restrictions needs a baseline where the command exists but the restriction is absent. The selected commit is recorded in the Job evidence, and the same test and error-message checks apply.

Write VSTest TRX results to the directory in `SMALL_GRAPH_CHECK_RED_RESULTS`. V4 uses `dotnet test --logger 'trx;LogFilePrefix=check-red' --results-directory "$SMALL_GRAPH_CHECK_RED_RESULTS"`. The command must exit nonzero and the TRX must record the named test as failed with the expected text in its error message. A missing result, a different test's failure, or a suite summary alone fails the check. A command that finishes without producing any TRX file is not a verdict: the Job is Failed (Runner failure): the provider prints `CheckRed produced no TRX test results (exit N): <last 500 characters of output>` on stderr, and the Job reason ends with the last 500 characters of that. The reports remain with the Job evidence.

## Git Actions

Deterministic Actions with no agent. They take only `action` and optional `timeout_minutes`; `command`, `coverage_dir` and `min_line_rate` are not valid for them. Each runs in the **current workspace** and writes `command-output.txt` (every git command and its output) and `result.md`. Timeout or cancellation is reported as for `CheckTests`, and stops the provider and its child processes.

### The provider: `small-graph-git`

The five Actions are performed by a separate CLI, `small-graph-git` (`Providers/Git/`), which `small-graph` launches from `PATH`; `scripts/install.sh` installs it. It takes one subcommand: `commit`, `push`, `move-to-worktree`, `merge-to-main` or `clean-up-worktree`. `merge-to-main` and `clean-up-worktree` work in the start folder, the others in the current folder.

| Variable | Meaning |
|----------|---------|
| `SMALL_GRAPH_REPORT` | Path of the JSON report to write. All subcommands. |
| `SMALL_GRAPH_INTENT` | Path of the Intent. `commit`. |
| `SMALL_GRAPH_START_FOLDER` | The workspace the Run began in. `merge-to-main`, `clean-up-worktree`. |
| `SMALL_GRAPH_RUN_ID` | Run id, also the branch name. All but `push`. |
| `SMALL_GRAPH_WITH_LABEL` | Optional. `commit` adds it to the title as ` (<label>)`; `small-graph` passes the Step's `id`. |

A finished Action writes `{ "outcome", "summary" }` to the report; `move-to-worktree` adds `folder` (the worktree) and `merge-to-main` adds `folder` (the start folder). Exit 0 with `committed`, `nothing-to-commit`, `pushed`, `moved`, `merged` or `cleaned-up` is a `pass`; exit 1 with `merge-conflict` or `git-failed` is a `fail`. An unknown subcommand, a missing variable or a git that cannot start writes no report, explains on stderr and exits 2. Anything but exit 0 or 1 with a valid report is a Runner failure that includes the end of stderr. Each git command is printed as `$ git <args>`, followed by its output.

### Current workspace

A Run starts in `--workspace`. After `MoveToWorktree` passes, every later Job (agentic and deterministic) runs in the worktree and the agent prompt's Workspace line shows it, like `pushd`. After `MergeToMain` passes the Run is back in the original workspace, like `popd`. `changes.md` describes the current workspace: in the worktree, changes since the worktree was created; back in the original, changes since Run start.

### `Commit`

Start from a **clean** tree, because everything changed in the workspace is committed, including changes that existed before the Run.

- **Stages** every added, modified and deleted file git does not ignore, then makes one commit. Anything under `.small-graph/` or `.small-graph-coverage/` is never committed, even when `.gitignore` omits them.
- **Message:** line 1 is the text after `# Intent: ` on the Intent's title line, followed by ` (<id>)` when the Step has an `id`; then a blank line; the Intent text up to its first `## ` heading, trimmed; a blank line; `Run: <run id>`.
- **Outcomes:** `pass` with the short hash, or `nothing to commit`. `fail` when the workspace is not a git repository, the Intent has no title line, or add or commit fails.

### `Push`

Plain `git push` in the current workspace (no force, remote, branch or `--set-upstream`). `pass` on exit 0; otherwise `fail` with `git push failed (exit N)` and the tail of git's output. A branch with no upstream just fails.

### `MoveToWorktree`

Finds the default branch: the one `refs/remotes/origin/HEAD` points to, else `main`. Creates branch `<run id>` off the local default branch, checked out at `<workspace>/.small-graph/worktrees/<run id>`, and records `worktree:` in `run.yaml`. `fail` (nothing created) when the workspace is not a git repository or the branch or path already exists. Uncommitted changes in the original are not copied.

### `MergeToMain`

Runs `git merge --no-ff --no-edit <run id>` in the original workspace; `pass` includes "already up to date". `fail` without merging when the original does not have the default branch checked out (the reason names both branches). On a conflict it runs `git merge --abort` and fails with `conflict` in the summary. The worktree and branch are kept in every failure.

### `CleanUpWorktree`

In the original workspace runs `git worktree remove <path>` and then `git branch -d <run id>` (never `--force` or `-D`). `fail` when the worktree has uncommitted changes or the branch is not merged; what is left is kept. A failed or interrupted Run is never cleaned up automatically.

In the [code-change learning sequence](teaching-goal.md#code-change-learning-sequence), `code-change-v2` adds `Commit` and `Push`, and `code-change-v3` adds worktree isolation, merge, and cleanup. `code-change-v4` builds on those Steps with recovery and conditional approval.

## Harness: Claude Code

The agentic Runner uses Claude Code in print mode. Codex (`codex exec`, 0.162.1) is also installed and was considered. Claude Code was chosen because `--json-schema` makes the harness return a **validated structured Outcome** (`structured_output`), so the Runner never has to scrape prose for pass/fail.

Exact invocation (no shell; arguments are passed as an argument list; cwd = workspace):

```
claude -p <prompt> --output-format json \
  --json-schema '{"type":"object","properties":{"outcome":{"type":"string","enum":["pass","fail"]},"summary":{"type":"string"}},"required":["outcome","summary"],"additionalProperties":false}' \
  --permission-mode acceptEdits \
  --allowedTools Bash Read Edit Write Glob Grep
```

The session is kept, so a Job's full transcript is in `~/.claude/projects/<workspace-slug>/<session_id>.jsonl`; the `session_id` is in the Job's `harness.result` journal event.

The prompt is the Action's Markdown file plus a fixed `## Run context` section (Intent copy path, workspace, `changes.md` path, evidence directory, and the instruction that the final answer is the structured Outcome). stdout is a single JSON object, e.g. `{"type":"result","subtype":"success","is_error":false,"num_turns":2,"session_id":"...","total_cost_usd":0.21,"result":"...","structured_output":{"outcome":"pass","summary":"..."}}`.

| Harness behavior | Job result |
| --- | --- |
| cannot start | Failed: `harness not found ...` |
| timeout | process tree killed, Failed: `timed out after N min` |
| non-zero exit, invalid JSON, `is_error: true`, missing or invalid `structured_output` | Failed, reason includes exit code / subtype / stderr tail |
| valid `structured_output` | Completed with that Outcome and summary |

All Claude-specific details live in `ClaudeAgent`; another harness is another `IAgent` implementation.

## Demo

`samples/demo` is a seed workspace (a .NET 10 class library and xunit project, no behavior yet) and `samples/demo-intent.md` asks for a `Slug.From` function. This calls the real `claude`, so run it yourself:

```
WS=$(mktemp -d) && cp -R samples/demo/. "$WS"
small-graph run \
  --flow flows/code-change-v1.yaml --intent samples/demo-intent.md --workspace "$WS"
```

Runs are recorded under `.small-graph/runs` in the current directory. Note that `CheckTests` runs `dotnet test` in the workspace root, which has a single solution (`Demo.slnx`).

## Limitations

- Jobs run sequentially, including those on a recovery path.
- A hard `SIGKILL` of the factory process leaves `run.yaml` saying `running`; the Journal is then the evidence of how far it got.
- `--permission-mode acceptEdits` plus the `Bash` allow-list means the agent can run **arbitrary shell commands** in the workspace and edit files there. Only point the factory at workspaces you are willing to let an agent modify. Nothing sandboxes the agent from the rest of the machine.
- Change tracking uses a hardcoded ignore list (see above); edits inside ignored directories are invisible to `changes.md`.
- Unix-oriented: `CheckTests` runs `/bin/sh -c`, and the tests use shell-script fake harnesses. Process-tree killing uses `Process.Kill(entireProcessTree: true)`.
- Intent integrity is checked only between Jobs, not during one.
