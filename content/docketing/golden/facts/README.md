# Golden fact fixtures (IP fact contract 1.3.0)

Synthetic `IpRightFacts` documents for the rules engine. They let the evaluator (107-109), the fact resolver's fixture reader (400) and the executor be tested before the IP module ships its fact read model (IP task 061). Task 011 wrote them at contract 1.2.0; they were moved to 1.3.0 after the review of wave 3b (hand-offs from tasks 109 and 400). Every file carries `contractVersion: "1.3.0"`. Task 405c added the 1.5.0 `renewalScope` block (an additive, optional fact) to every file, `ENGINE_MANAGED` from `DEFAULT`, because a cycle with no scope plans nothing. Task 405d added one file of contract 1.9.0, for a reinstated right (`renewal.reinstatement`). Task 405ah added one file of contract 1.15.0, for a right whose latest recorded period is Not paid. Task 405am added the 1.14.0 `priorityClaim` block to every file: `CLAIMED` where the right that answers (the PCT application for a national or regional phase) has a claimed priority or benefit link, otherwise null.

**Source of truth**: the IP fact contract, `C:\code_files\spaarke-wt-spaarke-ip-module-r1\projects\spaarke-ip-module-r1\notes\ip-fact-contract-v1.md` (1.3.0; sections 1.1-1.12 give the shape, section 0.1 the conventions). The alignment note is `projects/spaarke-rules-engine-r1/notes/ip-contract-alignment.md` (section 10 for 1.3.0). 1.3.0 adds to the read model the right's own renewal state (`renewal.*`, G-2) and the procedural ancestors (`parentChain`, G-3), and says rules read the right's own `dates.earliestPriority` while `family.earliestPriorityDate` is only a list summary (G-6). Its write W5 (`RecordIpRenewalDecision`) is not a fact and is not modelled here.

## What these files are, and are not

- **Facts only.** Each file is one right read as of `2026-12-08T09:00:00Z`. There are no expected rule results. Expected plans belong to the rule golden cases, and Helios output is never an expected result (project CLAUDE.md section 6).
- **Synthetic.** All ids, numbers, dates and codes are invented (ADR-015). The office numbers (for example US registration 5200101, international registration 1700001, WO2025000100) sit in real sequential ranges, so they may coincide with real rights: never look them up at an office, and never use them in a live office call or demo outside fixtures. Ids are bare lowercase GUIDs built from a fixed pattern (`5b1c2d3e-0000-4000-8000-000000000NNN` for rights). No title, mark text, name, address, goods text, claim text or inventor fact appears, because the contract excludes them (section 6). Dates are not legal calculations.
- **Not an oracle for code lists.** Codes follow the contract's examples and the IP fixtures. The authoritative lists are the reference rows of the IP `referenceRelease`, which is not published yet (see "Codes used").

## The `_fixture` block

Each file has one extra top-level key, `_fixture` (`id`, `covers`, `synthetic`, `description`, optional `derivedFrom`, `nullCases`). It is not part of the contract. The contract's tolerant-reader rule lets a reader ignore it, and the fixture reader (task 400) should drop every key that starts with `_` before it builds a snapshot. `nullCases` lists, for each file, which nulls are present and why, so a test can assert the evaluator's missing-fact behaviour per case instead of guessing.

## Files

| File | Right | Covers |
|---|---|---|
| `patent-us-continuation.json` | `US-PAT-CON`, pending | **Patent**; continuation; parent = US national stage; outgoing terminal disclaimer; filing-plan facts; `dates.earliestPriority` null (no claimed link) |
| `trademark-us-application.json` | `US-TM-APP`, pending | **Trademark**; two classes with per-class filing basis `US-1A` and `US-1B`; use dates present and null |
| `design-eu-registered.json` | `EM-DES-RCD`, in force | **Design**; three design items, one surrendered; cross-type priority link to a utility model |
| `pct-family-wo-international.json` | `WO-PAT-PCT`, pending | **PCT family**; international application; a claimed and an unclaimed priority link |
| `pct-family-us-national-phase.json` | `US-PAT-NS`, pending | **PCT family**; national stage; filing date = the international filing date, with the entry date beside it (contract 1.11.0); parent = the PCT right; outgoing benefit link; incoming terminal disclaimer |
| `pct-family-ep-regional-phase.json` | `EP-PAT-EPCT`, pending | **PCT family**; Euro-PCT regional phase; filing date and entry date as above |
| `renewal-due-trademark-us.json` | `US-TM-APP`, in force | **Renewal due**; current-term expiry and next renewal date 2027-02-14; renewal state: period 1 open, none recorded; default instruction `ASK`; no parent |
| `renewal-due-patent-gb-validation.json` | `XX-PAT-VAL`, in force | **Renewal due**; annuity; standing instruction `PAY_AUTO` from the family with `fromPeriod` and `serviceStartDate`; parent `lastPaidPeriod`; renewal state: periods 5-6 paid, period 7 open; `parentChain` = the EP right; annuity provider set; outside priority claim |
| `renewal-due-patent-us-reinstated.json` | `US-PAT-UTIL`, in force | **Renewal due**, **reinstated** (contract 1.9.0): period 1 lapsed and is recorded as abandoned, `skippedThroughPeriod` 1; period 2 is due and in grace; no parent |
| `renewal-not-paid-patent-us.json` | `US-PAT-UTIL`, in force | **Not paid** (contract 1.15.0): period 1 paid, period 2 recorded as Not paid, so `lastRecordedPeriod` 2 is above `lastPaidPeriod` 1 and no period is open; the right's closing is not recorded yet; no parent |
| `trademark-madrid-ir.json` | `WO-TM-IR`, in force | Madrid IR with four `designations`, one subsequent (later designation date); class with null filing basis |
| `trademark-madrid-designation-gb.json` | `XX-TM-MD`, pending | Subsequent designation: `dates.designation` set; parent is the IR |
| `patent-planned-null-facts.json` | `US-PAT-PROV`, Planned | **Null semantics**: no filing date, no numbers, no identity number; approver is a contact; `identityDiscriminator` still `BASE` |

