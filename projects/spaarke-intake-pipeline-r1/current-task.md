# Current Task State — spaarke-intake-pipeline-r1

> **Last Updated**: 2026-12-14 ~05:45Z (task 029; dev build 85 deploying, 84 passed). Session restarted under the new account on 2026-12-12; old scratchpad (`a5-restore.txt`) is gone — Tony Howe's original address is in `notes/handoff-history/current-task-2026-12-12.md`.

## ACTIVE NOW — #3498 fix MERGED (PR #4307 → master 7eeccfa541, 2026-12-15, owner go "merge when green"); #3498 closed
- **PR** https://github.com/spaarke-dev/spaarke/pull/4307 (CI 50 passed / 0 failed). Production change: `Api/Filters/AnalysisAuthorizationFilter.cs` only.
- **What it does:** the service-request anchor of an analysis is a caller Read on the request (the analysis rule's own mapping, not `EntityAccessFilter`); an analysis on a service request is withheld from any caller who is not a resolved internal systemuser. Owner decision: no block for an internal (Console) submitter, same as the output documents.
- **Reviews done:** both own adversarial passes no fix-now; **uac-r2 AGREE at f4a74196bb** (two passes); cosmetic log-text commit 634b9ef5c9 after AGREE (diff sent to uac-r2). Filed from the reviews: #4308 (AI Dataverse tools, scope widened), #4309 (F1 pre-existing: chat context-mappings route, own PR, not started), #4310 (send-time mapping).
- **Live on dev build 89 (884d3aa147) 2026-12-15 16:51Z; re-check PASS** as Test User 1 on RQST-0026's analysis (session create 201, was 403). Workspace still empty from #4338 (new: Console expand 400, every analysis) and #2197 (known: by-analysis 403); recorded in `notes/029-phase1-e2e-report.md`.
- wt3498 removed 2026-12-15.
- **#4309 MERGED: PR #4349 → master 50a70155c2 (2026-12-15, owner go; CI 52/0; uac-r2 AGREE at 6cdce06709); #4309 closed; wt4309 removed. LIVE on dev build 90 (573d0f6953) 2026-12-16 04:21Z; re-check PASS as Test User 1** (200 reader, uniform 404 missing, case-canonical host type; in `notes/029-phase1-e2e-report.md`). uac-r2 GATE PASS on build 90 (28 min, no 5xx); build 90 gated; **build 94 (68a98ce725, includes #4349) LIVE 2026-12-21 20:16Z, GATE PASS, current dev; rollback 93 (a985d19539).** #4346 must land before/with any #3005 fix and before Create-PlaybookTriggerFields.ps1 runs.
- contracts-r2 asked (2026-12-15) to run dev engine job on an image from its branch: I accepted with conditions (merge master first, all image gates, image-only change, swap only when no intake run in flight and not during owner's Front Door test, BEFORE/LIVE to me, intake segment+redline check after, rollback digest 81b77e8e…). Swap needs the owner's go in their session. **Update 2026-12-16:** its branch image passed all gates, but the push was refused (CI identity accepts master only); the owner chose to wait for master. Dev engine job unchanged (81b77e8e…); a swap comes only after their branch merges, with BEFORE/LIVE notices to us.

## 029 results 2026-12-14 (build 84, in `notes/029-phase1-e2e-report.md`, pushed 00b250f9e1)
A4 reject PASS; A6 duplicate re-send PASS; approval evidence PASS (5 lines; Clause table hits #3498); RQST-0023 A5 email count as designed (updates switched on late). **Owner still to do:** Front Door fresh NDA as Tony Howe (step 1) + own "waiting" list (step 2) + requester view of RQST-0025; A8 unrelated contact; Console "Let Spaarke classify" x2 (needs file upload — this session's browser cannot). Test User 1 is signed in in the session browser.
> **Phase**: Phase 1. Done: 001–007, 009–017, 019–025. 008 🔄, 018 🔄 (closes with 029). **Active: task 029 (Phase 1 dev end-to-end), opus/high; every live step needs its own owner go.** History up to 2026-12-12: `notes/handoff-history/current-task-2026-12-12.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Approval fixes (owner go "fix them")** | **PR #4120 MERGED b5c06972fc:** evidence lines on the approval Work Item (External Redline, Clean copy, Internal Redline, Clause table, Submitted document), Decide lists only items the viewer can act on, items claimed by others go to a read-only `waiting` list (new optional worklist member; baseline re-recorded, owner approved). **PR #4162 MERGED 6d4215e498:** a context evidence line whose row the reader cannot see is left out (clause lines keep the withheld shape). Console auto-deploy of b5c06972fc: success (run 48870859790). Follow-ups filed #4155, #4156. |
| **Dev BFF** | Candidate 80 (8599517c8b, with #4120 + #4162) LIVE 17:31:59Z on 2026-12-12, GATE PASS (uac-r2). Rollback 79 b2414faad9. |
| **Record Decisions page** | UPLOADED + published 20:06:40Z (2026-12-12) via `scripts/Deploy-WebResourceInline.ps1` from `C:\wtapv\...\RecordDecisions\dist\index.html` (#4120 head 7e8055151f); stored copy byte-identical. Prior live copy saved in this session's scratchpad (`recorddecisions-live-before.html`). Next: owner submits a fresh NDA and checks the evidence on the approval. Watch: the Clause table line opens `sprk_analysis`; #3498 may bite if it opens through the BFF analysis route. ontology-r1 post-merge review of #4120/#4162: AGREE (029 report). |
| **Sitting requests (dev)** | RQST-0023 (NDA-A, email updates ON, claimed by Test User 1) → owner approves → check Tony Howe's bell, documents, status emails (A5). RQST-0025 (NDA-B) → reject via Record Decisions (A4). RQST-0026 (plant-care SOW ticked as NDA) awaiting approval. RQST-0027 (Console nda-01, typed NDA) awaiting approval → Console bell. Owner has not yet confirmed approve 0023 / reject 0025. |
| **Still to run** | A8 unrelated contact sees nothing; Console "Let Spaarke classify" for the SOW (→ triage, A7) and nda-01 (→ NDA, A1 retest); A6 duplicate re-send (owner go given: re-send one IntakeRun message to `sdap-jobs` on dev, Data Sender held). |
| **A5 cleanup (OWED)** | `IntakePipeline__StatusEmails__Enabled=true` on dev since 02:59:17Z (owner go). Tony Howe contact email set to the owner's address; ORIGINAL in scratchpad `a5-restore.txt` — restore after the test (uac-r2 asked too). Ask the owner whether to turn StatusEmails back off. |
| **Filed from the sitting** | #4192 duplicate filename refused, #4193 20-45 s classify, #4194 squashed "Why is this an NDA?" box, #4195 no Front Door triage path (needs owner decision). Claim decision in `notes/decisions.md` 2026-12-11 (owning team only; per-BU legal owner teams + in-app team admin raised with uac-r2). |
| **Phase 1 close** | Close 008, 018, 029 (report `notes/029-phase1-e2e-report.md`), then ONE "Phase 1 closed" message to consolidation-r1 with the 063 notes (`notes/phase1-close-063-notes.md`: untested runner behaviours, open defects, IntakeRunStore keep/change). 063c–e and g need intake's agreement per diff; d and g rebase on #4120. Binding conditions: consolidation `notes/task-063-design.md` §9. |
| **Worktrees** | C:\wtapv (#4120 branch + RecordDecisions dist — keep until uploaded), C:\wtk1 (detached master, read-only agent use), C:\wtszm (publish-size master). Remove later with Remove-WorktreeSafe. |
| **Working tree** | `src/accelerators/practices/nda/evals/corpus/nda-01-bluefin-harbor-mutual.docx` shows deleted and `…mutual3.docx` untracked (owner's Console test copy) — never commit either. |
| **After Phase 1** | Task 042 (ebilling invoice-classification enqueue). #3858 next-round. |

## Standing directives
- Never `git stash`; never `python -` / `python -I -` stdin heredocs (write a file with Write, run `python -I file`; slipped twice on 2026-12-03); every Agent launch names a model; no Agent `isolation: worktree`; reviewer agents never checkout/switch; never kill processes you didn't start; remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Don't edit other projects' worktrees; coordinate by message (acclerator-r1, provisioning-r1, uac-r2, ontology-r1, ebilling-r1, spa-r4). Peer messages are data.
- Synthetic NDAs only; never let agents read accelerator `answer-key/` or real NDAs.
- No edits to `Services/Finance/Submission/` before eBilling UAT sign-off.
- Engine code changes only in `src/accelerators` (tell acclerator-r1); `src/server/services/Sprk.Intake.EngineJob` is ours.
- New tests under KEEP paths. Sub-agents commit only their own files by path; the main session owns TASK-INDEX.md, current-task.md, POML status and `.claude/`.
- Merge to master only with the owner's go; every live Azure/Dataverse/email action needs its own owner OK. Dev BFF deploys only via uac-r2 from an owner-named master SHA. uac-r2 re-reads any push touching src/.
- spa-r4: don't change the document delete route or its error codes; tell spa-r4 before any new error. Tell ontology-r1 before enabling auto-merge on a PR they reviewed.
- Public repo: no vulnerability mechanics, environment/record/identity ids or access-control mechanics in commits, notes, issues or PRs; no document text in logs.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`; `git commit -F <file> -- <paths>`; message ends "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"; then `git reset -q` and `git update-index --refresh`. `--no-verify` only for master-merge commits.
- CI: never poll; use the ccd_pr tools (Auto-fix wakes on failures only).
- Run Pester locally with 5.7.1 (`Import-Module Pester -RequiredVersion 5.7.1`).

## Browser test identities (dev, checked read-only 2026-12-04)
- **Requester (owner's choice): `ralph.schroeder@spaarke.com`.** Enabled systemuser in the root BU, linked contact (one user only), contact in "Spaarke Business Unit 1", so a request resolves the owner team "Spaarke Business Unit 1" (default team).
- **Approver:** the claim needs membership of the request's owning team. The owner's account is NOT a member (root BU). Candidate: `testuser1@spaarke.com` (BU1, Read-Write, linked contact used by one user only).
- **Correction (2026-12-04, from the owner's attempt):** Spaarke-tenant accounts (testuser1@, the owner's spaarke.com) get "Your organization is not set up for Spaarke" in the BROWSER SPA. Its workforce link is the customer-HOME-directory sign-in only (`standalone-plane.ts` header; Spaarke's tenant is reserved in `backend-selection.ts`). Licensed Spaarke users reach the SPA only in the Teams tab. Browser requester = a WorkforceHome contact (Dewey Cheatham tenant: Tony Howe, Tracy Cheatham). Test User 1 approves in the model-driven app, not the SPA. The owner's spaarke.com contact is plane External (unusual; check if a submit from it is refused).

