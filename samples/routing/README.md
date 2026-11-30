# Routing: a failed CheckTests sent to a scripted diagnosis, then retried

`CheckTests` (id `tests`) fails its first execution. `policy.json` (Microsoft RulesEngine, workflow `recovery`) matches rule `test-failed` and selects recovery path `diagnose`. The scripted `/diagnose` passes with reason `flaky_environment`; rule `flaky` selects `retest`, which returns to `tests` for one retry.

```bash
mkdir /tmp/routing-ws && cp check.sh /tmp/routing-ws/
echo "# Intent" > /tmp/intent.md
small-graph run --flow samples/routing/flow.yaml --intent /tmp/intent.md --workspace /tmp/routing-ws --harness samples/routing/harness.sh
```

Set `FAILURES=2` to exhaust the `diagnose` limit: the Run stops with an Open Loop. Without any failure the recovery paths are skipped.
