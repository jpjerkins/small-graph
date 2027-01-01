# small-graph

A small, foreground CLI that takes an agreed **Intent** and autonomously produces a software change verified against it, or records enough evidence to explain why it could not.

The first teaching Flow, `code-change-v1`, runs four Jobs in sequence against a workspace:

| # | Action | Runner | Does |
| --- | --- | --- | --- |
| 1 | `/write-tests` | agentic (Claude Code) | Express the Intent as failing tests |
| 2 | `/pass-tests` | agentic | Implement until the tests pass |
| 3 | `CheckTests` | deterministic | Run the tests independently and require ≥ 80% line coverage |
| 4 | `/verify` | agentic | Compare the change with the Intent, requirement by requirement |

In this Flow, a completed Job with Outcome `pass` advances the Run. An Outcome of `fail` ends it with evidence. The [code-change learning sequence](docs/teaching-goal.md#code-change-learning-sequence) adds publication, worktree isolation, and recovery in that order.

## Requirements

- .NET 10 SDK
- [Claude Code](https://claude.com/claude-code) installed and logged in (`claude` on `PATH`)
- macOS or Linux (process handling uses `/bin/sh`)

## Setup (once per machine)

```sh
git clone https://github.com/jpjerkins/small-graph.git ~/dev/small-graph
cd ~/dev/small-graph
scripts/install.sh                                            # puts `small-graph` and its providers on PATH
ln -s "$PWD/skills/intent"      ~/.claude/skills/intent       # /intent
ln -s "$PWD/skills/factory-run" ~/.claude/skills/factory-run  # /factory-run
```

- **Install location:** `install.sh` publishes to `~/.local/share/small-graph` and writes `~/.local/bin/small-graph`, which must be on your `PATH`. Override with `PREFIX=...` and `BIN_DIR=...`.
- **The git provider:** `install.sh` also installs `small-graph-git`, which `small-graph` launches from `PATH` for the git Actions (`Commit`, `Push`, `MoveToWorktree`, `MergeToMain`, `CleanUpWorktree`). It reads its inputs from environment variables, such as `SMALL_GRAPH_REPORT` (see [docs/cli.md](docs/cli.md#the-provider-small-graph-git)).
- **The .NET provider:** `install.sh` also installs `small-graph-dotnet`, which `small-graph` launches from `PATH` for `CheckTests`, `CheckRed` and `CheckTestInventory`. Its subcommands are `check-tests`, `check-red` and `check-test-inventory`; it reads its inputs from environment variables and writes an outcome, a summary and Markdown `details` to `SMALL_GRAPH_REPORT` (see [docs/cli.md](docs/cli.md#the-provider-small-graph-dotnet)).
- **The wrapper:** `~/.local/bin/small-graph` is a small shell script, not a link. It sets `SMALL_GRAPH_HOME` to the repo you installed from (unless it is already set) and runs the published binary with your arguments. `capacity-check` uses `SMALL_GRAPH_HOME` to find `capacity/`.
- **Other clones:** a clone anywhere else works after running its own `scripts/install.sh`; the wrapper then points at that clone. If you move the repo, re-run `install.sh`.
- **Updating:** after `git pull`, re-run `install.sh`. The skills are symlinks, so they update with the pull.
- **Removing:** `rm -rf ~/.local/share/small-graph ~/.local/bin/small-graph ~/.local/bin/small-graph-git ~/.local/bin/small-graph-dotnet ~/.claude/skills/intent ~/.claude/skills/factory-run`.
- **Location matters:** the skills expect the repo at `~/dev/small-graph`.

## Prepare the workspace

The workspace is the project the factory changes. Before a Run:

- **.NET only.** The shipped Flow's `CheckTests` runs `dotnet test --collect:"XPlat Code Coverage"` and requires 80% line coverage, so the workspace needs a .NET solution whose test project references `coverlet.collector`. For another stack, copy `flows/code-change-v1.yaml` and give its `CheckTests` Step its own `command` and `coverage-dir`, e.g. `- CheckTests: { with: { command: "...", coverage-dir: "..." } }` (see [docs/cli.md](docs/cli.md#flows-with-sequences-durable-runs)).
- **Commit or stash your own changes.** A clean tree makes changes from Flows that edit the checkout directly easier to review and revert. `code-change-v4` starts its worktree from the committed default branch, so commit any inputs its Jobs need before starting the Run.
- **Gitignore the Run records.** Add `.small-graph/` to the workspace's `.gitignore`, or keep Run records elsewhere with `--runs-dir`.

## Use it from a Claude Code session

1. **Agree an Intent.** Open a session in the workspace and run `/intent <goal>`, e.g. `/intent add a Slug.From helper`.
   - Claude reads the project, questions the goal until every requirement is testable, and shows you a draft.
   - Nothing is written until you clearly agree.
   - The Intent is saved to `~/dev/intents/<slug>.md`. A later change becomes `<slug>-r2.md` and never overwrites the agreed version.
2. **Run the factory.** Run `/factory-run ~/dev/intents/<slug>.md`. This defaults to `code-change-v1`.
   - Claude checks the workspace, warns about uncommitted changes or unignored Run records, and starts the Run in the background.
   - The Run starts real Claude Code sessions, and they cost money.
3. **Read the result.** When the Run ends, Claude reports each Job's result, the total cost and the changed files.
   - Check the Run status. It can complete, stop with a failure, or pause for answers or approval. See the [CLI reference](docs/cli.md) for how to continue a paused Run.

### Work a small-graph roadmap slice

Run `/intent` from the small-graph checkout and name the implementation slice from the [roadmap](docs/roadmap.md). Once you agree on the Intent, pass its saved path and select `code-change-v4`.

```text
/factory-run ~/dev/intents/<slug>.md --flow ~/dev/small-graph/flows/code-change-v4.yaml
```

Run from the default branch. On the happy path v4 merges and pushes automatically. If the Run reaches publication after recovery, it pauses for approval first. After the slice is complete, mark it **Done** in the roadmap and record the Run ID or commit under **Evidence**.

## Use it from the shell

```sh
cd path/to/workspace
small-graph run \
  --flow ~/dev/small-graph/flows/code-change-v1.yaml \
  --intent ~/dev/intents/<slug>.md \
  --workspace .
```

The Run prints one line per Job and exits with a code:

| Exit code | Meaning |
| --- | --- |
| `0` | The Run completed successfully or paused for answers or approval. Check the Run status. |
| `1` | A Job completed with Outcome `fail` (failing tests, low coverage, or `/verify` found an unmet requirement) |
| `2` | Runner failure: the agent crashed, timed out, or returned no valid result, or the Intent was modified |
| `3` | Invalid input; no Run was created |
| `130` | Interrupted (Ctrl+C or SIGTERM); the interruption is recorded |

| Option | Default | Meaning |
| --- | --- | --- |
| `--flow` | (required) | Flow definition (YAML). Agentic prompts are read from `<flow dir>/actions/<name>.md`. |
| `--intent` | (required) | The Intent artifact (Markdown). It is copied into the Run and must not change during it. |
| `--workspace` | (required) | The project directory the agents work in. |
| `--runs-dir` | `.small-graph/runs` under the current directory | Where Run records go. |
| `--harness` | `claude` | Claude Code executable. |

Without installing, run `dotnet run --project ~/dev/small-graph/src/SmallFactory -- run ...`.

## Capacity check

`capacity-check` says whether autonomous AI work may start now, for each subscription (`claude`, `codex`, `openrouter`), so a coordinator can hold back and keep capacity for your own use.

```sh
small-graph capacity-check [--dir <dir>]
```

- **Folder:** it reads `$SMALL_GRAPH_HOME/capacity` (the installed wrapper sets `SMALL_GRAPH_HOME` to the repo). Use `--dir <dir>` to point it elsewhere.
- **Rules:** the windows, reserves, thresholds and overrides live in `capacity/policy.md`. Any mistake there puts every subscription on HOLD.
- **Output:** one line per subscription, in the form `OK|HOLD <sub> <reason> margin=<m>`.

| Exit code | Meaning |
| --- | --- |
| `0` | All three are OK |
| `1` | At least one is HOLD |
| `3` | Invalid usage (unknown option, `--dir` without a value, or no `--dir` and no `SMALL_GRAPH_HOME`) |

Treat **any non-zero exit as HOLD**: start no new autonomous work, and re-check every 30 minutes.

**OpenRouter:** `OPENROUTER_API_KEY` must be set to check OpenRouter; otherwise `openrouter` is HOLD. Set it only for the `capacity-check` command (`OPENROUTER_API_KEY=... small-graph capacity-check`), not in a shell profile, because `small-graph run` passes its environment to the agents it starts.

**Claude:** the claude reading comes from one short `claude -p` call (Haiku, under $0.01 each time). It needs `claude` on your `PATH`, logged in with a Pro/Max subscription. `--dir` holds only `policy.md`.

### Try the demo

The demo is a seed .NET workspace with a `Slug.From` Intent. Copy it first, because the Run changes the workspace.

```sh
cd ~/dev/small-graph
cp -R samples/demo /tmp/sf-demo
small-graph run --flow flows/code-change-v1.yaml --intent samples/demo-intent.md --workspace /tmp/sf-demo
```

A Run of this demo completed with `pass` in under a minute (about $0.35 of agent usage).

## What a Run leaves behind

Use these files to understand a Run, especially one that failed. Start with `run.yaml`, then open the failing Job's `result.md`.

```
.small-graph/runs/<run-id>/
  run.yaml          Run record: status, Outcome, and each Job's result
  journal.jsonl     append-only event log; enough on its own to explain the Run
  intent.md         copy of the Intent
  jobs/<n>-<action>/
    prompt.md, harness-output.json, stderr.txt   (agentic)
    command-output.txt, coverage.cobertura.xml   (CheckTests; several reports: coverage/)
    result.md, changes.md
```

## Development

```sh
dotnet build
dotnet test                                   # hermetic: uses a fake harness, never the real claude
dotnet test --collect:"XPlat Code Coverage"   # coverage (cobertura in TestResults/)
```

## Layout

- `src/SmallFactory/`: the CLI
- `src/SmallFactory.Application/`: the Flow engine and application operations
- `src/SmallFactory.Domain/`: the execution types and domain rules
- `src/SmallFactory.Infrastructure/`: the agentic and deterministic Runners, and Git, storage, and agent harness adapters
- `Providers/Git/`: `small-graph-git`, the standalone CLI for the git Actions, and its tests
- `Providers/DotNet/`: `small-graph-dotnet`, the standalone CLI for `CheckTests`, `CheckRed` and `CheckTestInventory`, and its tests
- `tests/`: tests for the CLI and each layer, using fake harnesses in place of real agents
- `flows/code-change-v1.yaml` through `flows/code-change-v4.yaml` and `flows/actions/*.md`: the teaching Flows and the prompts sent to the agent
- `samples/`: the demo workspace and Intent, and `recovery/` (finishing a failed Run with a tail Flow)

## Docs

- [docs/cli.md](docs/cli.md): full reference for schemas, the Journal, the coverage threshold, the harness invocation and limitations
- [docs/ubiquitous-language.md](docs/ubiquitous-language.md): vocabulary (Flow, Run, Job, Runner, Outcome, …)
- [docs/teaching-goal.md](docs/teaching-goal.md): the progression of runnable Flow examples and how to maintain it
- [docs/roadmap.md](docs/roadmap.md): scope and what may come next
- [docs/lessons/](docs/lessons/): teaching material for the factory-engineering and graph-engineering tracks, starting with [Lesson 0 · core concepts](docs/lessons/lesson-0/)
