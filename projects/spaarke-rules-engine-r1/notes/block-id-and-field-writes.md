# Block id (U-09) and field-write inventory (U-05)

> Task 010, spaarke-rules-engine-r1. Written 2026-12-08. Analysis only: no code, schema or solution change was made.
> Serves FR-05, FR-17, FR-40 and design §5.2, §8.1, §14.1. Consumed by tasks 300 (columns script), 403/404 (executor, `UpdateField`) and 413 (recalculation).
> Every writer below was found by Grep over `src/server` (and `src/client`, `src/dataverse`), not assumed. Paths are relative to `src/server/api/Sprk.Bff.Api/` unless they start with `src/`.

## 1. Summary

| Question | Result |
|---|---|
| **U-09 block id** | **Recommend a block-id column on `sprk_event`** (`sprk_blockid`, text). Do not use `sprk_EventSet`. Status: **decided by this task as a recommendation; the owner may overrule.** Task 300 can proceed on it. |
| **U-05 trust order** | **Proposal only; the owner decides.** Question in §6. Task 404 implements the proposal behind a setting if the owner has not answered. |
| **Multi-owner fields (ADR-002)** | **Two found, pre-existing** (§7): the status triple (`statuscode`, `statecode`, `sprk_completeddate`) and `sprk_duedate`. Per the task's escalation trigger the proposal for these fields is STOPPED until the operator resolves them. |
| **Provenance** | **No per-field provenance exists on `sprk_event` today.** Only row-level facts exist. This hits task 404's "provenance cannot be determined" trigger and needs a decision in task 300 (§5). |
| **Not verified** | Live row counts for `sprk_eventset` (the Dataverse MCP `read_query` returned "not entitled"). Everything else is from code and solution XML. |

## 2. Block id decision (U-09)

### 2.1 What blocks need (design §6.2, §8.1)

From design §6.2 "Task blocks": one row per member, every member its own `sprk_event`, **stamped with the block id, closure group and creating rule**. A member closed by its block keeps a **link to the member or Action that closed it**. The block is "the family instance". Lists may show a block as one expandable row. Undo reopens the members a completion closed.

Every one of those facts is member-level (block id, member key, closure group, closed-by link, creating Action, rule stamp). Nothing in §6.2 needs state that lives on the block itself. "Block open or closed" is derived (any member open).

### 2.2 What `sprk_EventSet` is today

Source: `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_EventSet/Entity.xml` and `.../Other/Relationships/sprk_EventSet.xml`.

- Columns: `sprk_eventsetid`, `sprk_eventsetname`, `sprk_parameters` (ntext), `statecode`/`statuscode`, the standard owner and system columns. **User-owned.** Nothing else.
- Related: `sprk_event.sprk_eventset` lookup (relationship `sprk_event_EventSet_n1`, `Entities/sprk_Event/Entity.xml:2108-2111`), audited, optional.
- **No `sprk_eventsetmember` table exists in the solution**, although `projects/x-events-and-workflow-automation-r1/design.md:170` and `notes/codebase-seams-inventory.md:25` say it does.
- **No code reads or writes it**: zero hits for `eventset` in `src/server/**/*.cs` and `src/solutions/**/*.{ts,tsx}`. The only server hits are an unrelated `EventSet = "sprk_events"` constant.
- The owning design (`projects/x-events-and-workflow-automation-r1/design.md:115,170-172`) says the table is deferred to a Workflow Engine project and "should not be populated in Phase 1". Its semantics (sets completed/cancelled as a workflow unit, `POST /eventSets/{id}/members`) differ from a rule-created block.
- Not in `RecordTableRules.cs` (no ownership, secure-record or core-ancestor handling; contrast `sprk_event` at `Services/RecordCreation/RecordTableRules.cs:295-313`).

### 2.3 Recommendation and reasons

**Add `sprk_blockid` to `sprk_event` (task 300). Leave `sprk_EventSet` and the existing `sprk_eventset` lookup untouched and unused.**

