# Intent: `Slug.From`

Add a public static class `Slug` to the `Demo` library (namespace `Demo`) with a method `static string From(string input)` that turns text into a URL slug.

## Requirements

1. The result is lowercase.
2. Only ASCII letters `a-z` and digits `0-9` are kept. Any run of one or more other characters (spaces, punctuation, non-ASCII letters, symbols) becomes a single `-`.
3. The result has no leading or trailing `-`.
4. An input with no ASCII letters or digits yields the empty string.
5. A `null` input throws `ArgumentNullException`.

## Examples

| Input | Result |
| --- | --- |
| `"Hello, World!"` | `"hello-world"` |
| `"  Many   spaces  "` | `"many-spaces"` |
| `"C# 14 & .NET 10"` | `"c-14-net-10"` |
| `"---"` | `""` |

## Out of scope

No other public API, no Unicode transliteration (`"café"` becomes `"caf"`), no length limits.
