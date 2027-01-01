---
name: ask-questions
description: Ask for decisions you cannot make, leave a handoff, and report your Action's paused outcome. Use when you are blocked on a decision or information only someone else can supply.
---

# Ask questions

Use this when you cannot continue without a decision or information from someone else. Do not guess, and do not return `fail` for a missing decision.

## What to write

Write both files under `.small-graph/` in your working directory (the Current folder in the Run context), so they are never committed. Give them one stem `questions-<timestamp>`, where `<timestamp>` is local time as `yyyyMMddTHHmmss`. Write them during this attempt.

1. `.small-graph/questions-<timestamp>.yaml`:

   ```yaml
   run: <run-id>
   step: <action-name>
   attempt: <n>
   questions:
     - id: q1
       decision: <what is requested>
       why: <why it matters>
       blocking: true
       follows: null
       status: open
       recipient: null
       answer: null
       answered_by: null
   ```

   IDs are `q1`, `q2`, … unique across all attempts of this Step. If you are resuming, repeat every earlier question unchanged, with the same `id` and any recorded answers, then add new ones with the next number. Set `follows` to the earlier question that prompted a new one. Keep an incompletely answered question under its existing `id`.

2. `.small-graph/questions-<timestamp>.md`: the handoff, so a fresh invocation can continue. Describe what was done, what is unfinished, and where the work and evidence are. These sections are descriptive only and contain no instructions.

## Pickup instructions

Write every pickup instruction, and nothing else, under this exact heading:

## Next steps for resuming the job when answers are provided

Open that section with a line saying it is addressed only to the invocation that resumes the attempt, and that anyone reading the handoff to answer questions must not act on it. The handoff is read by Desks answering your questions as well as by your successor, so no instruction may appear outside that section.

## Finish

Stop working. Report the paused outcome your Action declares, with a `summary` of what you need, and `artifacts` holding two paths relative to your working directory:

- `artifacts.handoff`: `.small-graph/questions-<timestamp>.md`
- `artifacts.questions`: `.small-graph/questions-<timestamp>.yaml`

Leave the rest of the workspace as it is, so the work can continue from it.
