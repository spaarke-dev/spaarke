# Current state — release-coordinator

> **Last Updated**: 2026-12-30 22:36Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | **Dev build 118 LIVE, watch PASSED 23:54Z.** Dev is free for IP's `-Apply` (it waits for the owner's yes in its session) and for mcp-r3's look. **Build 119 FIXED 00:27Z (2026-12-31): `c3f30e53a5f543cae1df816014b87ac65f52797c`**, server, then the tool row RECALL-SESSION-FILE: #5034, #5045, #5032 (new widget submit-request, door stays absent), #5046, #5042, #5044, #5048, #5031. `OnboardingAdmin:JobResourceId` stays absent. Tests run 52869981466; snapshot of 118 and package in the background (`C:/wtbffe-c3f30e53a5`, `build119.ps1`: BUILD OK, 8 widgets); AGREE: IP yes, uac-r2 and rules-engine asked; for 120: IP #5024 (after-create step; when a build has it, tell IP, it tests on it) and #5050 (both settings off); `go119.ps1` writes the row too; live row saved in `restore-points/dev/rows` (way back: row first, then server 118). Planned about 01:30Z, queues 0, two minutes after a mark; IP goes first if the owner answers it, 117 is live and its watch passed. 118 = `8620de2d16eba529c5a7980023523e130fcf0b90`, SERVER ONLY: data-onboarding #5007, mcp-r3 #5025 and #5029, IP #5019, ai-consolidation #5030, ebilling #5022 (atomic job lock), admin monitoring #5038 (scripts and package source, NOT run by it) |
| **Gates of 118** | Full tests run 52853515203 (green, no "Failed!"); CI on the commit; snapshot of 117 and package in the background (task `b2qdwfyls`, worktree `C:/wtbffe-8620de2d16`, `build118.ps1`): **DONE, BUILD OK 22:49:24Z**, 7 widgets, 185 files, snapshot `wwwroot-20261230T223219Z`; right before the start run `pre118.sh` (scratch; `pre118.sh queues` for the queues alone); AGREE: rules-engine yes, IP yes, **uac-r2 yes with terms** (tests clean; ArchTests parts green on the commit, read; queues 0; not during IP's steps; nothing of #5038 run; no setting; looks a to e: log clean, one document save, one intake run, one message, one Copilot request and the create widget; dead letters before: sdap-jobs 4116, sdap-communication 78, office-upload-finalization 14, sprk-provisioning-jobs 10, document-events 4, intake-engine-requests 2; more = tell it). **Term 2 settled: option A (start between the job marks) is enough, dev only, this deploy, by uac-r2.** Its points: (1) right before the start: queues 0 active, no user request for 10 minutes, no secure-child, email filing or container migration run that is moving files (they take the lock through `DocumentContainerRelocator`); (2) overlap at least 10 minutes away from 00:00Z, 05:00Z, 06:00Z: NO start from 23:47Z to 00:12Z; (3) read the queues again just before the overlap, stop if possible, otherwise go on and tell it the job; (4) afterwards read the log of the overlap for all lock users and file moves: same file, document, invoice or email in both processes = tell uac-r2 before any repair. Same on a way back unless dev is down. Customer environments need their own plan without overlap for #5022 (uac-r2 takes it to provisioning); then live: names equal `names117.txt` (247), rights, renewals, families 0, queues 0 active, no user traffic, IP not started |
| **Start of 118** | About 23:20Z or later, 2026-12-30, with `go118.ps1` (ready), **two minutes after a five-minute mark** (for example 23:22:00Z): scheduled jobs that use the job lock start on the mark and end within 90 seconds, the old process stops about 65 seconds after the start; old and new builds do not see each other's locks. Tell IP one line when it starts. **IP goes first**: if it says that the owner answered, 118 waits until its test ends |
| **After 118** | Log, LIVE notices (rules-engine, IP, uac-r2, ebilling, mcp-r3, ai-consolidation, intake, data-onboarding). Watch 30 minutes; count `ProcessingLockUnavailableException`, "was not renewed", "Renewing the processing lock", jobs retried more than before (single ones harmless, a stream not). Looks: ebilling (jobs of one invoice), intake (first new run is created and starts), mcp-r3 (create windows, 30 MB, 50 MB refused with 413: ONLY AFTER the end of the watch, tell it) |
| **IP** | 038b (#5018, green, open): waits for the owner's yes in IP's OWN session (the owner said yes in uac-r2's, 21:25Z). Then: IP's dry run, message to me, `-Apply`, message, first right (log it, closes 111, tell uac-r2 and rules-engine), test, message at the end. NO dev restart from its `-Apply` to the end of its test; it needs no app setting. After it: uac-r2's two locks (IpRightBaseDates, IpRightTypeAndParent; about an hour, no deploy; once set, `-Revert` before any build without #4888) |
| **Queue for 119** | ebilling #5045 MERGED `003c176341a2c6395591da59d580e5d1ac43663c` (server only; 503 "try again" instead of 403 when Dataverse does not answer the rights check; in the watch count 503s with a code ending in `check_unavailable`: a single one is a throttle, many are not). ai-consolidation #5042 MERGED `b4a193ea841d644e9deb6e13b8a8f17ac80ca4d9` (#5036, search over all files of a chat; ORDER: server first, then the tool row `infra/dataverse/sprk_analysistool-recall-session-file-row.json`, save the live row before; way back: row first, then server; tell it when both are live, it does the look). messaging #5046 MERGED `8004c01a469a45f031fc4ba13c7da854962ac039` (server only; the after-send job renews its lock while it works; no look, tell it the build number when live; one more server-only change of messaging follows). word-add-in #5044 MERGED `cdba2330b9f7c8ac8d707f752418248c93747c22` (#4857, server only; saves with a missing attachment or missing AI jobs now end Failed with OFFICE_012, "Not added" or "Saved, but not profiled or indexed": send each to word-add-in; tell it the build number). To come: intake #5032 MERGED `b1cff8de6ef0791b46978352b78533051b4fad07` (submit a stored document from Copilot; server and MCP card, no schema or setting; `IntakePipeline:Doors:Copilot` stays ABSENT everywhere, needs the owner's go), data-onboarding #5034 (MERGED, ask for commit and terms), ai-consolidation #5021 (063d, after RQST-0035 is through Return and Record). admin monitoring: two setup scripts of #5038 on dev, only on the owner's yes there |
| **Way back from 117 and 118** | Ask uac-r2 first unless dev is down. From 118: server 117 alone (snapshot in `C:/wtbffe-8620de2d16/deploy/rollback`), queues empty, same timing rule. From 117: 116 `e81be54b7c` (snapshot `C:/wtbffe-1e85f4a259/deploy/rollback/wwwroot-20261230T201338Z`), then Console file `9b2eb65ef488` and pages `93bb96a466dc`, `5df855e50244`. From 116: 115 `0a3b89d1bf` (snapshot `C:/wtbffe-e81be54b7c/deploy/rollback/wwwroot-20261230T183624Z`) with Console `1ae3030f93c1` and page `b66e53a5b1ae`; count open FAMILY change requests first (0 = fine). Below: 114 `cd08965c20` (snapshot `C:/wtbffe-0a3b89d1bf/deploy/rollback/wwwroot-20261230T162753Z`) with Console `18556e093d33`; 113 `2e60f20634` with Console `79d4084b32`; then 112 server alone. Compose text saved as documents first. The invoice date columns stay Date Only on every one of them |
| **Not to do** | Nothing at ACME, no cut commit yet. **No SpaarkeMaster import on dev** (#3859: source follows by `fix/ebilling-3859-package-source`; when the ACME commit is named, tell ebilling). No control plane deploy before 038b is on master. No build with #4841 to an environment without its nine columns |
| **Open looks** | mcp-r2 #5015: "filed" after a real send from the Copilot card (owner, one test e-mail to a test user). intake #5001: RQST-0035 after the owner's approval |
| **Background** | Two-hourly session check `8f2ae8da` (`17 */2 * * *`, session-only: look at CronList after a restart). A BFF package takes 30 to 60 minutes. Scripts in `C:/Users/ralph/AppData/Local/Temp/claude/s/842711544126/scratchpad`, copies in `C:/code_files/spaarke-restore-points/coordinator-scripts`: `buildNNN.ps1`, `goNNN.ps1`, `saveweb.py save|show`, `extra109.sh <start> <end>`, `q.py` (KQL), `unpub.py`; watch = `notes/gate-bff-dev.ps1 -Start -End` plus `extra109.sh` |
| **Uncommitted** | None |

## Way back to 111 (only until IP's first right)

Snapshot `C:/wtbffe-5c23b8f816/deploy/rollback/wwwroot-20261230T043056Z`, together with the Console `58a80c01f2` (`6d01420a3c3d`), IP's three pages, EventDetailSidePane and SmartTodo from the restore points; `bff_auth.js` only for a sign-in fault. First: uac-r2's agreement (dev down: at once, tell it after), rules-engine's and IP's counts still 0, queues empty, Compose text saved and Console tabs closed, IP locks reverted if set. Nobody deletes test chats on 111. Going up again is a new question to uac-r2.

## Other queue

- The status tool for a person without Read (intake asks uac-r2 which test user; the owner signs in).
- Docketing: the look with real notices and suggestions before `Rules:DocketCandidates:Enabled` anywhere (deploy log).
- One Outlook save with an attachment (a save was seen 17:27Z on 114; content not read).
- Worktrees that can go with the safe script: `C:/wtbffe-0e568ee74c`, `C:/wtbffe-edbca08cb3`; after IP's first right also `C:/wtbffe-a8c6a2a492` and `C:/wtbffe-314d0cb403`.

## IP buttons on dev

Imported 00:38Z, stored definitions right; NOT live in the app. The server's app feed is one import behind (read ~10:05Z). Only the owner can fix it now: Regenerate ribbon metadata (Command checker, a real browser, about 15 minutes, then clear the browser cache); it also brings #4570. The owner answered "later" on 2026-12-24: told again 2026-12-28 as information, do not press. Otherwise it may catch up by itself. IP told. No re-import.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- **Agreed with provisioning 14:20Z:** one cut commit with its own dev server build and checks . From naming it until provisioning's PUBLISH RUN HAS STARTED (it packs master's tip; corrected ~16:00Z) I ask every session to hold merges that touch SpaarkeMaster, the pages or the API; provisioning lists what landed since, before the release PR merges and before the publish. The release PR rebuilds all pages and changed controls inside the hold: warn provisioning shortly before naming, and name it when few sessions have something to merge. If IP's PCT work is in the cut, its job type must exist at ACME too.
- Still needed before the cut is named: IP's test on dev passed (with 038b); code-reuse's dev checks of library 2.2.0 passed (the owner's six steps are open) and the owner's go for it; the cut contains #4928 `38c840e049`; (the real inbound email PASSED on build 114, 17:30Z, provisioning) the owner's look at Invoice Review, Procedures and Financials. SpaarkeMaster hold lifted for a release built from `063d8d31ee` or later. No H2a run for ACME with #4920 before the owner's yes. #4799: a Matter form field points to a missing column (provisioning looks at it).
- **IP's branch #4888 is on master**, so it is in the cut: name the cut only after a dev build with #4888 has run and its dev checks passed, in the order of its `notes/release-order.md` (provisioning).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 118 `8620de2d16eba529c5a7980023523e130fcf0b90`, since 2026-12-30 23:22Z, 247 settings (`SystemAlerts__Enabled` true, dev only) | 117 alone (deploy log) |
| Four wizard pages (create matter, project, work assignment; summarize files) | `4b9813e656`, 2026-12-28 11:40:42Z | Restore points `-20261210T04320xZ.html` |
| External portal | `external-spa-dev-c6fecc13f0`, 2026-12-30 05:47:16Z | Tag `external-spa-dev-cc4de21355` |
| Console | file hash `ecece69571ee`, source `b6a9bf0e04`, 2026-12-30 21:05:42Z | file hash `9b2eb65ef488`, together with server 116 |
| IP's three pages, `bff_auth.js`, EventDetailSidePane, SmartTodo | `5c23b8f816`, 2026-12-30 05:10Z to 05:15Z (hashes in the deploy log) | Restore points of 04:31Z, together with server 111 |
| Ten pages | `edbca08cb3`, 2026-12-29 02:54Z (hashes in the deploy log) | `C:/code_files/spaarke-restore-points/dev/webresources`, files of before 02:53Z |
| `sprk_procedurespage` | `421a7378f5`, 2026-12-25 16:12:22Z, sha `1a5f8b62…` | `sprk_procedurespage-20261224T141433Z.html` |
| Control plane (API and Worker) | `2b99622153`, 2026-12-26 16:54Z | Only while no run has started with it (H7b version 19): swap the API slots back (staging holds `8e32dd6d35`), redeploy the Worker at `8e32dd6d35`. After a run, fix forward |
| `sprk_communicationconversationpage.html` | `e25dd1a715`, 2026-12-26 03:35:37Z, sha `f23f5785…` | `sprk_communicationconversationpage-20261224T185516Z.html` |
| `sprk_fieldmapping_push` | `e25dd1a715`, 2026-12-26 03:35:15Z | `sprk_fieldmapping_push-20261207T025301Z.js` |
| Office add-ins | `e25dd1a715`, 2026-12-26 02:51Z | The same workflow with `95ed14b0dc` |
| `sprk_recorddecisions` | `1e85f4a259`, 2026-12-30 21:06:00Z, `4c063f6f5027` | `93bb96a466dc`, restore points |
| `sprk_invoicereviewpage` | `1e85f4a259`, 2026-12-30 21:06:16Z, `4597199b0e6e` | `5df855e50244`, restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest from `e25dd1a715` (2026-12-26): CommunicationActions 1.3.36, CommunicationConversationPanel 1.18.21, CommunicationMessageActions 1.0.15, SemanticSearchControl 1.1.103; CommunicationTimeline 1.0.17 from `aee6f64718`; FormWizardHost 1.0.2 from `4b9813e656` (2026-12-28 11:52Z) | Previous solution version; live files `pcf\*-build102-round` |

## Open for the owner (survey of the sessions, 2026-12-30 23:50Z; next check compares with it)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` section 6. Security details stay in the session that asked: this file is public.

**Asked and waiting, newest first**

1. IP `local_81160a7a-39e8-4363-82bb-3c1491cfb17d`: create the IP team and role on dev (038b). The owner said yes in uac-r2's session (about 21:25Z, "Yes create team"), but IP asks for the yes in ITS OWN session and waits. Holds up IP's test and the ACME cut (recommend yes).
2. specialist-legal-agents `local_4b9e6f54-af11-4f41-854e-60f66968649b`: NEW: make Reasoning the default model for contract reviews in the firm profile on dev (its answers: "yes, use Reasoning" or "keep Standard"; its results are in that session).
3. admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`: READY since #5038 merged: run its two setup scripts on dev (column format of What To Do, then the form; I would run them; recommend yes). Next there: name the administrator group, give people the role.
4. rre-408b `local_864c1c8b-d082-4476-ab70-226d6b6a85c0`: OK the texts of the screen for closing a Task and four timeline labels (asked about 19:23Z; only the owner can judge them).
5. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6` or ontology `local_b4304758-3423-4111-9df5-9f6286f31743` (one answer is enough): NEW: fix #5028 now, "try again" instead of a refusal when the server can't confirm who someone is (recommend yes).
5a. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: NEW: widen the Due and Added columns in the portal's Events list, one settings record on dev and a small PR (recommend yes). The two earlier questions are answered (21:30Z).
6. provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`, for the ACME cut: the look at Invoice Review, Procedures and Financials on dev. Also there: is the matter suggested for the test e-mail the right one? Optional: the name of an ordinary ACME user for the save test. Later: the control plane deploy with #4945.
7. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: six sign-in steps in an incognito window (needed before library 2.2.0 goes anywhere else, ACME included), then the go for 2.2.0. The sign-in screen for the older pages: answered ("Add the screen"), being built.
8. mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108`: NEW: close the project (recommend yes, after one test e-mail from the Copilot card to a test user: does it say "filed"?).
9. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
10. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707); a second paid measurement (#4774); the interpreter's Action row on dev.
11. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: approve RQST-0035 (synthetic NDA, as someone of the owning team such as Test User 1; also lets ai-consolidation merge #5021; recommend yes). RQST-0036 needs no approval. Also a one-time sign-in as Test User 1. The reconciliation page look is done. RQST-0032 and RQST-0033 stay undecided.
12. quality triage `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes).
13. mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: add the ticked proposals to #4624 (recommend yes).
14. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude. accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips.
15. Here: two small add-in checks (`.md` file; remove a file during upload). Optional: the two redirect URIs on the BFF's app registration. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop; nobody touches it.

**Put off by the owner (do not ask):** Regenerate ribbon metadata ("later"); ai-consolidation's two-person check (#4901, "Later", 17:20Z; must pass on dev before ACME's users get the version).

**Expected later:** ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: runs the approved test alert on ACME on 2026-12-31 after 12:05 PM Eastern; app and session must be open. uac-r2: data-onboarding's three batch columns. rules-engine: gitleaks (a yes there, install not seen).

**Working or waiting for tests:** data-onboarding (#5034 merged), rre-408b, rre-414 (#5048), code-reuse, messaging, ebilling (#5047). word-add-in, uac-r2, rules-engine and ci-self-hosting have nothing open. mcp-r3 waits for the end of my watch of 118. ai-consolidation's #5021 waits for RQST-0035.

**Messages sent this check (23:50Z):** none needed.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
