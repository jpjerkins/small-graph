# Recovery: finishing a failed Run with a tail Flow

A real Run from building small-graph itself, kept to show one lesson: **a Flow is just data, so when a Run stops partway through, you can fix the cause and finish with a Flow made of the steps it skipped.**

## What happened

1. **The Run.** On 2026-11-29, `flows/code-change-v2.yaml` ran on the Intent "Worktree Actions; split CommitPush into Commit and Push" (Run `20261129T195307Z-bbff`). At that time v2 was `/write-tests` → `/pass-tests` → `CheckTests` → `/verify` → `CommitPush`.
2. **The failure.** The agent implemented the whole Intent, but 1 of 269 tests still failed. It reported Fail rather than edit a test it wasn't allowed to change. The test was `StagingFailure_FailsAndSkipsCommit`. It checked that the command log did not contain `git commit` after `git add` failed. But git's own lock-file error message includes the words `'git commit'`, so the test failed on any machine. The bug was in the test, not the new code. The agent proved this by running the old test against the old code in a clean worktree, and it suggested the fix: assert on `$ git commit`, the logged command line.
3. **The repair.** A human-guided session applied that one-line fix to the test (see `tests/SmallFactory.Tests/GitActionTests.cs`, `Assert.DoesNotContain("$ git commit", output)`).
4. **The finish.** The work was done, so there was no point re-running `/write-tests` and `/pass-tests`. The session wrote `finish.yaml`, the last steps of v2 only, and ran it on the same Intent and workspace (Run `20261130T013628Z-53b0`). The tests passed with coverage at 0.98, `/verify` found all 19 requirements met, and the result was committed as `379dd78`.

## Why this matters

- **Failing honestly is the system working.** The agent stopped and explained rather than weakening a test to get a pass. That gave the human a precise, verified diagnosis.
- **Recovery doesn't need engine features.** There is no "resume" command. Because Flows are plain YAML, the person can choose which steps still need to run.
- **The gates still apply.** The tail Flow kept `CheckTests` and `/verify`, so the finished work passed the same checks as a normal Run, plus the human's repair.

## Files

- `finish.yaml`: the tail Flow, updated to use `Commit` and `Push`. The original used `CommitPush`, which this same Run removed.
- `actions/verify.md`: the agentic Action the Flow uses. It includes guidance for reviewing changes already present when a tail Flow starts.

## Running it yourself

Only on a workspace and Intent where the earlier steps already did the work:

```bash
small-graph run --flow samples/recovery/finish.yaml --intent <intent.md> --workspace <workspace>
```

## Finishing a `code-change-v3` Run

After repairing the original worktree, pass its Run ID to the launcher. It uses the original Intent and runs `finish-v3.yaml` to test, verify, and commit the candidate. After the Flow passes, the launcher merges locally, pushes the default branch, and removes the original worktree and branch. A failed Flow or push leaves the worktree available.

```bash
sh samples/recovery/finish-v3.sh <run-id> [claude-executable]
```
