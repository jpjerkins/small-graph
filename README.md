# small-factory

A small, foreground CLI that takes an agreed **Intent** and autonomously produces a software change verified against it, or records enough evidence to explain why it could not.

It runs a sequential **Flow** of Jobs against a workspace:

| # | Action | Runner | Does |
| --- | --- | --- | --- |
| 1 | `/write-tests` | agentic (Claude Code) | Express the Intent as failing tests |
| 2 | `/pass-tests` | agentic | Implement until the tests pass |
| 3 | `CheckTests` | deterministic | Run the tests independently and require ≥ 80% line coverage |
| 4 | `/verify` | agentic | Compare the change with the Intent, requirement by requirement |

A `pass` advances the Run; anything else ends it, with evidence. There are no retries or repair loops.

## Requirements

- .NET 10 SDK
- [Claude Code](https://claude.com/claude-code) installed and logged in (`claude` on `PATH`)
- macOS or Linux (process handling uses `/bin/sh`)

## Setup (once per machine)

```sh
git clone https://github.com/jpjerkins/small-factory.git ~/dev/small-factory
cd ~/dev/small-factory
scripts/install.sh                                            # puts `small-factory` on PATH
ln -s "$PWD/skills/intent"      ~/.claude/skills/intent       # /intent
ln -s "$PWD/skills/factory-run" ~/.claude/skills/factory-run  # /factory-run
```

- **Install location:** `install.sh` publishes to `~/.local/share/small-factory` and links `~/.local/bin/small-factory`, which must be on your `PATH`. Override with `PREFIX=...` and `BIN_DIR=...`.
- **Updating:** after `git pull`, re-run `install.sh`. The skills are symlinks, so they update with the pull.
- **Removing:** `rm -rf ~/.local/share/small-factory ~/.local/bin/small-factory ~/.claude/skills/intent ~/.claude/skills/factory-run`.
- **Location matters:** the skills expect the repo at `~/dev/small-factory`.

## Prepare the workspace

The workspace is the project the factory changes. Before a Run:

- **.NET only.** The shipped Flow's `CheckTests` runs `dotnet test --collect:"XPlat Code Coverage"` and requires 80% line coverage, so the workspace needs a .NET solution whose test project references `coverlet.collector`. For another stack, copy `flows/initial.yaml` and change `command` and `coverage_dir` (see [docs/cli.md](docs/cli.md#flow-schema)).
- **Commit or stash your own changes.** The Run edits the workspace directly. A clean tree keeps the agents' changes easy to review and to revert.
- **Gitignore the Run records.** Add `.small-factory/` to the workspace's `.gitignore`, or keep Run records elsewhere with `--runs-dir`.

## Use it from a Claude Code session

1. **Agree an Intent.** Open a session in the workspace and run `/intent <goal>`, e.g. `/intent add a Slug.From helper`.
   - Claude reads the project, questions the goal until every requirement is testable, and shows you a draft.
   - Nothing is written until you clearly agree.
   - The Intent is saved to `~/dev/intents/<slug>.md`. A later change becomes `<slug>-r2.md` and never overwrites the agreed version.
2. **Run the factory.** Run `/factory-run ~/dev/intents/<slug>.md`.
   - Claude checks the workspace, warns about uncommitted changes or unignored Run records, and starts the Run in the background.
   - The Run starts real Claude Code sessions, and they cost money.
3. **Read the result.** When the Run ends, Claude reports each Job's result, the total cost and the changed files.
   - On a failure, it explains the cause from the evidence.
   - It does not fix or rerun anything itself. You choose the next step: revise the Intent with `/intent`, fix the workspace, or run again.

## Use it from the shell

```sh
cd path/to/workspace
small-factory run \
  --flow ~/dev/small-factory/flows/initial.yaml \
  --intent ~/dev/intents/<slug>.md \
  --workspace .
```

The Run prints one line per Job and exits with a code:

| Exit code | Meaning |
| --- | --- |
| `0` | Every Job passed; the change is verified against the Intent |
| `1` | A Job completed with Outcome `fail` (failing tests, low coverage, or `/verify` found an unmet requirement) |
| `2` | Runner failure: the agent crashed, timed out, or returned no valid result, or the Intent was modified |
| `3` | Invalid input; no Run was created |
| `130` | Interrupted (Ctrl+C or SIGTERM); the interruption is recorded |

| Option | Default | Meaning |
| --- | --- | --- |
| `--flow` | (required) | Flow definition (YAML). Agentic prompts are read from `<flow dir>/actions/<name>.md`. |
| `--intent` | (required) | The Intent artifact (Markdown). It is copied into the Run and must not change during it. |
| `--workspace` | (required) | The project directory the agents work in. |
| `--runs-dir` | `.small-factory/runs` under the current directory | Where Run records go. |
| `--harness` | `claude` | Claude Code executable. |

Without installing, run `dotnet run --project ~/dev/small-factory/src/SmallFactory -- run ...`.

### Try the demo

The demo is a seed .NET workspace with a `Slug.From` Intent. Copy it first, because the Run changes the workspace.

```sh
cd ~/dev/small-factory
cp -R samples/demo /tmp/sf-demo
small-factory run --flow flows/initial.yaml --intent samples/demo-intent.md --workspace /tmp/sf-demo
```

A Run of this demo completed with `pass` in under a minute (about $0.35 of agent usage).

## What a Run leaves behind

Use these files to understand a Run, especially one that failed. Start with `run.yaml`, then open the failing Job's `result.md`.

```
.small-factory/runs/<run-id>/
  run.yaml          Run record: status, Outcome, and each Job's result
  journal.jsonl     append-only event log; enough on its own to explain the Run
  intent.md         copy of the Intent
  jobs/<n>-<action>/
    prompt.md, harness-output.json, stderr.txt   (agentic)
    command-output.txt, coverage.cobertura.xml   (CheckTests)
    result.md, changes.md
```

## Development

```sh
dotnet build
dotnet test                                   # hermetic: uses a fake harness, never the real claude
dotnet test --collect:"XPlat Code Coverage"   # coverage (cobertura in TestResults/)
```

## Layout

- `src/SmallFactory/`: the CLI, Flow Engine and Runners (all Claude Code details are in `AgenticRunner`)
- `tests/SmallFactory.Tests/`: tests against fake harnesses (hermetic; they never call the real `claude`)
- `flows/initial.yaml` and `flows/actions/*.md`: the Flow and the prompts sent to the agent
- `samples/`: the demo workspace and Intent

## Docs

- [docs/cli.md](docs/cli.md): full reference for schemas, the Journal, the coverage threshold, the harness invocation and limitations
- [docs/ubiquitous-language.md](docs/ubiquitous-language.md): vocabulary (Flow, Run, Job, Runner, Outcome, …)
- [docs/roadmap.md](docs/roadmap.md): scope and what may come next
