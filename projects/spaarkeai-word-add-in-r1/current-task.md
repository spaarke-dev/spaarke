# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives + gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log + `notes/handoff-history/` (do not load on recovery).

> **ACTIVE: TASK 155 (FULL, opus @ high, directional) — started 2026-12-08 on owner's "Yes, start #3879".** POML `tasks/155-email-documents-copy-filing-at-create.poml`. Worktree `C:\wt155`, branch `task/wai-155-email-docs-filing-at-create` from origin/master d2b48b089e. Step 0.5 done: conflict-check silent pass (no open PR touches the Office-save/linker files); fm task 080 (email-document lookups refused as mapping targets) merged #3685 + live → escalation trigger 2 clear. Step 8 step 0 (inventory): 158 already routes inbound (`IncomingCommunicationProcessor` ~1611) and send-time attachments + outbound/on-demand archive (`CommunicationService.CreateEmailDocumentAsync` ~4157) through `EmailDocumentFilingMirror.CreateFiling` → remaining scope = Office save (#3879: OfficeService / OfficeDocumentPersistence / UploadFinalizationWorker fallback + children / ReconciledEmailFiling), CrossPathLink, EmailArchiveCommunicationLinkSweepJob. Mapping done; `notes/155-notes.md` (in C:\wt155) holds the re-scope, design, NotPermitted definition and test scope. **Owner D3 (2026-12-08): "Keep the user's pick"** — unconfirmed C → documents stay on the pick; recorded in the project CLAUDE.md Decisions. D4 (response names X when Filed elsewhere and readable, S16) proceeds under Q3.
>
> **CHECKPOINT 2026-12-09 (context 85%).** Task 155 runs as sequential parts in C:\wt155, one implementer at a time. The part briefs are kept durably in `notes/155-briefs/` (brief155-impl, a, b, b1, b2, b2-F1 is in the scratchpad, c, d). Nothing is pushed.
> - **Committed locally in C:\wt155:**
>   - 155a create contract: bf3c8db96f, 6bd87990d0.
>   - 155b-1 Office test host: 4c9dd4569c (`OfficeEmailFilingFacts` seeding).
>   - 155b-2 Outlook .eml save: 70fe232e1e, 868364ff66, plus **F1 8870fd5963**. The M5 probe now resolves organization and service request through the `RegardingNameFields` fallback. Gates: Office 1496/0/7, ArchTests 3127.
>   - **155c** (attachment children + worker fallback take the .eml's decided filing via `UploadFinalizationPayload.EmailFilingDecision`, incl. `PlannedOn` for the re-filed-meanwhile check): c51e0774a1, ae740bdce6, plus 24e068a470. The last fixes a false positive in `SubmissionMarkerWriterGuardTests`: a named `linkedAccess:` argument is not the flag. Flag it to the guard's owner and uac-r2 in review. Gates: Office 1501/0/7, ArchTests 3127.
>   - 155d tests: 8f65fa1217.
> - **RUNNING: 155d implementation** (agent impl155d, uncommitted in C:\wt155: `CrossPathLink.cs`, `IncomingCommunicationProcessor.cs`, `EmailArchiveCommunicationLinkSweepJob.cs`, `CommunicationIntegrationTests.cs`):
>   - Both linkers call `CrossPathLink.HandOverToCommunicationFilingAsync`. It runs the mirror's `StampArchiveChildrenAsync(C, apply:true)` (writes only the C link; may also stamp children of C's OTHER archives: accepted, option A1), then `AddCreateEntryAsync(raceCheck:true)` for the linked archive and its own children. 158's 2-minute retry then files them, while WritesEnabled is on.
>   - Late status: a second hand-over runs after step 4.5 (`HandOverLinkedArchivesAsync`), option (b); the link is not moved.
>   - Tests T1–T10 are green.
>   - 5 `CommunicationIntegrationTests` broke because their mocked scope factory returned null. Their setup now uses a real empty container (the agent asked whether that's acceptable; it's a test-only change, accept it).
>   - Still to do: the filter re-run, ArchTests, format, the implementation commit and the report.
> - **OWNER QUESTION OPEN (asked 2026-12-09):** should the standalone Outlook attachment save (task 143) follow its email's filing?
>   - Today it is hand-linked (no sourcetype, no isemailarchive, no parentdocument), so it is `LinkedOnly` and stays on the pick.
>   - Option 1 (my lean): write `sprk_sourcetype` = Email Attachment 659490004 at its create, so it becomes a follower. It then gets the same decision as the .eml (extend `DecideEmailSaveFilingAsync`), the M5 probe and `EmailFiledTo`, and it moves on C's re-file. Needs uac-r2's agreement (it widens the follower set).
>   - Option 2: keep it on the pick, with M6 access only.
>   - Found: `CreateDocumentRequest.SourceType` is never staged by `CreateDocumentAsync`, a dead member. Option 1 must fix that.
> - **After 155d:**
>   - Record in `155-notes.md`: the uac-r2 rulings (M6 roots value + `ExternalDocumentNarrowing`; Resolved undecided → refuse; D3 undecided → provisional Restricted through the one setter; a new capture is never refused), the 155c/155d design choices, and the known limits (legacy child with no sourcetype; Message-ID-only C takes the D3 path; M5 needs a type in `EntityAccessFilter` or `RegardingNameFields`).
>   - The standalone save per the owner's answer.
>   - Full 155 gates.
>   - code-review + adr-check.
>   - One adversarial review (opus).
>   - Peer reviews: field-mapping-r1 (Office save + archive) and uac-r2 (access, linkers, the census waiver, the `SubmissionMarkerWriterGuardTests` change; they want the PR + head SHA).
>   - The PR, the publish-size delta vs a fresh master build, and the owner's go to merge.
>
> **Last Updated**: 2026-12-09. **TASK 158 ✅ MERGED** — PR [#3907](https://github.com/spaarke-dev/spaarke/pull/3907) merged 2026-12-08 15:54Z as merge commit `77481bba14` (head 2d8648f0f0; uac-r2 APPROVED that head; Router + Client lint pass, 52/0/0; owner go "Merge when approved" 2026-12-07). TASK-INDEX + POML marked done. Plan and owner action list: `notes/status-report-2026-12-06.md`.

## Task 158: after the merge
- **Told (merge SHA):** uac-r2 (folds it into candidate 67, building once #3942 lands: live 5e9f2c610c + master, Release; BEFORE / LIVE / GATE notices to come); provisioning-r1 (add `EmailDocumentFilingAlignment__WritesEnabled` to the H4b catalog, default off); field-mapping-r1 (acknowledged; project complete, nothing to rebase; will review #3879's field-mapping side — send the PR link); ontology-r1 (FYI).
- **NOT delivered:** messaging-communication-app-r4 ("Message attachments": final `CreateFiling.CreateAsync(Entity document, Guid communicationId, Entity? current, RecordRequester? requestedBy, CancellationToken ct)` signature, pass `current: null`, outcomes, #3880 note). The message expired because the two sessions run in different permission modes. Resend only when the owner asks.
- **Open on the PR:** the Codex review thread is unresolved (the bug is fixed in da000669d4; no public reply posted). The PR body deploy checklist says "candidate 66 shipped without this PR" → fine as written (67 named).
- **Worktree `C:\wt158`:** removal via `Remove-WorktreeSafe.ps1` started 2026-12-08 (background, slow); confirm `Test-Path C:\wt158` is False and `git worktree list` no longer shows it. Branch `task/wai-158-email-filing-safety-net` stays (never delete).

## NEXT ACTIONS
0b. **Candidate 69 LIVE on dev (2026-12-09, gate PASS):** 87838be08e = live 4db44d0870 + master e5c2fe84e9; range d2b48b089e..e5c2fe84e9 has no Office/communication/finance/Dataverse-model server change; rollback 4db44d0870. Our signed-in probe 01:46Z: /healthz 200, /api/office/search/matter-types 200.
0a. **Candidate 68 LIVE on dev (2026-12-08 ~22:02Z, gate PASS):** 4db44d0870 = live 875882bc14 + master d2b48b089e; range 20dc923205..d2b48b089e has no Office/communication/Dataverse-model server change; rollback 875882bc14. Our signed-in probe 22:15Z: /healthz 200, /api/office/search/matter-types 200. Task 155 is not in it.
0. **Candidate 67 LIVE on dev (2026-12-08 18:16Z, gate PASS 18:20Z):** 875882bc14 = live 5e9f2c610c + master 20dc923205; carries #3907 (77481bba14 verified ancestor), #3942, #3874, #3906, #3857; rollback 5e9f2c610c. Our signed-in probe 2026-12-08: /healthz 200, /api/office/search/matter-types 200 → #3907 is live on dev. WritesEnabled still OFF (separate owner go in uac-r2's session).
1. **Deploys (owner go each):**
   - BFF candidate 67 via uac-r2. The owner gives the go per exact SHA in uac-r2's session. After the LIVE notice: run our own signed-in probe (`/healthz`, `/api/office/search/matter-types`) and record it.
   - `EmailDocumentFilingAlignment__WritesEnabled=true` on dev: a SEPARATE owner go, after 67's gate passes.
   - PCFs from master with `build:prod`: CommunicationConnections 1.8.0 (dev 1.7.9) and RegardingResolver 1.6.12 (dev 1.6.9). Read the version back.
   - Code pages: EmailPage, CommunicationReconciliation, SpaarkeAi (LegalWorkspace inside).
   - Dev backfill of ~66 docs: the owner runs the dry run, then `-Apply`.
2. **#3879 (DI-062, OURS, agreed with field-mapping-r1):** the Office-save `Services/Office/ReconciledEmailFiling.cs` files the email's documents through `EmailDocumentFilingMirror.CreateFiling`, not only to the pane's record. Run it as a new task through task-execute. Send field-mapping-r1 the PR link.
3. **#3880:** a new "Message Attachment" source type, so message attachments follow their message. It needs the owner's go on dev (schema/option value) before the classifier treats it as a follower.

## Other open items
- **#3136:** live on dev; waits for owner's live check of Generate Profile in Word (action list item 14).
- **#3872:** flaky BudgetInquiry cancelled-request test, filed. Also seen once: `CallerChecksConcurrencyTests.TheWholeCheck_TakesItsLongestChain_NotTheSumOfItsReads` (wall-clock; passes alone).
- **Not started:** #3135, #1505, #2356, #2306, #2307, #2355, #3123, #1504, Submit Invoice supporting-files wiring; tasks 155, 156, 157, 144. (154 shows 🔄 in TASK-INDEX though #3777 merged — check whether anything is left on it before marking it done.)
- **ACME import decision:** the owner's (expect 1.3.8.0).
- **Researcher memory:** leave the uncommitted `.claude/agent-memory/researcher/*` files in the main worktree alone.
