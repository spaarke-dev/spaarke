# Task 208 — US design pack and Hague designations into the US (draft - not counsel-verified)

Status: complete (2026-12-08). All content is draft: 2 rules `migrated-draft`, 3 `authored-draft`, nothing `verified`.

## Step 1 — shared milestones moved to GENERIC (main-session hand-off of 205 and 207)

`ASSET.FILING.RECORDED` and `ASSET.NATIONAL_PHASE_ENTRY.RECORDED` (from `catalog/US-PAT.json`) and `ASSET.REGISTRATION.RECORDED` (from `catalog/US-TM.json`) now live in `catalog/GENERIC.json`, byte-for-byte the same entries (code, label, kind, scope, recordsFact, migratedFrom). Only the description sentences that pointed at the hand-off changed in the two area catalogs; `content/docketing/README.md` names the milestones as shared.

Proof that nothing else changed (same CLI build, IP filing-type list from `spaarke-ip-module-r1` `scripts/seed-data/reference/sprk_ipfilingtype_ref.json`):

- Before vs after on the live tree: `validate` (41 rules, 0/0) and `analyze --with-validator --stage publish` (0 errors, the same 6 warnings) are byte-identical. `golden` differed only by the concurrent edit of `US-PAT-BENEFIT-CLAIM-PARENT` and its golden file (another agent: 4 failures → 0, 175 → 178 cases).
- Same tree, catalogs from git vs moved: identical output except one line from this task's then half-written `parameters/US-DES.json`.

## What shipped

| Area | Files |
|---|---|
| Rules | `content/docketing/rules/US/DES/*.json` — 5 rules |
| Catalog | `content/docketing/catalog/US-DES.json` — 3 Action types (1 milestone, 1 office, 1 filing), 3 Task types |
| Parameters | `content/docketing/parameters/US-DES.json` — `US.DES.HAGUE.REFUSAL_PERIOD` = P1Y for office US from 2015-05-13 |
| Golden | `content/docketing/golden/US/DES/{ruleKey}.json` — 5 files, 28 cases, `rule-golden-v1` |
| Negative maintenance-fee cases | `golden/US/PAT-MAINT/US-PAT-MAINT-FEE.json` `neg-design-patent`, `US-PAT-MAINT-FEE-DISCOUNTED.json` `neg-design-patent-small-entity` (additive; the per-rule runner only checks a rule's own intents, so the proof that no maintenance-fee Task is created for a design must sit in the maintenance-fee rules' files) |

| Rule | Type | Origin | What |
|---|---|---|---|
| US-DES-CPA | DeadlineFamily | migrated L870-874 (draft US-DES-L870), corrected to the US-PAT-RCE shape | Final rejection of a national design: CPA option 3/4/5/6 months (37 CFR 1.53(d), 1.134, 1.136(a), 35 U.S.C. 133). RCE is not available for designs (1.114(e)); a Hague designation cannot be a CPA (1.53(d)(1)(i)) |
| US-DES-TERM | DeadlineFamily | authored | On `US.DES.GRANTED`: term end = grant + 15 years, not rolled, for applications filed on or after 2015-05-13 (35 U.S.C. 173; Pub. L. 112-211). National designs and Hague designations |
| US-DES-TERM-14Y | DeadlineFamily | authored | Same slot; grant + 14 years for applications filed 2000-01-01 to 2015-05-12 |
| US-DES-HAGUE-IDS | DeadlineFamily | migrated L208/L2123 (draft US-DES-L2123), corrected | IDS within 3 months of the publication of the international registration (37 CFR 1.97(b)(4)). The draft matched national design codes; it now matches `XX-DES-HD` |
| US-DES-HAGUE-REFUSAL | Watch | authored | 12-month US refusal period from publication (Hague Rule 18(1)(b)); confirmed by a refusal (non-final OA or restriction), allowance or grant; lapses silently |

