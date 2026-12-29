# Current state — release-coordinator

> **Last Updated**: 2026-12-29 ~21:52Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | **intake runs an NDA test on dev: no restart until it says "ended" (item 31).** Nothing of mine running. The looks at Docketing and the forms are done and logged. Build 110 `314d0cb403` LIVE; Console `ae92ff8e48` LIVE; engine image and contract reviews LIVE |
| **Next action** | Build 111 (staged, tests green, all agree) waits ONLY for the OWNER's yes on the time and saved Compose drafts (asked several times, not answered). specialist-legal-agents: review tests ended 17:49Z, nothing planned, 111 may go. Right before: engine executions idle (ask intake), import batches 0. Then Console from `C:/wtbffe-a8c6a2a492` first, server directly after, read-back, 30-minute watch, LIVE notices. Build after 111 (carries IP's branch, conditions.md): #4895 intake status email `2a0efe2a6b`, then one test request with email updates; specialist-legal-agents' fix #4899 `46a393baa1` (server only; tell it when live, it runs no reviews until then), #4898 (messaging) if the owner says so |
| **Not to do** | Nothing at ACME. No ACME cut commit before #4482's fix is merged and checked on dev; no build with it to an environment without the nine columns (dev has them). No antivirus change |
| **Background** | Two-hourly session check (this session's CronList, `17 */2 * * *`). PC restarted 15:46Z, starts under 0.5 s; cause of the hang not proven: tell system-monitor if a program hangs at start |
| **Uncommitted** | None |

## Queue, in this order

1. After build 110: the status tool for a person without Read (intake asks uac-r2 which test user; the owner signs in). spa-r4's second walk passed.
2. **Docketing as a workspace**: LIVE 16:58Z, look done as far as dev allows. Open before `Rules:DocketCandidates:Enabled` anywhere: the look with real notices and suggestions (deploy log).
3. **Engine image and contract reviews**: both live on dev. Test result: four of six reviews completed, two failed in the server's step after the engine (fix coming); the switch stays on, no rollback.
4. **PCFs:** all eight live, looked at on three forms. Messages without a regarding record type (135 of the newest 300): with messaging since 17:58Z.
5. **Server build 111**: BUILT and staged in `C:/wtbffe-a8c6a2a492` (deploy with `-SkipBuild`), snapshot of 110 `deploy/rollback/wwwroot-20261229T172136Z`, Console bundle in its `src/solutions/SpaarkeAi/dist` (`6d01420a3c3d`, run 52546513489); full tests GREEN at 17:34Z (run 52570121929, 0 failed in every shard); settings on dev are 246 now; review tests ended 17:49Z; specialist-legal-agents tells me when they end); right before the restart no contract review or engine execution may run (ask it and intake). Then only the owner's word on time and drafts. ALL SEVEN AGREE at the exact SHA: rules-engine (with rre-408b), uac-r2, ai-consolidation, intake (nothing in flight; step back to 110 safe, not below; its status email fix `6ec4b157b2` is not waited for), mcp-r3, admin monitoring (after the deploy look for the sweep line with enabled=False and no new alert rows, send it time and result), messaging (after a step back do not resend held emails older than 14 days); uac-r2's conditions: full tests green first; owner told first with the drafts point; mail and upload queues empty where possible; ask ebilling and intake that no marked test runs; if the server step fails after the Console is out, repeat or fix forward. LIVE to uac-r2, ai-consolidation (access checks), messaging, rules-engine (log line "a pattern timed out"), mcp-r3, admin monitoring, intake. Not while intake's engine check or the contract review tests run. The owner is asked for the time. Cut it from a SHA BEFORE IP's branch merges (conditions.md, last section); planned: `a8c6a2a492` (contains everything below, none of IP's branch). Merged since 110: #4881 `9bc45a2114` (rre-408b), #4872 `28fdba1338` (system alerts part 2b, `SystemAlerts:Enabled` stays unset), #4885 `32948d8c62` (mcp-r3: wording of the update tool); #4880 and #4886 `ba511eff6d` only the onboarding job. Full unit tests on `58a80c01f2` were still running at 15:47Z. #4884 `58a80c01f2` (ai-consolidation, deploy requested 14:5xZ; conditions in `notes/conditions.md`, "Reopened chat sessions"). From #4884 on, a build waits for the Console, so for the owner's answer on item 25. A build without it can only be cut at `28fdba1338` or `32948d8c62`. #4887 `a8c6a2a492` (messaging: three email fixes, server only, no setting; tell it build number and commit when live). Coming, not in this cut unless it merges before IP's branch: #4841 (ebilling, after its publish test; no restart during that test), IP's branch (stop condition: count creating Actions first; timeline widget before the server or together with it). `Rules:Interpreter:*` stays unset. Tell intake before every restart while RQST-0031 is open.
6. **Office add-ins** when they have something new.
7. Keep `C:/wtbffe-314d0cb403` (110, snapshot of 109) and `C:/wtbffe-edbca08cb3` (snapshot of 108).
8. Open since 107: the next real inbound email with an attachment (intake, field-mapping #4715/#4721, an ACME condition); the owner is asked.

## IP buttons on dev

Imported 00:38Z, stored definitions right; NOT live in the app. The server's app feed is one import behind (read ~10:05Z). Only the owner can fix it now: Regenerate ribbon metadata (Command checker, a real browser, about 15 minutes, then clear the browser cache); it also brings #4570. The owner answered "later" on 2026-12-24: told again 2026-12-28 as information, do not press. Otherwise it may catch up by itself. IP told. No re-import.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- **Agreed with provisioning 14:20Z:** one cut commit with its own dev server build and checks (107 is not it once #4688 is in). From naming it until provisioning's PUBLISH RUN HAS STARTED (it packs master's tip; corrected ~16:00Z) I ask every session to hold merges that touch SpaarkeMaster, the pages or the API; provisioning lists what landed since, before the release PR merges and before the publish. The release PR rebuilds all pages and changed controls inside the hold: warn provisioning shortly before naming, and name it when few sessions have something to merge. When #4688 is merged: compare it with `050a697d09` (package, scheduler) and tell provisioning. If IP's PCT work is in the cut, its job type must exist at ACME too.
- Before the cut: the candidate columns: on dev and verified (uac-r2, 17:28Z), the hold is lifted for a release built from the source at `063d8d31ee` or later, provisioning told; data-onboarding's part three; #4482: the owner answered "Fix it first" (provisioning, 2026-12-28): ebilling-r1 builds it, a dev request will come, probably with columns; the owner's answer on #4636 need not wait. Done: #4790, #4796, #4795, #4797, #4800, ebilling's #4798. Also done: #4801 and mcp-r3's live retest of the wizards (the Copilot create form after 107). #4688 (System alerts): may be in (provisioning 14:20Z, no new window step), the cut need not wait for it. #4799: a Matter form field points to a missing column (provisioning looks at it).
- **IP's branch is PR #4888** (open 2026-12-29). If it merges before the cut is named, it is in the cut: then name the cut only after a dev build with #4888 has run and its dev checks passed, in the order of its `notes/release-order.md` (provisioning). Tell provisioning if a cut before #4888 is planned.
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 110 `314d0cb4033b2c3bdbbc6a0a051af965693a23b7`, since 2026-12-29 12:13Z, 245 settings | Build 109, `C:/wtbffe-314d0cb403/deploy/rollback/wwwroot-20261229T115534Z`; conditions in the deploy log |
| Four wizard pages (create matter, project, work assignment; summarize files) | `4b9813e656`, 2026-12-28 11:40:42Z | Restore points `-20261210T04320xZ.html` |
| External portal | `external-spa-dev-bd39b306fe`, 2026-12-28 10:37:05Z | Tag `external-spa-dev-rollback-604e525e59` |
| Console | `ae92ff8e48`, 2026-12-29 16:58Z, `05da6126723a` | `sprk_spaarkeai-20261229T025329Z.html` and delete the row "Docketing" |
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

## Open for the owner (survey of the sessions, 2026-12-29 21:50Z)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6. Security details stay in the session that asked: this file is public.

1. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: RQST-0031 DONE (approved 16:48Z; its status email failed, intake builds the fix). Still a one-time sign-in as Test User 1 with the command in its last message (12:2xZ). Also: a sign-in with the own account in ITS browser pane, for the look at the reconciliation page. Submitting a document from Copilot: (A) a small card where the person presses Submit (its and my recommendation), or (B) only the status question for now.
2. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6`: **sign in as Test User 1 in its browser pane** for the publish test; #4841 is green and agreed, its merge, the next build with it and the ACME release wait for it.
3. mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: answered "Yes accept it" (13:39Z, the 30-second create); #4885 merged; nothing open for the owner there.
4. data-onboarding `local_88c89de6-2882-460f-aa55-f624cc20a6fd`: nothing open; #4896 merged; #4910 green on GitHub, waits for its own full test run and then uac-r2.
5. provisioning: answered "One update" (03:23Z). Here: the name of an ordinary ACME user for the save test.
6. uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: description text on the event table DONE. "Yes, all three" (17:20Z): event columns and job type done, #4482's columns approved. Later: data-onboarding's three batch columns.
7. ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: NEW (17:51Z): who gets the ACME alert e-mails (recommend a shared mailbox that two people read), and the go to write the alert code and open its PR (recommend yes; creates nothing in Azure; provisioning must agree). Production window test: when convenient.
8. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: #4897 MERGED (`bca7946f89`). Its Console and `bff_auth.js` go out after build 111: conditions.md, last section. #4908 MERGED (`f636406ab5`): publish from it or later after 111, with SmartTodo or DailyBriefing; ACME waits for its dev checks and the owner.
9. `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes). (CommunicationTimelineRegarding: deleted from dev 16:43Z on the owner's yes, see the deploy log.)
10. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude.
11. mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108`: signed in 17:11Z, checks done. NEW: fix Copilot's wrong text about playbook run results (#4894, one sentence and its test; recommend yes; goes with a later server build).
12. Here: two small add-in checks (`.md` file; remove a file during upload); Regenerate ribbon metadata ("later", do not ask). Optional: the two redirect URIs on the BFF's app registration.
13. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
15. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; options in `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707). Also: a second paid measurement (#4774), and updating the interpreter's Action row on dev.
14. rre-408b `local_864c1c8b-d082-4476-ab70-226d6b6a85c0`: ANSWERED "Yes, require it" (17:50Z). Its 408b-2 and 006: do not raise again.
16. rules-engine `local_4d54f7e0-1205-4439-b10a-98168ef2752f`: gitleaks (00:24Z a yes there, install not seen). Answered 00:24Z to 00:36Z: messaging (#4678, being built), intake (the person who accepted replies), ai-consolidation (goes on).
18. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6` #4482: answered, "Fix it first". ai-consolidation: "Open both" (13:48Z), working (#4815, #4816). word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: a signed-in, read-only count on dev of stored attachment copies more open than their source (recommend yes). Also there: may it delete its leftover folder `C:\wt172d` (recommend yes if it holds nothing unsaved).
19. spa-r4: Events column widths (recommend: only the portal's configuration) and D-60's shared grid change (after its browser check). accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips. (field-mapping's guide change: done.)
20. system alerts #4688: merged (`7d5e4db55a`; compared, provisioning told). mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: AI marks being fixed; add the ticked proposals to #4624 (recommend yes). messaging's test post #4678: done and passed (17:25Z).
21. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: #4817 answered "Build it" (04:44Z), being built. Here: One ordinary email with an attachment to the dev mailbox.
28. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: walk passed. NEW: (a) message threads #4236: match the internal panel or keep today's grouping (recommend: keep for now, a server change and uac-r2's agreement would be needed); (b) reuse the profile answer between record windows (recommend yes).
29. system-monitor `local_c77256be-5437-4c17-a693-ba947ce9cd45`: a session that cuts the memory use of the architecture tests ("Start it"), and telling admin monitoring about its test alert #4046 ("Tell them"); both waiting there (recommend yes to both).
The rest of task 511 waits for RQST-0031 too.

24. admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`: #4889 MERGED (`2bb283572d`), for the build after 111: SystemAlerts settings stay unset, I run none of the commands; send it the build number and result. Its question about starting 023c answered 21:51Z with CLAUDE.md §6; its script on an environment stays with the owner.
25. rre-601 `local_7d2852eb-5f91-41c6-84e3-bcedd43448c8`: NEW, small: hide the filters in Suggested Actions while it is switched off (recommend yes).
26. IP `local_81160a7a-39e8-4363-82bb-3c1491cfb17d`: #4888 MERGED 18:16Z (`973580ff5c`). Every build after 111 carries it unless cut at `58bd8d462b`: conditions.md, last section.
27. ai-consolidation `local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f`: #4890 merged. Answered 19:49Z with CLAUDE.md §6: #4901 and #4903 may merge without asking. #4884 waits for build 111.
30. messaging `local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`: NEW: fix the empty Related Record box on sent messages, #4898 (recommend yes; uac-r2 reviews).
31. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: two NDA action rows on dev RESTORED 22:15Z on the owner's yes. **Its synthetic NDA runs since ~22:20Z: NO restart or deploy on dev until intake says "ended".**
32. specialist-legal-agents `local_4b9e6f54-af11-4f41-854e-60f66968649b`: four contract action rows on dev RESTORED 22:09Z (owner "Yes, restore them" 22:06Z, my read 22:14Z). It reruns ten contract reviews once a build with `46a393baa1` is live and its watch is clean: tell it then. Open: treat three "Helios" files on master as false positives of its scan (its question; not checked by me).
23. word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: fix both older save defects (#4858, #4868), only the first, or neither (recommend both, #4858 first, design to uac-r2 before code). It waits for the owner's answer; do not nudge again.
22. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop is the owner's decision; nobody touches it.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
