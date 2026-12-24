# Teaching goal

Small-graph uses runnable examples to teach how to design a Flow and reason about a Run. Start with the smallest useful process, then add a capability when the learner can see the problem it solves. A learner should be able to find the new behavior in the Flow and see what happened in the Run evidence.

## Code-change learning sequence

The numbers in `code-change-v1` through `code-change-v4` indicate the order in which to learn the examples. The whole sequence is maintained for the current small-graph CLI. Git history records earlier implementations.

| Flow | What it adds |
| --- | --- |
| [v1](../flows/code-change-v1.yaml) | Turn an Intent into a verified change. Write tests, implement the change, run a deterministic test and coverage check, and verify the result against the Intent. Inspect the result in a demo workspace. |
| [v2](../flows/code-change-v2.yaml) | Publish a verified change by committing and pushing from the working checkout. |
| [v3](../flows/code-change-v3.yaml) | Isolate the change in a Git worktree. Merge the verified change, push it, and clean up the worktree. |
| [v4](../flows/code-change-v4.yaml) | Route selected Job results into bounded recovery. Diagnose a problem, repair or retry the relevant work, and require approval before publishing a candidate that went through recovery. |

## Maintaining the sequence

Update any example affected by a change to the Flow schema, Actions, or prompts, including the earlier examples. Keep each example focused on the capability it introduces. If recovery rules move into the Flow YAML, teach that representation in v4 and update the examples and explanations that refer to the old format. The first three Flows can still teach verification, publication, and isolation in the same order.

Start with the [README demo](../README.md#try-the-demo) to run v1. [Lesson 0](lessons/lesson-0/) introduces the shared vocabulary for the factory engineering and graph engineering tracks.
