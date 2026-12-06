Project spaarkeai-word-add-in-r1, task 158, part 2 of 2. Implement in worktree `C:\wt158` (branch `task/wai-158-email-filing-safety-net`). Part 1 is already committed there: plain writers run 154's mirror session, plus the call-site guard. Read `git log --oneline -5` and its diff first.

`Set-Location C:\wt158` and confirm `git rev-parse --show-toplevel` = C:/wt158. Never check out or switch branches. Never `git stash`, never `--no-verify`, never `--no-build`.

## Context to read first
- `src/server/api/Sprk.Bff.Api/Services/Communication/EmailDocumentFilingMirror.cs`: the class remarks, `Session`, `NoPersonScope`, `PriorFiling`, `Follows`, the marker handling, `AlignPassesAsync`.
- `EmailDocumentFilingPendingMarker.cs`.
- `C:\code_files\spaarke-wt-spaarkeai-word-add-in-r1\projects\spaarkeai-word-add-in-r1\notes\158-notes.md`: the owner rulings and uac-r2's binding conditions a–n.
- `.claude/constraints/bff-extensions.md`, `.claude/constraints/jobs.md`, `.claude/patterns/api/scheduled-jobs.md`, `.claude/adr/ADR-036-background-job-infrastructure.md`, `.claude/adr/ADR-052-workload-placement.md`, `.claude/adr/ADR-008-endpoint-filters.md`.
- Canonical references to copy:
  - the parameterized admin run route `POST /api/admin/jobs/record-repair-pass/runs` (`Api/Admin/JobsEndpoints.cs`, `StartRecordRepairRunAsync`) and the job behind it;
  - `scripts/Invoke-SecureChildBackfill.ps1`, a script that only calls BFF admin routes;
  - `SecureChildReconciliationJob` for the IScheduledJob shape (do NOT add to that file; see placement).

## What to build

**1. Placement.**
- Build a new `IScheduledJob`, e.g. `EmailDocumentFilingAlignmentJob` under `Services/Communication/`. Register it with `AddScheduledJob` in the module that registers the mirror (`CommunicationModule`, or wherever `EmailDocumentFilingMirror` is registered). Run it every 2 minutes, enabled.
- Do not extend `SecureChildReconciliationJob`. It is another project's 186 KB file with its own watermarks, and this work keys on the marker, not on recency.
- Write the root CLAUDE.md §11 three answers (existing / extension / cost of doing nothing) in the class remarks for the job and for the route.

**2. Scheduled tick: the marked-C retry (condition j).**
- Every run lists EVERY `sprk_communication` with `sprk_documentfilingpending` not null, regardless of `modifiedon`.
  - At most N per run (config key, sensible default), in id order after a per-instance cursor so a stuck row never starves the others.
- For each one, run a NO-PERSON mirror pass with no write of C. Add a mirror entry for it, e.g. `RetryMarkedAsync(communicationId)`:
  - `Begin` with a request that changes nothing, then `RefuseBeforeWriteAsync(current)` on C as read, then `AlignAsync`.
  - The pass therefore runs under `NoPersonScope` with the marker's pending ids, G-1 and K-1 unchanged.
  - The marker's prior alone never vouches.
- An invalid or overflow marker moves nothing, leaves the marker, and logs an Error with C's id (this is already the mirror's rule).
- The marker is cleared only by the mirror's existing conditional clear, after the re-read shows alignment. A failed alignment leaves it set.
- Add the new entry to part 1's call-site guard allow-list, with its controls still passing.
- Condition l: log a Warning, with ids and counts, for every marker whose `since` is older than a retry window (config key; default e.g. 30 minutes).
- Emergency stop: a config key that, when `false`, makes the tick report only. Default: writes on, as the reconcile job's recent-changes pass.
- Report in `JobRunResult` / ResultJson: retried, aligned, stillPending, invalid, stale.

**3. Manual run route (owner-triggered; uac-r2 M8).**
- Add `POST /api/admin/jobs/{this job id}/runs` with `RequireAuthorization("SystemAdmin")`, copying the record-repair-pass route.
  - Body: `{ "mode": "report" | "apply", "afterId"?: guid }`. The default and any unknown mode are `report`.
  - It returns 202 plus the run id; the outcome comes from the existing `GET /api/admin/jobs/{id}/status`.
