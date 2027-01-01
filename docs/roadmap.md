# Roadmap

## Guiding principle

A generic "work factory" that provides maximum expressiveness with minimum concept count. Should therefore feel and be *simple* - that mythic quality where it feels right, is easy to use, and quick to explain. This makes simple-graph both easy to reason about and use, but also makes it a great teaching example of factory and graph engineering concepts.

Keep the runnable code-change examples current as the factory evolves. Their order and purpose are described in the [teaching goal](teaching-goal.md).

## Milestone 1 · The factory improves itself — Done

Build the smallest factory capable of making a **verified improvement to itself**. Given an agreed Intent and a Flow, small-graph can produce a tested, verified change to its own code or leave clear evidence of where it stopped.

A few MacBook Runs show what that made possible:

- `20261130T045608Z-afbf` added defective-test recovery to `code-change-v4`. A [separate dogfood Run](dogfood-v4.md) showed the Flow diagnosing a defect, repairing the test, proving RED, passing verification, and publishing after approval.
- `20261203T033545Z-f176` added the ability to answer a question and resume the same Job inside a recovery path.
- `20261205T171839Z-aaa4` added actionable recovery guidance to Open Loop proposals. On a subsequent Pi 5 failure, Phil used the printed guidance to handle it without asking another agent how to proceed.

## Milestone 2 · Onion architecture — Done

Small-graph used its own Flows to put Domain, Application, and Infrastructure into separate projects with compiler-enforced dependency direction. Run `20261205T051335Z-deea` removed the temporary migration checks and kept the assembly-reference guards. The agent port subsequently supported Claude Code, OpenCode, and Codex behind the same runner. The original slice history is available with `git show 9bc529a:docs/onion-migration.md`.

## Milestone 3 · Durable, outcome-driven execution — Next

A code-change Run can recover from a failed verification, pause when repair needs an answer, survive process loss, resume the repair, and retry verification. The operator can see what happened, what still needs a decision, and what to do next.

Use [code-change-v4](../flows/code-change-v4.yaml) as the migration target from the first slice. Its recovery paths can send work back to earlier stages, and a recovered candidate needs approval before publication. Preserve both behaviors under the [execution model](small-graph-execution-model.md) adopted in [LADR-001](%20LADRs/LADR-001-outcome-driven-execution.md).

**Until Milestone 3 is complete, run the factory from the stable clone.** Make sure a pre-Milestone 3 clone exists at `~/.local/share/small-graph-stable/`, install `small-graph` from it (`scripts/install.sh` there), and pass its Flow definitions to every Run, for example `--flow ~/.local/share/small-graph-stable/flows/code-change-v4.yaml`. This checkout's Flows and engine are under construction.

### Slices

Update each row with its status and evidence as it lands. Use a Run ID or commit for completed slices. If a slice needs splitting, add rows for its follow-ups.

