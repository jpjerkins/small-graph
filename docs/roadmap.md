# Roadmap

## Guiding principle

Build the smallest factory capable of making a **verified improvement to itself**. Let observed deficiencies justify additional capabilities. The future items below are possibilities, not a committed sequence.

## First version: agreed scope

### Before a Run: form Intent

In an initial, human-driven agent session, the owner states a goal and invokes `/intent`. That skill clarifies and challenges the goal until it can record an agreed **Intent artifact**. The artifact is then supplied to the factory. `/intent` is **outside** the first factory-managed Flow; it does not need to open an Open Loop or use a managed interaction protocol. The factory accepts the resulting artifact regardless of how it was produced.

### During a Run: execute a small sequential Flow

| Order | Action | Category | Purpose |
| --- | --- | --- | --- |
| 1 | `/write-tests` | Agentic | Express the Intent as tests intended to establish RED. |
| 2 | `/pass-tests` | Agentic | Make the tests pass by implementing the requested behavior. |
| 3 | `CheckTests` | Deterministic | Independently run the tests and check that coverage is sufficient. The threshold remains to be specified. |
| 4 | `/verify` | Agentic | Compare the resulting changes and evidence against the original Intent artifact. |

The initial Flow ends with a verified result or a recorded failure. A failed test check or negative verification Outcome ends the Run with evidence; automatic remediation loops are outside this scope. The first Flow omits a separate REFACTOR phase.

**Proposal, not an agreed requirement:** add a deterministic `CheckRed` between `/write-tests` and `/pass-tests` to prove tests fail for the expected reason before implementation. It may share an underlying Action with `CheckTests`, configured differently.

### Runtime needed for that Flow

- One foreground CLI process loads a Flow definition from YAML, creates a YAML Run record, activates Steps in order, dispatches Jobs, evaluates Outcomes, and finishes the Run. The YAML schemas remain to be designed.
- Two Runner categories execute Jobs: an agentic Runner using **one initial harness**, and a deterministic Runner for local code or commands. The initial harness is not chosen yet. Each invocation is one-shot: invoke, collect a structured result and evidence, and determine termination.
- A Workspace provides access to the source code, skills, Intent, and other Artifacts. Artifacts are Markdown-preferred when that format fits their content; code, test outputs, and other non-prose Artifacts may use suitable formats.
- An append-only Journal records Run and Job events, results, Artifacts, failures, and verification evidence. Its format and relationship to the YAML Run record remain open decisions.
- Execution is sequential, with one active Job. Concepts such as Project, Attempt, and Capacity can remain implicit until their behavior demands dedicated implementation.

No managed agent questions, session continuation, Open Loop routing, Foreman, Desk, Chief of Staff, scheduler, daemon, web interface, management plane, concurrent Jobs, dynamic Flow construction, or resource-aware admission is required initially. If an agent cannot proceed or an invocation times out, record the reason and end the Run with evidence.

### Acceptance criterion

Given an agreed Intent artifact and a Flow definition, the factory can autonomously produce a software change verified against the Intent, **or** record enough evidence to explain why it could not. A first self-improvement Run should use that same path to change the factory, with testing and verification before any controlled adoption of the modified version.

## Future capabilities to earn through evidence

There is no fixed implementation order. Each addition should address a demonstrated problem in Run evidence.

| Observed need | Possible capability |
| --- | --- |
| A Job needs a question answered, permission granted, or a blocker resolved | Persistent Open Loops with ownership, Resolution, Closure, and eventually managed suspension and resumption. |
| Too many decisions reach the owner | Foreman routing and specialist Desks with standing guidance and delegated authority, such as the [Architecture Desk](architecture-desk.md). Escalation only when needed. |
| The owner needs help tracking commitments and attention | Chief of Staff for prioritization, follow-up, and delegation. |
| Agent sessions or other resources are exhausted | Resource-aware admission before dispatch, using Budget, Capacity, and Rate Limit constraints rather than a check Step in every Flow. |
| One harness is insufficient | Additional agent harness adapters within the agentic Runner. |
| Work exceeds one agent session | Decomposition into child Runs with appropriate scoped assignments. |
| Runs repeatedly fail or require manual repair | An outer learning loop that consumes Journal evidence and produces recommendations for changes to Flows or the factory. |
| The process itself needs to evolve | Reusable or nested Flows, retries, parallel Jobs, and richer Project coordination when concrete use cases require them. |

Self-modification should follow the same Intent, implementation, and verification discipline as other work. A successful verification is evidence for a change; replacing or deploying the running factory remains a **separate, controlled decision**.

## Decisions left open

- ~~The initial agent harness and its invocation details.~~ Decided: Claude Code `claude -p`; see [cli.md](cli.md#harness-claude-code).
- ~~The YAML schemas for Flow definitions and Run records, the Journal format, and the Workspace layout.~~ Decided for the first version; see [cli.md](cli.md).
- ~~The concrete coverage threshold and how `CheckTests` measures it.~~ Decided: 0.80 line rate from the cobertura report; see [cli.md](cli.md#checktests-and-the-coverage-threshold).
- Whether `CheckRed` is worth adding to the first Flow.
