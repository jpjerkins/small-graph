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

## Milestone 3 · Durable, outcome-driven execution — Done

A code-change Run can recover from a failed verification, pause when repair needs an answer, survive process loss, resume the repair, and retry verification. The operator can see what happened, what still needs a decision, and what to do next.

One durable engine runs everything. The execution contract was settled against v4 first ([execution model](small-graph-execution-model.md), [LADR-001](%20LADRs/LADR-001-outcome-driven-execution.md)): Sequences and declared outcomes carry control flow; definitions, prompts, and scripts are pinned when the Run starts; reported outcomes route through Step, Flow, and factory handlers in order, with runtime defaults; cross-file calls return to their caller with budgets and dispositions intact, even across process loss. Between Jobs, `resume` continues the same Run; during a Job, the Run halts and reconciles uncertain effects from a commit, merge, push, or cleanup before anyone retries it. Agentic and deterministic Actions share the engine behind the Action contract; providers are standalone CLIs that reference no small-graph projects (the Git and .NET Actions were extracted to them). Recovery can send work back and return to verification in the same Run; a recovered candidate always pauses for publication approval, the decision survives restart, and resuming cannot replay publication. v4 runs on the new engine end to end ([dogfood evidence](dogfood-v4-new-engine.md)), and the other shipped Flows use it too. The legacy engine — old routing, built-in Actions, `approve`, the policy files — is gone; Runs from before the cutover are refused with a `pre-sequences` tag ([cutover](cutover-pre-sequences.md)). The slice-by-slice history lives in this file's git history.

## Milestone 4 · Submit work and walk away — Planned

Submit work, walk away, and return to a verified result or a specific decision that needs you. While work is running or waiting for your input, do a **drive-by ask** and know it has been captured. Each ask should be easy to find again, with a clear indication of whether it needs clarification, is queued, is running, is waiting on something, or has a result.

A short ask can be saved for clarification. Work with an agreed Intent and selected Flow can be queued for execution. One worker is enough to prove the experience. A Run waiting for an answer, approval, or available budget yields the worker so other eligible work can make progress. Work that an agreed split produced shows its progress in the target repo's own roadmap, joined to the factory's state by ID; see [Repo-level visibility](#repo-level-visibility).

### Slices

| # | Slice | Done when | Status | Evidence |
| --- | --- | --- | --- | --- |
| 4.1 | Accept drive-by asks | From a second CLI session, capture a short ask or enqueue an agreed Intent and Flow while another Run is active. Return a durable reference immediately and show what's queued or needs clarification after restart. If the target repo has a YAML roadmap, the enqueue command writes `queued` to it, only after the enqueue succeeds. | Planned | — |
| 4.2 | Dispatch ready Jobs | A single worker can claim a ready Job, use the same application operations as the foreground CLI, and yield when a Run waits. Return structured state and results. Make competing claims safe and reserve exclusive access to the target checkout for publication. Preserve recovery, send-back, questions, and approvals. One lock per target repo covers publication, taken by both the worker and the foreground CLI. Open risk: `main` can move between `Verify` and merge. | Planned | — |
| 4.3 | Check shared budgets before dispatch | Check the constraint used by the selected agentic Job. Default to one active Job per shared budget. Show why a Job is held, recheck it when appropriate, and allow eligible work on another budget. Record harness, model, budget source, and reported usage per Attempt. | Planned | — |
| 4.4 | Prove unattended operation | Submit one Run on a real timer and one by hand. Restart the worker with work outstanding. Show that a Run waiting on you doesn't prevent eligible work from advancing and that you can recover the result or decision for each ask. A Run halted by a restart shows that it needs you, with the reason and a copyable command. If it halted during publication, only publication to that repo is held, derived from the Run record. No automatic retry. | Planned | — |
| 4.5 | Track an agreed split in the target repo | A split agreed in a design or `/intent` session leaves the target repo a YAML roadmap of its outstanding asks: plan fields plus IDs (ask, Intent, runs), created when absent, markdown roadmaps left alone, and only with the owner's yes. Capture in the factory stays terse; the plan's words live in the repo. `/intent` and the target repo's `CLAUDE.md`/`AGENTS.md` say to check statuses before editing the roadmap, or an Intent or Flow it refers to. | Planned | — |
| 4.6 | Query a repo's asks as YAML | `small-graph asks --workspace <path> --format yaml` reports just that repo's outstanding items with their statuses and durable references, in stable YAML that deterministic code can round-trip. | Planned | — |
| 4.7 | Sync the repo roadmap from within the Flows | A final script action in each `-v4` coding flow — `code-change-v4`, `cleanup-v4`, `refactor-v4`, `reorganize-v4` — after `CleanUpWorktree`, refreshes only the code-owned fields of the repo's YAML roadmap (status, run IDs, evidence, `synced_at`); if the target repo has no roadmap, it reports complete and changes nothing. Deterministic and one-way: plan fields and hand edits are untouched, and failure leaves an honest stale snapshot, never a corrupt one. Builds on 4.6; also runs on demand. Open consideration for Phil before building: who commits the synced file (action commits/pushes itself vs leaves the repo dirty), and whether the step moves back before `CleanUpWorktree` — possibly back to between `Push` and `CleanUpWorktree`. Also open: paused, failed, and halted Runs never reach this final step, so their status goes stale until synced on demand; and the `queued` write from 4.1 dirties the checkout, so it belongs to the same commit question. | Planned | — |

### Repo-level visibility

A split ask owes its repo a plan, not a place in factory storage. The target repo's roadmap is a list of that repo's outstanding asks — verbose enough to plan, far short of an approved Intent. Factory state stays the source of truth for execution; the repo YAML is the source of truth for the plan (titles, done-when, order, notes, self-contained, so a fresh clone still describes the remaining work). The two are joined by IDs, never copies. Status is derived from factory state, one way only (factory → repo): code owns the status, run IDs, evidence, and a `synced_at` stamp; humans and agents own the plan text. YAML keeps the file round-trippable by deterministic code while staying agent- and human-readable — the same reason the factory's own Flows and Run records are YAML. Existing markdown roadmaps (this file included) are not rewritten; the YAML roadmap appears only for splits agreed in a session, with the owner's consent. How `/intent` proposes, scopes, and records the split is derived from these principles, not recorded here.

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
