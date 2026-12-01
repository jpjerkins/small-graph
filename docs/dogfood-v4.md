# Dogfooding `code-change-v4`

A reproducible walkthrough of three real Runs of `flows/code-change-v4.yaml` with real Claude Code, on a small .NET fixture. Run on 2026-11-30. Each Run cost real money (about 5 agentic Jobs each).

## Setup

```sh
scripts/dogfood-setup.sh <happy|repair|escalate>
```

Each call makes a **fresh** `$DOGFOOD_ROOT/<scenario>-<UTC stamp>/` (default `~/dev/small-graph-dogfood`, refused if inside this checkout) holding `origin.git` (bare), `work` (clone with tracking `main`), `runs/`, `intent.md`, a `harness` wrapper and `COMMANDS.txt`. It checks the baseline tests pass and `main == origin/main`, then prints the two commands. v4 runs from this checkout via `dotnet run`, with explicit `--workspace`, `--runs-dir`, `--harness`:

```sh
dotnet run --project <sg>/src/SmallFactory -- run --flow <sg>/flows/code-change-v4.yaml \
  --intent <dir>/intent.md --workspace <dir>/work --runs-dir <dir>/runs --harness <dir>/harness
dotnet run --project <sg>/src/SmallFactory -- approve <run-id> --runs-dir <dir>/runs --harness <dir>/harness
```

Fixture: `samples/dogfood/fixture` (`Slug.From`, naive: lowercase and replace spaces), Intent `samples/dogfood/intent.md` (harden it into a real slug function).

- **Seeding (repair only):** `harness` wraps `claude` unchanged (`samples/dogfood/harness.sh`). The first time `/write-tests-v2` succeeds it copies `seed/SeededDefectTests.cs` into the worktree's tests, once (marker file). That is after write-tests and before pass-tests. The seeded test asserts `"-hello-"` for `"  Hello  "`; the Intent says `"hello"`.
- **Obsolete baseline (escalate only):** setup commits `obsolete/ObsoleteSlugTests.cs` before the Run. It passes on the base, but its row `"Many   Spaces"` → `"many---spaces"` contradicts the Intent's single-hyphen rule.

## Results

| Scenario | Run ID | Result |
| --- | --- | --- |
| happy | `20261130T052923Z-3b82` | `completed: pass`, merged, pushed, cleaned up |
| repair | `20261130T053021Z-f2b5` | `awaiting_approval`, then approved → `completed: pass` |
| escalate | `20261130T053307Z-01d4` | `completed: fail` at `/diagnose-test-failure`, Open Loop `loop-20261130T053307Z-01d4` |

### Happy path

Jobs: MoveToWorktree → /write-tests-v2 → /pass-tests-v2 → CheckTests (0.86 ≥ 0.80) → /verify-v2 → Commit (`6eafb2c`) → MergeToMain → Push → CleanUpWorktree. Journal has **no** `recovery.*`, `run.awaiting_approval` or `run.approved` events; `run.completed` has `outcome: pass`. `main` and `origin/main` both at the merge commit `3783ff4`; the worktree and branch are gone.

### Repair and approval

Decisive Journal events, in order:

1. `recovery.routed` rule `implementation-suspects-test`: `/pass-tests-v2` failed with `suspected_test_defect` (the seeded test).
2. `recovery.routed` rule `diagnosed-test-defect`: `/diagnose-test-failure` passed with `test_defect` and `red_check` = `Dogfood.Tests.SeededDefectTests.From_TrimsEdges` / `Expected: "hello"`.
3. `/repair-tests` changed only the assertion (`jobs/repair-tests-1-1-repair-tests/repair.diff`): `"-hello-"` → `"hello"`.
4. `CheckRed` passed: the test failed against the base with the expected message (`jobs/repair-tests-1-2-checkred/`).
5. `recovery.returned` (`return_to: implement`), then /pass-tests-v2, CheckTests (0.86), /verify-v2 and Commit (`a29c1d2`) all passed.
6. `run.awaiting_approval`: candidate `a29c1d2`, target `main @ 384153f`. Checked then: `main` and `origin/main` both still `384153f`; worktree present at `a29c1d2`.
7. `small-graph approve 20261130T053021Z-f2b5` (same Run ID) wrote `run.approved`, then MergeToMain, Push, CleanUpWorktree; `run.completed: pass`. Both `main`s at `3e41d5b`; worktree and branch removed.

### Escalation

