# Current state — release-coordinator

> **Last Updated**: 2026-12-31 02:48Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | **Dev build 119 LIVE since 2026-12-31 01:42Z** (`c3f30e53a5f543cae1df816014b87ac65f52797c`, server and tool row RECALL-SESSION-FILE). Watch PASSED 02:14Z |
| **Next action** | Wait for IP's word that its repeat is done without an open fault; then start 120 at once (all gates passed): `bash start120.sh <HHMMSS>`, tell intake first. Order: locks, IP repeats the steps that write the four columns, build 120 with its watch, then the Copilot intake door only on the owner's yes in uac-r2's session (setting, restarts the server). Meanwhile **120 is FIXED at `4bd8b744690a3dd15dc8dca5b988256571af66b5`**: full tests run 52890625800 SUCCESS (15 "Passed!", 0 "Failed!"), three ArchTests parts and BFF seam tests green; package OK 03:36Z in `C:/wtbffe-4bd8b74469` (187 files, 8 widgets); snapshot of 119 there `deploy/rollback/wwwroot-20261231T033855Z`; 247 setting names unchanged, none of the forbidden ones; page built, `13a17bcf54cf`; start with `bash start120.sh <HHMMSS>` (runs `go120.ps1`: server, read-back, page); AGREE of rules-engine and rre-414 in (if run 52890625800 passes; job `ip-facts-changed` stays disabled, `Rules:IpRenewals:Enabled` absent; no look; way back to 119 fine), AGREE of IP and uac-r2 in (if run 52890625800 is green with a verdict for every part and the ArchTests of the commit are complete). Looks (uac-r2): messaging: one incoming email filed under a test record, one saved from Outlook, one archived email opened (messaging plans one uploaded test .eml: ask it for the other two when 120 is live); ebilling: one ordinary invoice submission, one notice; mcp-r3: one create from Copilot with a file, record once; onboarding: 401 without a token (not with one, data-onboarding); IP: one more right in its test family (owner, unit, family stamp read back) and one date change, then it cleans up its rows. Way back: server 119 alone, locks stay set, the page may stay. **`sprk_ipadministration` goes with it**, from the same commit directly after the server (build it after the package; save the live file; only this IP page). Before going back below #5003 count open FAMILY change requests, none now. |
| **Looks of 119 open** | ebilling #5045 (one ordinary decision that closes a finding: waits for a test user's sign-in by the owner), d: one message sent from dev, after-send once (real one from the log). Done: intake #5032 with the door off, ai-consolidation #5042, word-add-in #5044 |
| **IP** | Test on 119 over and passed (reported 03:08Z 2026-12-31). Not tried: a right to another family (#4946 only partly covered), a family made in the app, renewals, a close with a reason. **uac-r2's two locks are SET (03:48Z and 04:00Z), both `-Verify` through. IP's repeat of the four columns runs: NO deploy, restart or setting until IP reports it done without an open fault.** The locks stay on every way back down to 112. Once set, `-Revert` before any build without #4888. Rows "TEST IP 119 ..." stay until uac-r2 answers IP's clean-up question; 5 IP change requests wait, none FAMILY; `ip-facts-changed` disabled. When 120 is live IP repeats one create of a right (#5024): tell it. #5062 is not in 120 |
| **In 120** (server only as far as told); after "To come": next build | IP #5024 `bd57b616922db48a2474f2fc91de77dd675d77d5` (after-create step for rows created directly; in the path of sending an email, Signals, Decision Records, to-dos; tell IP when live, it says whether an IP create is repeated on it), IP #5018 (038b) `d48d37724b` (scripts, control plane; the control plane deploy still needs the owner's OK in provisioning's session), IP #5050 (both settings off), ebilling #5047 `6524200774410ca9cb8ae3ef6fbb8e87857ace4f` (#5041; tell it when live), data-onboarding #5049 `6f9434840e` (server only; stop and tell it if `OnboardingAdmin:JobResourceId` or `OnboardingAdmin:MigrationApplicationUserId` exists; look after: healthz 200, no options error for `OnboardingAdmin` in the start log, POST `/api/admin/onboarding/batches/00000000-0000-0000-0000-000000000001/stages/extract/start` without a token = 401, never with one; rollback safe), messaging #5056 `d51e9e97085a5f6d6ed554928aeede789bc6738b` and #5060 `4bd8b744690a3dd15dc8dca5b988256571af66b5` (server only; tell it the build number when live), rre-414 #5053, IP #5052. mcp-r3 #5055 `7c101afabe064eaa0ecb8de283f84010a8000b61` (second fix for #4961, server only; tell it when live; after the watch it opens a form and a card, and once five windows together, agreed). To come (build 121): IP #5062 `cadad5d875`, uac-r2 #5073 `a6b4d38c20` (look: save one Outlook .msg, To and Cc both there), mcp-r2 #5074 `3b05f083478dad4b203d94c692e7f924751bede1` (tell it number and live; it runs a playbook on a document in Copilot), agreed by uac-r2 and not landed yet: #5061, #5072, #5077; uac-r2 wants the full SHA for its AGREE; ai-consolidation #5069 MERGED `dc959cb03af325d915067378028f82f257396db3` (server only) with its #5075 (Console only, not merged; one build for both, its look after), messaging #5066 MERGED `377c28b38e7427b5aa21131592d764884df4034b` (server only) (next build), data-onboarding slice 4, rules-engine 405l (off by default), ai-consolidation #5021 (063d, after RQST-0035 is through Return and Record), mcp-r2 #5074 (fix for #5051, owner said yes; server only, not merged, uac-r2 reviews; it tells me when merged and checks in Copilot after). |
| **How to start a build** | Full tests (`gh workflow run ci-master-full-tests.yml --ref master -f sha=`), worktree, snapshot, `buildNNN.ps1` (8 widgets), AGREE of uac-r2, rules-engine and IP, notices, then the pattern of `start119.sh <HHMMSS>` with `goNNN.ps1` (drop its tool row step): it stops by itself when the network, queues, writes or file moves are not clean. Start two minutes after a five-minute mark, 10 minutes away from 05:00Z and 06:00Z, tell intake first (it stops its reads). Never at the same time as another session's step on dev |
| **Way back** | Ask uac-r2 first unless dev is down; queues empty, same start rule. From 119: the saved row first (`C:/code_files/spaarke-restore-points/dev/rows/RECALL-SESSION-FILE-20261231T002555Z.json`), then server 118 `8620de2d16` (snapshot `C:/wtbffe-c3f30e53a5/deploy/rollback/wwwroot-20261231T002510Z`). From 118: 117 `1e85f4a259` alone (snapshot `C:/wtbffe-8620de2d16/deploy/rollback/wwwroot-20261230T223219Z`). From 117: 116 `e81be54b7c` (snapshot `C:/wtbffe-1e85f4a259/deploy/rollback/wwwroot-20261230T201338Z`), then Console file `9b2eb65ef488` and pages `93bb96a466dc`, `5df855e50244`. From 116: 115 `0a3b89d1bf` (snapshot `C:/wtbffe-e81be54b7c/deploy/rollback/wwwroot-20261230T183624Z`) with Console `1ae3030f93c1` and page `b66e53a5b1ae`; count open FAMILY change requests first (0 = fine). Below: 114 `cd08965c20` (snapshot `C:/wtbffe-0a3b89d1bf/deploy/rollback/wwwroot-20261230T162753Z`) with Console `18556e093d33`; 113 `2e60f20634` with Console `79d4084b32`; then 112 server alone. 117 and older do not see the job locks of 118 and later. Compose text saved as documents first. The invoice date columns stay Date Only on every one |
| **Not to do** | Nothing at ACME, no cut commit yet. **No SpaarkeMaster import on dev** (#3859: source follows by `fix/ebilling-3859-package-source`; when the ACME commit is named, tell ebilling). No build with #4841 to an environment without its nine columns. A customer environment's first step to a build with #5022 needs its own plan without overlap (uac-r2 and provisioning) |
| **Open looks, older** | mcp-r2 #5015: "filed" after a real send from the Copilot card (owner, one test e-mail to a test user). intake #5001: RQST-0035 after the owner's approval |
| **Background** | Two-hourly session check `8f2ae8da` (`17 */2 * * *`, session-only: look at CronList after a restart). A BFF package takes 20 to 60 minutes; memory on this PC is short. Scripts in `C:/Users/ralph/AppData/Local/Temp/claude/s/842711544126/scratchpad`, copies in `C:/code_files/spaarke-restore-points/coordinator-scripts`: `build119.ps1`, `go119.ps1`, `start119.sh`, `pre118.sh [queues]`, `lock118.sh`, `toolrow.py save|show`, `saveweb.py save|show`, `extra109.sh <start> <end>`, `q.py` (KQL), `hum6.py` (survey); watch = `notes/gate-bff-dev.ps1 -Start -End` plus `extra109.sh` and `lock119.sh` |
| **Uncommitted** | None |

## Way back to 111: CLOSED since about 02:46Z 2026-12-31

IP's marked family row "TEST IP 119 FAMILY" is the first IP row on dev. 112 `5c23b8f816` is the oldest build left. If IP deletes its rows at the end: ask uac-r2 before counting 111 as open again (terms: `notes/conditions.md` and the deploy log).

## Other queue

- CI: #5071, the job "Owner teams script tests" runs close to its 10-minute limit and is cancelled at times (a cancelled job is no pass: re-run it). Cause measured 2026-12-31: `Set-IpFieldSecurity.Tests.ps1` takes 193 of 382 s (comment on the issue). IP took it (two parallel parts, every test and the limit stay) and sends me the PR.
- #5063 merged `f4cf3622f6` (script only, no deploy). Dev's firm profile is version 3, default model Reasoning.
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
- **Do not name the cut before provisioning says that the IP side is done** (2026-12-31). Before any ACME or control plane step read `C:/code_files/spaarke-restore-points/coordinator-private/acme-stop-lines.md` (private, not in git).
- Still needed before the cut is named: IP's test on dev passed (with 038b); code-reuse's dev checks of library 2.2.0 passed (the owner's six steps are open) and the owner's go for it; the cut contains #4928 `38c840e049`; (the real inbound email PASSED on build 114, 17:30Z, provisioning) the owner's look at Invoice Review, Procedures and Financials. SpaarkeMaster hold lifted for a release built from `063d8d31ee` or later. No H2a run for ACME with #4920 before the owner's yes. #4799: a Matter form field points to a missing column (provisioning looks at it).
- **IP's branch #4888 is on master**, so it is in the cut: name the cut only after a dev build with #4888 has run and its dev checks passed, in the order of its `notes/release-order.md` (provisioning).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 119 `c3f30e53a5f543cae1df816014b87ac65f52797c`, since 2026-12-31 01:42Z, 247 settings (`SystemAlerts__Enabled` true, dev only); tool row RECALL-SESSION-FILE of the same commit | Tool row first, then 118 (deploy log) |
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

## Open for the owner (survey of the sessions, 2026-12-31 03:47Z; next check compares with it)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` section 6. Security details stay in the session that asked: this file is public.

**Asked and waiting, newest first**

1. uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: NEW: switch on submitting requests through Copilot on dev (yes for dev only, or no). Would follow after the locks, IP's repeat and 120; restarts the server (recommend yes for dev only).
2. specialist-legal-agents `local_4b9e6f54-af11-4f41-854e-60f66968649b`: Reasoning answered yes. NEW: when a clause meets the acceptable fallback of the playbook, accept the whole clause or only the term that the fallback names (\"whole clause\" / \"only that term\", as it works now; a legal choice, no recommendation).
3. admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`: scripts answered yes. Next there: name the administrator group, give people the role.
4. rre-408b `local_864c1c8b-d082-4476-ab70-226d6b6a85c0`: OK the texts of the screen for closing a Task and four timeline labels (asked about 19:23Z; only the owner can judge them).
5b. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6` (the owner: "I will later", do not ask again; #5028 answered yes, being fixed there and in ontology): sign in as a test user in the browser pane, so that it can check one billing decision on build 119 (#5045); not urgent, holds nothing up. It makes no decisions with the owner's account.
5a. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: NEW: widen the Due and Added columns in the portal's Events list, one settings record on dev and a small PR (recommend yes). The two earlier questions are answered (21:30Z).
6. provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`, for the ACME cut: the look at Invoice Review, Procedures and Financials on dev. Also there: is the matter suggested for the test e-mail the right one? Optional: the name of an ordinary ACME user for the save test. Later: the control plane deploy with #4945.
7. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: six sign-in steps in an incognito window (needed before library 2.2.0 goes anywhere else, ACME included), then the go for 2.2.0. The sign-in screen for the older pages: answered ("Add the screen"), being built.
8. mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108`: #5051 answered yes, being fixed (#5074). Later: one test e-mail from the Copilot card to a test user (does it say "filed"?), then closing the project.
9. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
10. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707); a second paid measurement (#4774); the interpreter's Action row on dev.
11. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: approve RQST-0035 (synthetic NDA, as someone of the owning team such as Test User 1; also lets ai-consolidation merge #5021; recommend yes). RQST-0036 needs no approval. Also a one-time sign-in as Test User 1. The reconciliation page look is done. RQST-0032 and RQST-0033 stay undecided.
12. quality triage `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes).
13. mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: add the ticked proposals to #4624 (recommend yes).
14. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude. accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips.
15. Here: two small add-in checks (`.md` file; remove a file during upload). Optional: the two redirect URIs on the BFF's app registration. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop; nobody touches it.

**Put off by the owner (do not ask):** Regenerate ribbon metadata ("later"); ai-consolidation's two-person check (#4901, "Later", 17:20Z; must pass on dev before ACME's users get the version).

**Expected later:** ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: runs the approved test alert on ACME on 2026-12-31 after 12:05 PM Eastern; app and session must be open. uac-r2: data-onboarding's three batch columns. rules-engine: gitleaks (a yes there, install not seen).

**Working or waiting for tests:** rules-engine (#5072), rre-414 (#5061), rre-408b, data-onboarding (slice 4), messaging (#5066), ebilling (#5065, also needs a new `sprk_invoicereviewpage`), ontology (its part of #5028), ai-consolidation (#5075), mcp-r2 (#5074), uac-r2 (locks, #5073), IP (waits for the locks). mcp-r3 waits for the end of the watch of 120.

**Messages sent this check (03:50Z):** messaging (#5066 is clean) and specialist-legal-agents (#5063 is clean).

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
