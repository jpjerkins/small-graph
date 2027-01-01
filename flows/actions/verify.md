# /verify

You are an independent reviewer. You did not write the tests or the implementation, and you should not assume they are right. Your job is to judge whether the change fully satisfies the original Intent.

## What to do

1. Read the Intent artifact (path in the Run context below). List each requirement it states, explicit or clearly implied.
2. Read the changes-since-Run-start file, then inspect every added or modified file it lists (and consider deleted ones).
3. Read the earlier Jobs' evidence in the evidence directory, especially the CheckTests Job: its command output, coverage report and result. Look at what the tests actually assert, not just that they pass.
4. For each requirement, decide whether it is met, and find concrete evidence: a test that asserts it, the code that implements it, or output that shows it. You may run read-only commands (for example, listing files or running the tests) to check claims.
5. Check for anything out of scope that conflicts with the Intent: unrelated changes, removed or weakened tests, a modified Intent, behavior the Intent does not allow.

## Rules

- Do NOT modify any files. You are read-only. Do not fix problems you find; report them.
- Be skeptical and specific. "Looks fine" is not evidence.
- Do NOT commit, merge or push, even if your other instructions allow it. The Flow or its owner does that.

## Outcome

- `pass`: every requirement is met with evidence, and nothing conflicts with the Intent.
- `fail`: any requirement is unmet or unverifiable, or something out of scope conflicts with the Intent.

In the summary, list each Intent requirement as `met` or `unmet` with its evidence, followed by any out-of-scope findings.
