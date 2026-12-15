# Task 037b slice b3a: the family wizard run's completion job (2026-12-14)

Rigor FULL. Branch `ip-r1/task-037b3` (worktree `C:\wt\ip037`), cut from `work/spaarke-ip-module-r1` at `2ead70fb10`. Slice b3a only, as the coordinator split b3 (2026-12-14). Not in this slice:
- the Decision Record (b3b);
- the creating Actions and the `rules.evaluate` trigger (b4);
- the stalled-run sweep (DEF-26 item 2).

Nothing was deployed and nothing was written to Dataverse. The schema change in the follow-up below (the creator-person column on `sprk_iprightlink`) is in source and scripts only; the coordinator runs the DEV apply.

## Follow-up: the creator-person column on `sprk_iprightlink` (owner approved; uac-r2 ruling)

The owner approved adding `sprk_createdbyperson` to `sprk_iprightlink`. uac-r2 ruled which person it names: the run's requester for a link the job writes, and the caller for a link made through RecordCreationService. The column is provenance only (condition c). This closes self-review item 2 (task 146 c1-r1).

- **Source.** `RecordCreatorPerson.StampedChildTables` lists `sprk_iprightlink`. `scripts/Set-ChildRecordCreatorPersonSchema.ps1` lists it in `$Tables` and in `$SolutionHomes` (`SpaarkeMaster` only), as for `sprk_ipwizardrun`, so that script secures, grants and verifies the column but never creates it. `scripts/Set-IpLinkSchema.ps1` creates it with the table: unsecured and empty, in SpaarkeMaster, relationship `sprk_systemuser_sprk_iprightlink_createdbyperson`, RemoveLink, menu UseCollectionName. This is the `Set-IpWizardRunSchema.ps1` precedent. SpaarkeMaster source, copied from `sprk_externalidentifier`'s column:
  - `Entities/sprk_iprightlink/Entity.xml`: the attribute, `IsSecured` 1, `IntroducedVersion` 1.4.0.0 (the solution's current version; no version bump, as for the ebilling sync);
  - `Other/Relationships/SystemUser.xml` and `Other/Relationships.xml`: the relationship;
  - `Other/FieldSecurityProfiles.xml`: one row in "Spaarke BFF-Managed Field Readers" (4/0/0) and one in "Spaarke BFF-Managed Field Writers" (4/4/4).
  The description says provenance only, never used for access. `sprk_iprightlink` was already a codified child in `config/secure-record-owner-role.json`, so it needs no `StampedOutsideCodifiedChildren` entry. `docs/data-model/sprk_iprightlink.md` lists the column and the relationship.
- **The job's link writer** passes `RecordOwnershipContext.ForChild(row) with { RequestedBy = RecordRequester.Of(requester) }`; `ApplyTo` stamps it. The requester is `IpWizardLinkWriter.RequesterOf(run)`: the re-read run row's `RequestedBy`, only when that reference is one systemuser (the row now carries `RequestedByTable`). It is never taken from the message, and there is no fallback to the BFF identity or the completer.
- **(b) No requester.** The job refuses a row with no systemuser requester after reading the run row and before any other read or write (`ip_wizard_link.no_requester`, Poisoned, the run untouched). The writer refuses the same row as a backstop: it takes the run row the job already read, and throws with the code before it reads or writes anything itself.
- **Caller-made links** get the caller through the existing c1-r1 path (RecordCreationService step 9), now that the table is listed.
- **(c) Provenance only.** No existing guard kept a stamped table's column out of access decisions. Three generic readers trusted the column on every stamped table: F3's move out of a secure record (`RecordOwnershipResolver`), the unfiled communication's creator (same file; communications only), and the people-targeting creator term (`MembershipResolverService`). They now ask `RecordCreatorPerson.IsTrustedForAccess` (stamped and not in `RecordCreatorPerson.ProvenanceOnlyTables`, which holds only `sprk_iprightlink`). The answer for every other table is unchanged, so the membership cache version needs no bump. The new ArchTest `CreatorPersonProvenanceOnlyGuardTests` pins:
  1. the provenance set, with every other stamped table still trusted (must not fire);
  2. `IsStamped` callers: exactly the stamping writers, file by file, with a reason each; a new reader fails until it asks `IsTrustedForAccess`;
  3. no server statement names the link table and the creator column together.
  Each pin has must-fire controls (an unlisted caller, one more call in a listed file, three synthetic link-creator reads) and must-not-fire controls (the real source, a definition, a comment, a statement naming one of the two).

Tests added:
- `IpWizardRunCompletionJobTests`:
  - `EveryLink_RecordsTheRunRowsRequester_NeverTheCompleterOrTheBffIdentity`;
  - `ARunRowWithNoSystemUserRequester_IsRefusedCoded_AndNothingIsWritten` (none, contact), the must-fire for (b);
  - `TheLinkWriter_HandedARunWithNoRequester_Throws_AndWritesNothing`.
- `RecordCreationServicePipelineSeamTests.CreateAsync_ACallersLink_RecordsTheCallerAsItsCreatorPerson`, a new partial over the real pipeline. The seam's scripted caller now declares the link table, its lookups and the organization-owned link type.
- The five `CreatorPersonProvenanceOnlyGuardTests`.
- The Pester case `037b b3a: lists sprk_iprightlink in $Tables with SpaarkeMaster as its only home`.

Fail-without-the-fix proofs for the follow-up. Each mutation was applied alone, the project rebuilt, and the source restored and touched (scratchpad `mutate_b3c.py`). Unit runs cover `IpWizardRunCompletionJobTests` plus the seam test, 34 tests. ArchTest runs cover `CreatorPersonProvenanceOnlyGuardTests`, `RecordOwnerAssignmentCensusTests` and the IP owner census, 96 tests.

| Mutation | Failed |
|---|---|
| M14 the writer passes no requester | 1 of 34: `EveryLink_RecordsTheRunRowsRequester_…` |
| M15 the job does not refuse a run with no requester | 2 of 34: `ARunRowWithNoSystemUserRequester_…` (none, contact) |
| M16 the writer has no requester backstop | 1 of 34: `TheLinkWriter_HandedARunWithNoRequester_…` |
| M17 a non-systemuser requester is accepted | 1 of 34: `ARunRowWithNoSystemUserRequester_…` (contact) |
| M18 the link table is not stamped (unit) | 2 of 34: `CreateAsync_ACallersLink_…`, `EveryLink_RecordsTheRunRowsRequester_…` |
| M18a the link table is not stamped (ArchTests) | 2 of 96: the provenance pin, task 146 c1-r1 |
| M19 F3 asks `IsStamped` again | 2 of 96: the `IsStamped` caller pin and its must-fire control |
| M20 people-targeting asks `IsStamped` again | 2 of 96: the same two |
| M21 the provenance set is empty (ArchTests) | 1 of 96: the provenance pin |
| M21a the provenance set is empty (unit) | 2 of 34: the caller-link and job-link tests (their `IsTrustedForAccess` assertions) |

Fixture change: `IpFactSourceRelatedRightAccessTests.WithJobWrittenLinkAsync` gives its run row a systemuser requester. Without one the writer now refuses the row, as ruling (b) requires.

Guard updated: uac-r2 191b (`ExternalDocumentNarrowingGuardTests.OtherTableListsNamingNeverTables`). `sprk_iprightlink` is a Never lineage table, so, per the guard's maintenance procedure, the `StampedChildTables` entry now names it, and `ProvenanceOnlyTables` has its own entry with a reason. Both are stamp/trust lists, not external-visibility maps.

## What b3a adds

| Step | Where | What |
|---|---|---|
| Submit | `IpFamilyWizardService.RunCompletionJobSeam` (the seam b2b left) | Whenever a commit leaves the run Completing (`IpWizardJobState.LinksPending`), it submits one `ip.wizard.run-completion` job through `JobSubmissionService`. The payload is `{"runId": "..."}` and nothing else. The idempotency key is `ip.wizard.run-completion:{runId}`, with 5 deliveries. A Failed or Completed run submits nothing. A failed submit is logged (`ExceptionType`, `RunRef`) and does not change the answer: the members stand and the run stays Completing, and the next commit of the run submits again. |
| Job | `IpWizardRunCompletionJobHandler` (new, ADR-004 `IJobHandler`, scoped) | It reads the run id from the payload; any other shape is Poisoned `ip_wizard_job.payload_invalid`. It re-reads the row through the run writer (`FindAsync`) and refuses with a code, writing nothing, when: there is no row (`run_not_found`); the run key or inputs hash does not match (`run_not_bindable`); the run is not Completing (`run_not_completing`, which covers a Failed run); or the inputs are unreadable (`inputs_unreadable`). A Completed run is Success, with nothing written. |
| Members (DEF-26 item 1) | `CompleteAsync` + `RunKeyRightsAsync` | One application read: the family's rights where `sprk_filingbatchid` = run id, keyed by member key. Each recorded member is matched with the commit's checks (parent, office and filing type as the v2 inputs record them). An unlisted right that passes is adopted and listed as `already-created`. One that fails is `run_key_right_mismatch`, not adopted. A listed right that is gone is `listed_right_missing`. A version 1 run adopts nothing new (`unlisted_not_adoptable`). |
| Links | `IpWizardLinkWriter` (new, scoped) | The fixed-body, app-only writer pinned to the job. See "Access and pin changes". |
| Progress | `IpWizardRunWriter.UpdateProgressAsync` (unchanged) | Status Completed. `sprk_members` gets the adopted rights, and `linksPending` is false for each linked member. `sprk_linkspending` stays true only for a listed member left unlinked. Reason: `ip_wizard_job.links_dropped` when anything was a coded drop, else null. The writer stamps the pending completer (b2c). A lost row-version race is a retryable Failure (`run_moved`); the next delivery finds the run Completed. |
| Failure | `ProcessAsync` + `FailAsync` | A fault (a read, an owner, a create) is a retryable Failure (`ip_wizard_job.fault`). On the final delivery (`JobContract.IsFinalDelivery`) the job re-reads the row and, if it is still Completing, writes Failed with `ip_wizard_job.links_failed`, keeping `linksPending` true. The starter's re-drive (a commit of the same run) sets the run back to Completing and submits again. |
| Inputs v2 | `IpWizardRunInputs` (`IpWizardRunToken.cs`), `IpFamilyWizardService.CarriedClaimsOf` | The canonical inputs gain `"v":2`. Each member also records `officeId` and `parent`. The run records `carried`: the basis's claimed PRIORITY claims, as the committer's composition kept them (empty for Paris, whose one claim is the basis). The JSON changes, so the hash changes. `IpWizardRunInputs.Read` reads the inputs back for the job only, after the hash check. |

## Access and pin changes (for uac-r2)

1. **New app-only write: `sprk_iprightlink` create, by `IpWizardLinkWriter.WriteAsync` only.**
   - **(1a) Every id comes from the row.** The from-rights are the job's members, and the writer filters them again against one application read of the run's family and run key; a right that is not one of them is `ip_wizard_link.not_a_run_member`. The targets are, for Paris, `run.BasisRightId` only. Otherwise they are `IpWizardRunInputs.Read(run.InputsJson).Carried`; a v1 run writes none (`carried_not_recorded`). The type is PRIORITY only, resolved by `sprk_code` as reference data (exactly one row, else a fault).
   - **The body is fixed:** fixed name text, from, to or outside office/number/norm/date, link type, `sprk_claimed` = true, `sprk_regardingipfamily` = the run's family, and the owner. `IpLinks.Shape` runs on the row as written; a refusal is `shape_refused`.
   - **The writer itself refuses** a run that is not Completing or whose hash does not match.
2. **(1b) The job runs only on a Completing run.** It refuses a status, run-key or inputs-hash mismatch with a code and writes nothing (Poisoned, not retried).
   - A Failed run is refused while it stays Failed. "A Failed run being re-driven" is handled by the commit: the starter's re-drive moves it back to Completing and submits the job again.
3. **(1c) Idempotency without `CreateOnlyRecordId`.** That helper exists only on master, and its pinned caller set is not widened.
   - The link id is derived: SHA-256 of `ip-wizard-run-link|run|from|target`, as a version 8 GUID. A Dataverse create with a preset id is insert-only: a duplicate faults and never overwrites.
   - On any create fault, the writer reads the row at that id as the application. The row counts as done only if `createdby` = `GetCurrentIdentityIdAsync()` (non-empty) and its from, type, to (or outside office + normalised number) are this link's.
   - Any other row is `ip_wizard_link.id_taken`: counted and logged, the row untouched, its content never returned. No row at all means the create faulted for its own reasons, which is rethrown for the retry.
4. **(1d) The owner** comes from `IRecordOwnershipResolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(row))`, the same question a caller-made link asks. A Secure family's links get the Secure owner. If no owner resolves, `RecordOwnerUnresolvedException` is thrown and the delivery fails and is retried.
5. **(1e) Logs** carry `RunReference(runId)`, job id, counts and codes only. No outside number, title or person.
6. **(2) Carried claims** come only from the recorded inputs. The job derives nothing as the application.
   - **2a** A carried right that no longer exists (one `In` read) is skipped as `target_gone`, never re-resolved.
   - **2b** An outside filing is written exactly as recorded, with the normalised number from the shared `IpNumberNormalizer`. There is no app-only office lookup; the test asserts that `sprk_countryregion_ref` is never queried.
   - **2c** No reader changed: the fact reader still trims links by Read on the target.
7. **New application reads.**
   - The job: `sprk_ipright` by family + run key (id, parent, office, filing type, member key).
   - The writer: the same rights (id only); the carried target ids (`In`, id only); `sprk_iplinktype_ref` by code; the link row at a taken id (createdby, from, to, type, outside office, norm).
   - None of these is returned to a caller.
8. **Pins.**
   - `IpWizardRunBindingGuardTests.Pins`: `FindAsync` and `UpdateProgressAsync` now also allow `IpWizardRunCompletionJobHandler.CompleteAsync` and `FailAsync`, with a comment giving the reason. `CallersMustReference` stays true, so a rename fires.
   - New `IpWizardRunJobWriterGuardTests`:
     - Rule 1: `IpWizardLinkWriter.WriteAsync` has exactly one caller, `CompleteAsync`.
     - Rule 2: from `IGenericEntityService`, the link writer may reference only `RetrieveMultipleAsync`, `CreateAsync` and `GetCurrentIdentityIdAsync`, and the job only `RetrieveMultipleAsync`. No update, upsert, delete or transaction. Each rule has must-fire and must-not-fire controls.
   - The job never reads `StoredCompleter` (the existing pin holds) and names no completer.
9. **Create censuses** (FR-27, task 146 and task 038): the link writer is listed as a Routed create of `sprk_iprightlink`, with the ForChild question and the refusal of any non-Owned answer. Task 146 c1-r1 passes since the follow-up listed the table as stamped.
11. **(Follow-up) The link's creator person.** Every link records who it was made for: the run's requester (job) or the caller (RecordCreationService). It is provenance only: the three generic readers that trusted the column on any stamped table now ask `IsTrustedForAccess`, which is false for the link table only. See the follow-up section.
10. **Submission**: `IpFamilyWizardService` now depends on `JobSubmissionService` (an unconditional singleton). The message carries the run id only.

## Conditions -> change -> tests

| Condition | Change | Tests |
|---|---|---|
| Submitted via the seam, run key only | `RunCompletionJobSeam`, `CreateJob`, `TryReadRunId` | `IpFamilyWizardCommitTests.RunJob_ACommitThatLeavesTheRunCompleting_SubmitsOneJob_CarryingTheRunKeyOnly`, `RunJob_AFailedCommit_SubmitsNoJob_AndItsRedriveSubmitsOne`, `RunJob_ACommitOfACompletedRun_SubmitsNoJob`, `RunJob_ASubmitThatFails_KeepsTheAnswerLinksPending_AndTheRetrySubmitsAgain`; `IpWizardRunCompletionJobTests.AMessageCarryingAnythingButTheRunKey_IsPoisoned_AndNothingIsWritten` (5 cases), `TheJobTakesTheRunFromThePayloadOnly_ASubjectOrCorrelationNamingAnotherRunIsIgnored` |
| 1b re-read, refuse mismatches | `CompleteAsync` | `ARunThatIsNotCompleting_IsRefusedCoded_AndNothingIsWritten` (Failed, Started), `AMessageNamingARunWithNoRow_OrARightInsteadOfARun_IsRefusedCoded_NothingWritten`, `ARunWhoseInputsAreNotTheInputsItsHashNames_IsRefusedCoded_NothingWritten` |
| DEF-26 item 1, adopt with the commit's checks | `CompleteAsync`, `RunKeyRightsAsync` | `ARunKeyRightTheRowDoesNotList_ARefusedCompletionsCreate_IsAdopted_Listed_AndLinked`; `ARunKeyRightThatFailsTheCommitsChecks_IsNotAdopted_NotLinked_AndIsACodedDrop` (office, filing type, parent); `ARightOfAnotherFamilyUnderTheRunKey_IsNeverAMember` |
| Links written; members' links complete; Completed | writer + `UpdateProgressAsync` | `AParisRun_LinksEachMemberToTheBasis_AsPriority_MarksEveryMembersLinksComplete_AndIsCompleted`, `ACarriedRun_WritesOnlyTheClaimsTheInputsRecord_ARightAndAnOutsideFiling_WithNoLookupOfTheOutsideFiling`, `TheJob_NamesNoCompleter_ThePendingCompleterIsStampedByTheRunWriter_AndAStartersRunHasNone`, `AStarterCompletedRun_HasNoCompleter` |
| Failed after the final delivery, with a reason | `ProcessAsync`, `FailAsync` | `AFault_IsRetried_LeavingTheRunCompleting_AndTheFinalDeliveryRecordsFailed_WithItsReason` |
| Idempotent per run key | derived link id, D3 read, row-version write | `ARedeliveredJob_AfterItsLinksWereWritten_WritesNoSecondLink_AndCompletesTheRunOnce`, `TwoDeliveriesInterleaved_WriteEachLinkOnce_TheLoserOfTheRowVersionRetries_AndItsRetryFindsTheRunCompleted` |
| 1a every id from the row | writer run-rights filter | `TheLinkWriter_HandedARightThatIsNotOfTheRun_WritesNothingFromIt`; ArchTest rule 1 |
| 1c D3 | `WriteOneAsync` catch | `ARowAtTheLinksIdThatIsNotThisWritersLink_IsLeftUntouched_AndIsACodedCountedDrop` (a person's row; the app's row that is another link) |
| 1d owner | resolver `ForChild` | `EveryLink_IsOwnedThroughTheResolver_AsAChildOfItsRows_AndASecureFamilysLinkIsTheSecureOwners` |
| 1e logs | log lines | `TheLogs_CarryIdsAndCodesOnly_NeverTheOutsideNumber` |
| 2 carried claims recorded, v2 hash bump, old runs none | `IpWizardRunInputs` v2, `CarriedClaimsOf` | `IpFamilyWizardCommitTests.RunJob_TheRunRowRecordsTheCarriedClaims_TheCommittersCompositionKept_AndNoOtherLink`; `IpWizardRunInputsTests.Version2_IsWritten_AndReadBack_…`, `Version2_NoCarriedClaims_IsAnEmptyList_NotUnrecorded`, `HashOf_WhatTheJobWritesFromTheRow_ChangesIt` (5), `Read_ARunRecordedBeforeVersion2_IsVersion1_…`, `Read_InputsThisBuildCannotRead_IsNull` (7); job `ARunRecordedBeforeVersion2_WritesNoCarriedClaim_AndAdoptsNoUnlistedRight_Coded` |
| 2a target gone | writer `ExistingRightsAsync` | `ACarriedTargetRightThatNoLongerExists_IsSkippedCoded_NeverReResolved` |
| 2b outside filing as composed | writer | `ACarriedRun_…_WithNoLookupOfTheOutsideFiling` |
| 2c a link is not access | none (the reader is unchanged) | `IpFactSourceRelatedRightAccessTests.ALinkTheRunJobWrote_ToATargetTheReaderCannotRead_DoesNotShowTheTarget_AndAnInsiderSeesIt` (the link is written by the real writer; the insider sees it, which is the must-fire half; the outsider's document equals the absent world) |

Fixture change: `IpWizardRunInputsTests.Composed` used a random office id. From version 2 the office id is an input, so the fixture now uses a fixed one; the three tests that depended on equal hashes failed until it did.

## Fail-without-the-fix proofs

Each mutation was applied alone to the source, the test project was rebuilt, and five classes were run: `IpWizardRunCompletionJobTests`, `IpFamilyWizardCommitTests` (the `RunJob_` partial included), `IpWizardRunInputsTests` and `IpFactSourceRelatedRightAccessTests`, 169 tests in all. The source was then restored and touched. The script is in the session scratchpad.

| Mutation | Failed (of 169) |
|---|---|
| M1 the commit submits no job | 3: `RunJob_ACommitThatLeavesTheRunCompleting_…`, `RunJob_AFailedCommit_…`, `RunJob_ASubmitThatFails_…` |
| M2 no carried claims recorded (`CarriedClaimsOf` returns none) | 1: `RunJob_TheRunRowRecordsTheCarriedClaims_…` |
| M3 the job skips the inputs-hash check | 1: `ARunWhoseInputsAreNotTheInputsItsHashNames_…` |
| M4 the job skips the status check | 2: `ARunThatIsNotCompleting_…` (Failed, Started) |
| M5 the job skips the commit's tuple check | 3: `ARunKeyRightThatFailsTheCommitsChecks_…` (office, filing type, parent) |
| M6 the job adopts no unlisted right | 1: `ARunKeyRightTheRowDoesNotList_…_IsAdopted_Listed_AndLinked` |
| M7 the payload accepts extra properties | 2: `AMessageCarryingAnythingButTheRunKey_…` (members, rightId) |
| M8 no Failed after the final delivery | 1: `AFault_IsRetried_…_TheFinalDeliveryRecordsFailed_…` |
| M9 the writer counts a taken id as done whoever created it (no D3) | 1: `ARowAtTheLinksIdThatIsNotThisWritersLink_…` (the person's row) |
| M10 the writer does not skip a gone carried target | 1: `ACarriedTargetRightThatNoLongerExists_…` |
| M11 the writer links from a right that is not the run's | 1: `TheLinkWriter_HandedARightThatIsNotOfTheRun_…` |
| M12 the writer applies no resolver owner | 1: `EveryLink_IsOwnedThroughTheResolver_…` |
| M13 the inputs do not record the office id | 3: `HashOf_WhatTheJobWritesFromTheRow_ChangesIt` (another office id), `RunJob_TheRunRowRecordsTheCarriedClaims_…`, `Version2_IsWritten_AndReadBack_…` |

ArchTest pins: in one mutation, `UpdateProgressAsync` was left without the job, the link writer's caller was set to `FailAsync`, and the job's Dataverse members were set to `GetCurrentIdentityIdAsync`. Four tests failed: both real-assembly rules of `IpWizardRunJobWriterGuardTests`, the real binding pin, and `AListedProgressCallerPasses`. The files were restored afterwards.

Not mutation-proved: uac-r2 ruling 2c (`ALinkTheRunJobWrote_…`). b3a changes no reader, so there is no fix to remove. The test's must-fire half (the insider sees the job's link) shows the link exists and is read.

## ADR-052 placement

A queue consumer on the BFF's main Service Bus queue (ADR-004 `IJobHandler`, registered scoped in `IpModule` like the other handlers). It is not a timer and not a new host.
- **The work** per run is a few Dataverse reads and at most (members x claims) small creates: at most 50 members, and a handful of claims.
- **Its collaborators** (the run writer, the ownership resolver, `IGenericEntityService`) are all in the BFF.
- **Retry** comes from the queue's retry and dead-letter policy (`JobContract.IsFinalDelivery`), with no hand-rolled retry.
- **Constructor:** `ServiceBusJobProcessor` builds every handler per message, so the constructor takes only `IServiceProvider` and the logger and resolves its writers in `ProcessAsync`, as `EvaluateActionJobHandler` does.

## Section 11 answers

- **`IpWizardRunCompletionJobHandler`** (new handler and DI registration).
  1. Existing: no handler completes a wizard run. `EvaluateActionJobHandler` evaluates an Action.
  2. Extension: the owner's decision 3 puts links in a background job on a server-recorded run, which is a job type of its own; `JobSubmissionService` and the processor are reused.
  3. Cost of doing nothing: a Completing run stays links-pending forever. Its links are never written, the fact read reports `linksPending`, and the rules engine never evaluates its members.
- **`IpWizardLinkWriter`** (new service and DI registration).
  1. Existing: `RecordCreationService` (the caller's link create, with the IP link rules) and its system principal.
  2. Extension: the job has no caller to create as. A new `RecordCreationPrincipal.ForSystem()` caller is not allowed while #4107 is open, and uac-r2 ruled for a fixed-body writer pinned to the job.
  3. Cost of doing nothing: the job cannot write a link.
- **Canonical inputs v2 (`"v"`, `officeId`, `parent`, `carried`) and `IpWizardRunInputs.Read`** (a new field inside an existing column, not a new column).
  1. Existing: the run row's `sprk_inputs` (b2a).
  2. Extension: this is the extension; no column is added.
  3. Cost of doing nothing: the job would have to re-derive the carried claims and the member checks as the application, which uac-r2 ruling 2 forbids.
- **`CarriedClaimsOf`**, extracted from the existing `Compose`, which now uses it, so the preview and the recorded inputs come from one function.
- **`sprk_iprightlink.sprk_createdbyperson`** (new Dataverse column; follow-up, owner approved).
  1. Existing: the standard creator-person column (task 146 c1-r1) that 38 tables carry, with its schema script, profiles and stamp path. `createdby` is the BFF application user for every link, so it names no person.
  2. Extension: this is that column on one more table, through the same script, profiles and `ApplyTo` stamp. No new mechanism writes it.
  3. Cost of doing nothing: the task 146 c1-r1 guard fails, because every child table a Routed create writes must record the person it was made for. A link would also never say whose run or whose request made it.
- **`RecordCreatorPerson.ProvenanceOnlyTables` / `IsTrustedForAccess`** (new members on an existing static holder).
  1. Existing: `IsStamped`, which answers both "stamp it" and "trust it".
  2. Extension: an extension of that holder. A separate access question is needed because uac-r2 condition c makes one stamped table's column untrusted.
  3. Cost of doing nothing: listing the link as stamped would let F3 and people-targeting use a link's creator person, which condition c forbids.
- **`IpWizardRunRow.RequestedByTable`** (new init property on an existing record). Without it the writer could not tell a systemuser requester from any other reference, as ruling (b) requires.

## Publish size (BFF hygiene section 10)

Measured 2026-12-14 against a fresh detached worktree of `origin/master` at `84cef7bb92` (since removed with `Remove-WorktreeSafe.ps1`). Same convention as b2c: `dotnet publish src/server/api/Sprk.Bff.Api -c Release -o <scratch>`, then `Compress-Archive -CompressionLevel Optimal`, PDBs included.

- **Compressed:** master 43.29 MB, branch 43.56 MB, delta **+0.27 MB**. That is below the +5 MB trigger, and far below the 55 MB review and 60 MB stop.
- **Uncompressed:** master 143.05 MB (185 files), branch 143.66 MB (188 files).
- **What the delta is:** the whole work branch against master, as in b2c. The extra files are `Azure.Communication.{Chat,Common,Identity}.dll` (dropped on master but not yet merged here), and `Spaarke.Dataverse.dll` is +195 KB. `Sprk.Bff.Api.dll` is 107 KB smaller than master's (master moved on).
- **This slice:** no package, no file, and no new CVE surface. Its own contribution is IL in `Sprk.Bff.Api.dll`.

## Self-review

| # | Finding | Class | Resolution |
|---|---|---|---|
| 1 | The census guards (FR-27 registry create, task 146 child census, task 038 IP owner census) did not list the new app-only create of `sprk_iprightlink`. | F2 | Listed as Routed in `RecordOwnerAssignmentCensusTests.Census` and `IpOwnerRuleCensusTests.Census` (ForChild question; any non-Owned answer refused). The writer's `Table` is now a literal, because the scanner resolved the non-literal const to the wrong table. `IpWizardRunCompletionJobTests` pins `Table == IpLinks.LinkTable`. The task 038 must-not-fire control is scoped to the run row's entry (its synthetic world holds only the run writer). |
| 2 | **CLOSED by the follow-up** (owner approved the column; uac-r2 ruled the person). Task 146 c1-r1 (`EveryChildTableTheServerCreatesCarriesTheCreatorPersonColumn`): every child table a Routed census create writes must carry the creator-person column (`RecordCreatorPerson.StampedChildTables` and `scripts/Set-ChildRecordCreatorPersonSchema.ps1`). `sprk_iprightlink` does not, so this ArchTest fails. | F (not fixed) | Fixing it needs a schema change (a new column on `sprk_iprightlink` in SpaarkeMaster) and a ruling on which person a job-written link names: the run's requester (the decider) or no one. It also stamps every caller-made link through RecordCreationService. Resolved: see the follow-up section; c1-r1 passes. |
| 3 | A `Completed` run can keep `sprk_linkspending` = true when a listed member's right is gone. | K2 | The fact read uses the run's status (Completed or not), not the column. The reason `links_dropped` records the drop. |
| 4 | A member with a coded link drop (`target_gone`, `id_taken`, `shape_refused`) is marked `linksPending` = false. | K1 | The drop is permanent and coded; pending forever would stall the rules engine. The run's reason is `links_dropped`. The Decision Record (b3b) can carry the counts. |
| 5 | A submit that fails after a Completing commit leaves the run Completing with no job until the next commit of the run. | K3 | Logged with the run reference. Recovery is the starter's retry, or the stalled-run sweep (DEF-26 item 2, out of scope). |
| 6 | The interleave test runs the second delivery inside the first's progress write. Two real concurrent processes could interleave elsewhere: both create the same link id, one faults, and its D3 read finds the other's row. | K1 | Covered by the D3 path (`ARedeliveredJob_…`, `ARowAtTheLinksIdThatIsNotThisWritersLink_…` case 2) and the row-version write. |

## Known limits

- **K1 inputs drift for a completer who reads less.** The carried claims depend on what the committer can read. A completer (b2c) who cannot read a carried target composes other inputs and is refused as inputs drift, so that run must be completed by someone who can read the targets, or by its starter. Tokens issued before this change hash as version 1 and drift once, within the one-hour token life.
- **K2 version 1 runs.** A run recorded before this build (any run started on DEV before b3a deploys) writes no carried claims and adopts no unlisted right. Both are coded: `carried_not_recorded`, `unlisted_not_adoptable`, and the reason `links_dropped`.
- **K3** No Decision Record (b3b), no creating Action and no rules trigger (b4), no stalled-run sweep (DEF-26 item 2).
- **K4 an unanswered submit.** See self-review item 5.
- **K5 a Paris basis that is gone** is `target_gone` (the basis is checked like a carried target), not a fault.
- **K6 (follow-up) the plain membership mode follows the lookups that metadata discovery finds.** `GET /api/users/me/memberships/sprk_iprightlink` and `LookupUserMembership` without targeting (`MembershipResolverService`, neither people-targeting nor access-conferring) follow metadata-discovered systemuser lookups, not `StampedChildTables`. On this table that now also returns the link ids where `sprk_createdbyperson` is the caller, read app-only. So a requester can list the ids of their runs' links after losing read access to them. It returns ids only and grants nothing (a link's row is still read through the access gate). It matches every table that has a systemuser lookup, so excluding this one column from discovery would be a special case with no access gain. Accepted as a known limit (no exclusion from discovery). The access-conferring branch reads only registry columns.
- **K7 (follow-up) DEV order.** The column must exist and `Set-ChildRecordCreatorPersonSchema.ps1 -Verify` must exit 0 before a BFF with this change deploys: every link create names the column, and Dataverse refuses a create that names a missing column. Order: `Set-IpLinkSchema.ps1 -Apply` (creates it), then `Set-ChildRecordCreatorPersonSchema.ps1 -Apply` and `-Verify`. A run whose row has no systemuser requester is refused by the job (`ip_wizard_link.no_requester`) and stays Completing indefinitely: there is no retry that can fix the row. It is logged, and in practice cannot happen, because every commit sets the requester.

## uac-r2 pass 1 (b3a) fixes

Verdict CHANGES, tests only: no product code changed.

- **F3 the provenance-only guard counted only calls.** `CreatorPersonProvenanceOnlyGuardTests.IsStampedCall` counted `IsStamped(`, so a new access reader using `tables.Where(RecordCreatorPerson.IsStamped)`, a `Func` taken from it, or `RecordCreatorPerson.StampedChildTables.Contains(table)` passed all five pins. Now every `\bIsStamped\b` token in `src/server/**` counts (the `bool IsStamped(` definition, `//`, `///` and `/* */` comments and `cref` attributes are excluded; the per-file counts in `IsStampedCallers` are unchanged and still agree), and a new pin, `StampedTableSets_AreReadOnlyInTheirDefinitionFile`, allows `StampedTables` and `StampedChildTables` in `src/server/**` only in `RecordCreatorPerson.cs`. No other src file reads either set today (the schema agreement tests read them from `tests/`), so the allowed set is that one file. Must-fire controls, over in-memory text: the method group, the `Func<string,bool>` assignment, `nameof`, and a direct `StampedChildTables.Contains(x)` / `foreach` over `StampedTables` in another file. Must-not-fire controls: line, doc and block comments, a `cref`, the definition, and `RecordCreatorPerson.cs` itself. Proof: with the old token pattern restored, `IsStampedGuard_FiresOnTheMethodGroupAndFuncForms` fails (Assert.Equal collections differ); the set pin has its own must-fire control.
- **F4 "refused after reading the run row and before any other read or write" was not pinned.** `ARunRowWithNoSystemUserRequester_IsRefusedCoded_AndNothingIsWritten` (both cases) now also asserts the test world's `Queried` log holds neither `sprk_ipright` nor `sprk_iplinktype_ref`, so the requester check cannot move below `RunKeyRightsAsync`. Proof: with the check moved just after `RunKeyRightsAsync`, both cases fail (`Queried` held `sprk_ipright`); the handler was then restored exactly.
- **Accepted: the Readers 4/0/0 grant shows a link's requester to anyone who can read the row.** `sprk_createdbyperson` on a link is provenance only: it decides no access, and a reader of the row sees who it was made for, as with any column. Not a defect.
- **K6 and K7** reworded above (the plain membership mode returns link ids by the creator column, ids only; a run with no systemuser requester stays Completing).

## uac-r2 pass 2 (b3a) fixes

Verdict CHANGES, tests only: no product code changed.

- **F3 the provenance-only guard was statement-level only.** `CreatorPersonProvenanceOnlyGuardTests` now carries a file-level ratchet, `CreatorColumnFiles`, in the style of `IsStampedCallers`: every `src/server/**` file that names `sprk_createdbyperson` in any form (the logical name or `_sprk_createdbyperson_value` in any quote style or none, FetchXML, OData; `RecordCreatorPerson.Column/ValueColumn/NavigationProperty`; `RecordCreatorPersonColumn.LogicalName/NavigationProperty`, after comments and `cref` are stripped) is listed with its reference count and a reason (33 files, 82 references). A new file, or a count that goes up or down, fails. It catches the shapes the statement check missed: a multi-line `QueryExpression`, single-quote FetchXML, an OData `sprk_iprightlinks?$filter=_sprk_createdbyperson_value ...`, a table held in a variable, and a reader that never asks `IsStamped` or `IsTrustedForAccess`. The statement-level link check is kept as a second layer (the swap case: a listed file keeps its count but one reference becomes a link read); its link pattern is widened to `sprk_iprightlinks?` in any quote style or none. Kept unchanged: the `IsStamped` token test and the stamped-set test (different tokens, not replaced). Controls: must-fire (multi-line `QueryExpression`, single-quote FetchXML, OData filter, table in a variable, a new unlisted reader file, a listed file with one more, one fewer and no references); must-not-fire (a line, doc, block and `cref` mention, a longer name, the real files at their listed counts).
- **F3 behavioural tests on the real readers with a link row.** Copied from the two existing "unstamped table" tests, in their own files and harness: `RecordOwnershipResolverTests.Reparent_OutOfASecureRoot_OnAnIpRightLink_TheCallerNamedInItsCreatorPerson_IsNotAdmitted` (a link in a secure family, `sprk_createdbyperson` = the caller, `createdby` = the application user: refused `NotFullAccessOrCreator`) with its control (a human `createdby`, and a Full Access holder, are still admitted), and `MembershipResolverPeopleTargetingTests.People_AnIpRightLink_HasNoCreatorPersonTerm_ItsColumnIsProvenanceOnly` (the people query for `sprk_iprightlink` has no `sprk_createdbyperson` condition). Mutation proof: with `RecordCreatorPerson.IsTrustedForAccess` changed to also trust `sprk_iprightlink`, both new must-fire tests fail; the source was then restored exactly (`git checkout`).
- **F4 "refused before any read" was wrong.** The handler reads the run row first (`IpWizardRunCompletionJobHandler.ProcessAsync`, the requester check is after the status check, near :170). Reworded here, and in the test's `because` text, to "refused after reading the run row and before any other read or write".
- **Counts.** ArchTests 3617 passed, 0 failed (D7-1 did not fail here). Filtered suite (`RecordOwnershipResolver|MembershipResolver|IpWizardRunCompletionJob|CreatorPerson|RecordCreationServicePipelineSeam`) 806 passed, 0 failed.

## uac-r2 AGREE (2026-12-15) at 9937792eef

Two passes are complete.

- **K (recorded):** the shared `CodeLines` comment stripper cuts each line at its first `//`. A `//` inside a string literal (a URL, say) earlier on the same line as a creator-column reference hides that reference from the file ratchet. This is shared with the existing guards, so it is left unchanged.