| # | Slice | Done when | Status | Evidence |
| --- | --- | --- | --- | --- |
| 3.1 | Settle the execution contract against v4 | Map v4's paths, including send-back, to named Sequences and outcome handlers. Agree on the Action reporting and artifact contracts, valid outcome combinations, policy target resolution, failure and jump behavior across call frames, retry and recursion bounds, and how waits resume. Identify how existing Runs and outstanding dispositions can be handled at cutover. | Done | `768a45e` |
| 3.2a | Git provider | A standalone CLI, `small-graph-git`, in `Providers/Git` performs `Commit`, `Push`, `MoveToWorktree`, `MergeToMain`, and `CleanUpWorktree`. `DeterministicRunner` launches it, and the built-in versions are gone. Its tests move with it, and it references no small-graph projects. | Done | `58aca4d` |
| 3.2b | .NET provider | A standalone CLI in `Providers` performs `CheckTests`, `CheckRed`, and `CheckTestInventory` on the same terms as the Git provider. | Done | `626e1e9` (Run `20261229T020552Z-8fc8`) |
| 3.2c | Move the Runners out of the CLI | `AgenticRunner` and `DeterministicRunner`, now without Git or .NET Actions, move to `SmallFactory.Infrastructure`, so another .NET host can run Jobs without the CLI. `IRunner` and `JobContext` stay in `SmallFactory.Application`. Argument parsing, console formatting, and exit codes stay in the CLI. | Done | `f2b6380` (Run `20261229T043616Z-2963`) |
| 3.3a | Run commands durably | `small-graph run` uses shared application operations to run script and command Actions from external definitions on a new engine, beside the old one. Validate their declared outcomes, pin the Flow and every definition and script it uses, and keep one authoritative record of the Run's continuation. After process loss between Jobs, `resume` continues the same Run. After process loss during a Job, it halts without running the Job again. | Done | `ad784fd` (Run `20261230T235133Z-3a7b`) |
| 3.3b | Add agentic Actions | The new engine runs `prompt` Actions, with a report schema built from their declared outcomes. Pin prompts and the selected harness, save the final prompt before work starts, and give Actions the Run's past reports. One Flow with a command Action and an agentic Action survives process loss between Jobs. | Done | `a639055` (Run `20261231T020438Z-9c85`) |
| 3.4a | Route outcomes and return from recovery | Resolve matching Step, Flow, and factory handlers in order, then apply the runtime defaults. Prove a cross-file recovery call returns and retries verification in the same Run. Preserve call frames, pending dispositions, and retry bounds across process loss between Steps. Show when a disposition is applied and retain its history. | Done | `cebea3a` (Run `20261231T025517Z-6624`) |
| 3.4b | Resume recovery after process loss | A repair in a cross-file recovery call raises a blocking question and pauses. A fresh process refuses to resume without an answer, then continues the same repair attempt from its handoff and answers. Preserve confinement checks, pending dispositions, and the caller’s retry budget. Return to verification in the same Run and keep the resolved disposition history visible. | Done | `30fa91e` (Run `20261231T035638Z-5b01`) |
| 3.5a | Preserve approval and `changes-folder` | The happy path publishes without approval. A recovered candidate still needs approval via the existing `handoff` + `questions` pause/resume contract, and a restart preserves the decision and its candidate and target checks. Actions with `changes-folder: true` can move the Run's working folder. Confirm approval cannot replay publication. | Done | `c7e18cf` (Run `20261231T045304Z-412f`) |
| 3.5b | Recover interrupted Jobs | After process loss during a Job, retain the candidate and record what can be established. Reconcile uncertain effects from a commit, merge, push, or cleanup before allowing a retry. | Done | `7f6dfa0` (Run `20261231T230209Z-cee5`) |
| 3.6a | Run v4's happy path on the new engine | Give the Actions needed by v4's happy path external definitions and declared outcomes, and convert v4 to Sequences. A successful Run creates a worktree, writes and builds tests, commits them, implements, checks tests and coverage, verifies, commits, merges, pushes, and cleans up. A failed Action halts without running any subsequent publication Steps. Leave recovery for the next slices and retain the old engine and other shipped Flows. | Done | `9599906` (Run `20261231T235758Z-834c`) |
| 3.6b | Add v4's recovery paths | Express v4's test rewrite, diagnosis, repair, implementation retry, and verification send-back scenarios as bounded Sequences and outcome handlers. Halt when recovery cannot safely resolve the problem. A repair can pause for a question and, after process loss and an answer, resume the same attempt and return to verification. Give the remaining recovery Actions external definitions and declared outcomes. Preserve scenarios under the execution contract, not necessarily the old retry counts or confinement rules. | Done | `e39476b` (Run `20270101T013416Z-81d4`) |
| 3.6c | Restore approval before publication | A clean v4 Run publishes without approval. A recovered candidate pauses for approval before publication and publishes only with a valid recorded approval. Preserve the candidate and target checks across restart, and confirm resuming cannot replay publication. | Done | `a3276a8` (Run `20270101T034026Z-0e25`) |
| 3.6d | Dogfood v4 and compare the models | Dogfood v4 on the new engine: verification fails, nested repair asks a question, the process is lost, an answer arrives, repair resumes, verification retries, and the Run completes. Confirm outstanding dispositions survive and resolve. Record the evidence and compare YAML footprint, author-visible concepts, kernel special cases, and operator intervention with the old model. | Done | Run `20270101T043747Z-8434`; [evidence](dogfood-v4-new-engine.md) |
| 3.6e | Migrate the other shipped Flows | Give remaining existing Actions external definitions and declared outcomes, and migrate the other shipped Flows to the new engine. Keep code-change v1–v4 runnable in teaching order, with each focused on its intended capability. Update affected Flow documentation and teaching material. | Done | `49f5784` (Run `20270101T045853Z-6cb0`) |
| 3.6f | Preserve Open Loop guidance | Shipped Actions provide guidance that prints when a Run halts or pauses on the relevant outcome. `loops propose` retains agent-generated recommendations for legacy Open Loops without the hard-coded Git and coding recovery recipe. Cross-run dispositions do not need a separate Open Loop identity. | Done | `d8db08c` (Run `20270101T060207Z-a30f`) |
| 3.6g-1 | Refuse legacy Runs and document cutover | Document finishing or abandoning waiting Runs and closing Open Loops with the `pre-sequences` tag on every machine before installing the new version (`docs/cutover-pre-sequences.md`). Leave old Run records untouched as history; refuse `resume`, `approve`, and `retry` on them and name the `pre-sequences` tag to use instead. | Done | `77192b4` (Run `20270101T162643Z-b40a`) |
| 3.6g-2 | Retire legacy engine, routing, built-in Actions, and `approve` | Remove the old engine, `steps:` and old recovery syntax, RulesEngine routing and package, and `approve`; require `sequences:` on `small-graph run`. Remove built-in Action names and remaining Git and coding knowledge from the kernel, including `GitCommands`, legacy runners, Flow loader, and unused `RunRecord` / `IRunStore` members while keeping `small-graph loops` working. Also remove all `flows/*.policy.json` files and the legacy fixture snapshots (`tests/SmallFactory.Tests/Fixtures/legacy-v1-v3/` and `legacy-v4/`). | Done | `8b22690` (Run `20270101T171014Z-6802`) |
| 3.6g-3 | Update documentation for cutover | Update documentation for the single supported execution model and tag the last pre-sequences release manually on cutover. | Planned | — |

