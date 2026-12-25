# Release 2027.Q1-draft (docketing/us/2027.Q1-draft)

> **Draft - not counsel-verified.** Every artifact in this release is `migrated-draft` or `authored-draft`. Nothing is `verified`: the manifest shows `assuranceCounts.verified = 0` (ADR-015). It is the first US release, built so DEV can import it (task 702). Do not present any date or Task it produces as legal advice.

## Identity

| Item | Value |
|---|---|
| Release id | `docketing/us/2027.Q1-draft` |
| Version label | `2027.Q1-draft` |
| Bundle hash | `sha256:de3fe6e3f8be714a83ec6f78dce9686c02430d68bbeb88e999e374ed61b4ac97` |
| Bundle size | 371,499 bytes (`bundle.json`); `manifest.json` 20,240 bytes |
| Bundle format / schema | 1.0 / 1.0 |
| Effective date | none (optional for a draft label, OQ-201-2); the importer or task 702 sets `sprk_effectivefrom` |
| Engine version | 1.0.0 (assembly version, OQ-201-1) |
| Date library / tzdb | NodaTime 3.3.7 / 2026f |
| Build time | not recorded (the manifest is reproducible; `--record-build-time` was not used) |
| Source tree | `content/docketing` at commit `aa79bdb7ec` (no content file differed from that commit when the bundle was built) |
| Determinism | two builds into two folders gave byte-identical `bundle.json` and `manifest.json` (same hash) |

Rebuild (from the repository root; the CLI is `src/server/tools/Spaarke.Rules.Cli`):

```
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- build-bundle content/docketing --release-id docketing/us/2027.Q1-draft --version-label 2027.Q1-draft
```

The files here are the output of `build-bundle` (task 201). They were not edited by hand. A change to any file under `content/docketing` (except `golden/`, `drafts/`, `migration/`, `schema/` and `releases/`) changes the bundle hash.

## Contents

62 artifacts: 46 rules, 5 catalogs, 3 parameter sets, 2 signal maps, 6 calendars.

| Tier | Artifacts | Of which rules |
|---|---|---|
| `migrated-draft` | 31 | 29 |
| `authored-draft` | 31 | 17 |
| `helios-draft` | 0 | 0 |
| `verified` | 0 | 0 |

Note for task 212 readers: the task text says every rule is `migrated-draft`. It is not: 17 of the 46 rules are written new (`authored-draft`), because the legacy rules database had nothing for them (all maintenance fees, the design term and Hague refusal watch, and several prosecution and trademark rules). The ADR-015 requirement that holds is zero `verified`.

### Rules by area, type and tier

| Area | Rules | DeadlineFamily | CycleSchedule | Watch | migrated-draft | authored-draft |
|---|---|---|---|---|---|---|
| US/PAT (prosecution) | 19 | 19 | 0 | 0 | 15 | 4 |
| US/PAT-MAINT (maintenance fees) | 8 | 0 | 8 | 0 | 0 | 8 |
| US/TM (trademarks, Madrid designations into the US) | 14 | 10 | 4 | 0 | 12 | 2 |
| US/DES (designs, Hague designations into the US) | 5 | 4 | 0 | 1 | 2 | 3 |
| Total | 46 | 33 | 12 | 1 | 29 | 17 |

Rule keys:

- **US/PAT**: US-PAT-371-FORMALITIES [m], ABANDONMENT-PETITION [m], APPEAL-BRIEF [a], APPEAL-NOTICE [m], APPEAL-REPLY-BRIEF [m], BENEFIT-CLAIM-PARENT [a], IDS-FILING [m], IDS-NATIONAL-STAGE [m], ISSUE-FEE [m], MISSING-PARTS [m], OA-FINAL [m], OA-NONFINAL [m], OATH-BEFORE-ISSUE-FEE [m], PCT-30M [a], PRIORITY-CLAIM [m], PROV-12M [a], QUAYLE [m], RCE [m], RESTRICTION [m].
- **US/PAT-MAINT** (all [a]): US-PAT-MAINT-FEE, -NEXT, -DISCOUNTED, -DISCOUNTED-NEXT, and the same four for reissue (-REISSUE...).
- **US/TM**: US-TM-MADRID-TRANSFORMATION [a], OA-FINAL-MADRID [a], OA-FINAL [m], OA-RESPONSE-MADRID [m], OA-RESPONSE [m], OPPOSITION-PERIOD [m], RENEWAL [m], RENEWAL-NEXT [m], REVIVAL-PETITION [m], S71-SIXTH-YEAR [m], S71-TEN-YEAR [m], S71-TEN-YEAR-NEXT [m], S8-SIXTH-YEAR [m], SOU [m].
- **US/DES**: US-DES-CPA [m], HAGUE-IDS [m], HAGUE-REFUSAL [a], TERM [a], TERM-14Y [a].

