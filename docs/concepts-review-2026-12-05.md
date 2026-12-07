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

---

## Appendix C: data contracts — budgets, satellites, and hooks

*Discussion continued 2026-12-06: from the fork question into the design of an enforcement seam. The owner's questions are preserved as stated, followed by the answers.*

### C1. The question — managing and enforcing subscription budgets, with the satellite optional

> One more question about "data contracts" instead of versioned interfaces: The need I would love to have is a way for the system to manage and enforce subscription limit usage budget "policies". That means not only having the ability to do a capacity check, but also having the system know when it needs to pause work until limits get reset, or knowing to move work from a limit-constrained agent to another one that isn't close to its limits.
>
> How would you design such data contracts in a way that keeps the satellite process for constraint checking and budget enforcement optional?

**Response:** Both the capacity readers and the policy currently live in-tree (see finding 4). If budgets are to be manageable and enforceable, the enforcement logic should be a satellite process — queryable and optional — rather than compiled into the core. The answer falls out of one observation about the existing codebase: **the core already talks to everything through subprocesses and JSON** — `git`, `/bin/sh -c`, `claude -p --json-schema`. Nothing about an enforcement satellite wants or needs an assembly reference. The contract should be the same shape trusted everywhere else: argv in, JSON out, exit code says coarse verdict, schema says the rest.

**The key move: the core asks one question, the satellite owns every answer to it.**

The core never learns windows, reserves, thresholds, vacations, balance floors, or how a reading is taken. It asks, before each Job starts: "now?" It accepts: admit, hold (until when?), deny. Everything else — parsing API responses, applying TOML, deciding margins — lives in the satellite. If the satellite were ripped out tomorrow, the core asks nobody and runs.

**Three contracts — the entire surface:**

1. `check` (core → satellite, before an agentic Job starts), with `verdict` (satellite → core) in reply:

```jsonc
// check: stdin or argv — core vocabulary only
{ "v": 1, "run_id": "20261206T…", "job_id": "2-pass-tests-v2",
  "step": "/pass-tests-v2", "agent": "claude", "model": null,
  "est_cost_usd": null }               // optional, if you ever guess it

// verdict: stdout
{ "v": 1, "verdict": "admit" }          // proceed
{ "v": 1, "verdict": "hold",
  "reason": "7d 96% of 93% allowed; resets in 2d 4h",
  "retry_at": "2026-12-08T18:00:00Z" }  // park the Run, say when
{ "v": 1, "verdict": "deny",
  "reason": "balance $4.10 below floor $5.00" }  // needs the human
{ "v": 1, "verdict": "admit",
  "agent": "codex",                     // optional routing hint
  "reason": "claude at 91% 5h, codex at 34%" }
```

2. `report` (core → satellite, after every agentic Job): append-only JSONL, fire-and-forget —

```jsonc
{ "v": 1, "run_id": "…", "job_id": "…", "agent": "claude",
  "cost_usd": 0.21, "session_id": "…", "ended": "…" }
```

**Deliberately not a subprocess call for reporting:** accounting is advisory, so it should never add latency or failure modes to the hot path. `check` is synchronous and bounded; `report` is best-effort append.

The satellite tails the file; loss is tolerable — the subscription API reading is ground truth, the report exists only for margins ("pass-tests typically spends $0.40; only room for 2 more before reset") and audit. Ordering across Jobs is all that matters.

3. No third contract — the parking state is the core's own, generalized (see C2): `awaiting` with `reason: budget` and `retry_at` replaces today's `awaiting_answers`/`awaiting_approval` special cases.

**What this does to the pause machinery — this is the important part.** You currently have `awaiting_answers` and `awaiting_approval`: two special cases of one concept, "the Run is stopped until an external decision arrives." A budget hold is the same concept with a third payload. Don't add a third pause path; *collapse* the three into one waiting state with a reason and optional `retry_at`. `small-graph resume` re-asks: satellite says admit → continue; hold → stay parked and exit 0 with the reason; deny → surfaces as a failed/paused run needing you. That deletes code as it adds capability, which is the right direction of travel.

**Keeping it optional:** the core carries one config key (a `budget:` executable path on the Flow, or `SMALL_GRAPH_BUDGET_HOOK`), the three tiny JSON shapes, the generalized waiting state, and journal events (`budget.held` / `budget.resumed`) — roughly 150 lines. Absent the key, behavior is byte-identical to today, and the teaching Flow never mentions it. The satellite is the existing `capacity-check` grown up: same readers, same TOML policy, now with a `--hook` mode beside `--check` — one binary, two verbs, outside the factory. As with lessons versus the repo, the *absence* of the satellite must degrade the feature, never the Run.

