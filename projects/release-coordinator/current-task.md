# Current state — release-coordinator

> **Last Updated**: 2026-12-28 ~08:25Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | BFF build 106 is built and approved, NOT deployed: the PC hangs or delays every fresh program start (since ~04:00Z, cause not proven). Dev runs build 105, healthy |
| **Next action** | Wait for system-monitor's message that several fresh starts in a row take about a second (`local_c77256be-5437-4c17-a693-ba947ce9cd45`; it tests, I run no probe). Then deploy 106 (below), then the portal, then the Console round |
| **Not to do** | No PC restart or antivirus change (owner: no restart until all running work is complete, looks in the morning). Nothing at ACME. Nothing on `sprk_event` on dev |
| **Background** | Two-hourly session check (this session's CronList, `17 */2 * * *`) |
| **Uncommitted** | None |

## Queue, in this order

1. **BFF build 106**, `bd39b306fec64838315c29ad8fe5ccb9fdeb896a`, checkout `C:\wtbffe-bd39b306fe`.
   - Done: full tests green (run 52213630394, 0 failed in every shard log), both schema `-Verify` exit 0, 245 settings, switches absent, stop condition not triggered; rules-engine, intake, uac-r2 agree to exactly this commit; snapshot of 105 in `deploy/rollback/wwwroot-20261228T032735Z`; built 05:49:40Z in `deploy\api-publish`, 7 widgets embedded. First attempt 03:55Z stopped before anything was sent.
   - Right before: no running engine execution (last one 2026-12-24 16:25Z) and no fresh intake run; three old open `sprk_processingjob` rows (12-10, 12-11, 12-24) are known.
   - Deploy: from the checkout `pwsh -File scripts/Deploy-BffApi.ps1 -Environment dev -SkipBuild`; `scripts/Test-BffDevDeployReadback.ps1`; settings compare (scratchpad `names106.txt`); 30-minute watch `notes/gate-bff-dev.ps1`; `Set-DocumentModifiedByPersonSchema.ps1 -Verify` again; log; notices.
   - Notices: uac-r2 at the live minute (it checks #4196: a playbook data query, a long one through $batch, the next scheduled notification playbook); intake the start time (checks the next inbound email); messaging the build number, live time and the UTC window of the process change; rules-engine; word-add-in; field-mapping; mcp-r3 (#4566 live). Tell the owner that the NDA test is free again.
   - Watch, expected: Dataverse 403 inside playbook queries (that person is skipped); warning 46102 for single playbooks (name to uac-r2, no rollback); 429 retried up to 3 times; one startup warning about an audit field and slower first membership reads (#2153); "its files no longer belong in the container the save chose" for a saved email's attachments (repeated ones for ordinary records: word-add-in and uac-r2).
   - NOT expected, uac-r2 at once: 401 on those calls, 400 from $batch, 46102 for all scheduled playbooks, 403 outside playbook runs, a node failing because the run has no person or the caller is a contact. A new engine row: id to rules-engine (must carry a seal).
2. **External portal D-25** (spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`), after 106's watch, from `bd39b306fe`; both holds clear, the grid rows are on dev. Tags `external-spa-dev-rollback-604e525e59` on `604e525e59` and `external-spa-dev-<sha>`; `gh workflow run deploy-external-spa.yml --ref external-spa-dev-<sha> -f environment=dev`; send spa-r4 tag and SHA (it arranges the signed-in read-back with the owner). Rollback: portal first, rows after.
3. **Console round** from a master commit with #4797 (`1f2051ea538336dd3f272e677cb48577841d7a6a`): `sprk_spaarkeai` (`gh workflow run deploy-spaarke-ai.yml -f environment=dev`; also carries #4753's two titles), `sprk_creatematterwizard`, `sprk_createprojectwizard`, `sprk_createworkassignmentwizard`, `sprk_summarizefileswizard`. Pages one by one with restore points, never the batch script. A load check on each is enough; then tell mcp-r3 (`local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`), which runs the full retest. It carries IP from master too: tell IP.
4. **BFF build 107**: #4775 (`36cd7eb08e`), #4785, #4793, #4794, #4796, #4790 (`6899aa1dbb`), #4797 (the Copilot create form ships inside the BFF). Best the ACME cut commit. All gates and agreements again; read what #4775 changes for the docket candidate conditions.
5. **FormWizardHost 1.0.2** (provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`), with the Console round, from master at or after `5b90320857` (#4800): its own solution `SpaarkeFormWizardHost` by `pcf-deploy`, never a SpaarkeMaster import, no form change. Read dev's version first and keep its live bundle. Check: from a Matter a create wizard opens inside the app, `data-sprk-control-version` is 1.0.2, no sign-in popup when the form opens. uac-r2 agreed to the sign-in part (head `264cde41af`, 08:30Z). Build it from a commit with #4801 if that is merged by then. Then tell provisioning and mcp-r3.
6. Remaining PCFs (`notes/conditions.md`, eight PCFs; checkout `C:\wtpcf-aee6f64718`), then the add-ins. Then remove `C:\wtpcf-aee6f64718`, `C:\wtbffe-2b99622153`, `C:\wtbffe-bd39b306fe` with the safe script (keep a checkout while it holds the current rollback snapshot).

## IP buttons on dev

Imported 00:38Z, stored definitions right (IP confirmed). The app's inventors list still showed New at ~07:57Z. Look again at ~10:00Z (trademark classes, inventors, one form). If New still shows, it is not the usual lag: work it out with IP (`local_81160a7a-39e8-4363-82bb-3c1491cfb17d`); the known remedy is "Regenerate ribbon metadata" by the owner (answered "later" on 2026-12-24 for #4570). No re-import. Then correct the log entry.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- Before the cut: the candidate columns on dev (uac-r2 asks the owner; its passing `-Verify` and rre-408b's word end the hold, then I tell provisioning); data-onboarding's part three; the owner's answers on #4482 and #4636. Done: #4790, #4796, #4795, #4797, #4800, ebilling's #4798. Also open: #4801 (a console line in the shared sign-in, wanted in the cut) and mcp-r3's live retest on dev. #4688 (System alerts) stays out. #4799: a Matter form field points to a missing column (provisioning looks at it).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), uac-r2's check of #4196, the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 105 `bc95e5efb4` (master), since 2026-12-27 12:28:42Z, 245 settings | Build 104, `deploy/rollback/wwwroot-20261227T120323Z` (it seals; tell uac-r2, intake, rules-engine). After a rules release with the new renewal conditions: never below 105 (rules-engine announces it first). Never 102 or older |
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

## Open for the owner (survey of the sessions, 2026-12-28 07:53Z)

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


07:53Z: two nudges: mcp-r3 (#4797, merged since), ci-self-hosting (#4786: new head `5221e65b32`, it merges when green; my agreement stands; at the next check tell it if green and not merged). Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop is the owner's decision; nobody touches it.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
