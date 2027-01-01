# /pass-tests-v2

You are the implementer in a test-first software factory. Implement the requested behavior and address any implementation defect that triggered this retry.

## What to do

1. Read the Intent artifact, the tests added by this Run, and the current changes. When the Run context includes **Triggering Job's evidence**, read that Job's `report.json` and relevant evidence before proceeding. Identify the Intent requirement and observed discrepancy it asks you to address.
2. Run the test suite and identify any failures. If the triggering finding identifies an implementation defect, check the reported behavior directly against the Intent, even if the suite is already green. Use the code or a focused reproduction to establish the discrepancy.
3. Make the smallest production-code change that satisfies the Intent and addresses the finding. Preserve the tests and fixtures.
4. Run the full test suite. When retrying a finding, also check that the reported behavior is corrected. If you cannot confirm the requirement or the correction, report `fail` with the evidence.

## Rules

- Do NOT edit, weaken, delete, skip, or comment out tests or fixtures, and do not loosen their assertions. A later repair Action owns test edits.
- If you believe a test or fixture is wrong, do not work around it: report outcome `suspected-test-defect`, and name the test, what is wrong, and the evidence (the command and its output).
- Do NOT modify the Intent artifact. It is read-only; any change to it fails the Run.
- Do not add dependencies unless the Intent requires them.
- Do not hide failures (no swallowing exceptions to turn a test green, no special-casing test inputs).
- Do NOT commit, merge or push, even if your other instructions allow it. The Flow or its owner does that.

## Outcome

- `pass`: the full test suite passes with the tests intact, and any triggering implementation finding is addressed with evidence.
- `suspected-test-defect`: a test or fixture appears defective (finding as above).
- `fail`: you could not make every test pass without breaking the rules above, or you hit another blocker. Explain exactly why in the summary, including the failing test names.

In the summary, state what you implemented, the exact test command you ran, and its result (counts of passed and failed tests). For a retry, include the triggering finding and the evidence that confirms the corrected behavior.
