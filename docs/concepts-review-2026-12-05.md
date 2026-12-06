# Concept-count review

2026-12-05

## The prompt

> The purpose of this repo is to maximize expressiveness while minimizing concept count. Read the repo and assess the design against that principle. Suggest specific improvements if you can think of any.

## Verdict

The core is genuinely expressive per concept — a sequential Flow of Jobs, a two-valued Outcome separated from execution status, evidence-first journals, and prompts-as-data. But the repo has drifted from its own principle at the edges: around a ~700-line conceptual kernel it now carries three semi-independent products (the factory, `capacity-check`, `loops`), two generations of flows and prompts, and docs that contradict the shipped behavior. A newcomer's concept count is probably 2–3× what the design needs, and every new milestone (worker dispatch, budgets, API) is queued to add more rather than reuse.

Context: full repo read (docs, flows, src, tests, skills, samples). The test suite passes, 1,196/1,196. No code was changed for this review.

## What's genuinely minimal (keep it)

- The split of `ExecStatus` (did the process run?) from `Outcome` (did the work succeed?) — most workflow engines conflate the two.
- Journal-derived state instead of a second database; the Run record and its directory as the unit of evidence.
- The onion layering with architecture tests keeping dependencies pointing inward (Domain ← Application ← Infrastructure/CLI).
- `read_only` / `confine_to` / `only_after_recovery` — authority scoping at the step level rather than trusting the agent. That's the right kind of complexity.
- Prompts as markdown next to the Flow YAML. The Flow *is* the process definition.

## Where concept count outruns expressiveness

### 1. Two generations of everything, both shipped

Eight flows (`code-change-v1..v4`, `config-change-v1`, `cleanup-v4`, `refactor-v4`, `reorganize-v4`) and prompts forked as `write-tests` / `write-tests-v2`, `pass-tests` / `pass-tests-v2`, `verify` / `verify-v2`. The five v4 flows share an identical eight-step tail (`MoveToWorktree` → … → `CleanUpWorktree`), roughly 70% of each file. Meanwhile README, the `factory-run` and `intent` skills, and docs still point at `code-change-v1.yaml` as the default; README and skills say "no retries or repair loops" (false since v4); `docs/cli.md` limitations say "One harness (Claude Code)" (there are three). Stale concepts are worse than no concepts — they teach the wrong system.

### 2. RulesEngine for recovery routing

`RulesEngineRouter.cs` plus the policy JSON files pull in `System.Linq.Dynamic.Core`, `FastExpressionCompiler`, and `FluentValidation` (confirmed in `obj/project.assets.json`; RulesEngine 6.0.1) — an expression evaluator and its supporting stack — to decide, per failure, one of ~7 recovery paths. The actual semantics are conjunctive equality on four string fields (`action`, `id`, `outcome`, `reason`). Worse, `FlowLoader.CheckPolicy` regex-parses the policy expressions to enforce "a rule naming a shared action must also match id", so the policy is a second program in a second language that the loader itself can only half-understand.

A first-match-wins table (~60 lines, no dependency) with fields `action`, `id` (list), `outcome`, `reason` would express every shipped policy identically and delete the regex hack and three transitive dependency trees.

### 3. Three harness adapters, one idea

`ClaudeAgent` (65 lines), `CodexAgent` (127), `OpenCodeAgent` (153) are the same adapter parameterized by argv construction and result interpretation — plus `AgentCapacity`, `IApiCapacity`/`ISubscriptionCapacity`, `CodexReader`, `OpenRouterReader`, plus `--agent` / `--harness` / `--model` on every subcommand (`run`, `approve`, `resume`, `loops propose`). The `IAgent` port is the right seam; the *surfacing* is tripled, and none of it is documented in the README (which presents Claude Code as the only harness).

### 4. `capacity-check` is a second product

~400 lines (`TokenBudgetPolicy` with Windows, Reserves, Vacations, DayKinds, Overrides, BalanceFloors; a TOML policy file via Tomlyn; three readers; `CapacityCheck`) plus ~450 lines of tests, plus a README section, `capacity/policy.md`, and `OPENROUTER_API_KEY` — for a tool that shares nothing with the factory except the binary and the word "capacity". The roadmap defers resource governance to a later milestone, so this is governance machinery ahead of its milestone. It needs an explicit decision: sibling tool with its own docs/binary, or out.