**Failure semantics — the contract's character:**

| Satellite state | Behavior | Why |
|---|---|---|
| No hook configured | No enforcement, zero overhead | Optionality of the whole feature |
| Hook configured, binary missing | Hold + loud error, never spend | A gate that fails must not wave work through |
| Hook errors / times out (10s) | Hold with reason, park | Consistent with today's "policy unusable → HOLD" |
| Malformed verdict JSON | Hold + loud error | Never guess an admission |
| Valid verdict | Obey it | The contract is the contract |

The asymmetry is explicit: **absence means permissive; presence means fail-closed.** For a teaching artifact the default is permissive; for an owner who opted into enforcement, presence is binding. Document this or someone will expect the other default.

**Honest limits:** enforcement happens at **Job boundaries only** — an in-flight agent cannot be yanked, "pause until reset" means the Run parks before the next Job and someone (human, cron, later the milestone-3 worker) runs `resume` after `retry_at`. Routing via `verdict.agent` implies the core actually honors the hint, which conflicts with "one default harness" — gate first, route second. Margins in the TOML are always the real enforcement; the verdict is their readout, and the core must never annotate or second-guess the arithmetic.

**Where this lands:** this is Milestone 3.7 designed properly, and it suggests the open screen question — "is the enforcement a satellite, or is capacity just your own Foreman?" — may have a third answer: it is the same shape as the approval gate, automated by a clock instead of a human. One waiting concept, three decision sources (you, the questions you asked, your budget) — if that lands cleanly, it will be the strongest evidence yet that the kernel absorbed "budget enforcement" without new concepts, which is the founding principle.

**Before building:** (a) settle routing vs. gating — it changes the verdict schema's meaning; (b) the cron/worker resumption story — "parked until limits reset" with only human `resume` is a feature with a manual step hiding in it.

### C2. The follow-up — is a pre-Job budget hold really the same mechanism as an answers/approval pause?

> Questions about your response:
>
> - `awaiting_answers` and `awaiting_approval` are both examples where the agent ran and specifically asked for something. `awaiting_budget` (or `awaiting_job_start_clearance` - see below) is triggered by something before the job ever starts - no handoff file involved. Curious if you'd still say that's the same mechanism. At a minimum, the "restart prompt" would need to contain different instructions simply due to the lack of handoff file... but that could be handled.
> - Curious your thoughts about keeping the suggested hook more generic, and the possibility open for multiple such hooks to be configured. Something like "before_agentic_job_start" or similar, with return structure including not only the three values you suggest on "when/whether" to start the job, but perhaps returning that for each supported agent, or recommending which configured agent to start the job with. I'm not married to this hook concept or this contract, but I rather like taking the dependency direction guidance from "ports and adapters architecture", and keeping the hooks grounded in concepts from the core only, and not including any concepts from optional hook implementations. Obviously, if multiple such hooks could be configured, I would think the semantics of the hook should be such that having multiple of them configured at the same time shouldn't cause hard logic problems for any possible combination of responses from the various configured hooks of that type. This design might also turn handling of "open loops" into another kind of hook call, and there are probably other possible hooks the core could expose.

**Response, on the pause-mechanism question:** Not the same *payload*, and the objector named the precise reason. The clean carve:

- **Yield waits** (`needs_answers`): produced by a Job, mid-flight. An Attempt exists, a handoff file exists, a worktree digest is pinned; resume re-invokes the *same* Job with the answers.
- **Gate waits** (`AwaitApproval` — already gate-shaped — and your budget hold): triggered before the work starts. No Attempt, no handoff, nothing to restart. `AwaitApproval` pauses without any agent involvement; resume re-checks candidate/target and proceeds.
- The budget hold is a gate with *no Step* — an implicit gate injected at dispatch time when a hook is configured.

So "collapse the three into one awaiting payload" would have produced an anemic struct with mostly-null fields. What is genuinely shared is one level up, at the run-state machine: **a parked Run with a reason, persisted, journaled, and re-decided on `resume`.** The honest model is one concept — "the Run is waiting on an external decision" — with a discriminated `waiting_on` payload (`agent_answers | human_approval | policy`), exactly as `JobResult` is one type with variants. The resume path dispatches on the discriminant. Note the prompt distinction: a yield resume *restarts a Job* (Attempt + 1, digest check, handoff); a gate resume *re-opens a gate* (no Attempt; fresh Job start; nothing to verify). Two payloads, one parked-state concept, one `resume` entry point — and the gate class is the *simpler* one, so approval and budget both fit it. If budget admission is "an implicit `AwaitApproval`-like gate before agentic steps, parameterized by a policy command," the implementation can reuse the pause path rather than fork it.

