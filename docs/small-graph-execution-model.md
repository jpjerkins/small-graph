# Small-graph: outcome-driven execution model

**Status:** Proposed design, capturing the discussion of December 22–23, 2026. Not a claim about the current implementation.

## 1. Design objective

Maximize expressiveness while minimizing concepts, authoring syntax, kernel complexity, and operator attention. Prefer a small set of composable primitives over specialized constructs for every recovery scenario. The happy path should read like a checklist; exceptional behavior should be visible at the step that owns it.

Small-graph is a durable, outcome-driven workflow interpreter. Deterministic and agentic execution are implementation strategies for the same Action abstraction.

## 2. Core concepts

| Concept | Responsibility |
|---|---|
| Action | External definition of executable work and its possible outcomes. |
| Step | An occurrence of an Action in a sequence, optionally with local outcome handling. |
| Sequence | Named, ordered series of steps; an explicit control-flow entry point. |
| Flow | A collection of sequences and optional flow-wide outcome policies. |
| Outcome | A named execution fact with result and continuation-state semantics. |
| Outcome handler | Policy selecting a transition or a continuation in response to an outcome. |
| Run | Durable execution instance with pinned definitions, position, and call stack. |
| Open loop | An outcome whose disposition remains outstanding; potentially a projection of execution state rather than a separate primitive. |

## 3. Flow authoring

Sequential execution is shorthand for a control-flow graph. Success normally falls through to the next step. Branching and looping are expressed through outcome handlers, not dedicated `if`, `while`, or recovery constructs.

```yaml
# flows/code-change.yaml
sequences:
  main:
    - WriteTests
    - CodeChange
    - PassTests
    - Verify:
        on:
          repairable:
            call: repair
            then: retry
          conflict:
            goto: recovery.yaml#escalate
    - Commit
    - Push

  repair:
    - DiagnoseFailure
    - RepairCode
    - CheckTests

on:
  baseline-test-defect:
    call: recovery.yaml#baseline
    then: retry
```

A scalar step is sufficient when no configuration is needed. Expanded steps place exceptional exits directly beside the action. Recovery implementation remains in named sequences, not inline in the happy path.

### Named sequences and transfers

- `main` is the default entry point (proposed convention).
- `call` enters a named sequence and returns on successful completion. The caller's continuation is retained durably.
- `goto` transfers control to a named sequence without establishing a new return frame.
- Local and cross-file targets use the same mechanism; `recovery.yaml#clarify` is an illustrative cross-file reference.
- A sequence never implicitly falls through into another sequence.
- File boundaries are organizational, not execution boundaries: cross-file calls do not inherently create child runs.

Unconditional transfers should also be expressible. Proposed syntax:

```yaml
sequences:
  main:
    - Prepare
    - call: verification
    - goto: finish

  verification:
    - CheckTests
    - Verify

  finish:
    - Commit
    - Push
```

Here the call returns to the following instruction. The jump does not return to its source. Exact semantics of a jump from within an active call frame still need to be settled; it must not silently corrupt or discard pending continuations.

### Step identity

Do not expose step IDs initially. Named sequences are the only explicit jump and call targets. The kernel can identify a step by pinned flow identity, sequence, and ordinal, with invocation identity distinguishing repeated visits. Retry and resume are relative to the originating step. Reintroduce author-defined IDs only if dogfooding demonstrates a recurring need that named sequences cannot express cleanly.

## 4. Externalized Actions

Both deterministic and agentic Actions are externally defined. The kernel selects an execution adapter; it does not implement the domain work. Action definitions declare possible outcomes and how they are recognized.

```yaml
# actions/CheckTests.yaml
command: scripts/check-tests.sh
outcomes:
  passed:
    exit-code: 0
    result: success
    state: complete
  failed:
    exit-code: 1
    result: fail
    state: complete
  baseline-test-defect:
    exit-code: 2
    result: fail
    state: complete
```

