---
name: factory-run
description: Start a small-graph Run on an Intent and report its result. Use on "/factory-run <intent> [workspace]" or when asked to run the small factory on an Intent.
---

# factory-run

Arguments: `<intent path> [workspace]`. Workspace defaults to the session's current directory. Accept `--flow <path>` and `--runs-dir <path>` overrides if the owner gives them. Resolve every path to absolute.

`$SMALL_GRAPH_HOME` is the installed factory root; if it is unset, use `$HOME/.local/share/small-graph`.

Reference for the CLI (options, run dir, Journal events): `$SMALL_GRAPH_HOME/docs/cli.md`.

## 1. Preflight

- Intent file and workspace must exist. If either is missing, stop and say which.
- `git -C <workspace> status --porcelain` non-empty: warn that the Run edits the workspace, so uncommitted changes will mix with the agent's. Continue.
- `git -C <workspace> check-ignore -q .small-graph/runs/x` fails (and no `--runs-dir` given): warn that Run records will land untracked in the workspace; suggest `--runs-dir <elsewhere>` or adding `.small-graph/` to `.gitignore`. Continue.
- Tell the owner: this starts real `claude -p` agent sessions that cost money (the demo cost about $0.35 and took under a minute; real work can cost much more and take up to 30 min per agentic Job). Then start it.

## 2. Start

`small-graph` must be on `PATH` (re-run `scripts/install.sh`). If `command -v small-graph` finds nothing, say so and stop.

```
small-graph run --flow <flow, default $SMALL_GRAPH_HOME/flows/code-change-v1.yaml> \
  --intent <abs intent> --workspace <abs workspace> [--runs-dir <abs dir>]
```

Run it with Bash `run_in_background: true`. Wait for the completion notification; it arrives on its own, so spend no turns polling or sleeping. Read the first output line (`Run <id> started → <run dir>`) once it appears and give the owner the Run directory.

To stop a Run on request: stop the background task. The CLI records `interrupted` and exits 130.

## 3. Report

Map the exit code: `0` pass, `1` a Job's Outcome was `fail`, `2` Runner failure (no valid Outcome), `3` invalid input (no Run created; show stderr), `130` interrupted.

Then, from the Run directory:

- `run.yaml`: one line per Job with status, outcome, and summary or reason.
- `journal.jsonl`: total cost = sum of `total_cost_usd` over `harness.result` events; changed files = `added`/`modified`/`deleted` of the last `workspace.changed` event.
- On any non-pass, read the failing Job's evidence in `jobs/<n>-<action>/` (`result.md` first, then `harness-output.json` and `stderr.txt` for agentic Jobs, `command-output.txt` for `CheckTests`) and explain the likely cause, citing the file.

The report is done when every Job has a line, the cost and changed files are shown, and any failure has a cited cause.

## 4. Next steps

The factory has no repair loop, so the Run's result stands as recorded. Offer the owner next steps (amend the Intent themselves, fix the workspace, rerun) and act only on their choice. The Intent is the owner's: leave it byte-for-byte unchanged.
