#!/bin/sh
# Shim for `--harness`: runs real claude unchanged; after write-tests-v2 succeeds, seeds a defective test once.
set -u
out=$(mktemp); err=$(mktemp)
trap 'rm -f "$out" "$err"' EXIT
prompt=
prev=
for a in "$@"; do
  [ "$prev" = "-p" ] && prompt=$a
  prev=$a
done
"${SG_REAL_CLAUDE:-claude}" "$@" >"$out" 2>"$err"
rc=$?
cat "$out"
cat "$err" >&2
first=$(printf '%s\n' "$prompt" | head -n 1)
if [ $rc -eq 0 ] && [ -n "${SG_SEED_FILE:-}" ] && [ "$first" = "# /write-tests-v2" ] \
   && [ -n "${SG_SEED_MARKER:-}" ] && [ ! -e "$SG_SEED_MARKER" ]; then
  mkdir -p tests/Dogfood.Tests
  cp "$SG_SEED_FILE" tests/Dogfood.Tests/
  : > "$SG_SEED_MARKER"
  echo "seeded $(basename "$SG_SEED_FILE") in $(pwd)" >> "${SG_SHIM_LOG:-/dev/null}"
fi
exit $rc
