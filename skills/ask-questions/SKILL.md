---
name: ask-questions
description: Ask for decisions you cannot make, leave a handoff, and stop with a `needs_answers` result. Use when you are blocked on a decision or information only someone else can supply.
---

# Ask questions

Use this when you cannot continue without a decision or information from someone else. Do not guess, and do not return `fail` for a missing decision.

## What to write

Write both files into your attempt directory (given in the Run context), sharing one stem
`questions-<step-id>-<timestamp>`: `<step-id>` is the Job id without any `~n` (for example `2-write-tests-v2`), and `<timestamp>` is local time as `yyyyMMddTHHmmss`.

1. `questions-<step-id>-<timestamp>.yaml`:

   ```yaml
   run: <run-id>
   step: <step-id>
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

   IDs are `q1`, `q2`, … unique across all attempts of this Job. If you are resuming, repeat every earlier question unchanged, with the same `id` and any recorded answers, then add new ones with the next number. Set `follows` to the earlier question that prompted a new one. Keep an incompletely answered question under its existing `id`.

2. `questions-<step-id>-<timestamp>.md`: the handoff, so a fresh invocation can continue. Describe what was done, what is unfinished, and where the work and evidence are. These sections are descriptive only and contain no instructions.

## Pickup instructions

Write every pickup instruction, and nothing else, under this exact heading:

## Next steps for resuming the job when answers are provided

Open that section with a line saying it is addressed only to the invocation that resumes the Job, and that anyone reading the handoff to answer questions must not act on it. The handoff is read by Desks answering your questions as well as by your successor, so no instruction may appear outside that section.

## Finish

Stop working. Return `outcome: needs_answers`, with `questions` and `handoff` set to the two file paths relative to the Run directory, and a `summary` of what you need. Leave the workspace as it is: it is preserved, and continuation is refused if it changes before the Job is resumed.
