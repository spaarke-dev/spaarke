# Current state — release-coordinator

> **Last Updated**: 2026-12-30 17:35Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | **Build 115 goes to dev at 17:43Z 2026-12-30** (background script `go115.ps1`: server, read-back, Console). Commit `0a3b89d1bf5031ef7aacad7a36a2a808ffb2e87b`; Console bundle of run 52786454848 at `6d2c0372f2` (same client sources), hash `1ae3030f93c1`. If this file still says so after 17:50Z: read healthz, the live ProductVersion (`scripts/Test-BffDevDeployReadback.ps1` in `C:/wtbffe-0a3b89d1bf`) and the live Console hash (`saveweb.py show sprk_spaarkeai`) before anything else; never run the script twice blindly |
| **Gates of 115 (all passed)** | Full tests run 52791029111, no "Failed!"; CI green; AGREE uac-r2, rules-engine, IP; 246 setting names same, no must-be-off name; rights, renewals, families 0; queues 0 active (17:32Z) |
| **After LIVE** | 1. Log it in `notes/deploy-log.md`. 2. LIVE notices: ai-consolidation (at once: history list, plus uac-r2's three looks: upload and refusal, history, Compose undo; it sends results to me and uac-r2), messaging (#4997: open an ordinary archived e-mail in the preview, formatting still there), uac-r2 (live time and SHA; say the Console bundle was built at `6d2c0372f2`), IP, rules-engine, intake. 3. Watch 30 min: `gate-bff-dev.ps1 -Start -End`, `extra109.sh`, count "OpenAI call retried"; log. 4. Tell IP and uac-r2 the end |
| **Way back from 115** | uac-r2's agreement first; server 114 `cd08965c20` (snapshot `C:/wtbffe-0a3b89d1bf/deploy/rollback/wwwroot-20261230T162753Z`) and its Console `18556e093d33` (restore point of 14:07:56Z) together; Compose text saved as documents first. Ask uac-r2 before if a match confirmation or a renewal row exists. Below 114: 113 `2e60f20634` with Console `79d4084b32` (`9614c3e0eeeb`); 112 server alone after that. 111 only until IP's first right (section below) |
| **Order on dev** | 115, then IP's 038b (IP owner team and role: uac-r2 and provisioning review, dry run, the owner's go; IP tells me before `-Apply`), then IP's test (nothing stored so far, first try refused 409 `record_owner_ip_owner_team_unresolved`), then uac-r2's two IP locks (IpRightBaseDates, IpRightTypeAndParent; it reports the owner's yes; about an hour, NO deploy in that window; once set, `-Revert` before any build without #4888) |
| **Queue for 116** | `a1854a0937b77265bdb71cf4a70b9ec5e246a2e5` contains both: ai-consolidation #5001 `80822ef4d2` (063c, intake runs through the shared runner core, server; tell it and intake LIVE and SHA, intake then runs one synthetic NDA) and intake #4999 (record number in the Decision wizard: Console, `sprk_recorddecisions` page AND the server, because the Copilot decisions widget is embedded). Also specialist-legal-agents #5000 `1375b14b1c` (Word playbook export, nothing calls it yet). Must fit around IP's test, the locks, and specialist-legal-agents' round of ten contract reviews (it asks me before it starts; no restart during it) |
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
| BFF | Build 114 `cd08965c20ef690e28a22b07ab30aaaf20402f0c`, since 2026-12-30 14:05:14Z, 246 settings | 113 with the Console of 112 (deploy log); below that the rules for 112 and 111 |
| Four wizard pages (create matter, project, work assignment; summarize files) | `4b9813e656`, 2026-12-28 11:40:42Z | Restore points `-20261210T04320xZ.html` |
| External portal | `external-spa-dev-c6fecc13f0`, 2026-12-30 05:47:16Z | Tag `external-spa-dev-cc4de21355` |
| Console | `cd08965c20`, 2026-12-30 14:07:56Z, `18556e093d33` | `79d4084b32` (`9614c3e0eeeb`), together with server 113 |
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

## Open for the owner (survey of the sessions, 2026-12-30 15:47Z; next check compares with it)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6. Security details stay in the session that asked: this file is public.

1. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: a one-time sign-in as Test User 1 with the command in its last message (12:2xZ). Also: a sign-in with the own account in ITS browser pane, for the look at the reconciliation page. Submitting a document from Copilot: (A) a small card where the person presses Submit (its and my recommendation), or (B) only the status question for now.
2. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6`: publish test passed 03:41Z, #4841 merged (`5c23b8f816`); nothing open.
5. provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`, for the ACME cut: the test e-mail is done; still open: the look at Invoice Review, Procedures and Financials on dev. Also here, optional: the name of an ordinary ACME user for the save test. Later: the control plane deploy with #4945.
6. uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: the two IP locks: answered, after IP's test (uac-r2, 2026-12-30). Later, data-onboarding's three batch columns.
34. IP `local_81160a7a-39e8-4363-82bb-3c1491cfb17d`: signed in; its test needs the IP owner team and role on dev first (task 038b): expect a question for the owner's go there.
7. ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: NEW: add the ten alert resources to ACME now (its recommendation: yes, about 25 dollars a month; ACME changes only on the owner's own go there). Also: customers in their own Azure tenant sending alerts to Spaarke (recommend: not for now). Production window test: when convenient.
9. `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes). (CommunicationTimelineRegarding: deleted from dev 16:43Z on the owner's yes, see the deploy log.)
10. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude.
11. mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108`: Copilot wording accepted (15:48Z). It will ask for the go on its project wrap-up (090).
12. Here: two small add-in checks (`.md` file; remove a file during upload); Regenerate ribbon metadata ("later", do not ask). Optional: the two redirect URIs on the BFF's app registration.
13. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
15. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; options in `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707). Also: a second paid measurement (#4774), and updating the interpreter's Action row on dev.
37. data-onboarding `local_88c89de6-2882-460f-aa55-f624cc20a6fd`: asked "Start task 042?"; I pointed it to root CLAUDE.md section 6 at 15:50Z (plan first, uac-r2 before code). If it stops again for this, it is the owner's.
35. rre-408b `local_864c1c8b-d082-4476-ab70-226d6b6a85c0`: NEW: approve the screen texts for leaving out Tasks (the owner reads them there; the screen is built after that).
16. rules-engine `local_4d54f7e0-1205-4439-b10a-98168ef2752f`: gitleaks (00:24Z a yes there, install not seen).
18. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6` #4482: answered, "Fix it first". ai-consolidation: "Open both" (13:48Z), working (#4815, #4816). word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: a signed-in, read-only count on dev of stored attachment copies more open than their source (recommend yes). Also there: may it delete its leftover folder `C:\wt172d` (recommend yes if it holds nothing unsaved).
19. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: leave the Bcc line out of e-mails downloaded in the portal (recommend yes). NEW: may it run one read-only look on dev for messages stored with a filing reference (recommend yes). Also: Events column widths (recommend: only the portal's configuration) and D-60's shared grid change (after its browser check). accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips. (field-mapping's guide change: done.)
20. mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: NEW: a limit on large Copilot creates at the same time (#4242; four at once took the server to about 3 GB). Also: add the ticked proposals to #4624 (recommend yes).
21. spa-r4 #4817: built and live. Nothing open.
28. spa-r4: bell every 5 minutes (#4938) and message threads (#4947) answered, both live on the dev portal; its check of #4947 is running.
29. system-monitor `local_c77256be-5437-4c17-a693-ba947ce9cd45`: PC restart: the hang has eased, it now suggests waiting; nothing to decide. My two-hourly check is session-only: after a restart look at CronList.

25. admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`: look at the empty "Held e-mails" view on dev. Its merge question (#4940) is covered by root CLAUDE.md section 6, and it is merged (`e33aa4b318`). messaging `local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`: both earlier questions answered "Yes, both" (13:16Z), working. NEW: one yes/no question on a second small PR, now five places (recommend yes; what it is about stays in its session). rre-601: done, can be archived.
30. ai-consolidation `local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f`: NEW: two checks that need the owner: a second person in the same browser profile (#4901), a source withdrawn and given back. One sitting. uac-r2: the first must pass on dev before ACME's users get the version, not before naming it; the second is no condition.
33. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: NEW: six sign-in steps in an incognito window (about 5 minutes; needed before library 2.2.0 goes anywhere else, ACME included). Then: the sign-in screen for 18 older pages, and the go for 2.2.0.
31. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: RQST-0034 approved by the owner (15:39Z); it now builds the RQST number into the Decision wizard on the owner's words. RQST-0032 and RQST-0033 stay at Awaiting approval as test records: nobody decides them.
32. specialist-legal-agents `local_4b9e6f54-af11-4f41-854e-60f66968649b`: NEW: show the AI each playbook's acceptable fallback too (it recommends yes: 22 of 49 wrong topics trace back to it; it asks again before writing to dev). Also: treat three "Helios" files on master as false positives of its scan (its question; not checked by me).
23. word-add-in (#4944 merged): run the live check of its first fix on dev (two test users, one marked e-mail, one test record; recommend yes, it stays inside the test data rule). Do not nudge.
22. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop is the owner's decision; nobody touches it.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
