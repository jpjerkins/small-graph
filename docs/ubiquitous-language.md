# Ubiquitous language

This vocabulary records the conceptual distinctions agreed for the small factory. A term's presence here does not mean the first version must implement it as a separate service or stored entity. See [the roadmap](roadmap.md) for implementation scope.

## Purpose and process definitions

| Term | Meaning |
| --- | --- |
| **Intent** | The agreed description of the desired outcome and the basis for later verification. An Intent is recorded as an Artifact. Downstream work must not silently revise it; a change to Intent needs an explicit new revision with provenance. |
| **Project** | A persistent undertaking organized around a desired outcome. It expresses *why* work is done and may contain one or more Runs. It is not an instance of a Flow. |
| **Flow** | A reusable graph definition for a process. Flows compose recursively: a Flow may invoke another Flow, and the same Flow may be used alone or within a larger Flow. *Workflow* is an informal name for a top-level Flow, not a second graph type. |
| **Step** | A node in a Flow that specifies an Action, its configuration, and its place in the graph. |
| **Action** | A reusable executable capability invoked by a Step. Its execution category determines the appropriate Runner. Agentic and deterministic are the initial categories, not an exhaustive list of possible Actions. |

## Execution and evidence

| Term | Meaning |
| --- | --- |
| **Run** | One logical invocation of a Flow with supplied inputs. A Run is distinct from the Project it serves. |
| **Job** | One activation of a Step within a Run. A graph loop that activates the same Step again creates a new Job. |
| **Attempt** | One effort to execute a Job. A retry creates another Attempt without changing the Job's identity. Pausing and resuming need not create another Attempt. |
| **Runner** | The component that executes a category of Job and translates its execution lifecycle into the factory's common model. Initially there are agentic and deterministic Runners. A Runner category is not the same thing as a particular agent harness. |
| **Execution status** | The operational state of execution, such as waiting, completed, or failed. It says whether work ran, not whether it achieved its purpose. |
| **Outcome** | The domain-level result of completed work, distinct from execution status. A completed verification Job may have a negative Outcome; a crashed Job may have no valid Outcome. The Action defines possible Outcomes, and the Flow uses them to decide what happens next. |
| **Artifact** | An identifiable, addressable piece of information produced or consumed by work, such as Intent, code, tests, findings, or a report. |
| **Journal** | An append-only record of execution events and evidence. It allows a Run to be inspected and later improvements to be justified by observed behavior. |

## Outstanding obligations and responsibility

These terms describe future coordination capabilities. The first factory does not manage Open Loops.

| Term | Meaning |
| --- | --- |
| **Open Loop** | An identifiable, outstanding obligation requiring resolution or explicit disposition. This uses the personal-productivity meaning of an unfinished commitment, not the control-theory meaning. Questions, permissions, decisions, findings, and follow-ups can all create Open Loops. |
| **Escalation** | Referral of an Open Loop to a participant with greater authority, knowledge, or capability. It is an event in the Open Loop's life, not a synonym for every question or for the Open Loop itself. |
| **Resolution** | Information, a decision, authorization, or action that addresses an Open Loop. A Resolution can allow blocked work to resume. |
| **Closure** | The recorded discharge of an Open Loop's obligation. An Open Loop does not silently disappear, even if cancelled or superseded. |
| **Foreman** | A future management-plane participant that coordinates work and assigns responsibility for obstacles, including routing new Open Loops. The Foreman makes coordination judgments; the Flow Engine enforces execution semantics. |
| **Desk** | A specialized participant with standing guidance and delegated authority to handle a class of Open Loops. An Architecture Desk is one example. A Desk may initially be implemented as a Flow rather than a persistent agent. |
| **Chief of Staff** | A future management-plane participant concerned with the owner's attention, priorities, commitments, and delegation. |

An Open Loop may block execution or remain nonblocking. Its accountable owner and final disposition should be explicit when this capability is introduced. **Open Loop** is preferred over *Matter*; **Escalation** remains the name of a transfer of responsibility. *Request* is not used as a domain noun because it is too overloaded.

## Resource governance

| Term | Meaning |
| --- | --- |
| **Resource** | A limited asset required for work, including compute, tokens, money, agent sessions, or human attention. |
| **Resource Constraint** | A restriction on use or consumption of a Resource. Budget, Capacity, and Rate Limit are distinct kinds. |
| **Budget** | An allocation of a consumable Resource to a scope, possibly over a time window. It concerns cumulative consumption. |
| **Capacity** | A limit on simultaneous Resource use, such as the number of concurrent Jobs. |
| **Rate Limit** | A limit on Resource consumption per unit of time. |

Resource constraints may apply at factory, Project, Run, or Job scope. The first version's sequential execution implies a capacity of one active Job; it does not need a resource-management subsystem.

## Relationships at a glance

`Project → Run(s) of Flow(s) → Job(s) activating Step(s) → Attempt(s)`

`Flow → Step → Action → Runner category`

`Intent and other Artifacts → consumed or produced by Jobs; Journal → records execution evidence`

## Storage conventions

Flow definitions and Run records are stored as YAML. Artifacts are Markdown-preferred when their content suits Markdown; code, test outputs, and other non-prose Artifacts retain formats appropriate to their content. These conventions do not change the meanings of Flow, Run, or Artifact above.
