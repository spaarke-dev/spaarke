# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives + gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log + `notes/handoff-history/` (do not load on recovery).

> **ACTIVE: TASK 155 (FULL, opus @ high, directional) — started 2026-12-08 on owner's "Yes, start #3879".** POML `tasks/155-email-documents-copy-filing-at-create.poml`. Worktree `C:\wt155`, branch `task/wai-155-email-docs-filing-at-create` from origin/master d2b48b089e. Step 0.5 done: conflict-check silent pass (no open PR touches the Office-save/linker files); fm task 080 (email-document lookups refused as mapping targets) merged #3685 + live → escalation trigger 2 clear. Step 8 step 0 (inventory): 158 already routes inbound (`IncomingCommunicationProcessor` ~1611) and send-time attachments + outbound/on-demand archive (`CommunicationService.CreateEmailDocumentAsync` ~4157) through `EmailDocumentFilingMirror.CreateFiling` → remaining scope = Office save (#3879: OfficeService / OfficeDocumentPersistence / UploadFinalizationWorker fallback + children / ReconciledEmailFiling), CrossPathLink, EmailArchiveCommunicationLinkSweepJob. Mapping done; `notes/155-notes.md` (in C:\wt155) holds the re-scope, design, NotPermitted definition and test scope. **Owner D3 (2026-12-08): "Keep the user's pick"** — unconfirmed C → documents stay on the pick; recorded in the project CLAUDE.md Decisions. D4 (response names X when Filed elsewhere and readable, S16) proceeds under Q3.
>
> **CHECKPOINT 2026-12-09 (PR open).** Task 155 is complete in code. **PR [#3987](https://github.com/spaarke-dev/spaarke/pull/3987)**, branch `task/wai-155-email-docs-filing-at-create`, head `b20ecc5dcf` (155f pushed 2026-12-09), bound to this session. It merges cleanly with master 905dd6309f. Worktree `C:\wt155` (keep it until the merge).
> - **Parts, all committed:**
>   - 155a: create contract.
>   - 155b-1: test host.
>   - 155b-2 + F1: the `.eml` save + M5.
>   - 155c: the worker carries the decision.
>   - 155d: linkers hand over to 158's retry, plus a second hand-over after step 4.5.
>   - 155e: review fixes F1–F4, F6, F7, plus F3 "an add copies the .eml's filing" and the F2 retry class.
> - **Reviews and gates:**
>   - One adversarial review (opus), code-review and adr-check were done; the re-check of the fix diff found no F-class finding.
>   - Gates: Office 1513/0/7; six other filters 4663/0/2; ArchTests 3130; build clean.
>   - Publish size +0.03 MB (42.24 MB).
>   - Known limits and the ADR-008 reading are in `155-notes.md` §7.
> - **WAITING:**
>   - **uac-r2:** APPROVED 2249ffa0fd with two conditions, both done in 155f (C1: an access value without its record never creates a wider document; C2: option (b), the Filed path refuses a secure owner with a non-secure container). **uac-r2 APPROVED head b20ecc5dcf (2026-12-09)**, accepting the C1 opt-in deviation and C2 option (b). Merge needs: CI green (check the Tier 2 job annotations, not only `gh pr checks`) once the owner clears the GitHub Actions billing block, plus the owner's go. No dev deploy is implied; it goes through uac-r2's gate. Pre-existing pick-path gap filed as ISS-048 (#3988). Earlier request text: It asks them to rule on F5 (the Office setter drops a decided Access Permission without its inheritance record, because their task 189 stager refuses it), the census waiver, the `SubmissionMarkerWriterGuardTests` change, the linker reach, and the known limits.
>   - **field-mapping-r1 review: DONE, no F-class finding** (2026-12-09). The 030b guards G1–G6 hold and the related-filing staging fits; they ran 182 guard ArchTests on the head, 0 failed. Nits for the next fix round: (1) the worker refuses when a carried Filed decision has no team (unreachable today); (3) update the comment on G1's `ExpectedAssociationApplySites` to name the filed path through `EmailDocumentFilingMap.TryApply` (pinned by F7). Nit 2 (one extra owner resolve on the Filed path) is left as is.
>   - **CI did not run on #3987.** GitHub Actions refused every job: account payments failed or the spending limit needs raising. That is the owner's to fix; then re-run CI.
>   - **155g PUSHED to #3987 (head 8eaeff585f; range b20ecc5dcf..8eaeff585f).** Owner 2026-12-09 "Yes, follow email": the standalone Outlook attachment takes the .eml's 155 decision; `CreateDocumentRequest` gains internal `[JsonIgnore]` `SourceType` + `IsEmailArchive`, written IN the create (uac-r2 ruling (b); one writer of `IsEmailArchive`). Gates: build 0 err; Office 1544/0/7; six filters 4666/0/2; ArchTests 3133/0/0; guards 27/0; merge-tree clean. Scoped re-checks requested from uac-r2 (who re-checks before the owner's merge go) and field-mapping-r1. uac-r2 approval at b20ecc5dcf no longer covers the head.
> - **Then:** CI (Router) green, the owner's go to merge (`gh pr merge 3987 --merge`, no `--delete-branch`), and TASK-INDEX / POML marked done. The dev deploy goes via uac-r2 on the owner's go. Remove `C:\wt155` with `Remove-WorktreeSafe.ps1` after the merge.
>> **Last Updated**: 2026-12-09. **TASK 158 ✅ MERGED** — PR [#3907](https://github.com/spaarke-dev/spaarke/pull/3907) merged 2026-12-08 15:54Z as merge commit `77481bba14` (head 2d8648f0f0; uac-r2 APPROVED that head; Router + Client lint pass, 52/0/0; owner go "Merge when approved" 2026-12-07). TASK-INDEX + POML marked done. Plan and owner action list: `notes/status-report-2026-12-06.md`.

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
3. **#3880:** a new "Message Attachment" source type, so message attachments follow their message. It needs the owner's go on dev (schema/option value) before the classifier treats it as a follower. **Owner 2026-12-09 (relayed by messaging-r4):** messaging-r4's 002-005 PR merges FIRST (branch work/messaging-communication-app-r4, #3924 compensation at 6f115e2d96); #3880 rebases onto it. On rebase: route the document create through `CreateFiling.CreateAsync` INSIDE their try block (compensation row-then-bytes), and keep their staged own-narrowing pair (`StageEmbeddedAttachmentNarrowing`: value + `sprk_accessinheritance` record) on the entity before the call so the max() keeps it; pinned by `tests/integration/auth/Communication/MessageAttachmentSecureSourceRuleTests.cs` (rule c). Attach button hidden until #3880 is live.

## Other open items
- **#3136:** live on dev; waits for owner's live check of Generate Profile in Word (action list item 14).
- **#3872:** flaky BudgetInquiry cancelled-request test, filed. Also seen once: `CallerChecksConcurrencyTests.TheWholeCheck_TakesItsLongestChain_NotTheSumOfItsReads` (wall-clock; passes alone).
- **Not started:** #3135, #1505, #2356, #2306, #2307, #2355, #3123, #1504, Submit Invoice supporting-files wiring; tasks 155, 156, 157, 144. (154 shows 🔄 in TASK-INDEX though #3777 merged — check whether anything is left on it before marking it done.)
- **ACME import decision:** the owner's (expect 1.3.8.0).
- **Researcher memory:** leave the uncommitted `.claude/agent-memory/researcher/*` files in the main worktree alone.
