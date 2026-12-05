# Onion migration

Moves small-graph to an onion architecture, one slice at a time. Each slice is one Intent, one Run and one agent session. Intents live outside the workspace in `~/dev/intents/`.

## Goals and decisions

- **Why:** SOLID, mainly dependency inversion and single responsibility, delivered by the layering rather than a separate pass.
- **Next goal after onion:** support multiple coding agents through `IAgent` and their capacity sources. `ClaudeAgent` is the current adapter for agentic Jobs and Foreman proposals.
- **Layers are separate projects**, so the compiler enforces dependency direction: `SmallFactory.Domain`, `SmallFactory.Application` and `SmallFactory.Infrastructure`, each in its own namespace.
- **A port (interface) only where there's a second implementation.** A test fake counts.
- **Design preferences:** verbs as a concrete class over a thin port, so one fake covers everything. One exception type mapped at the Job boundary, rather than a union per call. `OneOf` unions for closed result sets such as `MergeResult`.
- **Source-scan and type-location tests** in `ArchitectureTests.cs` are migration scaffolding. Slice 6a adds the Flow that Slice 6b uses to remove them. Slice 6b keeps the assembly-reference guards.

## Slices

All numbered slices are complete on `main`.

| # | Slice | Flow | Status |
|---|---|---|---|
| 1 | Domain project: pure types moved to `SmallFactory.Domain`, plus `ArchitectureTests.cs` | refactor-v4 | **Done**, `3fcea21` (`domain-project.md`) |
| — | `CheckTestInventory` Action (enabling work) | code-change-v4 | **Done**, `0c9f4ec` (`check-test-inventory.md`) |
| — | `reorganize-v4` Flow, plus a frozen inventory gate on `refactor-v4` | hand-written | **Done**, `9848a8c` |
| — | CheckTests merges every coverage report (enabling work) | code-change-v4 | **Done**, `b3e8627` (`merge-coverage-reports.md`) |
| 2a | Git port: `IGit`, `ProcResult`, `ProcStatus` and `GitRefs` in Application; `GitCli` and `Proc` in Infrastructure. `IGit` is injected into `FlowEngine` and `JobContext` | reorganize-v4 | **Done**, `7e6c42f` (`git-port.md`) |
| 2b | Git commands: a `GitCommands` verb class over `IGit`, `GitException`, a `MergeResult` union, and one failure rule for every git call | code-change-v4 | **Done**, `9b37aaa` (`git-commands.md`). Finished by hand after CheckRed hit a Flow gap. The Intent's "approve with a deleted worktree" example is wrong: real output is `could not start git: …` |
| 3a | Run-store port: `IRunStore`, `IJournal` and the `RunRecord` classes in Application; `FileRunStore` and `Journal` in Infrastructure. `FlowEngine`, `Loops` and `Propose` go through the store, and `JobContext` carries `IJournal` | reorganize-v4 | **Done**, `a6e890e` (`run-store-port.md`) |
| 3b | Run-store evidence files: nine path-based file methods on `IRunStore` (including `LoadXml`), `JobContext` gains `IRunStore Store`, and every run-dir file call in `src/SmallFactory` goes through the store | reorganize-v4 | **Done**, `aed695e` (`run-store-evidence.md`) |
| 4a | Agent ask port: `IAgent.AskAsync(AgentRequest)` returns an `AgentReply` whose `AgentResult` is a OneOf of answered or failure cases. `AgentMode` is `EditWorkspace(dir)` or `NoTools`. The CLI wires the compiled-in `ClaudeAgent` into the agentic runner and Foreman proposal command | reorganize-v4 | **Done**, `4b59cab` (`agent-ask-port.md`) |
| 4b | Agent capacity: `IAgent` exposes `Name` and `Capacity`. `CapacityCheck` deduplicates registered sources by name, and `TokenBudgetPolicy` keys limits by source name. Codex and OpenRouter capacity sources are registered independently | reorganize-v4 | **Done**, `eaf0c64` (`agent-capacity.md`) |
| 5a | `FlowEngine` moved to Application with ports for Flow loading, recovery routing, snapshots, file reads, and answer checking. `IRunner`, `JobContext`, `Loops`, and worktree path calculation moved with it. Action names moved to Domain | reorganize-v4 | **Done**, `7b5e308` (`flow-engine-to-application.md`) |
| 5b | Tests split into a project per layer, with common fixtures in `SmallFactory.Tests.Support`. End-to-end CLI tests stayed in `SmallFactory.Tests` | reorganize-v4 | **Done**, `4d14037` (`test-projects-per-layer.md`) |
| 6a | Added `cleanup-v4`, its `/cleanup` action, and its recovery policy for Intent-authorized deletions | config-change-v1 | **Done**, `eddc18d` (`add-cleanup-v4.md`) |
| 6b | Removed source-scan and type-location tests from the four `ArchitectureTests.cs` files and preserved the assembly-reference guards | cleanup-v4 | **Done**, `562707a` (`remove-onion-migration-scaffolding-r2.md`) |
| later | Rename the `JobResult` case `Failed` to `Errored`, so it can't be confused with `Outcome.Fail`. Keep the serialized `"failed"` and `ExecStatus.Failed` until the status-union Intent | reorganize-v4 | parked |
| later | `RunRecord` status as a union | — | parked |

