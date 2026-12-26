# Current state — release-coordinator

> **Last Updated**: 2026-12-25 ~22:30Z. State, not history: rewrite at every checkpoint.
> Deployed work: `notes/deploy-log.md`. How-to, and uac-r2's handover: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | **BFF build 102 in preparation (2026-12-26 02:20Z): master `e25dd1a715b4f7794514083817103c1348a74e50`, build folder `C:\wtbffe-e25dd1a715`.** intake agreed to 102 before the NDA test (tell it BEFORE and LIVE; check open runs and the engine job right before the restart). Still needed: uac-r2 AGREE, the full tests. OK for this commit: intake, messaging (incl. #4698), word-add-in (after the upload a person opens the add-in pane and checks sign-in: #4118); told: field-mapping, rules-engine. Checks passed 02:32Z: both schema verifies, 245 settings, switches; snapshot of 101 `deploy/rollback/wwwroot-20261226T022915Z`. Not in 102, next build: #4703 `eb83671777` (chat refuses earlier). Full tests started by hand on this commit ~02:18Z: read status and logs. Live: BFF 101 |
| **Next action** | (1) Build 102: finish the gates, snapshot, add-ins, server, watch; then the script, Console, conversation page (tell code-reuse first) and five PCFs from the same commit; then tell IP (it merges after 102). The engine image swap still waits for the owner's NDA test. (2) Take in ebilling's and mcp-r3's results; log them. (3) Two-hourly session check (:17 plus an offset; schedule lives in this session only, see CronList) |
| **Console** | Only the coordinator publishes it, once the server it needs is live: `gh workflow run deploy-spaarke-ai.yml -f environment=dev`. A merge only builds (checked on #4581's merge run 51592604394: both deploy jobs skipped, live Console unchanged) |
| **Ribbons (#4570)** | NOT live in the app (feed still old at 13:08Z). The owner answered "later" (2026-12-24) on Regenerate ribbon metadata: do not ask again unprompted. When they say it is done: `scripts/Test-RibbonAppFeed.ps1 -Entity sprk_procedureversion -Rules @{ 'sprk.sprk_procedureversion.FormExisting.DisplayRule'=$true; 'sprk.sprk_procedure.FormExisting.DisplayRule'=$true }`, then ebilling checks in a browser without saved data |
| **Cleanup** | None. Rollback copies in `deploy/rollback`: builds 99 and 100 |
| **Background jobs** | The two-hourly session check (this session's schedule) |
| **Uncommitted** | None |

Panel rollback: see the deploy log.

**Browser checks still to come:** ebilling for #4570; field-mapping's unread marks passed (2026-12-25); #4565's rename step still needs the owner's go in that session.

## Pull request

#4601 (deploy checks) is merged. Later commits on this branch are notes only and need a new PR at a natural point; none is open.

## Owner decisions in force

- Dev BFF: #4397 is on master, so the hold is met; deploy master only, no branch candidates.
- Restore points: standing rule 10 in `CLAUDE.md`.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 101 `421a7378f5` (master), since 2026-12-25 15:16:57Z, 245 settings | Build 100 `437893234b`: snapshot `deploy/rollback/wwwroot-20261225T144827Z`. Let the `CommunicationPostSend` queue run empty first; note the time for messaging; no data step; keep both DirectMessage settings. Never restore the two OpenAI key settings from a settings snapshot older than 2026-12-23 22:05Z |
| Console `sprk_spaarkeai` | `6c616a3f30`, 2026-12-25 16:16:29Z, sha `9d72446a…` | `sprk_spaarkeai-20261224T182345Z.html` |
| `sprk_procedurespage` | `421a7378f5`, 2026-12-25 16:12:22Z, sha `1a5f8b62…` | `sprk_procedurespage-20261224T141433Z.html` |
| `sprk_invoicereviewpage` | `421a7378f5`, 2026-12-25 16:12:34Z, sha `5df855e5…` | `sprk_invoicereviewpage-20261211T055711Z.html` |
| Control plane (API and Worker) | `8e32dd6d35`, 2026-12-25 15:55Z | Only while no new run has started: swap the API slots back (`fd94b72588`), redeploy the Worker at `b531468657`. After a run, fix forward |
| `sprk_communicationconversationpage.html` | `2e832e1017` (2026-12-24, see the deploy log) | Restore points |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest CommunicationTimeline 1.0.14 and CommunicationTimelineRegarding 1.0.12 (`45996df8f8`, 15:49Z; browser check passed), CommunicationConversationPanel 1.18.20 (`3a9fd07b69`) and CommunicationMessageActions 1.0.14 (`b6e96807ac`) | Previous solution version |

## Build 101: conditions still running

- No planned dev restart until intake reports the NDA test or agrees to build 102 first.
- Still unproven: Messages, large files (mcp-r3 tells me first), finance writes, shares, the intake engine on 101. Tell uac-r2 if `NoAccessShareReconciliationJob` times out two runs in a row or clearly more often.
- rules-engine's condition for an IP build on dev is met by 101 (it holds all three reader commits). Once an IP build has run on dev, 101 is the oldest rollback target.

## Merges and the next build

**Publishing on merge is removed: #4581 merged `9841eea94c` (13:14Z), #4593 merged `95ed14b0dc` (13:17Z), 2026-12-24.**
- Console: publish as in the table above.
- Office add-ins: `gh workflow run deploy-office-addins.yml -f commit_sha=<full SHA on master>`, always from master, without `--ref`. **Its inputs are more than the workflow's `paths:`**: they include `Spaarke.UI.Components` (EmailComposer and others). Compare the build artifact `spaarke-addin-static-site` with the live site file by file; the build date and file hashes always differ. First used 2026-12-24, works. word-add-in adds the missing path in its own PR.
- Checked, left as they are: `deploy-infrastructure.yml` only validates; the engine image, sidecar and ARM template workflows publish artifacts only.
- #4587 merged `53d8b14e25`: CI files only, nothing to deploy. A new CI job needs the runner expression or an entry in `WorkflowRunnerPolicyGuardTests`; #4589 was told.

First ready merges first. After another PR lands, run `RouteAuthorizationGuardTests` and `TestShardFilterSyncGuardTests` on the combined tree; no new CI round if they pass. **Before clearing a merge, check whether it touches the Console workflow or its paths** (`notes/lessons.md`, 2026-12-24): master's Console needs build 100. Open: #4559 (provisioning).

In build 99 but off: the reminder feature (#4525). Its table `sprk_docketreminder` on dev and `Rules:ReminderSweep:Enabled` each need the owner's go; until then its routes answer 503 `rules.reminder.off`.

## Merged, not published

Keep one row per surface; add the order it needs (usually BFF first; when a server route is removed or tightened, the client goes first).

| Surface | On dev | Waiting on master |
|---|---|---|
| BFF | `421a7378f5` | field-mapping #4674 `d7d73a5300` (two mapping rules on one column with the same order now apply by rule id): next regular build, not urgent; no schema, setting or role change; nothing to run after |
| Office add-ins, dev | Same commit as build 102 | word-add-in #4680 `86ba777edd` (HTML email text): **the add-ins go live with or BEFORE any server build that holds #4680**, never after (Quick Save could file to a weaker match in between). So publish them just before build 102, read back all files, then the server. A server rollback may leave the newer add-ins. No manifest, schema, setting or package change |
| BFF build 102 | master at or after `5e51fd3d6f` | messaging #4675 `3cb72be653` (#4644, a Message notifies everyone in its conversation; uac-r2 agreed on the PR), field-mapping #4674, #4684, #4689, #4692, #4693 `cbb43e0449` and #4698 `5e51fd3d6f` (one reader decides who takes part in a Direct message thread, no behaviour change; at the gate ask uac-r2 and messaging about it by name), word-add-in #4680 (add-ins first). No setting, schema or permission change; rollback safe. **Held until intake reports the owner's NDA test, or agrees to 102 going first (asked 2026-12-26 ~02:10Z; the hold was the coordinator's own precaution; the engine image swap still waits for the test)**. The IP merge (#4702) waits for 102 live with a passed watch (owner, reported by IP): tell IP the commit; messaging holds nothing back. These came after #4691, so the commit needs a green `master-full-unit-tests` status (hourly run at :23, or by hand); fallback with the old evidence is `525844ffd6` (without #4692, #4693 and #4698); `8729c3c13c` has a green status and lacks only #4698. Also in it: rules-engine #4690 and #4696 `119316fec6` (scored call in the shared AI client, used only by the docket interpreter; `Rules:Interpreter:Enabled` must be absent or false on dev: check by name at the gate). Read the CI logs at the chosen commit and get uac-r2's word on it first |
| Console and `sprk_communicationconversationpage` | `0a6d9c3009` or later | messaging #4643, AFTER build 102. `@spaarke/auth` changed (public config store): tell code-reuse first; build Spaarke.Auth and UI.Components first; save live bytes |
| Web resource `sprk_fieldmapping_push.js` | `cbb43e0449` or later | field-mapping #4693, source `src/client/webresources/js/`; same round as 102, any order; save live bytes and compare them with the previous source first; reload twice. Its control-plane seeder line goes with the next control plane deploy |
| PCFs CommunicationActions, CommunicationConversationPanel, CommunicationMessageActions, CommunicationTimeline, SemanticSearchControl | `0a6d9c3009` or later | messaging #4643, after build 102. I build and import them from master (messaging agreed). Expected versions: Actions 1.3.36, ConversationPanel 1.18.21, MessageActions 1.0.15, Timeline 1.0.15, SemanticSearch 1.1.103 |
| Other pages that bundle `EntityCreationService` or the email composer (the create wizards, for one) | Before #4632 | #4632 changed both files; mcp-r3 asked only for the Console. Goes out with their next deploy |
| `sprk_agentprofile`, `sprk_rulereviewpage` | Before #4598 | #4598 `e9ee1c1f5c`: a refactor with no behaviour change. Goes out with the next deploy of either page |

**When the IP branch merges (#4702, owner asked in IP's session, 2026-12-26; head moves past `6944111455` for an email-number fix, which uac-r2 reads again):** nothing deploys on the merge (deploy workflows checked: a push only builds or validates). From then on every master commit holds the IP module, so:

- Round 102 (server, add-ins, conversation page, script, five PCFs) is built from the last master commit BEFORE the IP merge, with a green `master-full-unit-tests` status on exactly that commit; note its SHA when IP announces the merge.
- The Console workflow builds master's head and takes no SHA: either publish it from a detached worktree at the pinned commit (`scripts/Deploy-SpaarkeAi.ps1`; read its procedure first), or wait for the IP round.
- Any later dev server build, an urgent fix included, needs all IP conditions first. Full list: `projects/spaarke-ip-module-r1/notes/release-order.md` (read at `6944111455`; re-read at the gate). It has live steps on dev that need the owner's go in other sessions: the engine seal column and writer profile (405h), `sprk_keychangebyid` with its audit, field-security profiles read back, the count checks at 0, the Ontology writer's identity, and two missing entries of the Secure Record Owners role (`sprk_iprenewal`, `sprk_ipwizardrun`; uac-r2 asks the owner, IP probes first).

**First build with the IP module (not on master; merges only on the owner's go):** the column `sprk_ipright.sprk_familyvalues` must exist in the environment BEFORE the build runs there, dev included; otherwise field-mapping pushes into IP rights are refused and Repair fails. Gate: `scripts/Set-IpFieldOwnershipSchema.ps1 -Verify` passes (script on `work/spaarke-ip-module-r1`, `3ad2d8f440`). On dev the column exists since 2026-12-25 03:27Z (read by me; `-Verify` still to be run at the gate). At every gate, check whether the diff brings in `sprk_familyvalues`.

**Second IP condition (rules-engine, 2026-12-25), every environment:** the IP branch stores rules plans that older builds cannot read. Before a build with the IP branch goes to an environment, a master build with `c76d5cd3de` (#4487), `4e04483487` (#4490) and `2700b36dac` (#4660) must already have been live there. After an IP build has run, roll back there only to a build that contains all three. On dev this is met by build 101 (2026-12-25). A brand-new environment may start directly on an IP build, according to IP reading the code (reported by provisioning ~12:50Z); rules-engine has still to confirm it.

**Control plane:** live, see the table. provisioning-r1 tells me before its first run; its after-checks are clean (16:29Z). #4559 (H7b version 19) is merged, `9ddd50685e` (18:25Z). **From that commit on, a control plane built from master needs SpaarkeMaster 1.5.0.0 on the stamp when a run reaches H7b** (H6 imports it earlier in the run); provisioning read it live (2026-12-25): 1.5.0.0 (build 2026.12.25-560) is the published version, so no package step is needed. Never imported anywhere yet: the first run is its first import. Never move the package pointer back to 1.4.0.1 while a control plane with #4559 is live (the run stops at H7b, resumable). `8e32dd6d35` does not have #4559. A new control plane deploy needs the owner's go. Waiting for it: #4559, field-mapping's seeder changes #4693 and #4694 (`8729c3c13c`), #4700 `8cab87e452` (clock parameter in the slot setting writer, no behaviour change); not urgent.

## Steps for each BFF build

Procedure: `docs/procedures/dev-bff-deploy-coordination.md`. Plus: read "Failed: 0" in every CI job log (count the logs), four switches absent by name (`Rules:IpRenewals`, `Rules:MissSweep`, `Rules:ReminderSweep`, `ContractAgents:EngineOperations`), no `sprk_processingjob` with `sprk_jobtype` 7 and `sprk_status` 0 or 1 from the last hour, "before" notices to word-add-in and intake, watch with `notes/gate-bff-dev.ps1`. Build plus deploy took 21 minutes.

**Owed peers' checks (each needs the owner):** intake: non-internal reader view and the Front Door NDA test; uac-r2: a refused share write (#4530) has not occurred yet.

## Conditions for later builds (peers' information)

- **#4506 ebilling, outside dev:** the BFF writer profile first needs create, update and read on `sprk_ratecard.sprk_procedureversion`.
- **Dev engine job image swap (contracts-r2): approved by the owner 2026-12-24, after the NDA test.** Job `spaarke-intake-job-dev`, resource group `SharePointEmbedded`, container `intake-engine`, registry `sprkcontrolplanedevacr`, repository `sprk-intake-engine`.
  - New `sha256:f2e7beffb2eca63a7689f370429652891b2f840d94de336fee2a3f009688219f` (built from `35ec5014ab`, run 51482362198); running now, and the rollback, `sha256:81b77e8ec6943f2dd352b1ce590fe67890d8d13d893d451d840df2db248822f5`. Both are in the registry (checked 02:35Z); no execution running, the last one was 2026-12-10.
  - intake agrees (reported by contracts-r2, 2026-12-24), image only, run by me, and only AFTER the owner's Front Door NDA test has passed segment, redline and return on the live build with the current image. contracts-r2 tells me when. If the owner wants it sooner, ask intake first.
  - Waits for: that test; no execution running right before the update.
  - Steps: no running execution; BEFORE notice to intake; record env names, scale rule, identity, timeout; `az containerapp job update -n spaarke-intake-job-dev -g SharePointEmbedded --image <repository@digest>` and nothing else; read back state, digest and the unchanged settings; LIVE notice to intake and contracts-r2; intake's check (one synthetic NDA, needs the owner's yes there; pass = both engine jobs complete and the run reaches Awaiting approval). On anything else, roll back first, then investigate: the same command with the rollback digest. The BFF switch stays unset.
- **IP branch:** needs rules tasks 408b-1 and 405n part 1 together, IP's live steps on dev, a master merge uac-r2 has read, and the owner's go.
- **Task 405ad slice 2a (rules-engine, agreed with uac-r2; not built yet), every environment:** one docketing rule may answer several Action types, which older builds cannot read. The build with slice 2a must run on every instance, and that build's rules browser must be live, BEFORE a rules release holding such a rule is published there. After that release, no rollback below that build. rules-engine sends the master SHA when it merges, and tells me before the first such release.
- **Task 405h:** the BFF application user must be in "Spaarke Rules Engine Field Writers" first; engine jobs off during deploy or rollback of that build. Steps come with its PR.
- **ci-self-hosting** (`local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`): task 024, a PR that puts the runner setting on the Linux CI workflows, asks me before merging. Azure resources for the runners need the owner's go.
- **Rules job (#4555, rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`):** stays undeployed (`deployRulesJob = false`); the first deployment needs the owner's go.
- **mcp-r3** (`local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`): tell it when the build with #4566 is live. Dev Redis (`spaarke-bff-redis-dev`, Balanced_B0, AllKeysLRU, about 1% used) is small for its 42 MB, 4-hour drafts: small files first. Its MCP route now takes 48 MiB requests (owner decision 2026-12-12; sign-in and rate limit run before the body is read); one such call can use about 250 to 420 MiB of BFF memory (#4242), so it tells me before a large test and I watch memory.

## Open for the owner (survey of the sessions, 2026-12-26 ~01:50Z)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6. Security details stay in the session that asked: this file is public.

1. intake: as Tony Howe, look at RQST-0025, then submit the new NDA (`nda-01-bluefin-harbor-mutual3.docx`, NDA review, email updates on). Holds up BFF build 102 and everything after it, the engine image, intake's Phase 1 close and ai-consolidation 063c.
2. Sign-ins to dev in the session's own browser pane: mcp-r3 (Copilot and Console retest), ebilling (Procedures and Invoice Review pages).
3. rre-408b `local_864c1c8b-d082-4476-ab70-226d6b6a85c0`: four decisions wait in its question box; two let work start at once.
4. rules-engine: (a) at a lapse, keep a later renewal that has a recorded payment (recommend keep); (b) correct wrong engine dates through a checked step (recommend yes).
5. (word-add-in: answered and closed.)
6. messaging: the reply box under a Message conversation sends a Message, or hide it (recommend send). Also: permanently delete its own marked test message on dev, or keep it (recommend delete; covered by the test-data rule, but the session confirms every permanent deletion with the owner; do not message it about this again).
7. Admin monitoring list `local_734d80f5-4971-40eb-881a-328cd02b2d29` (#4688, draft): six design questions, "yes to all six" is enough (recommend yes).
8. code-reuse: five sign-in checks by the owner; the first MSAL 5 release waits for them.
9. #4679 is merged (`c0e92d6734`); not approved by the owner, so do nothing: removing the control and its solution from dev, and dropping it from SpaarkeMaster (deletes it at customers; planned release). `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes).
10. accelerator-claude-r2: reopen the session (ai-consolidation needs its answer on the skill side of the rule list) and run L1 in Claude.
11. mcp-r2: go for its browser checks (019, 029, 039) and wrap-up 090.
12. Here: the add-ins' Email tab (`.md` file; remove a file during upload); Regenerate ribbon metadata ("later", do not ask). Optional: the two redirect URIs on the BFF's app registration.

13. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
14. uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: go to add two entries (read on the user's own rows) to the memberless Secure Record Owners role on dev, after IP's probe (recommend yes; needed before the first IP build).
Answered: IP's merge to master, "after build 102" (owner, reported by IP 2026-12-26). Answered since the last survey: rules-engine's ten lapse questions, code-reuse's two decisions, word-add-in's count, data-onboarding's import columns. Later, not now: docketing in intake needs a new request type (schema).

No nudge open (rre-414 merged #4696). CI session: #4701 waits for its checks, then it merges itself.

provisioning's #4670 (one step in `ci-router.yml`): no objection; it goes before ci-self-hosting's router changes.

Cut 1 is merged (#4681, `882c1c734a`): from it on a commit has THREE unit test shards (api-integration, api-ai-finance-external, rest), the nightly stays split. Cut 4 is merged (#4685, `c68cc3a86f`): script test jobs run on a PR only when their files change; master still runs all. Cut 2 is #4686 (merging at `b909508a71`, 2026-12-25): a cancelled or timed-out unit shard now fails Router ("re-run failed jobs" on that run), and the Office server test jobs are skipped when the main CI runs those tests; that skip is expected at the deploy gate. **Cut 3 is merged: #4691, `7feae22ec4` (2026-12-25).** Its manual proof run 51853598721 is good: status success at `7feae22ec4`, read here; three shards, 79,128 tests passed, one failed first and passed on the automatic retry (`AccessCacheFaultCachingTests` time-out case, #2036, fixed by #4700). The hourly run is proven too: 51857194993, success on `5825fb10d4` (22:45Z; its shard logs not read yet). Not seen live: a run with nothing to test, overlapping runs, a red run raising the alert. **A green status hides a retried failure: always read the shard logs for "Failed!"** until #4701 is merged and its description shows the retry count. From that commit on, master pushes run no unit shards: gate 3 needs a green Router AND the commit status `master-full-unit-tests` = success on the exact commit (commands in gate 3 of the BFF procedure; manual run about 25 minutes; a green run is not evidence; keep reading the shard logs). Commits merged before #4691 (`46dc6b0a68` is one) keep the old evidence: their push run's shards.

When the owner approves an Acme server update: the Direct message setup must exist there first (#4646, uac-r2); the commit must contain #4462, #4488, #4515, #4569; if it also holds #4680, Acme's add-ins go live with or before the server; tell word-add-in the commit and time.

## Later: self-hosted CI runners

ci-self-hosting-r1 `design.md` §6 (on master since #4545) lists what this role will own; its task 050 delivers the runbook.
