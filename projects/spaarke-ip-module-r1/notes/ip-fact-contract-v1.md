# IP fact contract — v1.15.0 (IP module ↔ rules engine)

> **Contract version**: `1.15.0` · **Status**: 1.0.0–1.4.0 agreed by both sessions (2026-12-08; 1.4.0 requested by the rules engine for its task 203 drafts); 1.5.0 (provider scope, IP task 064h) pending the rules engine session; 1.6.0 (`renewalInstruction.belowFromPeriod`, IP task 064c-1) agreed in principle by the rules engine (2026-12-22, OQ-9 and OQ-10), its read lands with rules task 405f; 1.7.0 (a renewal history that cannot be read) and 1.8.0 (an unknown provider scope) agreed with the rules engine (2026-12-22); 1.9.0 (the reinstatement of a right) agreed with the rules engine (2026-12-23); 1.10.0 (the last Not payable period, and the raises of a period closed by a person) agreed with the rules engine (2026-12-25); 1.11.0 (the filing date of a right that came through the PCT, and its basis) agreed with the rules engine (2026-12-26); 1.12.0 (the filing date of a validation and of a unitary patent, and its basis) agreed with the rules engine (2026-12-27); 1.13.0 (a parent or family instruction from a later period ends the reading, `renewalInstruction.endedBy`) agreed with the rules engine (2026-12-29); 1.14.0 (`priorityClaim`) agreed with the rules engine (2026-12-31); 1.15.0 (the outcome Not paid and the closed reason `LAPSED_ANSWER`) agreed with the rules engine (2027-01-02) · **Date**: 2027-01-02
> **Owner (producer side)**: `spaarke-ip-module-r1` (record shape, integrity, the BFF write path for IP tables)
> **Consumer**: `spaarke-rules-engine-r1` (fact resolver, `CreateFamilyMembers`, `CycleSchedule`, executor)
> **Sources**: IP design v0.4.2 §5, §8, §9.3, §11, §11.1 (v0.4.2 adds §5.3 identity, §5.5.5 stages and closed reasons, §8 run key, duplicate check and filing-plan facts); spec FR-21, FR-23; rules engine design v0.5.2 §5.3, §6.7, §8.6–§8.8, §14.1 (read, not edited)
> **Agreed by rules engine session**: ☑ 1.0.0–1.2.0, 2026-12-08 (its commits a2b8539bf7, 2347620685) · ☑ 1.3.0, 2026-12-08 (its commit 8d14e254ad) · ☐ 1.5.0 (§1.12 `renewalScope`, §3.3, §3.6; requested by rules task 405) · ☑ 1.7.0, 2026-12-22 · ☑ 1.8.0, 2026-12-22 · ☑ 1.9.0, 2026-12-23 (§1.12 `renewal.reinstatement`, §1.14a, §3.3) · ☑ 1.10.0, 2026-12-25 (§1.12 `renewal.lastNotPayablePeriod`, §2.4), the meaning of `periodNumber` (§3.3) 2026-12-26 · ☑ 1.11.0, 2026-12-26 (§1.5 `dates.filing` and `dates.filingBasis`, §1.12) · ☑ 1.12.0, 2026-12-27 (the same two facts on `VALIDATION` and `UNITARY`, §1.12) · ☑ 1.13.0, 2026-12-29 (§1.12 `renewalInstruction.endedBy`, "Reading `renewalInstruction` for period N" and "What a person is told") · ☑ 1.14.0, 2026-12-31 (§1.12 `priorityClaim`) · ☑ 1.15.0, 2027-01-02 (§1.1 `status.closedReasonCode`, §1.12, §2.4, §3.4)
> **Consumed by**: IP tasks 061 (fact read model), 062 (seam + stub engine), 063 (renewal output endpoint), 064 (pay/abandon, provider scope)

---

## 0. How to read this contract

- **What it fixes**: the shape and meaning of (A) the facts the BFF exposes for one right, (B) the creating-Action raise, and (C) the writes the engine may make through the BFF.
- **What it does not fix**: transport, caller identity and the Action type codes. Those are open questions (§8, OQ-1, OQ-2, OQ-4). The shapes here are transport-neutral and work in-process (an interface inside the BFF), as a job message or over HTTP.
- **Column names** marked *(proposed)* are this contract's working names. The schema tasks (010–017, 050, 060) fix the final logical names. A rename there is a PATCH change to this contract (§7), as long as meaning and type stay the same.
- **Ownership rule** (design §11): this module owns record shape, relationships and integrity. The engine owns dates and the decision to create records. Neither writes the other's invariants (ADR-002).

### 0.1 Conventions (binding for every payload)

| Item | Rule |
|---|---|
| Identifiers | Every GUID is **bare and lowercase** (`3f2a…`, never `{3F2A…}`) (ADR-044). Producers emit that form. The BFF also canonicalizes every GUID it receives from the engine, at its own boundary |
| Codes | Stable upper-case codes (`US-PAT-CON`, `PENDING`, `US-1B`). **Labels and names never appear** (rules engine D-DK-28: identity by code). Code lists are versioned reference data, not part of the contract version |
| Dates | Legal dates are **office-local calendar dates**, `yyyy-MM-dd`, with no time and no zone (rules engine §6.4). Timestamps (`asOf`, `occurredAt`) are UTC ISO-8601 |
| Nulls | A fact that is unknown or does not apply is `null` (or an empty array). A rule's `is-null` test reads this. No placeholder dates are allowed |
| Versioning | Every payload carries `contractVersion`. Readers ignore unknown fields (tolerant reader). See §7 |
| Content | **ADR-015**: identifiers, codes, dates, counts and flags only. Excluded content is listed in §6 |

---

## 1. Fact read model — `IpRightFacts`

One document per right, read **as of** a timestamp. The engine's fact resolver (rules engine §5.3) reads it. The BFF builds it from the IP tables and the joined reference rows (design §11, with every §11.1 change). Every fact below is listed in design §11 or §11.1 unless the *Basis* column says otherwise.

### 1.1 Envelope

| Fact | Type | Source | Basis |
|---|---|---|---|
| `contractVersion` | string (semver) | constant `1.15.0` | §7 |
| `asOf` | UTC timestamp | read time | Bitemporal evaluation (rules engine §7.1) |
| `referenceRelease` | string | content version of the filing-type, stage, closed-reason and link-type reference rows used (NFR-08) | §11.1 "filing types are versioned"; static analysis tests rules against a release |
| `rightId` | guid | `sprk_ipright.sprk_iprightid` | §11 |
| `ipType` | code: `PATENT` · `UTILITY_MODEL` · `DESIGN` · `TRADEMARK` · `SPC` | `sprk_ipright.sprk_iptype` *(proposed)* | §11 "IP type"; §5.5.2 |

### 1.2 Classification (§11.1 change 1: one filing type plus its hidden codes)

| Fact | Type | Source | Basis |
|---|---|---|---|
| `filingType.id` | guid | `sprk_ipright.sprk_filingtypeid` → `sprk_ipfilingtype_ref` *(proposed)* | §11.1 |
| `filingType.code` | code (e.g. `US-PAT-CON`, `XX-TM-MD`) | `sprk_ipfilingtype_ref.sprk_code` *(proposed)* | §11.1: rules match on it |
| `filingType.routeCode` | code (`NATIONAL`, `PCT_INTL`, `PCT_NATIONAL_PHASE`, `REGIONAL`, `REGIONAL_PCT_PHASE`, `UNITARY`, `VALIDATION`, `MADRID_IR`, `MADRID_DESIGNATION`, `HAGUE_IR`, `HAGUE_DESIGNATION`, `EU_WIDE`) | `sprk_ipfilingtype_ref.sprk_routecode` *(proposed)*, hidden | §11.1: broad rules; §5.5.2 |
| `filingType.filingKindCode` | code (`ORIGINAL`, `PROVISIONAL`, `CONTINUATION`, `CIP`, `DIVISIONAL`, `REISSUE`, `TRANSFORMATION`, `CONVERSION`, `RE_REGISTRATION`, `BRANCH_OFF`) | `sprk_ipfilingtype_ref.sprk_filingkindcode` *(proposed)*, hidden | §11.1 |
| `filingType.subtypeCode` | code (`UTILITY`, `PLANT`, `DESIGN_PATENT`, `UTILITY_MODEL`, `SPC`, …) or null | `sprk_ipfilingtype_ref.sprk_subtypecode` *(proposed)*, hidden | §11.1 |

The value lists above are illustrative. The authoritative lists are the reference rows of `referenceRelease` (tasks 010 and 016).

### 1.3 Office (ST.3 code, treaty flags, filing limits)

| Fact | Type | Source | Basis |
|---|---|---|---|
| `office.id` | guid | `sprk_ipright.sprk_officeid` → `sprk_countryregion_ref` (extended, D-IP-07) *(proposed)* | §11 |
| `office.st3Code` | code (WIPO ST.3, e.g. `US`, `EP`, `WO`, `EM`) | `sprk_countryregion_ref.sprk_st3code` *(proposed)* | §11 "office (ST.3 code …)" |
| `office.kind` | code: `NATIONAL` · `REGIONAL` · `INTERNATIONAL` | `sprk_countryregion_ref.sprk_officekind` *(proposed)* | §5.4 |
| `office.treaties` | code[]: subset of `PCT`, `EPC`, `UP`, `MADRID`, `HAGUE`, `PARIS`, `EU`, `EPC_EXTENSION`, `EPC_VALIDATION` | treaty flag columns on `sprk_countryregion_ref` *(proposed)* | §11 "treaty flags"; §5.4. An array, so a new treaty is a reference change, not a contract change |
| `office.oneClassPerApplication` | bool | `sprk_countryregion_ref.sprk_oneclassperapplication` *(proposed)* | §11.1 single-class offices (`CreateFamilyMembers` member key office + class) |
| `office.maxClassesPerApplication` | int or null | `sprk_countryregion_ref.sprk_maxclasses` *(proposed)* | §5.4, §5.5.6 |
| `office.oneDesignPerApplication` | bool | `sprk_countryregion_ref.sprk_onedesignperapplication` *(proposed)* | §5.5.6 |

### 1.4 Status (§11.1 change 4: lifecycle, stage and closed reason)

| Fact | Type | Source | Basis |
|---|---|---|---|
| `status.lifecycle` | code: `PLANNED` · `PENDING` · `IN_FORCE` · `CLOSED` | `sprk_ipright.sprk_lifecycle` *(proposed)*, derived from the stage by the BFF, never written directly (FR-14) | §11; also the engine's volume bucket |
| `status.stageCode` | code (e.g. `FILED`, `EXAMINATION`, `GRANTED`, `IN_GRACE_PERIOD`, `NATIONAL_PHASE` (1.1.0: PCT applications)) | `sprk_ipright.sprk_stageid` → stage reference row code *(proposed)* | §11.1: `FieldDerivation` writes the stage |
| `status.closedReasonCode` | code or null (`ABANDONED`, `WITHDRAWN`, `REFUSED`, `LAPSED`, `EXPIRED`, `REVOKED`, `SURRENDERED`, `NOT_VALIDATED`, `CONVERTED`, `MERGED`, `TRANSFERRED_OUT`; 1.1.0 adds `NATIONAL_PHASE_FILED`, `PCT_FILED`, `NON_PROVISIONAL_FILED`, `VALIDATIONS_FILED`, `NOT_FILED`, `STOP_PROSECUTION`, `NO_EXAM_REQUEST`; 1.15.0 adds `LAPSED_ANSWER`: an answer to the office was missed. Only `LAPSED` says that the fee of a period was not paid; codes are compared as a whole) | `sprk_ipright.sprk_closedreasonid` → reference code *(proposed)* | §11; §5.5.5 |
| `status.closedReasonContinued` | bool or null (1.1.0) | the closed-reason row's **continued in later filings** flag *(proposed)*: `true` for the four route-completed reasons, so a rule or report can tell a completed route from a loss; null when not Closed | §5.5.5 v0.4.2 (Helios review R-03) |
| `status.st27State` | code or null (`ACTIVE`, `NOT_ACTIVE`, `TERMINATED`, `UNSPECIFIED`) | derived from the stage row; for a Closed right, from the closed-reason row (1.1.0) | §5.5.5 (office data exchange); for convenience, not required by rules |

### 1.5 Dates

| Fact | Type | Source | Basis |
|---|---|---|---|
| `dates.filing` | date or null | `sprk_ipright.sprk_filingdate`. The right's own filing date; **1.11.0:** on the routes `PCT_NATIONAL_PHASE` and `REGIONAL_PCT_PHASE` the international filing date, the filing date of the PCT application (§1.12, "Filing date of a right that came through the PCT"); **1.12.0:** on the routes `VALIDATION` and `UNITARY` the filing date of the European patent (§1.12, "Filing date of a validation and of a unitary patent") | §11 |
| `dates.filingBasis` (1.11.0, 1.12.0) | code, left out when it does not apply: `PCT_RECORDED` · `PARENT_RECORDED` · `ENTERED` | `PCT_RECORDED`: the date equals the filing date of the recorded PCT application, compared at this read. `PARENT_RECORDED` (1.12.0): the date equals the filing date of the recorded European patent, compared at this read. `ENTERED`: a person or an import stated it, and no PCT application (on the two PCT routes) or European patent (on `VALIDATION` and `UNITARY`) with a filing date is recorded. Only on those four routes, and only for the right itself (not on `parent` or `parentChain`) | §1.12 |
| `dates.earliestPriority` | date or null | computed: the earliest `date` over the claimed priority and benefit links (§1.10). **Null when there is no claim**; there is no fallback to the filing date, so rules choose their own anchor | §11 "priority (earliest …)" |
| `dates.publication` | date or null | `sprk_ipright.sprk_publicationdate` *(proposed)* | §11 |
| `dates.grant` | date or null | `sprk_ipright.sprk_grantdate` *(proposed)* | §11 |
| `dates.allowance` | date or null | `sprk_ipright.sprk_allowancedate` *(1.4.0; column added by task 050)*: the date of the office's allowance decision (USPTO: the Notice of Allowance mailing date) | rules engine MG-04, 110 drafts |
| `dates.nationalPhaseEntry` | date or null | `sprk_ipright.sprk_nationalphaseentrydate` *(1.4.0; column added by task 050)*: the date the right entered the national **or regional** phase from a PCT application (US 371(c), EP regional phase entry). Null on every other route; never a fallback to `dates.filing` | rules engine MG-04, 44 drafts |
| `dates.registration` | date or null | `sprk_ipright.sprk_registrationdate` *(proposed)* | §11 |
| `dates.designation` | date or null | `sprk_ipright.sprk_designationdate` *(proposed)*, set on Madrid and Hague designations; a subsequent designation carries its later date | §11.1 change 5: refusal-period and renewal anchor |
| `dates.expiry` | date or null | `sprk_ipright.sprk_expirydate` *(proposed)*: the current-term expiry, the asset date that the next renewal anchors on | §5.2 key dates; §9.3 anchor. Who writes it: OQ-3 |
| `dates.nextRenewal` | date or null | `sprk_ipright.sprk_nextrenewaldate` *(proposed)*, written only by engine output (§3.3) | §11 `CycleSchedule` output, read back. In a caller-scoped read it is `null` and named in `unavailableFacts` when it is not available (§1.14a) |

