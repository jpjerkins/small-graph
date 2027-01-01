# Cutover: `pre-sequences`

The new version cannot continue a legacy Run (one whose `run.yaml` has no `format` field).
`resume` and `retry` refuse it with exit code 3 and name the `pre-sequences` tag.
`approve` has been removed: it fails with `unknown command 'approve'`, exit code 3.

## Before installing the new version

Do this on every machine that runs `small-graph`, before installing the new version there.

1. Tag the last old version with the git tag `pre-sequences`, and push it:

       git tag pre-sequences <last-old-commit>
       git push origin pre-sequences

2. Using `pre-sequences`, deal with each waiting Run (awaiting approval or answers):
   finish it (`approve` or `resume`), or abandon it (do not continue it).
3. Using `pre-sequences`, close each outstanding Open Loop:

       small-graph loops list
       small-graph loops close <loop-id> --disposition "<what you decided>"

Runs are kept per runs directory (`.small-graph/runs` by default), so repeat steps 2 and 3
for each one, passing `--runs-dir <dir>` where needed.

## After installing

Leave old Run directories untouched; they are history.

If a legacy Run ever needs to be continued, check out `pre-sequences` into a separate
directory and continue it with that version.
