# DEF-40 (c): the routine stage change checks the caller, then writes as the application (design shape)

Draft 2026-12-22 for uac-r2's review, read at aaa1980127. Source reading only: no build, test or live call was run. "UNVERIFIED" marks what source cannot show.

Path prefixes: `Ip/` = `src/server/api/Sprk.Bff.Api/Services/Ip/`; `CWA` = `Services/Dataverse/CallerWriteAuthorization.cs`; `Rules.Ip` = `Services/RecordCreation/RecordTableRules.Ip.cs`; `Roles/` = `src/dataverse/solutions/SpaarkeMaster/Roles/`.

**Scope.** The routine path of `PATCH /api/ip/rights/{id}/stage`, reopen included, plus the caller check it shares with the non-routine close. The key-field change (also named in DEF-40 (c)) is not in this slice: it only reads the stage, closed reason and lifecycle (`Ip/IpKeyFieldChange.cs:86-91`).

## 1. Findings that change the plan

| # | Finding | Evidence | Effect |
|---|---|---|---|
| F1 | The non-routine close asks AppendTo on the stage and closed-reason rows with `RetrievePrincipalAccess`. Both tables are organization-owned, and Dataverse refuses that question for such tables. The answer is then "unknown", so the close should be refused every time (fail closed). | `Ip/IpStageChange.cs:618-623`; both `Entity.xml` say `OrgOwned` (`sprk_ipstage_ref:971`, `sprk_ipclosedreason_ref:953`); live 400 `0x80040800` on another organization-owned table, `CWA:483-487`. The tests mock the probe (`IpStageChangeNonRoutineCloseTests.cs:57`). UNVERIFIED live for these two tables. | Do not copy this check. Use the one that handles all ownership types (§3), and repair the close in the same PR. |
| F2 | Neither IP role holds AppendTo on `sprk_ipclosedreason_ref`; only Spaarke Ontology Service does. In source, an IP user's close is therefore refused today, routine or not. | `Roles/Spaarke IP User.xml:24,43`; `Roles/Spaarke Ontology Service.xml:21`; recorded as `absent` in `spaarkemaster-1.4.0.2.json:364`. **Confirmed on dev 2026-12-22** (read-only role query). Filed as DEF-42. | "Same rights as today" keeps that refusal. A grant is a separate decision (OQ-1). |
| F3 | A literal caller *field-level* check cannot be the condition. After securing, users hold Read only on the two columns, so it would refuse everyone. | Guard text, `IpStageChangeFieldSecurityGuardTests.cs:31-32` | The condition becomes "the caller's record-rights check exists and runs before the write" (§7, OQ-2). |
| F4 | The writer profile script fails when a member is not a BFF application user. The Ontology writer sets both columns too, and so will onboarding's migration identity. | `Set-SecureFlagFieldSecurity.ps1` (p3); `Set-RecordCreatorPersonSchema.ps1:272-277`; `Signals/DecisionRecordWriter.cs:2624` | The live step needs an agreed member list (OQ-5). |

## 2. Shape

| Step | Does | As | Reference |
|---|---|---|---|
| 1 | Parse the body; a bad shape is 400 before any I/O | none | unchanged, `IpStageChange.cs:162-167` |
| 2 | Read the right and **its row version**; unreadable and missing are one 404 | caller | unchanged, `:174`; `IpKeyFieldChange.cs:426-438` |
| 3 | **New.** Who the caller is (`WhoAmI`), then Write and Append on the right | caller | copy of `IpBaseDateChange.cs:345-386`, plus Append |
| 4 | Classification, status and base-date rules | caller reads | unchanged, `:190-229` |
| 5 | **New.** AppendTo on each row the write will bind | caller | `CWA.CheckCallerMayAppendToAsync:405` |
| 6 | Branch: a non-routine close goes to `CloseNonRoutineAsync`, which no longer runs its own check | writer identity | `:234-238` |
| 7 | **Changed.** One update of the 8 columns, conditional on step 2's version | application | `UpdateIfRowVersionMatchesAsync` |
| 8 | Creating-Action hook when the move leaves Planned, Closed or no stage | unchanged | `:287-291` |

