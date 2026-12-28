# Current state — release-coordinator

> **Last Updated**: 2026-12-28 ~08:25Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | PC restarted 15:46Z, fast again. The eight PCFs build in `C:/wtpcf-3967cbe1cf` (no upload yet; live files saved in `dev/pcf/eight-controls-20261228T1600Z`). Build 107 `c439983a87` live on dev and FINAL; open on it: intake's next inbound email |
| **Next action** | Import the eight PCFs one by one, check on forms, log; build 108 when #4688 is merged (4b); a Console publish with #4810; remove the old checkouts, `C:/wtcon-4b9813e656` and `C:/wtpcf-3967cbe1cf` too. Open question to the owner here: may spa-r4 look into #4817 (portal, 30+ Dataverse calls per request) now (recommend yes) |
| **Not to do** | No PC restart or antivirus change (owner: no restart until all running work is complete, looks in the morning). Nothing at ACME. Nothing on `sprk_event` on dev |
| **Background** | Two-hourly session check (this session's CronList, `17 */2 * * *`) |
| **Uncommitted** | None |

## Queue, in this order

1. **BFF build 106**: live; notices sent to uac-r2, intake, messaging, rules-engine, word-add-in, mcp-r3. Open: the end of the watch, intake's next inbound email.
2. **External portal D-25**: LIVE 10:37:05Z (deploy log). spa-r4's signed-in checks PASSED.
3. **Console round**: LIVE at `4b9813e656`; mcp-r3's full retest PASSED (~12:06Z). The Copilot create form passed on 107.
4. **BFF build 107** = `c439983a87b4bc4b73bf957e0c102068f1c6b0d6`, checkout `C:\wtbffe-c439983a87`. Since 106: #4775, #4785, #4786, #4790, #4793, #4794, #4796, #4797, #4801, #4802, #4804, #4806, #4807; no setting, package or schema step; IP's stop condition not triggered (checked 12:02Z). Agreements at this commit: intake YES (tests green), rules-engine YES (back to 106 safe while the candidates switch was never on; if it ever was, ask it first), uac-r2 YES (back to 106 safe after #4804's job wrote: only for a real fault, `CommunicationPostSend` empty first, not longer than needed). Full tests green on this commit (run 52291233245, every shard), Router green 12:38Z. Gates 4 to 6 passed 12:19Z: both schema verifies, 245 settings (names in the scratch folder), must-be-off names absent. Snapshot of 106: `C:\wtbffe-c439983a87\deploy\rollback\wwwroot-20261228T121854Z`. Full tests: manual run started ~12:04Z. After it is live: SHA and time to uac-r2 (it checks one writing run of the access reconcile job; the watch is not final before that) and to mcp-r3 (Copilot create form); usual notices.
4b. **Next server build (108), not urgent:** #4805 (intake Accept), #4809 (onboarding), #4813 (Compose copies, `3967cbe1cf`), then #4688 and mcp-r3's AI marks (#4812) when merged. uac-r2 AGREES at `3967cbe1cfdeb16e6350acaf1fb6a3a4d7dd6e04` on clean full tests (back to 107 fine); any other commit in it: send it the SHA first. Not with IP's PCT work before its job type is on dev. Ask intake about #4805. Waits for the PC.
5. **FormWizardHost 1.0.2**: LIVE 11:52:37Z, checked (deploy log).
6. Remaining PCFs (`notes/conditions.md`, eight PCFs; checkout `C:\wtpcf-aee6f64718`), then the add-ins. Then remove `C:\wtpcf-aee6f64718`, `C:\wtbffe-2b99622153`, `C:\wtbffe-bd39b306fe` with the safe script (keep a checkout while it holds the current rollback snapshot).

## IP buttons on dev

Imported 00:38Z, stored definitions right; NOT live in the app. The server's app feed is one import behind (read ~10:05Z). Only the owner can fix it now: Regenerate ribbon metadata (Command checker, a real browser, about 15 minutes, then clear the browser cache); it also brings #4570. The owner answered "later" on 2026-12-24: told again 2026-12-28 as information, do not press. Otherwise it may catch up by itself. IP told. No re-import.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- **Agreed with provisioning 14:20Z:** one cut commit with its own dev server build and checks (107 is not it once #4688 is in). From naming it until provisioning's PUBLISH RUN HAS STARTED (it packs master's tip; corrected ~16:00Z) I ask every session to hold merges that touch SpaarkeMaster, the pages or the API; provisioning lists what landed since, before the release PR merges and before the publish. The release PR rebuilds all pages and changed controls inside the hold: warn provisioning shortly before naming, and name it when few sessions have something to merge. When #4688 is merged: compare it with `050a697d09` (package, scheduler) and tell provisioning. If IP's PCT work is in the cut, its job type must exist at ACME too.
- Before the cut: the candidate columns on dev (uac-r2 asks the owner; its passing `-Verify` and rre-408b's word end the hold, then I tell provisioning); data-onboarding's part three; the owner's answers on #4482 and #4636. Done: #4790, #4796, #4795, #4797, #4800, ebilling's #4798. Also done: #4801 and mcp-r3's live retest of the wizards (the Copilot create form after 107). #4688 (System alerts): may be in (provisioning 14:20Z, no new window step), the cut need not wait for it. #4799: a Matter form field points to a missing column (provisioning looks at it).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 106 `bd39b306fe` (master), since 2026-12-28 09:50:44Z, 245 settings | Build 105, `C:/wtbffe-bd39b306fe/deploy/rollback/wwwroot-20261228T032735Z`; conditions in `notes/conditions.md` |
| Console `sprk_spaarkeai` | `4b9813e656`, 2026-12-28 10:51:07Z, sha `b501ae33…` | `sprk_spaarkeai-20261226T033643Z.html` |
| `sprk_procedurespage` | `421a7378f5`, 2026-12-25 16:12:22Z, sha `1a5f8b62…` | `sprk_procedurespage-20261224T141433Z.html` |
| `sprk_invoicereviewpage` | `421a7378f5`, 2026-12-25 16:12:34Z, sha `5df855e5…` | `sprk_invoicereviewpage-20261211T055711Z.html` |
| Control plane (API and Worker) | `2b99622153`, 2026-12-26 16:54Z | Only while no run has started with it (H7b version 19): swap the API slots back (staging holds `8e32dd6d35`), redeploy the Worker at `8e32dd6d35`. After a run, fix forward |
| `sprk_communicationconversationpage.html` | `e25dd1a715`, 2026-12-26 03:35:37Z, sha `f23f5785…` | `sprk_communicationconversationpage-20261224T185516Z.html` |
| `sprk_fieldmapping_push` | `e25dd1a715`, 2026-12-26 03:35:15Z | `sprk_fieldmapping_push-20261207T025301Z.js` |
| Office add-ins | `e25dd1a715`, 2026-12-26 02:51Z | The same workflow with `95ed14b0dc` |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest from `e25dd1a715` (2026-12-26): CommunicationActions 1.3.36, CommunicationConversationPanel 1.18.21, CommunicationMessageActions 1.0.15, SemanticSearchControl 1.1.103; CommunicationTimeline 1.0.17 from `aee6f64718` (2026-12-27 19:15Z) | Previous solution version; live files `pcf\*-build102-round` |

## Open for the owner (survey of the sessions, 2026-12-28 14:10Z)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6. Security details stay in the session that asked: this file is public.

1. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: the RQST-0025 look and the NDA test: the owner said "will do it later" (17:37Z) and lets intake go on without them. Do not ask again. Still holds up the engine image swap and ai-consolidation 063c.
5. provisioning: answered "One update" (03:23Z). Here: the name of an ordinary ACME user for the save test.
6. uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`, one question, two dev changes (recommend yes to both): the event table's columns (first thing in the way of the ACME release) and NEW the job type "IP facts changed" on the background job table (no server build with IP's PCT work before it exists). Later: data-onboarding's three batch columns.
7. ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: the guides: yes (13:48Z), working. Open: the second half of the window test (recommend yes).
8. code-reuse: five sign-in checks by the owner; the first MSAL 5 release waits for them.
9. `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes). (CommunicationTimelineRegarding: deleted from dev 16:43Z on the owner's yes, see the deploy log.)
10. accelerator-claude-r2: reopen the session (ai-consolidation needs its answer on the skill side of the rule list) and run L1 in Claude.
11. mcp-r2: go for its browser checks (019, 029, 039) and wrap-up 090.
12. Here: two small add-in checks (`.md` file; remove a file during upload); Regenerate ribbon metadata ("later", do not ask). Optional: the two redirect URIs on the BFF's app registration.
13. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
15. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; options in `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707). Also: a second paid measurement (#4774), and updating the interpreter's Action row on dev.
16. rules-engine `local_4d54f7e0-1205-4439-b10a-98168ef2752f`: gitleaks (00:24Z a yes there, install not seen). Answered 00:24Z to 00:36Z: messaging (#4678, being built), intake (the person who accepted replies), ai-consolidation (goes on).
18. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6` #4482 before ACME (ASKED AGAIN 07:45Z, open; recommend yes, before the cut, unless ACME will not publish Procedures or rate cards soon). mcp-r3's two dialog fixes: merged (#4797). ai-consolidation `local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f`: two PRs or only the second (recommend two), and AI results in a reopened chat: A never back, or B back only when the person can still open every source (recommend B, as the session does). word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: a signed-in, read-only count on dev of stored attachment copies more open than their source (recommend yes).
19. spa-r4: Events column widths (recommend: only the portal's configuration) and D-60's shared grid change (after its browser check). accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips. (field-mapping's guide change: done.)
17. system-monitor `local_c77256be-5437-4c17-a693-ba947ce9cd45`: program starts are slow again (11 to 27 s at 12:08Z). NEW question: prepare the PC restart now, or when the sessions finish (recommend: after build 107's watch, with a pause message first). Until answered the 03:31Z answer holds: no restart.

14:10Z: no nudge needed. The owner answered 13:48Z to 13:53Z: ai-consolidation ("Open both"), mcp-r3 (fix the AI marks), rre-601 (button at the top), ci-self-hosting (guides), spa-r4 (signs in), system alerts #4688 ("Yes, merge": it merges when GitHub's full run is green, so it will be in an ACME cut made after that; provisioning told). Open: mcp-r3, add the ticked proposals to #4624 (recommend yes).

11:16Z: one nudge, ci-self-hosting (#4786 green on `5221e65b32`, its own merge). New for the owner: admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`, mark #4688 ready and merge when the full run is green (recommend NOT YET: it was agreed to stay out of the ACME release, which packs master; merge right after the cut commit is named); messaging `local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`, one marked test post from the external site to test users (recommend yes, needs a sign-in); spa-r4, the signed-in portal checks (recommend: the owner signs in, it checks; one sign-in serves both); mcp-r3, attached-file changes arrive ticked in Copilot: add to #4624 (recommend yes). ai-consolidation's question now covers all five pull requests (recommend all). uac-r2: #4196 on dev checked, good; no longer holds up ACME. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop is the owner's decision; nobody touches it.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