Codes: US/PAT codes are referenced, never redefined (`US.PAT.OA.FINAL.MAILED`, `US.PAT.APPEAL.NOTICE.FILED`, `US.PAT.NOA.MAILED`, `US.PAT.ABANDONED.NOTICE`, `US.PAT.IDS.FILED`, `PAT.IDS.FILE`, `US.PAT.OA.NONFINAL.MAILED`, `US.PAT.OA.RESTRICTION.MAILED`). New: `US.DES.GRANTED` (milestone, recordsFact `asset.dates.grant`), `US.DES.CPA.FILED`, `US.DES.HAGUE.IR.PUBLISHED`; `DES.CPA.FILE`, `DES.TERM.END`, `DES.HAGUE.REFUSAL_PERIOD.WATCH`. `US.PAT.GRANTED` (task 206) is PATENT-scoped and starts the maintenance-fee series; a design grant is a separate milestone so the series is unreachable for designs by trigger, scope and filing type. No maintenance-fee rule is authored for designs (37 CFR 1.362(b), 35 U.S.C. 41(b)(3)).

Not duplicated (task 205 already covers designs): office actions, final rejection, restriction, Quayle, appeal, allowance and issue fee, oath, IDS at filing.

Review backlog: none left in `drafts/rules/US/DES` (2 of 2 promoted). `drafts/rules/WO/DES` (IR refusal time limits L2078/L2121, deferment L2125-L2141, IR renewals L2257-L2273) and `drafts/rules/ANY/DES` (non-US offices) belong to other packs.

## CLI results (final run, 2026-12-08)

- `validate`: 46 rules, 5 catalogs, 3 parameter sets, 0 errors, 0 warnings, exit 0.
- `analyze --with-validator --stage publish --ip-filing-types <IP sprk_ipfilingtype_ref.json>`: 0 errors, exit 0, 7 warnings. New and accepted: **SA211** slot US-DES-TERM has no rule for `XX-DES-HD` with a filing date before 2015-05-13. Intended: the US was not bound by the Hague Agreement before then, so no such right exists. The other 6 are the existing US/PAT and PAT-MAINT warnings.
- `golden`: date 122/0 failed; fact 11 fixtures, 46 rules, 275 evaluations / 0 failed; rule 46 files, 208 cases, 46 of 46 rules / 0 failed. Exit 0.
- Golden dates checked with an independent script (`AddMonths` + forward roll over weekends and `calendars/USPTO.json` closed days), not with the engine; all within calendar coverage (to 2037-12-31).
- Mutation checks (scratch copy, one edit each, `golden` re-run): 18 of 18 caught — term 15→14 and 14→15 years, term rolled, Hague dropped from TERM, both effective-window boundaries moved by a day (the 14Y one also raises a HitPolicyConflict), CPA admits Hague, CPA bar 6→7 months, appeal closes Completed, Hague IDS 3→2 months / not rolled / admits national designs, refusal period 12→6 months / rolled / NOA not confirming / confirm gate, and both maintenance-fee rules admitting designs (caught by the new PAT-MAINT negatives).
- Tests: `Spaarke.Rules.Tests` 2508 passed / 0 failed; `Spaarke.Rules.Cli.Tests` 145 passed / 0 failed. No code changed (content only).
- Self-review only (concurrent-agent cap of 4): no independent reviewer ran. rework: none task 208.

## Gaps (G208-xx)

