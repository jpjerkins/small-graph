# Intent: Harden `Slug.From`

Harden the existing public static method `Dogfood.Slug.From(string input)` so it turns text into a URL slug. Keep the existing method signature and namespace (`Dogfood`).

## Requirements

1. The result is lowercase.
2. Only the ASCII letters `A-Z`/`a-z` and digits `0-9` of the **original input** are kept. Any run of one or more other characters, including every non-ASCII character (even one whose lowercase form is ASCII, such as the Kelvin sign U+212A), becomes a single `-`.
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
