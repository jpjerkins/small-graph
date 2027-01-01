# Dogfooding `code-change-v4` on the new engine (slice 3.6d)

> Historical record. Since slices 3.6g-1 and 3.6g-2 the legacy engine, `approve` and the need for the stable clone are gone; present-tense statements below describe the time of the Run.

The new-engine counterpart to [dogfood-v4.md](dogfood-v4.md), and the validation
exercise named in [LADR-001](%20LADRs/LADR-001-outcome-driven-execution.md).
Run on 2027-01-01 against this checkout's engine (`flows/code-change-v4.yaml`,
`sequences:` form) — not the installed stable `small-graph`, which is untouched.
The installed factory still comes from `~/.local/share/small-graph-stable/`
until the 3.6g cutover.

## Setup

A fresh copy of the dogfood fixture (`samples/dogfood/fixture`, naive
`Slug.From`) and Intent (`samples/dogfood/intent.md`) in
`~/dev/small-graph-dogfood/36d-20270101T043736Z/` (`origin.git`, `work`, `runs/`).
The engine, Git provider, and .NET provider were published from this checkout
to a scratch bin directory put first on `PATH`; every phase ran as its own OS
process via `small-graph run|resume ... --runs-dir <scenario>/runs`.

Agentic Actions were driven by a **scripted `--harness`**
([`samples/dogfood/harness-36d.sh`](../samples/dogfood/harness-36d.sh)) so the
path is deterministic. Everything else was real: Git worktrees/commits/merge/
push/cleanup through `small-graph-git`, `dotnet build`, real `dotnet test`
with coverage through `small-graph-dotnet`, and `CheckRed` judging a real TRX
produced against the red-tests commit.

| Scripted Action | Outcome(s) | Real effect |
| --- | --- | --- |
| `/write-tests-v2` | `pass` | Writes `SlugHardeningTests`, including the defective `From_TrimsEdges` expecting `"-hello-"` |
| `/pass-tests-v2` (1st) | `pass` | Writes a slug implementation that satisfies the defective test (collapses separator runs, keeps edge hyphens) |
| `/verify-v2` (1st) | `test-defect` | — (scripted verdict; the test contradicts Intent requirement 3) |
| `/diagnose-test-failure` | `test-defect` | Outputs `test-name`/`expected-failure` for `CheckRed` |
| `/repair-tests` (1st) | `blocked` (paused) | Writes `handoff.md` + `questions.yaml`, then stops |
| `/repair-tests` (resumed) | `pass` | Fixes the expectation to `"hello"` |
| `/pass-tests-v2` (2nd, in repair) | `pass` | Rewrites the implementation correctly (classifies the original input, trims edge hyphens) |
| `/verify-v2` (retry) | `pass` | — |

## Run `20270101T043747Z-8434`

Action trace (from `attempt.ended` Journal events):

```
MoveToWorktree WriteTests BuildTests Commit PassTests CheckTests Verify
DiagnoseTestFailure RepairTests CheckRed PassTests CheckTests Verify
Commit ApproveIfRecovered MergeToMain Push CleanUpWorktree
```

Decisive events, in order:

1. `Verify: test-defect → call diagnose-and-check, then retry`, then
   `handler.called` for `Verify`/`test-defect`, and nested
   `DiagnoseTestFailure: test-defect → call repair-tests, then next`.
2. `RepairTests` attempt 1 `attempt.paused` (`blocked`, artifacts
   `handoff`+`questions`), `run.paused`. The `run` process exited.
3. Fresh process: `small-graph resume …` with no answer →
   `resume.refused` ("blocking question q1 has no complete answer"), exit 1,
   Run still `paused`. This is the process-loss point: nothing was in memory
   between phases.
4. Answered q1 in the editable `questions.yaml`
   (`answer: ANSWER-hello-36d, answered_by: Phil`); fresh `resume` →
   `run.resumed`, `attempt.resumed` for `RepairTests` **attempt 1** (same
   attempt). The resumed prompt contains both the handoff text and the answer.
5. `RepairTests: pass`, `CheckRed: red-confirmed` (real TRX:
   `From_TrimsEdges` failed against the red commit with
   `Expected: "hello"`), `PassTests: pass` (correct implementation),
   `handler.applied` for `DiagnoseTestFailure`/`test-defect`,
   `CheckTests: passed` (real coverage, line-rate 1.0 in this fixture),
   `handler.applied` for `Verify`/`test-defect` (`then: retry`),
   `Verify` attempt 2: `pass`, `Commit: committed`.