- Make sure the route is covered by `RouteAuthorizationGuardTests`, and add a contract test that a non-admin caller is refused.
- A manual run walks every EMAIL communication (`sprk_communicationtype` = email), in id order, capped per run, continuing from `afterId`. For each C it does:
  - **a. Parent-only child stamp (M9, condition k).**
    - Scope: every document whose `sprk_parentdocument` is an `.eml` archive of C (`sprk_isemailarchive` = true and `sprk_relatedcommunication` = C) and whose `sprk_relatedcommunication` is EMPTY.
    - Action: stamp `sprk_relatedcommunication` = C. Never overwrite a non-empty value.
    - Write path: a typed writer conditional on the document's row version. Use the BFF's existing typed document write path that keeps the stamp and ownership rules (look at how `DocumentRefileCore` or `RecordOwnershipResolver` write a document column). No raw generic PATCH.
    - Counts: stamped, wouldStamp, conflict, failed.
  - uac-r2's #3789 (not yet merged) will add a `DocumentRefileCore` outcome meaning "the record changed since the plan". Wherever the backfill handles core outcomes, map any outcome it does not recognise to skip-and-count (conflict), never retry, so that the new outcome lands safely.
  - **b. Backfill, fill empty only (conditions f, g, h, i).** Only when C is confirmed (`EmailDocumentFilingMirror.TargetsOf(C)` is not null, i.e. not Suggested), an email, and none of its documents is an invoice-submission document.
    - Candidates: exactly the documents the mirror reads for C (`ReadEmailDocumentsAsync`).
    - A candidate filed to NO record (`FiledRecordsOf` empty) gets C's filing.
    - A candidate whose record set EQUALS C's records (as keys) gets the create-path column shape.
    - Every other candidate is left and counted.
    - The write goes through the same path the mirror uses for each document: task 159's `DocumentRefileCore` with `DocumentRefileCaller.None`, `EmailDocumentFilingMap`, the same create-path columns, conditional on the document's row version. A conflict skips and counts. A secure exit without a caller's F3 is held and counted (the core refuses it). Index refreshes go through `IRelocatedFileIndexing` as the mirror does.
    - Implement it as a mirror entry, e.g. `BackfillAsync(communicationId, apply)`, that reuses `AlignPassesAsync` / the per-document write with a fill-empty scope next to `NoPersonScope`. Never a second copy of the per-document write.
    - Add it to the guard allow-list too.
  - **c. Skips, counted:** Suggested C, non-email C (chat/ACS), invoice-submission C. Count hand-linked documents per the next item.
- **Hand-linked documents (owner Q5: they do not follow).** Find out how a document linked to C by hand differs from an email archive or attachment.
  - Check every creator: inbound builders (`IncomingCommunicationProcessor`), the outbound archive and send-time attachments (`CommunicationService`, option A outbound archive), Office save children, `CrossPathLink`, `EmailArchiveCommunicationLinkSweepJob`.
  - Classify: an `.eml` archive of C (`sprk_isemailarchive`); a child of such an archive (`sprk_parentdocument`); or LINKED ONLY (`sprk_relatedcommunication` = C, not an archive, no archive parent).
  - The backfill never fills a LINKED-ONLY document unless a stored discriminator written by an email creator proves it is an email attachment (`sprk_sourcetype` or similar; show the evidence). Otherwise count it as `linkedOnly`.
  - Also REPORT (do not change) whether 154's mirror itself moves linked-only documents. If it does, that may be a Q5 defect: describe the concrete scenario.