**Made hard to remove (root §16, type first).** Steps 3 and 5 return a small private type whose only constructor call is in the check. The app write takes it as a parameter, so a write without the check does not compile. Step 6 takes it too.

## 3. Question 1: check, then write

| Point | Answer |
|---|---|
| Right | `CallerRecordAccessProbe.GetCallerRightsForRecordsOrUnknownAsync` (`:431`), requiring Write **and** Append. It covers role depth, team ownership and shares, because Dataverse computes the answer. |
| Lookup targets | `CWA.CheckCallerMayAppendToAsync`. It uses record rights for contacts, the table privilege for organization-owned rows (`:543`), and privilege depth against the row's business unit for users (`:594`). |
| When | Step 3 runs before any rule, so no rule refusal about the right reaches a caller without Write. Step 5 needs the resolved stage, reason and approver, so it runs after the rules, for callers who already passed step 3. |
| One answer | Denied, unknown and faulted: the same 403, code `record_creation.denied`, one wording ("Your permission to make this change could not be confirmed, so nothing was changed"). The log keeps the three apart. |
| Not copied | The base-date change answers 403 when denied and 500 when unknown (`IpBaseDateChange.cs:366-385`). The close answers 403 with two codes (`IpStageChange.cs:633-649`). Both differ from uac-r2's rule. This slice aligns the stage route; the base-date route is OQ-3. |
| Before step 3 | Step 2's 404 (unreadable or missing) and a failed read's status. Neither carries a value from the right. |

## 4. Question 2: the same rights as today

What Dataverse decides on today's user PATCH (`IpStageChange.cs:258-278`):

| Enforced today | IP User / IP Administrator in source | Checked now? |
|---|---|---|
| Write on the right | Deep (`IP User.xml:61`, `IP Administrator.xml:62`) | Yes, step 3 |
| Append on the right | Deep (`:12` in both) | Yes, step 3. The base-date change asks Write only, because it binds no lookup. |
| AppendTo on the stage | Global (`:24` in both) | Yes, step 5 |
| AppendTo on the closed reason | **Not held** (F2) | Yes, step 5, when the move closes |
| AppendTo on the approving user | Not in the IP roles; Local in Core User (`:170`) and Basic User (`:107`) | Yes, step 5, named or stamped. An approver outside the caller's reach is refused, as today. |
| AppendTo on the approving contact | Not in the IP roles; Deep in Core User (`:92`), Basic in Basic User (`:66`) | Yes, step 5, when named |
| Column security on the 8 columns | None secured (`Entity.xml`, all `IsSecured` 0) | Nothing to check today. Afterwards the caller has no Update by design (F3). |
| The caller is an enabled user | n/a | Yes: `WhoAmI` and every read run under their own token |
| Bound rows exist | n/a | Yes: step 5 needs a readable row; the rules read the stage and reason |
| Clearing a lookup (reopen; the other approver) | n/a | No target is named. Append on the right is asked on every move. Whether Dataverse asks anything about the *old* target is UNVERIFIED. |
| Alternate keys, duplicate detection | None of the 8 is a key member; duplicate detection is off | Not caller-specific; no check needed |
| Business rules, real-time workflows | None by ADR-002. Automation outside SpaarkeMaster is UNVERIFIED. | Would now run as the application |

Every row a caller's PATCH could be refused on is asked or needs no check, apart from the clear marked UNVERIFIED. **Known limit, as for the close:** rights can change between the check and the write, within one request.

## 5. Question 3: the race

- **Yes, the app client can do it:** `IGenericEntityService.UpdateIfRowVersionMatchesAsync` (`IGenericEntityService.cs:66`; `DataverseServiceClientImpl.cs:3361`). It sends an `UpdateRequest` with `ConcurrencyBehavior.IfRowVersionMatches` (`:3411-3435`).
- The version is the one from step 2, read before the check. The client never supplies one.
- A mismatch is a typed `DBConcurrencyException` (`:3456`), returned as today's 409 `ip_change_conflict`, which the dialog already handles (`IpRightActionsDialog.tsx:327-331`).
- **Trap:** this method skips a C# `null` and clears only on `DBNull.Value` (`:3429-3431`). Clearing the closed reason, the other approver or an ST.27 value must use `DBNull.Value`, or a reopened right keeps its old reason.
- **Changed answers:** a right deleted in between, and Dataverse throttling, become 500 "could not be confirmed, reload" (as the base-date change). Today they are 404 and 429.

