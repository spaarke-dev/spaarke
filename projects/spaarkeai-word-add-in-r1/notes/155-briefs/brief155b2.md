Task 155, part 155b-2: the Outlook .eml save (product change).

Read the "Setup and rules" and "Read first" sections of C:\Users\RALPHS~1\AppData\Local\Temp\claude\209538ce9c5d7b60\7f04408f-387f-4eed-87c1-8a2e70d5a445\scratchpad\brief155-impl.md. Everything in them applies.

HEAD = the 155b-1 commit (the test host). The host's seeding API is given at the end of this brief. Two commits: tests (failing), then the implementation. Do not push.

Out of scope: attachment children, the standalone attachment save and the worker fallback (part c); the linkers (part d). Do not add the filing to the job payload (part c does).

## Decided design (do not re-derive; verified on the code by the previous run)

**Scope of the change.** In `OfficeService.SaveAsync`, right after `emailCommunicationResolved = true;` and before the owner step (`_ownershipResolver.ResolveOwnerAsync(... DocumentOwnershipOf ...)`, about `OfficeService.cs:820-822`). It applies only for an Email save with no submission, `attachmentAdd` null, not a named add, and a non-empty C.
- Read C app-only with `EmailDocumentFilingMirror.CurrentColumns`.
- **Only when the save reconciled to an EXISTING C** (`ReconciledToExisting`): `PlanAsync` against a probe .eml (`sprk_isemailarchive = true`, `sprk_relatedcommunication` = C, no filing link) with `RequestedBy = RecordRequester.OfObjectId(userId)`.
- **New capture:** no plan; it takes the D3 path below.

**1. The plan is Filed (C is Resolved, filed to X):**
- **M5 probe:**
  - Call `_callerAccess.GetCallerRightsForRecordsOrUnknownAsync(token, targets)` over EVERY record in the plan's columns (primary + related). Get entity sets from `EntityAccessFilter.TryResolveEntitySet`.
  - It refuses on a null entry, an unmapped type, or a missing Read or AppendTo (`AccessRights.AppendTo = 1 << 5`).
  - The refusal is byte-for-byte `EntityAccessFilter`'s 403 (`EntityAccessFilter.cs:314-325`): title "Forbidden", `InsufficientRightsDetail`, errorCode OFFICE_009, reasonCode `insufficient_rights`, `entityType` = the PICK's type, never X's.
  - Extract that 403 into one internal static builder that the filter and the save both use; the filter's output must stay identical (its existing tests prove it).
  - Mark the save's error with `SaveError.Details = "insufficient_rights"` (no new member), and add an optional `targetEntityType` parameter to `MapSaveErrorToProblem`.
  - Nothing is written before this point: no job row, no upload, no document, no change to C.