### Other artifacts

| Kind | Artifact | Tier | Content |
|---|---|---|---|
| catalog | GENERIC | authored-draft | 4 Action types (system Action and the three shared asset-date milestones) |
| catalog | US-PAT | migrated-draft | 25 Action types, 18 Task types |
| catalog | US-PAT-MAINT | authored-draft | 3 Action types, 2 Task types |
| catalog | US-TM | migrated-draft | 20 Action types, 12 Task types, stage mirror |
| catalog | US-DES | authored-draft | 3 Action types, 3 Task types |
| parameters | US-PAT-MAINT | authored-draft | 12 fee amounts (reference only: no rule reads them) |
| parameters | US-TM | authored-draft | 3 periods |
| parameters | US-DES | authored-draft | 1 period (Hague refusal) |
| signalMap | US-PAT | authored-draft | 51 entries, every entry capped at yellow |
| signalMap | US-TM | authored-draft | 16 entries, every entry capped at yellow |

### Calendars (all authored-draft, version 2026.1, coverage from 2015-01-01)

| Calendar | Coverage to | Provisional days |
|---|---|---|
| USPTO | 2037-12-31 | 123 (2027 onward, statute-derived) |
| EPO (union of the three offices) | 2028-12-31 | 15 |
| EPO Berlin / Munich / The Hague | 2028-12-31 | 9 / 12 / 8 |
| WIPO | 2028-12-31 | 4 |

A date rolled past the end of coverage returns "outside calendar coverage" and is not planned. Provisional days are days the offices have not yet published; a roll that lands on one may be wrong (Q-204-3).

## Checks run for this release

All three commands ran on `content/docketing` before the build; the build repeats the validation (`Checked 62 release file(s): 0 error(s), 0 warning(s)`).

| Check | Result |
|---|---|
| `validate` | 46 rules, 5 catalogs, 2 signal maps, 3 parameter sets: 0 errors, 0 warnings |
| `analyze --with-validator --stage publish --ip-filing-types <IP sprk_ipfilingtype_ref.json>` | 46 rules, 5 catalogs, 2 signal maps, 42 checks: **0 errors**, 7 warnings (listed below) |
| `golden` | date corpus 122 active scenarios, 0 failed; fact fixtures 11 fixtures, 46 rules with 25 triggers, 275 evaluations, 0 failed; per-rule suite 46 files, 244 cases, 46 of 46 rules, 0 failed; 0 errors, 0 warnings |

Per-rule golden cases by area: US/PAT 91, US/PAT-MAINT 55, US/TM 70, US/DES 28. Date golden skips 6 reserved and 14 unconfirmed scenarios (never counted as passing; see "Owner questions").

Not part of this release's checks: the JSON Schema check (Ajv, task 202 CI) runs on the PR.

## Analysis warnings (7, all accepted for this draft)

| Id | Where | Meaning | Why accepted |
|---|---|---|---|
| SA131 x4 | US-PAT-MAINT-FEE-REISSUE, -NEXT, -DISCOUNTED, -DISCOUNTED-NEXT: `asset.parent.dates.grant` | No milestone Action records the original patent's grant, so a change to it cannot re-evaluate the rule | The original grant is fixed before the reissue exists; a later change is a data correction, not an event |
| SA131 x1 | US-PAT-BENEFIT-CLAIM-PARENT: `asset.parentChain.earliestFilingDate` | Same: no milestone records it | The parent's filing date is known when the continuing application is created (a fact of the parent link) |
| SA211 | slot US-DES-TERM: no rule for `XX-DES-HD` with a filing date before 2015-05-13 | Gap in a Unique slot | Intended: the US was not bound by the Hague Agreement before that date, so no such right exists (35 U.S.C. 173; Pub. L. 112-211) |
| SA211 | slot US-PAT-PRIORITY-CLAIM: no rule when `earliestPriority` is null (utility and plant) | Gap in a Unique slot | Intended: with no earlier application there is no claim to present |

## Known gaps

Every gap below is a known limitation of this draft. None is hidden: most are also recorded in the rule or catalog `gaps` fields. The notes named in the last column hold the reasoning.

