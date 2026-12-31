#!/bin/sh
# Asks the operator to approve a candidate when an earlier outcome of the Run was not a success.
# Runs in the candidate folder; the target is the branch checked out in the start folder.
set -eu

report() { printf '{"outcome":"%s","summary":"%s"%s}' "$1" "$2" "${3:-}" > "$SMALL_GRAPH_REPORT"; }

# Question rounds (paused, undetermined) do not count; a report without a classification does.
triggers=$(jq -c '[.[] | select(.result != "success" and ((.state == "paused" and .result == "undetermined") | not))]' "$SMALL_GRAPH_PAST_REPORTS")

# What the decision is about, one fact a line.
evidence() {
    head=$(git rev-parse HEAD) || return 1
    status=$(git status --porcelain) || return 1
    changes=$( { printf '%s\n' "$status"; git diff HEAD; } | git hash-object --stdin) || return 1
    branch=$(git -C "$SMALL_GRAPH_START_FOLDER" rev-parse --abbrev-ref HEAD) || return 1
    target=$(git -C "$SMALL_GRAPH_START_FOLDER" rev-parse HEAD) || return 1
    clean=false
    [ -n "$status" ] || clean=true
    printf 'candidate-commit: %s\nclean: %s\nchanges: %s\ntarget-branch: %s\ntarget-commit: %s\n' \
        "$head" "$clean" "$changes" "$branch" "$target"
}

if [ -z "${SMALL_GRAPH_ANSWERS:-}" ]; then
    if [ "$triggers" = "[]" ]; then
        report not-needed "every earlier outcome succeeded"
        exit 0
    fi
    now=$(evidence)
else
    now=$(evidence)
    saved=$(jq -r .approval "$SMALL_GRAPH_PAUSE_ARTIFACTS")
    saved=$(head -n 5 "$saved")
    # Fails closed: one `answer` line, not continued onto a deeper-indented line, or it asks again.
    decision=$(awk '
        { sub(/\r$/, "") }
        col && NF { if (match($0, /[^ ]/) > col) value = ""; col = 0 }
        match($0, /^[ -]*answer:/) { n++; col = index($0, "a"); value = substr($0, RLENGTH + 1) }
        END { gsub(/^[ \t]+|[ \t]+$/, "", value); if (n == 1) print value }
    ' "$SMALL_GRAPH_ANSWERS")
    if [ "$now" = "$saved" ]; then
        case $decision in
            approve | '"approve"' | "'approve'") report approved "the operator approved"; exit 0 ;;
            decline | '"decline"' | "'decline'") report declined "the operator declined"; exit 0 ;;
        esac
    fi
fi

# Self-ignored, so that these files never make the candidate dirty or get committed.
dir=.small-graph/approve-if-recovered
mkdir -p "$dir"
echo '*' > "$dir/.gitignore"
printf '%s\n\nEarlier outcomes that need approval:\n%s\n' "$now" "$triggers" > "$dir/approval.md"
echo "Waiting for the operator to approve or decline the candidate described in the approval artifact." > "$dir/handoff.md"
cat > "$dir/questions.yaml" <<'END'
questions:
  - id: q1
    decision: Publish this candidate? Answer approve or decline.
    why: An earlier outcome of this Run was not a success; see the approval artifact.
    blocking: true
    follows: null
    status: open
END
report approval-required "an earlier outcome was not a success" \
    ",\"artifacts\":{\"handoff\":\"$dir/handoff.md\",\"approval\":\"$dir/approval.md\",\"questions\":\"$dir/questions.yaml\"}"
