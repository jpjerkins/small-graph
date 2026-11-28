# small-graph CLI

First working version of the factory runtime. It loads a Flow from YAML, executes its Steps sequentially as Jobs, and records a Run (YAML record, Journal, evidence). Vocabulary follows [ubiquitous-language.md](ubiquitous-language.md); scope follows [roadmap.md](roadmap.md).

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

```yaml
name: code-change-v1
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
| `action` | all, required | Action name. Unique within the Flow. |
| `timeout_minutes` | all, optional | Positive number. Default 30 (agentic), 15 (`CheckTests`), 5 (`CommitPush`). |
| `command` | `CheckTests`, required | Shell command run with `/bin/sh -c` in the workspace. |
| `coverage_dir` | `CheckTests`, required | Workspace-relative directory searched (recursively) for `*.cobertura.xml`. Deleted before the command runs, so a stale report can never pass. |
| `min_line_rate` | `CheckTests`, required | 0 to 1. |

Rules: names starting with `/` are agentic, and their prompt is `<flow dir>/actions/<name without slash>.md`, which must exist. `CheckTests` and `CommitPush` are the only deterministic Actions. Anything else is invalid. Steps must be non-empty. Unknown keys are validation errors (YamlDotNet rejects them; the message is surfaced on stderr, exit 3). Execution is a sequential list: a Job completed with Outcome `pass` advances; anything else ends the Run. There are no loops and no retries.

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
    # CheckTests:    command-output.txt, coverage.cobertura.xml
    # CommitPush:    command-output.txt
```

### Intent integrity

The sha256 of the original Intent is recorded at start. After **every** Job both the original file and the copy are re-hashed; if either changed, that Job is recorded as failed with reason `Intent modified during Run` (a Runner failure, exit 2).

### Run record (`run.yaml`)

```yaml
id: 20261127T143000Z-1a2b
flow: /abs/flows/code-change-v1.yaml
intent: { path: /abs/intent.md, sha256: ... }
workspace: /abs/workspace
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

## CheckTests and the coverage threshold

`CheckTests` runs the Flow's `command`, then reads the newest `*.cobertura.xml` under `coverage_dir` and compares the root `line-rate` (invariant culture) with `min_line_rate`.

| Situation | Result |
| --- | --- |
| command exits non-zero | Completed, Outcome `fail`: `tests failed (exit N)` |
| exit 0, no report found | Completed, `fail`: `no coverage report found` |
| exit 0, report unparseable | Completed, `fail`: `unparseable coverage report ...` (a check that cannot establish coverage is a negative result, not a crash) |
| line rate below threshold | Completed, `fail`: `line coverage 0.72 < 0.80` |
| otherwise | Completed, `pass`: `tests passed; line coverage 0.91 ≥ 0.80` |
| cannot start, or timeout | Failed (Runner failure) |

The shipped Flow uses **0.80 line rate**: the common "good enough" bar, high enough that a test suite which skips whole behaviors is caught, and low enough not to push the agent toward coverage-padding tests. Cobertura is what `coverlet.collector` emits, so no extra tooling is needed. Line rate rather than branch rate because it is the simpler, more stable measure. This is a first value, to be revisited from Run evidence.

## CommitPush

`CommitPush` is a deterministic Action with no agent. Put it **last** in a Flow: the engine stops at the first Job that does not pass, so it only runs when every earlier Job passed. It takes only `action` and optional `timeout_minutes`; `command`, `coverage_dir` and `min_line_rate` are only valid for `CheckTests`. Start the Run from a **clean** tree, because everything changed in the workspace is committed, including changes that existed before the Run.

- **Stages** every added, modified and deleted file git does not ignore, then makes one commit. Anything under `.small-graph/` or `.small-graph-coverage/` is never committed, even when `.gitignore` omits them.
- **Message:** line 1 is the text after `# Intent: ` on the Intent's title line; then a blank line; the Intent text up to its first `## ` heading, trimmed; a blank line; `Run: <run id>`.
- **Push:** plain `git push` in the workspace (no force, remote, branch or `--set-upstream`). With nothing to stage there is no commit, and the push still runs.
- **Outcomes:** `pass` when the push exits 0, with the short hash (or `nothing to commit`) as summary. `fail` when the workspace is not a git repository, the Intent has no title line, the commit fails, or the push fails. Timeout or cancellation is reported as for `CheckTests`.
- Every git command and its output go to `command-output.txt`.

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

All Claude-specific details live in `AgenticRunner`; a second harness would be another implementation behind `IRunner`.

## Demo

`samples/demo` is a seed workspace (a .NET 10 class library and xunit project, no behavior yet) and `samples/demo-intent.md` asks for a `Slug.From` function. This calls the real `claude`, so run it yourself:

```
WS=$(mktemp -d) && cp -R samples/demo/. "$WS"
small-graph run \
  --flow flows/code-change-v1.yaml --intent samples/demo-intent.md --workspace "$WS"
```

Runs are recorded under `.small-graph/runs` in the current directory. Note that `CheckTests` runs `dotnet test` in the workspace root, which has a single solution (`Demo.slnx`).

## Limitations

- One harness (Claude Code), sequential Jobs, no retries and no repair loop. A negative Outcome ends the Run.
- No `CheckRed` Step (proving the tests fail for the right reason is left to the `/write-tests` agent; see [roadmap.md](roadmap.md)).
- A hard `SIGKILL` of the factory process leaves `run.yaml` saying `running`; the Journal is then the evidence of how far it got.
- `--permission-mode acceptEdits` plus the `Bash` allow-list means the agent can run **arbitrary shell commands** in the workspace and edit files there. Only point the factory at workspaces you are willing to let an agent modify. Nothing sandboxes the agent from the rest of the machine.
- Change tracking uses a hardcoded ignore list (see above); edits inside ignored directories are invisible to `changes.md`.
- Unix-oriented: `CheckTests` runs `/bin/sh -c`, and the tests use shell-script fake harnesses. Process-tree killing uses `Process.Kill(entireProcessTree: true)`.
- Intent integrity is checked only between Jobs, not during one.