Per-claim priority dates are on the links (§1.10).

### 1.6 Type-specific facts

| Fact | Type | Applies to | Source | Basis |
|---|---|---|---|---|
| `entitySize` | code or null: `LARGE` · `SMALL` · `MICRO` | Patents (US) | `sprk_ipright.sprk_entitysize` *(proposed)* | §11 |
| `markForm` | code or null: `WORD`, `FIGURATIVE`, `COMBINED`, `SHAPE_3D`, `COLOUR`, `SOUND`, `MOTION`, `MULTIMEDIA`, `HOLOGRAM`, `POSITION`, `PATTERN` | Trademarks | `sprk_ipright.sprk_markform` *(proposed)* | §11 |
| `kindOfMark` | code or null: `INDIVIDUAL` · `COLLECTIVE` · `CERTIFICATION` | Trademarks | `sprk_ipright.sprk_kindofmark` *(proposed)* | §11 |
| `language` | code or null (ISO 639-1 filing / proceedings language) | All | `sprk_ipright.sprk_languagecode` *(proposed)* | §11 |
| `claimsCount` | int or null | Patents, utility models | `sprk_ipright.sprk_claimscount` *(proposed)* | §11. A **number only**; claim text is excluded (§6) |

### 1.7 Trademark classes (`sprk_iptrademarkclass`, per-class filing basis)

`classes`: array (empty for non-trademarks). One element per class row:

| Fact | Type | Source | Basis |
|---|---|---|---|
| `classId` | guid | `sprk_iptrademarkclass.sprk_iptrademarkclassid` | §11 |
| `niceClass` | int (1–45) | `sprk_iptrademarkclass.sprk_niceclass` *(proposed)* | §11 |
| `niceEdition` | code or null | `sprk_iptrademarkclass.sprk_niceedition` *(proposed)* | §5.2 |
| `filingBasisCode` | code or null: `US-1A`, `US-1B`, `US-44D`, `US-44E`, `US-66A` | `sprk_iptrademarkclass.sprk_filingbasis` *(proposed)* | §11.1 "filing basis per class" |
| `statusCode` | code | `sprk_iptrademarkclass.sprk_status` *(proposed)* | §5.2 |
| `firstUseDate`, `firstUseInCommerceDate` | date or null | class row use-date columns *(proposed)* | §5.2 "use dates where the country needs them" |

The goods and services text is excluded (§6). At a single-class office the array has exactly one element (FR-12).

### 1.8 Design items (`sprk_ipdesignitem`)

`designItems`: array (empty for non-designs). One element per item:

| Fact | Type | Source | Basis |
|---|---|---|---|
| `designItemId` | guid | `sprk_ipdesignitem.sprk_ipdesignitemid` | §11 |
| `itemNumber` | int | `sprk_ipdesignitem.sprk_itemnumber` *(proposed)* | §5.2 |
| `locarnoClass` | code (e.g. `14-03`) | `sprk_ipdesignitem.sprk_locarnoclass` *(proposed)* | §5.2 |
| `statusCode` | code | `sprk_ipdesignitem.sprk_status` *(proposed)* | §5.2; renewal and surrender are per design |

The product indication text and the representation document are excluded (§6).

### 1.9 Parent and designations (the procedural hierarchy)

`parent`: object or null (the one hierarchical parent, `sprk_ipright.sprk_parentrightid` *(proposed)*):

| Fact | Type | Source |
|---|---|---|
| `parent.rightId` | guid | parent row id |
| `parent.filingTypeCode`, `parent.routeCode` | code | parent's filing-type row |
| `parent.officeSt3Code` | code | parent's office |
| `parent.lifecycle`, `parent.stageCode` | code | parent's status (e.g. "parent must be pending" for `US-PAT-CON`) |
| `parent.dates` | object: `filing`, `earliestPriority`, `publication`, `grant`, `registration` | parent's dates (§1.5 types) |

Basis: §11 "parent right with its filing type and dates".

`designations`: array, the child rights of an international registration (rights whose parent is this right and whose route is `MADRID_DESIGNATION` or `HAGUE_DESIGNATION`). Elements: `rightId`, `officeSt3Code`, `filingTypeCode`, `designationDate`, `lifecycle`. Basis: §11 "designations (child rights of an IR)". The array is empty for rights that are not international registrations.

### 1.10 Links (`sprk_iprightlink` + `sprk_iplinktype_ref` flags)

`links`: array; one element per link row in **both** directions:

| Fact | Type | Source | Basis |
|---|---|---|---|
| `linkId` | guid | `sprk_iprightlink.sprk_iprightlinkid` | §11 |
| `direction` | code: `OUTGOING` (this right → target) · `INCOMING` (another right → this right) | which end this right is | Contract shape: a provisional needs to see the incoming benefit claims |
| `linkTypeCode` | code (e.g. `PRIORITY`, `US_PROVISIONAL_BENEFIT`, `SENIORITY`, `TERMINAL_DISCLAIMER`, `FILED_TOGETHER`) | `sprk_iplinktype_ref.sprk_code` *(proposed)* | §11 "link types" |
| `flags.affectsTerm` | bool | link-type row | §11 "with their flags"; §5.2 |
| `flags.affectsFilingDeadline` | bool | link-type row | same |
| `flags.inheritsDatesFromParent` | bool | link-type row | same |
| `flags.renewalHandledAtParent` | bool | link-type row | same |
| `otherRightId` | guid or null | the right at the other end, when it is in the portfolio | §6.2 |
| `otherFilingTypeCode` | code or null | its filing type, when in the portfolio | |
| `outside.officeSt3Code`, `outside.applicationNumberNormalised`, `outside.date` | code / string / date, or null | outside-target columns on the link row *(proposed)* | §6.2 "outside targets are first-class" |
| `date` | date or null | the claimed date: the other right's filing date, or `outside.date` | per-claim priority dates (§11) |
| `claimed` | bool | `sprk_iprightlink.sprk_claimed` *(proposed)*: whether the priority or benefit is asserted (a flag, not claim text) | §5.2 |

`FILED_TOGETHER` carries no deadline flags (§11.1, single-class offices).

### 1.11 Parties (§11.1 change 6)

`parties.currentOwnership`: array of current `sprk_ipownership` rows (`toDate` is null or on/after `asOf`) that apply to this right. A row on the right overrides an inherited family row:

| Fact | Type | Source |
|---|---|---|
| `ownershipId` | guid | `sprk_ipownership.sprk_ipownershipid` |
| `role` | code: `APPLICANT` · `OWNER` | `sprk_ipownership.sprk_role` *(proposed)* |
| `partyKind` | code: `ORGANIZATION` · `CONTACT` | which lookup is set |
| `partyId` | guid | `sprk_organization` or `contact` id |
| `share` | decimal or null | `sprk_ipownership.sprk_sharepercent`: a **percentage, 0 to 100**, as stored (a sole owner is `100`, not `1.0`; agreed with the rules engine 2026-12-13) |
| `fromDate`, `recordedAtOfficeDate` | date or null | ownership row dates *(proposed)* |
| `inherited` | bool | true when the row comes from the family |

`parties.annuityProviderId`: guid or null, from `sprk_ipright.sprk_annuityproviderid` → `sprk_organization` *(proposed)*. Basis: §11.1, the provider-managed scope (rules engine §14.1).

Names, addresses and every inventor fact are excluded (§6). Inventors are not facts in v1.

### 1.12 Family and identity

| Fact | Type | Source | Basis |
|---|---|---|---|
| `family.id` | guid | `sprk_ipright.sprk_familyid` → `sprk_ipfamily` *(proposed)* | §11 (every right has one family, FR-09) |
| `family.firstFilingRightId` | guid or null | `sprk_ipfamily.sprk_firstfilingrightid` *(proposed)* | §5.2 |
| `family.earliestPriorityDate` | date or null | `sprk_ipfamily.sprk_earliestprioritydate` *(proposed)* | §5.2 |
| `family.clientId` | guid or null | `sprk_ipfamily.sprk_clientid` → `sprk_organization` *(proposed)* | Per-client record scope (rules engine §14.1); §5.6 |
| `numbers.applicationNormalised` | string or null | `sprk_ipright` normalised application number *(proposed)* | §11; part of the identity number below (§5.3 v0.4.2) |
| `numbers.publicationNormalised`, `numbers.registrationNormalised`, `numbers.internationalNormalised` | string or null | normalised number columns *(proposed)* | §5.3 |
| `numbers.identityNumber` | string or null (1.1.0) | `sprk_ipright.sprk_identitynumbernorm` *(proposed)*: the normalised application number, or the normalised international number when there is none; null when the right has neither (no enforced identity) | §5.3 v0.4.2 (Helios review R-01) |
| `numbers.identityDiscriminator` | string (1.1.0), never null | `sprk_ipright.sprk_identitydiscriminator` *(proposed)*: `BASE`, or parts in order: `UP` (filing type), `C` + two-digit class or `D` + design number (per-class or per-design member), `R` + n (repeat designation), e.g. `C09R2` | §5.3 v0.4.2. The asset match is office + IP type + identity number + discriminator; a match that differs only by discriminator is ambiguous |

Only the normalised numbers are exposed, produced by the one shared normaliser (FR-10, task 020).

**Filing plan (1.1.0; design §8 v0.4.2, Helios review R-04).** Set while the right is Planned and kept afterwards. Ids only; no names (§6).

| Fact | Type | Source | Basis |
|---|---|---|---|
| `planning.approvedByKind` | code or null: `USER` · `CONTACT` | which of the two approver lookups is set *(proposed: `sprk_approvedbyuserid`, `sprk_approvedbycontactid`)* | §8 filing-plan facts |
| `planning.approvedById` | guid or null | the set approver lookup | §8 |
| `planning.approvedOn` | date or null | `sprk_ipright.sprk_approvedtofileon` *(proposed)*; stamped when the stage moves to Approved to file | §8 |
| `planning.filingBatchId` | string or null | `sprk_ipright.sprk_filingbatchid` *(proposed)*: the wizard run id; null for rights created outside a wizard or `CreateFamilyMembers` run | §8 run key |
| `planning.targetFilingDate` | date or null | `sprk_ipright.sprk_targetfilingdate` *(proposed)* | §8 |

**Renewal instruction (1.2.0; design §9.4 v0.4.3, Helios review R-07).** Resolved by the BFF; the engine applies it when it writes the next period and when it projects later ones.

| Fact | Type | Source | Basis |
|---|---|---|---|
| `renewalInstruction.code` | code: `PAY_AUTO` · `ASK` · `DO_NOT_RENEW` · `PAID_OTHER_CHANNEL` · `UNKNOWN` (1.7.0) | right → procedural parent → family → `ASK` *(proposed: `sprk_renewalinstruction`)*. **`UNKNOWN`: the level holds an option value the BFF does not know** (below) | §9.4 |
| `renewalInstruction.source` | code: `RIGHT` · `PARENT` · `FAMILY` · `DEFAULT` | which level supplied it | §9.4 |
| `renewalInstruction.fromPeriod` | int or null | `sprk_renewalinstructionfromperiod` *(proposed)* on the supplying level; earlier periods resolve from the next level up (1.6.0: `belowFromPeriod`, below). A null from-period, or 1, means the level applies to every period. **1.13.0:** a `PARENT` or `FAMILY` level with a from-period above 1 is given as stored and ends the reading (below) | §9.4 |
| `renewalInstruction.serviceStartDate` | date or null | `sprk_renewalservicestartdate` *(proposed)* of the level that supplied `code`, on every level of `belowFromPeriod` too (1.6.0); periods that level covers and that are due before it resolve to `PAID_OTHER_CHANNEL`; null when the level holds none | §9.4 |
| `renewalInstruction.belowFromPeriod` | object or null (1.6.0) | What resolves for the periods **before** the supplying level's `fromPeriod`: `{ code, source, fromPeriod, serviceStartDate, belowFromPeriod }` of the next level up (right → procedural parent → family) that holds an instruction, built by the same rule, so it nests. `serviceStartDate` is that level's own. **Null** when `fromPeriod` is null or 1 (the level applies to every period), and when no level above holds an instruction; in that second case the periods before `fromPeriod` resolve `ASK` (`DEFAULT`) and the chain does not say so (the default is not a level). It holds every level as stored, also a level that ends the reading (1.13.0) and the levels behind it. At most **3 levels deep**, counting the top (one per level that holds an instruction: right, parent, family) | §9.4; rules engine R7, OQ-9, OQ-10 |
| `renewalInstruction.endedBy` (1.13.0) | code, left out when it does not apply: `PARENT` · `FAMILY` | The first level that ends the reading because it is a parent or family level with a `fromPeriod` above 1, met in the order right → procedural parent → family and not behind a level that covers every period. On the top object only, never on a level of `belowFromPeriod`; never null. A reading that ends for another reason (a `fromPeriod` below 1, a `source` the reader does not know) has no `endedBy`: the BFF logs it | §9.4 |
| `parent.lastPaidPeriod`, `parent.lastPaidOn` | int or null, date or null | the procedural parent's latest recorded renewal with outcome paid. 1.7.0: both absent, and named in `unavailableFacts`, when the parent's renewal history cannot be read (below) | §9.4: inherited paid terms are computed by `CycleSchedule` |