1. `recovery.routed` rule `implementation-suspects-test` (`/pass-tests-v2`, `suspected_test_defect`).
2. `/diagnose-test-failure` failed with `baseline_test_defect`, naming `ObsoleteSlugTests.From_ExistingExamples("Many   Spaces", …)` with the reproduction (`Expected: "many---spaces"`, `Actual: "many-spaces"`).
3. `recovery.stopped`: no policy rule matches that diagnosis, so the Run stops. `run.completed` has `outcome: fail`, `loop_id`, `loop_owner: operator`, `loop_job` and `loop_evidence: jobs/diagnose-1-1-diagnose-test-failure`. There is exactly one `loop_id` in the Journal.
4. Baseline test file unmodified in the worktree (`git diff HEAD` empty for it); worktree kept with the candidate uncommitted; `main` = `origin/main` = `13d921a`.

## Telling the three apart

| Check | Passed | Awaiting approval | Stopped with Open Loop |
| --- | --- | --- | --- |
| Final stdout line | `Run <id> completed: pass` | `Run <id> awaiting approval … approve with:` | `Run <id> ended: fail at <Action> — <reason>` |
| `run.yaml` `status` | `completed` (outcome `pass`) | `awaiting_approval` | `completed` (outcome `fail`) |
| Journal | `run.completed`, no `loop_id` | `run.awaiting_approval`, no `run.completed` yet | `recovery.stopped` + `run.completed` with `loop_id` |
| Exit code | 0 | 0 | 1 |
| Git | merged, pushed, worktree gone | `main` unchanged, worktree at candidate | `main` unchanged, worktree kept |

An awaiting Run exits 0 too, so always check `run.yaml` status, not the exit code.

## Blockers found, fixed and rerun

1. **Ambiguous Intent (happy, first try, `20261130T052817Z-4cf0`).** `/verify-v2` failed the Run: lowercasing before filtering turns the Kelvin sign U+212A into `k`, which the Intent did not settle. This was a defect in my Intent, not in v4, and v4 stopped safely (`main` untouched, nothing merged). Fix: `intent.md` requirement 2 now says classification is on the **original input**. Rerun in a fresh clone passed.
2. **Obvious baseline conflict stops too early (escalate, `20261130T053159Z-82a9`).** The `/write-tests-v2` agent read the baseline test, saw it contradicted the Intent and failed the Run before any implementation. The Open Loop was correct, but the Run never reached diagnosis. A subtler baseline theory (`20261130T053226Z-12a5`) did the same: the test author found the `"Many   Spaces"` row. Fix (prompt): `flows/actions/write-tests-v2.md` now says a baseline conflict is not a blocker: leave the test, write the Intent's tests, name the suspect in the summary. Rerun in a fresh clone reached diagnosis as above.

## Follow-up evidence check

The current implementation passed all 331 tests with 97.45% line coverage. A separate `CheckRed` Flow used real VSTest TRX from a synthetic slug fixture.

| Case | Run (UTC ID) | Result |
| --- | --- | --- |
| The named regression fails with the expected assertion text | `20261201T010754Z-0ea6` | Passed |
| The named regression fails with different assertion text | `20261201T010758Z-25c6` | Stopped |
| An unrelated test emits the expected text, while the named test passes | `20261201T010801Z-02bf` | Stopped |
| The named test is absent from the TRX | `20261201T010804Z-398b` | Stopped |

Two runs of `/write-tests-v2` against the same legacy expectation exercised the stricter Intent rule with real Claude Code:

- **Unresolved, `20261201T010657Z-4b88`.** The agent named the old and proposed slug results and asked for a decision. The Run opened one Open Loop and the worktree stayed clean.
- **Explicitly settled, `20261201T010944Z-ad6f`.** The agent added new tests and left the legacy test and production code untouched. Two new assertions failed against the old implementation as expected. This run used a single-worker, offline test command after the initial probe wrote tests and timed out.

The prompt probes ended at test authoring. The earlier repair Run remains the evidence for approval and publication after recovery.

## Caveats

- Agent verdicts vary between runs; these are one sample each, not a pass rate.
- The Run agents loaded this machine's `~/CLAUDE.md` (the workspace is under the home directory). One `/pass-tests-v2` summary mentioned delegating to a `coder` agent. Keep fixtures outside any directory with project instructions you don't want applied.
- The setup's `harness` wrapper hardcodes absolute paths to this checkout.
- Out of scope, untested: new recovery categories, broader approval rules, reusing a failed Run's worktree, crash recovery after a partial push.