1. **Security and tenant isolation.** `sprk_event` rows are filed under their regarding record with the BFF's ownership, core-ancestor stamps and secure-record inheritance. A separate user-owned `sprk_EventSet` row would carry rule keys and parameters outside that model, readable by anyone with business-unit Read on the table, including for secure matters or assets. Making it safe means new `RecordTableRules` entries, new invariants in the onboarding bulk contract (`IRecordInvariantRegistry`) and a second-pass path for secure parents (spec U-07 row 6). That is cost with no benefit.
2. **No block-level state is needed** (§2.1). A row would hold only an id.
3. **Write volume.** Each block would add one create to every docket build and recalculation (volume model, FR-40), plus an extra lookup bind per member, for no new fact.
4. **Reuse of semantics.** Adopting `sprk_EventSet` would pull in the deferred Workflow Engine design (members table, complete/cancel endpoints) that nobody has built or reviewed for docketing.
5. **Determinism.** A text block id derived from (source Action id, rule key, rule version, family instance) is reproducible, so the executor's atomic claim and idempotent re-runs (FR-17) need no lookup before create.

Proposed column: `sprk_blockid`, single line of text (100), audited, indexed by the platform as part of the 300 alternate-key design if 300 needs it. Dataverse has no custom GUID column; text avoids a parse step. Final naming stays with task 300 (no clash exists: Grep of `src/` for `sprk_blockid`, `sprk_memberkey`, `sprk_closuregroup`, `sprk_rulekey` found nothing).

### 2.4 Status of U-09

- Decided by task 010 per `TASK-INDEX.md` ("Task 010" owns U-09). **Recommended: column.** Owner confirmation requested in the report; task 300 may proceed on this recommendation because it is additive and cheap to reverse before the first deploy.
- Residual check before 300 deploys: confirm `sprk_eventset` holds 0 rows and no model-driven form shows the lookup in DEV. The reviewer could not run this (no Dataverse read entitlement). It does not change the recommendation.

## 3. Writers of `sprk_event`: the paths found

Create paths (each builds its own payload; none shares a builder):

| Path | Where |
|---|---|
| Events capability create (`POST /api/v1/events`) | `Services/Events/EventsCapability.cs:865-910` (`BuildCreatePayload`); route `Api/Events/EventEndpoints.cs:110` |
| Task action core (playbook, `IActionSeam.CreateTaskAsync`) | `Services/Ai/Nodes/ActionCore/TaskActionCore.cs:184-209`, `:331-337`; seam `Services/Ai/PublicContracts/ActionSeam.cs:128-143` |
| Decision lane child creates (`CreateEvent`, `AssignTask`) | `Services/Signals/Actions/DecisionActionExecutors.cs:1590-1614`, `:1676-1737` (through `ChildCreateExecutorBase`, `:1441`) |
| External SPA create | `Infrastructure/ExternalAccess/ExternalDataService.cs:3718-3762` (POST at `:3547`) |

Update paths (existing row):

| Path | Where | Identity |
|---|---|---|
| Due date and assignee route; Do-lane `reschedule` and `reassign` call the same core | `Api/Events/EventDueAssigneeWrite.cs:91-129`, route `EventEndpoints.cs:169`, executors `DecisionActionExecutors.cs:1053-1055`, `:1092-1094` | the caller |
| Complete core (`POST /{id}/complete`; Do-lane `mark-complete`) | `Services/Events/EventsCapability.cs:1126-1194` calling `src/server/shared/Spaarke.Dataverse/DataverseWebApiService.cs:581-610` | app-only |
| Re-file route (regarding lookups only) | `EventEndpoints.cs:133`, `:255-267` | the caller |
| External SPA event PATCH | `ExternalDataService.cs:3796-3837` (body), allow-list `:3845-3849`, PATCH `:3857` | app-only after an edit check |
| Communication create-task apply: post-create PATCH, and undo to Cancelled | `Services/Communication/CommunicationCreateTaskApplyService.cs:379-391`, `:530-540`, `:700-741`, undo `:675-679` | the confirming user (impersonated) |
| Playbook **Update Record** node, and `IActionSeam.UpdateRecordAsync` | `Services/Ai/Nodes/UpdateRecordNodeExecutor.cs:275`, `Services/Ai/PublicContracts/ActionSeam.cs:149-198` into `UpdateRecordActionCore` | playbook run or confirming user |

Not writers (checked, so nobody re-checks): `DataverseServiceClientImpl.UpdateEventStatusAsync` is a stub (`shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs:2996`); the `Priority` branch at `:2773-2777` is the artifact create, not events; `DecisionActionExecutors.cs:1020-1024`, `:1057`, `:1096` write `sprk_todo`, not events; `TodoGenerationService` reads events only.

