# AI capacity policy

Phil's rules for when autonomous AI work may start. Read by `capacity-check`
(see `docs/ai-capacity.md` in graph-factory). Only Phil changes the numbers;
coordinators may write an override Phil has given them. Any mistake in the
TOML block below puts every subscription on HOLD.

**Reserve** = the share of the 7-day limit kept for Phil's own evenings.
Weekend reserve is split evenly over Saturday and Sunday. **Inside a window**
no new autonomous work starts once 5-hour use is above the threshold.
OpenRouter has only a balance floor in dollars (auto top-up is off on purpose).

**Overrides** (`[[override]]`): `sub`, `extra` (percentage points for claude/codex,
dollars for openrouter), and `until` (local time). Without `until`, give `given`
(when it was written) and it ends at the next 7-day reset. `extra` is required.
If several overrides are active for one subscription, the largest applies (they do not add up).

**Vacations** (`[[vacation]]`): inclusive local dates; every hour is a window.
`claude_per_day` / `codex_per_day` default to the weekday reserve.

**Day exceptions** (`[[day]]`): `date` and `kind` (`weekday`, `saturday` or `sunday`) make that
date use that kind's window and reserve instead of the calendar's. A vacation on the date wins.

```toml
[windows]
weekday  = { start = "17:00", end = "23:00" }
saturday = { start = "08:00", end = "23:00" }
sunday   = { start = "12:00", end = "23:00" }

[claude]
weekday_reserve = 8
weekend_reserve = 25
five_hour_threshold = 40

[codex]
weekday_reserve = 4
weekend_reserve = 15
five_hour_threshold = 60

[openrouter]
balance_floor = 5

# [[vacation]]
# start = 2026-12-20
# end = 2027-01-03
# claude_per_day = 8
# codex_per_day = 4

# [[day]]
# date = 2026-11-14
# kind = "weekday"

# [[override]]
# sub = "claude"
# extra = 10
# until = 2026-11-01T23:00:00
```