### Draft status and verification

- **Not counsel-verified.** No artifact is `verified`. Readings that depend on counsel are listed under "Owner questions".
- **Fee amounts are reference data.** `parameters/US-PAT-MAINT.json` holds 12 amounts (fee schedule from 2025-01-19); no rule reads them and no fee is computed. They change with each fee rule; no amount is verified.
- **Signal codes not verified against a published list (G209-04, G209-05).** Applicant document codes, Patent Examination Research Dataset event codes and PTOL-85 are confirmed against published lists. These are not: Office-generated codes ABN5, ABN, CTEQ, M905, 371.FEE.M923 and NTC.MISS.PRT; the NOA document code (in use, not on a list reached); the Trademark Status and Document Retrieval entry wording; and the Madrid cancellation title. A wrong code is a silent miss (no Action), never a wrong Action.
- **Feed fixtures are synthetic.** The USPTO Open Data Portal and TSDR data dictionaries could not be retrieved; the fixtures under `tests/fixtures/docketing/signals` follow the documented field names.
- **Authored rules have no effective-date review (G205-13, G208-12).**

### Missing catalog Actions (not defined in any catalog; no rule or signal can use them)

`US.PAT.OA.ADVISORY.MAILED`, `US.PAT.ISSUE.NOTIFICATION`, `US.PAT.FILING.RECEIPT`, `US.PAT.MAINTFEE.REMINDER.MAILED`, `US.TM.SUSPENSION.NOTICE`, `US.TM.POSTREG.OA.ISSUED` (G209-08). Suggested codes only; the corpus and feeds name these notices, so until they exist an advisory action, an issue notification, a filing receipt, a maintenance-fee reminder, a trademark suspension notice and a post-registration Office action are not recorded. Post-registration Office actions are also not covered by any rule (G207-03).

### Signal map (task 209)

- 17 of the 25 US trigger Actions are reachable from a signal. 8 are unreachable by design, listed with reasons in `tests/fixtures/docketing/signals/unreachable-triggers.json`: `ASSET.FILING.RECORDED`, `ASSET.NATIONAL_PHASE_ENTRY.RECORDED`, `US.PAT.GRANTED`, `US.DES.GRANTED` (milestones dated from the application record, not from a notice, D209-2), `US.DES.HAGUE.IR.PUBLISHED` (no verified WIPO Hague code, G209-10), and the completion Actions `US.PAT.MAINT.FEE.PAID`, `US.TM.RENEWAL.FILED`, `US.TM.S71.TENTH_YEAR.FILED` (recorded when a person completes the Task).
- Notice-of-allowance events `N/=.` and `MN/=.` cannot be mapped: the schema code pattern has no `=` (G209-06). The NOA document code and PTOL-85 cover the notice.
- A notice of publication and a filing receipt are not mapped: the base date is in the document body, and the base-date enum has no such value (G209-01).
- "Final Office Action" and "Notice of Abandonment" are mapped in neither map, because a title shared by a patent and a trademark notice is ambiguous while the IP type is unknown (G209-02, D209-4).
- Legacy closers SA.., REQ.MIS.PARTS, PEFRREISS and ANE.I are not carried (G209-03).
- Grant-recordation event PGM/ and 371COMP are not mapped: whether their dates equal the grant and national-stage entry dates is unverified, and a wrong date would shift every maintenance fee (G209-07).
- "Offc Action Outgoing" covers a non-final and a final trademark action; it maps to `US.TM.OA.ISSUED` at yellow, a person confirms (G209-09).
- The extraction corpus keeps its own codes beside a translation table (D209-1).
- A poller that reads both documents and events sees one Office action twice; de-duplication is the poller's job (D209-3).

### US/PAT prosecution (task 205)

G205-01 restriction shortened period taken as 2 months (MPEP 817); G205-02 37 CFR 1.495(c) later-of (30M from priority vs 2M from notice) and the 32M ceiling not modelled; G205-03 priority-claim scope excludes design, reissue and national stage; G205-04 bypass continuation copendency taken as the 30M PCT window; G205-05 certified copy (1.55(f)) not authored (needs a "has claimed PRIORITY link" fact from IP); G205-06 priority restoration and late national entry not modelled; G205-07 RCE excludes design (37 CFR 1.114(e)); G205-08 Quayle test widened from RE-only; G205-09 legacy tiers restructured to the spike pattern; G205-10 an after-final reply closes OA-FINAL but not RCE or APPEAL-NOTICE (the bar keeps running); G205-11 oath retriggered on Notice of Allowance; G205-12 IDS window also open until the first action on the merits (3M only modelled); G205-13 effective dates of authored rules; G205-14 notice of appeal after a second non-final rejection not triggered; G205-15 US-PAT-PCT-30M overlaps the WIPO pack's L159.

