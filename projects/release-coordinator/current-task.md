# Current state — release-coordinator

> **Last Updated**: 2026-12-28 ~08:25Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | BFF build 106 LIVE on dev since 09:50:44Z, read-back clean; watch until 10:21Z (scratchpad `gate106.txt`) |
| **Next action** | Read the watch, finish the log entry; then the portal (2), the Console round with FormWizardHost (3, 5), then the two-hourly session check due since ~09:50Z. The PC is slow but usable; prefer builds on GitHub |
| **Not to do** | No PC restart or antivirus change (owner: no restart until all running work is complete, looks in the morning). Nothing at ACME. Nothing on `sprk_event` on dev |
| **Background** | Two-hourly session check (this session's CronList, `17 */2 * * *`) |
| **Uncommitted** | None |

## Queue, in this order

1. **BFF build 106**: live; notices sent to uac-r2, intake, messaging, rules-engine, word-add-in, mcp-r3. Open: the end of the watch, intake's next inbound email.
2. **External portal D-25**: LIVE 10:37:05Z (deploy log). Open: spa-r4's signed-in read-back with the owner.
3. **Console round, RUNNING**: commit `4b9813e6560aacc104314a2a09da82d24a8a2e28`; Console run 52279135222 (started 10:48Z); wizard pages build in `C:\wtcon-4b9813e656` (scratchpad `wizbuild.sh`), then `Deploy-WizardCodePages.ps1 -Name <page>`, one name at a time. Restore points of all five pages saved. The Console also carries rules-engine's review screen (#4794; nothing opens it yet) and IP's parts. From a master commit with #4797 (`1f2051ea538336dd3f272e677cb48577841d7a6a`): `sprk_spaarkeai` (`gh workflow run deploy-spaarke-ai.yml -f environment=dev`; also carries #4753's two titles), `sprk_creatematterwizard`, `sprk_createprojectwizard`, `sprk_createworkassignmentwizard`, `sprk_summarizefileswizard`. Pages one by one with restore points, never the batch script. A load check on each is enough; then tell mcp-r3 (`local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`), which runs the full retest. It carries IP from master too: tell IP.
4. **BFF build 107**: #4775 (`36cd7eb08e`), #4785, #4793, #4794, #4796, #4790 (`6899aa1dbb`), #4797 (the Copilot create form ships inside the BFF), #4802, #4806 (`4b9813e656`; word-add-in: new setting in `CommunicationOptions`, read it at the gate). Also #4804 (uac-r2, the own level of every record on the way counts; not merged at 10:05Z, it sends the merge SHA): no setting, schema or role step; after the deploy uac-r2 checks one writing run of the access reconcile job, so do not close the watch as final before it reports. Best the ACME cut commit. All gates and agreements again; read what #4775 changes for the docket candidate conditions.
5. **FormWizardHost 1.0.2** (provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`), with the Console round, from master at or after `5b90320857` (#4800): its own solution `SpaarkeFormWizardHost` by `pcf-deploy`, never a SpaarkeMaster import, no form change. Read dev's version first and keep its live bundle. Check: from a Matter a create wizard opens inside the app, `data-sprk-control-version` is 1.0.2, no sign-in popup when the form opens. uac-r2 agreed to the sign-in part (head `264cde41af`, 08:30Z). Build it from a commit with #4801 if that is merged by then. Then tell provisioning and mcp-r3.
6. Remaining PCFs (`notes/conditions.md`, eight PCFs; checkout `C:\wtpcf-aee6f64718`), then the add-ins. Then remove `C:\wtpcf-aee6f64718`, `C:\wtbffe-2b99622153`, `C:\wtbffe-bd39b306fe` with the safe script (keep a checkout while it holds the current rollback snapshot).

## IP buttons on dev

Imported 00:38Z, stored definitions right; NOT live in the app. The server's app feed is one import behind (read ~10:05Z). Only the owner can fix it now: Regenerate ribbon metadata (Command checker, a real browser, about 15 minutes, then clear the browser cache); it also brings #4570. The owner answered "later" on 2026-12-24: told again 2026-12-28 as information, do not press. Otherwise it may catch up by itself. IP told. No re-import.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- Before the cut: the candidate columns on dev (uac-r2 asks the owner; its passing `-Verify` and rre-408b's word end the hold, then I tell provisioning); data-onboarding's part three; the owner's answers on #4482 and #4636. Done: #4790, #4796, #4795, #4797, #4800, ebilling's #4798. Also open: #4801 (a console line in the shared sign-in, wanted in the cut) and mcp-r3's live retest on dev. #4688 (System alerts) stays out. #4799: a Matter form field points to a missing column (provisioning looks at it).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 106 `bd39b306fe` (master), since 2026-12-28 09:50:44Z, 245 settings | Build 105, `C:/wtbffe-bd39b306fe/deploy/rollback/wwwroot-20261228T032735Z`; conditions in `notes/conditions.md` |
| Console `sprk_spaarkeai` | `6dfc10772c`, 2026-12-26 03:36:43Z, sha `8fc146f1…` | `sprk_spaarkeai-20261225T161629Z.html` |
| `sprk_procedurespage` | `421a7378f5`, 2026-12-25 16:12:22Z, sha `1a5f8b62…` | `sprk_procedurespage-20261224T141433Z.html` |
| `sprk_invoicereviewpage` | `421a7378f5`, 2026-12-25 16:12:34Z, sha `5df855e5…` | `sprk_invoicereviewpage-20261211T055711Z.html` |
| Control plane (API and Worker) | `2b99622153`, 2026-12-26 16:54Z | Only while no run has started with it (H7b version 19): swap the API slots back (staging holds `8e32dd6d35`), redeploy the Worker at `8e32dd6d35`. After a run, fix forward |
| `sprk_communicationconversationpage.html` | `e25dd1a715`, 2026-12-26 03:35:37Z, sha `f23f5785…` | `sprk_communicationconversationpage-20261224T185516Z.html` |
| `sprk_fieldmapping_push` | `e25dd1a715`, 2026-12-26 03:35:15Z | `sprk_fieldmapping_push-20261207T025301Z.js` |
| Office add-ins | `e25dd1a715`, 2026-12-26 02:51Z | The same workflow with `95ed14b0dc` |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest from `e25dd1a715` (2026-12-26): CommunicationActions 1.3.36, CommunicationConversationPanel 1.18.21, CommunicationMessageActions 1.0.15, SemanticSearchControl 1.1.103; CommunicationTimeline 1.0.17 from `aee6f64718` (2026-12-27 19:15Z) | Previous solution version; live files `pcf\*-build102-round` |

## Open for the owner (survey of the sessions, 2026-12-28 11:16Z)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6. Security details stay in the session that asked: this file is public.

1. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: the RQST-0025 look and the NDA test: the owner said "will do it later" (17:37Z) and lets intake go on without them. Do not ask again. Still holds up the engine image swap and ai-consolidation 063c.
2. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: a sign-in for the external portal read-back, only after the portal deploy. (mcp-r3 and ebilling: done, all passed.)
3. rre-601 `local_7d2852eb-5f91-41c6-84e3-bcedd43448c8`: where the Docketing screen opens: a button at the top of the Workspace pane (recommend) or inside the three-dot menu. rre-408b works again.
5. provisioning: answered "One update" (03:23Z). Here: the name of an ordinary ACME user for the save test.
6. uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: the dev step of the two candidate columns (recommend yes; first thing in the way of the ACME release); later the three batch columns of data-onboarding. Both role steps were approved 00:23Z and are done.
7. ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: Auto-fix for #4786 so that it is woken when its tests finish (recommend yes); the second half of the window test (as before, recommend yes).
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
17. system-monitor: answered 03:31Z: stop the stuck Python script; keep folders of open projects; NO restart of the PC until all running work is complete, the owner looks in the morning. Program starts on the PC hang or are slow since ~04:00Z, cause not proven.


11:16Z: one nudge, ci-self-hosting (#4786 green on `5221e65b32`, its own merge). New for the owner: admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`, mark #4688 ready and merge when the full run is green (recommend NOT YET: it was agreed to stay out of the ACME release, which packs master; merge right after the cut commit is named); messaging `local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`, one marked test post from the external site to test users (recommend yes, needs a sign-in); spa-r4, the signed-in portal checks (recommend: the owner signs in, it checks; one sign-in serves both); mcp-r3, attached-file changes arrive ticked in Copilot: add to #4624 (recommend yes). ai-consolidation's question now covers all five pull requests (recommend all). uac-r2: #4196 on dev checked, good; no longer holds up ACME. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop is the owner's decision; nobody touches it.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
