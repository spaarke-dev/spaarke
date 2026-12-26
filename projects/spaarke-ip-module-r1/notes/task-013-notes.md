# Task 013 notes: sprk_iprightlink and sprk_iplinktype_ref schema (2026-12-08)

> Script: `scripts/Set-IpLinkSchema.ps1` (dry run by default; `-Apply`, `-Verify`, `-Probe`). Docs: `docs/data-model/sprk_iprightlink.md`, `docs/data-model/sprk_iplinktype_ref.md`.
> Owner approval (chat, 2026-12-08, quoted in the wave-4 brief): "Yes, run wave 4". Dev (`spaarkedev1`) only.
> Rigor STANDARD (POML), step mode prescriptive, model sonnet @ high. Quality gates (Step 9.5) skipped: script and docs only, no `tests/**`, no product code (config-only). ADR check done by hand below.

## Live writes to dev (all under the SpaarkeMaster solution header, unmanaged)

| Kind | Name |
|---|---|
| Tables | `sprk_iplinktype_ref` (organization-owned, primary name 200), `sprk_iprightlink` (user-owned, primary name 400, audit enabled) |
| Link-type columns (8 besides the primary name) | `sprk_code`, `sprk_affectsterm`, `sprk_affectsfilingdeadline`, `sprk_inheritsdatesfromparent`, `sprk_renewalhandledatparent`, `sprk_applicablerighttypes` (multi-select bound to the global `sprk_iptype`), `sprk_contentversion`, `sprk_sourcenote` |
| Link columns (13 besides the primary name) | `sprk_fromrightid` and `sprk_linktypeid` (SystemRequired), `sprk_torightid`, `sprk_outsideofficeid`, `sprk_outsidenumber`, `sprk_outsidenumbernorm`, `sprk_outsidedate`, `sprk_claimed`, `sprk_regardingipfamily`, landing columns x4 |
| Relationships | 5 plain lookups on the link row, all delete behaviour Restrict (listed in the data-model doc); none hierarchical |
| Alternate keys (Active) | `sprk_iplinktype_code` (code); `sprk_iprightlink_source` (source system + source id) |
| Publish | both tables |
| Test rows | `-Probe` wrote 8 rows (1 link type, 1 family, 2 rights, 4 links), refused 3 more, then deleted all 8 and read each back as gone |

## Verification

- `-Apply` ended PASS (every column with right type and target, lookups SystemRequired where specified, multi-select bound by name to global `sprk_iptype`, `sprk_ipright` hierarchy count still exactly 1, no hierarchy on the new tables, both keys Active, no renewal rule column, no non-platform plugin step, solution membership).
- `-Probe` PASS: link with to-right + family stamp; link with no to-right and outside office, number and date; three links on one right; a link with no from right or no link type refused; duplicate link-type code refused; duplicate source key refused; retrieve by source key works.
- Second `-Apply`: `created : 0, changed : 0, skipped : 32`, no publish, exit 0.

## Decisions and deviations

1. **Column names** beyond the fact contract: the contract proposes `sprk_claimed` and "outside target columns" without names. Used `sprk_fromrightid`, `sprk_torightid`, `sprk_linktypeid`, `sprk_outsideofficeid`, `sprk_outsidenumber`, `sprk_outsidenumbernorm`, `sprk_outsidedate`. The link-type flags use the contract's own words (`sprk_affectsterm`, `sprk_affectsfilingdeadline`, `sprk_inheritsdatesfromparent`, `sprk_renewalhandledatparent`).
2. **Renewal-named column.** `sprk_renewalhandledatparent` is a yes/no flag the POML requires; the FR-21 negative check allows exactly this one name on the link-type table and fails `-Verify` on any other renewal- or annuity-named column.
3. **Applicable right types** is a multi-select choice bound to the global `sprk_iptype` (POML wording "multi-select"; acceptance criterion: no local copy of the task 010 value sets). Dataverse accepted the global binding on a multi-select column. Seeding (task 017) writes the option values from 659490000 (Patent).
4. **Primary names.** The link row's primary name is required in the app (400, like the right). The BFF writes a readable title; this task defines no autonumber.
5. **No uniqueness key on from + to + type.** Several claims of one type on one right are legitimate (probe case), and a null to-right switches a key off. Duplicate-claim checks belong to the BFF link validators (task 025).
6. **Landing contract.** The link row carries the four landing columns and the source key (created while the table was empty). The link-type table does not: reference data is seeded and exported, never imported. `sprk_importbatchid` is deferred: `sprk_importbatch` does not exist in dev. Tracked in `notes/defer-issues.md` under DEF-1 (same cause, same GitHub issue #3938, same trigger), not as a second issue.
7. **Delete behaviour Restrict** on every lookup of the link row, including both right lookups: rights are closed, not deleted, and a wizard rollback deletes the links first. If task 021 prefers cascade on the from-right it is a relationship edit on an empty table.
8. **Family stamp** `sprk_regardingipfamily` exists as a plain lookup. Registry entries (`CoreAncestorLookups`, the secure lists) are task 030, and the merge-order rule applies (no IP write path to this table before it).
9. **Dry run speed.** When a table does not exist yet, the dry run lists the planned columns from the spec instead of reading each missing column (the lesson from task 012), so it finishes in seconds.
10. **ADR check (by hand).** ADR-002: no plugin step, no plugin-backed Custom API (`-Verify` checks the steps). ADR-027: everything under the SpaarkeMaster header, no solution ZIP, no unpacked-source change (task 046). Project rule: no second hierarchical relationship on `sprk_ipright` (`-Verify` fails if the count is not 1).
11. **Customization-lock contention.** Parallel agents (014, 015, 021) hit the same environment; the first `-Apply` waited through repeated `0x80071151` retries (about 40 minutes in all) and then completed without a manual step.

## Open items for the main session

- TASK-INDEX: task 013 status cell should read `✅ [done]`.
- `docs/data-model/INDEX.md` has no entries for `sprk_iprightlink.md` and `sprk_iplinktype_ref.md` (shared file; not edited here).
- Task 017 seeds `sprk_iplinktype_ref` rows (codes in the fact contract: `PRIORITY`, `US_PROVISIONAL_BENEFIT`, `SENIORITY`, `TERMINAL_DISCLAIMER`, `FILED_TOGETHER`, ...). Option values for Applicable Right Types are the global `sprk_iptype` values.
- Task 025 (link validators), task 030 (family stamp and registry), task 046 (source sync).
- DEF-1 in `notes/defer-issues.md` now also covers the link table (no new issue to file).

rework: none task 013