### 5. `loops` is a third, half-built product

`Loops.cs` + `Propose.cs` (~220 lines): derive Open Loops by re-scanning every journal, then *invoke an agent to propose next steps* — a Foreman appearing before the Foreman concept exists in the roadmap. The failure path already prints actionable guidance (`LoopGuidance` in `Cli.cs`); `small-graph loops propose` adds a whole interactive loop on top of that for what the roadmap itself classes as future work. Either promote Open Loops deliberately (file it into the roadmap, mark the ubiquitous-language entries "implemented") or fold the useful part (the guidance line) back into the Run output and drop the subcommand tree.

### 6. Schema surface vs. concept need

A `Step` carries 14 optional fields; roughly half are meaningful for only one Action, and `Step` is a 16-positional-parameter record. The loader validates strictly and rejects misplaced fields (genuinely good), but the *authoring* concept count is high. Grouping action-specific fields (e.g. `check:`, `inventory:`, `red:`) would cut the mental model roughly in half with no expressiveness lost. Lower priority than 1–5.

### 7. Ubiquitous language mixes eras

`docs/ubiquitous-language.md` lists Project, Foreman, Desk, Chief of Staff, Escalation, Resolution, Closure… alongside implemented terms (Flow, Step, Action, Run, Job, Attempt, Journal, Open Loop) with no marker distinguishing them. A newcomer cannot tell which words are real. Same disease in the guides generally: statements about the system that the system no longer matches (see #1).

### 8. Small duplication clusters

- `ApproveAsync` / `ResumeAsync` (~80% shared structure): parse awaiting-state, verify integrity, reopen the journal, continue driving. Roadmap 3.3 already plans to unify them — treat it as concept-count work, not refactoring, and do it before milestone 3.5 adds a third caller (the worker).
- `samples/recovery`, `samples/routing`, `samples/dogfood` overlap heavily; two are one-off fixtures.
- Job identity is recorded three ways: `JobRecord.Attempt`, the `attempt-<n>` evidence directory, and the `~2` suffix for re-run Steps.

## Suggested improvements, in order of payoff/effort

### Quick wins (hours)

1. **Truth pass on docs.** Pick one canonical flow (`code-change-v4`) and reference it everywhere: README quickstart, `skills/intent`, `skills/factory-run`, `docs/cli.md`. Delete or archive `code-change-v1..v3` and the `*-v1`/unsuffixed prompts (or move to `flows/archive/` with a one-line note). Fix "no retries or repair loops", "one harness", exit-code and verb tables; make `Cli.Usage` the canonical spec and derive docs from it.
2. **Split `ubiquitous-language.md`** into "Implemented" and "Reserved (do not cite as shipped)" — or badge each row.
3. **Consolidate samples** into one `samples/` tree with a README; drop `samples/routing` (its scenario lives in `RecoveryRoutingTests`).
4. **Extract the shared agent output interpreter** (JSON envelope → `JobResult`) used by all three agents; keep only argv-building per agent.

### Medium (a day or two)

5. **Replace RulesEngine with a small first-match table matcher**, ideally expressed in the flow YAML itself, e.g. `on: [{ when: { action: /pass-tests-v2, id: [implement, retry-implement], outcome: fail, reason: suspected_test_defect }, path: diagnose }]`. Drops three transitive dependencies, the regex validation hack in `FlowLoader.CheckPolicy`, and a whole language concept — with zero loss in what the four shipped policies express.
6. **Decide `capacity-check`'s home.** Either extract it to a sibling tool/repo, or keep it quarantined: its own README section clearly labeled "a sibling tool that shares the installer, not the factory". Cheapest respectable option is the quarantine; best option long-term is extraction, since it serves a different purpose (your subscription headroom, not Intent→verified change).
7. **Unify approve/resume** (roadmap 3.3) ahead of any worker dispatch work.

### Structural (decide deliberately)

8. **A concept budget.** Add a one-page rule to the repo: a new concept requires (a) a reservation in `ubiquitous-language.md` marked *planned*, (b) a short ADR, (c) an explicit answer to "what existing concept does this replace or shrink?" Creation requires deletion. Milestones 3.4–3.8 each carry candidate concepts; the budget is what stops them accumulating.
9. **Resolve `loops`.** Either cut the subcommand tree to the guidance line, or commit to Open Loops as a real feature: file it into the roadmap, mark the language entries implemented, and define closure semantics properly.
10. **Group Step fields per action** (`red:`, `inventory:`, …) if Flow authoring should stay teachable as more `Check*` actions arrive — defer if no new ones are planned.
11. **Naming.** `small-graph` (binary, docs, `.small-graph/`), `SmallFactory` (solution, projects, namespaces), "the factory" (prose) are three names for one thing. Pick one and rename, or state the mapping once in the README.

## Two cautions

- This is **not** an argument to delete the recovery machinery. It is where the repo earned its evidence (the dogfood runs, the Journal record). The problem is that it arrived as a new *layer* — rules engine + policy files + v2 prompts + new Step fields — instead of consolidating what was already there.
- The test suite (1,196 tests, architecture-enforced layering) is exactly what makes the aggressive deletion above safe. Use it as the refactoring harness: delete, run, see what breaks.

## If only one thing happens

Do item 1 (truth pass) and item 5 (drop RulesEngine). The first makes the repo describe itself honestly; the second removes the largest single chunk of gratuitous concept mass. Both are small; together they would take the remaining work in this list from "controversial" to "obvious".

---

## Appendix: questions raised on this review, with answers

*Asked by the author after reading the report; kept verbatim along with the answers.*

### Q1. What did you mean by "the `IAgent` port is the right seam; the *surfacing* doesn't need to be three times"?

Two different things live in the agent integration, and they cost very differently.

**The seam (good):** `IAgent` with `Name`, `Capacity`, and `AskAsync(AgentRequest)` is one small contract. The factory core — `AgenticRunner`, `JobResult`, the recovery machinery — knows nothing about flags, JSON envelopes, or vendors. That is the part worth keeping, and it is why adding a harness was ever feasible at all.

**The surfacing (bad):** everything *around* the port got tripled:

- `--agent` / `--harness` / `--model` on `run`, `approve`, `resume`, *and* `loops propose` (and `capacity-check` has its own dance). Each new harness adds a flag dimension to every existing command.
- A capacity reader per harness (`CodexReader`, `OpenRouterReader`, Claude's usage read), an env var (`OPENROUTER_API_KEY`), and a help text on `Usage` that has to enumerate all three.
- Docs drift: the README documents Claude only, so the other two exist primarily in `--help` text and code — the complexity cost is paid while the knowledge isn't shared.

Why it matters: each of those touchpoints is a place a newcomer must learn ("which flags go with which agent?"), and a place the agents can drift apart silently. The expressiveness gained over a single well-chosen harness is near zero for the factory's actual purpose — one agent making the change, one checking it.

The minimal form: pick one default harness, keep `IAgent` (it is cheap and honest), keep the other adapters in-tree if the option is valued, but surface only `--agent {claude,codex,opencode}` (one flag, not a matrix), document one canonical path, and treat the rest as "supported, not taught". The day a second harness is genuinely used regularly, the docs can grow; until then they are paying rent.

### Q2. I'm very interested in your 5th point. Would love to hear about a potential architecture that would make the loops concept completely optional, perhaps offered as a plugin for small-graph.

(This is finding 5, `loops` as a half-built third product.) The key fact that makes this cheap: **`loops` is already a projection over the Journal, not part of the execution path.** `Loops.Outstanding` opens every `journal.jsonl`, folds `loop_id` / `loop.closed` events, and renders a list. `loops propose` shells out to an agent to narrate it. `loops close` appends one `loop.closed` line. Nothing in the Run engine, the recovery logic, or the evidence model depends on any of it. The only things the core contributes are (a) three journal keys on terminal failure (`loop_id`, `loop_owner`, `loop_job`, plus `loop_evidence`), and (b) the process itself.

So "optional" doesn't require a plugin system — it requires the Journal to be treated as the stable contract and everything downstream of it to be optional tools. Concretely:

**Option A — external tool over the Journal (recommended).**

1. Promote the journal keys (`loop_id`, `owner`, `evidence`, `loop.closed`) from implementation details to *documented schema* in `docs/cli.md`. They are already nearly that.
2. Move `Loops.cs`, `Propose.cs`, and the `loops` subcommand out into a sibling tool (own repo or a second wrapper script). It reads `$RUNS_DIR/*/journal.jsonl` and does what it does today. Roughly 250 lines move; the core loses a command verb and gains nothing it needs.
3. The core keeps only: on failure, write the `loop_*` fields and print the one-line "Open Loop X — run …" guidance. That is ~5 lines.

```
small-graph run ...                 → journal gets loop_id on failure
small-graph-loops list|propose|close  → optional, separate
```

Zero new concepts inside small-graph; the open-loop tool is completely unaware of Runs, Flows, or Jobs — only of JSONL events. That is maximal decoupling using machinery that already exists.

**Option B — in-tree plugin dir (`--plugins`, discovered assemblies).** Technically possible, but the wrong shape of answer: a plugin host (discovery, versioning, security boundary, config) is a bigger new concept than the feature being optionalized. You would pay five concepts to delete one.

**The principle underneath:** an optional feature should degrade by *absence*, not by *conditional presence inside the core*. If `loops` disappears tomorrow, the factory still verifies changes fine — the only residue is a slightly richer failure journal, tolerated forever because journals are append-only evidence anyway. The test to apply: deleting the feature should require deleting no core code paths, only files. Option A passes; Option B does not.

One honest caveat: if several such satellites are planned (loops today, an approvals UI, a cost report later), a *shared tiny library* (e.g. `SmallGraph.Journal` — journal reader + record types) beats copying JSONL parsing into each one. Still not a plugin system; just a library.

### Q3. I get the general point you're making in 6, but didn't understand the details. Can you ELI5 the categories of fields you see in the Step spec? And I think your use of the word "authoring" means "the operator needs to know a lot of concepts to author a new Step." — correct me if that's a bad read.

Your read of "authoring" is correct: the cost is paid by whoever writes or edits the flow YAML, every time they touch it — not at run time.

ELI5: every Step answers four questions, one group of fields per question. Today all four groups live in one flat 14-field namespace instead of under the question they answer.

1. **"What is this step?"** — `action` (the only mandatory field, the only one every step has), `id` (its name for routing/evidence), `timeout_minutes` (how long before the Runner gives up).
2. **"What does the check *check*?"** — payload for the Check* family only: `command`, `coverage_dir`, `min_line_rate` (`CheckTests`, `CheckCommand`, `CheckRed`, `CheckTestInventory`); `test_name` + `expected_failure` + `base_commit` (`CheckRed` specifically); `frozen` (`CheckTestInventory` only). None of these mean anything on an agentic step; the loader rejects them there — but you only learn that by reading either the validation code or a long docs table.
3. **"What is an agentic step *allowed* to touch?"** — `read_only`, `confine_to` (path prefix the step may modify). Only meaningful on agentic steps.
4. **"How does this step plug into the *graph*?"** — `route_on: [fail]` (on failure, route into recovery), `only_after_recovery` (run only if a recovery path fired). These are flow control, not step work.

The practical cost: a flow author must know, per field, which action(s) accept it — a cross-product of 14 fields × 12 deterministic actions and the `/agentic` family, enforced by `FlowLoader` error messages rather than by shape. The compact restatement:

```yaml
- action: CheckTests
  id: tests
  check: { command: 'dotnet test ...', coverage_dir: .small-graph-coverage, min_line_rate: 0.80 }
  route_on: [fail]
```

That is: nest group 2 under one `check:` key (group 3 could likewise become `confine:` later, though it's only two fields). The top-level Step surface becomes `action`, `id`, `timeout_minutes`, `check`, `route_on`, `only_after_recovery` — about six concepts, half the current count, and the "which fields belong to checks" question is answered structurally by the YAML's shape instead of by validation error messages. Most of the `*-only-valid-for-action-X` branches in `Flow.Steps.cs` disappear.

Not free: it is a breaking change to flow authoring (in practice your own 3–4 flow files), and it does not shrink what the *runner* knows — only the *reader's* burden. Worth doing if Flow authoring is meant to be a teachable skill, which the lessons project says it is. Lower priority than findings 1–5.

### Q4. It seems your opinion is that "small" graph isn't really small anymore, and moving some features out into plugins would improve the "expressiveness-to-concept ratio" a great deal?

Honest answer: the **kernel** is as small as ever — arguably ideas packed tighter into it (outcome routing, confined recovery, approval gate). The **distribution** is what outgrew "small": one binary, one file set, one install, carrying the factory plus a capacity oracle plus an open-loop tracker plus a thicket of flags, and eleven flow/prompt files where four would do. So:

- Moving things out into **separately installed extras over a documented journal contract** (Q2's Option A) raises the expressiveness-to-concept ratio a lot, because it removes whole tools from every newcomer's mental model at the cost of one documented JSONL schema.
- Moving things out into a **plugin system does the opposite** — it adds the single biggest new concept (a loader and its rules) to save the smallest one.
- And some ratio wins cost nothing at all: deleting the stale v1/v2 flows and prompts, and deleting the stale docs claims. "Small" is partly a maintenance disposition — deleting what is superseded is most of what keeps a design small.

So the real position is not "small-graph isn't small anymore" — it is that **the core never stopped being small, but the repo stopped acting like it, and acted as if all four products were one product.** The fix is mostly subtraction and boundary-drawing, not new architecture. If after that the kernel itself felt too big, that would be a different finding — but it is not visible yet: Flow / Step / Job / Outcome / Journal-as-contract is about as lean as a verifiable-execution core gets.

One caveat worth stating plainly: several of these judgments (which example flow ships, whether to split the repo, whether to keep the Codex/OpenCode support) are product/ownership calls, not engineering ones. The analysis shows where the concept mass sits; which cuts to actually make depends on audience and appetite — but the direction (fewer, sharper concepts; optional things optional) is independent of those calls.

---

## Appendix B: the fork question — teaching artifact vs. personal tool

*Follow-up discussion, added 2026-12-06. The owner's framing is preserved as stated, followed by the response.*

### The options on the table

> Here are the main options:
>
> - **Fork the repo**: Fork the current repo — perhaps calling the new repo "large-graph" — and revert (better: *rewind*) the small-graph repo to the point where it represents a proper "teaching repo".
> - **Separate-out installable extras**: Define the seams where new assemblies or programs could be dropped in to provide optional features. You've already described several candidates, and I have plenty more in my roadmap planned. Doesn't need to be a full "plug-in system" with online catalog, store, and with listing fees; could just be documented interfaces and folders where implementations are looked-for. Even if I go with the next option, I need to define what "Done" is for the "learning/teaching repo" and what belongs external to it.
> - **Design back to small**: Consider solutions like your suggestion about eliminating the MS Rules Engine — careful, thoughtful design of components that provide needed features. I can't help but think that desks, open loops, and certain other concepts could be designed well-enough to raise the expressiveness-to-concepts ratio back up.
>
> I had too many purposes in-mind. A learning project for me becoming a teaching project for others are compatible. But a fully-featured factory to manage my subscription limits and my attention is not. And it was when I started growing the former into the latter (and simultaneously stopped designing hands-on) that "distribution" starting gaining weight. So the goal is to figure-out how to meet the "teaching" goal (perhaps better: "Where to stop" for that) while growing what is truly the most successful factory I've built to-date into what I need personally. Thoughts?

### Response

Honest read, after staring at the actual tree rather than the options in the abstract: **options 2 and 3 are the same project; option 1 is a packaging decision you should make only after they're done.** And the teaching/personal split is real — but there's a cleaner line through it than "rewind".

**Why rewind is fragile.** "Rewind small-graph to the teaching state" assumes some commit *is* the teaching repo. But the repo at any past commit is whatever was half-finished that week — scaffolding, mid-slice migrations, red-tests merge commits, samples nobody asked for. You'd be curating an archaeological layer, not a lesson. The alternative — replaying the history as a teaching narrative — is nobler and is real work nobody should volunteer for. And two repos means two CIs, duplicated skills/install/docs, and a cherry-pick tax on every core fix, forever. Forks quietly die unless the core is already small and stable, which is exactly what option 3 is for.

**The inversion that matters.** Option 3 (design back to small) is not an alternative to the fork decision — it is the *prerequisite* for any of them. If the core shrinks to: Flow, Step, Job, Outcome, Journal, one Flow family, honest docs, no RulesEngine, unified approve/resume, `capacity-check` behind a seam — then:

- Option 2 costs almost nothing: extras are folders or tiny sibling assemblies that depend on the core, never the reverse, enforced by the existing architecture tests extended to "core does not reference extras". No plugin manager, no discovery, no config file — just one-way dependencies and a convention ("extras live in `extras/` or a separate repo; core never references them").
- Option 1 becomes trivially viable too: a teach tag or fork is cheap once the core is small and honest.

So the order is forced: **3 first, 2 as the steady state, 1 only if the extras start needing their own release cadence.**

**On extras vs. plugins, since a plugin system was half-described above:** resist it. "Folders we look in + documented interfaces" works precisely because it is not a runtime plugin system — no versioning protocol, no lifecycle, no security surface. Define the seams as *data contracts*, not code interfaces: the journal JSONL schema, the `run.yaml` shape, exit codes, the Flow YAML schema. Extras consume those; they don't get loaded into the process. `capacity-check`, `loops`, desks, a future OpenClaw host — all can live behind "reads/writes the run directory" semantics. The day in-proc plugins are genuinely needed, the cost of deleting a folder of extras will be obviously zero — that's the test.

**Where teaching stops (the hard part).** Draw the boundary by what the lesson requires, not by what feels polite:

- **In the teaching artifact:** Intent, Flow, Step, Action, Runner, `Outcome` vs `ExecutionStatus`, Journal, evidence, Run as isolated work, one canonical Flow (v4 semantics, renamed), one harness, failure as data. Enough to run the demo, read the journal, and explain the outcome — and not one concept more.
- **Taught as narrative, not shipped:** recovery routing, approval gates, confined agents. The lesson *references* them ("here's what happens next in the real tool") without requiring them to run. A story beat, not a feature flag.
- **Outside teaching entirely:** capacity-check, loops/open-loops as a CLI, desks, budgets, worker dispatch, PWA. These exist because they serve the owner's attention and subscriptions. They are the reason this repo exists for its owner — and precisely what makes it not-a-lesson.

A useful smell test: if a learner can't fault the behavior by reading one file and running one command, it doesn't belong in the teaching surface. `capacity-check` fails that test gloriously.

**Practical mechanics, if you take this route:** don't rewind — **tag**. Mark `teach/0.1` (or `lesson-0-complete`) after the cleanup lands, and point `docs/lessons/` at the tag, not `main`. `main` keeps growing; the lessons stay reproducible; nobody force-pushes history or maintains two divergent copies. If this is later outgrown (extras evolving weekly, docs splitting audiences), then split the repo — with the confidence of forking a small, true core rather than an accretion.

**One process note, since it was named:** "stopped designing hands-on" is the actual root cause — not the lack of an extras mechanism. Whichever boundary is drawn, give it teeth the way the architecture already has teeth: an architecture test that fails if core gains a dependency or folder outside an allowlist; a concept-budget rule (new concept ⇒ ADR + a deletion) applied to the owner's feature impulses, not just the factory's; and a recurring "is this still one sentence?" test on every named concept. That catches drift at the moment it starts, which is the only cheap time to catch it — and it is the same discipline that made the kernel good in the first place.

None of this commits anyone to anything today. Sequencing suggestion: (1) docs truth pass + RulesEngine removal + flow consolidation; (2) draw the extras seam and move capacity-check and loops behind it; (3) tag the teaching snapshot and rewire the lessons to it; (4) stop — and let option 1 remain available rather than taken preemptively.
