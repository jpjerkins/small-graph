#!/bin/sh
# Creates a fresh dogfood scenario (origin + work + runs + harness) for flows/code-change-v4.yaml.
set -eu
scenario=${1:-}
case "$scenario" in happy|repair|escalate) ;; *) echo "usage: $0 <happy|repair|escalate>" >&2; exit 3 ;; esac

sg=$(cd "$(dirname "$0")/.." && pwd -P)
root=${DOGFOOD_ROOT:-$HOME/dev/small-graph-dogfood}
mkdir -p "$root"
root=$(cd "$root" && pwd -P)
case "$root/" in "$sg"/*) echo "DOGFOOD_ROOT ($root) must be outside the checkout ($sg)" >&2; exit 1 ;; esac

src=$sg/samples/dogfood
dir=$root/$scenario-$(date -u +%Y%m%dT%H%M%SZ)
mkdir "$dir" "$dir/runs"
git init -q --bare -b main "$dir/origin.git"
cp -R "$src/fixture" "$dir/work"
cp "$src/intent.md" "$dir/intent.md"

seed=
if [ "$scenario" = repair ]; then
  cp "$src/seed/SeededDefectTests.cs" "$dir/SeededDefectTests.cs"
  seed=$dir/SeededDefectTests.cs
fi
cat > "$dir/harness" <<EOF
#!/bin/sh
export SG_SEED_FILE='$seed'
export SG_SEED_MARKER='$dir/seeded.marker'
export SG_SHIM_LOG='$dir/shim.log'
exec '$src/harness.sh' "\$@"
EOF
chmod +x "$dir/harness"

cd "$dir/work"
git init -q -b main
git config user.name "Dogfood"
git config user.email "dogfood@example.invalid"
git add -A
git commit -q -m "Fixture baseline"
git remote add origin "$dir/origin.git"
git push -q -u origin main
git remote set-head origin main
if [ "$scenario" = escalate ]; then
  cp "$src/obsolete/ObsoleteSlugTests.cs" tests/Dogfood.Tests/
  git add -A
  git commit -q -m "Add obsolete baseline assertion"
  git push -q origin main
fi

dotnet test >/dev/null || { echo "baseline tests failed in $dir/work" >&2; exit 1; }
[ -z "$(git status --porcelain)" ] || { echo "work tree dirty after baseline test" >&2; git status --porcelain >&2; exit 1; }
[ "$(git rev-parse main)" = "$(git rev-parse origin/main)" ] || { echo "main != origin/main" >&2; exit 1; }

run="dotnet run --project $sg/src/SmallFactory -- run --flow $sg/flows/code-change-v4.yaml --intent $dir/intent.md --workspace $dir/work --runs-dir $dir/runs --harness $dir/harness"
approve="dotnet run --project $sg/src/SmallFactory -- approve <run-id> --runs-dir $dir/runs --harness $dir/harness"
printf '%s\n%s\n' "$run" "$approve" > "$dir/COMMANDS.txt"
echo "$dir"
echo "$run"
echo "$approve"