- **Report (condition m):** counts per target table (the tables of C's filing) and per outcome:
  - filled, wouldFill;
  - leftFiled (filed to other records);
  - leftEqual (already aligned);
  - reshaped (equal records, columns changed);
  - linkedOnly, heldSecureExit, conflict, failed;
  - skippedSuggested, skippedNonEmail, skippedSubmission;
  - crossSecureContainer: a document whose file sits in a secure container different from the one C's filing derives. This is the POML's escalation trigger, so make it visible. Use the existing container derivation (`RecordContainerResolver` / `DocumentPointer`); if that cannot be computed cheaply, count what you can and say so.
  - Ids only, never names or emails. Include `resumeAfter` (the last C id covered) and `passComplete`.
- **Report mode writes NOTHING:** no document, no marker, no index job. Test that.
- **External-access summary (spa-r4's requirements, 2026-12-06).** The report has a second, COUNTS-ONLY section, with no ids or names, that goes to the external-access project. Give:
  - a. For each target column (`sprk_matter`, `sprk_project`, `sprk_workassignment`, `sprk_invoice`, each `sprk_related*`, with `sprk_relatedservicerequest` on its own line): the number of documents that would be filled, split into `.eml` archives and attachments.
  - b. For each column, how many of those documents land on a record that has at least one external path today: an active external access grant on the matter, project or work assignment, or a service request whose requester is an external contact. Find the existing grant entity and the external-contact discriminator by reading the external-access code (`src/server/api/Sprk.Bff.Api` external routes and access services); reuse an existing read, do not invent one. If you cannot compute it cheaply, say so and give what you can.
  - c. The number held back by each veto: Restricted, invoice submission, the 154 marker (a C with a pending marker is the retry pass's job, not the backfill's; count and skip it). Find what "Restricted" means in the mirror or the document write path (for example a sensitivity or restricted flag that the mirror refuses to move). If no such veto exists, say so; do not invent one. Also count the documents skipped because a target is already set (fill empty only).
  - d. The EXACT set of columns a backfill write changes, read from the code path, not assumed. The external grids show name, creator, owner and type, so state plainly whether `ownerid` (or any owning team or business-unit column) changes, as `RecordOwnershipResolver` / `DocumentRefileCore` may re-own a document that moves into a secure container. If it does, report the count of documents whose owner would change, and do NOT suppress the change to make the report look clean.
  - e. The number of documents that would gain a typed root (matter, project or work assignment) AND a `sprk_relatedservicerequest` link in the same write.
- The full report (with ids) goes to uac-r2; the counts-only section goes to spa-r4. Write them as two files.

**4. Script `scripts/Repair-EmailDocumentFiling.ps1`.**
- Copy the shape of `Invoke-SecureChildBackfill.ps1`: get a token for the BFF (`az account get-access-token --resource api://<BFF_API_CLIENT_ID>`), POST the runs route, poll the status route, and loop `afterId` until `passComplete`.
- Write the merged report as JSON plus a short markdown summary to an output path.
- Default mode is report. `-Apply` sends `mode: apply` and requires an explicit confirmation switch or prompt.
- It never calls the Dataverse Web API.
- Add a Pester test (Pester 5.7.1, not 6.x) checking:
  - the default run sends `report`;
  - `-Apply` sends `apply`;
  - no Dataverse URL is ever called (mock `Invoke-RestMethod`).
- Put the test where the repo keeps script Pester tests; find it with Glob.

## Two defects part 1 found, and where they go
Part 1 reported two gaps. They are NOT in this part (a part 3 will take them); do not fix them here, but do not build on the wrong assumption either:
- The Console review-panel Confirm (`advanceAssociationStatus` in `Spaarke.Communication.Components/src/logic/connections/ConnectionsWriteHandler.ts`) writes `sprk_associationstatus` from the client, bypassing the BFF and the mirror.
- A filing PATCH that clears a non-parent regarding lookup goes through `ReparentAsync` with `movesAnOwnParentLookup` false, so no mirror runs.
Until part 3 lands, the backfill is the only thing that aligns such communications; that is expected.

## Tests (C#)
Put them in NEW test files next to the 154 mirror tests. Must-fire and must-not-fire cases:
- **j:** a marked C outside any recency window is retried; a pending id that still follows moves; a document only in the prior (not pending, not equal-records) does not move; an invalid marker moves nothing, keeps the marker and logs an Error; a clear only after the read-back; a failed alignment leaves the marker.
- **f/g:** an empty-filed email document of a confirmed C is filled in apply mode and counted in report mode; a document filed elsewhere is left; an equal-records document is reshaped; Suggested, non-email and submission C are skipped and counted; a linked-only document is not filled.
- **i:** a row-version conflict is skipped and counted.
- Report mode writes nothing.
- **k:** a parent-only child with an empty `sprk_relatedcommunication` is stamped; a non-empty one is never changed.
- The route refuses a non-admin caller; the guard allow-list is updated.
- Fast follow: for the same C, the backfill's written values equal the mirror's (one shared expectation helper, `TargetsOf` / `EmailDocumentFilingMap`).

Cover the stated contract plus these named edge cases. Anything beyond them needs a one-line justification in the report.

## Gates you run
- `dotnet build src/server/api/Sprk.Bff.Api/` with 0 errors.
- The new and touched test classes; the Communication and Access classes around the mirror; `RouteAuthorizationGuardTests`; the ArchTests project.
- The Pester test.
- Env for `dotnet test`: `IDENTITY_ENDPOINT=http://127.0.0.1:9/msi/token`, `IDENTITY_HEADER=x`. Single process, nothing concurrent, never `--no-build`. Check `Get-Process testhost` ownership before killing anything.
- Mass `TaskCanceledException` under load is starvation: re-run those classes alone.

## Commits
- In C:\wt158, `git commit -F <file>`, with the message file in `C:\Users\RALPHS~1\AppData\Local\Temp\claude\209538ce9c5d7b60\7f04408f-387f-4eed-87c1-8a2e70d5a445\scratchpad\`.
- Prepend prettier to PATH first: `$env:PATH = "C:\Users\RALPHS~1\AppData\Local\Temp\claude\c--code-files-spaarke-wt-spaarkeai-word-add-in-r1\89fbd0c1-d5f1-4ed2-984b-491f6e3a461f\scratchpad\prettier\node_modules\.bin;$env:PATH"`. Run git in PowerShell.
- End the message with a Co-Authored-By line for your own model and `<noreply@anthropic.com>`.
- No blind `git add -A`.
- Re-run the build on the committed tree, because lint-staged reformats.
- Do not push. Do not open a PR.
- Never edit: TASK-INDEX.md, current-task.md, any CLAUDE.md, `.claude/**`, `ci-gated-suites.txt`, `Solution.xml`, uac-r2's tests (`tests/integration/auth/UnifiedAccessControl/*`, `SecureBuRoleDepthAssertion*`).
- The repo is public: no user names or emails anywhere.

## Report back (concise)
- What was built and where.
- The hand-linked findings, with evidence, plus whether 154 moves linked-only documents.
- The crossSecureContainer approach.
- Tests and their pass counts; the build result.
- Commit SHA(s).
- Every out-of-scope defect found, with a concrete failure scenario.

If a condition cannot be met without changing F1 or the owner's rulings, STOP and report.
