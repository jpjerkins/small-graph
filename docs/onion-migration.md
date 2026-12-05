# Onion migration

Moves small-graph to an onion architecture, one slice at a time. Each slice is one Intent, one Run and one agent session. Intents live outside the workspace in `~/dev/intents/`.

## Goals and decisions

- **Why:** SOLID, mainly dependency inversion and single responsibility, delivered by the layering rather than a separate pass.
- **Next goal after onion:** an agent-plugin architecture for coding-agent support. A plugin touches both the agentic runner (`AgenticRunner`, hardwired to `claude -p`) and the capacity check (`Capacity/Readers.cs`, `CapacityCheck.Subs`). No new agents get added until the migration is done.
- **Layers are separate projects**, so the compiler enforces dependency direction: `SmallFactory.Domain`, `SmallFactory.Application` and `SmallFactory.Infrastructure`, each in its own namespace.
- **A port (interface) only where there's a second implementation.** A test fake counts.
- **Design preferences:** verbs as a concrete class over a thin port, so one fake covers everything. One exception type mapped at the Job boundary, rather than a union per call. `OneOf` unions for closed result sets such as `MergeResult`.
- **Source-scan and type-location tests** in `ArchitectureTests.cs` are migration scaffolding. Slice 6a adds the Flow that Slice 6b uses to remove them. Slice 6b keeps the assembly-reference guards.

## Slices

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
| 4a | Agent ask port: `IAgent.AskAsync(AgentRequest)` returning an `AgentReply` whose `AgentResult` is a OneOf of answered or failure cases. `AgentMode` is `EditWorkspace(dir)` or `NoTools`. `ClaudeAgent` in Infrastructure owns the `claude -p` argv and output parsing. `AgenticRunner(IAgent)` and `Propose.RunAsync(…, IAgent, …)` (method injection) keep every message. Adapters are compiled in, not runtime-loaded | reorganize-v4 | Intent agreed (`agent-ask-port.md`) |
| 4b | Agent capacity: `IAgent` gains `Name` and `Capacity`, which returns the capacity source it draws from as an `AgentCapacity : OneOfBase<IApiCapacity, ISubscriptionCapacity>` (no enum). Sources are shared instances, so Pi and OpenCode can both draw on one OpenRouter source. `CapacityCheck` reads the registered sources, deduplicated, instead of `Subs`. Codex and OpenRouter stay standalone sources until they have agent adapters. Open: how `Policy` stops hardcoding `Subs`/`PercentSubs` while its TOML sections are named per source | reorganize-v4 | todo |
| 5a | `FlowEngine` moves to Application, with ports for the dependencies it has in the CLI or Infrastructure: flow loading (`IFlowLoader`), recovery routing (`IRecoveryRouter`, with RulesEngine as the Infrastructure adapter), workspace snapshots, the intent and policy file reads, and answer checking. `IRunner`, `JobContext`, `Loops` and `WorktreeActions.PathFor` move with it, and the `FlowLoader` action-name constants move to Domain | reorganize-v4 | todo |
| 5b | Tests split into a test project per layer (Domain, Application, Infrastructure) plus a shared `SmallFactory.Tests.Support` for `TestEnv` and `ScriptedGit`. End-to-end CLI tests stay in `SmallFactory.Tests`. Start only after 5a has merged, because `FlowEngine` tests move with it | reorganize-v4 | todo |
| 6a | Add `cleanup-v4`, its `/cleanup` action and its recovery policy for Intent-authorized deletions | config-change-v1 | todo |
| 6b | Remove the source-scan and type-location tests from the four `ArchitectureTests.cs` files and preserve the assembly-reference guards. Start after 6a is on `main` so this Run can load `cleanup-v4` | cleanup-v4 | todo |
| later | Rename the `JobResult` case `Failed` to `Errored`, so it can't be confused with `Outcome.Fail`. Keep the serialized `"failed"` and `ExecStatus.Failed` until the status-union Intent | reorganize-v4 | parked |
| later | `RunRecord` status as a union | — | parked |

## Slice 4 starting points

- `AgenticRunner` in `src/SmallFactory/Runners.cs` is hardwired to `claude -p`: its arguments, JSON schema and output parsing.
- `src/SmallFactory/Capacity/Readers.cs` has `ClaudeReader`, `CodexReader` and `OpenRouterReader`. `Cli.cs` (around line 129) wires them up in a dictionary keyed by agent name.
- Agent names are also hardcoded in `CapacityCheck.Subs`, `Policy.Subs` and `Policy.PercentSubs`.
- After slice 3, `JobContext` carries `IGit`, `IJournal` and `IRunStore`, so an agent adapter can write its evidence through the store without touching `System.IO`.
- Open question: compiled-in adapters (recommended) or runtime-loaded assemblies. Settle it with the `grilling` skill before drafting. Expect a size split, as slices 2 and 3 had.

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