**Reading `renewalInstruction` for period N (1.6.0, 1.13.0; ONE rule, `IpFactCodes.InstructionFor`, also used by W5's standing derivation).** Start at the top. Before a level is used or passed, look at its `source` and `fromPeriod`: a `PARENT` or `FAMILY` level whose `fromPeriod` is above 1 **ends the reading for every period** that reaches it, before that `fromPeriod` and from it on. The answer is then `ASK` (`DEFAULT`) with no `fromPeriod` and no service start date: nothing that level holds is applied, whatever its `code`, and no level behind it is asked. A `fromPeriod` below 1 on any level, and a `source` the reader does not know, end the reading in the same way, without the member `endedBy`. Otherwise, if the level's `fromPeriod` is null, or N is at least `fromPeriod`, the level is the answer (`code`, `source`). Otherwise descend into `belowFromPeriod` and repeat. If you run out of levels, the answer is `ASK` (`DEFAULT`). The right's own level may start at any period from 1 on: the periods from its own `fromPeriod` on keep the right's own instruction, whatever the levels above it hold, and a level behind one that covers the period is never looked at. Which level ends the reading is said by one function, `InstructionWalk.EndsAt`, which both sides ask. Example: right `PAY_AUTO` from 5, family `DO_NOT_RENEW` from 3: periods 1-4 `ASK` (the family ends the reading; `endedBy` is `FAMILY`), 5 and later `PAY_AUTO` (right). `serviceStartDate` belongs to the level that covers the period: it is on every level of the chain, and a reader uses the one on the level it stopped at, never the top's for a nested level.

**What a person is told (1.13.0).** For a period whose reading ended at a parent or family level with a `fromPeriod` above 1, the period's open Tasks (due, grace, instruction) and the screens show exactly this sentence: "An instruction from a related record was not applied to this period, because the years may be counted differently there. If nobody has decided yet, please decide for this period." Not under Monitor only, and not on the closed "do not pay" record.

**An unknown instruction value (1.7.0).** A level that holds an option value the BFF does not know gives `UNKNOWN`, on every level of the chain, with that level's own `source`, `fromPeriod` and `serviceStartDate`. It holds an instruction like any other: it covers its periods, it never falls through to the next level up for them, and the periods before its `fromPeriod` do resolve there. A parent or family level with a `fromPeriod` above 1 ends the reading whatever its value (1.13.0, above). It **decides nothing**: a person decides, as with `ASK`, in W5 (§3.6) and in the engine. It is not `ASK`, so a reader can tell the two apart. A level that holds no instruction is passed over as before, and when no level holds one the answer is still `ASK` (`DEFAULT`). The BFF logs one warning for the document (the right's id, the code, the levels' sources) and one for W5's standing entry; for a period the reading ended for, W5's warning names that level instead.

**Provider scope (1.5.0; IP task 064h, pulled forward from 064c; rules task 405).** Resolved by the BFF from `sprk_renewalscope` (global choice `sprk_iprenewalscope`: Engine-managed 659490000, Monitor only 659490001, Off 659490002) by ONE helper, `IpFactCodes.ResolveRenewalScope`, which W3 (§3.3) and W5 (§3.6) also use, so the document, the writes and the standing path never disagree.

| Fact | Type | Source | Basis |
|---|---|---|---|
| `renewalScope.code` | code: `ENGINE_MANAGED` · `MONITOR_ONLY` · `OFF` · `UNKNOWN` (1.8.0) | the right's own value, else its family's, else `ENGINE_MANAGED`. **`UNKNOWN`: the level that decides holds an option value the BFF does not know**; it never falls through to the family, and an unknown family value under a right with its own value is not reported. `OFF` always means that somebody chose Off. The shared cases (`tests/fixtures/ip-renewal-scope`) state it | §9.3; rules engine §14.1, FR-22, FR-26 |
| `renewalScope.source` | code: `RIGHT` · `FAMILY` · `DEFAULT` | which level supplied the value (for an unknown value, the level that held it). Unlike `renewalInstruction`, the procedural parent is not a level: a parent's scope never reaches a child | |

What the engine does with it is the engine's (rules engine R6): `OFF` plans nothing; `UNKNOWN` plans nothing and gives a review item, so a person is told (1.8.0); `MONITOR_ONLY` writes the row and the due and grace Tasks but no instruction Task and ignores the standing decision; a missing `renewalScope` plans nothing. An explicit `RIGHT` or `FAMILY` value beats the engine's own settings, and `DEFAULT` defers to them (FR-26). The BFF backs `OFF` and `UNKNOWN` up at W3 (§3.3). A scope change leaves existing open Tasks until the engine recalculates.

**Whether priority is claimed (1.14.0).**

| Fact | Type | Source | Basis |
|---|---|---|---|
| `priorityClaim.code` | code or null: `CLAIMED` · `NONE` | `sprk_priorityclaim` of the right that answers, and its claimed priority links (below). The object `priorityClaim` is in every document; only `code` can be null | A claim to an earlier filing date: priority, or the benefit of a US provisional |

*Which right answers.* One right, by the route of the filing type:

| The document's right | Answers |
|---|---|
| On `PCT_NATIONAL_PHASE` or `REGIONAL_PCT_PHASE` | its direct parent, when that is a PCT application (`WO-PAT-PCT`) |
| On `VALIDATION` or `UNITARY` | its direct parent, when that is a European patent; when that patent is itself on `REGIONAL_PCT_PHASE`, the direct parent of the patent, when that is a PCT application |
| On any other route | the right itself |

When there is no such parent, when it is of another type, or when a right on the way was not read for this reader, `code` is null and is not named in `unavailableFacts`. No other right answers in its place: not the document's right, and not the European patent.

*What it answers.* A **claimed priority link** is a link **from** the right that answers, with `sprk_claimed` true and the link type `PRIORITY` or `US_PROVISIONAL_BENEFIT`. No other link type counts (`CONTINUATION`, `CONTINUATION_IN_PART` and `DIVISIONAL` do not), and a link into the right does not. A link to a right outside the portfolio counts.

| Stated on that right | A claimed priority link | `code` | Named in `unavailableFacts` |
|---|---|---|---|
| Priority claimed | yes or no | `CLAIMED` | no |
| No priority claimed | no | `NONE`, also while the links are not all written | no |
| No priority claimed | yes | null | no |
| nothing | yes | `CLAIMED` | no |
| nothing | no | null | only while the links **of that right** are not all written, by its own wizard run (§1.14a) |
| an option value the BFF does not know | yes or no | null | yes |

Null means "not known". A missing link is never `NONE`. Read as a person, the answer uses only rights and links that person may read. The links of a right two steps up are read for this fact only: `links`, `dates.earliestPriority`, the renewal facts and every other part of the document do not change with them.

**The right's own renewal state (1.3.0; rules engine G-2).** Derived on read from the right's `sprk_iprenewal` rows; null when the right has no renewal row that counts; absent when its history cannot be read (1.7.0).

**Which rows count (1.7.0; replaces the 1.4.0 text).** The rows judged are those whose stored right this is, and those at a computed right-level id of it (`IpRenewalRowId.RowIdOf` of right, design item and period). One judgement serves the read model, W3 and, for its one row, W5 (`IpRenewalHistory`):

| Row | Stored columns | Treated as |
|---|---|---|
| Ours | `createdby` is this application, `createdonbehalfby` empty, the id is the computed one of the stored right, design item and period, and `sprk_outcome` is empty or one of its seven option values | **Counts**, at its stored period |
| A person's | `createdby` is a person, whoever `createdonbehalfby` names | Ignored, at a computed id or not. One that names an application, or a user that is not found or cannot be read, in `createdonbehalfby` is also reported in the log (ids only) |
| An application's, on behalf of someone | `createdby` is any application, `createdonbehalfby` filled | **Unreadable** |
| Another application's | `createdby` is an application that is not this one | **Unreadable** |
| Ours, but the id is not the computed one | its right, design item or period does not match its id | **Unreadable** |
| Ours, at the computed id, but its outcome is not known | `sprk_outcome` holds a value that is none of its seven option values (paid, paid by another channel, not payable, abandoned, cancelled, on hold, not paid) | **Unreadable** |
| No creator to be found | `createdby` names a user that does not exist | **Unreadable** |

One unreadable row makes the whole right's history unreadable, every design item's included. A readable history is then split by design item: `renewal` and `parent.lastPaid*` are the right as a whole, and a design item's row changes neither. Imported rows are another application's until their own rule is agreed. A person or an application is told apart by `systemuser.applicationid`; when a creator's, or this application's own identity, cannot be read, the read fails and is retried: it is not an unreadable history. A completed read that finds no such user is not a failed read.

**When the history cannot be read (1.7.0).** `renewal` is **left out, never null**, and `unavailableFacts` (§1.14a) names it. For the parent, `parent.lastPaidPeriod` and `parent.lastPaidOn` are left out and named, and the rest of `parent` stays. `renewal: null` keeps its one meaning: no row counts (1.9.0: and the right has no reinstatement). A consumer plans nothing from an absent `renewal`. In a caller-scoped read, the renewal facts follow the caller's rights on the renewal rows: those that are not available are left out and named in the same way.

| Fact | Type | Source | Basis |
|---|---|---|---|
| `renewal.lastRecordedPeriod` | int or null | the highest last period covered (period + `sprk_periodscovered` − 1) over the rows with a terminal outcome (paid, paid by another channel, abandoned, not paid) | §2.4 "recorded"; W3 writes `lastRecordedPeriod + 1` |
| `renewal.lastPaidPeriod`, `renewal.lastPaidOn` | int or null, date or null | the highest last period covered by a row with outcome paid or paid by another channel, and its paid date | mirror of `parent.lastPaid*` |
| `renewal.openPeriodNumber` | int or null | the one open (not yet recorded) period, if any (§3.3 invariant). 1.9.0: a row of the period that lapsed before the right was reinstated is not open (below) | W3 refusal `ip.renewal.openPeriodExists` |
| `renewal.lastNotPayablePeriod` (1.10.0) | int, left out when there is none | the highest last period covered by a counted row, of the series that renews the right as a whole, whose outcome is Not payable | The next period after it is planned; `lastRecordedPeriod` and `lastPaidPeriod` keep their meaning |
| `renewal.reinstatement` (1.9.0) | object, left out when the right was never reinstated | the right's latest trusted reinstatement: the latest `reinstatedOn`; of two with the same date, the record created last | The lasting fact of a reinstatement, from its Decision Record |
| `renewal.reinstatement.recordId` | GUID | the Decision Record | |
| `renewal.reinstatement.reinstatedOn` | date | the office's date | |
| `renewal.reinstatement.lapsedPeriod` | int or null | what THIS reinstatement recorded: the last period that had lapsed; null: none was found. It says nothing about earlier reinstatements | |
| `renewal.reinstatement.lapsedPeriodOpen` | bool or null | whether that period's row was open at the reinstatement; null with `lapsedPeriod` null | |
| `renewal.reinstatement.hasDesignItemRows` | bool | whether the right had renewal rows of a design item at the reinstatement | |
| `renewal.reinstatement.skippedThroughPeriod` | int or null | what every consumer uses: the highest `lapsedPeriod` of ALL the right's trusted reinstatements; null: none states a period | A period that one reinstatement skipped stays skipped after the next |

**The last Not payable period (1.10.0).** It is counted by the same judge and through the same last period covered as the other renewal facts; a design item's row changes nothing in it, and a row at or below `skippedThroughPeriod` counts. It follows the rows: when the outcome of such a row changes, the value falls, or the fact is left out. A Not payable period of a parent does not count for a child. A statement that a period was closed by mistake (§2.4) changes no renewal fact; the true outcome does, when it is written.

**After a reinstatement (1.9.0).** An open row without a design item whose last period covered (period + `sprk_periodscovered` − 1) is at or below `skippedThroughPeriod` does not count as open: `openPeriodNumber` and W3's one-open-period check pass over it. A row above it, and every row of a design item, counts as before; with `skippedThroughPeriod` null nothing is passed over. `lastRecordedPeriod`, `lastPaidPeriod` and `lastPaidOn` are what they were, and no row is changed. So `openPeriodNumber: null` beside a `reinstatement` can stand beside a stored open row; a consumer that counts the rows itself applies the same rule. A right with a reinstatement has a `renewal` object even when no row counts (its other members are then null).

**`lapsedPeriod` and `skippedThroughPeriod`.** `lapsedPeriod` is what the latest reinstatement recorded; `skippedThroughPeriod` is the limit that counts. A reinstatement that found no lapsed period adds nothing to the limit and takes nothing away, and neither does an older record that is not trusted (it is logged and does not stand in the way of the latest). A record that is not trusted is older than the latest trusted one only when its `reinstatedOn` is earlier or the same AND it was created earlier; otherwise the reinstatement cannot be used, as below. Example: period 5 lapsed and has no outcome, 6 is paid, the first reinstatement recorded 5 and the second found none: `lapsedPeriod` is null, `skippedThroughPeriod` 5, `openPeriodNumber` null, and period 7 can be written.

**Which row gives `lapsedPeriod`.** A row whose pipeline is Lapsed, an abandoned row and a not paid row count for `lapsedPeriod` only while neither their own period nor a later one is paid; a Lapsed row also when it has no outcome. An open row with another pipeline counts when it is due before `reinstatedOn`.

**When the reinstatement cannot be used (1.9.0).** The latest record is not one to be trusted (a record whose action code was changed included): `renewal.reinstatement` is left out and `unavailableFacts` names `renewal.reinstatement`; the rest of `renewal` stays, nothing is passed over, and an older reinstatement is never given in its place. The consumer plans no renewal from it and gives a person a review item: W3 refuses every period of such a right. **When it cannot be read or checked now**, the right's or its parent's, there is no document: the read fails, as it does when the renewal rows or their creators cannot be read. It is never named in `unavailableFacts`. The engine's job tries again, before its evaluation and before a renewal write alike; the HTTP route answers with an error.

**Procedural ancestors (1.3.0; rules engine G-3).** `parentChain`: array from the immediate procedural parent up to the root, each `{ rightId, filingTypeCode, officeSt3Code, filingDate }`. Data only: which ancestor anchors a term or a deadline (e.g. the earliest US non-provisional of a continuation chain) is a rule, computed by the engine.

**Clarifications agreed 2026-12-08 (no version change; rules engine Q-400-1 and MG-16).** A `linkDate` anchor for a priority or benefit claim (`PRIORITY`, `US_PROVISIONAL_BENEFIT`) reads OUTGOING links with `claimed: true` only; for every other link type `claimed` carries no meaning and the anchor filters on direction and `linkTypeCode`. "Has no procedural parent" is `parentChain` empty (and `parent` null). A right that is the priority basis of another carries no special filing type: it has an INCOMING `PRIORITY` or benefit link with `claimed: true`, and the family's first filing is `family.firstFilingRightId`. `filingType.routeCode`, `filingKindCode` and `subtypeCode` are Spaarke reference codes a firm cannot change (FR-04), so rules may test them.

**Filing date on divisionals and continuations (clarification 2026-12-08, no version change; rules engine question).** `dates.filing` is always the right's **own** filing date, the day it was actually filed at its office, except on the two PCT routes (1.11.0, next paragraph) and on `VALIDATION` and `UNITARY` (1.12.0, the paragraph after it). It is never a deemed or accorded date. The contract has no deemed-filing-date fact. The date a divisional, continuation or CIP is treated as filed on is derived: a rule reads `parent.dates.filing`, or the `filingDate` of the right ancestor in `parentChain` for a chain (a divisional of a divisional, EPC Art. 76, takes the root's date). Which ancestor applies is a rule. For a CIP the derived date applies only to the subject matter the parent disclosed, and that too is rule logic. Legacy data that kept both values (Helios "Filing Date" possibly deemed, "Local Filing Date" own): an import writes the **own** date to `sprk_filingdate`. A migrated rule that read the legacy deemed date on a right that can have a parent anchors on the parent chain, not on `dates.filing`.

