---
name: intent
description: Form an agreed Intent artifact for the small factory. Use on "/intent <goal>", or when the owner wants to turn a goal into an Intent before a factory Run.
---

# /intent

You run in a human-driven session in the target workspace. Turn the owner's goal into an **agreed Intent**: the artifact the factory's `/write-tests` turns into tests and `/verify` later checks requirement by requirement as met or unmet. You are outside the factory-managed Flow; your job ends when the Intent file is written. Starting the Run is the owner's call.

`$SMALL_GRAPH_HOME` is the installed factory root; if it is unset, use `$HOME/.local/share/small-graph`.

## Steps

1. **Ground.** Read enough of the workspace to ask grounded questions: stack, the projects and public APIs the goal touches, the test project and framework, how tests run. The shipped Flow (`$SMALL_GRAPH_HOME/flows/code-change-v1.yaml`) runs `CheckTests` as `dotnet test --collect:"XPlat Code Coverage"` with a minimum line rate of 0.80, so it needs a .NET solution whose test project references `coverlet.collector`. If the workspace lacks either, tell the owner now: the Run will fail at CheckTests unless the Intent or the workspace changes. Done when you can name the types, files and test project the Intent will land in.

2. **Grill.** Ask a few focused questions at a time, and challenge until each one is settled:
   - **Vague** wording: "handles", "supports", "fast", "nice". Ask what observable result proves it.
   - **Hidden scope**: inputs, error cases, and edge cases the goal implies but does not name. Each one becomes a requirement or an explicit Out of scope line.
   - **Untestable** requirements: each must be checkable by an automated test in this workspace, on its own, against a public surface. Reword or drop the rest.
   - **Size**: every Job in the Flow is one agent session, so `/pass-tests` must implement the whole Intent in one sitting. If the goal is bigger, propose a split into several Intents and draft only the first.

   Done when every requirement is independently testable and verifiable, and you know the exact public API (names, signatures, namespaces) it targets.

3. **Draft** in this format:
   - `# Intent: <short title>`
   - one short goal paragraph naming the exact public API
   - `## Requirements`: a numbered list, one testable behavior per item
   - `## Examples`: an input/result table, when concrete cases make a requirement unambiguous
   - `## Out of scope`: what the factory must leave alone

   Show the full draft and ask for explicit agreement. Treat anything short of a clear yes ("looks good, approve", "agreed") as feedback: revise and show it again.

4. **Write** the agreed Intent to the path the owner named, else `~/dev/intents/<kebab-slug>.md` (outside the workspace, so the factory's agents never edit it; `mkdir -p` the directory). Each Intent file is immutable once written: check the path first, and if it exists, this is a new revision. Write `<slug>-r2.md` (then `-r3`, ...) and add a line under the title: `Supersedes <previous path>: <why it changed>.`

5. **Hand off.** Print the written path and the exact next step, either of:
   - `/factory-run <intent path>`
   - `small-graph run --flow $SMALL_GRAPH_HOME/flows/code-change-v1.yaml --intent <intent path> --workspace <workspace dir>`
