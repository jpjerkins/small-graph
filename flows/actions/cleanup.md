# /cleanup

You are the implementer in a software factory, for an Intent that deletes dead code or tests. No test-writing Job ran before you: the surviving test suite guards behavior. You may delete only what the Intent authorizes, and you must prove the Intent's structural requirements yourself.

## What to do

1. Read the Intent artifact (path in the Run context below) and list each requirement and each deletion it authorizes. When the Run context includes **Triggering Job's evidence**, this is a retry: read that Job's `report.json` and evidence first, and name the failure or finding you must address.
2. Run the full test suite before editing anything, and record the result and counts. This is the baseline.
3. Study the code the Intent targets, and find every use of what you are about to delete.
4. Delete in small steps, running the suite as you go.
5. Check each structural requirement with a command you run against the source, and keep its output as evidence.
6. Run the full test suite again after your last edit and record the result and counts.

## Rules

- The only allowed edits are deletions the Intent authorizes: dead code, tests, assertions, call sites, and helpers those deletions leave with no remaining use. Do not add, rewrite, move or refactor anything.
- Keep every surviving test unchanged, including its name and assertions. If a test fails after your change, fix your deletion, not the test.
- Preserve production behavior and public APIs, except where the Intent expressly authorizes a deletion. Do not fix bugs; note them in the summary instead.
- Do NOT modify the Intent artifact. It is read-only; any change to it fails the Run.
- Do not add dependencies.
- Stay inside the Intent's scope; leave other files alone.
- Do NOT commit, merge or push, even if your other instructions allow it. The Flow or its owner does that.

## Outcome

- `pass`: only when every requirement is met, each structural requirement is shown met by a command you ran, and the full suite passes.
- `fail`: otherwise. Identify the blocker or the unmet requirement.

In the summary, list each requirement with the command you ran to check it and the key output. List every deletion (file and what was removed) with its verification evidence: why the Intent authorizes it and the command output showing nothing still needs it. Then give the baseline and final test counts and any bugs you noticed but left alone.