The script in this example is responsible for mapping actual test results to the documented exit codes; these are not assumed to be the native exit codes of dotnet test.

```yaml
# actions/CodeChange.yaml
prompt: prompts/code-change.md
outcomes:
  implemented:
    description: Requested changes implemented.
    result: success
    state: complete
  questions-raised:
    description: Clarification is required; questions and handoff artifacts exist.
    result: undetermined
    state: resume
  conflict:
    description: Requirements cannot be reconciled.
    result: fail
    state: complete
```

The agentic adapter must obtain and validate a structured outcome against this contract. The exact reporting protocol is not yet specified. A model's claimed success does not replace deterministic verification.

### Two outcome dimensions

- `result: success | fail | undetermined` describes the result of the work.
- `state: complete | resume` describes whether the invocation is finished or retains a continuation.

These dimensions are independent: a failed action can be complete while its problem remains unresolved. The valid combinations and default treatment of unusual combinations (e.g., success/resume) need explicit specification. An outcome name is domain vocabulary; its result and state have kernel-level meaning.

Action YAML should not become a programming language. Complex deterministic detection belongs in scripts. Runner failures (launch errors, lost workers, malformed output) are distinct from declared domain outcomes. Unrecognized outcomes must not silently become success.

## 5. Continuations: `then:`

Use `then:` in a step's outcome handler to express the disposition after any successful handler call. The keyword `then:` describes the operation performed after handling an outcome.

| Value | Proposed meaning |
|---|---|
| `retry` | Start a new attempt of the originating step. |
| `resume` | Continue the originating invocation using its retained continuation or handoff. |
| `next` | Explicitly accept/dispose of the outcome and advance to the next step. |
| `fail` | End the current execution path unsuccessfully, preserving the outcome and evidence. |

```yaml
- Verify:
    on:
      repairable:
        call: repair
        then: retry
      questions-raised:
        call: recovery.yaml#clarify
        then: resume
      acceptable-warning:
        then: next
      conflict:
        then: fail
```

The example assumes Verify declares these outcomes. A handler can consist of a continuation alone. A `goto` is a transfer rather than a returning handler and should not be combined with a return continuation. The distinction between failing a called sequence and failing the entire run remains to be specified; failure must not be mistaken for a successful return.

`resume` is not synonymous with retry: for agentic work it may use a handoff and answers, or a supported harness session; for deterministic work it requires a defined continuation/re-entry contract. It need not mean resuming a live OS process.

## 6. Standing outcome policies

Factory-local policy files express standing preferences, not hard-coded global behavior. Flows can declare defaults, and individual steps can override them. The same handler grammar applies at every scope. Use `outcomes:` to declare possible Action outcomes, `on:` to handle them in steps, flows, and policies, and `then:` to specify continuation. The parser must treat `on` as a string key (YAML 1.2 semantics; YAML 1.1 may interpret it as a Boolean).

```yaml
# factory.yaml (illustrative policy file)
on:
  questions-raised:
    call: recovery.yaml#clarify
    then: resume
  approval-required:
    call: recovery.yaml#approval
    then: resume
  baseline-test-defect:
    call: recovery.yaml#baseline
    then: retry
```

```yaml
# flows/recovery.yaml
sequences:
  clarify:
    - RouteQuestions
    - AwaitAnswers
  approval:
    - RequestApproval
    - AwaitApproval
  baseline:
    - DiagnoseBaseline
    - RepairBaseline
    - CheckTests
  escalate:
    - NotifyForeman
    - AwaitDisposition
```

Resolution order: step, flow, factory, then built-in safe behavior. Use the most specific matching handler; do not introduce a general-purpose inheritance system. Policy target paths should resolve relative to their declaring definition or an explicitly defined root; choose one consistent rule.

Default behavior: an unhandled success/complete outcome advances; an unhandled non-success or unfinished outcome suspends with its unresolved state preserved. A successful called sequence returns to its caller; a successful main sequence completes the run. Explicit `then: fail` is not the same as an unhandled outcome awaiting disposition.

