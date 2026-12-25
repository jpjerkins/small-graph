# LADR: Unify durable execution around Action outcomes

**Date:** 2026-12-23  
**Status:** Accepted architectural direction; implementation pending.  
**Amended:** 2026-12-25, to match the settled [execution contract](../small-graph-execution-model.md). The contract is authoritative for detailed semantics.

## Context

Small-graph has accumulated separate mechanisms for recovery routing, open loops, agent questions, approvals, and deterministic Foreman decisions. These mechanisms overlap in their responsibility for deciding what happens after a Step produces a result. The design goal is to maximize expressiveness relative to the number of concepts, YAML footprint, kernel complexity, and operator attention, while preserving durable execution and compatibility with a future job dispatcher.

## Decision

Adopt a durable, outcome-driven procedural execution model:

- A Flow contains named Sequences of Steps. Successful completion normally advances sequentially. Named Sequences are call and jump targets; author-defined Step IDs are unnecessary initially.
- Externalize deterministic and agentic Actions. Each Action declares its possible `outcomes:` with independent `result: success | fail | undetermined` and `state: complete | paused | failed` dimensions. `failed` means execution broke, not that the work's result was negative.
- Steps, Flow files, and `factory.yaml` declare handlers under `on:`. Resolve matching handlers in that order, then use safe kernel defaults. A called Sequence uses the handlers of its own file, not the caller's. Use YAML 1.2-compatible interpretation of `on`.
- `call` invokes a reusable Sequence with a durable return frame; `goto` replaces the current Sequence, keeps the caller's return point, and only moves forward. A call returns only on success. Cross-file references do not inherently create child Runs.
- `then: retry | resume | next | fail` specifies the disposition following successful handler completion (or directly when no call is needed). Retry starts a new attempt; resume continues retained work; next explicitly accepts the outcome and advances; fail ends the whole Run. Retries are limited per Step.
- Journal all observed outcomes and retain unresolved dispositions. Unhandled success/complete advances; unhandled paused work pauses the Run; any other unhandled outcome halts it. The Run stays alive in both cases, waiting for the operator.
- The kernel owns execution invariants, not workflow behavior: pinned definitions, execution position, call frames, journaling, ownership, suspension, resumption, and crash uncertainty.

```yaml
# flows/code-change.yaml
sequences:
  main:
    - CodeChange
    - Verify:
        on:
          repairable:
            call: repair
            then: retry
    - Commit
    - Push
  repair:
    - RepairCode
    - CheckTests
```

```yaml
# factory.yaml
on:
  questions-raised:
    call: flows/recovery.yaml#clarify
    then: resume
```

## Rationale

A single outcome-resolution mechanism subsumes conditional branching, corrective iteration, questions, approvals, escalation, and shared failure handling. Reusable Sequences define recovery behavior; standing policies define when it applies. This preserves a readable happy path without introducing specialized recovery constructs. More complex decisions can be ordinary Actions rather than additional kernel rules.

## Consequences

- Retire the general-purpose rules engine for outcome routing in favor of deterministic handler lookup.
- Retire open loops as a separate execution primitive. An open loop is a halted or paused Run, and `loops list` shows those Runs. It has no independent identity or storage. Follow-up work after a Run is failed is a new ask.
- Share failure handling through ordinary cross-file Sequence calls and policy reuse.
- Reassess the Foreman as a logical role rather than a required separate routing component. This does not eliminate desk coordination or other orchestration responsibilities.
- Externalized Actions require validated contracts and trust boundaries. Durable execution requires pinned transitive definitions and explicit treatment of uncertain external side effects; it does not imply exactly-once execution.
- Express the shipped Flows' scenarios in the new model without preserving their exact semantics or limits. Cut over once, migrate no existing Runs, and remove superseded mechanisms rather than maintain competing execution models.

## Validation

Dogfood nested recovery: Verify fails, repair raises questions, clarification suspends, the process loses power, answers arrive, repair resumes, Verify retries, and the Run completes. Confirm that all outstanding dispositions survive and resolve correctly. Measure author-visible concepts, YAML footprint, kernel special cases, and operator intervention against the existing model.

The contract settles the semantics this decision originally left open. Parallel execution is not specified by this decision.

## Related design

See the [execution contract](../small-graph-execution-model.md) for detailed semantics and YAML. The architecture is accepted as a direction, not a claim that the syntax or runtime has been implemented or validated.
