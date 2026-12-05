# Roadmap

## Guiding principle

A generic "work factory" that provides maximum expressiveness with minimum concept count. Should therefore feel and be *simple* - that mythic quality where it feels right, is easy to use, and quick to explain. This makes simple-graph both easy to reason about and use, but also makes it a great teaching example of factory and graph engineering concepts.

## Milestone 1 · The factory improves itself — Done

Build the smallest factory capable of making a **verified improvement to itself**. Given an agreed Intent and a Flow, small-graph can produce a tested, verified change to its own code or leave clear evidence of where it stopped.

A few MacBook Runs show what that made possible:

- `20261130T045608Z-afbf` added defective-test recovery to `code-change-v4`. A [separate dogfood Run](dogfood-v4.md) showed the Flow diagnosing a defect, repairing the test, proving RED, passing verification, and publishing after approval.
- `20261203T033545Z-f176` added the ability to answer a question and resume the same Job inside a recovery path.
- `20261205T171839Z-aaa4` added actionable recovery guidance to Open Loop proposals. On a subsequent Pi 5 failure, Phil used the printed guidance to handle it without asking another agent how to proceed.

## Milestone 2 · Onion architecture — Done

Small-graph used its own Flows to put Domain, Application, and Infrastructure into separate projects with compiler-enforced dependency direction. Run `20261205T051335Z-deea` removed the temporary migration checks and kept the assembly-reference guards. The agent port subsequently supported Claude Code, OpenCode, and Codex behind the same runner. The original slice history is available with `git show 9bc529a:docs/onion-migration.md`.

## Milestone 3 · Submit work and walk away — Next

Submit work, walk away, and return to a verified result or a specific decision that needs you. While work is running or waiting for your input, do a **drive-by ask** and know it has been captured. Each ask should be easy to find again, with a clear indication of whether it needs clarification, is queued, is running, is waiting on something, or has a result.

A short ask can be saved for clarification. Work with an agreed Intent and selected Flow can be queued for execution. One worker is enough to prove the experience. A Run waiting for an answer, approval, or available budget yields the worker so other eligible work can make progress.

### Slices

Update each row with its status and evidence as it lands. Use a Run ID or commit for completed slices. If a slice needs splitting, add rows for its follow-ups.

| # | Slice | Done when | Status | Evidence |
| --- | --- | --- | --- | --- |
| 3.1 | Resume at a Job boundary | After process loss between Jobs, an explicit restart continues the same Run from its recorded position. Prove it on the main path and inside recovery. Pin the execution inputs that determine what runs next, including the Flow, policy, prompts, and harness selection. Give continuation one authoritative persisted record. | Planned | — |
| 3.2 | Recover an in-flight Job | After process loss during a Job, the factory records what it can establish and preserves the candidate. Reconcile side effects such as a commit, merge, push, or cleanup before allowing a retry. Surface uncertain effects and their evidence for review. | Planned | — |
| 3.3 | Use the same continuation for waits | Question answers and approvals use the same continuation path. Preserve recovery counters, confinement checks, candidate and target validation, and the current approval policy. Prove that a restart around a wait preserves the decision and that approval can't replay publication. | Planned | — |
| 3.4 | Share execution with the CLI | Move built-in Action implementations behind a library entry point. Extract the application operations the dispatcher needs and return structured state and results. Keep flags, text formatting, and exit codes in the CLI. Share proposal and recovery guidance when a second caller needs them. | Planned | — |
| 3.5 | Accept drive-by asks | From a second CLI session, capture a short ask or enqueue an agreed Intent and Flow while another Run is active. Return a durable reference immediately and show what's queued or needs clarification after restart. | Planned | — |
| 3.6 | Dispatch ready Jobs | A single worker can claim a ready Job, use the same execution path as the foreground CLI, and yield when a Run waits. Make competing claims safe and reserve exclusive access to the target checkout for publication. Preserve recovery, send-back, questions, and approvals. | Planned | — |
| 3.7 | Check shared budgets before dispatch | Check the constraint used by the selected agentic Job. Default to one active Job per shared budget. Show why a Job is held, recheck it when appropriate, and allow eligible work on another budget. Record harness, model, budget source, and reported usage per Attempt. | Planned | — |
| 3.8 | Prove unattended operation | Submit one Run on a real timer and one by hand. Restart the worker with work outstanding. Show that a Run waiting on you doesn't prevent eligible work from advancing and that you can recover the result or decision for each ask. | Planned | — |

