# Lesson 0 · The small factory: core concepts

Shared by both tracks: **factory engineering** (building and running the machine) and **graph engineering** (designing the Flows that run on it). About 7 minutes.

- **View the slides:** <https://jpjerkins.github.io/small-graph/lesson-0/> (← → to move, N for speaker notes, F for full screen)
- **PDF:** [lesson-0-small-factory-core-concepts.pdf](lesson-0-small-factory-core-concepts.pdf)
- **Glossary:** [docs/ubiquitous-language.md](../../ubiquitous-language.md)

## Watch

<!-- VIDEO: on github.com, edit this file and drag lesson-0-small-factory-core-concepts.mp4 onto this line.
     GitHub replaces it with a https://github.com/user-attachments/assets/... link that plays inline. -->

The video's narration is synthetic speech generated from the speaker notes. It is also on the [slides site](https://jpjerkins.github.io/small-graph/lesson-0/) under **Watch video**.

## What you will learn

| Area | Terms |
| --- | --- |
| Purpose and definition | Intent, Project, Flow, Step, Action, Runner (agentic and deterministic) |
| Execution and evidence | Run, Job, Attempt, execution status vs Outcome, Artifact, Journal |
| The graph | routing policies, recovery paths, `max_attempts`, `return_to` |
| Coordination | Open Loop, Escalation, Resolution, Closure, Desk, Foreman |
| Resources | Budget, Capacity, Rate Limit, `capacity-check` |

## Change this lesson

The slides in [`slides/`](slides/) are the only source. Each slide's `<aside>` is both its speaker notes and its narration. See [../README.md](../README.md#build-a-lesson) to rebuild the viewer, PDF and video.

## Transcript

1. **The small factory: core concepts.** Welcome to Lesson Zero. Before you build a factory, or design a flow to run on one, you need a shared vocabulary. This lesson covers the core ideas behind small factory, how they fit together, and how small graph uses them to run almost any digital process.
2. **Most expressive power, fewest concepts.** Small graph has one guiding principle: as much expressive power as possible, from as few ideas as possible. That keeps it simple to reason about, and it makes it a good teaching example. The lessons split into two tracks. Factory engineering is about the machine: how work gets run, recorded and governed. Graph engineering is about what runs on the machine: designing the flows for a process. Lesson Zero is shared by both.
3. **One line to remember.** Here is the whole idea on one line. You agree an Intent. You pick a Flow. The factory starts a Run, which activates the Flow's steps one at a time as Jobs. The Run ends in one of two places: a verified result, or clear evidence of where and why it stopped. Either way, a Journal records what happened.
4. **Intent: the yardstick.** Everything starts with the Intent. It is the agreed description of the outcome you want, and it is the yardstick for verification at the end. A good Intent has numbered requirements that can each be tested on their own. Once agreed, it is frozen. Nothing downstream may quietly change it. If it must change, you write a new revision that says what changed and why. A Project is the larger reason for the work, and it can hold many Runs.
5. **Flow, Step, Action.** A Flow is a reusable graph that defines a process. Each node is a Step. A Step names an Action, which is a reusable capability, along with its settings. Here is the first Flow small graph shipped: write tests, pass tests, check the tests, and verify. Four steps, stored as plain YAML.
6. **Two kinds of Action, one model.** Actions come in categories, and each category has a Runner that executes it. Agentic actions start with a slash. They hand a prompt to an AI agent, such as Claude Code, Codex or OpenCode. Deterministic actions are ordinary code: run a command, check test coverage, commit, merge, push. The Runner turns each kind into one common model, so the engine treats them all the same way. A good flow pairs them: agents do the creative work, and deterministic checks keep them honest.
7. **Run, Job, Attempt.** Now the execution side. A Run is one invocation of a Flow with specific inputs. A Job is one activation of a Step within that Run. If the graph comes back to the same Step, that is a new Job. An Attempt is one try at a Job. A retry is a new Attempt, but the same Job.
8. **Execution status vs Outcome.** This next distinction matters more than any other. Execution status says whether the work ran. Outcome says whether it achieved its purpose. A verification Job can run perfectly and still report fail, because it found an unmet requirement. A crashed Job has no valid Outcome at all. Small graph keeps these apart all the way to its exit codes: zero for pass, one for a fail outcome, two for a runner failure.
9. **Artifacts and the Journal.** Work produces evidence. An Artifact is any addressable piece of information that work consumes or produces: the Intent, code, tests, findings, reports. The Journal is an append-only log of events, complete enough to explain a Run on its own. Every Run leaves a folder with the run record, the journal, a copy of the Intent, and each Job's prompt, output and result. When a Run fails, you read the evidence instead of guessing.
10. **Routing and bounded recovery.** So far the flow is a straight line. Real processes need branches. In later flows, a Step can route its outcome. A policy file holds rules that match an action, a step, an outcome and a reason, and each rule names a recovery path. A recovery path is a short sub flow with a limit on attempts, and it can return to an earlier step. For example: if tests fail, diagnose. If the diagnosis finds a bad test, repair the test, prove it still fails for the right reason, and return to implementation. Every loop is bounded, so the graph always ends.
11. **Open Loops: nothing disappears.** Sometimes no rule fits. Then the Run stops and opens an Open Loop: an outstanding obligation that needs a decision, an answer, or an approval. It does not silently disappear. It gets a Resolution and, finally, a recorded Closure. Escalation hands it to someone with more authority or knowledge. Later on, Desks will handle known classes of loops with standing guidance, and a Foreman will route them. Today, the operator is the desk.
12. **Work spends limited things.** Work consumes resources: tokens, money, agent sessions, and your own attention. Small factory names three kinds of limit. A Budget caps total use over time. Capacity caps how much runs at once. A Rate Limit caps use per unit of time. The capacity check command already applies this idea: it holds back autonomous work, so there is capacity left for you.
13. **The same shape fits any digital process.** None of these ideas is specific to code. Any digital process that produces artifacts can fit the same shape. Agree what done means. Let an agent produce a candidate. Check it with something deterministic. Have an independent agent verify it against the Intent. Route failures to bounded recovery, and to people when judgment is needed. Then publish, with approval when it matters. The repo already ships flows for code changes, refactors, cleanup, reorganizing and configuration. Changing the process means changing the graph, not the engine.
14. **The factory improves itself.** And this is not theory. Small graph has used its own flows to improve itself. It added test repair to its recovery paths, and it restructured itself into separate domain, application and infrastructure projects. In one recorded run, the flow diagnosed a planted test defect, repaired the test, proved the fix, and waited for approval before publishing.
15. **Same vocabulary, two crafts.** From here, the tracks split. In factory engineering, you will learn how the engine runs Jobs, how runners wrap agents, how the journal and run store work, and how continuation and resource limits come next. In graph engineering, you will learn to write strong Intents, design action prompts, compose flows in YAML, and write routing policies and recovery paths. Keep these terms close. Every later lesson builds on them.
