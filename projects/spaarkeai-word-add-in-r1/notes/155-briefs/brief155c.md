Task 155, part 155c: the attachment documents of an Outlook save, the standalone attachment save, and the worker's fallback create.

Read first:
- the "Setup and rules" section of `notes/155-briefs/brief155-impl.md` (all of it applies), in the main worktree C:\code_files\spaarke-wt-spaarkeai-word-add-in-r1\projects\spaarkeai-word-add-in-r1\;
- `brief155b2.md` beside it: the decided design for the .eml, which this part extends.

HEAD is 8870fd5963 in C:\wt155:
- 155a: bf3c8db96f, 6bd87990d0
- 155b-1: 4c9dd4569c
- 155b-2: 70fe232e1e, 868364ff66, 8870fd5963 (F1)

The worktree is clean. Check `Get-Process testhost` before building. Make two commits (the tests, failing; then the implementation). Do not push. Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## What 155b-2 built (reuse it, do not duplicate it)
- In `OfficeService.SaveAsync`, an Email save that identifies C decides the .eml's filing:
  - Filed plan: X's filing, owner, container and access value, the M5 probe, and `EmailFiledTo`.
  - Undecided Resolved plan: the refusal table.
  - D3 / new capture: the pick, `DecideAccessOnlyAsync`, and the provisional Restricted fallback through `ApplyEmailCommunicationOutcome`, the one setter.
- `OfficeDocumentPersistence.CreateDocumentWithSpePointersAsync` takes the `EmailFilingAtCreate` parameter.
- `OfficeService.TryResolveFilingEntitySet` resolves entity sets for the probe.
- `CreateFiling.AfterCreateAsync` runs after a Filed create.

## Re-run decision (main session, after the first 155c run stopped)
- **Do items 1 and 2 only.** Item 3 (the standalone attachment save) waits on an owner decision: today its row is hand-linked (no `sprk_isemailarchive`, no `sprk_parentdocument`, no `sprk_sourcetype`), so `CreateFiling` classifies it `LinkedOnly` and it does not follow C. Leave the standalone save and the attachment adds (138/141) exactly as they are, and drop tests 6 and 7.
- **Use what the first run found:**
  - The payload is built in `OfficeJobQueue.cs` (around :147), beside `OwningTeamId`.
  - The children (`UploadFinalizationWorker.cs` around :1602) and the fallback create (around :822) already call `ApplyEmailCommunicationOutcome`. Pass the carried `AccessDecision` through its existing `linkedAccess` parameter, so the marker guard is unchanged.
  - When the save was Filed, `EmailDocumentFilingMap.TryApply` replaces `ApplyAssociationLookup`.
  - The decision method is `DecideEmailSaveFilingAsync`. Do not change its gates in this part.

## Scope (155c)
1. **Attachment children** (`Workers/Office/UploadFinalizationWorker`, around `RelatedCommunication`, about :1584-1604 on master).
   - Each child of a saved .eml takes EXACTLY the filing the save decided for the .eml: the same lookups (direct + related), owner, Access Permission + record, and provisional marker when the .eml got the D3 fallback. It keeps `sprk_relatedcommunication` = C and its `sprk_parentdocument`.
   - Carry the decision in `UploadFinalizationPayload` beside `OwningTeamId`, written by the save; never recompute it in the worker. Use the smallest shape that serialises: the filing targets as (logicalName, id) pairs, the access value, the access record, and an outcome flag (Filed / pick / provisional).
   - A payload from before this change (no decision fields) must behave exactly as today. Messages already queued at deploy time keep working, so test that.
   - When Filed, run `AfterCreateAsync` for each child after its create, as for the .eml.
   - The provisional marker must still go only through the one setter. If the children's create does not pass through `ApplyEmailCommunicationOutcome`, route it there, or STOP and report. Never widen `AccessInheritanceProvisionalMarkerGuardTests` without reporting it.
2. **Worker fallback create** (about :776-824, runs when `payload.DocumentId` is missing): it applies the same carried decision to the .eml it creates.
3. **Standalone attachment save** (`OfficeService`, task 143, `attachmentAdd` / named add, about :742-767). First read what C it knows.
   - If it identifies C, it must make the same decision as the .eml save (same Filed / refusal / D3 rules, same M5 probe, `EmailFiledTo` set by the same rule). Extract the 155b-2 decision into ONE private method that both callers use; do not copy it.
   - If it does not identify C, it is unchanged.
   - If its flow makes this impossible without reordering writes (for example, a job row created before C is known), STOP and report.

## Tests (NEW files; write them first; confirm each fails for the right reason)
1. A save with C Resolved to X and pick Y, with two attachments: each child carries X (direct + related), X's owner, the plan's access value, `sprk_relatedcommunication` = C, and `sprk_parentdocument` = the .eml.
2. D3, an existing C that is Suggested, with pick Y: the children are on Y with the decided access value.
3. D3 with undecided access: the children are Restricted with the provisional marker and linked to C, the same as the .eml.
4. A payload with no decision fields (an old message): the children are as today.
5. The worker fallback create with a carried Filed decision: the .eml carries X.
6. The standalone attachment save with C Resolved to X: the document carries X; the M5 probe refuses when the caller lacks AppendTo on X (403, nothing written); `EmailFiledTo` names X.
7. The standalone attachment save with no C: unchanged.

Fail-before: drop the carried filing in the worker; confirm 1 fails; restore, touch, rebuild.

## Gates (on the final tree)
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- The `FullyQualifiedName~Office` filter: compare with 1496/0/7.
- Filters `UploadFinalization`, `EmailDocumentFiling` and `AccessInheritance`: all pass.
- The full `dotnet test tests/Spaarke.ArchTests/` (G1-G7, the census, the marker guard).
- `dotnet format` on the changed files.
- Long runs go in the background; wait for each, and run nothing alongside.

## Report
- The commit SHAs.
- The payload shape.
- How the children reach the one setter.
- What the standalone save knows about C, and what you did with it.
- The test names and the fail-before evidence.
- The gate numbers.
- The §11 lines for new members (the payload fields, the extracted method).
- Anything found wrong.