**Filing date of a right that came through the PCT (1.11.0; owner, 2026-12-26).** A right on `PCT_NATIONAL_PHASE` or `REGIONAL_PCT_PHASE` has the international filing date as its filing date. The day it entered the phase is `dates.nationalPhaseEntry`, never `dates.filing`. When the date and the recorded PCT application disagree, or the date is not before the entry (unless the recorded PCT application has that day), `dates.filing` is null and `dates.filingBasis` is left out: a rule that needs the date has no date, never a wrong one, and the engine shows it as a missing fact in its application run, so it does not look like "no deadline". The same holds for the application when the right names a parent that was not found: that is not "none recorded". A US bypass continuation, a divisional and a continuation keep their own filing date.

**Filing date of a validation and of a unitary patent (1.12.0; owner, 2026-12-27).** A right on `VALIDATION` (`XX-PAT-VAL`) or `UNITARY` (`EP-PAT-UP`) has the filing date of its European patent: its procedural parent with the filing type `EP-PAT-APP`, `EP-PAT-EPCT` or `EP-PAT-DIV`. When the date and the filing date of the recorded European patent disagree, `dates.filing` is null and `dates.filingBasis` is left out, for the reason given for the PCT routes; the same holds for the application when the right names a parent that was not found. There is no comparison with an entry date. On a Euro-PCT parent the date is the international filing date; on a European divisional it is the date recorded on the divisional. The comparison is of the two records as they are stored: whether the European patent's own date agrees with its PCT application is judged in the European patent's entry, so `parent.dates.filing` can be null while `dates.filing` of the part is given.

**The same value everywhere (1.11.0, 1.12.0).** When `dates.filing` of a right is null by one of these two rules, so are `parent.dates.filing` in its children's documents, its entry's `filingDate` in every `parentChain`, and the `date` of a link to it, with the `dates.earliestPriority` made from that link. One function gives them all, for each right with what this reader can read: a person who reads a validation and its Euro-PCT parent, but not the PCT application, gets the parent's date from the parent's own row. A rule that finds a missing date in the chain treats the date as not known and plans nothing from it.

**Facts read as a person (1.11.0; route and preview; 1.12.0: the same for a validation and a unitary patent, with `PARENT_RECORDED` and the European patent in the place of `PCT_RECORDED` and the PCT application, and no entry date to check against).** As a person, `dates.filingBasis` is given only as `PCT_RECORDED`, and only when that person can read the PCT application and the dates are equal. In every other case it is left out, also when the date was entered and no PCT application is recorded. `dates.filing` then comes from the right's own row, checked only against its own entry date. So a preview may show a date without a basis where the engine's own run, read as the application, has `ENTERED`, or has no date because the two records disagree. No diagnostic or `unavailableFacts` entry says so. The engine writes a plan that depends on such a date only from the application's read, or from a person's read that has `PCT_RECORDED` or `PARENT_RECORDED`. A person who can read both records, when they disagree, gets `dates.filing` null, as the application does, and a diagnostic may name the disagreement.

**A read that faults (1.11.0; 1.12.0: the same for a European patent).** When the read of a PCT application this reader may read fails, the whole read fails and is tried again, for a person and for the application. The date is never null alone for that reason, and never "not readable". A PCT application a person has no Read on, and one whose row is not found, are "not readable" for that person and never a fault.

**What a stored run shows (1.11.0; 1.12.0: the same for a European patent).** A run is read as the application. Wherever a person sees facts, reasons or missing-fact names of a stored run, a preview comparison or a change set, the basis and a disagreement appear only when that person can read the PCT application; otherwise the neutral "a date is missing".

**Which priority date rules read (1.3.0; rules engine G-6).** Rules read the right's own `dates.earliestPriority` (from its claimed priority and benefit links). `family.earliestPriorityDate` is a summary for lists: the BFF keeps it equal to the earliest `dates.earliestPriority` over the family's **ordinary rights only** (null when none of them has one), and no rule reads it. Nothing in the BFF writes it yet; whoever builds that writer shows it to uac-r2 first. (Clarified 2026-12-31; no version change, no payload changes.)

### 1.13 Example (structure only)

```json
{
  "contractVersion": "1.15.0",
  "asOf": "2027-03-01T09:00:00Z",
  "referenceRelease": "ip-ref-2027.1",
  "rightId": "5b1c2d3e-0000-4000-8000-000000000101",
  "ipType": "PATENT",
  "filingType": { "id": "…", "code": "US-PAT-NS", "routeCode": "PCT_NATIONAL_PHASE", "filingKindCode": "ORIGINAL", "subtypeCode": "UTILITY" },
  "office": { "id": "…", "st3Code": "US", "kind": "NATIONAL", "treaties": ["PCT", "PARIS"], "oneClassPerApplication": false, "maxClassesPerApplication": null, "oneDesignPerApplication": false },
  "status": { "lifecycle": "PENDING", "stageCode": "FILED", "closedReasonCode": null, "closedReasonContinued": null, "st27State": "ACTIVE" },
  "dates": { "filing": "2025-11-28", "filingBasis": "PCT_RECORDED", "earliestPriority": "2025-05-30", "publication": null, "grant": null, "allowance": null, "nationalPhaseEntry": "2026-11-30", "registration": null, "designation": null, "expiry": null, "nextRenewal": null },
  "entitySize": "SMALL", "markForm": null, "kindOfMark": null, "language": "en", "claimsCount": 20,
  "classes": [], "designItems": [],
  "parent": { "rightId": "…", "filingTypeCode": "WO-PAT-PCT", "routeCode": "PCT_INTL", "officeSt3Code": "WO", "lifecycle": "PENDING", "stageCode": "PUBLISHED",
              "dates": { "filing": "2025-11-28", "earliestPriority": "2025-05-30", "publication": "2026-06-04", "grant": null, "registration": null } },
  "designations": [],
  "links": [ { "linkId": "…", "direction": "OUTGOING", "linkTypeCode": "PRIORITY",
               "flags": { "affectsTerm": false, "affectsFilingDeadline": true, "inheritsDatesFromParent": false, "renewalHandledAtParent": false },
               "otherRightId": "…", "otherFilingTypeCode": "US-PAT-PROV", "outside": null, "date": "2025-05-30", "claimed": true } ],
  "parties": { "currentOwnership": [ { "ownershipId": "…", "role": "APPLICANT", "partyKind": "ORGANIZATION", "partyId": "…", "share": 100, "fromDate": "2025-05-30", "recordedAtOfficeDate": null, "inherited": true } ],
               "annuityProviderId": null },
  "family": { "id": "…", "firstFilingRightId": "…", "earliestPriorityDate": "2025-05-30", "clientId": "…" },
  "numbers": { "applicationNormalised": "18123456", "publicationNormalised": null, "registrationNormalised": null, "internationalNormalised": "PCTUS2025012345",
               "identityNumber": "18123456", "identityDiscriminator": "BASE" },
  "planning": { "approvedByKind": "USER", "approvedById": "…", "approvedOn": "2026-11-02", "filingBatchId": "…", "targetFilingDate": "2026-11-30" },
  "renewalInstruction": { "code": "PAY_AUTO", "source": "RIGHT", "fromPeriod": 5, "serviceStartDate": null,
                          "belowFromPeriod": { "code": "DO_NOT_RENEW", "source": "FAMILY", "fromPeriod": 3, "serviceStartDate": null, "belowFromPeriod": null },
                          "endedBy": "FAMILY" },
  "renewalScope": { "code": "ENGINE_MANAGED", "source": "DEFAULT" },
  "priorityClaim": { "code": "CLAIMED" }
}
```

### 1.14a Links pending (clarification 2026-12-13, task 061; no version change) and unavailable facts (1.7.0)

A right created by a family-wizard run (task 037b) has its links written by the run's completion job, after the right exists. While that job has not finished, a missing link is **unknown**, not "no claim". The producer says so in two additive, optional top-level members (a tolerant reader ignores them; MINOR-compatible, so the version stays `1.4.0`):

| Member | Type | Meaning |
|---|---|---|
| `linksPending` | bool, always present | `true` when the right's `planning.filingBatchId` is a wizard run id whose run row (`sprk_ipwizardrun`) is not Completed (Started, Completing or Failed). `false` when the run is Completed, when no run row exists, and for a right made outside a wizard. |
| `unavailableFacts` | string[], present only when at least one fact is unavailable (1.7.0: also when `linksPending` is `false`) | The fact paths that are unavailable, in this order: `links` and `dates.earliestPriority` until the links are written; `renewal` when the right's renewal history cannot be read; `dates.nextRenewal` in a caller-scoped read, whenever the right's own `renewal` is named or the date itself is not available to the caller, whether or not there is a date; `renewal.reinstatement` when its latest reinstatement record is not one to be used (1.9.0); `parent.lastPaidPeriod` and `parent.lastPaidOn` when the parent's cannot (§1.12); `priorityClaim` when `priorityClaim.code` is null for one of the two reasons in §1.12 (1.14.0). While links are pending, `links` is `[]` and `dates.earliestPriority` is `null`; the engine must not read either as "no claim". `dates.nextRenewal` is then `null`, which is not "no date". That `null` and its entry occur in a caller-scoped read only; the document of a background read is unchanged. The other renewal facts are absent from the document. Both reasons can hold at once |

**Hidden looks like absent (uac-r2 ruling 2a, 2026-12-13).** In a caller-scoped read (the HTTP route, a user batch) every related right the document would show (an ancestor on `parentChain` and `parent`, a child or designation, the other end of a `links` entry) is held to the caller's own Read on that right, in the right's own family or another. A right the caller cannot read, and every link that names it, are **absent**: the same document the caller would get if the row did not exist. For a related right there is no flag, count, note, diagnostic or `unavailableFacts` entry that appears only because something was hidden; `unavailableFacts` carries the links-pending reason and (1.7.0) an unreadable renewal history of the right itself or of a parent the document shows, (1.9.0) a reinstatement record of the right itself that is not one to be used, the renewal facts, which follow the caller's rights on the renewal rows, and (1.14.0) `priorityClaim`, for a right the caller can read, and nothing else, and `linksPending` is a constant member. Derived values (`dates.earliestPriority`, `parentChain.earliestFilingDate`, `renewalInstruction.source`, `priorityClaim.code`) are computed from what the caller can see, so they can differ from the background document. The background read (the engine's only read; `FactCaller.ForBackgroundRun`) sees everything. A consumer must not present a caller-scoped derived date as the authoritative deadline.

**The one exception (uac-r2, 2026-12-13).** `family.firstFilingRightId` is a stored column of the family row, which the caller can read; it may name a right the caller cannot read. It is the only place a caller-scoped document can carry the id of a hidden right. Revisit when something writes the column with a value derived from hidden rights.

The rules engine's task 406 maps `linksPending` to `rules.facts.links_pending` (it does not read the member today). The producer's rule is in `IpFactReadModel` and `IpFactSource.LinksPendingAsync`; its tests are `IpFactReadModelTests.LinksPending_*` and `IpFactSourceLinksPendingTests`.

### 1.14 Read rules

- **Planned rights** are readable. Their required facts may be null (FR-08), and the engine decides whether it evaluates them. Their filing-plan facts (`planning.*`, 1.1.0) say who approved filing, when, in which batch, and the target date. A Planned right that is not filed closes with `NOT_FILED`.
- **Closed rights** are readable. Rules engine §14.1 says closed records are never evaluated; that filter is the engine's.
- **Access**: the read runs under the BFF's normal authorization. What identity the engine reads as is OQ-2.
- **Batch reads** for the docket build and impact preview (rules engine §8.4, §13.4) use the same document shape for many rights. The batch operation itself is part of OQ-1.

---

## 2. Creating-Action raise

### 2.1 When the BFF raises it

| Trigger | Raised? |
|---|---|
| A right is **created** through the BFF write path (direct create, Console create wizard, family wizard commit, `CreateFamilyMembers`), in any lifecycle including Planned | **Yes**, `trigger = CREATED` |
| A committed move from a **not-active lifecycle (Planned, Closed or none) into an active one** (Pending or In force): Planned → Pending (filing facts confirmed, design §8 "Planned before filed"), a first stage on a right with none, or a Closed right reopened. A move between active stages and a close are not | **Yes**, `trigger = CONFIRMED`. The BFF writes at most one creating Action per right, whatever its Action type code: a later CONFIRMED (a reopen, a second move out of Planned) finds the existing Action and hands that same id to the engine again (idempotent there). An existing Action of another code (the filing type was changed after it was written) is neither raised again nor followed by a second one |
| A committed **filing type change** of a right in an active lifecycle that has no creating Action, to a type with another creating Action type code (not `NONE`) | **Yes**, `trigger = CONFIRMED`, once. A right that has the Action of its earlier filing type keeps that Action as it is and raises nothing |
| Any other update (other fields, a filing type change not named above, stage changes, links, parties) | No. Later facts reach the engine as Actions from intake, as completion Actions or by re-evaluation; those are not this raise |
| A right written by a **bulk import** (onboarding project, `source = migration`) | **No.** Import does not trigger (rules engine §8.4 step 1). How the BFF recognises an import write: OQ-7 |

The raise happens **after the right's change set commits**, never inside it, so the right exists whatever happens to the raise.

### 2.2 Payload — `IpRightCreatingAction`

| Field | Type | Meaning |
|---|---|---|
| `contractVersion` | string | `1.15.0` (the contract version; the payload is otherwise unchanged) |
| `actionTypeCode` | code | The engine catalog's Action type code for this trigger. Who supplies it, and whether it varies by filing type or purpose: **OQ-4** |
| `trigger` | code: `CREATED` · `CONFIRMED` | §2.1 |
| `rightId` | guid | The new or confirmed right |
| `familyId` | guid | Its family |
| `filingTypeCode` | code | e.g. `XX-PAT-NP` |
| `purpose` | code | The creating flow's purpose key: the Field Mapping purpose (`pct-national-entry`, `divisional`, `madrid-designation`, `ep-validation`, …, shared with D-DK-23) when a wizard or `CreateFamilyMembers` created the right; `direct` for a direct create; `confirm` for `CONFIRMED` |
| `parentRightId` | guid or null | The procedural parent, when there is one |
| `baseDate` | date or null | `dates.filing` when known; for a filing type whose creating Action is `ASSET.NATIONAL_PHASE_ENTRY.RECORDED`, `dates.nationalPhaseEntry` (wording corrected with 1.11.0, no change of behaviour); otherwise null (a Planned right) |
| `decisionRecordId` | guid or null | The Decision Record entry of the family-wizard commit or `CreateFamilyMembers`, when one exists |
| `occurredAt` | UTC timestamp | Commit time |
| `idempotencyKey` | string | `{rightId}:{trigger}:{actionTypeCode}`. A repeated raise for the same right, trigger and code is a no-op at the engine (rules engine §8.2 per-intent key includes the source Action) |

