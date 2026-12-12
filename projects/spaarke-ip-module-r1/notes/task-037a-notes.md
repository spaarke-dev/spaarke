# Task 037a: the family wizard's Decision Record kind (no Signal) — state (2026-12-11)

Rigor FULL. Branch `ip-r1/task-037` (worktree `C:\wt\ip037`), from `work/spaarke-ip-module-r1` at aa1811e997. Slice 037a only (owner decision 2026-12-11: a `DecisionRecordWriter` wizard kind with no Signal, like task 023). 037b (the commit, the ADR-004 job, priority links) and 037c are NOT started. Nothing deployed, no Dataverse writes.

## What was built

- **`DecisionActionCatalog`**: a closed set of its own, `ip-family-wizard-commit` (`IpFamilyWizardDefinitions`, `TryGetIpFamilyWizard`, `IpFamilyWizardActions`). Gate Tier2b, reversible, record-of-truth impact; class Judgement; label "Create family members"; parameters `basisRight` (Lookup `sprk_ipright`, required) and `action` (Text, required). Its static check refuses a code that clashes with the Signal, billing, Record Procedure or IP close sets.
- **`DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync`** (internal; the IL guard allows no caller yet):
  - validate (ids non-empty; action in `IpWizardActionMap.Actions`; 1..200 members in all; created ids distinct, non-empty, not the basis; refused members: index 0..199 distinct, member key null or of the wizard key's shape, refusal code of a code's shape);
  - key `ip-family-wizard-dr-{runId:D}` from the run ALONE, record id `DecisionRecordIdOf(key)` set unconditionally (as the IP close), filed under the family (`sprk_regardingipfamily`, the family is its own core);
  - keyed lookup on the family (writer-created rows, the wizard code) -> AlreadyRecorded or refusal; core check (the resolved core must be this family, else SubjectUnfileable); one create through the shared `CreateAsync`;
  - on the duplicate-id fault: re-lookup on this family -> AlreadyRecorded; else read the id's holder: this writer's wizard record (on another family) -> `ReviewInvalid` (permanent); any other holder -> `IpFamilyWizardLookupFailed` (retryable).
  - The record names the caller as requester (`sprk_createdbyperson`, through the ownership question) and decider (`sprk_confirmedby`). Its one taken step carries `basisRight`, `action` and `refusedMembers` [{index, memberKey, code}], and its written rows are the created rights. The fact snapshot carries runId, familyId, basisRightId, action and the two counts. Logs: ids and counts only.
- **`DecisionRecordRefusalReason.IpFamilyWizardLookupFailed`** (new) and its line in `RecordProcedureDecisionJob.RefusalClasses` (Retryable; that test requires every reason classified).

## Decisions (flag to uac-r2)

1. **The hash covers code, family, run, basis, action and confirmer, not the created/refused lists.** A retry of the run with other lists returns the FIRST record (AlreadyRecorded); another basis, action or person is `ReviewInvalid`. **Open for 037b (review finding 1):** a re-commit that creates the missing members of a partly failed run would get AlreadyRecorded and the record would keep the first lists. 037b must choose: (a) the job writes the record only when the run is final, re-deriving the lists on the server; or (b) the lists join the hash, so a differing retry is refused loudly and the job handles it. Not decided here.
2. The derived id is NOT routed through `KeyedEntry` / `DerivedRecordIdEntriesByDefault` (that set is pinned by EB-D-251); like the IP close it is set on the plan.
3. No Build/Commit split as in 023: the record is written alone after the rights exist (owner decision 3), so the single `CreateRequest` stays in `CommitIpCloseAsync`.
4. The member-key shape is three to six `|`-separated identifier segments (task 053 adds class/design parts), checked by shape, not meaning.

## Isolation (no Decided read lists it)