Also: the benefit-claim rule does not catch a CIP claiming an application outside its procedural chain (R4b-1, stated in the rule); MISSING-PARTS now reports a missing fact when the filing type is unknown, and still fires for provisionals under 1.53(f) wording though the provision is 1.53(g) (MS-08). Legacy rows that were not promoted are a review backlog and not in the release (firm-practice reminders, ended programs, duplicates, uncertain periods, First Action Interview, reexamination, PTA/PTE/reissue/derivation; Q-203-1; lists in `projects/spaarke-rules-engine-r1/notes/task-205-us-pat-prosecution.md` and `task-207-us-tm-madrid.md`).

### US/PAT-MAINT (task 206)

- US patent term (20 years from the earliest non-provisional filing, PTA, PTE, terminal disclaimer) is **not authored**: the IP contract has no PTA, PTE or disclaimer facts.
- The 11.5-year fee is not stopped when the term ends earlier (terminal disclaimer, or earliest filing more than 20 years back); the writer of `dates.expiry` is IP OQ-3.
- Grace is one Task whose final due date is the grace end (not a separate grace tier, Q-109-7). No restoration watch after a lapse instruction (37 CFR 1.378).
- Reissue: the original patent's paid periods are counted via `asset.parent.lastPaidPeriod` (to confirm); the reissue's renewal intent carries no basis date kind where GRANT of the original is arguably right (D-206-3, contract question for task 405).
- `effective.from` 1980-12-12 does not apply 37 CFR 1.362(a); every affected patent is long expired (K-4c-4). Designs owe no maintenance fee and have no rule.

### US/TM (task 207)