## Milestone 4 · Submit work and walk away — Planned

Submit work, walk away, and return to a verified result or a specific decision that needs you. While work is running or waiting for your input, do a **drive-by ask** and know it has been captured. Each ask should be easy to find again, with a clear indication of whether it needs clarification, is queued, is running, is waiting on something, or has a result.

A short ask can be saved for clarification. Work with an agreed Intent and selected Flow can be queued for execution. One worker is enough to prove the experience. A Run waiting for an answer, approval, or available budget yields the worker so other eligible work can make progress.

### Slices

| # | Slice | Done when | Status | Evidence |
| --- | --- | --- | --- | --- |
| 4.1 | Accept drive-by asks | From a second CLI session, capture a short ask or enqueue an agreed Intent and Flow while another Run is active. Return a durable reference immediately and show what's queued or needs clarification after restart. | Planned | — |
| 4.2 | Dispatch ready Jobs | A single worker can claim a ready Job, use the same application operations as the foreground CLI, and yield when a Run waits. Return structured state and results. Make competing claims safe and reserve exclusive access to the target checkout for publication. Preserve recovery, send-back, questions, and approvals. | Planned | — |
| 4.3 | Check shared budgets before dispatch | Check the constraint used by the selected agentic Job. Default to one active Job per shared budget. Show why a Job is held, recheck it when appropriate, and allow eligible work on another budget. Record harness, model, budget source, and reported usage per Attempt. | Planned | — |
| 4.4 | Prove unattended operation | Submit one Run on a real timer and one by hand. Restart the worker with work outstanding. Show that a Run waiting on you doesn't prevent eligible work from advancing and that you can recover the result or decision for each ask. | Planned | — |

### How callers share the runtime