Human writers that bypass the BFF: model-driven forms on `sprk_event` write straight to Dataverse (many main forms in `Entities/sprk_Event/FormXml/main/`). The BFF has no general event edit route (PUT removed in #1312). Column-level Dataverse audit is on for every column in §4 (`IsAuditEnabled=1` in `Entities/sprk_Event/Entity.xml`).

Generic update guard today (`Services/Ai/Nodes/ActionCore/UpdateRecordActionCore.cs:175-237`, `Services/RecordCreation/RecordTableRules.cs:536-660`): it refuses access columns, `FixedAfterCreateColumns`, `WriterOnlyColumns` and writer-only tables. **It has no field allow-list.** Any other `sprk_event` column may be written by a playbook or confirmed proposal.

## 4. Field table

Legend. **Trust rank**: `H` human edit (form, SPA, Do-lane, confirmed proposal), `F` authoritative office feed, `E` engine rule, `S` system default. `A > B` means A may overwrite B and B may not overwrite A without a Confirm. **Allowed** is for the `UpdateField` outcome only; creation by `CreateEvent` and closing by `CloseEvent`/`SupersedeEvent` are separate outcomes. **Gate**: Auto, Confirm, Never (design §14.1; an administrator may only tighten).

### 4.1 `sprk_event` existing columns

| Field | Entity | Current writers (file:line) | Allowed for `UpdateField` | Gate | Trust rank | Notes |
|---|---|---|---|---|---|---|
| `sprk_duedate` | sprk_event | create: `EventsCapability.cs:884`, `TaskActionCore.cs:204`, `DecisionActionExecutors.cs:1611`, `:1734`, `ExternalDataService.cs:3734`. update: `EventDueAssigneeWrite.cs:97`, `ExternalDataService.cs:3810` | **STOPPED (multi-owner, D2)** | Conditional proposal: yes, Auto when the last writer is the engine, else held change | H > E | Recalculation (413) needs this field. Resolve D2 first |
| `sprk_finalduedate` | sprk_event | create: `TaskActionCore.cs:209` (via `ActionSeam.cs:136`, caller `CommunicationRiActionService.cs:221`). update: `CommunicationCreateTaskApplyService.cs:714`. Refused by the user route (`EventDueAssigneeWrite.cs:11`, `:51`) | **yes**, rule-created Tasks only (Path A, D-27/D-63) | Auto at create (`CreateEvent`); Confirm to change afterwards | H > E | See D4: today's code calls it informational |
| `sprk_basedate` | sprk_event | create: `EventsCapability.cs:882`. update: `CommunicationCreateTaskApplyService.cs:712` | yes, anchor-date recalculation only (413) | Confirm | H > F > E | An Action's base date comes from facts, so a feed-confirmed change legitimately outranks a rule |
| `sprk_completeddate` | sprk_event | update: `DataverseWebApiService.cs:607` (complete core), `CommunicationCreateTaskApplyService.cs:716` | **STOPPED (multi-owner, D1)**; not an `UpdateField` target in any case: written by `CloseEvent`/`SupersedeEvent` (completion by Action, design §6.2) | n/a | H > E | |
| `statuscode`, `statecode` | sprk_event | create: `EventsCapability.cs:872-873`, `TaskActionCore.cs:195`, `DecisionActionExecutors.cs:1612`, `:1735`, `ExternalDataService.cs:3735-3736`. update: `DataverseWebApiService.cs:602-603`, `EventDueAssigneeWrite.cs:123`, `ExternalDataService.cs:3832-3833`, `CommunicationCreateTaskApplyService.cs:734-735` | **STOPPED (multi-owner, D1)**; not an `UpdateField` target: status changes only through Close/Supersede | n/a | H > E | The statuscode-to-statecode pairing has one home (`EventStatusCode`, `shared/Spaarke.Dataverse/Models.cs`); the writes do not |
| `sprk_assignedto` | sprk_event | create: precedence rule `Services/Dataverse/AssignedToDefaults.cs:28-79` used by `TaskActionCore.cs:331-337`, `EventsCapability.cs:888`; `DecisionActionExecutors.cs:1737`; `ExternalDataService.cs:3761`. update: `EventDueAssigneeWrite.cs:119-129` (`AddReassignColumns`, shared with the external PATCH, `ExternalDataService.cs:3848`) | no (R1): assignment is a reassign decision; engine Tasks take the shared default at create | Never | H > S > E | Single update owner |
| `sprk_priority` | sprk_event | create: `EventsCapability.cs:886`, `ExternalDataService.cs:3757`. update: `ExternalDataService.cs:3818` | no | Never | H | Person-owned |
| `sprk_description` | sprk_event | create: `EventsCapability.cs:878`, `TaskActionCore.cs:198`, `DecisionActionExecutors.cs:1614`, `:1733`, `ExternalDataService.cs:3759`. update: `ExternalDataService.cs:3825` | no | Never | H | Derivation text goes in the stamp columns, not here |
| `sprk_eventname` | sprk_event | create: `EventsCapability.cs:870`, `TaskActionCore.cs:184`, `DecisionActionExecutors.cs:1610`, `:1732`, `ExternalDataService.cs:3729`. update: `ExternalDataService.cs:3806` | no (create only; revisit if a recalculation must re-render the subject) | Never | H | |
| `sprk_eventtype_ref` | sprk_event | create only: `EventsCapability.cs:880`, `TaskActionCore.cs:186`, `DecisionActionExecutors.cs:1736`, `ExternalDataService.cs:3749`; the external PATCH refuses it (`:3798`) | no (identity; fixed after create) | Never | n/a | Candidate for `FixedAfterCreateColumns` (§8) |
| `sprk_source` | sprk_event | create: `EventsCapability.cs:874` (User = 0) | no (set at create; Engine = 5 owned by task 300) | Never | n/a | Option values today: 0 User, 1 System, 2 Workflow, 3 External; 4 is onboarding's |
| `sprk_regarding*` lookups, `sprk_regardingrecordid/name/url/type` | sprk_event | create: `EventsCapability.cs:899-906`, `DecisionActionExecutors.cs:1512-1515`, `ExternalDataService.cs:3740-3743`. update: re-file route only (`EventEndpoints.cs:133`, `:267`) | no (re-file is a person action) | Never | H | |
| `sprk_rescheduleddate/by`, `sprk_reassigneddate/by` | sprk_event | `EventDueAssigneeWrite.cs:98-101`, `:124-128`; allow-listed `ExternalDataService.cs:3848` | no (by-products of the Do-lane writes) | Never | n/a | |
| `sprk_remindat`, `sprk_completedby`, `sprk_eventhistory`, `sprk_eventset` | sprk_event | **no server-side writer** (reads only: `DataverseWebApiService.cs:407`, `:2286`) | no | Never | n/a | Reminders are not materialized per task (design §8.3) |

### 4.2 New engine columns on `sprk_event` (task 300)

`sprk_rulekey`, `sprk_ruleversion`, `sprk_releaseid`, `sprk_contenthash`, `sprk_blockid`, `sprk_memberkey`, `sprk_closuregroup`, `sprk_sourceaction`, `sprk_runid`, `sprk_completionoutcome`, `sprk_intentkey`, the intake columns, and `sprk_source` = Engine (5).

- **Current writers: none.** The columns do not exist; Grep of `src/` finds no use.
- **Allowed: engine only**, as stamps written with the row, not through the `UpdateField` allow-list.
- **Recommendation for 300/404:** register them as `RecordTableRule.WriterOnlyColumns` for `sprk_event` (mechanism and precedent: `RecordTableRules.cs:1256-1273`, the `sprk_invoice` AP-export claim). Otherwise the playbook Update Record node (`UpdateRecordNodeExecutor.cs:275`) and `IActionSeam.UpdateRecordAsync` can rewrite a rule key or block id with no held change. Tests: must-fire (a generic payload naming a stamp is refused) and must-not-fire (the engine writer is not).

### 4.3 IP record fields (the IP module's tables)

No IP table exists in the solution on this branch (`git ls-files src/dataverse` has no `ipright`, `iprenewal`), so there are **no writers today**. Allow-list entries are fixed together with the IP fact contract; proposals:

| Field | Written how | Allowed | Gate | Trust rank |
|---|---|---|---|---|
| Stage (design §5.3; `FieldDerivation`) | through IP's W2 seam (task 405) | yes | Confirm (legal-status field) | H > F > E |
| Lifecycle | derived by the IP module from stage | no (not written by the engine) | n/a | n/a |
| Closed reason | an attorney decision (pay or abandon close) | no | Never | H |
| `dates.expiry` and maximum-term date | `FieldDerivation` date formula (design §12 R8); writer is IP OQ-3 | yes, once OQ-3 names the writer | Confirm | H > F > E |
| Next renewal date and `sprk_iprenewal` rows | only through W3 (`POST /api/ip/engine/renewals`, task 405) | not `UpdateField` | n/a | n/a |

## 5. Provenance: "manual" cannot be decided today

Task 404 requires that "manual" is decided from field provenance, not from the value alone. What exists:

- **Row level only:** `sprk_source` (creation origin), `modifiedby`/`modifiedon`, `sprk_createdbyperson`, and the by-product pairs `sprk_rescheduledby/date` and `sprk_reassignedby/date` (due date and assignee only).
- **Status transitions:** `sprk_eventlog` rows from the complete core (`EventsCapability.cs:1179`).
- **Column-level audit:** Dataverse audit is enabled on every column in §4.1, so "who last wrote this column" is answerable from the audit history, at the cost of an audit read per field and subject to retention.
- **No per-field last-writer stamp.**

So every field in §4 hits task 404's escalation ("provenance cannot be determined for a field") unless 300 adds something. Options for 300/404 (an engineering choice, not an owner one):

1. **Per-field stamp** (recommended): one JSON column on `sprk_event` (for example `sprk_fieldprovenance`), engine-written only (a `WriterOnlyColumn`), holding for each field the engine wrote: value hash, run id and time. A value counts as engine-written only while the current value still hashes to the stamp **and** the row's `modifiedby` is the engine principal or a stamp-aware writer; any other change leaves the stamp stale and the field reads as manual. Cheap, no audit read, but the "modifiedby" test needs the engine principal (`EngineRun`, spec U-07).
2. **Audit read per field:** authoritative, no new column; slower, retention-bound, unsuitable for bulk recalculation (413 touches many rows).

## 6. Owner question: trust order (U-05, D-DK-12)

> **Which source wins when two sources disagree about a field, and when does the engine ask instead of writing?**
>
> The rule that a person's value is never silently overwritten is fixed (design §14.1, "cannot be turned off"). What needs your decision is where an **authoritative office feed** (USPTO ODP/TSDR with one-click review) and the **rule engine** sit relative to each other for the fields in §4, and what the engine does on a conflict.
>
> | Option | Order (left wins) | On conflict | Effect |
> |---|---|---|---|
> | **A (recommended)** | Human > Feed > Engine > System default | The lower source never overwrites; it writes a held change (a `HeldFieldChange` Task, FR-17/404) showing old and new values, assigned to the responsible user | Office-reported facts (grant date, status) are not undone by a rule re-run; a person's edit always stands. The engine may overwrite its own earlier value and an empty value without asking |
> | **B** | Human > Engine > Feed | As A | The engine's derivation outranks the office feed, so a feed correction becomes a held change. Safer if rules are counsel-verified and feeds are noisy; worse if an office changes a date |
> | **C** | Flat: any non-human write over a non-empty value asks | Held change for everything except an empty field | Simplest and safest; most held changes, so the most reviewer work during a docket build or recalculation |
>
> Also needed: (1) may a firm administrator set a field to **Never** only (tighten), as design §14.1 says, or also **Auto** for legal-status fields? (recommended: tighten only). (2) For `sprk_finalduedate` (the statutory bar) is Human > Engine with no feed correct? (recommended: yes; the bar is rule-derived and a feed does not report it).

**ANSWERED 2026-12-10 (owner): Option A; administrators may set a field to Never or Auto (Auto never overrides a Human value). See notes/owner-questions.md.** Task 404 implements this as the default.

## 7. Multi-owner findings (pre-existing defects, reported, not fixed)

Test used: more than one independent server-side writer for the same operation (create, or update of an existing row) on the same field. ADR-002 / the write-path architecture require one owner per invariant. Create and update by different components are listed but not counted as multi-owner.

**D1. Status triple: `statuscode`, `statecode`, `sprk_completeddate` have four update owners.**
Writers: complete core (`DataverseWebApiService.cs:602-607`, via `EventsCapability.cs:1174`); reassign (`EventDueAssigneeWrite.cs:123`, statuscode only); external SPA PATCH (`ExternalDataService.cs:3832-3833`); communication apply and undo (`CommunicationCreateTaskApplyService.cs:714-741`, `:675`). The pair mapping is single-sourced (`EventStatusCode`), the open-work gate is not: the complete core and the due/assignee write apply it (`EventDueAssigneeWrite.cs:135-157`); whether the other two apply it was not verified. Failure scenario: a rule closes a Task as Completed and the external PATCH or a confirmed proposal reopens or cancels it with a different rule for which statuses are legal, so the closure group shows members that disagree.

**D2. `sprk_duedate` has two update owners.**
`EventDueAssigneeWrite.cs:97` (documented there at `:43` as "THE one narrow event write") and `ExternalDataService.cs:3810` (external SPA PATCH, app-only). The doc comment is contradicted by the code. Failure scenario: recalculation (413) changes a due date under one rule while the external route writes it under another, with no shared open-work gate or held-change check.

**Not multi-owner but reported:**

- **D3. Generic writers have no allow-list** (§3, last paragraph). Playbook Update Record and `IActionSeam.UpdateRecordAsync` may write any non-protected `sprk_event` column. When the engine ships, a playbook can overwrite a rule-created Task's dates with no held change. Fix path: `WriterOnlyColumns` (§4.2). This is the single biggest risk for FR-17's "never silently overwritten".
- **D4. `sprk_finalduedate` is "informational" in code** (D-27): `TaskActionCore.cs:206`, `Services/Ai/Narrators/DailyBriefingCollector.cs:13`, `:472`, `:497`; the Briefing and sorting ignore it. The engine design makes it the **statutory bar**. Path A (ontology owner agreement, task 009) covers the write; the Briefing and any list that must show the bar are a separate follow-up. Two writers exist (create: `TaskActionCore.cs:209`; update: `CommunicationCreateTaskApplyService.cs:714`), on different operations.
- **D5. Four independent `sprk_event` create builders** (§3) with no shared payload builder. The engine becomes a fifth unless it uses `IEventsCapability` (U-01 says it does); `BuildCreatePayload` takes no stamp columns today, which task 402 must add.

Per the escalation rule the operator should be told about D1 and D2 now. Under task-execute Step 9.5 an out-of-scope defect is filed and named in the report. Filing the GitHub issue is left to the main session (this parallel run may not write outside the note).

## 8. What later tasks must know

- **300**: add `sprk_blockid` (not an EventSet lookup); engine stamps are `WriterOnlyColumns`; consider a fixed-after-create entry for `sprk_eventtype_ref` and the block and member keys (`FixedAfterCreateColumns`, `RecordTableRules.cs:1238-1254`); add per-field provenance (§5) in the same script; keep `sprk_source` 4 out.
- **403/404**: allow-list is the §4 "yes" rows only; the generic update core has no allow-list, so fail closed means the engine handler must carry its own. Status and completion go through Close/Supersede, not `UpdateField`. D1 and D2 must be resolved (one owner each) before due date and status are enabled.
- **413**: recalculating `sprk_duedate` and `sprk_basedate` is only safe after D2 is closed; Confirm/held change when the last writer is not the engine.
- **405**: IP fields in §4.3 are decided with the IP contract (OQ-2, OQ-3).
- **Briefing/UX** (outside R1 scope unless the owner adds it): the statutory bar is not displayed anywhere today (D4).

## 9. Deviations and limits

- Live Dataverse was not read (`read_query` not entitled): `sprk_eventset` row counts and form usage are unverified (§2.4).
- The Dataverse "audit retention" claim in §5 is not measured.
- The scan covered `src/server/**/*.cs` literal column names. Writers that build column names dynamically (generic field-mapping profiles, `UpdateRecordActionCore` payloads from playbook JSON) are covered only as a class (D3).
- `src/client` was searched for direct `sprk_event` `updateRecord`/`createRecord` calls: the only hits are tests and mocks, which exercise the BFF child-write adapter. The client code that reaches those adapters was not traced.