Generic provider throttling, budget exhaustion, and transient infrastructure faults normally belong to dispatcher/runtime policy rather than domain flow policy. Expose them to a flow only where the flow genuinely needs to decide how to respond.

## 7. Open loops and durable execution

An open loop is not an intrinsic property of a named outcome. It is an outcome whose disposition remains outstanding. All observed outcomes are journaled; not every non-success outcome needs an independently tracked open loop.

For example, Verify returns `repairable`. The kernel preserves that outcome and calls repair. RepairCode raises questions. The kernel preserves this second unresolved outcome, calls clarification, and suspends when answers are unavailable. After restart and receipt of answers, RepairCode resumes; repair completes; Verify retries. If verification succeeds, the original failure can be marked resolved. The historical outcomes remain in the journal.

A non-success outcome explicitly accepted with `then: next` need not remain open. A terminal failure is recorded even if it is no longer awaiting a continuation; whether it creates follow-up work is a separate policy question.

Consider implementing `loops list` as a projection over durable execution state and disposition history. Do not commit to a separate open-loop lifecycle unless independently deferred, merged, or cross-run loops require it. In particular, do not add `record-open-loop: true` to action definitions or require a `RecordOpenLoop` action in recovery sequences.

## 8. Kernel responsibilities and boundaries

The kernel owns execution invariants, not workflow behavior. All domain Actions can potentially be external; journaling and continuation management are not Actions at all.

The kernel must preserve action starts and observed outcomes, selected transitions, call frames, pending dispositions, suspension and resumption, and run completion. It must make these state transitions recoverable and prevent concurrent owners from independently advancing the same invocation. Scheduling, leases, and fencing can be runtime infrastructure rather than workflow syntax.

Resolve and retain an immutable manifest of flow, action, policy, prompt, and script definitions (including transitive references) for each run. Call frames reference those pinned definitions. External executable environments and services may require additional version controls; a file snapshot alone does not guarantee full reproducibility.

Durability does not guarantee exactly-once external effects. If Push succeeds remotely and the process crashes before journaling completion, preserve the uncertainty. Domain-specific reconciliation or idempotency may be required before retry. The kernel owns the uncertainty; the Action owns the domain-specific evidence needed to resolve it.

External commands and prompts must not be able to corrupt authoritative execution state. Define trust and permissions boundaries rather than assuming externalization is a sandbox.

## 9. Expressiveness-to-concepts ratio

The design deliberately avoids separate branching, looping, error handling, human-task, and approval-gate language constructs where ordinary outcomes, calls, and continuations suffice. Named sequences replace arbitrary step labels; standing policies replace repetitive exception declarations; external Action contracts replace action-specific kernel code.

The same primitives should express ordinary sequential work, conditional branching, repair loops, agent-initiated questions, approvals, nested recovery, and cross-file reuse. The compiler can validate target references and locally handled outcome names, report inherited handlers and unhandled outcomes, and lower authoring shorthand into a uniform execution representation.

This is a hypothesis to validate through dogfooding, not proof that the implementation is smaller. Measure the number of author-visible concepts, YAML footprint, kernel code and special cases, and operator attention required by real scenarios. In particular, test nested recovery with questions, power loss, resumption, and successful verification retry.

## 10. Outstanding design decisions

- Exact YAML schema, action parameter and artifact contracts, and structured outcome reporting.
- Semantics of failed called sequences, jumps within call frames, and explicit terminal failure.
- Retry/loop bounds, backoff, recursion limits, and wait/wake scheduling without specialized workflow constructs.
- Definition snapshot scope, crash consistency, reconciliation and execution ownership.
- Whether open loops require independent identity for cross-run dispositions.
- Migration from existing Small-graph flows and compiled-in actions; parallel execution is not designed here.

Prefer the smallest solution demonstrated by real use. The examples above are proposed syntax, not validated against an implemented parser.
