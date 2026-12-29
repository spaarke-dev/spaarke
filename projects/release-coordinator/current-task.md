# Current state — release-coordinator

> **Last Updated**: 2026-12-29 ~01:55Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | Build 109 = `edbca08cb350c2261a9d7a1342e52104f6896fd5`: building in `C:/wtbffe-edbca08cb3` (script `build109.ps1` in scratch); agreement asked 01:53Z from uac-r2, intake, rules-engine, word-add-in, data-onboarding, ai-consolidation, ontology, mcp-r3, admin monitoring; ebilling informed (its START means wait). Live on dev: 108 and the pages of `f74ba49091` |
| **Next action** | When built and agreed: settings names (245, must-be-off absent), RQST-0031 at 100000003 or finished, no engine execution, snapshot of 108, BEFORE notices, deploy, read-back, LIVE, 30-minute watch (OFFICE_012 to word-add-in). Then pages from the same commit: Console, wizard pages (WizardShell), `sprk_communicationreconciliation`, LegalWorkspace |
| **Not to do** | Nothing at ACME. No ACME cut commit before #4482's fix is merged and checked on dev; no build with it to an environment without the nine columns (dev has them). No antivirus change |
| **Background** | Two-hourly session check (this session's CronList, `17 */2 * * *`). PC restarted 15:46Z, starts under 0.5 s; cause of the hang not proven: tell system-monitor if a program hangs at start |
| **Uncommitted** | None |

**Build 109 answers (02:00Z):** AGREE and back to 108 safe: word-add-in (while `FiledEmailContainerSince` is unset; every OFFICE_012 to it with job id and time, many at once are a reason to go back; #4859 into 110), data-onboarding (while the three batch columns and any batch are missing on dev), rules-engine with rre-414 and rre-408b (no `HighThresholds` name may exist on dev, or the app does not start), ai-consolidation (watch 503 on `sessions/by-analysis`, 404 on one's own running playbook; tell it LIVE, it does two browser checks), mcp-r3, admin monitoring (new job `system-alert-sweep` every 15 minutes, idle). uac-r2 AGREE (send start time and watch result; back to 108 with `CommunicationPostSend` empty first; watch: `system-alert-sweep` two successful runs with enabled=False; "were not saved" and Office dead letters, one message failing again and again is a fault; next [SECURE-CHILD-RECONCILE] and [CHILD-ACCESS-PERMISSION] failed=0 and no refile that moves files; intake runs not newly held; 403/404 on one's OWN run or session is a fault; after the Console: it opens, the email card shows no error). intake AGREE (back to 108 ONLY when no intake run is held at Return with "ad" or "wd" in `sprk_processingjob.sprk_stagestatus` and RQST-0031 is not between approval and Returned; tell it LIVE), ontology AGREE (tell it when the watch has passed; `system-alert-sweep` rows show that recording works; still check the nightly signal jobs tomorrow). ALL NINE AGREE. Snapshot of 108: `C:/wtbffe-edbca08cb3/deploy/rollback/wwwroot-20261229T015313Z`. mcp-r3's pages: Console, matter, project, summarize files needed; also cheap: work assignment, invoice, IP right (only with IP's agreement), report card, event, todo, document upload; later: FormWizardHost PCF.

## Queue, in this order

1. **Tomorrow, after the first night on 108:** check that the scheduled jobs still record their runs, tell ontology. uac-r2 has my finding on the refused access table read (looks or files, tells me).
2. **Look at the Docketing tab** (MINE, once the owner has signed in here; rre-601's pane is not signed in). Look only: never press "Dismiss notice", decide nothing; opening a record is fine. Findings to rules-engine and rre-601; the condition for `Rules:DocketCandidates` stays open until then.
   - Header button "Docketing" beside the three-dot menu; a number only when notices wait. Opens ONE tab on Notices (list, "You have no notices." or "Your notices could not be read."); pressing again goes to the same tab. Suggested Actions: the queue, or its own sentence if off or no right. Button number = the two views' numbers together.
   - Keyboard: Tab reaches the button, Enter opens; the two views are one Tab stop, Left/Right moves (note whether the arrow alone changes the view); then Refresh, then Open and Dismiss per notice in reading order; focus visible in light and dark; nothing in the hidden view reachable; Escape closes a record opened from a notice and focus returns to the tab.
   - mcp-r3 retests the AI marks; result into the deploy log.
3. **Engine image swap** (owner's yes here 2026-12-24, after the NDA test passed): only on intake's word that the test has ended and passed; command, digests and steps in `notes/conditions.md`; tell contracts-r2's successor specialist-legal-agents `local_4b9e6f54-af11-4f41-854e-60f66968649b` and intake.
4. **PCFs:** all eight live since 16:51Z; the look at a Document, Message and Matter form waits for the owner's sign-in in this session's browser pane (`recs.py` in scratch prints links).
5. **Server build 109**, not urgent (ebilling 20:50Z: do not hold a build for its publish test, but no restart while it tests, it writes START and DONE; tell it the build number; #4841 merges after the test, green CI and ontology's agreement at `a011fcf2d1`): rre-414's docket interpreter, complete at `c77a442bb3b34ebdd50b4d41f06670c9f8b1b5d0` (#4818, #4823, #4832, #4843, #4845; #4833, #4836 eval and CI only); `Rules:Interpreter:*` stays unset. #4839 (onboarding), #4840 (intake's card, `68ac6470a1`: server FIRST, then `sprk_communicationreconciliation`, `sprk_spaarkeai`, LegalWorkspace; no Console publish from the workflow before that server is live), #4844 (intake, `19b40e369b`, server only; changes the return step: ask intake at the exact commit, and just before the start RQST-0031 must still be at 100000003 or finished). #4847 (word-add-in, `ea08a26ec2`, server only; `Communication:FiledEmailContainerSince` stays UNSET; after it, Outlook save jobs whose stored file cannot be read end Failed OFFICE_012 / dead-lettered instead of Completed: not a regression, send them to word-add-in; wanted check: one Outlook save with attachment ends Completed). #4852 (onboarding, `0a8d645cbe`, safe on its own). Coming: rre-414's change (the timeline widget must be deployed BEFORE the server or together with it), ai-consolidation's deleted conversations (server and Console together, people save open Compose drafts first). #4853 (rre-408b task 511, `edebb686bd`: nothing to run; one text on the docket review card, so the Console goes along; the new intake step is not registered). #4855 (mcp-r3, `edbca08cb3`: two record widgets inside the BFF plus the shared WizardShell, so the Console and ALL wizard pages that use it are rebuilt too). #4838 (system alerts part 2, `7855a98cca`, merged by me 00:20:58Z on the owner's "Yes merge" here; no schema, role or setting step; `SystemAlerts:Enabled` stays off). Also on master since 108: #4826 (shared access-level walk), #4828, #4829. ebilling's #4482 (#4841) and its columns: `notes/conditions.md`. Ask every owning project at the exact SHA.
6. **Office add-ins** when they have something new.
7. **Remove with the safe script:** `C:/wtpcf-aee6f64718`, `C:/wtbffe-2b99622153`, `C:/wtbffe-bd39b306fe`, `C:/wtpcf-3967cbe1cf` (after the look at the forms), `C:/wtbffe-c439983a87` (after 108 is final), `C:/wtcon-4b9813e656` (after 2). Keep `C:/wtbffe-7d5e4db55a` (snapshot of 107) while 108 is live.
8. Open since 107: the next real inbound email with an attachment (intake, field-mapping #4715/#4721, an ACME condition); the owner is asked.

## IP buttons on dev

Imported 00:38Z, stored definitions right; NOT live in the app. The server's app feed is one import behind (read ~10:05Z). Only the owner can fix it now: Regenerate ribbon metadata (Command checker, a real browser, about 15 minutes, then clear the browser cache); it also brings #4570. The owner answered "later" on 2026-12-24: told again 2026-12-28 as information, do not press. Otherwise it may catch up by itself. IP told. No re-import.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- **Agreed with provisioning 14:20Z:** one cut commit with its own dev server build and checks (107 is not it once #4688 is in). From naming it until provisioning's PUBLISH RUN HAS STARTED (it packs master's tip; corrected ~16:00Z) I ask every session to hold merges that touch SpaarkeMaster, the pages or the API; provisioning lists what landed since, before the release PR merges and before the publish. The release PR rebuilds all pages and changed controls inside the hold: warn provisioning shortly before naming, and name it when few sessions have something to merge. When #4688 is merged: compare it with `050a697d09` (package, scheduler) and tell provisioning. If IP's PCT work is in the cut, its job type must exist at ACME too.
- Before the cut: the candidate columns: on dev and verified (uac-r2, 17:28Z), the hold is lifted for a release built from the source at `063d8d31ee` or later, provisioning told; data-onboarding's part three; #4482: the owner answered "Fix it first" (provisioning, 2026-12-28): ebilling-r1 builds it, a dev request will come, probably with columns; the owner's answer on #4636 need not wait. Done: #4790, #4796, #4795, #4797, #4800, ebilling's #4798. Also done: #4801 and mcp-r3's live retest of the wizards (the Copilot create form after 107). #4688 (System alerts): may be in (provisioning 14:20Z, no new window step), the cut need not wait for it. #4799: a Matter form field points to a missing column (provisioning looks at it).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 108 `7d5e4db55aa7352cfb450258750aa1e026e70858`, since 2026-12-28 19:50Z, 245 settings | Build 107, `C:/wtbffe-7d5e4db55a/deploy/rollback/wwwroot-20261228T171327Z`; conditions in the deploy log |
| Four wizard pages (create matter, project, work assignment; summarize files) | `4b9813e656`, 2026-12-28 11:40:42Z | Restore points `-20261210T04320xZ.html` |
| External portal | `external-spa-dev-bd39b306fe`, 2026-12-28 10:37:05Z | Tag `external-spa-dev-rollback-604e525e59` |
| Console `sprk_spaarkeai` | `4b9813e656`, 2026-12-28 10:51:07Z, sha `b501ae33…` | `sprk_spaarkeai-20261226T033643Z.html` |
| `sprk_procedurespage` | `421a7378f5`, 2026-12-25 16:12:22Z, sha `1a5f8b62…` | `sprk_procedurespage-20261224T141433Z.html` |
| `sprk_invoicereviewpage` | `421a7378f5`, 2026-12-25 16:12:34Z, sha `5df855e5…` | `sprk_invoicereviewpage-20261211T055711Z.html` |
| Control plane (API and Worker) | `2b99622153`, 2026-12-26 16:54Z | Only while no run has started with it (H7b version 19): swap the API slots back (staging holds `8e32dd6d35`), redeploy the Worker at `8e32dd6d35`. After a run, fix forward |
| `sprk_communicationconversationpage.html` | `e25dd1a715`, 2026-12-26 03:35:37Z, sha `f23f5785…` | `sprk_communicationconversationpage-20261224T185516Z.html` |
| `sprk_fieldmapping_push` | `e25dd1a715`, 2026-12-26 03:35:15Z | `sprk_fieldmapping_push-20261207T025301Z.js` |
| Office add-ins | `e25dd1a715`, 2026-12-26 02:51Z | The same workflow with `95ed14b0dc` |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest from `e25dd1a715` (2026-12-26): CommunicationActions 1.3.36, CommunicationConversationPanel 1.18.21, CommunicationMessageActions 1.0.15, SemanticSearchControl 1.1.103; CommunicationTimeline 1.0.17 from `aee6f64718`; FormWizardHost 1.0.2 from `4b9813e656` (2026-12-28 11:52Z) | Previous solution version; live files `pcf\*-build102-round` |

## Open for the owner (survey of the sessions, 2026-12-29 01:47Z)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6. Security details stay in the session that asked: this file is public.

1. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: **approve RQST-0031 as Test User 1 in Matter Management**: the last step of the NDA test; the engine image waits for it.
2. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6`: **sign in as Test User 1 in its browser pane** for the publish test; #4841 is green and agreed, its merge, build 109 with it and the ACME release wait for it.
3. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: "Build it" for the #4817 fix as designed (recommend yes: two reviews and uac-r2 before the merge).
4. data-onboarding `local_88c89de6-2882-460f-aa55-f624cc20a6fd`: import a company although its main contact is refused, with a warning (recommend yes, as it does).
5. provisioning: answered "One update" (03:23Z). Here: the name of an ordinary ACME user for the save test.
6. uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: description text on the event table DONE. "Yes, all three" (17:20Z): event columns and job type done, #4482's columns approved. Later: data-onboarding's three batch columns.
7. ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: answered 00:23Z (plan: yes; window not opened yet). It stands still since 00:24Z on a permission prompt or question in that session: the owner looks there. Window test: when convenient.
8. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: three of five sign-in checks passed; two left, both by the owner (incognito with third-party cookies blocked; a second user). The first MSAL 5 release waits for them.
9. `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes). (CommunicationTimelineRegarding: deleted from dev 16:43Z on the owner's yes, see the deploy log.)
10. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude.
11. mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108`: go given 00:17Z; now a sign-in to the dev Console in ITS browser pane.
12. Here: two small add-in checks (`.md` file; remove a file during upload); Regenerate ribbon metadata ("later", do not ask). Optional: the two redirect URIs on the BFF's app registration.
13. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
15. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; options in `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707). Also: a second paid measurement (#4774), and updating the interpreter's Action row on dev.
14. rre-408b `local_864c1c8b-d082-4476-ab70-226d6b6a85c0`, new since "leave it": the "Docketing" request type for associates' reports and client instructions (task 511), and leaving Secure and Restricted application numbers out of USPTO lookups (recommend yes, as built). Its 408b-2 and 006: do not raise again.
16. rules-engine `local_4d54f7e0-1205-4439-b10a-98168ef2752f`: gitleaks (00:24Z a yes there, install not seen). Answered 00:24Z to 00:36Z: messaging (#4678, being built), intake (the person who accepted replies), ai-consolidation (goes on).
18. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6` #4482: answered, "Fix it first". ai-consolidation: "Open both" (13:48Z), working (#4815, #4816). word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: a signed-in, read-only count on dev of stored attachment copies more open than their source (recommend yes). Also there: may it delete its leftover folder `C:\wt172d` (recommend yes if it holds nothing unsaved).
19. spa-r4: Events column widths (recommend: only the portal's configuration) and D-60's shared grid change (after its browser check). accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips. (field-mapping's guide change: done.)
20. system alerts #4688: merged (`7d5e4db55a`; compared, provisioning told). mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: AI marks being fixed; add the ticked proposals to #4624 (recommend yes). messaging's test post #4678: done and passed (17:25Z).
21. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: #4817 answered "You take it" (15:55Z), paused. Here: sign in to the browser pane for the look at the PCFs. One ordinary email with an attachment to the dev mailbox.
Nudged 01:54Z: admin monitoring (next three tasks: its own decision by root CLAUDE.md 6). Answered by the owner 00:16Z to 00:25Z: renewal dates A to E, word-add-in's three questions, spa-r4 "Carry on", mcp-r2's checks. mcp-r3's 30 MB files need a time from me, on its request.

22. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop is the owner's decision; nobody touches it.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