### How callers share the runtime

```mermaid
flowchart TD
    CLI["CLI today"] --> App["Application operations"]
    Clients["PWA and OpenClaw later"] --> API["API host"]
    Events["Event Hubs later"] --> Function["Azure Function trigger"]
    Function --> API
    API --> App
    App --> State["Durable Run and queue state"]
    App --> Engine["Flow engine and job dispatcher"]
    Engine --> State
    Engine --> Actions["Shared Actions library"]
    Actions --> Adapters["Git, agent harnesses, and local commands"]
```

The CLI can call the application and run Jobs in its own process today. The worker will use those same operations to advance Runs. The PWA, OpenClaw adapter, and example Azure Function submit work or act on Runs through a host. Clients that handle operator decisions can submit answers and approvals through that same boundary. The runtime owns Job dispatch and execution. The boxes describe responsibilities and can share a process.

Compile-in Actions central to small-graph. Keep their implementations reusable by any .NET host that runs Jobs. Add a plugin mechanism when a concrete extension needs one. SolidCraft is a candidate for the first plugin. The lid rack is an earlier, independent experiment using the SolidCraft MCP server directly from an agent.

### Keep near the work

- Record the decisions about continuation, claims, and Action extensibility in short ADRs as they land. Add a root-level map that points readers and agents to the code and tests for the factory's primitives.
- Teach Intent drafting to check whether existing primitives can express the change. Record whether a change is reversible and what reversal would take. Use real Runs to decide whether that judgment should drive a publication approval. Keep deployment of a new factory version a separate decision from verification.
- Pay down the storage seam as durability needs it. Today the run store exposes file paths, raw Journal lines, and XML loading. Revisit typed Run states, YAML validation placement, and filesystem cleanup when the work touches those areas.
- Keep recovery instructions copyable and grounded in recorded evidence. Bring those same details into an operator inbox when questions, approvals, and Open Loops need a shared view.

## Potential later milestones

- **Manual splitting and one Desk.** Link follow-up Runs, each with its own Intent and verification. Start with the [Architecture Desk](architecture-desk.md), give it standing guidance, and let it recommend decisions or splits with evidence. Add Foreman routing and delegated authority as recurring cases earn them.
- **Operator PWA.** Submit or capture asks, review evidence, answer questions, and approve from a phone. Explore passkey-based access to Pi-hosted operations, including how interactive access should authorize use of secrets on the Pi.
- **OpenClaw iOS and other callers.** Use the same application operations through the appropriate host. Explore locked-phone voice separately from the operator inbox. Add event-driven intake when there is a real source of work.
- **Resource governance.** Use measured usage to add allocations, per-Action harness and model preferences, and fallbacks. Try parallel Jobs within a Run once a Flow has independent work and admission can respect both budget and workspace constraints.
- **Action plugins and the first CAD Flow.** Use the lid-rack experiment to identify the smallest useful plugin contract. Apply it to a parameterized part with a dimensioned Intent, native design artifact, printable export, and fit checks. Let that trial inform broader MCP configuration.
- **A learning loop.** Periodically use Journal evidence to propose improvements to Flows or the factory. Scan the code and docs for friction an agent would encounter, and propose a concrete fix with evidence.
- **Composed Flows and Project coordination.** Reuse nested Flows and automate child Runs when manual splitting exposes recurring dependencies worth tracking.
- **Chief of Staff.** Help the operator manage priorities, commitments, delegation, and follow-up once the system can gather and surface dependable evidence about outstanding work.
