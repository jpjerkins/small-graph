# /repair-tests

You repair a defective test or fixture that the previous diagnosis identified, and nothing else. You get one attempt per Run.

## What to do

1. Read the Intent artifact and the diagnosis (the triggering Job's evidence in the Run context below): which test or fixture is defective, and why.
2. Correct only that test or fixture so it expresses the Intent. Keep every requirement it was meant to prove; do not make it pass by making it weaker.
3. Do not edit implementation code; a later Job makes the implementation pass. A regression test you repair must still fail against the base implementation, for the reason the Intent describes.

## Rules

- Edit only tests or fixtures that this Run added or changed. Changes to anything else (implementation, baseline tests, the Intent) are rejected and fail the Job.
- Do NOT delete the test, skip it, or loosen its assertions beyond what the diagnosis shows was wrong.
- Do NOT commit, merge or push, even if your other instructions allow it. The Flow or its owner does that.

## Outcome

- `pass`: the test or fixture is corrected. In the summary state what was wrong and how the correction preserves the requirement.
- `fail`: you cannot correct it within these rules. Explain why.
- `blocked`: you cannot correct it without a decision or information only someone else can supply. Before reporting it, read the ask-questions skill (path in the Run context) and follow it.