```mermaid
flowchart TD
    CLI["Foreground CLI"] --> App["Application operations"]
    Worker["Dispatcher worker"] --> App
    Clients["PWA and OpenClaw later"] --> API["API host"]
    Events["Event Hubs later"] --> Function["Azure Function trigger"]
    Function --> API
    API --> App
    App --> State["Durable Run and queue state"]
    App --> Engine["Execution runtime"]
    Engine --> State
    Engine --> Definitions["Pinned definitions"]
    Engine --> Adapters["Action adapters"]
    Adapters --> Implementations["Provider CLIs, scripts, commands, and agent harnesses"]
```

The foreground CLI and the dispatcher worker use the same application operations to advance Runs. The runtime resolves pinned definitions and invokes Actions through adapters. The PWA, OpenClaw adapter, and example Azure Function submit work or act on Runs through a host. Clients that handle operator decisions can submit answers and approvals through that same boundary. The boxes describe responsibilities and can share a process.

Define Actions and their outcomes outside the runtime. Providers are standalone CLIs that small-graph launches as commands, such as the Git and .NET providers in `Providers`. They can be written in any language and depend only on the Action contract. Add a plugin mechanism when a concrete extension needs one. SolidCraft is a candidate for the first plugin. The lid rack is an earlier, independent experiment using the SolidCraft MCP server directly from an agent.

## Keep near the work

- Record the decisions about continuation, claims, and Action extensibility in short ADRs as they land. Add a root-level map that points readers and agents to the code and tests for the factory's primitives.
- Teach Intent drafting to check whether existing primitives can express the change. Record whether a change is reversible and what reversal would take. Use real Runs to decide whether that judgment should drive a publication approval. Keep deployment of a new factory version a separate decision from verification.
- Pay down the storage seam as durability needs it. Today the run store exposes file paths, raw Journal lines, and XML loading. Revisit typed Run states, YAML validation placement, and filesystem cleanup when the work touches those areas.
- Keep recovery instructions copyable and grounded in recorded evidence. Share proposal and recovery guidance through application operations when a second caller needs them. Bring those same details into an operator inbox when questions, approvals, and Open Loops need a shared view.

## Potential later milestones

- **Manual splitting and one Desk.** Link follow-up Runs, each with its own Intent and verification. Start with the [Architecture Desk](architecture-desk.md), give it standing guidance, and let it recommend decisions or splits with evidence. Add Desk coordination and delegated authority as recurring cases earn them.
- **Operator PWA.** Submit or capture asks, review evidence, answer questions, and approve from a phone. Explore passkey-based access to Pi-hosted operations, including how interactive access should authorize use of secrets on the Pi.
- **OpenClaw iOS and other callers.** Use the same application operations through the appropriate host. Explore locked-phone voice separately from the operator inbox. Add event-driven intake when there is a real source of work.
- **Resource governance.** Use measured usage to add allocations, per-Action harness and model preferences, and fallbacks. Try parallel Jobs within a Run once a Flow has independent work and admission can respect both budget and workspace constraints.
- **Action plugins and the first CAD Flow.** Use the lid-rack experiment to identify the smallest useful plugin contract. Apply it to a parameterized part with a dimensioned Intent, native design artifact, printable export, and fit checks. Let that trial inform broader MCP configuration.
- **A learning loop.** Periodically use Journal evidence to propose improvements to Flows or the factory. Scan the code and docs for friction an agent would encounter, and propose a concrete fix with evidence.
- **Flow-aware Intents.** Let `/intent` read the Flow it recommends for a Run and write the exact values that Flow needs into a structured part of the Intent, for the kernel to supply as Action parameters. Consider it when a Flow repeatedly needs exact values that differ for each Run. Until then, Actions read the Intent themselves or use an Artifact from an earlier agentic Step.
- **Run composition and Project coordination.** Coordinate separately tracked Runs and automate child Runs when manual splitting exposes recurring dependencies worth tracking.
- **Chief of Staff.** Help the operator manage priorities, commitments, delegation, and follow-up once the system can gather and surface dependable evidence about outstanding work.
