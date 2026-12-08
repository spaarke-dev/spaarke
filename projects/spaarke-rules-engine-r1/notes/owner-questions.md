# Owner questions — spaarke-rules-engine-r1

> **Owner answers 2026-12-08:** U-06 **hold** (302/303 stay blocked) · #3933 / 305 **hold** · 005 schema gaps MS-01..MS-24 **accepted as proposed** · D-DK-17 = JPS **yes** · U-11 calibration gate **yes**. U-22 (relayed by ip-module-r1, IP commit 23c4aa427a): walled records are evaluated like any other unless a user switches them off; every output shows each person only what they can access, **no aggregate count**. Section B working decisions and section C remain open.

> Consolidated 2026-12-08 after Waves 1–3a. Ranked: what blocks work first, then decisions already taken with a working default (confirm or override), then content/legal questions for later. Detail lives in the note named on each row.

## A. Blocking work now

| Id | Question | Blocks | Recommendation | Detail |
|---|---|---|---|---|
| U-06 | Sign off the policy-store extension: Docketing domain 100000002, Official scope 100000004, RuleType DocketingSettings 100000022, release columns, reader isolation, `sprk_rulesimulation` (ontology-r1, uac-r2 and ebilling-r1 have reviewed with conditions) | 302, 303 (and through them the executor and simulation) | Approve with the reviewers' conditions as recorded | `notes/policy-store-fit.md` §10 |
| #3933 | `sprk_event` status and due date already have two writers today. Task 305's own rule says stop and escalate. Choose: fix ownership first (one owner per invariant, ADR-002), or let 305 add the engine route alongside and fix #3933 separately | 305 (engine write invariants) and everything that writes engine Events | Fix ownership inside 305 (ADR-002 Path C) | issue #3933, `notes/block-id-and-field-writes.md` |
| 005 | Accept the schema gap decisions MS-01..MS-24 from the migration spike (where each gap lands: G1/R4, R5, G10) | 005, then 203 (migrate all jurisdictions) | Accept as proposed | `notes/migration-spike.md` §11 |
| D-DK-17 / U-02 | Extraction engine = JPS structured outputs over Azure OpenAI; no Content Understanding for R1 | 506, 507, 508 | Yes (probe: 98.3% field accuracy with the type known) | `notes/extraction-probe.md` |
| U-11 | Calibration gate: R1 = 299 notices at/above 0.999 with zero errors, ≥ 30 per type, no non-notice above; auto-accept later = 598 per type zero errors; confidence = token probability, not the model's self-score | 509 | Yes | `notes/extraction-probe.md` |
| U-10 | Supply the Excel rules report from the legacy system | 006 | — | task 006 |
| 015 | OK to push / open a PR in SPAARKE-DATA-CLI for the synthetic IP portfolio (needs onboarding task 002 merged) | 015 | — | task 015 |

## B. Working decisions taken (confirm or override)