- **Owner:** the plan's owner. The `DocumentOwnershipOf` call stays, so guard G3 still counts it, but its result is not used when Filed. A Filed plan whose owner is not a team refuses with OFFICE_022.
- **Container:** `ResolveContainerAsync(request with { TargetEntity = X's primary }, ...)`. The job payload keeps the pick until part c.
- **Create:**
  - Add an optional parameter to `OfficeDocumentPersistence.CreateDocumentWithSpePointersAsync` carrying the filing targets (the plan's `EntityReference` columns), the access value and the access record.
  - Apply it AFTER `ApplyEmailCommunicationOutcome` (so `sprk_relatedcommunication` = C stays in the same create), through `EmailDocumentFilingMap.TryApply`.
  - `TryApply == false` → the OFFICE_009 refusal above, nothing written. TryApply runs at the create, after the upload, so run a dry `TryApply` on a scratch request at the probe point, so that this refusal also happens before any write.
  - The mapping source becomes X automatically, because `Association` is replaced by X's direct column. State that in the report.
- **After the create:** `AfterCreateAsync(documentId, C, current, plan)`, only when the content was not a duplicate.
- **`EmailFiledTo`:**
  - Set it when the plan's primary is not the pick.
  - The name comes from an app-only read of `RegardingRecordType.GetPrimaryNameField(table)`; omit the member if the name can't be read.
  - Read access is proven by the M5 probe.

**2. C is Resolved but the plan is undecided (uac-r2 approved: refuse before any write, naming no record):**

| Outcome | Refusal |
|---|---|
| `owner_refused` | OFFICE_022 with `SaveOwnerRefusalMessage(null, filedToRecord: true)` |
| `communication_unreadable`, `owner_unreadable`, `access_unreadable`, `plan_fault`, or `LeftAsBuilt` | OFFICE_014, retryable |
| `filing_conflict`, `access_undecided` | OFFICE_014, not retryable (the existing `Retryable = unavailable` shape, about `OfficeService.cs:726-735`) |

**3. C is not Resolved, or a new capture (owner D3: the filing stays on the pick):**
- The lookups, container, owner and mapping source are the pick's, exactly as today.
- Access: `DecideAccessOnlyAsync(staged row = the pick's direct lookup + sprk_relatedcommunication = C, C)`.
  - Decided → write its value + record in the same create. This replaces today's `AccessPermission = null`.
  - **Undecided → NEVER refuse.** Create the .eml fail-closed: Restricted with the provisional marker `AccessInheritance.OwnNarrowingUntilEmailIdentified(Restricted)`, linked to C, in the same create.
- uac-r2's conditions:
  - (a) Use only that one setter. `AccessInheritanceProvisionalMarkerGuardTests` allows only `OfficeDocumentPersistence.ApplyEmailCommunicationOutcome` to call it. Route the D3 fallback through `ApplyEmailCommunicationOutcome`, for example by passing an "access undecided" flag into it. Only if that is impossible, widen the guard's allow-list by exactly one named caller, and say so in the report. Never write the marker by hand; never bypass the guard.
  - (b) The value, the marker record and the link are all written in the same create.
- uac-r2 confirmed that a new capture decides at once (a parentless C is a top whose null value counts as Standard), so a new-capture save is never refused for this reason.

## Tests (NEW files; write them first; confirm each fails for the right reason)
1. C Resolved to X, pick Y: C is unchanged; the .eml carries X (direct + related), X's container and owner; `EmailFiledTo` names X.
2. The caller can't Read X → the filter's exact 403 body with the pick's `entityType`; no job row, no upload, no document, no change to C; X is not named anywhere in the body.
3. The caller lacks AppendTo on one related record → the same refusal; nothing written.
4. A secure X the caller can't read → nothing created; no `sprk_createdbyperson`.
5. New capture with pick Y → unchanged (lookups, container, owner, mapping source Y); no `EmailFiledTo`; the access value is decided (Standard).
6. D3: an existing C Suggested to Z, pick Y → the .eml is on Y; no `EmailFiledTo`.
7. M6 (use the external-narrowing harness of `EmailDocumentFilingMirrorExternalPlaneTests` where the Office host can't show visibility; say which you used):
   - 7a: an unfiled, hand-Restricted C → the .eml is Restricted, `sprk_relatedcommunication` = C, team owner, hidden from a contact of the record before any reconciler pass.
   - 7b: a Standard C with an inherited Restricted value → Restricted.
   - 7c (must fire): a .eml created under a C that reads Restricted is hidden from an external caller.
   - 7d: C filed to a Standard matter and hand-set Restricted → the .eml gets the matter's value (Standard) and is hidden from an external caller while C still reads Restricted.
8. Refusal classes for an undecided Resolved C, each with nothing written:
   - a transient read fault → retryable OFFICE_014;
   - `owner_refused` → OFFICE_022;
   - `filing_conflict` → non-retryable OFFICE_014.
9. uac-r2's D3 fallback tests (must-fire controls):
   - 9a: an undecided D3 decision → the .eml is Restricted, with the provisional marker and the link to C, in the create.
   - 9b: one reconciler/refresh pass with readable parents releases it to the floor. Copy how the existing provisional-marker release tests drive the pass.
   - 9c: a hand-set Restricted after the save stays after that pass.
10. The filter's 403 builder extraction: the filter's existing tests stay green unchanged. That is the proof; add no new test for it.

Fail-before seeds:
- (i) skip the M5 probe → tests 2 and 3 fail; restore, touch, rebuild → they pass.
- (ii) drop the `sprk_relatedcommunication` stage on the .eml → 7c fails; restore and touch.
- (iii) in the D3 fallback, write Standard instead → 9a fails; restore and touch.

## Gates
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- `FullyQualifiedName~Office`, `EmailDocumentFiling`, `ReconciledEmailFiling`, `SaveResponse`, `RecordOwnership`, `DocumentAssociation`, `OfficeDocumentSaveGuard`, `EntityAccessFilter`, `AccessInheritance`, `ExternalDocumentNarrowing`: all pass, compared with 155b-1's after numbers. List pre-existing failures with evidence.
- `dotnet test tests/Spaarke.ArchTests/`: all pass.
- `dotnet format` on the files you changed.

## Report
- Files changed.
- The commit SHAs.
- The test names and the fail-before evidence for (i), (ii) and (iii).
- The gate numbers.
- How the D3 fallback reaches the one setter (or the guard change).
- §11 lines for: the new constructor dependency, the new persistence parameter, the 403 builder, and the `MapSaveErrorToProblem` parameter.
- Anything found wrong.

## 155b-1 host seeding API (HEAD 4c9dd4569c; Office filter baseline: 1478 pass / 0 fail / 7 skip; the run takes ~26 min)
The API is `OfficeEmailFilingFacts` (`tests/integration/contract/Api/Office/OfficeEmailFilingFacts.cs`). Seed it before the first request.

**Where to reach it**
- On the version-save host: `world.EmailFiling`. The factory takes it from the world.
- On the base host: `factory.EmailFiling`.

**Seeding methods**
```csharp
void SeedCommunication(Guid communicationId, int? associationStatus = null, EntityReference? primary = null,
    IEnumerable<EntityReference>? alsoFiledTo = null, int? accessPermission = null, bool isEmail = true)
void SeedParentAccess(string entityLogicalName, Guid recordId, int? accessPermission)
void FaultParentRead(string entityLogicalName, Guid recordId)
void SetCallerRights(Guid recordId, AccessRights? rights)  // null = unknown
```

**Defaults**
- An unseeded C answers as an unfiled email with no association status.
- An unseeded parent answers Standard.
- Caller rights default to full: `OfficeEmailFilingFacts.DefaultCallerRights`.

**Faults**
- To fault C itself, use `world.FaultingCommunicationReads`.

**Caveats**
- Hosts that replace `CallerRecordAccessProbe` themselves don't get `SetCallerRights`; seed through their own probe instead.
- `GetCallerRightsForRecordsAsync`, the non-"OrUnknown" variant, still answers from the loose mock. Use `GetCallerRightsForRecordsOrUnknownAsync` in the product.

The smoke tests in `OfficeHostEmailFilingDecisionSmokeTests.cs` show the usage.