6. `ApproveIfRecovered` paused (`approval-required`): the recovered candidate
   needed approval before publication. At that point `main` and `origin/main`
   were still the baseline `d485b11`; the worktree sat at the candidate.
7. Answered the approval question (`approve`) and resumed in a fresh process:
   `ApproveIfRecovered: approved → MergeToMain → Push → CleanUpWorktree`,
   `run.completed`, exit 0.

End-state checks:

- `run.yaml` status `completed`; `main == origin/main == 1de0d39` (merge of
  `443abef`); worktree and branch removed (`git worktree list` shows only the
  main checkout).
- Exactly one `merged` and one `pushed` outcome in the Journal.
- `small-graph resume` on the completed Run is refused
  ("the Run is completed", exit 1) — publication cannot replay.
- Both outstanding dispositions (`DiagnoseTestFailure → next`,
  `Verify → retry`) survived the pause/process loss and show as
  `handler.applied` after resume, before the retried `Verify`.

## Comparison with the old model

Old model = the v4 in the stable clone (`flows/code-change-v4.yaml` +
`code-change-v4.policy.json`, the same shape kept as
`tests/SmallFactory.Tests/Fixtures/legacy-v4/`). New model = this checkout's
`flows/code-change-v4.yaml` + `actions/*.yaml`.

| Dimension | Old model | New model |
| --- | --- | --- |
| YAML footprint | 58-line Flow (incl. `recovery:`) + 21-line policy JSON = 79 lines, but routing logic also hides in policy expressions | 53-line Flow + 89 lines across 14 `actions/*.yaml` files = 142 lines. The action files are shared by every Flow that uses them and also carry the command/prompt/parameters the old kernel had built in, so the Flow itself is smaller than the whole old surface |
| Author-visible concepts | `steps:` with inline `action`/`id`/`route_on`/`command`/`coverage_dir`/`only_after_recovery`; separate `recovery:` workflows with `return_to`; a second language — RulesEngine policy expressions (`action == "/verify-v2" && outcome == "fail" && reason == "test_defect"`); separate `approve` command | `sequences:` of named Action references; routing inline as `on: <outcome>: {call: <sequence>, then: next\|retry}`; outcomes, result/state, artifacts and outputs declared per Action in `actions/*.yaml`; one `resume` command for questions and approvals |
| Kernel special cases | Kernel knows the Git commands, `CheckTests`/`CheckRed`/`CheckCommand` semantics, `AwaitApproval` + `only_after_recovery`, and routes recovery via `RulesEngineRouter` (`GitCommands`, `FlowActions`) | On the v4 path the kernel sees only generic prompt/command/script Actions: Git and .NET checks are standalone provider CLIs (`Providers/Git`, `Providers/DotNet`), `BuildTests` is plain `command: dotnet build`, approval is the `scripts/approve-if-recovered.sh` script Action. (The legacy engine still exists beside the new one until 3.6g removes it.) |
| Operator intervention | After a recovered Run, one out-of-band `small-graph approve <run-id>`; question pauses used the same editable-questions mechanism but approval was its own verb/state (`awaiting_approval`) | Two answered pauses in this scenario — the repair question, then the publication approval — both answered by editing the printed `questions.yaml` and running the same `resume`. One extra explicit decision (the repair genuinely needed one), and no separate approval verb: `approve` is refused for durable (format 2) Runs |

## Caveats

- The agent verdicts were scripted, so this proves the engine, providers,
  durability, and disposition handling on the exact LADR-001 path — not LLM
  behaviour. A real-agent rerun (the `docs/dogfood-v4.md` style) remains
  possible but is not deterministic.
- Process loss here is process exit between phases (including a refused
  resume), proven across fresh CLI processes. Mid-Job loss is slice 3.5b's
  territory, not re-proven here.
- The fixture is tiny: coverage line-rate 1.0 says nothing about larger
  codebases. Cost was zero (no agent calls).
- Other shipped Flows still run on the old engine; migrating them is 3.6e,
  and removing the old engine is 3.6g.