G207-01 the 6-month extended Office-action date is shown as a Task before any extension is filed; G207-02 a request for reconsideration of a final action does not stay the time to appeal (a person confirms the close); G207-03 post-registration Office actions not covered; G207-04 final actions on Section 66(a) extensions use the 6-month period (confirm); G207-05 extensions of time to oppose not computed (single day-30 check); G207-06 request to divide after the notice of allowance (the child inherits the parent's SOU dates, no anchor); G207-07 37 CFR 2.66(a)(2) not modelled; G207-08 Supplemental Register not in the facts (Section 15 does not apply there); G207-09 Section 8 / Section 71 window opening shown in the description only; G207-10 registration date of a child divided after registration (IP/onboarding); G207-11 renewal period numbering is N x 10 years from registration (pre-1989 registrations had 20-year terms; imported history must use this numbering); G207-12 per-class renewal and an instruction Task not modelled; G207-13 Section 15 for a registered 66(a) extension not modelled; G207-14 source of the IR cancellation date for transformation; G207-15 a registration milestone recorded while the stage lags further back than ACCEPTED_AWAITING_REGISTRATION (PUBLISHED_FOR_OPPOSITION, UNDER_OPPOSITION, EXAMINATION) plans nothing and nobody is told (review R4c-7, see below); G207-16 closed.

D207-1: next renewals count from `asset.dates.registration` (period N due registration + N x 10 years), not from `dates.expiry` (same dates; OQ-3 open).

### US/DES (task 208)

G208-01 CPA runs beside the final-rejection blocks, an after-final reply does not close it, and a CPA after a non-final action or allowance is not docketed; G208-02 CPA excluded for Hague designations (37 CFR 1.53(d)(1)(i)); G208-03 term regime keyed on the application's own filing date (a continuation filed after 2015-05-13 gets 15 years even with an older parent); G208-04 terminal disclaimer not modelled (no fact); G208-05 term end is the anniversary of grant, not rolled (29 February clamps to 28 February); G208-06 designs filed before 2000-01-01 not covered; G208-07 meaning of no US refusal within 12 months is not stated, the watch only records the lapse; G208-09 Hague IDS window also open until the first action on the merits (3M only); G208-10 the issue-fee rule fires for Hague designations (the 3-month period to confirm); G208-11 Paris priority clocks (6M designs, 12M patents) have no home yet; G208-13 the IR publication must reach the US designation right as `US.DES.HAGUE.IR.PUBLISHED` (signal map and IP). G208-08 and G208-14 are fixed (Hague designations and designs added to eight US/PAT rules).

### Engine and review limits that touch this content

- **R4c-7 (not fixed, owner decision pending):** the plan has no non-blocking "not started" outcome, so a cycle whose start Action arrives at a stage outside its start-stage list plans nothing with no diagnostic (G207-15). An informational plan diagnostic is being added by another task; it is not part of the code this release was built and checked with.
- K-4c-1: the MG-17 filing-type table has no treaty groups; 10 divisional-only drafts need the legacy field checked at promotion (none is in this release).
- K-4c-3: benefit-claim golden cases set the derived fact directly; the reader is covered by the fact-document tests.
- K-4a-1: `FindBundleMismatch` does not compare each artifact's bytes or the calendar and provisional-day list with the bundle. The importer must read calendars and provisional days from the bundle itself, never from `manifest.json` `calendars[]`, until the bundle is signed (assumption A2). This bundle is **unsigned**; its hash is the only integrity check.
- The Section 8 and Section 71 sixth-year grace reading, and the maintenance-fee, trademark and design periods, were checked by reviewers against the statutes and rules (wave 4c review) but not by counsel.

## Owner and counsel questions open for this release

| Id | Question |
|---|---|
| Q-205-1 | Final rejection: three parallel option blocks (OA-FINAL, RCE, APPEAL-NOTICE) or one block with options? Also applies to the CPA block (Q-208-6). Keep IDS, reply-brief and petition Tasks Mandatory as in legacy? |
| G205-01, G205-02, G205-04, G205-13 | Restriction period, later-of 371 rule and 32M limit, bypass copendency, effective dates of authored rules |
| MS-04 | Should a Notice of Allowance or abandonment close open items as Completed rather than NotApplicable? |
| Q-R3b-1 | Does an Action that closes a family close the matching groups in every open block of the rule, or only the one it answers? |
| Q-206-1..6 | 11.5-year fee at term end (IP OQ-3); patent-term computation (PTA, PTE, disclaimer facts missing); grace as one Task vs a grace tier; restoration watch (1.378); fee amounts are reference only; reissue paid-period counting |
| Q-207-1..5 | D207-1 registration-date anchor; G207-01 extended OA Task shown from the start; G207-05 extension-to-oppose Tasks; G207-12 per-class renewal and instruction Task in R1; G207-08/-13 Supplemental Register fact and Section 15 for 66(a) |
| Q-208-1..6 | Effect of no US refusal in 12 months (G208-07); issue fee for Hague designations (G208-10); continuation and divisional design term, term-end convention (G208-03/-05); a term-end Task or `dates.expiry`; where the Paris priority clocks live (G208-11); Q-205-1 for the CPA block |
| R4c-3 (counsel) | For a trademark registered on 29 February, does the 6-month grace run from the end of the period as it falls in a non-leap year (earlier date, used here) or from the anniversary arithmetic (one day later)? Same for the Section 8 and 71 sixth-year grace. Maintenance fees keep the anniversary reading (37 CFR 1.362(e)) |
| Q-209-1..5 | Corpus code rename vs translation table; verification of ABN5, ABN, CTEQ, M905, 371.FEE.M923, NTC.MISS.PRT and the TSDR and Madrid wording against live ODP and TSDR; legacy closers SA.., REQ.MIS.PARTS, PEFRREISS, ANE.I; PGM/ and 371COMP dates; "Offc Action Outgoing" at yellow |
| Q-204-1, Q-204-3 | EPO Rules 126-128 reportedly deleted from 2027-04-01 (EP calendars are in the bundle, no EP rule is); WIPO and EPO provisional days beyond 2026 |
| OQ-201-1, OQ-201-2 | Where the engine version lives; whether `build-bundle` should require an effective date for a non-draft label |
| Golden 011, 012, 017, 030, 031, 032 | Date scenarios unconfirmed; skipped, never counted as passing |

## Hand-offs

- **Task 210 (importer) and 702 (DEV import):** parse `manifest.json` with `ReleaseManifest.Parse`; call `FindBundleMismatch(bundleBytes)` on import and on every load; read calendars and provisional days from the bundle (K-4a-1). The manifest carries no effective date, so `sprk_effectivefrom` has to come from the import request or stay empty. Wait for Servable (malware scan) before loading the stored file.
- **Next release:** a new label and id for any change to the content. This id and label are fixed for this bundle; rebuilding the same tree gives the same hash.
