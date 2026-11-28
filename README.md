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
- [Claude Code](https://claude.com/claude-code) installed and logged in (`claude` on `PATH`). It is only needed for real Runs; the test suite uses a fake harness.
- macOS or Linux (process handling uses `/bin/sh`)

## Build and test

```sh
dotnet build
dotnet test
dotnet test --collect:"XPlat Code Coverage"   # coverage (cobertura in TestResults/)
```

## Install

```sh
scripts/install.sh
```

Publishes to `~/.local/share/small-factory` and links `~/.local/bin/small-factory` (make sure that is on your `PATH`). Override with `PREFIX=...` and `BIN_DIR=...`. Re-run to update. Remove with `rm -rf ~/.local/share/small-factory ~/.local/bin/small-factory`.

## Run

```sh
small-factory run \
  --flow flows/initial.yaml \
  --intent path/to/intent.md \
  --workspace path/to/workspace
```

Without installing, use `dotnet run --project src/SmallFactory -- run ...` instead.

| Option | Default | Meaning |
| --- | --- | --- |
| `--flow` | (required) | Flow definition (YAML). Agentic prompts are read from `<flow dir>/actions/<name>.md`. |
| `--intent` | (required) | The Intent artifact (Markdown). It is copied into the Run and must not change during it. |
| `--workspace` | (required) | Directory the agent works in. The shipped Flow's `CheckTests` expects a .NET solution with `coverlet.collector` in its test project. |
| `--runs-dir` | `.small-factory/runs` | Where Run records go. |
| `--harness` | `claude` | Claude Code executable. |

Exit codes: `0` pass, `1` a Job completed with Outcome `fail`, `2` Runner failure, `3` invalid input, `130` interrupted (Ctrl+C or SIGTERM).

### Try the demo

The demo is a seed .NET workspace with a `Slug.From` Intent. Copy it first, because the Run changes the workspace.

```sh
cp -R samples/demo /tmp/sf-demo
small-factory run \
  --flow flows/initial.yaml --intent samples/demo-intent.md --workspace /tmp/sf-demo
```

A Run of this demo completed with `pass` in under a minute (about $0.35 of agent usage).

### From a Claude Code session

Two skills in `skills/` cover the whole path. Install them by symlink:

```sh
ln -s "$PWD/skills/intent" ~/.claude/skills/intent
ln -s "$PWD/skills/factory-run" ~/.claude/skills/factory-run
```

1. In a session in the target workspace, run `/intent <goal>`. Claude questions the goal until you agree on testable requirements, then writes the Intent to `~/dev/intents/<slug>.md`. An agreed Intent is never overwritten: a change becomes `<slug>-r2.md`.
2. Run `/factory-run ~/dev/intents/<slug>.md`. Claude checks the workspace, starts the Run in the background, and reports each Job's result, the cost and the changed files. On a failure it points to the evidence. It never fixes or reruns anything on its own.

## What a Run leaves behind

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

## Layout

- `src/SmallFactory/`: the CLI, Flow Engine and Runners (all Claude Code details are in `AgenticRunner`)
- `tests/SmallFactory.Tests/`: tests against fake harnesses (hermetic; they never call the real `claude`)
- `flows/initial.yaml` and `flows/actions/*.md`: the Flow and the prompts sent to the agent
- `samples/`: the demo workspace and Intent

## Docs

- [docs/cli.md](docs/cli.md): full reference for schemas, the Journal, the coverage threshold, the harness invocation and limitations
- [docs/ubiquitous-language.md](docs/ubiquitous-language.md): vocabulary (Flow, Run, Job, Runner, Outcome, …)
- [docs/roadmap.md](docs/roadmap.md): scope and what may come next
