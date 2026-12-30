# Current state — release-coordinator

> **Last Updated**: 2026-12-30 17:35Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | Build 115 is live on dev and its watch PASSED (18:17Z). Invoice form done (18:20Z). **Running: `alerts_on.sh` (18:31Z, background) sets `SystemAlerts__Enabled` on dev and checks it until 18:51Z.** Then choose build 116 |
| **Gates of 115 (all passed)** | Full tests run 52791029111, no "Failed!"; CI green; AGREE uac-r2, rules-engine, IP; 246 setting names same, no must-be-off name; rights, renewals, families 0; queues 0 active (17:32Z) |
| **After LIVE** | 1. Log it in `notes/deploy-log.md`. 2. LIVE notices: ai-consolidation (at once: history list, plus uac-r2's three looks: upload and refusal, history, Compose undo; it sends results to me and uac-r2), messaging (#4997: open an ordinary archived e-mail in the preview, formatting still there), uac-r2 (live time and SHA; say the Console bundle was built at `6d2c0372f2`), IP, rules-engine, intake. 3. Watch 30 min: `gate-bff-dev.ps1 -Start -End`, `extra109.sh`, count "OpenAI call retried"; log. 4. Tell IP and uac-r2 the end |
| **Way back from 115** | uac-r2's agreement first; server 114 `cd08965c20` (snapshot `C:/wtbffe-0a3b89d1bf/deploy/rollback/wwwroot-20261230T162753Z`) and its Console `18556e093d33` (restore point of 14:07:56Z) together; Compose text saved as documents first. Ask uac-r2 before if a match confirmation or a renewal row exists. Below 114: 113 `2e60f20634` with Console `79d4084b32` (`9614c3e0eeeb`); 112 server alone after that. 111 only until IP's first right (section below) |
| **Order on dev** | 115, then IP's 038b (IP owner team and role: uac-r2 and provisioning review, dry run, the owner's go; IP tells me before `-Apply`), then IP's test (nothing stored so far, first try refused 409 `record_owner_ip_owner_team_unresolved`), then uac-r2's two IP locks (IpRightBaseDates, IpRightTypeAndParent; it reports the owner's yes; about an hour, NO deploy in that window; once set, `-Revert` before any build without #4888) |
| **Build 116 (preparing)** | Commit `e81be54b7c3fcda87c69d4133defa3c693c4bff1`: server, Console (bundle of run 52796498975 at `a1854a0937`, hash `9b2eb65ef488`, in scratch `ai116`; no client change after it) and the page `sprk_recorddecisions` (build it from the worktree, save live bytes first). Contains #5001 (tell ai-consolidation and intake: one synthetic NDA), #4999 (intake checks the wizard), #4995, #5000 (specialist-legal-agents), #5008 (spa-r4 wants the build number), #5003 (IP). Full tests run 52812690658. AGREED: IP (its test runs on 116; no right before I report the end of the watch; back to 115 is free while no right exists, later count open FAMILY change requests first). AGREED: rules-engine (tests and CI green, no "Failed!"; 115 leaves a stored FAMILY change request unread, nothing breaks). AGREED: uac-r2 (tests and CI green; no-verdict is no pass). **uac-r2's terms:** no restart before the first successful `system-alert-sweep` after the alerts switch, send it that time; restart when no intake run is in progress, or check afterwards that none is stuck; way back = server 115 `0a3b89d1bf` with Console file hash `1ae3030f93c1` (source commit `6d2c0372f2`) and the saved page, ask uac-r2 first, count open FAMILY change requests (0 = fine); #5000's three dev writes are not part of it. **Looks after LIVE:** (a) intake: one request by the Console door runs to its end with status; (b) spa-r4: archived Bcc test e-mail downloaded from the portal has no Bcc line, To and Cc there, versions show no size (may come later); (c) intake: the wizard title shows the record number in the Console and on the page. Worktree `C:/wtbffe-e81be54b7c`, `build116.ps1` in the background. Before IP's 038b (still being built, IP says don't wait) |
| **Queue for 117** | ebilling #5006 `1b4126bb536166a8d8753296f919a65ed159ba4f` (server and the Invoice Review page, either order; no setting, no schema; #4300 job lock comes later with a note on old and new builds side by side), ai-consolidation's fix for #470, ebilling #5017 (Console, then its script on dev). specialist-legal-agents asks me before its ten contract reviews: no restart during them |
| **Setting change (admin monitoring), dev** | `SystemAlerts__Enabled` = `true`, dev only: owner's "Yes, dev only" 18:01Z, read by me in its session. After the watch, the form change AND ai-consolidation's checks on 115; not before 18:30Z. rules-engine and uac-r2: no objection. uac-r2's terms: `-o none`, value not printed; not while 038b or IP's test runs; tell IP the moment; after 15 to 20 minutes one successful `system-alert-sweep` run (first run can open rows for old queue content; a queue it can't read = tell admin monitoring, no way back needed); rows stay out of git, only counts and codes; send uac-r2 the time. rules-engine wants code, time and Action id of a stopped-rules-run row. AdministratorTeamId and AzureResourceGroupId stay unset. Then: 247 names, healthz, tell admin monitoring time, build, health; log; update the must-be-off list in `conditions.md` (dev only). Way back: set it to `false`, one restart, no question needed |
| **Coming from ebilling** | #3859 = #5017, may merge (package part split off; tell ebilling when the ACME commit is named, see `conditions.md`) (two columns to Date Only on dev: code live FIRST; cannot be undone; ebilling reports the owner's yes for dev: check it in its transcript before running) |
| **Expect** | IP before its first right (log it, tell uac-r2 and rules-engine: closes 111); IP before 038b `-Apply`; uac-r2 before and after the locks; messaging about the 401 on the incoming webhook (known: #1561) |
| **Not to do** | Nothing at ACME, no cut commit yet. No control plane deploy before 038b is on master. No build with #4841 to an environment without its nine columns. No antivirus change |
| **Background** | Two-hourly session check `8f2ae8da` (`17 */2 * * *`; survived the PC restart; it is session-only, so look at CronList after a restart). The PC is loaded: a BFF package takes 30 to 60 minutes. Scripts in `C:/Users/ralph/AppData/Local/Temp/claude/s/842711544126/scratchpad`, copies in `C:/code_files/spaarke-restore-points/coordinator-scripts`: `buildNNN.ps1`, `goNNN.ps1` (115 is the model), `saveweb.py save|show`, `extra109.sh`, `q.py`, `hum3.py` (survey; since-time inside) |
| **Uncommitted** | None |

## Way back to 111 (only until IP's first right)

Snapshot `C:/wtbffe-5c23b8f816/deploy/rollback/wwwroot-20261230T043056Z`, together with the Console `58a80c01f2` (`6d01420a3c3d`), IP's three pages, EventDetailSidePane and SmartTodo from the restore points; `bff_auth.js` only for a sign-in fault. First: uac-r2's agreement (dev down: at once, tell it after), rules-engine's and IP's counts still 0, queues empty, Compose text saved and Console tabs closed, IP locks reverted if set. Nobody deletes test chats on 111. Going up again is a new question to uac-r2.

## Other queue

- The status tool for a person without Read (intake asks uac-r2 which test user; the owner signs in).
- Docketing: the look with real notices and suggestions before `Rules:DocketCandidates:Enabled` anywhere (deploy log).
- One Outlook save with an attachment (a save was seen 17:27Z on 114; content not read).
- Keep `C:/wtbffe-a8c6a2a492` (111, snapshot of 110) and `C:/wtbffe-314d0cb403` (snapshot of 109). `C:/wtbffe-edbca08cb3` (snapshot of 108) can go now with the safe script.

## IP buttons on dev

Imported 00:38Z, stored definitions right; NOT live in the app. The server's app feed is one import behind (read ~10:05Z). Only the owner can fix it now: Regenerate ribbon metadata (Command checker, a real browser, about 15 minutes, then clear the browser cache); it also brings #4570. The owner answered "later" on 2026-12-24: told again 2026-12-28 as information, do not press. Otherwise it may catch up by itself. IP told. No re-import.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- **Agreed with provisioning 14:20Z:** one cut commit with its own dev server build and checks . From naming it until provisioning's PUBLISH RUN HAS STARTED (it packs master's tip; corrected ~16:00Z) I ask every session to hold merges that touch SpaarkeMaster, the pages or the API; provisioning lists what landed since, before the release PR merges and before the publish. The release PR rebuilds all pages and changed controls inside the hold: warn provisioning shortly before naming, and name it when few sessions have something to merge. If IP's PCT work is in the cut, its job type must exist at ACME too.
- Still needed before the cut is named: IP's checks on build 112 passed; code-reuse's dev checks of library 2.2.0 passed (the owner's six steps are open) and the owner's go for it; the cut contains #4928 `38c840e049`; (the real inbound email PASSED on build 114, 17:30Z, provisioning) the owner's look at Invoice Review, Procedures and Financials. SpaarkeMaster hold lifted for a release built from `063d8d31ee` or later. No H2a run for ACME with #4920 before the owner's yes. #4799: a Matter form field points to a missing column (provisioning looks at it).
- **IP's branch #4888 is on master**, so it is in the cut: name the cut only after a dev build with #4888 has run and its dev checks passed, in the order of its `notes/release-order.md` (provisioning).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 115 `0a3b89d1bf5031ef7aacad7a36a2a808ffb2e87b`, since 2026-12-30 17:43:15Z, 246 settings | 114 with its Console (deploy log) |
| Four wizard pages (create matter, project, work assignment; summarize files) | `4b9813e656`, 2026-12-28 11:40:42Z | Restore points `-20261210T04320xZ.html` |
| External portal | `external-spa-dev-c6fecc13f0`, 2026-12-30 05:47:16Z | Tag `external-spa-dev-cc4de21355` |
| Console | `6d2c0372f2`, 2026-12-30 17:45:59Z, `1ae3030f93c1` | `cd08965c20` (`18556e093d33`), together with server 114 |
| IP's three pages, `bff_auth.js`, EventDetailSidePane, SmartTodo | `5c23b8f816`, 2026-12-30 05:10Z to 05:15Z (hashes in the deploy log) | Restore points of 04:31Z, together with server 111 |
| Ten pages | `edbca08cb3`, 2026-12-29 02:54Z (hashes in the deploy log) | `C:/code_files/spaarke-restore-points/dev/webresources`, files of before 02:53Z |
| `sprk_procedurespage` | `421a7378f5`, 2026-12-25 16:12:22Z, sha `1a5f8b62…` | `sprk_procedurespage-20261224T141433Z.html` |
| `sprk_invoicereviewpage` | `421a7378f5`, 2026-12-25 16:12:34Z, sha `5df855e5…` | `sprk_invoicereviewpage-20261211T055711Z.html` |
| Control plane (API and Worker) | `2b99622153`, 2026-12-26 16:54Z | Only while no run has started with it (H7b version 19): swap the API slots back (staging holds `8e32dd6d35`), redeploy the Worker at `8e32dd6d35`. After a run, fix forward |
| `sprk_communicationconversationpage.html` | `e25dd1a715`, 2026-12-26 03:35:37Z, sha `f23f5785…` | `sprk_communicationconversationpage-20261224T185516Z.html` |
| `sprk_fieldmapping_push` | `e25dd1a715`, 2026-12-26 03:35:15Z | `sprk_fieldmapping_push-20261207T025301Z.js` |
| Office add-ins | `e25dd1a715`, 2026-12-26 02:51Z | The same workflow with `95ed14b0dc` |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest from `e25dd1a715` (2026-12-26): CommunicationActions 1.3.36, CommunicationConversationPanel 1.18.21, CommunicationMessageActions 1.0.15, SemanticSearchControl 1.1.103; CommunicationTimeline 1.0.17 from `aee6f64718`; FormWizardHost 1.0.2 from `4b9813e656` (2026-12-28 11:52Z) | Previous solution version; live files `pcf\*-build102-round` |

## Open for the owner (survey of the sessions, 2026-12-30 17:50Z; next check compares with it)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` section 6. Security details stay in the session that asked: this file is public.

**Asked and waiting, newest first**

1. word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: NEW: fix #4857, attachments stored but never finished (recommend yes). Its live check of the first fix passed (uac-r2 accepted). Older there: the signed-in, read-only count of stored attachment copies (yes); delete its leftover folder `C:\wt172d` (yes if it holds nothing unsaved). Do not nudge.
2. specialist-legal-agents `local_4b9e6f54-af11-4f41-854e-60f66968649b`: NEW: write two prompt rows and a new firm profile version to dev, then rerun ten test reviews (recommend yes; it asks me right before it starts, no restart during the round). "Helios" files: answered.
3. admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`: alerts on for dev: answered "Yes, dev only". Next there: name the administrator group, give people the role.
4. messaging `local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`: publish its second change as a public PR with neutral wording once its architecture tests pass (recommend yes, uac-r2 reviews before the merge).
5. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: read-only look on dev for messages stored with a filing reference (yes); narrower Event and Description columns in the portal (yes); one marked Bcc test e-mail to test users after the deploy of #5008 (inside the test data rule: point it there if it stops for this).
6. provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`, for the ACME cut: the look at Invoice Review, Procedures and Financials on dev. Also there: is the matter suggested for the test e-mail the right one? Optional: the name of an ordinary ACME user for the save test. Later: the control plane deploy with #4945.
7. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: six sign-in steps in an incognito window (needed before library 2.2.0 goes anywhere else, ACME included), then the go for 2.2.0. The sign-in screen for the older pages: answered ("Add the screen"), being built.
8. ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: a permission request is open in its window since 17:28Z; only the owner can answer it. Test alert on ACME: owner said yes there for 2026-12-31 after 12:05 PM Eastern; the owner writes to it then.
9. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
10. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707); a second paid measurement (#4774); the interpreter's Action row on dev.
11. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: a one-time sign-in as Test User 1; a sign-in with the own account in ITS browser pane for the reconciliation page. RQST-0032 and RQST-0033 stay undecided.
12. quality triage `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes).
13. mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: add the ticked proposals to #4624 (recommend yes).
14. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude. accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips.
15. Here: two small add-in checks (`.md` file; remove a file during upload). Optional: the two redirect URIs on the BFF's app registration. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop; nobody touches it.

**Put off by the owner (do not ask):** Regenerate ribbon metadata ("later"); ai-consolidation's two-person check (#4901, "Later", 17:20Z; must pass on dev before ACME's users get the version).

**Expected later:** IP `local_81160a7a-39e8-4363-82bb-3c1491cfb17d`: the go for its team and role (038b). uac-r2: data-onboarding's three batch columns. rules-engine: gitleaks (a yes there, install not seen).

**Answered since 15:47Z, sessions working:** intake (Copilot card with Submit), ebilling (change both date columns: code live on dev FIRST, then I convert the columns on its request; other environments each need the owner's go), mcp-r2 (wrap-up), mcp-r3 (limit on large requests), rre-408b (screen texts), ontology ("Fix it here"), data-onboarding (moving, #5007).

**Message sent this check:** spa-r4, 17:49Z: CI of #5008 is green. Look again: mcp-r3 (last words 17:27Z, checks running).

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