## Remaining architecture gaps

| Revisit when | Gap |
|---|---|
| Adding the first non-Claude agent | `AgenticRunner` still reads Claude's `subtype` from raw harness stdout when the structured answer is invalid. [Runners.cs](../src/SmallFactory/Runners.cs) |
| Adding a dispatcher or API host | The CLI executable owns the deterministic Jobs and Foreman proposal rules. Application formats operator progress in `FlowEngine` and returns CLI-oriented text and exit codes from `CapacityCheck`. [Runners.cs](../src/SmallFactory/Runners.cs) · [Propose.cs](../src/SmallFactory/Propose.cs) · [FlowEngine.cs](../src/SmallFactory.Application/FlowEngine.cs) · [CapacityCheck.cs](../src/SmallFactory.Application/CapacityCheck.cs) |
| Changing Run storage | `IRunStore` exposes absolute paths, raw Journal lines, and XML loading. `Loops` reads the Journal's JSON format directly, and `FileRunStore` serializes Application's `RunRecord` directly as YAML. [IRunStore.cs](../src/SmallFactory.Application/IRunStore.cs) · [Loops.cs](../src/SmallFactory.Application/Loops.cs) · [FileRunStore.cs](../src/SmallFactory.Infrastructure/FileRunStore.cs) |
| Adding another source for Flows or handoffs | The YAML adapters enforce workflow rules such as requiring an earlier worktree Step before a merge and preserving recorded answers across attempts. [Flow.Steps.cs](../src/SmallFactory.Infrastructure/Flow.Steps.cs) · [Questions.cs](../src/SmallFactory.Infrastructure/Questions.cs) |
| Revisiting disposable worktree cleanup | `GitCommands` uses the Git port for commands and calls `Directory.Delete` directly when Git cannot remove a disposable worktree. [GitCommands.cs](../src/SmallFactory.Application/GitCommands.cs) |

## Picking a Flow

- **reorganize-v4:** pure moves and port extraction. `/reorganize` may make only mechanical test edits, plus new test files the Intent names. `CheckTestInventory` fails the Run if any baseline test key goes missing or the `Assert.` count under `tests/` drops.
- **refactor-v4:** pure restructures. `CheckTestInventory` runs with `frozen: true`, so no tracked test file may change.
- **code-change-v4:** new behavior, tests written first. Use it whenever any message, outcome or exit code changes, because reorganize-v4 requires identical outputs.
- **Known limits:** the inventory check sets a minimum and can't prove an assert wasn't weakened, so `/verify-v2` is the backstop. Coverage can't see a production assembly that no test project loads.

## Drafting lessons

- Check which strings the tests assert before promising unchanged messages.
- Push back on size with a concrete count of call sites. Slices 2 and 3 were each split for this reason.
- A `Completed` `Reason` is a routing code that policies match on. Say "no reason" when a failure must not trigger recovery.
- Start a slice's Run only after the previous slice that touches the same files has merged.
- Commit on `main` in this workspace. The factory's `MergeToMain` fails unless `main` is checked out here.
