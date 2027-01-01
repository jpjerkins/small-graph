#!/bin/sh
# Scripted harness for the slice 3.6d dogfood (docs/dogfood-v4-new-engine.md).
# Deterministic agentic outcomes with real file effects; $SG36D_STATE is the scenario state dir.
# $1 is normally -p, $2 is the prompt (same convention as CodeChangeV4Tests' scripted harness).
set -u
STATE=${SG36D_STATE:?set SG36D_STATE to the scenario state directory}
mkdir -p "$STATE"
printf '%s\n' "$*" >> "$STATE/harness-args.log"
printf '%s' "${2:-}" > "$STATE/last-prompt.txt"

next() {
  n=$(($(cat "$STATE/n-$1" 2>/dev/null || echo 0) + 1)); echo "$n" > "$STATE/n-$1"
}
emit() { printf '{"type":"result","subtype":"success","is_error":false,"structured_output":{"outcome":"%s","summary":"s"%s}}' "$1" "${2:-}"; }
echo "$(pwd -P)" >> "$STATE/harness.log"

impl_defective() {
cat > src/Dogfood/Slug.cs <<'EOF'
using System.Text;

namespace Dogfood;

public static class Slug
{
    public static string From(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var sb = new StringBuilder();
        foreach (var c in input.ToLowerInvariant())
        {
            var ch = char.IsAsciiLetterOrDigit(c) ? c : '-';
            if (sb.Length == 0 || sb[^1] != '-' || ch != '-') sb.Append(ch);
        }
        return sb.ToString();
    }
}
EOF
}

impl_correct() {
cat > src/Dogfood/Slug.cs <<'EOF'
using System.Text;

namespace Dogfood;

public static class Slug
{
    public static string From(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var sb = new StringBuilder();
        foreach (var c in input)
        {
            var ch = char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-';
            if (sb.Length == 0 || sb[^1] != '-' || ch != '-') sb.Append(ch);
        }
        return sb.ToString().Trim('-');
    }
}
EOF
}

case "${2:-}" in
"# /write-tests-v2"*)
  next write
  cat > tests/Dogfood.Tests/SlugHardeningTests.cs <<'EOF'
namespace Dogfood.Tests;

public class SlugHardeningTests
{
    [Fact]
    public void From_HelloWorld() =>
        Assert.Equal("hello-world", Slug.From("Hello World"));

    [Fact]
    public void From_TrimsEdges() =>
        Assert.Equal("-hello-", Slug.From("  Hello  "));
}
EOF
  emit pass ;;
"# /pass-tests-v2"*)
  next pass
  if [ "$n" -eq 1 ]; then impl_defective; else impl_correct; fi
  emit pass ;;
"# /verify-v2"*)
  next verify
  if [ "$n" -eq 1 ]; then emit test-defect; else emit pass; fi ;;
"# /diagnose-test-failure"*)
  emit test-defect ',"test-name":"Dogfood.Tests.SlugHardeningTests.From_TrimsEdges","expected-failure":"Expected: \"hello\""'; ;;
"# /repair-tests"*)
  next repair
  printf '%s' "$2" > "$STATE/repair-prompt-$n.log"
  if [ "$n" -eq 1 ]; then
    mkdir -p .small-graph/repair
    echo '*' > .small-graph/repair/.gitignore
    cat > .small-graph/repair/handoff.md <<'EOF'
HANDOFF-36D: From_TrimsEdges expects "-hello-" for "  Hello  ", but Intent requirement 3 says the result has no leading or trailing hyphen, so the test (not the implementation) is wrong. Should the repaired expectation be "hello"?
EOF
    cat > .small-graph/repair/questions.yaml <<'EOF'
questions:
  - id: q1
    decision: Should the repaired edge test expect hello without surrounding hyphens
    why: requirement 3 forbids a leading or trailing hyphen and the diagnosis found a test defect
    blocking: true
    follows: null
    status: open
  - id: q2
    decision: Which license applies
    why: it shapes the headers
    blocking: false
    follows: q1
    status: open
EOF
    emit blocked ',"artifacts":{"handoff":".small-graph/repair/handoff.md","questions":".small-graph/repair/questions.yaml"}'
  else
    sed -i 's/"-hello-"/"hello"/' tests/Dogfood.Tests/SlugHardeningTests.cs
    emit pass
  fi ;;
*) echo "unexpected prompt: ${2:-}" >> "$STATE/harness.log"; exit 64 ;;
esac