| Id | Decision taken | Why | Detail |
|---|---|---|---|
| OQ-104-1 | The "excess" notification fiction (late receipt, e.g. EPC R.126(2)) applies **after** the period step; the deemed-notification fiction stays right after the anchor. Validator RV033 relaxed for the excess kind only | RV033 as written gives dates 3 days early (doc 2024-08-28, received 2024-09-07, 6 months: correct 2025-03-03, RV033 chain 2025-02-28); golden case-020 agrees | `notes/task-104-calendars.md` |
| Tier label | "draft - not counsel-verified" with an ASCII hyphen everywhere (spec, briefs, 419 changed) | Renderer output is ASCII by design | `notes/task-112-explanation.md` |
| Q-106-1 | A system Action (e.g. Watch lapse) is a `CreateTask` with `EventKind = Task \| SystemAction`, not a tenth intent kind | Keeps the closed set at nine; switching later is small | `notes/task-106-plan-model.md` |
| Q-106-2 | The intent kind is part of the `intentId` hash | Otherwise a Task and a Notify from one member would share a claim and one would be dropped | same |
| Q-115-1 | Overlapping signal-map entries that tie on every rule: lowest id returned with **red** trust and alternatives listed | A person must choose; nothing is silently picked | `notes/task-115-signal-map-resolver.md` |
| Q-115-2..5 | Later edition wins; whole-phrase title match (no containment); codes case-sensitive; filing-type-restricted entries fail closed when the signal names no filing type | Conservative defaults | same |
| SM-1 | IP type and source no longer separate signal-map entries (null matches any); same code + different effect = RV112 | `SignalInput` documents null as "any" | same |
| Q-105-1 | No JSON Schema engine in the core (would need an ADR-029 exception); Ajv runs in the content CLI/CI | No new package | `notes/task-105-validator.md` |
| Q-105-2 | Step order enforced only where it matters (fiction placement, the one offset before other adjustments, roll last) | Strict schema order contradicts a valid example | same |
| 300 | `sprk_event` confirmation-state options Pending / Confirmed / Corrected / Auto-created / Dismissed (option values are permanent once deployed); optional columns not added | — | `docs/data-model/sprk_event-related-tables.md` |
| 204 | USPTO calendar covers 2015–2037 (2027+ provisional, statute-derived) because four golden scenarios compute 2029–2037 dates | Otherwise those return OutsideCalendarCoverage | `notes/task-204-calendars-content.md` |

| Q-203-1 | Full migration: accept 1,537 of 1,734 automatic rules (88.6%) for R1; the 197 unconverted are a review backlog; IP asked to add missing codes (utility models outside CN/DE/FR/JP/KR, a Priority filing kind, route/kind values MG-16, fact names MG-04), then re-run. Not taken: dropping subtype tests the tool can't express (would fire on filings legacy excluded) | Unblocks packs; every draft stays draft until verified | `notes/task-203-migration-full.md`, `coverage-full.json` |

## C. Content and legal questions (needed before the relevant pack, not now)

