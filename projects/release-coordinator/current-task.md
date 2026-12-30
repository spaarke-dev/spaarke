# Current state — release-coordinator

> **Last Updated**: 2026-12-30 ~04:27Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | **Build 112 is LIVE on dev** since 05:09:20Z 2026-12-30 (server `5c23b8f816`, Console `79d4084b32`, six more files). Watch PASSED 05:41Z |
| **Next action** | Chat delete PASSED 06:17Z. From 06:30Z: IP's checks (its message before the first right closes the way back to 111), intake's NDA, specialist-legal-agents' ten reviews (two at a time). Collect the results; read dev's memory again (about 3 GB held after mcp-r3's test) |
| **Expect** | For the next dev build (113, not started): on master #4939 (ebilling), #4949 `557da21adf` (data-onboarding), #4944 `d006c5039d` (word-add-in, #4916: tell it the build number, and every save that ends Failed with OFFICE_012 "The document is saved, but"); expected: mcp-r2's wording #4959, messaging's #4952 |
| **Not to do** | Nothing at ACME, no cut commit yet. No build with #4841 to an environment without its nine columns (dev has them). No antivirus change. No Console or IP page from `973580ff5c` or later before its server |
| **Background** | Two-hourly session check (this session's CronList, `17 */2 * * *`). The PC is loaded, `az` is slow: run Azure commands in parallel with timeouts. Tell system-monitor if a program hangs at start |
| **Uncommitted** | None |

## Build 112, one window: server `5c23b8f816a6f68bf5a329bcf06571a756d86d80`

Scratch folder: `C:/Users/ralph/AppData/Local/Temp/claude/s/842711544126/scratchpad` (`build112.ps1`, `pages112.ps1`, `chain112.sh`, `go111.ps1` as the model for the deploy script, `saveweb.py save|show`, `extra109.sh`). Shell output of the two background jobs: server build, then the pages (they start by themselves after "BUILD OK").

**Done:** full unit tests SUCCESS on the commit; both schema verifies, job type 10 and 50 of 50 filing types PASS (04:09Z); 246 settings, no must-be-off name present; #4924 with #4932 in; admin monitoring's two scripts ran before (#4929).

**AGREE on this SHA (dev only), conditions still to be met right before the deploy:**
- rules-engine: CI of this SHA finished with a real pass; `Deploy-RulesEventSchema.ps1 -Verify` parts 1 and 2 PASS (part 3 not applied is right), read now by uac-r2; held renewal items of planner 2 and 3 = 0, read now by IP. No fresh answer for either: hold the build. Count above 0: to rules-engine first.
- uac-r2: IP's count for row 119 = 0 right before, number to it too; switches off by name; no lock, role or schema step in the window. The writer identity and profiles: fine for 112 (04:28Z).
- IP: all counts 0 at 04:22Z, held items included; it repeats them on my message a few minutes before the Console; nobody creates or changes a right between Console and server.
- Open question to uac-r2: does the Console go back to `58a80c01f2` together with the server in a step back to 111 (IP and rules-engine: yes; uac-r2 wrote: Console stays). ebilling: a step back is possible (read from the code); if 111 then stays long, tell it which versions were re-dated.

**State 04:52Z:** server package built; snapshot of 111 in `C:/wtbffe-5c23b8f816/deploy/rollback/wwwroot-20261230T043056Z`; live pages saved (Console `6d01420a3c3d`). All agreements in, also uac-r2's seal check PASS. BEFORE notices sent for about 05:10Z. Missing: the page builds (`pages112.ps1`), IP's last count (ask a few minutes before; also job type 9/10 rows and `sprk_rulesimulation` rows, to uac-r2 and rules-engine too), settings by name once more. Then `go112.ps1` in the scratch folder does Console, server, read-back, pages.

**Console:** from `79d4084b32382e2d01b1a00619bbd0ace01fe354` (#4941), bundle of run 52679575212, hash `9614c3e0eeeb`; its sources differ from `5c23b8f816` by one test. rules-engine confirmed the pair.

**After the pages (rules-engine asks):** open one ordinary event in the side pane, change a harmless field on an own test record, save.

**Step back takes back:** server 111, Console `58a80c01f2`, IP's three pages, EventDetailSidePane, SmartTodo; `bff_auth.js` only for a sign-in fault. There is only one `bff_auth.js` on dev.

**Order:** BEFORE notices (people save Compose drafts as documents, nobody in the Console), idle checks (engine, intake, import batches, queues), snapshot of 111, save every live page, Console, server, read-back, then `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_ipadministration` (dry run must show the page only), both `bff_auth.js`, SmartTodo, EventDetailSidePane (did not change since `482ccab81a`: compare first). If the server does not come up: the Console goes back too. Not between 06:00Z and 07:00Z if mcp-r3's memory test runs.

**Way back:** only 111, under rules-engine's, IP's and uac-r2's conditions (queues empty first; Compose text saved as documents; nobody deletes test chats on 111; with IP locks set, both `-Revert` first; going up again is a new question to uac-r2).

**Watch (uac-r2):** restarts, the upload job (e-mails with attachments), errors of the messaging send route.

**LIVE notice with SHA and time to:** uac-r2, rules-engine, IP, ai-consolidation (then deletes one marked test chat; say that nobody is busy), code-reuse (SHA, time, pages), ebilling (publish, re-date, retire), intake (#4895, #4923: one last NDA, the owner approves), specialist-legal-agents (#4899, after a clean watch), admin monitoring (#4889, #4929), messaging (#4927), mcp-r2 (#4917), word-add-in (#4924, #4932), mcp-r3, spa-r4.

## Other queue

- The status tool for a person without Read (intake asks uac-r2 which test user; the owner signs in).
- Docketing: the look with real notices and suggestions before `Rules:DocketCandidates:Enabled` anywhere (deploy log).
- The next real inbound email with an attachment (intake, field-mapping #4715/#4721, an ACME condition); the owner is asked. One Outlook save with an attachment.
- Keep `C:/wtbffe-a8c6a2a492` (111, snapshot of 110) and `C:/wtbffe-314d0cb403` (snapshot of 109). `C:/wtbffe-edbca08cb3` (snapshot of 108) can go with the safe script once 112 is live.
- No merge of this branch to master and no PR from it until build 112 is live on dev.

## IP buttons on dev

Imported 00:38Z, stored definitions right; NOT live in the app. The server's app feed is one import behind (read ~10:05Z). Only the owner can fix it now: Regenerate ribbon metadata (Command checker, a real browser, about 15 minutes, then clear the browser cache); it also brings #4570. The owner answered "later" on 2026-12-24: told again 2026-12-28 as information, do not press. Otherwise it may catch up by itself. IP told. No re-import.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- **Agreed with provisioning 14:20Z:** one cut commit with its own dev server build and checks . From naming it until provisioning's PUBLISH RUN HAS STARTED (it packs master's tip; corrected ~16:00Z) I ask every session to hold merges that touch SpaarkeMaster, the pages or the API; provisioning lists what landed since, before the release PR merges and before the publish. The release PR rebuilds all pages and changed controls inside the hold: warn provisioning shortly before naming, and name it when few sessions have something to merge. If IP's PCT work is in the cut, its job type must exist at ACME too.
- Still needed before the cut is named: #4841 (ebilling, #4482 "Fix it first") merged and checked on dev; the next server build with IP tested on dev; ai-consolidation's fix that uac-r2 requires (conditions.md, last sections; provisioning sends the SHA); code-reuse's dev checks of library 2.2.0 passed; a real inbound email on dev; the owner's look at Invoice Review, Procedures and Financials. SpaarkeMaster hold lifted for a release built from `063d8d31ee` or later. No H2a run for ACME with #4920 before the owner's yes. #4799: a Matter form field points to a missing column (provisioning looks at it).
- **IP's branch #4888 is on master**, so it is in the cut: name the cut only after a dev build with #4888 has run and its dev checks passed, in the order of its `notes/release-order.md` (provisioning).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 111 `a8c6a2a4927c437d3b1103babf5d5d74808765b4`, since 2026-12-29 22:54Z, 246 settings | 110 only under the conditions in the deploy log; fix forward first |
| Four wizard pages (create matter, project, work assignment; summarize files) | `4b9813e656`, 2026-12-28 11:40:42Z | Restore points `-20261210T04320xZ.html` |
| External portal | `external-spa-dev-c6fecc13f0`, 2026-12-30 05:47:16Z | Tag `external-spa-dev-cc4de21355` |
| Console | `58a80c01f2`, 2026-12-29 22:52Z, `6d01420a3c3d` | Not put back (#4884) |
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

## Open for the owner (survey of the sessions, 2026-12-30 05:59Z; next check compares with it)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6. Security details stay in the session that asked: this file is public.

1. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: a one-time sign-in as Test User 1 with the command in its last message (12:2xZ). Also: a sign-in with the own account in ITS browser pane, for the look at the reconciliation page. Submitting a document from Copilot: (A) a small card where the person presses Submit (its and my recommendation), or (B) only the status question for now.
2. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6`: publish test passed 03:41Z, #4841 merged (`5c23b8f816`); nothing open.
5. provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`, for the ACME cut: one ordinary e-mail with an attachment to the dev shared mailbox; the look at Invoice Review, Procedures and Financials on dev. Also here, optional: the name of an ordinary ACME user for the save test. Later: the control plane deploy with #4945.
6. uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: later, data-onboarding's three batch columns.
7. ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: NEW: add the ten alert resources to ACME now (its recommendation: yes, about 25 dollars a month; ACME changes only on the owner's own go there). Also: customers in their own Azure tenant sending alerts to Spaarke (recommend: not for now). Production window test: when convenient.
9. `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes). (CommunicationTimelineRegarding: deleted from dev 16:43Z on the owner's yes, see the deploy log.)
10. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude.
11. mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108`: Copilot check on 112 failed on wording, #4894 reopened, new PR follows; wrap-up after it. Nothing to decide.
12. Here: two small add-in checks (`.md` file; remove a file during upload); Regenerate ribbon metadata ("later", do not ask). Optional: the two redirect URIs on the BFF's app registration.
13. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
15. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; options in `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707). Also: a second paid measurement (#4774), and updating the interpreter's Action row on dev.
16. rules-engine `local_4d54f7e0-1205-4439-b10a-98168ef2752f`: gitleaks (00:24Z a yes there, install not seen).
18. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6` #4482: answered, "Fix it first". ai-consolidation: "Open both" (13:48Z), working (#4815, #4816). word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: a signed-in, read-only count on dev of stored attachment copies more open than their source (recommend yes). Also there: may it delete its leftover folder `C:\wt172d` (recommend yes if it holds nothing unsaved).
19. spa-r4: Events column widths (recommend: only the portal's configuration) and D-60's shared grid change (after its browser check). accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips. (field-mapping's guide change: done.)
20. mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: NEW: a limit on large Copilot creates at the same time (#4242; four at once took the server to about 3 GB). Also: add the ticked proposals to #4624 (recommend yes).
21. spa-r4 #4817: built and live. Nothing open.
28. spa-r4: bell every 5 minutes (#4938) and message threads (#4947) answered, both live on the dev portal; its check of #4947 is running.
29. system-monitor `local_c77256be-5437-4c17-a693-ba947ce9cd45`: PC restart: the hang has eased, it now suggests waiting; nothing to decide. My two-hourly check is session-only: after a restart look at CronList.

25. admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`: look at the empty "Held e-mails" view on dev. Its merge question (#4940) is covered by root CLAUDE.md section 6, and it is merged (`e33aa4b318`). messaging `local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`: auto-merge for #4952 asked again after the rule was named (recommend yes; no second message from me), and its test Message on dev. rre-601: done, can be archived.
30. ai-consolidation `local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f`: NEW: two checks that need the owner: a second person in the same browser profile (#4901), a source withdrawn and given back. One sitting. uac-r2: the first must pass on dev before ACME's users get the version, not before naming it; the second is no condition.
33. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: NEW: six sign-in steps in an incognito window (about 5 minutes; needed before library 2.2.0 goes anywhere else, ACME included). Then: the sign-in screen for 18 older pages, and the go for 2.2.0.
31. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: RQST-0032 and RQST-0033 stay at Awaiting approval as test records: nobody decides them.
32. specialist-legal-agents `local_4b9e6f54-af11-4f41-854e-60f66968649b`: treat three "Helios" files on master as false positives of its scan (its question; not checked by me).
23. word-add-in (#4944 merged): run the live check of its first fix on dev (two test users, one marked e-mail, one test record; recommend yes, it stays inside the test data rule). Do not nudge.
22. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop is the owner's decision; nobody touches it.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
