# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives + gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log + `notes/handoff-history/` (do not load on recovery).

> **ACTIVE: TASK 155 (FULL, opus @ high, directional) — started 2026-12-08 on owner's "Yes, start #3879".** POML `tasks/155-email-documents-copy-filing-at-create.poml`. Worktree `C:\wt155`, branch `task/wai-155-email-docs-filing-at-create` from origin/master d2b48b089e. Step 0.5 done: conflict-check silent pass (no open PR touches the Office-save/linker files); fm task 080 (email-document lookups refused as mapping targets) merged #3685 + live → escalation trigger 2 clear. Step 8 step 0 (inventory): 158 already routes inbound (`IncomingCommunicationProcessor` ~1611) and send-time attachments + outbound/on-demand archive (`CommunicationService.CreateEmailDocumentAsync` ~4157) through `EmailDocumentFilingMirror.CreateFiling` → remaining scope = Office save (#3879: OfficeService / OfficeDocumentPersistence / UploadFinalizationWorker fallback + children / ReconciledEmailFiling), CrossPathLink, EmailArchiveCommunicationLinkSweepJob. Mapping done; `notes/155-notes.md` (in C:\wt155) holds the re-scope, design, NotPermitted definition and test scope. **Owner D3 (2026-12-08): "Keep the user's pick"** — unconfirmed C → documents stay on the pick; recorded in the project CLAUDE.md Decisions. D4 (response names X when Filed elsewhere and readable, S16) proceeds under Q3. Next: one opus implementer in C:\wt155, tests first (notes §6), then implementation; then gates, reviews, PR.
>
> **Last Updated**: 2026-12-08 ~18:30Z. **TASK 158 ✅ MERGED** — PR [#3907](https://github.com/spaarke-dev/spaarke/pull/3907) merged 2026-12-08 15:54Z as merge commit `77481bba14` (head 2d8648f0f0; uac-r2 APPROVED that head; Router + Client lint pass, 52/0/0; owner go "Merge when approved" 2026-12-07). TASK-INDEX + POML marked done. Plan and owner action list: `notes/status-report-2026-12-06.md`.

## Task 158: after the merge
- **Told (merge SHA):** uac-r2 (folds it into candidate 67, building once #3942 lands: live 5e9f2c610c + master, Release; BEFORE / LIVE / GATE notices to come); provisioning-r1 (add `EmailDocumentFilingAlignment__WritesEnabled` to the H4b catalog, default off); field-mapping-r1 (acknowledged; project complete, nothing to rebase; will review #3879's field-mapping side — send the PR link); ontology-r1 (FYI).
- **NOT delivered:** messaging-communication-app-r4 ("Message attachments": final `CreateFiling.CreateAsync(Entity document, Guid communicationId, Entity? current, RecordRequester? requestedBy, CancellationToken ct)` signature, pass `current: null`, outcomes, #3880 note). The message expired because the two sessions run in different permission modes. Resend only when the owner asks.
- **Open on the PR:** the Codex review thread is unresolved (the bug is fixed in da000669d4; no public reply posted). The PR body deploy checklist says "candidate 66 shipped without this PR" → fine as written (67 named).
- **Worktree `C:\wt158`:** removal via `Remove-WorktreeSafe.ps1` started 2026-12-08 (background, slow); confirm `Test-Path C:\wt158` is False and `git worktree list` no longer shows it. Branch `task/wai-158-email-filing-safety-net` stays (never delete).

## NEXT ACTIONS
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