## 6. Question 4: who did it

| Record | Today | After |
|---|---|---|
| Modified By on the right | the person | the application |
| Dataverse audit (on for the table, `Entity.xml:4008`) | the person, for lifecycle, ST.27 and approval date. The stage, closed-reason and approver lookups have column audit **off** in source. | the application |
| BFF log | person's `oid` on the request scope (`AuditEnrichmentMiddleware.cs:145`) | the same, plus their `systemuserid` on the "moved to stage" line |
| Decision Record (non-routine close) | the person (`sprk_confirmedby`) | unchanged |
| Approval stamp (Approved to file) | the approver | unchanged |

**Who reads Modified By on a right?** One reader in source could, and nothing reaches it for a right today:
- `DecisionRecordWriter.ReadChangedByAsync` reads it on the subject of any Signal that the nightly pass closes because its condition cleared
  (`SignalReevaluationJob`), to name who changed it. That needs a policy that raises Signals on a right, and none is in the repository today. Once one is, that record
  says the person is unknown for a right last changed by one of these writes, so settle who it should name before such a policy ships.

Otherwise none was found:
- The right's forms and views do not name it; the only match in its folder is the column definition.
- The grid and record-header defaults skip it (`DataGrid/configResolution.ts:427`, `RecordHeader/configResolution.ts:542`), and membership excludes it (`MembershipOptions.cs:268`).
- The engine and renewal code read it on their own rows (runs, creating Actions, renewals), not on the right.
- UNVERIFIED: personal views, Power BI reports and flows outside the repo. The platform's Audit History will show the application.

**Recommendation:** the log line, with no new column. It is the smallest record using something that exists, and it is what the base-date change relies on. Its limit is real: it lasts only as long as log retention, and users cannot see it in Dataverse. If the owner needs a lasting, visible record, the precedent is `sprk_document.sprk_modifiedbyperson` (`Services/Documents/DocumentModifierPerson.cs`), as its own schema slice with its own §11 answers (OQ-4).

## 7. Questions 5 and 6: reopen and guards

**Reopen** takes the same path, check and write. The closed reason is cleared. The hook is unchanged: same condition (`LeavesPlanned`, `:448`), same caller token and client, after the commit, never changing the 204. The one difference is that the acting user is always known by then, so the hook no longer asks for it (`IpCreatingActionRaiser.cs:410`).

| Guard (`tests/Spaarke.ArchTests/`) | Pins | Must fire on | Must not fire on |
|---|---|---|---|
| New `IpStageChangeAppWriteGuardTests` (IL scan, pattern of `IpCloseWriterCallSiteGuardTests`) | Exactly one app write in `IpStageChange`, in the one named method; no user-client write there; the check type is constructed only in the check | a user PATCH; a second app write; a second constructor call | the shipped shape; user-client reads |
| Same file, repo scan | No other BFF method that writes a right names the stage, closed-reason, lifecycle or ST.27 columns, outside a reviewed list | a fixture writing one of them as the user, and one as the app | the same names on the reference tables; readers |
| Changed `IpStageChangeFieldSecurityGuardTests` | The constant `false` becomes a fact read from the compiled code: does the app write require the check? A column in the 8 may be secured only when it does. | a secured column with a fixture whose check is removed | a secured column with the check present; an unsecured column |

- **Limit of the scan:** it cannot see a column name built at run time. The generic paths are covered by the write-path refusals (`RecordTableRules`), which have their own tests.
- **The three approval columns** are ordinary editable columns on the generic update today (a recorded known limit, task-023-notes "Review"). The repo scan therefore covers the five status columns only (OQ-6).
- **Same PR, text that would become false:** `RouteAuthorizationGuardTests.Ledger.cs:3025`, `RecordOwnerAssignmentCensusTests.cs:3203`, `CoreRecordPairUpdateCheckGuardTests.cs:91`, `InvoiceFamilyFieldLockGuardTests.cs:410`, a new entry beside `ExternalDocumentNarrowingGuardTests.cs:1404`, the route description (`IpEndpoints.cs:86-101`) and the class remarks.