The PCT family files, the continuation and the Madrid files share ids, so parent blocks, links and designations resolve across files. The shared family of the patent files is `fa3c2d3e-0000-4000-8000-000000000201`.

Rights that the files point to but that have no file of their own: the US provisional (`...110`), the German utility model (`...161`) and the EP parent of the GB validation (`...121`). The Madrid basic application is `trademark-us-application.json`.

## Engine fact names

Task 011 step 1 maps contract paths to engine fact names. The rule is mechanical so the fact resolver needs no table: **engine fact name = `asset.` + the contract path**, camelCase kept, as in design section 6.1 (`asset.ipType`). Collections stay collections.

| Contract path | Engine fact |
|---|---|
| `ipType` | `asset.ipType` |
| `filingType.code`, `.routeCode`, `.filingKindCode`, `.subtypeCode` | `asset.filingType.code` and so on |
| `office.st3Code`, `.kind`, `.treaties`, `.oneClassPerApplication`, `.maxClassesPerApplication`, `.oneDesignPerApplication` | `asset.office.*` |
| `status.lifecycle`, `.stageCode`, `.closedReasonCode`, `.closedReasonContinued`, `.st27State` | `asset.status.*` |
| `dates.filing`, `.earliestPriority`, `.publication`, `.grant`, `.registration`, `.designation`, `.expiry`, `.nextRenewal` | `asset.dates.*` |
| `entitySize`, `markForm`, `kindOfMark`, `language`, `claimsCount` | `asset.entitySize` and so on |
| `classes[]`, `designItems[]`, `designations[]`, `links[]`, `parties.currentOwnership[]` | `asset.classes`, `asset.designItems`, `asset.designations`, `asset.links`, `asset.parties.currentOwnership` (collection facts) |
| `parent.*` (including `parent.dates.*`, `parent.lastPaidPeriod`, `parent.lastPaidOn`) | `asset.parent.*` |
| `parentChain[]` (1.3.0: `rightId`, `filingTypeCode`, `officeSt3Code`, `filingDate`, from the immediate parent to the root; empty when there is no parent) | `asset.parentChain` (collection fact; the reader exposes no scalar from it except the derived `asset.parentChain.earliestFilingDate` below) |
| `renewal.lastRecordedPeriod`, `.lastPaidPeriod`, `.lastPaidOn`, `.openPeriodNumber` (1.3.0; `renewal` is null when the right has no renewal row, which means no renewal history, not a missing fact) | `asset.renewal.*` |
| `renewal.reinstatement.recordId`, `.reinstatedOn`, `.lapsedPeriod`, `.lapsedPeriodOpen`, `.hasDesignItemRows`, `.skippedThroughPeriod` (1.9.0; left out, not null, when the right was never reinstated) | `asset.renewal.reinstatement.*` |
| `parties.annuityProviderId`; `family.*`; `numbers.*`; `planning.*` | `asset.parties.annuityProviderId`; `asset.family.*`; `asset.numbers.*`; `asset.planning.*` |
| `renewalInstruction.code`, `.source`, `.fromPeriod`, `.serviceStartDate` | `asset.renewalInstruction.*` |
| `renewalScope.code`, `.source` (1.5.0) | `asset.renewalScope.*` |
| `priorityClaim.code` (1.14.0; `CLAIMED`, `NONE` or null for not known) | `asset.priorityClaim.code` |
| `contractVersion`, `asOf`, `referenceRelease`, `rightId` | not rule facts; snapshot metadata (`asOf` is the evaluation as-of input) |

Two things are **engine-side, not contract facts**: `priorityElseFiling` (= `asset.dates.earliestPriority`, or `asset.dates.filing` when that is null; the contract forbids the fallback, so the engine owns it and rules must name it), and the Action facts (`action.typeCode`, `action.baseDate`), which come from the triggering Action. Tasks 107 and 400 confirm or change this naming; if they change it, change this table and the alignment note in the same PR.

