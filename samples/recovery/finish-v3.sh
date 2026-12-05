#!/bin/sh
set -eu

if [ "$#" -lt 1 ] || [ "$#" -gt 2 ]; then
    echo "Usage: $0 <run-id> [claude-executable]" >&2
    exit 1
fi

run_id=$1
if ! printf '%s\n' "$run_id" | grep -Eq '^[0-9]{8}T[0-9]{6}Z-[0-9a-f]{4}$'; then
    echo "Invalid Run ID: $run_id" >&2
    exit 1
fi

cd "$(dirname "$0")/../.."
workspace=$(pwd -P)
worktree="$workspace/.small-graph/worktrees/$run_id"
intent="$workspace/.small-graph/runs/$run_id/intent.md"
harness=${2:-claude}

if [ ! -d "$worktree" ] || [ ! -f "$intent" ]; then
    echo "Expected the original worktree and Intent for Run $run_id under $workspace/.small-graph" >&2
    exit 1
fi

if [ "$(git -C "$worktree" rev-parse --show-toplevel)" != "$worktree" ] ||
   [ "$(git -C "$worktree" rev-parse --path-format=absolute --git-common-dir)" != "$(git rev-parse --path-format=absolute --git-common-dir)" ] ||
   [ "$(git -C "$worktree" branch --show-current)" != "$run_id" ]; then
    echo "Expected $worktree to be on branch $run_id in this repository" >&2
    exit 1
fi

target_branch=$(git symbolic-ref --quiet --short refs/remotes/origin/HEAD || true)
target_branch=${target_branch#origin/}
target_branch=${target_branch:-main}
if [ "$(git branch --show-current)" != "$target_branch" ] || ! git diff --cached --quiet ||
   git rev-parse --verify --quiet MERGE_HEAD >/dev/null; then
    echo "Expected $target_branch at $workspace with no staged changes or merge in progress" >&2
    exit 1
fi

SMALL_GRAPH_HOME="$workspace" dotnet run --project src/SmallFactory -- run \
    --flow samples/recovery/finish-v3.yaml --intent "$intent" \
    --workspace "$worktree" --harness "$harness"

candidate=$(git -C "$worktree" rev-parse HEAD)
git merge --no-ff --no-edit "$candidate" || {
    if git rev-parse --verify --quiet MERGE_HEAD >/dev/null; then
        git merge --abort
    fi
    exit 1
}
git push origin "HEAD:refs/heads/$target_branch"
git worktree remove "$worktree"
git branch -d "$run_id"