**Response, on generic, multi-configurable hooks:** this is a good instinct, and the way to get it without inventing a plugin system is to port the ports-and-adapters insight directly: **the core defines narrow ports and their data contracts; adapters implement them; the core depends on nothing from adapters.** Your examples generalize, so let me design the discipline rather than each hook.

1. **Name hook points after core concepts, not implementations.** `before_agentic_job_start` is perfect — it mentions a Step kind, not "capacity" or "subscription". `on_job_end` is the candidate for open-loops-as-hook. `before_merge` would let approval gates become hooks later (symmetry — don't do it reflexively).
2. **Contracts contain only core vocabulary.** Input sketch:

```jsonc
{ "v": 1, "point": "before_agentic_job_start",
  "run": { "id": "…", "intent_sha256": "…" },
  "job": { "id": "2-pass-tests", "action": "/pass-tests-v2", "attempt": 1,
           "workspace": "/abs/path" },
  "agents": [ { "id": "claude" }, { "id": "codex" } ] }   // core concepts only
```

No "5h window", no "balance floor" — nothing from any implementation. The output is dimensioned per agent (that is how you route around a constrained agent):

```jsonc
{ "v": 1, "verdicts": { "claude": { "decision": "hold", "retry_at": "…Z",
                                    "reason": "7d 96%…" },
                         "codex":  { "decision": "admit" } } }
```

3. **Composition must be an algebra, or "multiple hooks" is a footgun.** To make totality provable rather than hoped for:
   - Each hook may **abstain** (omit an agent, or return empty). Abstain is the identity element — it composes neutrally.
   - Decisions per agent combine as *strictest wins*: `deny > hold > admit > abstain`. Associative, commutative, idempotent; hold's `retry_at` is the max of the holds; reasons concatenate.
   - **Routing is not a separate vote mechanism.** It falls out of constraints plus a static preference order from Flow/config (`preferred_agents: [claude, codex]`): run on the first admitted agent in preference order. No weights, no agent-selection sub-language. Weighted preferences are the documented extension point — multiplicative weights stay associative and commutative — to be added only when two implementations genuinely compute them.
   - **Totality:** every combination of hook outputs yields exactly one defined result — admit on some agent, or park the Run with a journal of every abstain/hold/deny and each hook's reason. **Order-independence** falls out of the combination being associative and commutative. **Fail-closed** on error/timeout/garbage — but the on-error policy lives in *core config*, not the hook's own say-so; adapters never assert how they are trusted.
   - **Purity:** hooks observe and opine; they never write. cwd must not be the workspace (or hooks are spawned read-only), or a buggy governor corrupts the confined-repair model. Timeout (~10s), captured output, one journal event per hook call (`hook.called`, `point`, `hook`, `verdicts`, `took_ms`) — debuggability is part of the contract.
4. **Don't build hook #2 until hook #1 has a user.** Open loops as an `on_job_end` policy ("when a job fails, record/notify/block retry until acknowledged") shadows what `loop.closed` does today, but designing both points up front recreates surface ahead of evidence. Build `before_agentic_job_start`, live with it, let the second point promote itself by demonstrated need.
5. **One boundary worth stating:** hooks are *governance*, not *process*. A hook is a one-shot, side-effect-free decision — not a place to run agents or gather information, or you have built a second, invisible, unjournaled Flow inside the hooks and the outer Flow stops meaning anything. If a governance decision needs steps, investigation, or another agent, that belongs in the Flow. Hooks answer, in seconds: "may this happen, and on whom?"
6. **Hooks and the teaching artifact coexist** only because hooks are absent-by-default: a Flow with no hook config never spawns one; Lesson 0 doesn't mention them. Same rule as everywhere else — optional machinery may exist in the binary but never in the critical path of the default experience.

The honest summary: generic, core-grounded, multi-configurable hooks are strictly better than a bespoke "budget satellite," provided the vocabulary is restricted (abstain/deny/hold/admit, per agent) and the combination rule is fixed (strictest wins; config preference order) so the algebra is closed under every combination. The moment hooks can say "let me run something first," or weights are competing, closure dies and you are shopping for complexity you did not want. Design the lattice small, and it holds everything.