By construction: `DecidedRecordsFetch` lists only records whose steps hold resolved Signals (the wizard stores `[]`); the gate read requires `sprk_regardingcommunication`; the code is in no `SignalLessKinds`; `LineageColumnByCoreEntity` has no `sprk_ipfamily`. Other readers (`DecisionCommitService.FindRecordAsync`, `SignalReevaluationJob`, `SignalSuppressionService`) do not list records. Proven by `SignalReadRouteTests.IpFamilyWizard` (behaviour + pin; the pin is the one that fires on a `SignalLessKinds` change, checked by mutation).

## Guards and Services/Signals changes (for uac-r2)

- `DecisionRecordWriter.cs`: the entry, the request types (`IpFamilyWizardDecisionRecordRequest`, `IpFamilyWizardRefusedMember`), the key (`IpFamilyWizardDecisionKey`), the refusal reason, the private helpers.
- `Actions/DecisionActionCatalog.cs`: the wizard set.
- `RecordProcedureDecisionJob.cs`: one reason-map line (another project's file, additive).
- New ArchTest `IpFamilyWizardDecisionCallSiteGuardTests`: the entry is declared once, internal, and has NO allowed caller (037b adds its job's method with uac-r2 sign-off); its validation and review shape are referenced only by the entry. Must-fire controls: direct call, method group, lambda, expression tree, missing caller, overload.
- New route test `SignalReadRouteTests.IpFamilyWizard.cs`; `DecisionCatalogUserTextTests` now covers the wizard set.
- **Guard exemption (uac-r2 191b, `ExternalDocumentNarrowingGuardTests.OtherTableListsNamingNeverTables`)**: one new entry, `DecisionActionCatalog::IpFamilyWizardDefinitions` -> [`sprk_ipright`], because the `basisRight` Lookup parameter names the right. It is a catalog parameter, not an external-visibility map (the same reason as 023's `DecisionRecordRegardingLookupByEntity`).
- No route ledger, access, secure-list or census change.

## uac-r2 acceptance condition (2026-12-11), done

The refused-member list is readable by every family reader, so a duplicate whose existing row was found as the application, or behind a wall, is stored under the SAME code as one the caller can see. The writer now accepts only `DecisionRecordWriter.IpFamilyWizardStorableRefusalCodes`, a closed list of declared `IpRefusalCodes`. It holds the caller-visible duplicate codes (`ip_member_duplicate_open`, `ip_member_possible_duplicate`, `ip_identity_duplicate`) and the uniform `ip_record_not_found`, with no walled, hidden or access code. Any other code is refused before any read. `IpFamilyWizardRefusedMember` has no field for another row's id. Pinned by `TheStorableRefusalCodes_AreAPinnedAllowList_…` (exact list; adding a code needs uac-r2 review), `ARefusedMember_HasNoFieldForTheOtherRowsId_…` and `ARefusalCodeOffTheAllowList_IsRefused_BeforeAnyRead` (4 must-fire cases; all 4 fail against the old shape-only check).

## Gotcha

- Restoring a file with `Copy-Item` keeps the backup's older timestamp, so the next incremental build skips it and the assembly keeps the mutation. Touch the restored file (`LastWriteTime = Get-Date`) before rebuilding.

## Preconditions for 037b (from the adversarial pass)

- Record each run on the server, bound to its family and caller, and pass only a recorded run (today the preview accepts any GUID as run id; finding 2).
- Call `SecureChildShareSynchronizer.SyncChildAsync` after a written AND an AlreadyRecorded result, as the other callers do (finding 5).
- Pass only member keys built by `IpFamilyWizardService` (finding 6: shape only).
- Engine-started runs (`CreateFamilyMembers`, BFF identity, "Rules engine" actor): this kind needs a person as decider; decide a system-decider variant or exclude engine runs (finding 4).
- Decide decision 1 above.

## Known limits

- The derived record id is derivable (084h-5 limit): a person with create rights could take it first; the writer then refuses (retryable), never writes a second record.
- The IL guard matches by name; a copy of the body under another name that does not reuse the validation and review helpers is not caught.