- **Task 203:** Q-203-2 G11 null handling in migrated tests; Q-203-3 U-14 still unanswered (deferred rules under `drafts/_deferred/`); Q-203-4 roll `none` for offices without a calendar; Q-203-5 `OFFICE_{CC}` signal source names. Two-letter legacy office codes (e.g. `ZN`) are not yet checked against WIPO ST.3.
- **Q-R3b-1 (wave 3b review K4):** an Action that closes a deadline family today closes the matching groups in EVERY open block of that rule, so a response to one office communication can also close a second, unrelated open block (automatically when the group gate is Auto). Should closes target one block (needs a block reference on the Action, e.g. the communication it answers), or is all-open-blocks right for some families? Detail: `notes/review-wave-3b.md`.
- **Q-108-1 working decision taken (wave 3b review R3b-6):** one public entry point. `Evaluator.Evaluate` now does what `Reenter` did (overlays, derivations, watch resolution).
- **Task 400 (`notes/task-400-fact-resolver.md`):** Q-400-1 should `linkDate` anchors read only outgoing links with `claimed: true`? Q-400-2 IP gap G-1 (unknown vs does not apply) is still open; a null is NotApplicable only where the contract says so, every other null is Unknown.
- **Task 200 (`notes/task-200-content-cli.md`):** OQ-200-1 should CI fail on analysis warnings (today warnings never change the exit code)? OQ-200-2 the fact golden suite checks only no-throw, valid plan and determinism until a per-rule golden-case format exists: add that format (task 113 or a new task)?
- **Task 109 (`notes/task-109-cycle-schedule.md`):** Q-109-1 each renewal term counts from the base date (working decision) vs chaining from the previous due date; Q-109-2 instruction deadline rolls, window opening never rolls; Q-109-3 accumulated-at-grant modes other than `toGrantDate`; Q-109-4 W3 has no field for a multi-term period; Q-109-5 `nextRenewalDate` semantics; Q-109-6 series per design item or per class; Q-109-7 Task type for a grace tier; Q-109-8 basis kind for an Action-date rule; Q-109-9 cycle Tasks have no block id, so a cycle rule must trigger on the completion Action (spike drafts don't); Q-109-10 which due date the service start date compares with; Q-109-11 the S8/S9 draft has no window.
- **Task 005 (migration spike, `notes/schema-v1.md` §9, `notes/migration-spike.md` §23):** accept the seven gap decisions G1, G2, G9, G10, G11, R4, R5 as proposed (all keep schema v1; recommended yes)? R5: should the BFF write path record milestone Actions so the engine never writes milestone dates? G11: migrate with `matchesNull: true` where legacy fired on an empty value, each listed for review? R4 needs a spec edit to the FR-05 acceptance wording.
- **Task 108 (`notes/task-108-evaluators.md`):** Q-108-1 fold `CompletionActions.Reenter` into `Evaluator.Evaluate` (one entry point)? Q-108-2 should a Confirm-gated derived value be visible to the same Action's rules before a person confirms it (today it is)? Q-108-3 watch lapse closes NotApplicable, confirmation closes Completed? Q-108-4 allow person-gated loops (renewals), reject automatic ones?
- **Task 111 (`notes/task-111-static-analysis-deep.md`):** OQ-111-1 exempt loops through a CycleSchedule renewal rule from SA223 (today yes)? OQ-111-2 should a gap inside a Unique slot block publishing (today a warning)? OQ-111-3 should the gap check report empty values and unlisted codes when every rule tests a fact with `in`?
- **IMP-1** (from the onboarding owner directive on Signals and Decision Records for imports): docket build as scope options (default open future deadlines only), kept separate from the `sprk_importbatch` Off / Baseline / On setting, which our live path also honours; Off covers batch rows only. Superseded by onboarding D-ON-21 (per-batch trigger policy, no Off); our position: the policy limits the docket build, two separate dates, policy version snapshotted. **Answered: owner confirmed D-ON-23 (relayed by onboarding 2026-12-08); folded into 401, 415, 416, 608.**

- **Q-204-1** EPO: CA/D 2/26 (OJ EPO 2026 A27) reportedly deletes Rules 126–128 from 2027-04-01. Should `EPO.R126` stop applying then, and what replaces it? (task 205)
- **Q-204-3** WIPO 2027–28 lists only Easter days (annual list not yet published), so a roll there can land on an unlisted closure. Keep provisional days, or end WIPO coverage at 2026 so rolls return OutsideCalendarCoverage? Same for EPO 2028 discretionary days.
- **Q-204-4/5** `recordedAt` conventions (USPTO notice signature date; PCT Newsletter month end); the case-013 `recordedAt` change.
- **Task 004 counsel questions** (`notes/migration-spike.md` §14): tier close outcome, Section 71, Form 2310 (2 days vs 2 months, MS-12), signal tie-break, trademark signal kind.
- **Golden cases** 011, 012, 017, 030, 031, 032 (unconfirmed; skipped until confirmed).
- **Task 103** anniversary semantics (`anniversary.strict` undefined) and months-then-days order for mixed periods.
- **OQ-110-1..6** static-analysis readings (closure path, creation-time asset dates, terminal members in `firstCompletes`, IP code lists, `ruleOutput` anchors in R1, default severities).
- **Q-105-3** `action.<name>` = a fact declared by the trigger's Action type only.
- **CM-1..6** schema gaps (`notes/task-102-content-models.md`): baseDate registration/filing-receipt values, fee type, integer `1.0`, code namespaces.
- **Earlier:** U-03, U-04, U-05 (trust order, A recommended), U-07, U-08, U-09 (`sprk_blockid`), U-12–U-15, U-17 (ADR-038 KEEP paths for `Spaarke.Rules.Tests` and `Spaarke.Rules.Migration.Tests`), U-19 (OQ-2), U-20, U-21 (assign email for engine Tasks), SV-10 (`authored-draft`), task 008 Q1–Q3, volume Q1–Q6, confirm live `sprk_eventset` = 0 rows.
- **Security:** the Helios tree has hard-coded credentials at six locations (`notes/review-helios-docketing-2026-12.md` §6.6) — rotate them at the source.