## 8. `sprk_closedreasonid` becomes writer-only

**Change** (`Rules.Ip`, the right's entry): add it to `WriterOnlyColumns` and `MappingProtectedColumns`. It is already fixed after create (`:140`), so what changes is create and mapping.

| Path | Sets a closed reason on create today? | After |
|---|---|---|
| Create right wizard | No. Closed stages are not offered (`ipRightService.ts:335`) and no reason is sent. | Unchanged |
| Family wizard | No. Members are created Planned from a closed body list (`IpWizardMemberWriter.cs:188-193, 230`). | Unchanged |
| `POST` child record, and any other caller of `RecordCreationService` | A routine reason is accepted (a non-routine one is already refused). It also needs AppendTo on the reason (F2). | **Refused.** Create the right open or Planned, then close it through the stage route. A close needs no base date (`IpStageChange.cs:223-229`). |
| Field mapping | Not protected today | Skipped at create; a push rule aimed at it is refused |
| Customer data import (onboarding 4f) | Yes, by design: migrated rights may arrive closed with a reason and no Decision Record (`IpStatusRules.cs:31-35`) | **Conflict, below** |

No shipped screen breaks. Two seam tests that create a routine-closed right are replaced: `RecordCreationServiceIpRightSeamTests.cs:222`, and the `closed` case at `.ActiveCreateBaseDate.cs:288`.

**The import conflict.** Nothing breaks when (c) merges, because the import does not cover IP yet and the shared column policies hold no IP table (`RecordColumnSets.cs:229-240`). It arises in 4f: a policy for `sprk_ipright` must equal the BFF rule (`R1TableColumnPoliciesTests.cs:49`), and that check judges every column on the row, with no migration exception (`ServerOwnedColumnsCheck.cs:81-92`). Every closed row would be refused. The landing columns, writer-only on the right already, raise the same question in 4f.

**How a permitted writer still sets it (OQ-7):** the reason has to be on the row, because the import's status rule derives the ST.27 state from it (`IpStatusInvariants.cs:158`). So hiding it from the check is not an option. The policy stays equal to the BFF rule, and the shared check gains one narrow allowance: these named columns, on `sprk_ipright` creates, under the existing import condition (Migration principal, the batch's own landed row, batch Released; `IpStatusInvariants.cs:120-147`). Every other writer stays refused. The migration identity also needs Create on both secured columns (F4).

## 9. All eight columns, or two?

**All eight, in one write (recommended).** Two writes could leave a stage without its lifecycle, and the first would move the version the second depends on. One write also keeps `StageChangeColumns` the single reviewed set. Only `sprk_lifecycle` and `sprk_closedreasonid` are secured in this step.

## 10. Reads that still need a Read grant after securing

| Read as the user | Where |
|---|---|
| Stage, key-field and base-date changes: lifecycle and closed reason | `IpKeyFieldChange.ReadStoredAsync:415`, `RuleContext:86-91` |
| Right actions dialog: both | `ipRightActionsService.ts:211-212` |
| Family wizard: lifecycle | `IpFamilyWizardService.cs:1461-1472` |
| Main form (both); seven views and the grid configuration (lifecycle) | def40-column-writers.md |

**Why the grant must never lag the lock:** a masked column reads as empty, with no error. `StoredIsNotActive` treats a stage with no readable lifecycle as active (`IpStageChange.cs:453-461`), so a move out of Planned would skip the base-date rule and raise no creating Action. `-Verify` must prove Read for an IP User and an IP Administrator, not only that the profile exists.

