# Current state — release-coordinator

> **Last Updated**: 2026-12-28 ~15:55Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | Build 108 is READY to deploy: full tests green on the exact commit, both schema verifies PASS, settings as on 107, built (BUILD OK 17:13:00Z, `C:/wtbffe-7d5e4db55a/deploy/api-publish`), snapshot of 107 `C:/wtbffe-7d5e4db55a/deploy/rollback/wwwroot-20261228T171327Z`. The owner's NDA test runs since ~17:16Z on 107 (then an approval by Test User 1): hold 108, pages AND the engine image until intake says it has ended; asked intake 19:50Z whether 108 may go in before the approval of RQST-0031; no deploy without its YES |
| **Next action** | On intake's word: settings names once more, BEFORE to uac-r2, intake, rules-engine, ai-consolidation, data-onboarding, messaging; `Deploy-BffApi.ps1 -Environment dev -SkipBuild` from that checkout; read-back; 30-minute watch; LIVE notices; log. Then the Console publish (3). The look at the PCFs on forms waits for the owner's sign-in in the browser pane |
| **Not to do** | Nothing at ACME. No export of `sprk_event` from dev (hold on the cut itself lifted, `notes/conditions.md`). No ACME cut commit before #4482's fix is merged and checked on dev; no build with it before uac-r2's column step. No antivirus change |
| **Background** | Two-hourly session check (this session's CronList, `17 */2 * * *`). PC restarted 15:46Z, starts under 0.5 s; cause of the hang not proven: tell system-monitor if a program hangs at start |
| **Uncommitted** | None |

## Queue, in this order

1. **Eight PCFs**: LIVE; only the look at the forms is open.
2. **Server build 108** = `7d5e4db55aa7352cfb450258750aa1e026e70858` (master; NOT the ACME cut): #4805, #4809, #4813, #4688, #4815, #4816, #4819 (AI marks). No setting, schema or role step known; IP's stop condition not triggered (checked 16:23Z). Full tests: run 52336053650, started 16:23Z. Asked 16:25Z at this commit: uac-r2 (YES on clean full tests of exactly this commit; back to 107 fine with `CommunicationPostSend` empty first, never 102 or older; send it LIVE, it checks one access reconcile run; watch for job runs failed on the maximum run time: expected wording, send it any access job; one chat playbook Action should leave one run row naming the person), intake (YES on green tests; 107 safe while `JobBSuggest` is unset, never switch it on while 107 may come back; one read-only look at the administrator's list of intake runs after LIVE), ontology `local_b4304758-3423-4111-9df5-9f6286f31743` (YES; tell it when 108 is live and the watch passed; after the first night on 108 check that the scheduled jobs still record their runs; an import batch halfway through approval on dev at the switch would be refused, checked before the deploy), data-onboarding (YES; 107 safe only while its three `sprk_importbatch` columns are missing on dev), rules-engine (YES, 107 safe), ai-consolidation (YES, nothing needed first, 107 safe; watch traces for "Playbook run record write failed; the run continues" with chat-dispatch and "Chat dispatch run recorded without its starter": one is a blip, every run = tell it; step back only if chat Actions fail or hang; send it LIVE, it checks a chat run itself), each also whether 107 stays a safe step back. **Do not deploy while the owner's Front Door NDA test runs (on 107): intake says when it starts and ends.** Checkout `C:\wtbffe-7d5e4db55a`; `build107.ps1` in the scratch folder is the model for the local build, after the PCFs. After it: mcp-r3 looks at the AI marks in Copilot.
   Console and wizard pages: the AI marks need them too (3).
   **Build after 108 (109), not urgent:** rre-414's docket interpreter, complete at `c58792b995c38d7a4635e355cc0010153fd1acf7`: #4818, #4823, #4832 (server), #4833, #4836 (eval and CI only). `Rules:Interpreter:CalibratedModel` and `Rules:Interpreter:CalibratedActionVersion` stay unset like the rest of `Rules:Interpreter`; no schema, package or rules release. #4843 (prompt line endings) is open: do not hold 109 for it. Not added to 108: tests and agreements are for `7d5e4db55a`.
3. **Console publish** at `f74ba49091ef93b806aa8fa190e9bbd376b710a5` (master; contains #4810 review screen, #4819 AI marks, #4820 Docketing button and tab), after 108; and the four wizard pages with #4819. Only I publish. #4820 (rre-601): client only, existing notification routes, uac-r2 agreed at its head; after it, look: the "Docketing" button in the Workspace header opens a tab with Notices and Suggested Actions; tell rre-601. `Rules:DocketCandidates:Enabled` stays off; before it is ever on, that tab gets a look in a real Console on dev, keyboard included (uac-r2). #4810: tell rules-engine; #4819: mcp-r3 asked (17:22Z) and retests after LIVE of the pages and of 108. Wizard pages: `shared.sh` (scratch) builds them from f74ba49091 in `C:/wtcon-4b9813e656`: BUILT, not uploaded; live pages of before saved in the restore points. NO publish while the NDA test runs: its approval step may use the Console.
4. **Office add-ins** when they have something new.
5. **Remove with the safe script** when no longer needed: `C:/wtpcf-aee6f64718`, `C:/wtbffe-2b99622153`, `C:/wtcon-4b9813e656`, `C:/wtbffe-bd39b306fe` (held only the snapshot of 105), after the round `C:/wtpcf-3967cbe1cf`. Keep `C:/wtbffe-c439983a87` (snapshot of 106) while 107 is live.
6. **Engine image swap** (approved): only after the owner's NDA test passed; command and digests in `notes/conditions.md` or the deploy log.
7. Build 107: open is only intake's check of the next real inbound email (the owner may send one with an attachment; also an ACME condition).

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
| BFF | Build 107 `c439983a87b4bc4b73bf957e0c102068f1c6b0d6`, since 2026-12-28 12:51:58Z, 245 settings, FINAL | Build 106, `C:/wtbffe-c439983a87/deploy/rollback/wwwroot-20261228T121854Z`: only for a real fault, `CommunicationPostSend` empty first, not longer than needed; if the candidates switch was ever on, ask rules-engine first |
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

## Open for the owner (survey of the sessions, 2026-12-28 19:47Z)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6. Security details stay in the session that asked: this file is public.

1. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: **approve RQST-0031 as Test User 1 in Matter Management**: the last step of the NDA test; build 108, the pages and the engine image wait for it.
5. provisioning: answered "One update" (03:23Z). Here: the name of an ordinary ACME user for the save test.
6. uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: one description text on the event table on dev, then publish the table (recommend yes, not urgent). "Yes, all three" (17:20Z): event columns and job type done, #4482's columns approved. Later: data-onboarding's three batch columns.
7. ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: a plan for Azure alert emails for customer environments (recommend yes, a plan only); the production window test (recommend yes, when convenient). I tell it when #4827's checks are green.
8. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: three of five sign-in checks passed; two left, both by the owner (incognito with third-party cookies blocked; a second user). The first MSAL 5 release waits for them.
9. `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes). (CommunicationTimelineRegarding: deleted from dev 16:43Z on the owner's yes, see the deploy log.)
10. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude.
11. mcp-r2: go for its browser checks (019, 029, 039) and wrap-up 090.
12. Here: two small add-in checks (`.md` file; remove a file during upload); Regenerate ribbon metadata ("later", do not ask). Optional: the two redirect URIs on the BFF's app registration.
13. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
15. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; options in `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707). Also: a second paid measurement (#4774), and updating the interpreter's Action row on dev.
16. rules-engine `local_4d54f7e0-1205-4439-b10a-98168ef2752f`: gitleaks (00:24Z a yes there, install not seen). Answered 00:24Z to 00:36Z: messaging (#4678, being built), intake (the person who accepted replies), ai-consolidation (goes on).
18. ebilling `local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6` #4482: answered, "Fix it first". ai-consolidation: "Open both" (13:48Z), working (#4815, #4816). word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: a signed-in, read-only count on dev of stored attachment copies more open than their source (recommend yes).
19. spa-r4: Events column widths (recommend: only the portal's configuration) and D-60's shared grid change (after its browser check). accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips. (field-mapping's guide change: done.)
20. system alerts #4688: merged (`7d5e4db55a`; compared, provisioning told). mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: AI marks being fixed; add the ticked proposals to #4624 (recommend yes). messaging's test post #4678: done and passed (17:25Z).
21. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: #4817 answered "You take it" (15:55Z), paused; it asks "carry on" or test another account first (recommend carry on). Here: sign in to the browser pane for the look at the PCFs. One ordinary email with an attachment to the dev mailbox.
22. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop is the owner's decision; nobody touches it.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