Facts are **not** copied into the raise. The engine reads them through §1, so the raise carries identifiers and codes only (ADR-015, ADR-004).

### 2.3 No-engine behaviour (FR-23)

- When no engine is registered (the R1 default until the rules engine is live), the seam's default implementation **does nothing**. Nothing is raised externally, nothing is queued, no error is returned and no warning is logged per create. One startup log line says "rules engine seam: none".
- The right is created normally, and no tasks appear.
- When an engine is registered but the raise fails, the create **still succeeds**. The failure is logged with identifiers and an outcome code only. Whether the BFF retries, and with what delivery guarantee, is OQ-1.

### 2.4 Renewal-completion raise (1.2.0; owner 2026-12-08, settles OQ-5)

The next renewal period starts only from the previous period's completion Action (§3.4). A standing instruction of `PAY_AUTO` creates no instruction task, so without this raise the series would stop after one period.

| Trigger | Raised |
|---|---|
| A `sprk_iprenewal` row gets outcome **Paid** (by a user or by the standing instruction), or a **user** closes it as **Paid by another channel** (1.10.0: the raises of a person's close, below) | `outcomeKind = COMPLETED`; the engine records that period's completion Action (e.g. `PAT.ANNUITY.PAID`, `TM.RENEWAL.FILED`) |
| **W3 creates** the row with outcome **Paid by another channel** (the service-start rule, `paidOtherChannel`), or a re-send finds it so | No raise. The engine reads the row after W3 and records the completion Action itself, dated by the row's `sprk_duedate`. A `COMPLETED` raise for such a row is accepted and gives the same Action, never a second one |
| W3 is sent `paidOtherChannel` for a period whose row already exists with another outcome or none | No raise, and the engine records nothing. W3 leaves the outcome as it is; an open period is completed by its own outcome |
| The row gets outcome **Abandoned**, or the resolved instruction is `DO_NOT_RENEW` | `outcomeKind = LAPSE_INSTRUCTED`; the engine records the lapse-instructed Action, which starts its lapse or restoration watch |
| The right is **Closed** with closed reason `LAPSED` and the period's row is **Abandoned** (the lapse sweep, 064f; raised after that change commits) | `outcomeKind = LAPSED`; the same Action as `LAPSE_INSTRUCTED`, never a second one. The engine also closes every open renewal Task of the right |
| A **user** closes the period as **Not payable** (1.10.0) | `outcomeKind = NOT_PAYABLE`; the engine records its own Action, dated by the period's due date, closes that period's open engine Tasks only, as not applicable, and starts the next period once |
| A **user** states that a period closed in one of these two ways was closed by mistake (1.10.0) | `outcomeKind = CLOSED_BY_MISTAKE`. It neither opens the period again nor changes the next one |
| The **true outcome** of such a period is recorded, also when it is the outcome the period already has (1.10.0) | `outcomeKind = CLOSED_BY_MISTAKE_SETTLED`. The same: the period is not opened again and the next one does not change |
| Cancelled, on hold | No raise |
| The row gets outcome **Not paid** (1.15.0: the period's last payable day passed without a payment, and the right lapsed by it) | No raise from the row. The closing of the right is raised on its own, in a later version |
| A **user** changes the decision on a period (§3.6) | No raise, in either direction, also when the outcome becomes Abandoned |
| The row's due-date task is completed with outcome *Completed* | The BFF sets the row's outcome to Paid in the same operation (if not already terminal), which raises `COMPLETED` once |

Payload `IpRenewalCompletion`: `contractVersion`; `renewalId`; `rightId`; `designItemId` (or null); `periodNumber`; `outcomeKind`; `outcomeCode` (the row's outcome); `baseDate` (paid date, the due date for a period paid by another channel, or the decision date for a lapse; the engine takes it from the row, below); `actorKind` (`USER` · `STANDING_INSTRUCTION`); `decisionRecordId` (or null); `occurredAt`; `idempotencyKey` = `{renewalId}:{outcomeKind}`. The engine maps `outcomeKind` + the right's renewal task type to its Action type code, and treats a completion Action it already recorded from the task close for the same period as the same intent (no second Action).

**The raises of a person's close (1.10.0).** Each names the Decision Record it comes from, and its key holds that record's id: `{renewalId}:{outcomeKind}:{decisionRecordId}`.

| `outcomeKind` | `decisionRecordId` | Also in the payload |
|---|---|---|
| `COMPLETED`, `NOT_PAYABLE` | the close's | `contractVersion`, `renewalId`, `rightId`, `designItemId` (or null), `periodNumber`, `outcomeCode` (`PAID_OTHER_CHANNEL` or `NOT_PAYABLE`), `baseDate` (the period's due date), `actorKind` = `USER`, `occurredAt` |
| `CLOSED_BY_MISTAKE` | the statement's | `contractVersion`, `renewalId`, `rightId`, `designItemId` (or null), `periodNumber`, `dueDate`, `lastPayableDate`, `occurredAt` |
| `CLOSED_BY_MISTAKE_SETTLED` | the true outcome's | the same, with `statementId` (the statement it ends) and `outcomeCode` (the outcome recorded) |

Ids, codes and dates only. A repeated request raises again under the same key, and the engine takes a key once. A period's completion Action is held by the right, the Action type and the period, so another key never gives a second Action for a period that has one.

Raised after the change set commits, like §2.1. No-engine behaviour is §2.3. Wherever this document says that the service-start rule raises, the second row of the table applies: the engine records that completion itself.

**The completion Action's base date (clarification 2026-12-22, agreed with the rules engine; no member or version change).** The engine takes it from IP's own row of the period, never from the payload, and never uses the current date:

| Raise | Row outcome | Base date |
|---|---|---|
| `COMPLETED` | Paid | `sprk_paidon` |
| `COMPLETED` | Paid by another channel | the period's due date, as W3 stored it (`sprk_duedate`) |
| `NOT_PAYABLE` (1.10.0) | Not payable | the period's due date (`sprk_duedate`) |
| `LAPSE_INSTRUCTED`, `LAPSED` | Abandoned only | the calendar date of `sprk_decidedon` in the office time zone of the rule's calendar |

A lapse whose row has no `sprk_decidedon`, or a Paid row without `sprk_paidon`, is refused with a stable code and nothing is written. So IP writes `sprk_decidedon` with every Abandoned and `sprk_paidon` with every Paid. `LAPSED` keeps the decision date, not the day the right was closed or the grace end, because both lapse raises end in the same Action. The lapse sweep only takes a period already recorded as Abandoned; it writes neither the outcome nor `sprk_decidedon`. An imported row starts no raise. The engine reads the zone from the row's `sprk_officetimezone`; that column can be empty (W3 writes a period whose zone the engine could not resolve), and the engine then uses the UTC calendar date of `sprk_decidedon`, for this Action only, and reports it (uac-r2's ruling, 2026-12-22). Whether a lapse date has passed is never judged in UTC.

**Provider scope (1.5.0, task 064h).** A right whose resolved `renewalScope` is `OFF`, or `UNKNOWN` (1.8.0), has no period written (W3 refuses it, §3.3), and the standing path decides nothing for it (W5 refuses `ip_renewal.scope_off` or `ip_renewal.scope_unknown`, §3.6), so no §2.4 raise starts from it. `MONITOR_ONLY` still writes and records periods (a user's decision, a payment or the service-start rule can make a row terminal and raise §2.4 as usual); only the standing path stays silent.

**The renewal row's office zone (engine task 405w; no version change).** `sprk_officetimezone` is the office's IANA zone. While nobody has confirmed an office's zone, the engine sends `Etc/GMT+12` (`IpOfficeLocalDate.UnconfirmedOfficeZoneId`, one constant for both sides), where every date ends last. W3 stores a zone on an open row only:

| The engine sends | Undecided row | Decided row, not Abandoned | Abandoned row |
|---|---|---|---|
| no zone | keeps its zone | keeps its zone | keeps its zone |
| a zone | takes it | takes it only when it has none, or `Etc/GMT+12` | keeps its zone |

A row that differs in the zone alone is updated with that column alone, under its row version, and logged with both ids. The right's next renewal date is sent again in the same transaction. A late send can bring `Etc/GMT+12` back to an undecided row; if that row is then abandoned it keeps it, and a lapse is recognised later, never earlier.

**One open period, and its limit.** W3 renews the right's lease just before each transaction. From there to the commit, an update is covered by the row version and a create of the same period by the row id. Two creates of different periods are not: a transaction that hangs for more than two minutes can leave a right with two open periods. The daily check shows such a right (a condition of the renewal switch).

Who reads the column, and what `Etc/GMT+12` means there:

| Reader | Question | `Etc/GMT+12` |
|---|---|---|
| W5, reversing an Abandon | has the lapse date passed? | used |
| the lapse sweep (064f, not built) | has the lapse date passed? | used |
| the lapse Action's date | on which date was it decided? | no zone: the UTC date, reported |
| anything that says how much time is left, or that a payment is in time | what is the office's date? | no zone, and it says so |

People see it as "office time zone not confirmed", never as a place.

**Counting (1.4.0 clarification, task 063, owner 2026-12-17).** A recorded row covers its period through its last period covered (period + `sprk_periodscovered` − 1; a block payment of several periods, W3's `throughPeriodNumber`), so `lastRecordedPeriod` and `lastPaidPeriod` count through it and the next period is the one after the block. Which rows count is §1.12's table (1.7.0): a row a person created is never evidence that a period was recorded, and a history that cannot be read says nothing about any period. The raise itself moves to IP task 064 (W5).

---

## 3. Engine writes (only through the BFF IP write path)

**Rule (ADR-002, FR-23):** every engine write is a call into the BFF write path for the table concerned. The engine never writes IP tables or `sprk_event` directly in Dataverse, never through `Xrm.WebApi`, and never through a separate host that bypasses the BFF's invariants. The operations below are **logical**; their binding (in-process interface or HTTP route) and the caller identity are OQ-1 and OQ-2.

Every engine write carries the **stamps** of rules engine §7.3: `ruleKey`, `ruleVersion`, `release`, `contentHash`, `engineVersion`, `calendarVersion`, `sourceActionId`, `runId`, plus an `idempotencyKey` (rules engine §8.2). A refusal is a ProblemDetails with a stable `errorCode` (ADR-019). The codes in §3.5 are proposed; task 021 fixes the final names.

### 3.1 W1 — Create tasks regarding the right

| | |
|---|---|
| Operation | `CreateEvent` (Task) through the BFF events capability (`IEventsCapability`, rules engine §8.1). This contract adds only the IP regarding target |
| Payload (IP part) | `regarding.kind = IP_RIGHT` (or `IP_FAMILY`), `regarding.id` (guid); `taskTypeCode`; `baseDate`, `dueDate`, `finalDueDate` (dates); block id, member key, closure group (rules engine §6.2); stamps |
| BFF does | Sets the typed regarding lookup for the right and the 5 resolver fields (ADR-024, FR-17), and **stamps the family** (`sprk_regardingipfamily`, FR-16). The engine never sets the family stamp |
| Refuses | A regarding right that does not exist, or that the caller cannot write to |

### 3.2 W2 — Confirm-gated stage change

| | |
|---|---|
| Operation | `ApplyIpStageChange` *(logical name)*: the `FieldDerivation` outcome for a right's status (§11.1 change 4) |
| Payload | `rightId`; `stageCode` (target); `closedReasonCode` (required when the target stage is in the Closed lifecycle); `effectiveDate` (date); `gate` (`AUTO` · `CONFIRM`); `decisionRecordId` (required when `gate = CONFIRM`, or for a non-routine close); stamps |
| Default gate | **Confirm** (rules engine §14.1, D-DK-08). The executor runs the Confirm gate; the BFF checks that the confirmation exists |
| BFF does | Validates that the stage is valid for the right's IP type, derives the lifecycle (never written by the engine, FR-14), requires the closed reason on close, and requires a Decision Record entry for a non-routine close (abandon, withdraw, surrender) |
| Manual values win | A stage a person set more recently than the engine's `sourceAction` is not overwritten without Confirm (rules engine D-DK-12, §14.1) |
| Typical use | `IN_GRACE_PERIOD` when a renewal due date passes unpaid (from the system `TaskMissed` Action); `GRANTED` / `REGISTERED` from a confirmed office Action; `CLOSED` + `LAPSED` after the office confirms a lapse |

### 3.3 W3 — `CycleSchedule` renewal output (next period only)

**Only the next renewal period exists as a row** (D-IP-04, FR-21, rules engine §8.8 / D-DK-27 revised). Later periods are **projected**: computed on read by the engine, with no row and no task.

| | |
|---|---|
| Operation | `WriteIpRenewalPeriod` *(logical name)*: `IpRenewalPeriodWriter.WriteAsync` (task 063), an **in-process seam, no public endpoint** (owner OQ-2, 2026-12-08). Its one caller is the engine's `RaiseRenewalHandler.ApplyAsync` (rules task 405a), pinned by `IpRenewalPeriodWriterCallerGuardTests`. The write takes the period and the **row state its caller read** (`ReadRowStateAsync`, read for that delivery): W3 writes only while the period's row is still in that state, else `ip_renewal.changed`. `WouldCreateAsync` answers, read only, whether the write would create the row; a yes promises no owner. App-only, no user identity; it takes no principal |
| Payload | Built only from the engine's `RaiseRenewalIntent` and run (`IpRenewalPeriod.FromIntent`; uac-r2 ruling 2b): `rightId`; `designItemId` (guid or null; null until rules task 405 resolves the intent's design item); `periodNumber` (int: annuity year or renewal term number, **as the office counts it**: the patent year for EP, unitary, GB, DE, FR, JP and KR, the anniversary for CA and AU; the rule states its count, which does not change between versions of the rule, and imported rows are converted to it or refused); `throughPeriodNumber` (int or null: the last period a block payment covers; stored as `sprk_periodscovered` = through − period + 1, else 1); `periodKind` (code: `ANNUITY` · `RENEWAL_TERM` · `MAINTENANCE`; used in the row's name only); `basisDate` (date) + `basisDateKind` (code: `FILING` · `GRANT` · `REGISTRATION` · `IR_DATE` · `EXPIRY`); `dueDate`, `graceEndDate`, `instructionDeadline` (dates); `rightNextRenewalDate` (date, = the due date); `paidOtherChannel` (bool or null: the period is written recorded at once, outcome Paid by another channel, 1.2.0); stamps (rule key and version; release and run id are logged); the idempotency key is the engine's intent id. **No `tasks` and no `classIds`** (1.4.0 clarification, owner 2026-12-17): the renewal's Tasks are the engine's own CreateTask intents (W1), and the classes are read from the right |
| BFF does, in one operation | Writes the `sprk_iprenewal` row (design §9.2 "what" and "when" groups) and `sprk_ipright.sprk_nextrenewaldate` in one transaction (WP-4). The family stamp and the owner (the IP owner rule, secure-if-any) are set at create. **No `sprk_event` task**: the engine writes them |
| Result kinds | `Written` (a new row); `Updated` (the open period's engine-only fields, or a re-asserted next renewal date); `AlreadyWritten` (a re-send with the same values); `Refused(code)` (final; Warning), for example `ip_renewal_period_not_open`, `ip_renewal.period_recorded`, `ip_renewal.id_foreign`, `ip_renewal.right_unavailable`, `ip_renewal.payload_invalid`, `ip_renewal.scope_off` (1.5.0), `ip_renewal.right_closed` (1.5.0), `ip_renewal.history_unreadable` (1.7.0), `ip_renewal.scope_unknown` (1.8.0), `ip_renewal.reinstatement_not_trusted` (1.9.0), `ip_renewal.row_state_mismatch` (the state handed in is another period's row); `Unavailable(code)` (retryable; Warning): `ip_renewal.busy`, `ip_renewal.unavailable`, `ip_renewal.family_unknown` (the right's family is not known, see Scope), `ip_renewal.reinstatement_unavailable` (1.9.0), `ip_renewal.lease_lost` (the right's lease was gone just before a transaction, which was not sent), `ip_renewal.standing_pending` (the standing decision is not recorded yet, or an earlier one was taken back and the open row still has to take the values sent, 1.13.0; when W5 refuses and an abandoned row whose look-up ends stays as it is, that refusal is W3's answer, whatever W3 itself wrote or found), `ip_renewal.changed` (the row is not in the state the caller read, and the next delivery reads and judges it again; W3 can't tell whether its own create landed, so a create whose answer was lost may be stored). Logs carry ids and codes only |
| Invariant | At most **one open (not yet recorded) period** per (right, design item). A write for another period while one is open is refused (`ip_renewal_period_not_open`); a period at or below `lastRecordedPeriod` (counted through the periods covered, §2.4) is refused (`ip_renewal.period_recorded`). A re-send of the same period with the same values is a no-op. A recalculated date for the open period updates that row (OQ-8: update). Which rows count is §1.12's table. **Unreadable history (1.7.0):** W3 judges the right's whole history on every path, whether or not a row is at the period's id, after the right, the scope and the row state its caller read; one that cannot be read is refused, final, `ip_renewal.history_unreadable`, and nothing is written, the right's next renewal date included. W3 corrects no row's right, design item or period number. A person's row at the period's id is `ip_renewal.id_foreign`. The period standing of the refusal is Open. **After a reinstatement (1.9.0):** W3 reads the right's reinstatement with the fact document's own reader, under the lease of the write, and passes over the same open rows (§1.12), so the next period is written although the row of the lapsed period is open. A new row for a period at or below `skippedThroughPeriod` is refused (`ip_renewal_period_not_open`). A row without a design item that ends at or below it is closed history: when it is abandoned it no longer refuses a later period (`ip_renewal.after_abandon`). When its outcome is still open, a re-send of it is answered like any row that is not open (the same values are `AlreadyWritten`, other values `ip_renewal_period_not_open`): nothing is written to the row or the right, no standing instruction is applied to it, and its period standing is Settled. Two answers, on every path and before the history is judged, nothing written: a reinstatement that cannot be read or checked now is retryable, `ip_renewal.reinstatement_unavailable`; one that is not trusted is final, `ip_renewal.reinstatement_not_trusted` |
| Engine-only fields | Period, periods covered, basis date and kind, due date, grace end, instruction deadline, original due date, rule stamps, the design item and the right's next renewal date. **Users** edit the payer, money, agent confirmation and basis facts only (owner 2026-12-17, question A); decision, outcome and pipeline go only through W5 (§3.6). The BFF refuses every other column on the generic update (`ip_renewal_column_not_user_editable`), and refuses a generic create or delete of a renewal |
| Scope (1.5.0) | The right's provider scope (§1.12 `renewalScope`: the right's own value, else the family's, else Engine-managed) can switch renewal creation off or to "monitor only" (rules engine §14.1, FR-22, FR-26). The engine applies scope **before** it writes. W3 is the backstop for the record level: a resolved scope of **Off is refused, final, `ip_renewal.scope_off`**, on every path (a new period, an update, a re-send), nothing written. **An unknown value is refused the same way with its own code, `ip_renewal.scope_unknown` (1.8.0).** **Engine-managed and Monitor only both write**: Monitor only still records the period (the row and its due and grace Tasks); it only decides nothing (W5, §3.6) and plans no instruction Task (the engine). W3 reads the scope as the application, with the same helper as the fact document, after it reloads the right. **Family first (clarification 2027-01-01):** a renewal decision needs the right's family. While the right names none, or the row it names is not found, W3 writes nothing on any path and answers `ip_renewal.family_unknown`, retryable, before the scope is asked, whatever the right itself holds. **Closed right (1.5.0):** a right whose `lifecycle` is Closed is refused, final, `ip_renewal.right_closed`, on every path (a new period, an update, a re-send), nothing written; the engine does not plan a Closed right, and this keeps a stray or late intent from writing one. An inactive right is still `ip_renewal.right_unavailable` |
| No rules here | The IP module validates shape and integrity only. It holds no renewal rules and does not compute any date (FR-21, D-IP-04) |

### 3.4 W4 — The completion Action starts the next period

The chain that turns a recorded renewal into the next period. Every step is either an engine step or a W2/W3 call; the IP module adds no process of its own (§9.1).

1. The current period's renewal task is closed with an outcome (`quick`, `confirm` or `decision` close, rules engine §8.7), **or** the renewal row gets a terminal outcome without a task (standing instruction `PAY_AUTO` or `DO_NOT_RENEW`, the service-start rule), which raises §2.4; for the service-start rule the engine records the completion itself (§2.4).
2. The Task type declares a **completion Action** per outcome (rules engine §6.7), e.g. `TM.RENEWAL` completed → `TM.RENEWAL.FILED`; abandoned → `TM.RENEWAL.LAPSE.INSTRUCTED`. The engine records it. A task closed by its closure group or as not applicable records none, and starts nothing.
3. On `…FILED`, a `FieldDerivation` advances the right's **current-term expiry** (`dates.expiry`), the asset date. Whether this is an engine write to the right, and through which operation: OQ-3.
4. The next-period `CycleSchedule` rule fires on that Action type code and computes period N+1 **anchored on the asset date (term expiry), not on the completion date**.
5. The engine writes period N+1 through **the same W3 operation**. The BFF now accepts it, because period N is recorded: **recorded = the renewal row has a terminal outcome** (paid, paid by another channel, abandoned, not paid), and every terminal outcome raises §2.4, except Not paid (1.15.0: no raise, and no next period follows it) and a period W3 creates as paid by another channel, whose completion the engine records itself (OQ-5, settled 2026-12-08).
6. **Undo**: reopening the completed task retracts its completion Action, and the engine cancels the period N+1 row and tasks through its normal recalculation path (rules engine §8.8). The IP side of that cancel (state, not delete): OQ-8.
7. On `…LAPSE.INSTRUCTED` no next period is written, **whatever the right's lifecycle**: after an abandon the right stays In force (or In grace period) until the office confirms the lapse (FR-22), so the next-period rule keys on the lapse-instructed Action, not on the lifecycle. The right moves to `IN_GRACE_PERIOD` or Closed + `LAPSED` through W2, when the office confirms (FR-22).

### 3.6 W5 — Record a renewal decision (1.3.0; ownership split 2026-12-08)

| | |
|---|---|
| Operation | `RecordIpRenewalDecision` *(logical name)*: the single path for a renewal's decision, outcome and pipeline fields from a decision closure |
| Caller | The engine's `decision` closure on the renewal's instruction task (rules engine §8.7), after it has written the Decision Record entry |
| Payload | `renewalId`; `decision` (`PAY` · `ABANDON` · `HOLD`); `decisionRecordId`; `actorKind` (`USER` · `STANDING_INSTRUCTION`); `actorId` (guid or null); `reason` (required for `ABANDON`); `occurredAt`; `idempotencyKey` = `{renewalId}:{decision}:{decisionRecordId}` |
| BFF does | Sets the decision and pipeline fields (pay → instructed pay; abandon → abandoned), applies provider scope, and raises §2.4 when the outcome becomes terminal. It never changes engine dates (W3 owns those). **Provider scope (1.5.0):** the standing-instruction entry resolves the scope as W3 does (§3.3): Off is refused (`ip_renewal.scope_off`, final), Monitor only decides nothing (not an error); a person's decision through the closure entry is not a standing decision and is not held back by scope. **Service start (1.6.0):** a standing pay is recorded only when the period's due date is on or after the service start date of the level that covers the period (§1.12). Due before it, or no due date on the row, decides nothing (not an error) and a person decides. A level with no service start date sets no limit; an instruction other than pay is unaffected. **A level that ends the reading (1.13.0, §1.12):** a period whose reading ends at a level has no standing decision. Pay and do not renew from that level record no decision (not an error, `ip_renewal.no_standing_decision`), its service start date is not applied, and a person decides. **An earlier standing decision (1.13.0)** on such a period is taken back when the period is handed to W5 (`ip_renewal.standing_withdrawn`): decision, actor, decided by, reason and pipeline are cleared, the outcome too if it was Abandoned, and the period stands Open. `sprk_decidedon` then holds the time of that change, on a row without a decision: it is no decision date, and it is shown and sent only beside a decision or an outcome. A person's decision and a closed period are not changed. A standing pay whose pipeline is past "Instructed to pay" stays and stands Open; a standing abandonment whose lapse date has passed, whose series has a later period, or whose period a reinstatement left behind stays and stands Settled, also when the engine only asks. Sent with other values than its row holds, such a kept abandonment is refused by W3 (`ip_renewal.period_recorded`), not answered as Settled. A row without a usable office time zone never counts as past its lapse date, so its abandonment is taken back after that date too. Where it cannot be told whether the abandonment stays, or its change cannot be proven, the answer is a final refusal and the row is not changed: `ip_renewal.lapse_date_missing` (no date on the row), `ip_renewal.history_unreadable`, `ip_renewal.reinstatement_not_trusted`, `ip_renewal.decision_record_invalid`. **A parent that was not found (1.13.0):** when the right names a parent whose row is not found, and the answer rests on that level (in front of the family that decides, or when the reading ends), nothing is decided, confirmed or taken back: `ip_renewal.unavailable`, retryable. **A family that is not known (clarification 2027-01-01):** the standing entry asks it first, before the scope, and so does the read of a period's standing, for every row: nothing is decided, confirmed or taken back, and the answer is `ip_renewal.family_unknown`, retryable. A decision closure by a person is not held back by it |
| No task (auto-pay, do not renew) | IP writes the Decision Record entry itself (actor = standing instruction) and runs the same operation internally |
| By a person, without a Task | A user may change the decision on a renewal period until it is paid or the right has lapsed: `GET` and `POST /api/ip/renewals/{id}/decision`. The person needs Write on the right and on the renewal. `PAY`, `HOLD` or `ABANDON`; undecided is not an answer. Away from `ABANDON` only until the period's lapse date has passed (the grace end, else the due date, as a day at the office). Not for a closed or inactive right, when the right has a later period, for a period that a reinstatement left behind, for the renewal of a design item, without a due date, when its grace end is before its due date (`ip_renewal.dates_do_not_fit`, final), when its row holds a decision that the module does not know (`ip_renewal.decision_unknown`, final), while the period is stated as closed by mistake, or while a Task of the period is being closed. Not for a right that is not under exactly one family (`ip_family_missing`, final; a family that could not be read is a retry). A reason is required for `ABANDON` and for leaving `ABANDON`. The row gets the actor User, the person, the moment and the reason; the reason is emptied when none is given. Leaving `ABANDON` clears the outcome Abandoned. A standing instruction does not replace a person's decision |
| Payment under way | The decision is Pay, its outcome is open, and the pipeline is no longer Instructed to pay. `PAY` records who decided and leaves the pipeline as it is. `HOLD` and `ABANDON` store nothing and are refused. This holds for a decision closure too |
| The record of such a change | One Decision Record, written before the row: action code `ip-renewal-decision-changed`, filed under the right (`sprk_regardingipright`), the person in `sprk_confirmedby`, the moment in `sprk_decidedon`, the reason in `sprk_reason`. Its facts (`sprk_factsnapshot`, `facts`) name the renewal, the period, the decision before (`priorDecision`, `priorDecidedOn`, `priorActor` = `PERSON`, `INSTRUCTION` or `NOT_STATED`, `priorDecidedBy` = that person or `NOT_STATED`, null for `INSTRUCTION`; both null without an earlier decision), the new one (`changedDecision`) and the moment for the row (`decidedOnToWrite`). Earlier records are not changed |
| Whether the change took place | The record alone does not say so. It did when the record passes the check of an application record and one of these holds: (a) the renewal, created at the record's `rowCreatedOn`, holds `changedDecision`, the actor User, the record's person and `decidedOnToWrite`; (b) a later checked record of a decision on this renewal, or of its close by a person, that holds `priorDecision`, `priorDecidedOn`, `priorActor`, `priorDecidedBy` and the same `rowCreatedOn` names `changedDecision` and `decidedOnToWrite` as its `priorDecision` and `priorDecidedOn`, `PERSON` as its `priorActor` and the record's person as its `priorDecidedBy`, also when that later record's own change did not take place. In the record of a change and in that of a close, `NOT_STATED` is the value of a `priorActor` or `priorDecidedBy` that the row did not hold beside its decision. A later record in which one of these members is missing or `NOT_STATED` proves nothing. Without (a) and (b) the record is not shown as a change, and it is not said that the change did not take place. The day of a change is the day of `decidedOnToWrite` |
| Tasks after such a change | None is made, closed or opened by the change. Missing Tasks are added by the next daily check; a Task that was closed earlier is not opened again. After `ABANDON` the open Tasks of the period stay open |
| Errors | `ip.renewal.notFound`, `ip.renewal.reasonRequired`, `ip.renewal.decisionClosed` (the row is already terminal), `ip_renewal.scope_off` (1.5.0) and `ip_renewal.scope_unknown` (1.8.0; both the standing entry only), `ip_renewal.history_unreadable` (1.7.0; every entry, final: the row itself is one that cannot be read, §1.12; nothing is written and the period standing is Open). A person's row, no row and an inactive right stay `ip_renewal.not_found`. Another unreadable row of the right does not stop a decision on a sound one |

### 3.5 Writes the engine never makes

- The filing type, IP type, office, family, parent right, links, classes, design items, inventors, ownership or reference numbers. Those belong to this module (the `CreateFamilyMembers` member template names the filing type, but the BFF creates the rows, rules engine §8.6).
- The lifecycle (derived from the stage).
- A renewal's payer or money fields. Decision, outcome and pipeline fields only through W5 (§3.6), never through W3.
- Any delete of an IP row.

Proposed error codes: `ip.contract.versionUnsupported`, `ip.right.notFound`, `ip.stage.invalidForType`, `ip.stage.closedReasonRequired`, `ip.stage.decisionRequired`, `ip.stage.manualValueNewer`, `ip.renewal.openPeriodExists`, `ip.renewal.fieldNotEngineWritable`, `ip.renewal.designItemMismatch`.

---

## 4. Records `CreateFamilyMembers` asks the BFF to create

From design §8, §11 and §11.1 (v0.4.2) and recorded here for completeness. The member template names the filing type per office. Each `CreateFamilyMembers` execution supplies a **run id** and reuses it on retry; a member's **run key** is run id + parent + purpose + office [+ class or design] [+ ordinal], so a retry creates only missing members (1.1.0; the v1.0.0 key (parent, purpose, office) is withdrawn because it refused a second divisional or continuation). The BFF's **duplicate check** (same parent, office and filing type, and class or design, within the run and against open rights) refuses a second member on the PCT national phase, PCT regional phase, validation and unitary routes (`ip_member_duplicate_open`) and warns on the others (`ip_member_possible_duplicate`); how an engine-created warned member is confirmed follows the creating rule's closure (rules engine §8.6, the engine's to define). The run id is stored as the member's `planning.filingBatchId`. The BFF refuses a member whose filing type is not valid at its office, and the preview shows "cannot create". The BFF creates the rights, links, inventor links and ownership rows, copies fields by purpose key, writes the Decision Record entry, then raises each member's creating Action (§2). The engine never creates IP rows itself.

## 5. Read surfaces this contract does not include

- **Projected later renewal periods** (rules engine §8.8 category 2) are engine output, computed on read. R1 has no IP read surface for them (TASK-INDEX spec gaps). A Console or form view of the projected timeline is a later contract item.
- **Office status** (the office's own code and text) is not a v1 fact. The office-status → stage mapping is out of R1 scope; rules read `stageCode`.

## 6. Excluded content (ADR-015)

The contract carries **no** title, short title, mark text or name, goods and services text, claim text, abstract, description, product indication, design representation, document content, party names or addresses, and **no inventor facts at all** (inventor personal data is column-secured, NFR-04). `claimsCount` is a number and `claimed` is a boolean on a link; neither carries claim text. Normalised office numbers and the ids above are identifiers. Logs about these payloads carry identifiers, sizes, timings and outcome codes only.

## 7. Versioning and change log

- **Semver.** **MAJOR**: a fact or field is removed, renamed in the payload, retyped or changes meaning; an engine write gains a required field. **MINOR**: an optional fact or field is added, or a new write operation is added. **PATCH**: wording, examples, or a final Dataverse column name that replaces a *(proposed)* one with the same meaning.
- **Reference data is not the contract.** New filing types, stages, closed reasons, link types or treaty codes ship as a reference release (`referenceRelease`). The engine's static analysis (rules engine §13.3) checks rules against that release.
- The BFF accepts engine writes for the current MAJOR only and refuses other MAJORs with `ip.contract.versionUnsupported`.
- Both projects keep this file in their notes. The IP project is the editor. A change is agreed by both sessions before it merges.

| Version | Date | Change | Agreed |
|---|---|---|---|
| 1.0.0 | 2026-12-07 | First version, from IP design v0.4.1 §11 / §11.1 and rules engine v0.5.2 (§8.8, D-DK-27 revised: next period only, completion Action, asset-date anchor) | ☑ rules engine session (its message 2026-12-08: agreed with 1.1.0; aligned in its a2b8539bf7) |
| 1.1.0 | 2026-12-07 | IP design v0.4.2 (Helios record review R-01 to R-04, owner-adopted 2026-12-07). MINOR, optional facts only: `numbers.identityNumber` and `numbers.identityDiscriminator` (§1.12; identity = office + IP type + identity number + discriminator); `status.closedReasonContinued`, and `st27State` from the closed-reason row when Closed (§1.4); stage code `NATIONAL_PHASE` and closed-reason codes `NATIONAL_PHASE_FILED`, `PCT_FILED`, `NON_PROVISIONAL_FILED`, `VALIDATIONS_FILED`, `NOT_FILED`, `STOP_PROSECUTION`, `NO_EXAM_REQUEST` (reference release, listed in §1.4); filing-plan facts `planning.*` (§1.12); `CreateFamilyMembers` run key and duplicate check (§4) | ☑ rules engine session (aligned in its a2b8539bf7; confirmed by message 2026-12-08) |

| 1.2.0 | 2026-12-08 | IP design v0.4.3 (Helios review R-07, owner-adopted 2026-12-08). MINOR, optional facts only: `renewalInstruction.*` and `parent.lastPaidPeriod` / `parent.lastPaidOn` (§1.12). W3 renewal writes may carry outcome `PAID_OTHER_CHANNEL` for periods before the service start date; a pay or abandon decided by the standing instruction records actor = standing instruction and creates no instruction task. New raise `IpRenewalCompletion` (§2.4): every terminal renewal outcome raises the period's completion or lapse-instructed Action; settles OQ-5 | ☑ rules engine session (agreed 2026-12-08, its 2347620685: design §12.2, spec FR-07, U-16 closed) |
| 1.3.0 | 2026-12-08 | Ownership split with the rules engine (IP `notes/ownership-split-rules-engine-2026-12.md`, agreed, rules engine U-18) and its contract-alignment gaps. MINOR: the right's own renewal state `renewal.lastRecordedPeriod`, `renewal.lastPaidPeriod`, `renewal.lastPaidOn`, `renewal.openPeriodNumber` (G-2); `parentChain` (G-3); read rule: rules read the right's `dates.earliestPriority`, not the family's (G-6); new write W5 `RecordIpRenewalDecision` (§3.6), the only path for decision, outcome and pipeline fields; OQ-2 and OQ-6 settled. Codes are upper snake case (`US_PROVISIONAL_BENEFIT`, `UTILITY_MODEL`, `IN_FORCE`); the reference release lists come from tasks 016 and 017 | ☑ agreed by rules engine session 2026-12-08, commit 8d14e254ad |
| 1.4.0 | 2026-12-08 | MINOR: `dates.allowance` and `dates.nationalPhaseEntry` (rules engine task 203, MG-04; regional-phase entry included). Clarifications without a version change: linkDate reads `claimed` only on priority and benefit links; "no parent" is `parentChain` empty; a priority basis is relational; route, kind and subtype codes are stable | ☑ requested and agreed by rules engine session 2026-12-08 |
| 1.4.0 (clarification) | 2026-12-13 | No version change. Additive optional members `linksPending` and `unavailableFacts` (section 1.14a, task 061), the signal the rules engine's task 406 maps to `rules.facts.links_pending`. Producer notes: `ownership.share` is the stored percentage (0 to 100, `sprk_sharepercent`), not a fraction | ☐ rules engine session to acknowledge (it reads neither member yet) |
| 1.4.0 (clarification, task 063) | 2026-12-17 | No version change (the members and operations stay; W3 is in-process, not yet called). §3.3 W3: no `tasks` (the engine's own CreateTask intents write the renewal's Tasks) and no `classIds`; `throughPeriodNumber` (stored as `sprk_periodscovered`) and `paidOtherChannel` added; result kinds stated; users edit payer, money, agent confirmation and basis facts only. §2.4 and §1.12: `lastRecordedPeriod` and `lastPaidPeriod` count through the periods covered, and only rows the application wrote at a W3 id count | ☑ owner 2026-12-17 (renewal Tasks are the engine's; question A); rules engine answer 2026-12-17 (payload); uac-r2 agreed the split |
| 1.4.0 (clarification, fix round 1) | 2026-12-13 | No version change. Section 1.14a states the hidden-looks-like-absent rule of the caller-scoped read (uac-r2 ruling 2a); section 1.11 states `ownership.share` as a 0 to 100 percentage; the H1 reads 1.4.0 | ☑ share unit agreed with the rules engine 2026-12-13; the rule changes no member |
| 1.4.0 (PATCH clarification, B3) | 2026-12-19 | Wording only; no member, field or payload change, so the version number stays. §2.1 CONFIRMED is "a committed move from a not-active lifecycle (Planned, Closed or none) into an active one", so a Closed right reopened into an active stage needs its base date and raises CONFIRMED, as leaving Planned does; the BFF still writes at most one creating Action per right (a reopen of a right that has one reuses its id). Source: owner rule 2026-12-17 (an active right has its date), uac-r2 item 4 | ☐ rules engine session to acknowledge (no payload change; it may see a CONFIRMED for an Action id it already evaluated, which is a no-op there) |
| 1.5.0 | 2026-12-21 | MINOR, IP task 064h (rules task 405 needs it). Optional fact `renewalScope { code: ENGINE_MANAGED · MONITOR_ONLY · OFF, source: RIGHT · FAMILY · DEFAULT }` (§1.12): the right's value, else the family's, else Engine-managed; an unknown value is `OFF`. W3 refuses a resolved scope of `OFF` with the final `ip_renewal.scope_off` (§3.3; Monitor only still writes); W5's standing entry uses the same helper (§3.6); §2.4 states what scope does to the raise. **Not in 1.5.0** (still to come in later 064 slices, listed in `task-064-notes.md`): the engine-side `StandingDecision` cross-check, `renewalInstruction.belowFromPeriod`, and the `IpRenewalCompletion` gateway changes | ☐ rules engine session to acknowledge (it must read `renewalScope`; a missing member means "plans nothing", R6) |
| 1.5.0 (clarification) | 2026-12-23 | Wording only; no member, field or version change. §2.4 and §3.4: a period W3 creates as paid by another channel starts no raise, the engine records its completion from the row; `LAPSED` has its own trigger row | ☑ proposed by the rules engine session (its message 2026-12-23; the `LAPSED` row is the IP session's) |
| 1.6.0 | 2026-12-22 | MINOR, IP task 064c-1 (OQ-9 and OQ-10 of `task-064c-shape.md`, agreed by the rules engine 2026-12-22). Optional member `renewalInstruction.belowFromPeriod { code, source, fromPeriod, serviceStartDate, belowFromPeriod }` or null (§1.12): what resolves before the supplying level's from-period, nested at most 3 levels deep; a null from-period applies to every period. The service start date belongs to the level that covers the period, on every level of the chain; W5's standing entry applies the covering level's date to a pay instruction (§3.6). Both sides' tests read the shared cases, `tests/fixtures/ip-renewal-instruction-levels/cases.json`. **Behaviour change on the IP side:** one resolver, `IpFactCodes.InstructionFor`, now serves the fact document and W5's standing derivation, and a period before a level's from-period resolves from the next level up (contract §1.12 always said so; the 1.5.0 code left it undecided). The top of `renewalInstruction` (`code`, `source`, `fromPeriod`, `serviceStartDate`) is unchanged. **Not in 1.6.0** (later 064c slices): the engine-side `StandingDecision` cross-check on the intent (064c-4, engine task 405f) | ☐ rules engine session to acknowledge and read it (405f: `CyclePlanner` reads `belowFromPeriod`) |
| 1.7.0 | 2026-12-22 | MINOR. A renewal history that cannot be read is stated, never answered as "no history". `renewal` may be absent, and `parent.lastPaidPeriod` / `parent.lastPaidOn` too; `unavailableFacts` then names them and may appear when `linksPending` is `false` (§1.12, §1.14a). §1.12 "which rows count" is a table: a row counts only at the computed id of its own stored columns; a person's row is ignored; every other application row makes the right's history unreadable. New final code `ip_renewal.history_unreadable` in W3 (§3.3) and W5 (§3.6), with period standing Open. **Behaviour change on the IP side:** W3 corrects no row's right, design item or period number; it still restores the dates and other engine values of a row whose identity is intact. **A second addition, from the rules engine:** `renewalInstruction.code` is `UNKNOWN`, on any level, when that level holds an option value the BFF does not know; up to 1.6.0 such a value was given as `ASK` (§1.12). It decides nothing, as before; the shared cases (`tests/fixtures/ip-renewal-instruction-levels`) state it. An older document version is not rebuilt | ☑ rules engine session, 2026-12-22 (`spaarke-rules-engine-r1`: an absent `renewal` gives `Missing`; the planner does not change; `UNKNOWN` asked for by it) |
| 1.7.0 (clarification) | 2026-12-23 | No version change: the document's shape, members and codes are unchanged. §1.12 "which rows count": two more rows make a history unreadable, one whose `sprk_outcome` is not a known option value and one whose creator does not exist. Both are answered as every unreadable history is (`renewal` absent and named; `ip_renewal.history_unreadable` in W3 and W5). A person's row that names an application, or a user that is not found or cannot be read, in `createdonbehalfby` stays ignored and is reported in the log | ☑ rules engine session, 2026-12-23. The engine relies on `IpRenewalHistory.KindOf` and `UnknownOutcome`: tell it before either changes |
| 1.8.0 | 2026-12-22 | MINOR. `renewalScope.code` is `UNKNOWN` when the level that decides holds an option value the BFF does not know; up to 1.7.0 such a value was given as `OFF` (§1.12). New final code `ip_renewal.scope_unknown` in W3 (§3.3) and W5's standing entry (§3.6), nothing written, as for Off; a person's own decision is not affected. New shared cases: `tests/fixtures/ip-renewal-scope`. An older document version is not rebuilt | ☑ rules engine session, 2026-12-22 (its task 405x adds the review item; until then its planner plans nothing for a scope code it does not know) |
| 1.9.0 | 2026-12-23 | MINOR, IP task 064 slice R1b. Optional fact `renewal.reinstatement` { `recordId`, `reinstatedOn`, `lapsedPeriod`, `lapsedPeriodOpen`, `hasDesignItemRows`, `skippedThroughPeriod` } (§1.12), left out when the right was never reinstated. `renewal.openPeriodNumber`, and W3's one-open-period check, pass over an open row without a design item that ends at or below `skippedThroughPeriod`, the highest lapsed period of all trusted reinstatements; the last recorded and last paid facts do not change. `unavailableFacts` can hold `renewal.reinstatement` (§1.14a), for a record that is not trusted only; one that cannot be read or checked now fails the read, which the job retries (§1.12). `renewal` is an object, not null, for a reinstated right without a row that counts. W3: retryable `ip_renewal.reinstatement_unavailable`, final `ip_renewal.reinstatement_not_trusted` (§3.3). An abandoned row that the limit passes over no longer refuses a later period; one that is still open is never updated, never sets the right's next renewal date and gets no standing instruction (a re-send of it is Settled) (§3.3). W5 does not change. An older document version is not rebuilt | ☑ rules engine session, 2026-12-23. Its own, in rules task 405d: the new facts in its fingerprint's fact table; `skippedThroughPeriod` in its planner, its own history and its reading of a row's state; the review item for `renewal.reinstatement` |
| 1.10.0 | 2026-12-26 | MINOR, IP task 064 (DEF-47). Optional fact `renewal.lastNotPayablePeriod` (§1.12), left out when there is none; every other renewal fact keeps its meaning. §2.4: the raises `NOT_PAYABLE`, `CLOSED_BY_MISTAKE` and `CLOSED_BY_MISTAKE_SETTLED`, and the Decision Record's id in the key of every raise of a person's close, `COMPLETED` for Paid by another channel included. §3.3: `periodNumber` is the number the office uses (wording; the member does not change). An older document version is not rebuilt | ☑ rules engine session, 2026-12-25 and 2026-12-26. Its own: the fact in its planner, its comparison with the rows and its fingerprint; the intake of the raises |
| 1.11.0 | 2026-12-26 | MINOR. Optional fact `dates.filingBasis` (§1.5), left out when it does not apply. The meaning of `dates.filing` changes on the two PCT routes: the international filing date, null when the recorded PCT application or the entry day contradicts it; the same for `parent.dates.filing`, `parentChain[].filingDate`, a link's `date` and the earliest priority made from it (§1.12). §2.2 `baseDate`: wording. No stored value changes. DEV holds 0 rights (2026-12-26) and no customer uses the module, so no stored value changes meaning. **Not in this version's first slice:** the signal to a right and all its procedural descendants after a change of its filing date, parent or filing type. An older document version is not rebuilt | ☑ rules engine session, 2026-12-26. `dates.filingBasis` is in its fingerprint's fact table, not counted: the date itself counts |
| 1.11.0 (clarification) | 2026-12-26 | No version change: no member, field or stored value changes. §2.1: a filing type change of an active right that has no creating Action raises CONFIRMED once, when the new type's Action type code is another one; at most one creating Action per right whatever its code. A filing type changed back finds the right's Action of that code again: it may run from an earlier date than the right has, which the answer of the change says, until the date is set again. §2.2: `idempotencyKey` carries the Action type code, which is now part of the creating Action's id. No creating Action existed under the earlier id on 2026-12-26; the count is repeated right before the first build with this id goes to an environment that already runs the IP module. | ☑ rules engine session, 2026-12-27 |
| 1.12.0 | 2026-12-28 | MINOR. New value `PARENT_RECORDED` of the optional fact `dates.filingBasis` (§1.5). The meaning of `dates.filing` changes on `VALIDATION` and `UNITARY`: the filing date of the European patent, null when the recorded European patent contradicts it; the same for `parent.dates.filing`, `parentChain[].filingDate`, a link's `date` and the earliest priority made from it (§1.12). The sentence that a validation and a unitary patent keep their own filing date is gone. No stored value changes. An older document version is not rebuilt | ☑ rules engine session, 2026-12-27 |
| 1.13.0 | 2026-12-29 | MINOR. A `PARENT` or `FAMILY` level of `renewalInstruction` with a `fromPeriod` above 1 ends the reading for every period once the reading reaches it: `ASK` (`DEFAULT`), no service start date, and no level behind it is asked (§1.12 "Reading `renewalInstruction` for period N"). A `fromPeriod` below 1 and an unknown `source` end it too. New optional member `renewalInstruction.endedBy` (`PARENT` · `FAMILY`), on the top object only, left out when it does not apply. The other members of `renewalInstruction` give the levels as stored, unchanged. W5's standing entry records no decision for a period whose reading ended, and takes back an earlier standing one (§3.6). W3 answers `ip_renewal.standing_pending` once when that opened a row whose engine values differ from those sent: the same period sent again updates it (§3.3). The sentence Tasks and screens show is in §1.12. The shared cases, `tests/fixtures/ip-renewal-instruction-levels/cases.json`, follow the rule. No stored value changes. An older document version is not rebuilt | ☑ rules engine session, 2026-12-29 |
| 1.14.0 | 2026-12-31 | MINOR. New fact `priorityClaim` { `code`: `CLAIMED` · `NONE` or null } (§1.12), in every document. `unavailableFacts` can hold `priorityClaim` (§1.14a). It reads the new column `sprk_ipright.sprk_priorityclaim`. No other fact changes and no stored value changes. An older document version is not rebuilt | ☑ rules engine session, 2026-12-31: `asset.priorityClaim.code` is in its fingerprint's fact table, not counted |
| 1.14.0 (clarification) | 2027-01-01 | No version change: no member, field or stored value changes. New retryable code `ip_renewal.family_unknown` in W3 (§3.3) and in W5's standing entry and the read of a period's standing (§3.6): a renewal decision needs the right's family | ☑ rules engine session, 2027-01-01 |
| 1.14.0 (clarification) | 2027-01-01 | No version change: no member, field or stored value changes. §3.6: a user may change the decision on a renewal period until it is paid or the right has lapsed; the Decision Record `ip-renewal-decision-changed` and how a reader tells that the change took place; the record of a close by a person names who had decided before (`priorActor`, `priorDecidedBy`); a payment under way. §2.4: such a change raises nothing | ☑ rules engine session, 2027-01-01 |
| 1.15.0 | 2027-01-02 | MINOR. New outcome Not paid (`sprk_iprenewal.sprk_outcome` 100000006, code `NOT_PAID`): the period's last payable day passed without a payment, and the right lapsed by it. It is a terminal outcome: such a row counts for `renewal.lastRecordedPeriod`, and for `renewal.reinstatement.lapsedPeriod` as an abandoned row does (§1.12); it raises nothing and no next period follows it (§2.4, §3.4). W3 answers the same values again with `AlreadyWritten` and refuses others (`ip_renewal.period_recorded`); W5 and a person's change refuse the period as every closed one. New value `LAPSED_ANSWER` of `status.closedReasonCode` (§1.1). Nothing writes the outcome in this version, and no person can choose it. No stored value changes. An older document version is not rebuilt | ☑ rules engine session, 2027-01-02 |

**Candidates for a later minor version** (not in design §11; add only when a rule needs them): patent term adjustment and extension days (§6.2 says they are columns), examination-request date, number of independent claims, US trademark register (principal or supplemental), office status code and date, firm reference number.

## 8. Open questions (decisions design §11 / §11.1 does not make)

Listed for the owner and the rules engine session. Nothing here is decided by this contract.

| ID | Question | Why it matters | Recommendation (not a decision) | Blocks |
|---|---|---|---|---|
| **OQ-1** (**settled 2026-12-13, both sessions**: the recommended default, an in-process `IIpFactReader` / `IRulesEngineSeam` with the raise sent through the outbox after commit, at least once with the idempotency key; rules engine 405 builds to it) | **How is the engine called?** Transport for the creating-Action raise, the fact read (single and batch) and the engine writes: an in-process interface in the BFF, ADR-004 jobs, or HTTP endpoints. And the delivery guarantee of the raise (at-most-once or at-least-once, retry or outbox) | Both designs place the engine in the BFF (rules engine §4.3, §16.3), but IP spec FR-21 says "a BFF endpoint". It decides the seam's shape in tasks 062 and 063 | An in-process interface (`IIpFactReader`, `IRulesEngineSeam`), with the raise sent through the existing outbox (ADR-047) after commit, so it is at-least-once with the idempotency key | 061, 062, 063 |
| **OQ-2** (**settled 2026-12-08, owner**: in-process seam, no public endpoint for engine writes; in a user request IP writes and fact reads are authorized as the signed-in user; in background jobs they run as the BFF managed identity and every write records the named system actor "Rules engine". **Agreed by unified-access-control-r2 2026-12-08 with conditions** (`notes/engine-identity-uac-r2-conditions-2026-12.md`): "authorized as the signed-in user" = access check, then an app-only write recording the user as RequestedBy; batch reads omit unreadable rights; background writes use census PersonLessWriters + RecordOwnershipResolver; "Rules engine" is an actor code, never a principal row; walled content never leaves the wall) | **Engine caller identity and authorization** for engine writes (W1–W3) and fact reads, in the request path and in background jobs | A security decision (root CLAUDE.md §6). Already an escalation trigger in task 063 | Owner decides; agree with unified-access-control-r2 | 063 |
| **OQ-3** (**settled 2026-12-11**, agreed by both sessions: `dates.expiry` and `dates.nextRenewal` are engine-writable through a W2-like operation; gate Auto when the office has confirmed the renewal, Confirm otherwise; matches rules engine design §12 R8 `FieldDerivation`. Still open on the engine side and not blocking: G-5 annuity patents have no current-term expiry (null), Helios R-19 statutory/adjusted split) | **Who writes the right's current-term expiry (`dates.expiry`)** when `…RENEWAL.FILED` is recorded? Rules engine §8.8 has a `FieldDerivation` advance it; IP §11.1 names only the **stage** as an engine-written field. Also: which gate (Auto or Confirm) | W4 step 3 needs a write operation for an asset date on the right; without it the next period has no anchor | Allow-list `dates.expiry` (and `dates.nextRenewal`, already in §11) as engine-writable through a W2-like operation, gate Auto for an office-confirmed renewal, Confirm otherwise | 063 |
| **OQ-4** | **Action type codes for the creating Action**: one generic code (e.g. `IP.RIGHT.CREATED` / `IP.RIGHT.CONFIRMED`) with `purpose` and `filingTypeCode` as facts, or a code per purpose (e.g. "national phase entered"), and who maps it | The catalog is engine content (rules engine §6.7). Rule matching depends on it | Generic codes plus purpose and filing type, so the IP module needs no catalog knowledge | 062 |
| **OQ-5** (**settled 2026-12-08, owner**: a period is recorded when its renewal row has a terminal outcome; each terminal outcome raises the renewal-completion Action, §2.4; this replaces the default below) | **What "the current period is recorded" means**, and which task's completion starts the next period. Rules engine design §5.3 says the **pay/abandon decision on the instruction task** does; its §8.8 and its spec FR-07 (commit 18e22f51e4) use the **renewal task** completed (`TM.RENEWAL` quick close → `TM.RENEWAL.FILED`). Also: how the renewal row's pipeline (paid, receipt received, closed) relates to those task closes, and who closes the row | Decides when W3 accepts period N+1 (the one-open-period invariant) and the FR-21 stub test ("a second only after the first is recorded") | The due-date task's *Completed* outcome records `…FILED`; the pay decision only sets the renewal's decision field. The BFF treats the row as recorded when its due-date task is completed | 063, 064 |
| **OQ-6** (**settled 2026-12-08, both sessions**: the proposed default below; "monitor only" writes the renewal row and its due-date task, with no instruction task) | **Provider-managed scope** ("off" / "monitor only", rules engine §14.1, FR-22): where the per-client, per-type and per-right "engine-managed" settings live (design §11 says "with the right and family" but names no columns), and what "monitor only" writes (a row with no tasks, tasks only, or nothing) | Schema for tasks 060 and 064, and the W3 scope check | Settings on the family and right as option columns; "monitor only" writes the row and the due-date task, with no instruction task | 060, 064 |
| **OQ-7** | **Onboarding (`spaarke-data-onboarding-r1`)**: it proposes an `IRecordInvariant<T>` registry in `Spaarke.Dataverse` and `sprk_importbatch` (plus `source = migration`) on migrated tables. Open: (a) do `sprk_ipright` and `sprk_iprenewal` carry `sprk_importbatch` / source, and should the fact read model expose `importBatchId` / `source` so the docket build can select a batch; (b) how the BFF recognises an import write so it suppresses the creating-Action raise (§2.1); (c) whether the IP invariants behind W2 and W3 (stage validity, one open renewal period) register in that registry, so the docket build's bulk write path (D-DK-22) enforces them too | The docket build writes the next renewal periods and tasks for imported in-force rights in bulk; those must hit the same invariants as W3 | Not designed here (coordinator instruction). Raise it with the onboarding and rules engine sessions | 021, 061–063 |
| **OQ-8** (**settled 2026-12-13, both sessions**: the recommended default, stamp columns on `sprk_iprenewal` (task 060: `sprk_engineruleref`, `sprk_engineruleversion`), update in place with audit for date recalculation, and a `Cancelled` pipeline state for undo; rules engine 405 builds to it) | **Renewal row on recalculation and undo**: update the open row's dates in place, or supersede it with a new row (rules engine §7.1 "supersede rather than delete")? Which state a cancelled period N+1 row takes after an undo (W4 step 6)? Do the stamp columns of rules engine §7.3 sit on `sprk_iprenewal`? Design §9.2 lists none | Schema task 060 needs the stamp columns and a cancelled or superseded state; the one-open-period invariant must ignore superseded rows | Stamp columns on `sprk_iprenewal`, update in place for date recalculation (with audit), and a `Cancelled` pipeline state for undo | 060, 063 |
| **OQ-9** | **Stage and closed-reason codes in the engine's static analysis**: rules name stage codes in `FieldDerivation` outcomes. Design §11.1 makes filing types versioned reference data that static analysis checks. The rules engine spec FR-08 (18e22f51e4) checks filing-type, route, kind, subtype and **link-type** codes against the IP reference release, but not **stage** or **closed-reason** codes | A renamed or missing stage code would pass publish | Add stage and closed-reason codes to the same `referenceRelease` check | Engine FR-08 |

## 9. Deviations from the task (003) and notes

- The POML step 7 ("document deviations in `notes/`") is satisfied **here** rather than in a separate notes file: the coordinator limited this run to the POML outputs, the shared pointer note and one TASK-INDEX cell.
- The task's `<status>` in the POML and `current-task.md` were not updated in this run, for the same reason. The main session updates them on commit.
- Transport, caller identity and Action type codes are not decided (escalation trigger in the POML). They are OQ-1, OQ-2 and OQ-4 above.
- No file in `C:\code_files\spaarke-wt-spaarke-rules-engine-r1` was modified by this task, which only read it. At the start its `git status` showed ` M projects/spaarke-rules-engine-r1/current-task.md` (that session's own change). During the task that session committed `18e22f51e4` (its spec.md), and its status is now clean. Its spec FR-07 and FR-08 were read and are reflected in OQ-5 and OQ-9.