Application reads (W3, W5, the engine's subject state) need Read through the writer profile.

## 11. Deploy order, rollback and runbook lines

1. Deploy the BFF that carries (c), through uac-r2's gate.
2. Check on dev as an IP User, before any lock: a routine move, a reopen, and both kinds of close (F1, F2).
3. Dry run, then with the owner's go: secure `sprk_lifecycle` and `sprk_closedreasonid` and grant both profiles in the same run; then `-Verify`.
4. Check that a permitted user can still change stage, reopen and create a right, and that a direct edit of either column is refused.
5. `Rules:IpRenewals:Enabled` last.

| Runbook line | Text |
|---|---|
| Rollback | **Unsecure the two columns first, then roll back the BFF.** A BFF without (c) writes as the user, so with the columns secured every stage change fails. |
| Before any BFF deploy or slot swap | Confirm the build contains (c) while the columns are secured. |
| Failed `-Apply` | If a grant fails after the lock, the script must unlock that column (as `Set-SecureFlagFieldSecurity.ps1` does) before anything else. |
| New environment | Same order. The columns are never secured in solution source ahead of the BFF. |

## 12. Placement, reuse and hot path

- **Placement:** in the BFF. It changes an existing BFF route, runs as the caller and then the application, and involves no AI. No new endpoint, DI registration, package or background work: the route already receives the probe and the entity service (`IpEndpoints.cs:160-176`).
- **§11, the caller check:** (1) *Existing:* `CallerRecordAccessProbe` and `CheckCallerMayAppendToAsync`, both reused unchanged. (2) *Extension:* yes; one private method and one private type in `IpStageChange` replace `CallerCloseAccessAsync`. (3) *Cost of doing nothing:* the two columns cannot be secured, so the engine renewal switch stays off (DEF-40, 2026-12-22 ruling).
- **§11, the new guard file:** (1) the field-security guard reads solution XML, not code; (2) its scan cannot see call sites; (3) without it, a second write site would merge unnoticed.
- **PR hot-path note:** `<bff-api>` YES, already declared in `design.md:726`; SpaarkeAi, CI, skills and root CLAUDE.md NO. Run `/conflict-check`. Tell rules-engine-r1 (its tasks branch from here) and data-onboarding-r1 (§8).
- **Auth:** ADR-028 is met. The question is asked under the caller's token and the write uses the managed identity; no credential changes.

## 13. Tests, mutants, size

| KEEP path | Tests |
|---|---|
| `tests/integration/data-mutation/Ip/` | `IpStageChangeTests*` moves from user PATCHes to the app write. New: check order; the one 403; each missing right; the version sent; reopen; conflict. `IpStageChangeNonRoutineCloseTests`: the shared check, with an organization-owned answer scripted as Dataverse gives it (F1). |
| `tests/integration/seam/RecordCreation/` | A create naming the closed reason is refused with nothing written; a mapped one is skipped |
| `tests/integration/contract/Api/Ip/` | Status, code and body are identical for denied, unknown and faulted |
| `tests/Spaarke.ArchTests/` | §7 guards with their controls |

**Mutants to kill:**
1. The check removed, or run after the write.
2. Write asked without Append.
3. Any one AppendTo target dropped (stage, reason, user, contact).
4. Unknown or faulted treated as allowed.
5. The version read after the check, or not sent.
6. `null` instead of `DBNull.Value` on the closed reason.
7. A ninth column in the update.
8. The write sent as the user.
9. A conflict answered as 204 or 500.
10. The hook run before the commit, or on a refused move.
11. A rule refusal returned before step 3.

**Size (estimate):** production about 200 changed lines, mostly `IpStageChange.cs`; tests and guards about 700. Publish delta should be near zero, still measured against fresh master. **Review:** two Opus passes, fixed.

## 14. Open questions

| # | Question | Recommendation | Decides |
|---|---|---|---|
| OQ-1 | Should the IP roles gain AppendTo on `sprk_ipclosedreason_ref` (F2)? Without it, IP users cannot close a right. | Yes, at Global for both roles, matching the stage. A separate reviewed role change with its own live go; confirm dev's roles first. It also updates the role expectations and the closed list in `CoreUserWizardLinkingGuardTests`. | Owner, with uac-r2 |
| OQ-2 | Is the caller's record-rights check accepted as the guard's condition, in place of "field-level check" (F3)? | Yes; rename the guard's wording to match. | uac-r2 |
| OQ-3 | One 403 for denied, unknown and faulted. Should the base-date route follow? | Yes for the stage route now, both branches, which drops the close's separate `ip_close_access_unverified`. File the base-date route as a small follow-up. | uac-r2 |
| OQ-4 | Is the log enough as the record of who made a routine stage change? | Yes for this slice. Decide before go-live whether customers need it visible in Dataverse; if so, add a person column as its own slice. | Owner |
| OQ-5 | Which identities belong to the writer profile for these two columns (F4)? | The BFF and the Ontology writer, listed explicitly. The migration identity only during an import window. | uac-r2; data-onboarding-r1 for its identity |
| OQ-6 | Should the three approval columns also be fixed after create? | Not in this slice: they are not being secured and drive no status. File it. | Owner |
| OQ-7 | How does the import set the closed reason under a writer-only rule (§8)? | One narrow allowance in the shared column check under the existing Released-batch condition, covering the landing columns too. Agree it before 4f starts; it does not hold (c). | data-onboarding-r1, with uac-r2 |
| OQ-8 | Repair the non-routine close's check here (F1), or separately? | Here: same method and same reviewers, and two checks would drift. File it as a found defect either way, and confirm it on dev in §11 step 2. | uac-r2 |

## 15. uac-r2's rulings (2026-12-22): AGREE, build it, with these changes

These win over the text above where they differ.

| # | Ruling |
|---|---|
| OQ-2 | Yes. The record-rights check is the guard's condition. The guard needs both halves: the check exists, and the app write takes its result. Rename the wording. |
| OQ-3 | Yes. One 403, same code and body, on both stage branches. Base-date route: DEF-43. Replaced 2026-12-31 (uac-r2): any question about the caller (who they are, their Write and Append on the right, an AppendTo) without an answer is 503 `record_creation.dataverse`; a refusal is the one 403 `record_creation.denied`; an approver who is not found or not available is 404. |
| OQ-5 | The BFF and the Ontology writer, by name; `-Verify` fails on any other member. The migration identity gets its own Create-only profile, during an import window only; its removal is an import-runbook line that `-Verify` proves. |
| OQ-7 | Yes in principle, narrow as described; reviewed with 4f (two passes). |
| OQ-8 | Yes, in this PR. F1 is confirmed live on dev at §11 step 2. |
| OQ-1 | No objection to AppendTo at Global for both IP roles. A separate change (role expectations, `CoreUserWizardLinkingGuardTests`); the live grant needs the owner's go in uac-r2's session, before §11 step 2. Not in (c). |
| OQ-4 | uac-r2's view: the log is enough on dev, not for customers; a person column as its own slice before the first customer environment has the columns locked. Owner decides. |
| OQ-6 | Filed as DEF-44. |

**Changes to the shape**
1. **An unreadable lifecycle fails closed in code.** A stored right with a stage but no lifecycle is refused by `ReadStoredAsync` for all three callers (stage, key-field, base-date), before any rule and with nothing written. Chosen over "treat as leaving Planned" because one check at the one read covers all three. Dev holds no rights at all (read-only count, 2026-12-22), so no older row is stranded. New mutant 12: that refusal removed.
2. **`DBNull.Value` clears** are tested against the real mapping, for the closed reason and the other approver.
3. **An approver out of reach** gets its own refusal the person can act on. An unknown approver and one they can't use get the same answer.
4. **The PR states the changed answers** (404 and 429 becoming 500), and the 500's wording tells the person to reload before trying again.
5. All 12 mutants run before the push; two Opus passes at the head.

**Added 2026-12-22 (uac-r2's later ruling):** the columns to secure are THREE, in one live step: `sprk_stageid`, `sprk_lifecycle` and `sprk_closedreasonid`. Where §10 and §11 name two, read three. What `-Verify` must prove: `def40-c-notes.md` §5.

**Added 2026-12-22 (uac-r2):** the stage, key-field and base-date changes compare the three values the caller read with the application's read of the same version, after the caller's rights are confirmed and before any rule or write. A difference is 500 `ip_check_failed`, a moved version the ordinary 409. Built as `def40-c-notes.md` §1 describes.
