# Current Task — Dark Mode Theme R2

## Status: deployed to dev (2026-03-31); no active task
## Active Task: none
## Open gaps owner: `spaarke-mda-darkmode-theme-r3` (see `../spaarke-mda-darkmode-theme-r3/README.md`)

---

### Present state

- Tasks 001-042 are complete. Ribbon work (tasks 020/021/022, merged in `39458007b7`) is deployed to dev; the dev `ThemeMenuRibbons` solution was modified 2026-03-31.
- Task 042 was once recorded as blocked by a "missing entity". That was the wrong table name `sprk_eventtype` in the ribbon sources (the table is `sprk_eventtype_ref`); dev was corrected by hand.
- Task 090 (wrap-up) is not active here: remaining work moved to r3.

### Open gaps (all owned by `spaarke-mda-darkmode-theme-r3`)

- The ribbon sources still carry the wrong `sprk_eventtype` name (r3 replaces those sources).
- Entities that lack the theme switch.
- The "Auto" mode behaviour.
- Cross-device theme sync.
- Graduation criteria in `README.md` stay unticked until r3 verifies them.
