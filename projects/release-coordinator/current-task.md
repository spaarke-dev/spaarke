# Current state — release-coordinator

> **Last Updated**: 2026-12-31 13:01Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | **Dev build 124 LIVE since 12:16Z 2026-12-31** (`cfea77076ea200f59c174c96c9a9cccbb3e0aefe`, server only, stop-first, down 144 s; Console `4d27aac7bf49`, page `sprk_invoicereviewpage` `072a9521f120`). Watch PASSED 12:47Z. No deploy is running |
| **Next action** | 1. IP's look passed and stopped 12:59Z. Waiting for rules-engine's look for #5095 (two marked test Tasks made 12:58:34Z, to be deleted); log it. 2. **The owner said YES to both dev steps at 12:55:26Z in uac-r2's session (read there).** Order: after IP's stop and rules-engine's look, data-onboarding's column step (ten columns, three profiles, five memberships; no restart; the new `sprk_signal` option is a later second step, its label changes first); then uac-r2 sets `IntakePipeline__Doors__Copilot` = true on spaarke-bff-dev only, stop, set, start (I agreed, 12:58Z). Tell uac-r2 when all three have ended and queues are 0; it names the minute; then hold everything, ask intake to be ready for two tries. Column step not started by 14:00Z: tell uac-r2, the setting goes first. Afterwards 248 names expected. **Both steps wait until AFTER the PC restart** (told uac-r2, data-onboarding, intake 13:01Z). 3. **PC restart: the owner said yes (system-monitor, 13:00Z, with a graphics driver update).** No dev build, no setting, no column step until system-monitor's all-clear. It asks me once more right before "ready": say yes only when IP and rules-engine have reported their stop and test records deleted, and no step runs on dev. After the restart: recreate the two-hourly check (CronCreate, `17 */2 * * *`, text as in the last survey: "Keeping project sessions moving", steps 1 to 6), check healthz, scratch folder (copies of the scripts in coordinator-scripts), then go on with 2. 4. Build 125, no time yet: IP #5100 `a6011ea88e` (server only, no live step), #5104 (a test); check #5099, #5103, #5105 of ai-consolidation (terms, private list). Every dev deploy goes stop-first (`notes/stop-first.md`; scripts `go124.ps1`, `start124.sh`). The way back is 123, stop-first |
| **Looks open** | 119: ebilling (billing decisions, #5045), one message sent from dev (after-send once, a real one from the log). 120: messaging (a new incoming email, asked of the owner), ebilling #5047 (one invoice submission); both ebilling looks wait for the test user's sign-in, which the owner does later. 121, 122, 123: none, all passed. Private items: coordinator-private/open-private-items.md (read before naming the ACME commit) |
| **IP** | Team (no members) and read-only role on dev; uac-r2's two column locks SET, they stay on every way back down to 112. **111 stays CLOSED** (both locks need 112 or newer; going lower = taking both off, the owner's decision). `ip-facts-changed` and both IP switches stay off. Before a way back below 116 count open FAMILY change requests |
| **To come** | provisioning's #5081 (merged 07:15Z, first live run with 122). For the trial: start only when an earlier restart is well finished (it reads the container logs to prove that the old process ended); send provisioning "Deployed after", "Down for", the line about that proof and whether the file check answered while stopped. No fallback; a failure leaves the app STOPPED: check the deploy's result and the files, then `az webapp start -g rg-spaarke-dev -n spaarke-bff-dev`. **Dev only** (private stop lines) |
| **How to start a build** | Full tests (`gh workflow run ci-master-full-tests.yml --ref master -f sha=`), log needs 15 "Passed!" and 0 "Failed!"; worktree `C:/wtbffe-<sha10>`; `buildNNN.ps1` (8 widgets, about 35 minutes), `pagesNNN.ps1` for pages; settings names against `names120.txt`; snapshot; AGREE of uac-r2, rules-engine and IP; tell intake first (it stops its reads); `start120.sh <HHMMSS>` with `go120.ps1` as the pattern: it stops by itself when the network, queues, writes or file moves are not clean. Start two minutes after a five-minute mark, 10 minutes away from 00:00Z, 05:00Z and 06:00Z |
| **Way back** | Ask uac-r2 first unless dev is down; queues empty, same start rule. From 123: server 122 `5b3e41f0cd` alone (snapshot `C:/wtbffe-74fdbe80a6/deploy/rollback/wwwroot-20261231T090715Z`). From 122: server 121 `b9906fcb8a` (snapshot `C:/wtbffe-5b3e41f0cd/deploy/rollback/wwwroot-20261231T074028Z`), then page `sprk_invoicereviewpage-20261230T210616Z.html`. From 121: server 120 `4bd8b74469` (snapshot `C:/wtbffe-b9906fcb8a/deploy/rollback/wwwroot-20261231T053757Z`), then Console file `ecece69571ee` (`sprk_spaarkeai-20261230T210542Z.html`); nothing to count, locks stay. From 120: server 119 `c3f30e53a5` alone (snapshot `C:/wtbffe-4bd8b74469/deploy/rollback/wwwroot-20261231T033855Z`), locks and page stay. From 119: the saved row first (`C:/code_files/spaarke-restore-points/dev/rows/RECALL-SESSION-FILE-20261231T002555Z.json`), then 118 `8620de2d16` (snapshot `C:/wtbffe-c3f30e53a5/deploy/rollback/wwwroot-20261231T002510Z`). From 118: 117 `1e85f4a259` alone (snapshot `C:/wtbffe-8620de2d16/deploy/rollback/wwwroot-20261230T223219Z`). From 117: 116 `e81be54b7c` (snapshot `C:/wtbffe-1e85f4a259/deploy/rollback/wwwroot-20261230T201338Z`), then Console file `9b2eb65ef488` and pages `93bb96a466dc`, `5df855e50244`. From 116: 115 `0a3b89d1bf` (snapshot `C:/wtbffe-e81be54b7c/deploy/rollback/wwwroot-20261230T183624Z`) with Console `1ae3030f93c1` and page `b66e53a5b1ae`; count open FAMILY change requests first (0 = fine). Below: 114 `cd08965c20` (snapshot `C:/wtbffe-0a3b89d1bf/deploy/rollback/wwwroot-20261230T162753Z`) with Console `18556e093d33`; 113 `2e60f20634` with Console `79d4084b32`; then 112 server alone. 117 and older do not see the job locks of 118 and later. Compose text saved as documents first |
| **Not to do** | Nothing at ACME, no cut commit yet. **No SpaarkeMaster import on dev** (#3859: source follows by `fix/ebilling-3859-package-source`; when the ACME commit is named, tell ebilling). No build with #4841 to an environment without its nine columns. A customer environment's first step to a build with #5022 needs its own plan without overlap (uac-r2 and provisioning) |
| **Open looks, older** | mcp-r2 #5015: "filed" after a real send from the Copilot card (owner, one test e-mail to a test user). intake #5001: RQST-0035 after the owner's approval |
| **Background** | Two-hourly session check `8f2ae8da` (`17 */2 * * *`, session-only: look at CronList after a restart). Memory on this PC is short (about 1.7 GB free). Scripts in `C:/Users/ralph/AppData/Local/Temp/claude/s/842711544126/scratchpad`, copies in `C:/code_files/spaarke-restore-points/coordinator-scripts`: `build120.ps1`, `pages120.ps1`, `go120.ps1`, `start120.sh`, `pre118.sh [queues]`, `lock120.sh` (time windows fixed for 120), `saveweb.py save|show`, `toolrow.py save|show`, `extra109.sh <start> <end>`, `q.py` (KQL), `hum7.py` (survey); watch = `notes/gate-bff-dev.ps1 -Start -End` plus `extra109.sh` and `lock120.sh` |
| **Uncommitted** | None |

## Other queue

- #5063 merged `f4cf3622f6` (script only, no deploy). Dev's firm profile is version 3, default model Reasoning.
- The status tool for a person without Read (intake asks uac-r2 which test user; the owner signs in).
- Docketing: the look with real notices and suggestions before `Rules:DocketCandidates:Enabled` anywhere (deploy log).
- One Outlook save with an attachment (a save was seen 17:27Z on 114; content not read).
- Old worktrees `0e568ee74c`, `edbca08cb3`, `a8c6a2a492`, `314d0cb403` and the script worktree are removed (2026-12-31).

## IP buttons on dev

Imported 00:38Z, stored definitions right; NOT live in the app. The server's app feed is one import behind (read ~10:05Z). Only the owner can fix it now: Regenerate ribbon metadata (Command checker, a real browser, about 15 minutes, then clear the browser cache); it also brings #4570. The owner answered "later" on 2026-12-24: told again 2026-12-28 as information, do not press. Otherwise it may catch up by itself. IP told. No re-import.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- **Agreed with provisioning 14:20Z:** one cut commit with its own dev server build and checks . From naming it until provisioning's PUBLISH RUN HAS STARTED (it packs master's tip; corrected ~16:00Z) I ask every session to hold merges that touch SpaarkeMaster, the pages or the API; provisioning lists what landed since, before the release PR merges and before the publish. The release PR rebuilds all pages and changed controls inside the hold: warn provisioning shortly before naming, and name it when few sessions have something to merge. If IP's PCT work is in the cut, its job type must exist at ACME too.
- **New blocker for any window at ACME (2026-12-31): an owner decision that provisioning brings.** Read the private stop-lines file first; the newest entry forbids some calls that only read.
- **The IP side is DONE** (provisioning, 2026-12-31 after 05:17Z). **Still don't name the cut:** it waits for the owner's look at the three pages (provisioning's session) and the six sign-in steps (code-reuse's session). The commit: `4bd8b744690a3dd15dc8dca5b988256571af66b5` or later on master; if it holds #5069 (121 and later), the index condition in conditions.md must pass at ACME first, and #5022 needs its plan without overlap. #5017 is fine in it; ebilling's Date Only PR stays out until the publish run has started. The two-person check of #4901 passes on dev, on the same code, before the ACME window opens (do not ask the owner now). Before any ACME or control plane step read `C:/code_files/spaarke-restore-points/coordinator-private/acme-stop-lines.md` (private, not in git).
- Still needed before the cut is named: IP's test on dev passed (with 038b); code-reuse's dev checks of library 2.2.0 passed (the owner's six steps are open) and the owner's go for it; the cut contains #4928 `38c840e049`; (the real inbound email PASSED on build 114, 17:30Z, provisioning) the owner's look at Invoice Review, Procedures and Financials. SpaarkeMaster hold lifted for a release built from `063d8d31ee` or later. No H2a run for ACME with #4920 before the owner's yes. #4799: a Matter form field points to a missing column (provisioning looks at it).
- **IP's branch #4888 is on master**, so it is in the cut: name the cut only after a dev build with #4888 has run and its dev checks passed, in the order of its `notes/release-order.md` (provisioning).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 124 `cfea77076ea200f59c174c96c9a9cccbb3e0aefe`, since 2026-12-31 12:16Z, 247 settings (`SystemAlerts__Enabled` true, dev only) | 123 alone, stop-first, snapshot `C:/wtbffe-cfea77076e/deploy/rollback/wwwroot-20261231T113125Z` (deploy log) |
| Four wizard pages (create matter, project, work assignment; summarize files) | `4b9813e656`, 2026-12-28 11:40:42Z | Restore points `-20261210T04320xZ.html` |
| External portal | `external-spa-dev-c6fecc13f0`, 2026-12-30 05:47:16Z | Tag `external-spa-dev-cc4de21355` |
| Console | file hash `4d27aac7bf49`, source `b9906fcb8a`, 2026-12-31 06:14:13Z | file hash `ecece69571ee`, together with server 120 |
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

## Open for the owner (survey of the sessions, 2026-12-31 11:48Z; next check compares with it)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` section 6. Security details stay in the session that asked: this file is public.

**Asked and waiting, newest first**

1a. data-onboarding `local_88c89de6-2882-460f-aa55-f624cc20a6fd`: the "Don't Monitor" columns on dev. The owner said yes in uac-r2's session (12:55Z); the session asks for the yes in its own chat too.
2. specialist-legal-agents `local_4b9e6f54-af11-4f41-854e-60f66968649b`: Reasoning answered yes. NEW: when a clause meets the acceptable fallback of the playbook, accept the whole clause or only the term that the fallback names (\"whole clause\" / \"only that term\", as it works now; a legal choice, no recommendation).
3. admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`: scripts answered yes. Next there: name the administrator group, give people the role.
4. rre-408b `local_864c1c8b-d082-4476-ab70-226d6b6a85c0`: OK the texts of the screen for closing a Task and four timeline labels (asked about 19:23Z; only the owner can judge them).
5b. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6` (the owner: "I will later", do not ask again; #5028 answered yes, being fixed there and in ontology): sign in as a test user in the browser pane, so that it can check one billing decision (#5045) and one test invoice submission (#5047); not urgent, holds nothing up. It makes no decisions with the owner's account.
5c. messaging `local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`: NEW: for build 120 one test e-mail to the dev mailbox; not urgent.
5a. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: NEW: widen the Due and Added columns in the portal's Events list, one settings record on dev and a small PR (recommend yes). The two earlier questions are answered (21:30Z).
6. provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`, for the ACME cut: the look at Invoice Review, Procedures and Financials on dev. Also there: is the matter suggested for the test e-mail the right one? Optional: the name of an ordinary ACME user for the save test. Later: the control plane deploy with #4945. NEW and first in line: a yes or no question on ACME's server, asked there (recommend yes; preparation only, nothing at ACME changes).
7. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: six sign-in steps in an incognito window (needed before library 2.2.0 goes anywhere else, ACME included), then the go for 2.2.0. The sign-in screen for the older pages: answered ("Add the screen"), being built.
8. mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108`: NEW: close and archive the project (all tasks done, #5051 fixed and seen live on 121; recommend yes). Optional before it: one test e-mail from the Copilot card to a test user (does it say "filed"?).
9. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
10. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707); a second paid measurement (#4774); the interpreter's Action row on dev. NEW, small: stop a leftover program on the PC (process 11076; the session knows what it is).
11. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: approve RQST-0035 (synthetic NDA, as someone of the owning team such as Test User 1; also lets ai-consolidation merge #5021; recommend yes, but NOT before 124 is live and intake says so: intake asked the owner to wait, 11:33Z). RQST-0036 needs no approval. Also a one-time sign-in as Test User 1. The reconciliation page look is done. RQST-0032 and RQST-0033 stay undecided.
12. quality triage `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes).
13. mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: NEW: close the project (merge its notes PR #5082, then the test fix #5102 when green, archive on GitHub; recommend yes, all its checks passed on 120). Earlier: add the ticked proposals to #4624 (recommend yes; answer it before closing).
14. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude. accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips.
15. Here: two small add-in checks (`.md` file; remove a file during upload). Optional: the two redirect URIs on the BFF's app registration. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop; nobody touches it.

**Put off by the owner (do not ask):** Regenerate ribbon metadata ("later"); ai-consolidation's two-person check (#4901, "Later", 17:20Z; must pass on dev before ACME's users get the version).

**Expected later:** ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: runs the approved test alert on ACME on 2026-12-31 after 12:05 PM Eastern; app and session must be open. uac-r2: data-onboarding's three batch columns. rules-engine: gitleaks (a yes there, install not seen).

**Working or waiting for tests:** rules-engine (405m), rre-414, IP (#5100), messaging (#5104 landed `9e434892ae`, test only, no look), ai-consolidation (#5099, #5103; showed "needs input" while running at 11:48Z, no question in its text). Waiting for 124: IP, rules-engine, intake, data-onboarding, uac-r2.

**Messages sent this check (11:49Z):** none; nobody stands still without a reason.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
