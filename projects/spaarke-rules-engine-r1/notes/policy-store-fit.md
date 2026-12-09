# Task 009 — Policy-store fit and ontology agreement (U-06)

> **Date**: 2026-12-08 · **Task**: `tasks/009-policy-store-fit-ontology-agreement.poml` · **FR**: FR-13, FR-14, FR-15, FR-40 · **Spec**: ADR Tensions rows 3 (D-27/D-63) and 5 (policy-store ownership, Path C) · **Design**: §5.1, §5.4, §14.1, §16.4, §16.5
> **Gate**: ontology owner sign-off (U-06). **Status of the sign-off: PENDING** (§10). Tasks 302, 303 and 305 must not merge before it.
> **Method**: read-only. Code on branch `work/spaarke-rules-engine-r1` (which carries master's `Services/Signals/**`), the SpaarkeMaster solution XML, the data-model docs, and the ontology project's notes (read only). The Dataverse MCP refused `read_query` (not entitled, correlation `fd40f403-5cdb-49a5-9cb7-d242df51f7b8`), so no live DEV row counts or option values were checked; every schema fact below comes from the solution source.
> **Terminology** follows `projects/spaarke-ontology-platform-r1/notes/ontology-component-model.md` §3. New terms this project needs are listed for the owner in §8; none is used here as if already agreed.

## 1. Summary

1. **R1 puts very few Docketing rows in the policy store.** Organization rules are R2 (project `CLAUDE.md` §1), and the official library lives in a release bundle, not in rows (design §5.1). In R1 the policy store holds only:
   - one **release manifest row** per imported release in `sprk_ruleset` (domain Docketing, new scope Official);
   - the **docketing settings**, as Docketing-domain `sprk_policy` + `sprk_policyversion` rows (task 303 brief), if the owner agrees (Q5).
2. **No Signals or Billing reader needs a code change.** Every reader that evaluates or authors rules already applies a domain filter in the query and re-checks each row (§5). Readers without a filter either read by an id that came from an already-filtered read, or read on purpose across domains and are harmless for Docketing rows. **The POML escalation trigger ("a reader needs more than a domain filter") did not fire.** Task 302's reader work is therefore tests (with seeding proofs), not filters.
3. **One hazard outside the policy tables**: the billing override reader `ProcedureResolver.ReadOverridesAsync` (`Services/Signals/Billing/ProcedureResolver.cs:964`) reads every active `sprk_procedureassignment` row on a record's chain with no domain filter, and **throws** on any row shape billing never writes (`:991-1010`). Docketing must therefore write **no rows to `sprk_procedureassignment`**. Design §5.1's "`sprk_procedureassignment`-style overrides" become content of the settings body instead (§4.5).
4. **D-27/D-63 Path A is narrower than the ADR-tension wording suggests.** The BFF already writes `sprk_finalduedate` on create (`TaskActionCore.cs:208-209`, via `IActionSeam`) and on one update (`CommunicationCreateTaskApplyService.cs:714`). What D-27/D-63 forbid is the **user due-date route** and the **Do-lane executors** naming it, and any ontology surface **deciding** by it. §7 states the exact agreement asked for.

## 2. The two RuleDomain lists

| # | Path | What it is | Docketing today |
|---|---|---|---|
| 1 | `src/server/api/Sprk.Bff.Api/Services/Signals/RuleDomain.cs` | BFF: `enum RuleDomain { Ontology, Billing }` (`:10-18`), `RuleDomains` constants `PolicyDomainColumn` `:35`, `PolicyDomainBilling` `:38`, `PolicyDomainOntology` `:41`, `DomainOf` `:49`, `AddOntologyPolicyAllowlist` `:68`, `AddBillingFilter` `:81`, `IsBillingRow` `:90`, `IsOntologyPolicy` `:98`, `AddClosableOnRetirementAllowlist` `:112`, `IsClosableOnRetirement` `:127` | Reserved in a comment only (`:26-27`, `:124`). No constant, no enum member |
| 2 | `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/PolicyRuleDomains.cs` | Control-plane port (#2300): `RuleDomains.PolicyDomainColumn` `:26`, `PolicyDomainBilling` `:29`, `PolicyDomainOntology` `:32`, `IsOntologyPolicy(JsonElement)` `:39` | Comment only (`:7`). `PolicyLiveRead.cs:78` labels 100000002 "Docketing, reserved" |

Kept in step by `tests/Spaarke.ArchTests/PolicyRuleDomainsParityTests.cs` (`SharedConstants` at `:29` = Column, Billing, Ontology). The global choice `sprk_policydomain` already carries **Docketing = 100000002** (`docs/data-model/sprk_ruleset.md`, "Global option set"), so no option-set change is needed for the domain itself.

## 3. What R1 stores where

| Thing | Where | Why |
|---|---|---|
| Official rule library (4,000+ rules) | Release bundle file (`sprk_storedfile` + blob), never rows | Design §5.1 (D-DK-14) |
| Release manifest | One `sprk_ruleset` row per imported release, domain Docketing, scope **Official** | FR-13 |
| Docketing settings (profile, toggles, rule applicability, record scope, field write control, gate overrides, horizon, reminder defaults, kill switches) | Docketing-domain `sprk_policy` + `sprk_policyversion`, rule type `DocketingSettings` | Task 303 brief; versioned, effective-dated and audited as design §14.1 requires (Q5) |
| Impact preview and simulation runs | New table `sprk_rulesimulation` (not a policy table) | FR-15, FR-24 |
| Organization rules | `sprk_policy` + `sprk_policyversion`, Docketing domain | **R2**, not R1. Rule-type options are proposed now (Q4) |
| Created Tasks and Actions | `sprk_event` with stamps | Task 300, not the policy store |

## 4. Proposed schema additions (exact names)

All additive. No relabel, renumber or delete of any existing column or option. Created by `scripts/rules/Deploy-RulesPolicyStoreSchema.ps1` (task 302, modelled on `scripts/ebilling/Deploy-EbillingPolicyStoreSchema.ps1`) and `scripts/rules/Deploy-RulesSimulationTable.ps1` (task 303). Option values were checked free against the solution XML of every `spaarke*` worktree on this machine on 2026-12-08: no worktree uses `sprk_scope` 100000004 or `sprk_ruletype` 100000017 and above.

### 4.1 Global choice `sprk_policydomain` — no change

| Value | Label | Change |
|---|---|---|
| 100000002 | Docketing | None (exists). Code gains constant `PolicyDomainDocketing = 100000002` in **both** lists, and `PolicyRuleDomainsParityTests.SharedConstants` gains `"PolicyDomainDocketing"` |

### 4.2 `sprk_ruleset` (Rule Set)

**Option added to local choice `sprk_scope`** (today Client default 100000000, Firm 100000001, Record 100000002, Firm record 100000003):

| Value | Label | Meaning |
|---|---|---|
| **100000004** | **Official** | The manifest of one Spaarke release bundle. Write-path rules (BFF, one owner, the release-import service): Official ⇔ `sprk_domain` = Docketing in R1; an Official row has no `sprk_firm`, `sprk_matter`, `sprk_project`, `sprk_workassignment` or `sprk_procedure` |

**Columns added** (all field-secured: read for every internal user, create and update for the BFF application user only, like `sprk_scope`):

| Logical name | Type | Notes |
|---|---|---|
| `sprk_releaseid` | Text (100) | The bundle manifest's release id, e.g. `docketing/us/2027.Q1.1`. Unique per environment. **No alternate key**: the row id is a deterministic GUID computed from (`sprk_domain`, `sprk_releaseid`), the precedent of `StoredFileIds` and `RecordRulePolicyIdFor`, so a retried import lands on the same row |
| `sprk_versionlabel` | Text (50) | The human release label, e.g. `2027.Q1.1` (hotfix suffix allowed) |
| `sprk_contenthash` | Text (100) | `sha256:` + 64 lower-case hex of the canonical bundle. Verified on import and on every load (FR-13). The stamp copied to every engine-created event |
| `sprk_schemaversion` | Text (20) | The rule-schema version the bundle was built against (schema v1 SV list; keeps the second-domain negotiation of TF-1 open) |
| `sprk_appliedon` | Date and time (User Local, stored UTC) | **Record time**: when this release became the applied one. "What would we have said on date X" = the Published Official row with the latest `sprk_appliedon` ≤ X |
| `sprk_appliedby` | Lookup → `systemuser` (delete RemoveLink) | The approver of the apply (design §14.1 "Release apply"; `EngineRun.approverSystemUserId`) |

**Reused, unchanged**: `sprk_domain` (= Docketing), `sprk_name` (e.g. "US docketing 2027.Q1.1"), `sprk_effectivefrom` (the release's effective date), `sprk_effectiveto` (empty), `statuscode` (Draft = imported and verified, not applied; Published = applied, kept forever as history; Retired = withdrawn, never loaded again).

**Not added in R1**: a signature column (assumption A2: signing is deferred; the content hash is verified), and a bundle lookup on `sprk_ruleset` (the file points at its manifest instead, §4.7).

### 4.3 `sprk_policyversion.sprk_ruletype` (local choice): docketing options

Today 100000000-100000016 (Threshold … Discount, `RuleType.cs:35-110`).

| Value | Label | Domain | R1 use |
|---|---|---|---|
| 100000017 | DeadlineFamily | Docketing | None in R1 (org rules are R2). Reserved now (Q4) |
| 100000018 | Watch | Docketing | Same |
| 100000019 | CycleSchedule | Docketing | Same |
| 100000020 | FieldDerivation | Docketing | Same |
| 100000021 | Notice | Docketing | Same |
| 100000022 | DocketingSettings | Docketing | **System type** (precedent: `SubmissionIntegrity` 100000014): the settings row. Never authorable as a rule, never evaluated as a predicate |

**Code (task 302)**: `RuleDomain.Docketing` added to the enum; the six `RuleType` members added and mapped to `RuleDomain.Docketing` in `RuleDomains.DomainOf`; the test that pins every member's domain extended. `PolicyVersionValidator` needs **no change**: a Docketing type is already refused on every Ontology and Billing save and evaluation path (`PolicyVersionValidator.cs:668-685`: `RuleTypeWrongDomain` when a domain is expected, otherwise `RuleTypeUnsupported`). Docketing rows are validated by the docketing settings service (task 418) against `content/docketing/schema/settings.schema.json`.

### 4.4 Domain helpers (task 302, code only)

- `RuleDomains.AddDomainFilter(QueryExpression query, int domain)` and `RuleDomains.IsDomainRow(Entity row, int domain)`. Equality, top-level condition, fail closed on an empty value or a wrong type: the shape of `AddBillingFilter` / `IsBillingRow`. **The engine's reader takes the domain from its pack, so a second engine domain (to-do rules, TF-1 to TF-3 in `notes/todo-rules-fit.md`) needs a new `sprk_policydomain` value, not a new helper.**
- `AddOntologyPolicyAllowlist`, `IsOntologyPolicy`, `AddBillingFilter`, `IsBillingRow` and the closable-on-retirement pair are **unchanged**. The allowlist already excludes 100000002 and any later value.
- Comments that say "reserved" are updated: `RuleDomain.cs:26-27`, `:124`; `PolicyRuleDomains.cs:7`; `PolicyLiveRead.cs:78`.

### 4.5 Docketing settings rows on `sprk_policy` / `sprk_policyversion`

One tenant settings policy in R1: `sprk_policycode` = `DK-SETTINGS`. All docketing policy codes use the `DK-` prefix. `sprk_policycodekey` (`sprk_Policy/Entity.xml:1546-1558`) already makes codes unique across domains; the prefix only keeps a docketing code from taking a name an ontology author wants.

| Column | Docketing settings row |
|---|---|
| `sprk_domain` | Docketing (100000002) |
| `sprk_name`, `sprk_policycode`, `sprk_enabled`, `statecode`, `sprk_currentversion` | Used as today |
| `sprk_ruleset`, `sprk_matter`, `sprk_tenant`, `sprk_severity`, `sprk_worktype`, `sprk_shortname`, `sprk_countstowardsuppression` | Empty |
| `sprk_lane` (required), `sprk_subjecttype` (required), `sprk_priority` (required) | **Empty: domain-conditional** (Q6) |
| version `sprk_ruletype` | DocketingSettings (100000022) |
| version `sprk_rulebody` | The settings JSON (≤ 100,000 characters) |
| version `sprk_versionnumber`, `sprk_inforcefrom`, `sprk_inforceto`, `sprk_publishstate`, `sprk_name` | Used as today: the settings are versioned and effective-dated (design §14.1) |
| version `sprk_messagetemplate` (required), `sprk_proposedaction` (required), `sprk_shortheadline` (required) | **Empty: domain-conditional** (Q6) |
| version `sprk_procedureversion` | Never set (the validator refuses it on non-Billing versions, `PolicyVersionValidator.cs:255-267`) |

Required columns: `RequiredLevel = required` in the solution is ApplicationRequired, so Dataverse enforces it on forms only (`docs/data-model/sprk_ruleset.md`, `sprk_name` row). The BFF write path (one owner: the docketing settings service, task 418) leaves the six columns empty on Docketing rows. Empty is safe for every Signals reader because the domain filter drops the row first: `SignalReevaluationJob.cs:251-255` would otherwise throw on an empty lane.

Rule applicability (exclude a rule key, pin a release, enable by jurisdiction, IP type, rule type and practice group) and record scope live **in the settings body**, not in `sprk_procedureassignment` (§1 item 3, §6 L-1). Open for 303/418, not for the ontology owner: a per-right engine scope (design §14.2) does not belong in one JSON body at portfolio scale. It probably belongs on the IP right record (`spaarke-ip-module-r1`).

### 4.6 New table `sprk_rulesimulation` (Rule Simulation)

Not a policy table, but it references policy-store rows, so it is listed for agreement. User-owned; the owner is resolved like the other hard-deny tables (I-6 in `DATAVERSE-WRITE-PATH-ARCHITECTURE.md` §5); org-level read for the docketing administrator role only (task 700 deploy). Every column except `sprk_name` is BFF-write-only.

| Logical name | Type | Notes |
|---|---|---|
| `sprk_rulesimulationid` | Primary key | Deterministic from the run id |
| `sprk_name` | Text (200), primary name | e.g. "Impact of 2027.Q1.1" |
| `sprk_domain` | Choice, global `sprk_policydomain` | Docketing in R1; keeps the table open to a second domain (TF-1) |
| `sprk_kind` | Choice (local) | ReleaseApply 100000000 · CalendarChange 100000001 · SettingsChange 100000002 · RuleVersion 100000003 (R2) |
| `sprk_status` | Choice (local) | Queued 100000000 · Running 100000001 · Completed 100000002 · Failed 100000003 · Cancelled 100000004 |
| `sprk_processingjob` | Lookup → `sprk_processingjob` (RemoveLink) | The run record (task 401 run-record pattern) |
| `sprk_releasefrom` | Lookup → `sprk_ruleset` (RemoveLink) | The applied release compared from (empty for a first release) |
| `sprk_releaseto` | Lookup → `sprk_ruleset` (RemoveLink) | The candidate release |
| `sprk_settingsversion` | Lookup → `sprk_policyversion` (RemoveLink) | The settings version the run used |
| `sprk_createdcount`, `sprk_changedcount`, `sprk_supersededcount`, `sprk_unchangedcount`, `sprk_heldcount`, `sprk_errorcount` | Whole number | Report totals (design §13.4) |
| `sprk_reportfile` | Lookup → `sprk_storedfile` (RemoveLink) | The per-line JSON diff (a file, not rows) |
| `sprk_completedon` | Date and time (User Local) | |
| `sprk_createdbyperson` | Lookup → `systemuser` (RemoveLink) | Stamped by the BFF |

### 4.7 Outside the policy store (other owners; listed so nothing is missed)

| Change | Owner to agree | Task |
|---|---|---|
| `sprk_storedfile.sprk_ruleset` (Lookup → `sprk_ruleset`, RemoveLink), a fourth parent lookup | `sprk_storedfile` owner (ebilling-r1 file store; `StoredFileService` enforces one parent) | 302 or 304 |
| Global choice `sprk_storedfilepurpose`: **100000004 Rules release bundle** (parent `sprk_ruleset`), **100000005 Rules simulation report** (parent `sprk_rulesimulation`, which also needs a lookup on `sprk_storedfile`) | Same | Same |
| `sprk_event.sprk_source` Engine = 5 and the stamp columns | This project (task 300); onboarding agreed (`invariant-registry-contract.md` rev. 2) | 300 |

## 5. Reader inventory: every reader of `sprk_policy`, `sprk_ruleset` and `sprk_policyversion`

How it was found: Grep over `src/**` for the table names, entity-set names and the constants that hold them (`PolicyEntity`, `PolicyTable`, `VersionEntity`, `VersionTable`, `RuleSetEntity`, `RuleSetTable`, `PolicySet`, `PolicyEntitySet`, `VersionSet`, `VersionEntitySet`, `PolicyVersionSet`, `RuleSetSet`), and for every use of the `RuleDomains` helpers. Then each query site was read. Paths are under `src/server/api/Sprk.Bff.Api/` unless they start `CP/` (= `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/`).

**Docketing outcome key**: **X** = excluded by the query and re-checked per row; **N** = never reached, because the id comes from an already-filtered read, a deterministic billing id, or a Signal (the engine writes no `sprk_signal` rows); **H** = loaded on purpose across domains and harmless (reason given).

### 5.1 Signals / Ontology evaluators (ontology-owned)

| # | Reader (file:line) | Table | Purpose | Query filter | Row re-check | Docketing |
|---|---|---|---|---|---|---|
| S1 | `Services/Signals/PolicyScopeResolver.cs:148` (filter `:156`) | policy | Enabled policies that gate a communication | Ontology allowlist | `IsOntologyPolicy` `:159` | **X**. Already seeded with 100000002 in `tests/integration/seam/Signals/PolicyDomainAllowlistSeamTests.cs:41` |
| S2 | `Services/Signals/SignalReevaluationJob.cs:1519` (query built at `SignalClosureService.cs:522`, filter `:1530`) | policy | Nightly and event pass: enabled policies | Ontology allowlist | `IsOntologyPolicy` `:1534` | **X** |
| S3 | `Services/Signals/SignalReevaluationJob.cs:199` | policy | Re-evaluate one policy now (publish) | by id | `IsOntologyPolicy` `:200` (throws) | **X** (refused before any read or write) |
| S4 | `Services/Signals/SignalReevaluationJob.cs:259` | policyversion | Current version of an admitted policy | by id | via S3 | **N** |
| S5 | `Services/Signals/SignalClosureService.cs:265` (filter `:272`) | signal ⋈ policy | Not-in-force policies with open Signals | Closable allowlist (null, Ontology, Billing) on the join | join | **X** |
| S6 | `Services/Signals/SignalClosureService.cs:364` (filter `:370`) | signal ⋈ policy | Not-in-force policies with stored detail | Ontology allowlist on the join | join | **X** |
| S7 | `Services/Signals/SignalClosureService.cs:473` (filter `:478`/`:479`) | policy | Off / Inactive policies | Closable or Ontology allowlist | `:483` | **X** |
| S8 | `Services/Signals/SignalClosureService.cs:680` | policy | Every policy code, for the deleted-policy close | **none, deliberate** (`:679`: billing depends on it) | none | **H**: only codes are read, to tell a deleted policy from a live one. Docketing codes are unique across domains (alternate key) and name no Signal |
| S9 | `Services/Signals/SignalClosureService.cs:94` | policy | Retire close (wired at `Infrastructure/DI/SignalsModule.cs:169` for the ontology admin route) | by id | none | **N**: the admin route reads Ontology-only first |
| S10 | `Services/Signals/SignalSuppressionService.cs:936`, `:1182` | policy | Code, lane and suppression flag of a Signal's policy | by id from `sprk_signal.sprk_policy` | none | **N** |
| S11 | `Services/Signals/SignalReadService.cs:1041` | policy | Short name, work type and severity for Signal rows | by ids from Signals | none | **N** |
| S12 | `Services/Signals/DecisionCommitFollowUps.cs:113` | policy | Code of a dismissed Signal's policy | by id from Signals | none | **N** |
| S13 | `Services/Signals/DecisionRecordWriter.cs:2742` | policyversion | Does a cited version exist | by id | none | **H**: existence only. Note: `IsBillingRow` at `:2381` is a private Decision Record action-code check, **not** a `sprk_domain` check |
| S14 | `Services/Signals/Actions/DecisionPlanService.cs:90` | policyversion | Decide-lane plan of a Signal's version | by id | none | **N** today. **Watch (U-01)**: a docketing `decision` close through `DecisionCommitService` must not pass a docketing policy-version id here unless that row carries a valid `sprk_decisionplan` |

### 5.2 Ontology admin (ontology-owned, runs as the caller)

| # | Reader | Table | Query filter | Re-check | Docketing |
|---|---|---|---|---|---|
| O1 | `Services/Ontology/OntologyAdminRulesService.cs:187` (list), `:511` (by id); `OntologyOnly()` `:176` | policy | null or Ontology | — | **X** |
| O2 | `Services/Ontology/OntologyAdminRulesService.cs:204`, `:245` | policyversion | by ids / parent of an admitted policy | — | **N** |
| O3 | `Services/Ontology/OntologyAdminAuthoringService.cs:2150-2151` (`ReadPolicyAsync`) | policy | `OntologyDomain.Filter` `:239` | `Admits` `:2160` | **X** (uniform 404) |
| O4 | `Services/Ontology/OntologyAdminAuthoringService.cs:998` | policy | code + Ontology filter | — | **X**. A Docketing holder of the same code surfaces as the create's key conflict (`:996`), failing closed |
| O5 | `Services/Ontology/OntologyAdminAuthoringService.cs:1457`, `:1480`, `:1553`, `:2191` | policy / policyversion | by id of an admitted policy | — | **N** |
| O6 | `Services/Ontology/OntologyAdminClassificationService.cs:657` (policies), `:665` (versions) | policy, policyversion | **none, deliberate** ("every version of every policy … whatever its … domain", `:651-652`) | — | **H**: scans rule bodies for classification category ids or names, to show where a category is used. A docketing body names no ontology category. Cost: one more settings row per tenant |

### 5.3 Billing (ebilling-owned; `Services/Signals/Billing/**` sits under the ontology folder)

| # | Reader | Table | Query filter | Re-check | Docketing |
|---|---|---|---|---|---|
| B1 | `Services/Signals/Billing/BillingFactLoader.cs:473` (filter `:478`) / `:525` (filter `:532`) / `:552` | ruleset / policy / policyversion | Billing filter; versions by billing policy ids | `IsBillingRow` `:500`, `:538` | **X** |
| B2 | `Services/Signals/Billing/ProcedureResolver.cs:1146` (`:1151`), `:1172` (`:1180`), `:1215` (`:1222`), `:1266` | ruleset, ruleset, policy, policyversion | Billing filter; versions by billing policy ids | `:1156`, `:1193`, `:1230` | **X** |
| B3 | `Services/Signals/Billing/ProcedureResolver.cs:1042` (filter `:1049`) | procedure | `sprk_area` = Billing | — | **X** |
| B4 | `Services/Finance/RuleSetService.cs:544`/`:545`, `:2899`/`:2901`, `:2975`/`:2976`, `:3603`/`:3609`, `:3751`; `PolicyQuery` `:3614-3619` (used at `:559`, `:1309`, `:1750`, `:2918`, `:3363`, `:3464`, `:3628`) | ruleset, policy | Billing filter | `:555`, `:566`, `:1318`, `:1757`, `:2904`, `:2920`, `:2968`, `:3364`, `:3465`, `:3611`, `:3635`, `:3754` | **X** |
| B5 | `Services/Finance/RuleSetService.cs:1142`, `:1151`, `:1324`, `:1775`, `:2725`, `:2746`, `:3351`, `:3452`, `:3649` | policy, policyversion | by ids from a billing plan or billing policies; `:3351`/`:3452` then pass through the billing-filtered `PolicyQuery` | — | **N** |
| B6 | `Services/Finance/Submission/InvoiceSubmissionAfterSteps.cs:1357` (filter `:1363`), `:1392` | policy, policyversion | Billing filter; versions of that policy | `:1367` | **X** |
| B7 | `Services/Finance/FirmFindingsProjection.cs:857`, `:875`; `:703` | policyversion, policy; ruleset | by ids from findings; set ids from billing rules | `IsBillingRow` `:893` | **X** / **N** |
| B8 | `Services/Finance/Procedures/ProcedureAssignmentService.cs:2462` (filter `:2471`) | policy | Billing filter | `:2472`, `:2485`, `:1572` | **X** |
| B9 | `Services/Finance/Procedures/ProcedureAssignmentService.cs:1016`, `:1581`, `:1593`, `:1857`, `:2142`, `:2156`, `:2481`, `:2547` | policy, policyversion, ruleset | by a billing current-version id or a deterministic record-rule / record-set id (`RecordRulePolicyIdFor`, `RecordRuleSetIdFor`) | `:1572`, `:1858-1861`, `:2149` | **N** |
| B10 | `Services/Finance/Procedures/ProcedureService.cs:1281` | policyversion | by billing Procedure Version ids + Published | — | **N**: a non-Billing version cannot link a Procedure Version (`PolicyVersionValidator.cs:255-267`) |
| B11 | `Services/Finance/Procedures/RecordProcedureReadService.cs:1679`, `:1683` | policy, policyversion | by ids from billing override rows | — | **N** (also see L-1) |
| B12 | `Services/Finance/BillingGuidelinesService.cs:138` | ruleset | by set ids of billing rules | — | **N** |
| B13 | `Services/Finance/InvoiceAdjustmentService.cs:426` | ruleset | by set ids from billing adjustments (names only) | — | **N** |
| B14 | `Services/Signals/Billing/BillingFirmReasonReplay.cs:88`, `:101`, `:106` | policyversion, policy, ruleset | by ids from a billing finding | — | **N** (if reached: no firm description, returns null) |
| B15 | `Services/Signals/Billing/ProcedureResolver.cs:964` (`ReadOverridesAsync`) | **procedureassignment** | **none** (state + chain only) | throws on unknown shape `:991-1010` | **Not a policy reader, but a hazard**: see L-1 |

### 5.4 Not rule readers (table names in registries, privilege checks, provisioning)

- **Access and lineage registries** (decide owner, isolation and family; never evaluate a rule): `Services/Access/SecureChildLineage.cs:322-336` (policy, policyversion and ruleset are `HardDeny` for external users), `Services/Dataverse/ParentLineage.cs:1417-1418`, `Services/Dataverse/RecordFamilyEdges.cs:305-306`, `Services/Dataverse/RecordFamilyReader.cs:186`, `:219`, `Services/Dataverse/RecordOwnershipResolver.cs:2292-2374`, `Services/Dataverse/RecordCreatorPerson.cs:120-127`, `Services/Access/ExternalTeamShareSynchronizer.cs:282`, `Infrastructure/Dataverse/SecureBuRoleDepthAssertion.cs:114-116`. Docketing rows fall under the same hard-deny owner rule (I-6): no change.
- **Privilege checks** on ids from billing reads: `Api/Finance/RuleSetEndpoints.cs:287`, `:475`; `Api/Finance/ProcedureAssignmentEndpoints.cs:419`; `Api/Finance/BillingAdminAuthorization.cs` (privilege names only).
- **Decision catalog lookups**: `Services/Signals/Actions/DecisionActionCatalog.cs:551`, `:662` name a lookup table; `DecisionLookupSearch.cs:192-193` searches neither policy table.
- **Control plane** (seeds and verifies Ontology policies by known ids; refuses or reports any other domain): `CP/AppConfigSeed/DataverseWebApiPolicySeeder.cs:636`, `:639` (re-check `:333`, `:552`); `CP/E2EAcceptance/PolicyConfigurationVerifier.cs:216`, `:246`, `:328` (re-check `:294`, a domain-collision finding); `CP/AppConfigSeed/PolicyComparison.cs:192`; `CP/AppConfigSeed/PolicyLiveRead.cs:60`. **X**.
- **Operator scripts**: `scripts/Apply-DoLanePolicies.ps1:260` (by id, domain refusal `:265-278`), `scripts/ebilling/Get-EbillingLegacyRuleOverlap.ps1:96-97` (Billing filter), `scripts/Load-DemoSampleData.ps1:737` and `scripts/ebilling/Seed-BillingSystemPolicy.ps1` (by code `BILL-SYSTEM-SUBMISSION`). **X** / **N**.
- **Clients**: no direct `Xrm.WebApi` read of these tables in `src/client/**` or `src/solutions/**` (`*.ts`, `*.tsx`). The RuleReview code page reads through `RuleSetService` (billing filter).
- **Model-driven views** (UI, not evaluation): none of the 7 `sprk_policy` views and 6 of the 7 `sprk_ruleset` views reference `sprk_domain`, so Docketing manifest and settings rows **will be listed** in the Spaarke Administration app's Policy and Rule Set views (Q8).

## 6. Reader isolation: approach and findings

**Approach (Path C, ADR tension row 5).**
1. **No change to any Signals, Ontology-admin or Billing reader.** All of them already exclude 100000002 (§5). The allowlist design (`RuleDomain.cs:25-27`) made this so.
2. **The engine's own readers** (release-manifest load, settings load) use `AddDomainFilter(query, Docketing)` + `IsDomainRow` (§4.4) and never `IsOntologyPolicy`.
3. **Task 302 proves it with tests**, one per filtered reader family, each seeding a Docketing row (an `OptionSetValue(100000002)` policy, an Official `sprk_ruleset` row and a `DocketingSettings` version), each with a seeding proof (remove the filter → the test fails): S1 (exists), S2, S3, S7, O1/O3, B1, B2, B4 (`PolicyQuery`), B6, B8. Plus the parity test extended with `PolicyDomainDocketing`. File: `tests/unit/Sprk.Bff.Api.Tests/Services/Signals/ReaderIsolationTests.cs` (302 brief; check it against the ADR-038 KEEP paths at 302, because `tests/unit/domain/**` compiles into `Sprk.Bff.Api.Tests` and the seam precedent lives in `tests/integration/seam/Signals/`).

**Findings.**
- **L-1 (design constraint, not a code change)**: `ProcedureResolver.ReadOverridesAsync` (`ProcedureResolver.cs:964`) reads every active `sprk_procedureassignment` row on an invoice's record chain, with no domain filter, and throws `ProcedureResolutionFaultException` for any row naming neither or both of a Procedure and a rule, or carrying an unknown mode (`:991-1010`). A docketing settings or exclude row there would fault billing resolution for every invoice on that matter. A billing-shaped docketing Exclude row would also show as an orphan in the billing record-procedures panel (`RecordProcedureReadService.cs:1662-1683`). **Rule: docketing writes no `sprk_procedureassignment` rows; overrides live in the settings body (§4.5).** If R2 org rules want record-level overrides, that is a new decision (filter the reader by the Procedure's `sprk_area` through a join, or a separate table), made then with the owner.
- **L-2 (cross-domain by design, harmless)**: S8 and O6 read every domain on purpose. Docketing rows add a few rows to their reads and change nothing.
- **L-3 (writes outside the product, WP-5)**: `sprk_domain` on `sprk_policy` and `sprk_ruleset` is not field-secured. An administrator can change it in the model-driven app and move a row between domains. A Docketing settings row moved to Ontology would be loaded by S2 and fail that night's run on its empty lane (`SignalReevaluationJob.cs:251-255`): visible, fails closed, and the same exposure Billing rows have today. Proposed: make `sprk_domain` BFF-write-only on both tables (Q8). This is the owner's column, so it is a question, not a change.
- **L-4 (docs, out of scope, reported)**: `docs/data-model/sprk_ruleset.md` "Reader impact (for task 070)" still says the Signals readers select every enabled policy "regardless of subject or domain". Task 070 added the allowlist (S1, S2), so the paragraph contradicts the code. Design §5.1 bullet 2 also says the billing readers use `AddOntologyPolicyAllowlist`; they use `AddBillingFilter`. Both are doc drift (the doc owners are ebilling for the first, this project for the second). Fix in 302 when the doc is updated (302 already modifies `sprk_ruleset.md`).

## 7. D-27 / D-63 Path A: the position for task 305

**What D-27 and D-63 say** (ontology `notes/decisions.md:65`, `:106`): the Do lane, Reschedule and the Daily Briefing use `sprk_duedate` always; `sprk_finalduedate` is informational everywhere and decides nothing on an ontology surface.

**What the code does today.**
- The user due-date route `PATCH /api/v1/events/{id}/due-assignee` (`Api/Events/EventDueAssigneeWrite.cs`) cannot name it: the request is `(DueDate, AssigneeContactId)` only (`:14`), and the write list excludes it (`:49-51`). The Do-lane executors never name it. Pinned by `tests/unit/domain/Signals/DecisionActionExecutorsTests.cs:1911` (`NoExecutor_EverNamesFinalDueDate`) and `:518`, `:536` (Reschedule).
- Other BFF writers already exist and are not "the user due-date route": create through `IActionSeam` → `TaskActionCore.cs:208-209` (the U-01 Auto-intent path), and one update in `Services/Communication/CommunicationCreateTaskApplyService.cs:714` (human-supplied at apply).

**The agreement asked for (exact text):**
> The rules engine may write `sprk_finalduedate` (the statutory bar) on a Task that carries the engine stamps (`sprk_source` = Engine, rule key, rule version, release, content hash). It does so only through the engine route: the create through `IActionSeam` (U-01) and task 305's `EngineEventWriter` for recalculation. On a Task a person has edited or accepted, a change is written as a held change, never an overwrite (FR-17). The user due-date route and the Do-lane executors keep never naming `sprk_finalduedate`, and `DecisionActionExecutorsTests.cs:518`, `:536` and `:1911` stay unchanged and green. D-27 and D-63 are unchanged for every ontology surface: every engine Task also gets `sprk_duedate` (the docket date that the Do lane, Reschedule and the Briefing use), so engine Tasks surface like any other, and `sprk_finalduedate` stays informational there. A user can reschedule the docket date but cannot move the bar through any user route.

**For task 305**:
- Acceptance 3 ("a user-route update of `sprk_finalduedate` is still refused") is met by keeping `UpdateEventDueAssigneeRequest` without the field and the three tests above green. It needs no new refusal code.
- Acceptance 4 is the engine route only.
- The two existing writers (`TaskActionCore`, `CommunicationCreateTaskApplyService`) are untouched.
- Showing the bar in the Briefing or a list is out of R1 (task 010 D4).
- **Open (Q9b)**: the engine's own miss detection and reminders read the bar on engine-stamped Tasks. Does the owner count that as "deciding" under D-63? The recommended answer is no: it is engine-internal, filtered to `sprk_source` = Engine, and no ontology surface changes.

## 8. Terminology (component model §3 owns it)

Asked to be added to §3, or renamed:
- **Official** (a `sprk_ruleset` scope);
- **release** / **release bundle** / **release manifest**;
- **outcome plan**;
- **deadline family**;
- **watch**;
- **held change**;
- **assurance tier** (migrated draft / verified).

Also, in §3's "Rule set" row, change "billing only" to "billing rule sets, and the release manifest of an engine domain (scope Official)".

**Collisions to resolve:**
- **Action.** In docketing, an Action is a recorded event (an office action mailed, a response filed) identified by an Action type code. In §3 and ADR-039, an **Action** is a shipped capability. Recommendation: say "docketing Action" or "Action type code" wherever both could be meant, and never "Action" alone in shared docs.
- **Override.** §3 forbids a bare "Override". Design §5.4's "matter override (reason required)" becomes **"manual value (with reason)"**, which matches design §14.1 "manual values win".

## 9. Sign-off checklist for the ontology owner (U-06)

One line per U-06 item (spec line 16, line 317 and U-06 at line 371), then the D-27/D-63 Path A item. Answer each with Agree, Agree with change, or Reject.

| # | Item | Proposal | Ref | Answer |
|---|---|---|---|---|
| U-06.1 | Docketing domain in both lists | `RuleDomain.Docketing`; `PolicyDomainDocketing = 100000002` in `RuleDomain.cs` and `PolicyRuleDomains.cs`; parity test extended; the allowlist unchanged | §2, §4.1, §4.4 | pending |
| U-06.2 | Docketing rule-type options | `sprk_ruletype` 100000017-100000022 (5 rule types reserved for R2, plus the system type `DocketingSettings`), all mapped to `RuleDomain.Docketing` | §4.3 | pending |
| U-06.3 | Scope Official | `sprk_ruleset.sprk_scope` = 100000004 Official, Docketing-only, no firm, record or Procedure lookups | §4.2 | pending |
| U-06.4 | Record-time (release) columns | `sprk_releaseid`, `sprk_versionlabel`, `sprk_contenthash`, `sprk_schemaversion`, `sprk_appliedon`, `sprk_appliedby` on `sprk_ruleset`, BFF-write-only; reuse `sprk_effectivefrom` and `statuscode` | §4.2 | pending |
| U-06.5 | Domain-conditional required columns | On Docketing rows the BFF leaves `sprk_lane`, `sprk_subjecttype`, `sprk_priority`, `sprk_messagetemplate`, `sprk_proposedaction` and `sprk_shortheadline` empty; no filler values | §4.5 | pending |
| U-06.6 | Reader isolation | No reader code change; engine readers use an equality domain filter; task 302 adds isolation tests with seeding proofs; docketing writes no `sprk_procedureassignment` rows (L-1) | §5, §6 | pending |
| U-06.7 | Docketing settings as policy rows | One `DK-SETTINGS` Docketing policy, versioned, rule type `DocketingSettings`, body = settings JSON | §4.5 | pending |
| U-06.8 | `sprk_rulesimulation` | New table with lookups to `sprk_ruleset`, `sprk_policyversion`, `sprk_processingjob` and `sprk_storedfile` | §4.6 | pending |
| U-06.9 | Terminology | The §8 additions, the "Rule set" row change, and the two collisions | §8 | pending |
| D-27/D-63 | Path A | The §7 agreement text, plus Q9b | §7 | pending |

## 10. Sign-off result

**APPROVED by the owner 2026-12-09** (chat, rules-engine-r1 session: "Approve U-06"), with the reviewers' conditions as recorded in §10.1 (ontology-r1: Q4 narrowed to DocketingSettings 100000022 only in R1, 100000017–21 reserved in a comment; Q8(a) field-secured `sprk_domain` withdrawn, L-3 accepted; isolation tests beside the Signals seam tests; 302 PR to ontology-r1; Q5 conditions; Q9b engine-path reminders only; "rules release" wording), §10.2 (uac-r2 `sprk_rulesimulation` conditions) and §10.3 (ebilling-r1: own namespace GUID, read grant, fail-closed hash, ArchTest for no `sprk_procedureassignment` writes, storedfile purposes 100000005/6). Every item in §9 is answered "Agree, with the recorded conditions". Original request written 2026-12-08 (this note: §9 checklist, §11 questions). It goes to the ontology owner through the rules-engine main session; this task sent no message itself. **No agreement has been given.** When the answers arrive, record them in §9's Answer column with the date and the person, and update U-06 in `spec.md` (the main session does this). Escalate if the owner rejects Official scope (POML trigger).

### 10.1 Technical review by the ontology-r1 session (2026-12-08) — review input, NOT the owner's sign-off

The session checked against origin/master 8ac3a23122: agree on 9 of 11, reject Q8(a) as written, narrow Q4.

| Q | Review position | What changes here |
|---|---|---|
| Q1 Domain | Agree. `DomainOf`'s `_` arm throws, so every new member must be mapped. `BillingRuleCatalogueTests.cs:112` pins `Enum.GetValues<RuleType>()` count = 17: update it in the same PR. Leave `AddOntologyPolicyAllowlist` / `IsOntologyPolicy` / `IsClosableOnRetirement` untouched. | Task 302 constraint |
| Q2 Official scope | No Signals objection; §3 wording change agreed. `sprk_ruleset` and its `sprk_scope` choice belong to **ebilling-r1**, which must agree the option. | ebilling-r1 review needed |
| Q3 Release columns | No ontology reader affected; ebilling-r1 owns the table; a deterministic id instead of an alternate key is fine. | ebilling-r1 review needed |
| Q4 Rule types | **Narrowed:** R1 adds only 100000022 DocketingSettings. Record 100000017–21 as reserved in a `RuleType.cs` comment and here; add them in R2. | §4 proposal narrowed; task 302 constraint |
| Q5 Settings as policy | Agree, with conditions: (a) the docketing service owns `sprk_currentversion` / `sprk_inforceto` on DK- rows and states its rule (D-14 is Ontology-only); (b) component model §4.11 gets one line on system rule types; (c) DK- prefix agreed. | Task 303 constraint; §4.11 line in the terminology PR |
| Q6 Required columns empty | Agree: empty, no filler. | — |
| Q7 Isolation | Agree; L-1 needs **ebilling-r1** confirmation (ProcedureResolver is ebilling code). Isolation tests go next to `tests/integration/seam/Signals/PolicyDomainAllowlistSeamTests.cs`, not a new unit file. Send the 302 PR to ontology-r1 (it touches `Services/Signals/**`). | Task 302 constraint |
| Q8(a) Field-secure `sprk_domain` | **Rejected as written.** A secured column reads as null without the grant, and `IsOntologyPolicy` reads null as Ontology: fail-open. The exposure is already closed twice (empty lane fails at `SignalReevaluationJob.cs:254`; DocketingSettings refused as RuleTypeUnsupported). Accept L-3 as a known limit, as Billing does. Correction: L-3 fails that one policy and marks the run unsuccessful; the other policies still evaluate. The same null-read caution applies to field-secured `sprk_ruleset` release columns: the engine identity must hold the read grant. | Q8(a) withdrawn; task 302 constraint |
| Q8(b) Views | Leave them in R1. | — |
| Q9 Path A | Agree as written. Q9b agreed on one condition: engine reminders never go through the ontology notification playbooks or the due-soon step (D-73); engine path only. | Task 305 constraint |
| Q10 `sprk_rulesimulation` | No objection. Owner/lineage registration (I-6 hard-deny) is **uac-r2**'s call; storedfile lookups are **ebilling-r1**'s. | Task 303 constraint |
| Q11 Terminology | Agree on "docketing Action" / "Action type code" and "manual value (with reason)". New collision: D-240 uses "release" for an onboarding import batch, so say **"rules release" / "release bundle"**, never bare "release", in shared docs. The §3 edit is a PR to the component model, reviewed by ontology-r1. | Terminology rule for all shared docs |

Also raised:
- data-onboarding's MigrationGuard (D-240) must exclude only `sprk_source` = 4, so Engine (5) Tasks surface in the Do lane. ontology-r1 will check its PR.
- `AssignTaskNotifier` skips only Migration, so engine-created Tasks with an assignee will send the assign email. **Owner decision (new U-21).**

### 10.2 uac-r2 review of `sprk_rulesimulation` (2026-12-08) — review input

Not a secure-family table, **provided** (a) `sprk_settingsversion` names only an org-level policy version (a matter-scoped version is that matter's content; the BFF refuses it; the lookup is a citation, not a filing parent) and (b) the report file omits lines for events in effectively secure matters (unknown counts as secure); counts carry them only as one unidentified aggregate, or exclude them (owner call, U-22). Owner: UserOwned via `ResolveOwnerAsync` with no parents. Writer-only in `RecordTableRules` (GenericCreateRefused; all columns but `sprk_name` writer-only). Docketing admin: org-depth Read only. No census, lineage or secure-role entries; nothing in access inheritance. Folded into tasks 303, 414 and 305 (engine-created `sprk_event` rows are Routed census children; stamps refused on the onboarding bulk path; #3907 textual merge expected).

### 10.3 ebilling-r1 review (2026-12-08) — review input

1 **Official scope: agree.** Every billing reader filters on the Billing domain first; unknown scopes degrade or refuse, never throw. 302 must add 100000004 to `Deploy-EbillingProcedureSchema.ps1` verify (:1475-1480) and `Assert-ScopeOptionsIntact` (:933). New field-secured columns go in our own field-security profile, not ebilling's pair (P9). 2 **Release columns: agree with conditions.** (a) Our own namespace GUID, never `ProcedureAssignmentService.RowIdNamespace`. (b) The engine read identity holds the read grant; the content hash fails closed on a null. (c) No billing reader picks the rows up. Views: none filters on domain, so an Official set is pickable in the Rule Set lookup; billing readers then drop the rule (fails closed, silently). Accepted as a known limit like L-3. 3 **L-1: agree,** safe. Keep "docketing writes no `sprk_procedureassignment` rows" and enforce it with an ArchTest in 302. 4 **`sprk_storedfile`: change.** Purpose 100000004 is data-onboarding's Import report, so use 100000005 Rules release bundle and 100000006 Rules simulation report. Two parent lookups (`sprk_ruleset`, `sprk_rulesimulation`), registered in every StoredFileContracts / reconcile-job site. Labels go in `$PurposeChoice`; container changes in bicep, role script and tests (dev provisioning with owner OK). Writes only through StoredFileService, with the approving user as acting user. Readers need parent Read. The Servable wait. Lifecycle rules merged into the single policy. Folded into tasks 302, 303, 201 and 210.

### 10.4 ebilling-r1 review of the 302/303 implementation (2026-12-09)

AGREE on 541233783d (302) and eabe25620b (303), no changes in their files: Official accepted, never inserted or required (procedure-schema Pester 98/0); RuleSetService publish refuses scopes other than ClientDefault/Firm and ProcedureAssignmentService reads only Record/FirmRecord, so Official rows are inert for billing; the sprk_ruleset.md reader-impact rewrite is accurate; the stored-file script, fake and test are correct (76/0 in a full checkout). Notes taken: (1) script order on DEV, folded into task 700; (2) the BFF StoredFileSchema must learn purposes 100000005/6 and the two parent lookups, and the finance file-content GET must refuse them, before reconcile is enabled: added to task 210, change goes to ebilling-r1 for review; (3) the procedure-assignment ArchTest is statement-level (a constant declared in another statement escapes): known limit, recorded in its remarks.

Still needed for sign-off (historical): the owner's decision on U-06, plus ebilling-r1 (Q2, Q3, Q7 L-1, Q10 storedfile) and uac-r2 (Q10 I-6).

## 11. Questions for the ontology owner (exact wording to relay)

1. **Q1 Domain.** May we add `RuleDomain.Docketing` and the constant `PolicyDomainDocketing = 100000002` to `Services/Signals/RuleDomain.cs` and to the control-plane port `PolicyRuleDomains.cs`, and add it to `PolicyRuleDomainsParityTests.SharedConstants`, leaving `AddOntologyPolicyAllowlist` / `IsOntologyPolicy` exactly as they are?
2. **Q2 Official scope.** May `sprk_ruleset.sprk_scope` gain **Official = 100000004**, used only on Docketing release-manifest rows (one per imported release, no firm, record or Procedure lookup)? And may §3's "Rule set — billing only" become "billing rule sets, and the release manifest of an engine domain (scope Official)"?
3. **Q3 Release columns.** Do you accept the six `sprk_ruleset` columns in §4.2 (`sprk_releaseid`, `sprk_versionlabel`, `sprk_contenthash`, `sprk_schemaversion`, `sprk_appliedon`, `sprk_appliedby`), all BFF-write-only, with record time = `sprk_appliedon` and a deterministic row id instead of an alternate key?
4. **Q4 Rule types.** May `sprk_ruletype` gain 100000017 DeadlineFamily, 100000018 Watch, 100000019 CycleSchedule, 100000020 FieldDerivation and 100000021 Notice **now** (reserved; organization rules ship in R2), or do you want them added only in R2? 100000022 DocketingSettings is needed in R1 either way (see Q5).
5. **Q5 Settings as policy rows.** Component model §4.11 says a Policy is a predicate. The docketing settings (profile, toggles, rule applicability, field write control, horizon, reminder defaults, kill switches) are configuration, not a predicate. We propose to store them as one Docketing-domain policy (`DK-SETTINGS`) with a **system** rule type `DocketingSettings` (precedent: `SubmissionIntegrity`, never authorable and never evaluated), to reuse versioning, effective dates, publish and audit. Do you accept this, or do you want a dedicated settings table instead (a new table needing its own §11 justification)? Also: may every docketing policy code use the `DK-` prefix?
6. **Q6 Required columns.** On Docketing rows, may the BFF write path leave `sprk_policy.sprk_lane`, `sprk_subjecttype` and `sprk_priority`, and `sprk_policyversion.sprk_messagetemplate`, `sprk_proposedaction` and `sprk_shortheadline` empty? They stay ApplicationRequired in metadata, so a Docketing row opened and saved in the model-driven form would ask for them. Or do you prefer fixed filler values (the billing precedent)?
7. **Q7 Isolation.** Do you agree that no Ontology, Signals or Billing reader needs a change (§5), that task 302 adds isolation tests with seeding proofs instead, and that docketing never writes `sprk_procedureassignment` rows, because `ProcedureResolver.ReadOverridesAsync` (`ProcedureResolver.cs:964`) has no domain filter and throws on shapes billing never writes?
8. **Q8 Admin exposure.** (a) Should `sprk_domain` on `sprk_policy` and `sprk_ruleset` become BFF-write-only (field security), so a model-driven edit cannot move a row between domains (L-3)? (b) Docketing manifest and settings rows will appear in the existing Policy and Rule Set views, none of which filter by domain. Leave them, or add Docketing-free views?
9. **Q9 D-27/D-63 Path A.** Do you agree the §7 text exactly? **Q9b**: may the engine's own miss detection and reminders read `sprk_finalduedate` on engine-stamped Tasks (`sprk_source` = Engine) without that counting as "deciding" under D-63? No ontology surface (Do lane, Reschedule, Briefing, VisualHost, notifications) would change.
10. **Q10 `sprk_rulesimulation`.** Do you accept the new table in §4.6, which looks up `sprk_ruleset` (release from and to) and `sprk_policyversion` (settings version)?
11. **Q11 Terminology.** Do you accept the §8 additions, "docketing Action" / "Action type code" for the docketing trigger event, and "manual value (with reason)" instead of "matter override"?

## 12. Consequences for dependent tasks, and deviations

- **302**: reader work is tests only. The listed "modify each Signals or Billing reader found by 009 (domain filter only)" is **not needed**: no reader lacks a filter. Code edits: `RuleDomain.cs`, `PolicyRuleDomains.cs`, `PolicyLiveRead.cs:78` (label), the `RuleType` members and `DomainOf`, and the helpers in §4.4. Also fix L-4 in `docs/data-model/sprk_ruleset.md`.
- **303**: settings are policy rows (as its brief assumes), **with no `sprk_procedureassignment` rows** (L-1). Its "escalate if 009 put settings somewhere other than the policy store" does not fire, unless the owner answers Q5 with "a dedicated table".
- **305**: §7. The user-route refusal is the existing three tests, unchanged.
- **Deviation from design §5.1** ("`sprk_procedureassignment`-style overrides"): R1 overrides live in the settings body. The "-style" wording allowed this; recorded here as the decision basis.
- **Not done**: live DEV checks (Dataverse MCP `read_query` refused). Before 302 deploys, confirm on DEV that `sprk_policydomain` 100000002 exists with label "Docketing", and count existing `sprk_policy` / `sprk_ruleset` rows by domain.