| Id | Gap |
|---|---|
| G208-01 | CPA runs beside the final-rejection response and appeal blocks (Q-205-1); an after-final reply does not close it (as G205-10); a CPA after a non-final action or after allowance is not docketed |
| G208-02 | CPA excluded for Hague designations (37 CFR 1.53(d)(1)(i)); confirm |
| G208-03 | Term regime keyed on the application's own filing date: a continuation or divisional filed on or after 2015-05-13 gets 15 years even with an older parent; confirm |
| G208-04 | Terminal disclaimer (earlier expiry) not modelled: no fact in the IP contract |
| G208-05 | Term end shown as grant + 15 (14) years, the anniversary of grant, not rolled; a 29 February grant would clamp to 28 February; confirm the convention |
| G208-06 | Designs filed before 2000-01-01 not covered (all expired); pre-1982 elective terms not modelled |
| G208-07 | What a lapse of the US refusal period without a refusal means for the US designation is not stated (Hague Art. 14(2), 35 U.S.C. 389-390); the watch only records it |
| G208-08 | `XX-DES-HD` is missing from the 205 filing-type lists of US-PAT-RESTRICTION, QUAYLE, APPEAL-NOTICE, APPEAL-BRIEF, APPEAL-REPLY-BRIEF and OATH-BEFORE-ISSUE-FEE (they list US-DES-APP/CON/DIV only); a Hague designation is examined as a US design application. Not duplicated here: hand-off. **Fixed 2026-12-08:** `XX-DES-HD` added to all six (35 U.S.C. 385, 389(b); 37 CFR 1.1061(a), 1.1063(a)(5), 1.1064(b); oath 37 CFR 1.1067(b), same date as the national check, the rule now also carries G208-10); decisions and golden cases in `task-205-us-pat-prosecution.md` "Design and Hague coverage" |
| G208-09 | Hague IDS window also open until the first action on the merits (1.97(b)(3)); only the 3-month date is modelled (as G205-12) |
| G208-10 | US-PAT-ISSUE-FEE (no filing-type test) also fires for Hague designations; confirm the 3-month issue-fee period applies to them (second part of the US individual designation fee) |
| G208-11 | Paris 6-month priority clock for designs (35 U.S.C. 172; Paris Art. 4C) not authored: same open placement as 205's Paris 12M |
| G208-12 | Effective dates of authored rules (as G205-13) |
| G208-13 | The IR publication must reach the US designation right as `US.DES.HAGUE.IR.PUBLISHED` (signal map 209; IP: the designation right and its publication date) |
| G208-14 | US-PAT-MISSING-PARTS and US-PAT-ABANDONMENT-PETITION exclude designs although both procedures apply to design applications (not design-specific, so not authored here). **Fixed 2026-12-08:** both now cover US-DES-APP/CON/DIV (37 CFR 1.151; 1.53(f)(1); 1.181(f)); the abandonment petition also covers `XX-DES-HD` (37 CFR 1.1061(a)); missing parts excludes `XX-DES-HD` (1.53(f) covers only filing dates under 1.53(b)/(d); 35 U.S.C. 384(a)). See `task-205-us-pat-prosecution.md` "Design and Hague coverage" |

## Owner / counsel questions

1. G208-07: effect of no US refusal within 12 months; should the lapse record a system Action?
2. G208-10: issue fee for Hague designations of the US.
3. G208-03 and G208-05: 15-year regime for continuing applications; term-end date convention.
4. Is a term-end Task wanted, or should the term set `asset.dates.expiry` (FieldDerivation; writer is IP OQ-3)?
5. G208-11: where the Paris priority clocks (6M design, 12M patent) live.
6. Q-205-1 applies to the CPA block too.

## Hand-offs

- **205 owner / main session:** G208-08 (add `XX-DES-HD` to six US/PAT filing-type lists), G208-14 (missing parts and abandonment petition for designs). Not edited here. Both done 2026-12-08 (see the gap rows).
- **209 (US signal map):** design patent issue → `US.DES.GRANTED` (never `US.PAT.GRANTED`); International Designs Bulletin publication of an IR designating the US → `US.DES.HAGUE.IR.PUBLISHED` on the US designation right; USPTO notification of refusal → `US.PAT.OA.NONFINAL.MAILED` (or `US.PAT.OA.RESTRICTION.MAILED`); CPA filing receipt → `US.DES.CPA.FILED`.
- **212 (counts):** 5 rules (2 migrated-draft, 3 authored-draft), 28 golden cases in `golden/US/DES` plus 2 in `golden/US/PAT-MAINT`, catalog US-DES 3 Action types and 3 Task types, 1 parameter, 1 accepted warning (SA211 on US-DES-TERM).
- **405:** none (no CycleSchedule: US designs have no renewals).
- **WO pack:** the IR-level refusal time limits (L2078, L2121) should become per-designation watches with one shared Hague refusal-period parameter set; `US.DES.HAGUE.REFUSAL_PERIOD` moves there. The US designation needs no WIPO renewal for US protection.
- **IP module:** terminal-disclaimer fact (G208-04); `dates.filing` of an `XX-DES-HD` right is the international registration date (35 U.S.C. 384).

## Deviations

- The POML forbids touching `catalog/GENERIC.json`; the dispatcher's main-session hand-off overrides it for the milestone move only.
- Two additive negative cases in `golden/US/PAT-MAINT/` (outside `golden/US/DES/`), needed by acceptance criterion 2.
- `content/docketing/README.md`: one sentence (GENERIC holds the shared milestones). Another session was editing the README at the same time; the edit applied cleanly.
- `TASK-INDEX.md` and `current-task.md` not updated (dispatch).
- No independent reviewer (concurrent-agent limit): self-review only.
