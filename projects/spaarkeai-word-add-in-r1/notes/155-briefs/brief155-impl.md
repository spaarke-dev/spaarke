Task 155 (#3879), project spaarkeai-word-add-in-r1: the email documents created or linked after the communication C exists take C's filing. Write the tests first, then implement.

## Setup and rules
- Work only in `C:\wt155`, branch `task/wai-155-email-docs-filing-at-create`. HEAD is 64c7b3cafd.
  - `Set-Location C:\wt155`, then confirm the toplevel is C:/wt155.
  - Do NOT push. Do NOT merge master. Never checkout or switch branches, and never use `git stash`, `--no-verify` or `--no-build`.
  - Run git in PowerShell.
- Commits:
  - Use `git commit -F <file in C:\Users\RALPHS~1\AppData\Local\Temp\claude\209538ce9c5d7b60\7f04408f-387f-4eed-87c1-8a2e70d5a445\scratchpad\>`.
  - The message ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - Prepend `C:\code_files\spaarke\node_modules\.bin` to PATH.
  - Make two commits: (1) the tests, failing; (2) the implementation.
- Never edit:
  - TASK-INDEX.md, current-task.md, any CLAUDE.md, `.claude/**`, `ci-gated-suites.txt` or `Solution.xml`;
  - `tests/integration/auth/UnifiedAccessControl/*` or `SecureBuRoleDepthAssertion*`.
  - Do not name users or emails in committed text.
- dotnet test:
  - Set the env `IDENTITY_ENDPOINT=http://127.0.0.1:9/msi/token` and `IDENTITY_HEADER=x`.
  - Check `Get-Process testhost` (with its command line) first, and never kill another worktree's process.
  - NEVER run the unfiltered BFF suite; filter by class or namespace.
  - After restoring a file for a fail-before check, set its LastWriteTime to now before rebuilding.
- Line numbers below are from master d2b48b089e. Re-locate symbols by name.
- STOP and report, writing nothing further, if:
  - the work needs anything beyond this brief;
  - it would change the behaviour of the task 158 paths (inbound, send-time, archive);
  - it would change where a NEW capture's documents land (escalation trigger 1).

## Read first
1. `projects/spaarkeai-word-add-in-r1/notes/155-notes.md`: the design, the NotPermitted definition and the closed test scope. It is binding; §5 holds the owner decisions.
2. `projects/spaarkeai-word-add-in-r1/tasks/155-email-documents-copy-filing-at-create.poml`: the constraints and the acceptance criteria. It is in the main worktree `C:\code_files\spaarke-wt-spaarkeai-word-add-in-r1`, so read it from there.
3. `src/server/api/Sprk.Bff.Api/Services/Communication/EmailDocumentFilingMirror.CreateFiling.cs`: THE create-time filing decision (`PlanAsync`, `CreateAsync`, `AddCreateEntryAsync`, post-create steps). Reuse it; never compute C's filing a second time.
4. The Office save path:
   - `Services/Office/OfficeService.cs` (`SaveAsync`; the standalone attachment save added by task 143);
   - `Services/Office/ReconciledEmailFiling.cs`;
   - `OfficeDocumentPersistence.cs`;
   - `Workers/Office/UploadFinalizationWorker.cs` (the fallback create, and the attachment children around `RelatedCommunication`);
   - `Models/Office/SaveResponse.cs`;
   - `src/server/shared/Spaarke.Dataverse/Models.cs` (`CreateDocumentRequest`) and `DataverseServiceClientImpl.CreateDocumentAsync`.
5. The linkers: `CrossPathLink.FindAndLinkArchiveDocumentsAsync` and `EmailArchiveCommunicationLinkSweepJob` (Apply).
6. The guards: `tests/Spaarke.ArchTests/OfficeDocumentSaveGuardTests.cs` (G1-G7) and any 154/158 guard on who writes the document filing lookups (grep the ArchTests for `EmailDocumentFiling` and `sprk_related`). All must stay green.
7. Test style to copy: `tests/integration/data-mutation/RecordOwnership/EmailDocumentFilingCreatePathTests.cs` (158), plus the existing Office save integration tests (find them by grepping `SaveAsync` / `api/office/save` under `tests/`).

## What to build (the contract)
Terms: C is the communication the save captured or reconciled to. Y is the pane's pick. X is C's filing (the primary record plus its related records).

### A. Office save .eml, its attachment children, the standalone attachment save, and the worker fallback create

1. **C existed before the save (`ReconciledToExisting`) and, after `ReconciledEmailFiling` has run, `CreateFiling.PlanAsync` returns Filed.** Plan against a probe document: the .eml as it will be built, with no filing link.
   - The documents take the plan's columns:
     - the primary in the direct lookup, the rest in `sprk_related{type}`;
     - the plan's owner team;
     - the plan's Access Permission and inheritance record.
   - Every child keeps `sprk_relatedcommunication` = C.
   - The SPE container is resolved from X's primary record, not from Y.
   - The create's field-mapping source is X's primary record.
   - C is never moved.
2. **M5 access probe.** Before anything is written (no job row, no upload, no document, no change to C), `CallerRecordAccessProbe` checks, as the user, Read + AppendTo on EVERY record the plan's slots name. Any "no", or a fault, refuses the whole save with the same body and status as a non-existent target (copy the existing inaccessible-pick refusal). This also covers S15: a secure X the caller cannot read gets nothing created and no `sprk_createdbyperson`.
   - If the existing order creates the job row, or uploads, before C's plan can be known, STOP and report the order you found. Do not reorder beyond what this needs.
3. **C exists but is NOT Resolved** (Suggested, Pending Review, Ambiguous, Unresolved, no status, or unfiled and left unfiled): owner decision D3, "Keep the user's pick".
   - The lookups, container, owner and mapping source stay Y's, exactly as today.
   - M6 still applies: the Access Permission is the helper's access decision, the most restrictive of C's stored and inherited value. Today `ApplyEmailCommunicationOutcome` sets it to null. If the helper's access decision cannot be reached without changing 158's code paths, STOP and report.
4. **New capture** (the save created C): behaviour unchanged. The lookups, container, owner and mapping source are Y's. The access stamp follows rule 3.
5. **Attachment children** (worker), the **standalone attachment save**, and the **worker fallback create** take exactly the filing the save decided for the .eml. Carry it in the job payload beside `OwningTeamId`; never recompute it.
6. **`CreateDocumentRequest`** gets the related filing lookups as a new member, `[JsonIgnore]` per G4.
   - `DataverseServiceClientImpl` stages them in the one create, as it stages `Association` (G1/G2/G6).
   - No upsert; the id stays server-minted.
7. **After the create**, run the helper's post-create steps for the Office rows when the plan was Filed: the re-filed-meanwhile check / retry entry, and the secure sharee mirror. Expose them from `CreateFiling` (make them internal and callable). Do not re-implement them.
8. **Response (D4).** Add an additive `SaveResponse` member, `EmailFiledTo { EntityType, Id, Name }`, JSON camelCase.
   - Set it only when the plan was Filed to a primary record other than Y AND the caller holds Read on it (S16).
   - Omit it otherwise.
   - `SaveResponse.EmailFiling` is unchanged.

### B. Linkers (`CrossPathLink`, sweep job Apply)
When they link an EXISTING archive (and its children) to C, and C is a Resolved email:
- If the archive is filed to no record, it gets C's filing through the 154/158 machinery:
  - Prefer a mirror method that files one existing document now, under the mirror's lock and honouring `EmailDocumentFilingAlignment__WritesEnabled`.
  - If none exists, add the helper's "unfiled at create" entry (`AddCreateEntryAsync`) to C's marker so 158's retry files it.
  - In both cases there must be ONE writer of the filing lookups (no new writer).
- An archive already filed to a record is left (158 rule (2)).
- A non-Resolved C writes nothing beyond today's `sprk_relatedcommunication`.
- Report which of the two mechanisms you used, and why.

### Unchanged (negative ACs)
- Chat/ACS (`MessageAttachmentMaterializer`) and invoice-submission documents (`sprk_restrictedbysubmission`).
- The inbound, send-time and archive paths already routed by 158.
- An email document is identified only by `sprk_isemailarchive` / `sprk_relatedcommunication` / `sprk_parentdocument`.

## Tests (closed set: notes §6; write them FIRST in NEW files, run them, and confirm each fails for the right reason)
1. Office save, C Resolved to X, pick Y:
   - C is unchanged.
   - The .eml and children carry X (direct + related).
   - X's container and owner are used.
   - The mapping source is X.
   - `EmailFiledTo` names X.
2. The same, but the caller cannot Read X: refused with the non-existent-target body. Nothing is written (no job row, no upload, no document, no C change), and X is not named.
3. The same, but the caller lacks AppendTo on one RELATED record of X: refused, nothing written.
4. Secure X the caller cannot read: nothing created; no `sprk_createdbyperson` anywhere.
5. New capture with pick Y: unchanged (lookups, container, owner, mapping source Y); no `EmailFiledTo`.
6. D3: an existing C that is Suggested to Z, with pick Y: the documents are on Y; no `EmailFiledTo`.
7. M6:
   - A hand-Restricted C makes the document Restricted, with `sprk_relatedcommunication` = C and a team owner, and it is hidden from a contact of the record before any reconciler pass (copy how 158's tests assert contact visibility).
   - C Standard with an inherited Restricted value makes the document Restricted.
8. Attachment children and the standalone attachment save carry the same filing as the .eml (case 1 shape).
9. Linkers:
   - an unfiled archive linked to a Resolved C gets C's filing;
   - an archive already filed is left;
   - a Suggested C writes no lookups.
10. Chat/ACS and invoice-submission documents are unchanged (one assertion each on the existing paths).
11. G4: the new `CreateDocumentRequest` member is not bound from the wire (extend the existing contract test if one pins `[JsonIgnore]`; otherwise one new test).

Anything beyond this list needs a one-line justification in your report. Seed one fail-before check on the M5 refusal: break the probe, confirm tests 2-3 fail, restore, touch the file, rebuild, and confirm they pass.

## Gates (run all of them, and report the numbers)
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- Your new tests, plus the existing suites filtered to Office, Communication, EmailDocumentFiling, UploadFinalization, CrossPathLink, Sweep and RecordOwnership: all pass. List any failure that also fails on master as pre-existing, with evidence.
- `dotnet test tests/Spaarke.ArchTests/`: all pass.
- `dotnet format` on the files you changed.

## Report
- Files changed (verify with `git diff 64c7b3cafd HEAD --stat`).
- The two commit SHAs.
- The test names, and the fail-before evidence.
- The gate numbers.
- Which linker mechanism you used.
- The §11 justification lines for: the new `CreateDocumentRequest` member, the new `SaveResponse` member, the newly exposed helper methods, and any payload field.
- Anything you found that is wrong or that you could not do.
