Task 155, part 155b: the Office .eml save. This is the second of four sequential parts.

Read the full brief first: C:\Users\RALPHS~1\AppData\Local\Temp\claude\209538ce9c5d7b60\7f04408f-387f-4eed-87c1-8a2e70d5a445\scratchpad\brief155-impl.md
Its "Setup and rules", "Read first" and STOP conditions all apply. Do ONLY the scope below.
- Part c (attachment children, the standalone attachment save, the worker fallback create) and part d (linkers) come later. Do not touch `UploadFinalizationWorker`, the standalone attachment save, `CrossPathLink` or the sweep job, beyond carrying nothing.
- Part c will need the decided filing in the job payload. Do NOT add it now; part c adds it.

HEAD is 6bd87990d0, after part 155a. The worktree is clean.

## What part 155a added (use it; do not re-create it)
In `Spaarke.Dataverse/Models.cs`:
- `CreateDocumentRequest.RelatedFiling` (`[JsonIgnore]`, internal set). It is staged in the one create by `DataverseServiceClientImpl.StageDocumentRelatedFiling`.
- `EmailDocumentFilingMap.TryApply(CreateDocumentRequest request, IReadOnlyDictionary<string, EntityReference?> targets)`.
  - It takes record lookups only, so filter `Plan.Columns` down to the `EntityReference` entries.
  - A direct column's record replaces `Association`; the others go to `RelatedFiling`.
  - It returns false and sets nothing on a bad input. Treat false as a fault: refuse the save the same way as a non-existent target, and write nothing.

In `Sprk.Bff.Api`:
- `SaveResponse.EmailFiledTo` (`EmailFiledToReference { EntityType, Id, Name }`, omitted when null).
- On `EmailDocumentFilingMirror.CreateFiling` (all internal):
  - `PlanAsync(...)`: the existing method.
  - `Task<CreateFilingResult> AfterCreateAsync(Guid documentId, Guid communicationId, Entity? current, Plan plan)`. Here `current` = C as `PlanAsync` read it, and it is required for a Filed plan.
  - `Task<AccessDecision> DecideAccessOnlyAsync(Entity staged, Guid communicationId, CancellationToken ct)`. `AccessDecision(bool IsDecided, int? Permission, string? Record, string? ReasonCode)`. `IsDecided == false` means fail closed.
  - `AddCreateEntryAsync`: not needed in b.

## Order found in `OfficeService.SaveAsync` (verified on master by the previous run)
capture (`CaptureWithOutcomeAsync`) → `ReconciledEmailFiling.FileIfUnfiledAsync` → `ResolveEmailCommunicationAsync` → owner (`DocumentOwnershipOf` on the pick) → container (`ResolveContainerAsync`) → job row (`_jobs.CreateAsync`) → upload → create (`OfficeDocumentPersistence`).

The plan and the M5 probe go between the communication read and the owner step. Do not reorder anything else.

## Scope (155b): the .eml document of an Outlook email save
Follow the full brief §A items 1, 2, 3, 4, 7 and 8, for the .eml only:
1. **ReconciledToExisting AND the plan is Filed:**
   - The .eml takes the plan's filing through `EmailDocumentFilingMap.TryApply`, plus the plan's owner team and the plan's Access Permission + inheritance record.
   - `sprk_relatedcommunication` = C is kept.
   - The container is resolved from X's primary record.
   - The field-mapping source is X's primary record. Find where the Office create's mapping source is chosen and make it the record actually written.
   - C is never moved.
2. **M5 probe:** `CallerRecordAccessProbe` checks, as the user, Read + AppendTo on every record in the plan's slots (primary + related) BEFORE the owner step, the job row and the upload.
   - Any "no", or a fault, refuses the whole save with the same status and body as the existing inaccessible-pick refusal (copy it exactly).
   - Nothing is written: no job row, no upload, no document, no change to C.
   - The refusal never names X.
3. **ReconciledToExisting but NOT Resolved (owner D3, "keep the user's pick"):**
   - The lookups, container, owner and mapping source are Y's, as today.
   - The Access Permission comes from `DecideAccessOnlyAsync` on the staged row (Y's lookup + `sprk_relatedcommunication` = C). Today `ApplyEmailCommunicationOutcome` writes null.
   - `IsDecided == false` → follow what `CreateFiling` does for an undecided access value. Read `CreateAsync` / `DecideAsync`: if it creates unfiled with a retry entry, the Office save must NOT silently create an unrestricted document. In that case STOP and report what the helper does and what you propose.
4. **New capture (the save created C):** the lookups, container, owner and mapping source are Y's (unchanged); the access value follows rule 3.
   - If a new capture's plan would file anywhere other than Y, keep Y (escalation trigger 1).
5. **After the create, when the plan was Filed:** call `AfterCreateAsync`.
6. **`EmailFiledTo`:** set it when the plan was Filed to a primary record other than Y AND the caller holds Read on it (the M5 probe already proves Read). Name = that record's primary name, read the way the save already reads names. Omit it otherwise.
7. **Wiring:** `OfficeService` needs `EmailDocumentFilingMirror.CreateFiling` (or the mirror) injected.
   - Register it the way `ReconciledEmailFiling` gets the mirror; do not add a second registration of the same type.
   - Update every Office test factory that builds `OfficeService`.

## Tests (write first, in NEW files; confirm each fails for the right reason)
Brief tests 1–7, for the .eml:
1. C Resolved to X, pick Y: C is unchanged; the .eml carries X (direct + related); X's container and owner; mapping source X; `EmailFiledTo` names X.
2. The caller cannot Read X → refused with the non-existent-target body; no job row, no upload, no document, no C change; X is not named.
3. The caller lacks AppendTo on one related record → refused, nothing written.
4. Secure X the caller cannot read → nothing created; no `sprk_createdbyperson`.
5. New capture with pick Y → unchanged (lookups, container, owner, mapping source Y); no `EmailFiledTo`.
6. D3: an existing C Suggested to Z, pick Y → the .eml is on Y; no `EmailFiledTo`.
7. M6:
   - (a) an UNFILED, hand-Restricted C → the .eml is Restricted, with `sprk_relatedcommunication` = C and a team owner, and hidden from a contact of the record before any reconciler pass (copy 158's way of asserting contact visibility);
   - (b) a Standard C with an inherited Restricted value → Restricted.
   - Do NOT test a C filed under a record with a hand-set Restricted: that question is with uac-r2. Note it in your report.

Fail-before seed: break the M5 probe (e.g. skip it), confirm tests 2–3 fail, restore it, touch the file, rebuild, and confirm they pass.

## Gates
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- Your tests, plus the filtered suites `Office`, `EmailDocumentFiling`, `ReconciledEmailFiling`, `SaveResponse`, `RecordOwnership`, `DocumentAssociation` and `OfficeDocumentSaveGuard`: all pass.
  - The Office filter is large. Run it with the class filter `FullyQualifiedName~Office`.
  - List any failure that also fails at 6bd87990d0, with evidence.
- `dotnet test tests/Spaarke.ArchTests/`: all pass.
- `dotnet format` on the files you changed.

## Report
- Files changed (`git diff 6bd87990d0 HEAD --stat`).
- The commit SHAs.
- The test names and the fail-before evidence.
- The gate numbers.
- The exact point in `SaveAsync` where the plan and the probe run.
- How the mapping source is chosen now.
- What the undecided-access case does.
- The §11 line for any new member or registration.
- Anything found wrong.