One fact is a **reader derivation, not a contract field** (review wave 4b, R4b-1): `asset.parentChain.earliestFilingDate`, derived by `IpFactDocument` from `parentChain`. It is the earliest `filingDate` of every ancestor in the chain (no office filter; order not relied on). `parent: null` makes it null (the BFF classifies it NotApplicable, like `asset.parent.*`). Under a present parent it is null (Unknown) when the chain is missing, empty, not a list, or any ancestor lacks an ISO `filingDate`: a date is never taken from part of the chain. A document with neither `parent` nor `parentChain` leaves it missing. Rules that anchor on an ancestor (US-PAT-BENEFIT-CLAIM-PARENT) read it, and an anchor on a null fact reports it missing.

Two more are derived from the last entry of the chain, the right's **first application** (task 405ak): `asset.parentChain.firstApplication.filingTypeCode` and `asset.parentChain.firstApplication.filingDate`, for a right that came through the PCT the international filing date. They are null together: with no parent (NotApplicable), and (Unknown) when the chain is missing or empty, when any ancestor lacks a filing type or an ISO filing date, or when the last entry is not the earliest of the chain, the parent and the right's own filing date. The chain ends with the topmost application that is **recorded**, so a rule that reads the date also tests the filing type with `in`, for types that are a first filing (validator code RV044): without a recorded PCT application the type is the European one and the rule does not apply.

## Null semantics

The contract (section 0.1) says a fact that is unknown or does not apply is `null`, or an empty array, and that a rule's `is-null` test reads this. It does **not** distinguish "unknown" from "does not apply", which design section 12.1 (R10) expects ("cannot evaluate" fires only for unknown). That gap is U-15 (G-1 in the alignment note). Until it settles:

- the evaluator treats a null a rule needs as a **missing fact**: it emits a diagnostic and no intent, and never guesses or throws (task 107);
- fixtures never hold placeholder dates;
- `identityDiscriminator` is never null; collections are empty arrays, never null.

## Codes used

Codes follow the contract's examples and the IP module fixtures (`tests/fixtures/ip-module/*.json`, read only), converted to contract style (upper case, underscores). Codes marked **inferred** are not named in the contract text and must be confirmed against the IP reference release (IP tasks 010, 016; contract OQ-9). Task 110 uses this list when the IP stage list is unpublished.

| Kind | Codes in these files |
|---|---|
| Filing type | `US-PAT-PROV`, `US-PAT-NS`, `US-PAT-CON`, `WO-PAT-PCT`, `EP-PAT-EPCT`, `XX-PAT-VAL`, `XX-UM-APP`, `US-TM-APP`, `WO-TM-IR`, `XX-TM-MD`, `EM-DES-RCD` (from IP design 5.5.4 via the IP fixtures; contract section 1.2 names `US-PAT-CON` and `XX-TM-MD`) |
| Route / kind / subtype | `NATIONAL`, `PCT_INTL`, `PCT_NATIONAL_PHASE`, `REGIONAL_PCT_PHASE`, `VALIDATION`, `MADRID_IR`, `MADRID_DESIGNATION`, `EU_WIDE` / `ORIGINAL`, `PROVISIONAL`, `CONTINUATION` / `UTILITY` (all in contract section 1.2) |
| Lifecycle | `PLANNED`, `PENDING`, `IN_FORCE` (contract section 1.4) |
| Stage | `FILED`, `EXAMINATION`, `GRANTED`, `PUBLISHED` (contract examples); `REGISTERED`, `APPROVED_TO_FILE` (**inferred**) |
| Link type | `PRIORITY`, `US_PROVISIONAL_BENEFIT`, `TERMINAL_DISCLAIMER` (contract section 1.10); `MADRID_BASIC` (**inferred**; the IP fixture says `MADRID-BASIC`) |
| Class status, design-item status | `PENDING`, `REGISTERED`; `REGISTERED`, `SURRENDERED` (**inferred**; the contract lists no values) |
| Nice edition | `NCL-10`, `NCL-12` (**inferred** format) |
| Filing basis | `US-1A`, `US-1B` (contract section 1.7) |

## Using the fixtures

- A golden runner loads every `*.json` here, ignores `_fixture`, and builds the fact snapshot (task 107's runner, task 400's fixture reader).
- A new fixture follows the shape above: all contract keys present (null or empty when absent), `contractVersion: "1.3.0"` or the later version whose facts it holds, bare lowercase GUIDs, `yyyy-MM-dd` dates, and a `_fixture` block that names what it covers and why each null is null.
- A right with a renewal row carries a `renewal` object consistent with its story (`dates.nextRenewal` set means a period is open); every other right carries `renewal: null`. `family.earliestPriorityDate` equals the earliest `dates.earliestPriority` of the family's rights in these files (contract 1.3.0, G-6).
- Do not edit `tests/fixtures/ip-module/` or any file in the IP worktree to match these.
