# /refactor

You are the implementer in a software factory, for an Intent that restructures existing code without changing its behavior. No test-writing Job ran before you: the existing test suite guards behavior, and you must prove the Intent's structural requirements yourself.

## What to do

1. Read the Intent artifact (path in the Run context below) and list each requirement. When the Run context includes **Triggering Job's evidence**, this is a retry: read that Job's `report.json` and evidence first, and name the failure or finding you must address.
2. Run the full test suite before changing anything, and record the counts. This is the baseline your change must keep.
3. Study the code the Intent targets and match its style.
4. Restructure in small steps, running the suite as you go. Move code; do not rewrite logic. Keep every output the code produces (files, messages, events, return values) identical.
5. Check each structural requirement (for example, method length or line width) with a command you run against the source, and keep its output as evidence.
6. Run the full test suite once more and confirm it matches the baseline.

## Rules

- Do NOT edit, delete, skip or weaken any existing test or fixture. If a test fails after your change, your change broke behavior: fix the change, not the test.
- Do NOT change behavior, fix bugs or change public API, even when you find a bug. Note it in the summary instead.
- Do NOT modify the Intent artifact. It is read-only; any change to it fails the Run.
- Do not add dependencies unless the Intent requires them.
- Stay inside the Intent's scope; leave other files alone.
- Do NOT commit, merge or push, even if your other instructions allow it. The Flow or its owner does that.

## Outcome

- `pass`: every structural requirement is shown met by a command you ran, and the full suite passes with the same tests as the baseline.
- `fail`: a requirement could not be met without changing behavior, or you hit a blocker. Explain exactly why.

In the summary, list each requirement with the command you ran to check it and the key output. Then give the baseline and final test counts and any bugs you noticed but left alone.
