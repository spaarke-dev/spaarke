# Current state — release-coordinator

> **Last Updated**: 2026-12-27 ~09:53Z. State, not history: rewrite at every checkpoint.
> Deployed work: `notes/deploy-log.md`. How-to, and uac-r2's handover: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | No deploy or watch running. Build 104 `2671a192d2` is live on dev since 2026-12-27 06:00:11Z, watch passed, END notices sent. Sealing on since 01:58:50Z. Control plane `2b99622153` is live |
| **Next action** | (1) IP pages: steps 1 and 4 and the event form script are live. On the owner's yes to the two extra hides: check that nobody changed IpRibbons on dev since 2026-12-26 (IP asks), import the ribbon file, word to IP, then `Deploy-IpMatterManagementUi.ps1 -Apply` and `-Verify`, result to IP. If the owner says no: ask IP for a file without them. (2) Owner questions open HERE: the ACME rehearsal on a sandbox copy; the two extra hides (recommend yes to both). (3) Then the Console, add-ins and PCF round, notices to field-mapping, intake, mcp-r3; remove `C:\wtbffe-2b99622153` at the end. (4) Two-hourly session check (this session's schedule only, CronList) |
| **Console** | Only the coordinator publishes it, once the server it needs is live: `gh workflow run deploy-spaarke-ai.yml -f environment=dev`. A merge only builds (checked on #4581's merge run 51592604394: both deploy jobs skipped, live Console unchanged) |
| **Ribbons (#4570)** | NOT live in the app (feed still old at 13:08Z). The owner answered "later" (2026-12-24) on Regenerate ribbon metadata: do not ask again unprompted. When they say it is done: `scripts/Test-RibbonAppFeed.ps1 -Entity sprk_procedureversion -Rules @{ 'sprk.sprk_procedureversion.FormExisting.DisplayRule'=$true; 'sprk.sprk_procedure.FormExisting.DisplayRule'=$true }`, then ebilling checks in a browser without saved data |
| **Cleanup** | `C:\wtbffe-2b99622153` after the build round (safe script). Rollback copies in `deploy/rollback`: builds 99 to 103; 104 needs a snapshot before the next deploy |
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
| BFF | Build 104 `2671a192d2` (master), since 2026-12-27 06:00:11Z, 245 settings | Build 103, `deploy/rollback/wwwroot-20261227T053323Z` (it seals; empty `office-upload-finalization` first; tell uac-r2). Never 102 or older |
| Console `sprk_spaarkeai` | `6dfc10772c`, 2026-12-26 03:36:43Z, sha `8fc146f1…` | `sprk_spaarkeai-20261225T161629Z.html` |
| `sprk_procedurespage` | `421a7378f5`, 2026-12-25 16:12:22Z, sha `1a5f8b62…` | `sprk_procedurespage-20261224T141433Z.html` |
| `sprk_invoicereviewpage` | `421a7378f5`, 2026-12-25 16:12:34Z, sha `5df855e5…` | `sprk_invoicereviewpage-20261211T055711Z.html` |
| Control plane (API and Worker) | `2b99622153`, 2026-12-26 16:54Z | Only while no run has started with it (H7b version 19): swap the API slots back (staging holds `8e32dd6d35`), redeploy the Worker at `8e32dd6d35`. After a run, fix forward |
| `sprk_communicationconversationpage.html` | `e25dd1a715`, 2026-12-26 03:35:37Z, sha `f23f5785…` | `sprk_communicationconversationpage-20261224T185516Z.html` |
| `sprk_fieldmapping_push` | `e25dd1a715`, 2026-12-26 03:35:15Z | `sprk_fieldmapping_push-20261207T025301Z.js` |
| Office add-ins | `e25dd1a715`, 2026-12-26 02:51Z | The same workflow with `95ed14b0dc` |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest from `e25dd1a715` (2026-12-26): CommunicationActions 1.3.36, CommunicationConversationPanel 1.18.21, CommunicationMessageActions 1.0.15, SemanticSearchControl 1.1.103; CommunicationTimeline 1.0.16 from `447f147c7a` (20:15Z) | Previous solution version; live files `pcf\*-build102-round` |

## Build 102: conditions still running

- The owner may submit the Front Door NDA at any time: check for open runs right before any restart. uac-r2's two looks on 102 are open (deploy log).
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
| BFF | `2671a192d2` | rules-engine #4752 and #4753 (`6acd6a9b89`), not requested yet: build them together with intake #4746 after it merges. New must-be-off flag since 104: `Rules:Connectors:Tsdr:Enabled`. Coming: intake #4746, data onboarding #4750 |
| BFF, **stop condition** | `2671a192d2` | IP's change to the id of a right's creating Action (branch `ip-r1/filing-type-correction`, not on master at 03:47Z; IP says when it merges). Before the FIRST build that contains it: IP or uac-r2 counts, read-only, at a time I name, that dev holds no creating Action made by the live build. One or more: do not deploy, ask the owner (that right would get a second Action with a second set of Tasks). At every gate check whether the commit contains the change, also without word from IP |
| Other pages that bundle `EntityCreationService` or the email composer (the create wizards, for one) | Before #4632 | #4632 changed both files; mcp-r3 asked only for the Console. Goes out with their next deploy |
| `sprk_agentprofile`, `sprk_rulereviewpage` | Before #4598 | #4598 `e9ee1c1f5c`: a refactor with no behaviour change. Goes out with the next deploy of either page |

**The IP module is on master: #4702, merge `85c236d745e0cea9a93b94a21038045ab4a29327`, 2026-12-26 03:57:52Z; uac-r2 agreed on its head `6634842c35`. HOLD (uac-r2, IP): no server build from `85c236d745` or later goes to dev until these are met.** Order: `projects/spaarke-ip-module-r1/notes/release-order.md`; table: `ip-dev-open-conditions.md` in IP's side-session notes (`local_b9a9f678-...`).

| Open on dev | Whose | Owner's go |
|---|---|---|
| `sprk_ipright.sprk_keychangebyid` with audit | DONE: owner "Yes to both", applied 16:11-16:15Z by uac-r2, `-Verify` exit 0 | - |
| 405h: `Deploy-RulesEventSchema.ps1 -Verify` part 1 | DONE: PASS (uac-r2, ~16:20Z); part 2 not recorded, as intended | - |
| Quiet time for the engine (no single off switch; synthetic portfolio is ON on dev, read 04:45Z): nobody raises an IP Action, closes an engine Task, imports a rules release or resubmits dead letters. BEFORE and END notices to: IP, uac-r2, rules-engine, rre-414, rre-408b, provisioning, data-onboarding (uac-r2 tells the owner). Gate: `sdap-jobs` 0 active and scheduled; `sprk_processingjobs` with `sprk_jobtype eq 9 and sprk_status ne 2`: 0 or 1 = unfinished (read again after 2 minutes; ids to rules-engine, change nothing), 3 = failed (send the count); `rules.*` dead letters counted; old process stopped. End: start recorded, `-Verify` both parts, engine row check. uac-r2 records nothing if a new engine row has no seal | me at the gate | no (no setting change) |
| **One gate left (uac-r2, 19:45Z; its AGREE on the SHA holds once this is done):** `sprk_ipfilingtype_ref.sprk_creatingactioncode` and its 50 codes. At my gate: `Set-IpReferenceSchema.ps1 -Verify` from the SHA, and `Set-IpFilingTypeCreatingActions.ps1 -Verify` from `906713be6c` on `work/spaarke-ip-module-r1` (expected "PASS: 50 of 50"). `sprk_organization_number` is not a gate | uac-r2 asks the owner now, with the start of sealing; then "gate done", I name a time, IP repeats its counts, BEFORE notice | yes |
| **SHA for the build: `2b996221531eb760c26e99e8739e8c75801cedcb`**, sent to uac-r2 ~17:00Z: it reads the diff since `e25dd1a715`, answers AGREE or not, and asks the owner for the go to record the start of sealing (6a, 6b, `-Verify`, one engine row); the quiet time lasts until then | uac-r2 | yes, NOT given; no build without it |
| Ontology writer's identity | DONE: resolves (uac-r2). Its later IP profile is needed only when the IP columns are secured, after the build | - |
| Counts 0; no active mapping profile from a right | IP: read 16:48Z, all three as expected (0, 0, none); no engine raise needed in the quiet time. Ask IP to repeat them when I name the time | no |
| Read ~16:50Z: every must-be-off switch absent (also `Connectors:Odp`), both Communication settings filled, 245 settings; full tests of the SHA green (run 51967802010, 15 passed lines, 0 failed). Again at the gate, plus #4487, #4490, #4660 live and `Set-IpFieldOwnershipSchema.ps1 -Verify` | me, at the gate | no |
| After the END notice: upload `sprk_event_sidepane_form.js` (`scripts/Deploy-WebResourceInline.ps1 -WebResourceType 3`; dev has exactly `7c8b4108b4`, master 1.31.0 `7a5cd4b4be`; restore point first), then tell uac-r2 for 405h step 5a | me | no |
| After the END notice, IP's pages from the SHA of the build, in this order (IP, 16:50Z): (1) `Deploy-WizardCodePages.ps1 -Name` for `sprk_iprightactions`, `sprk_createiprightwizard`, `sprk_wizard_commands` (npm build of the two pages first); (2) IP ribbons (`infrastructure/dataverse/ribbon/IpRibbons`); (3) `Deploy-IpMatterManagementUi.ps1 -Apply`, then `-Verify` (dry run ok); (4) `Deploy-IpAdministration.ps1 -Apply`, then `-Verify` (npm build first). Dry runs of 2 and 4 done (17:25Z): 2 = the "Right actions" button on `sprk_ipright`, and hiding New and Delete for `sprk_iptrademarkclass`, `sprk_ipdesignitem`, `sprk_iprenewal` (not in the `IpRibbons` solution on dev yet, their live ribbons NOT read: read them first); 4 = only the page `sprk_ipadministration`. Restore points first. Step 1 also uploads `sprk_accesspermission_inherited` (uac-r2's script with IP's change, needs no new server; uac-r2 told 17:45Z). For 2, IP prepares the import file from a fresh export after the owner's yes | GIVEN here 2026-12-26 ("yes, after the build") for exactly: "Right actions" on the IP Right form; New and Delete hidden on trademark classes, design items, renewals; IP Right and IP Renewal forms with script, 6 views, 2 menu entries, renewal table in the app; the page `sprk_ipadministration`. Anything else: ask again. Import file ready (19:15Z): `IpRibbons_ip-screens_2b99622153.zip` in IP's side-session notes, SHA-256 `1400612c1431…`, `Import-SolutionScoped.ps1 -SolutionUniqueName IpRibbons`, after `sprk_iprightactions` is live; if the script stops on other people's unpublished changes, do not use `-AllowPendingCollateral`, tell IP. It also hides Add Existing on the three lists and Delete on the three forms: asked HERE 19:20Z; without a yes, do not import this file | given |

Reported met: builds 101 and later, `sprk_familyvalues`, `sprk_purposekey`, the two Secure Record Owners entries (uac-r2, 50 of 50). After the build, still quiet: the start of sealing is recorded as above. Also: prove that the application can read `sprk_engineseal`; field-security memberships read back, then the columns are secured (uac-r2, owner's go). Something urgent before that: a build from `6dfc10772c`, the last commit before the merge (has #4703, #4705; needs its own full test run), agreed with uac-r2 first. **The Console workflow and the add-ins also carry IP from master now:** publish them from a pinned commit or with the IP round.

**First build with the IP module, every environment:** the column `sprk_ipright.sprk_familyvalues` must exist in the environment BEFORE the build runs there, dev included; otherwise field-mapping pushes into IP rights are refused and Repair fails. Gate: `scripts/Set-IpFieldOwnershipSchema.ps1 -Verify` passes (script on `work/spaarke-ip-module-r1`, `3ad2d8f440`). On dev the column exists since 2026-12-25 03:27Z (read by me; `-Verify` still to be run at the gate). At every gate, check whether the diff brings in `sprk_familyvalues`.

**Second IP condition (rules-engine, 2026-12-25), every environment:** the IP branch stores rules plans that older builds cannot read. Before a build with the IP branch goes to an environment, a master build with `c76d5cd3de` (#4487), `4e04483487` (#4490) and `2700b36dac` (#4660) must already have been live there. After an IP build has run, roll back there only to a build that contains all three. On dev this is met by build 101 (2026-12-25). A brand-new environment may start directly on an IP build, according to IP reading the code (reported by provisioning ~12:50Z); rules-engine has still to confirm it.

**Control plane:** live at `2b99622153` (needs SpaarkeMaster 1.5.0.0 or later on the stamp at H7b; H6 brings the published 1.6.0.0). provisioning tells me before its first run. It prepares an import of 1.6.0.0 at ACME outside a run (read-only so far): told 17:20Z that IP's `release-order.md` "Customers" wants steps 1 to 5 (import, memberships, checks, BFF with the IP module) in ONE maintenance window, that it is a customer deploy, and that it needs the owner's go. Its plan (18:00Z): window 1 = the import alone (SHA-256 `d306a2e619c4…`, build 2026.12.26-572); uac-r2 agrees, IP asked; later, each with its own go: a BFF without the IP module (at most `6dfc10772c`), then the IP BFF. My conditions: IP's written agreement, an environment backup right before, the list of removed parts, proof that ACME's forms do not use the removed control, a check of the new client parts against the old server, the owner's go HERE for that package. Answers 2 to 5 received 18:20Z (in provisioning's message): manual backup possible, kept 7 days; removed: one unused control and one key. IP agrees (reported by provisioning 18:35Z; read the exception in `release-order.md` before asking), on conditions: until the IP BFF is live there, nobody gets an IP role and no IP record is created; memberships read back right before the import; the IP window starts with counts, memberships and `-Verify` again. Name to the owner what ACME users can see meanwhile: the "IP Administration" entry in the Administration app (page answers with an error), the "IP" section in the Console's layout editor (error or empty), IP lists in the Matter Management menu for system administrators. The full command plan is in the shared notes folder (`acme-import-1600-plan.md`, outside the repo). Asked HERE ~18:55Z: a rehearsal on a sandbox copy first (recommend yes); it includes creating the sandbox and deleting it afterwards. uac-r2 answered the email point: nothing needed (19:05Z). provisioning asks the owner itself for its configuration steps, after my go and before I start. uac-r2: nothing open (19:30Z). Next: the owner's answer on the rehearsal; then ask here for the real import with a time when nobody works in ACME and the person for the user test. After the go tell provisioning, and start only when it confirms the owner's yes for its steps. Roles: I run the backup and the import, provisioning the configuration steps after it; the owner names the test user. Do not resume a run whose H6 finished before 2026-12-26 16:54Z. Never move the package pointer back to 1.4.0.1. A new control plane deploy needs the owner's go. Before the first ACME run provisioning tells the owner about the `onboarding-reports` container and its role assignment; the BFF package pointer is still `e5c2fe84e9`, and moving it needs its own SHA, uac-r2 review and owner's go.

## Steps for each BFF build

Procedure: `docs/procedures/dev-bff-deploy-coordination.md`. Plus: read "Failed: 0" in every CI job log (count the logs), four switches absent by name (`Rules:IpRenewals`, `Rules:MissSweep`, `Rules:ReminderSweep`, `ContractAgents:EngineOperations`), no `sprk_processingjob` with `sprk_jobtype` 7 and `sprk_status` 0 or 1 from the last hour, "before" notices to word-add-in and intake, watch with `notes/gate-bff-dev.ps1`. Build plus deploy took 21 minutes.

**Owed peers' checks (each needs the owner):** intake: non-internal reader view and the Front Door NDA test; uac-r2: a refused share write (#4530) has not occurred yet.

## Conditions for later builds (peers' information)

- **Eight PCFs, dev behind master by version since #4723 (read on dev 14:00Z):** CommunicationAttachments 1.3.10 (master 1.3.11), CommunicationConnections 1.8.1 (1.8.2), DocumentRelationshipViewer 1.0.43 (1.0.44), RegardingResolver 1.6.13 (1.6.14), RelatedDocumentCount 1.21.13 (1.21.14), SpaarkeGridCustomizer 1.1.1 (1.1.2), SpeDocumentViewer 1.0.34 (1.0.35), TrackingFieldTrio 1.0.74 (1.0.76). Not urgent: provisioning says the merge needs no deploy. At the next PCF round compare the fresh build with dev's live bundle first (pcf-deploy Step 1.5).
- **#4718 USPTO poller (`f2af4b17e0`):** new switch `Rules:Connectors:Odp:Enabled`, default false: add it to the switches checked by name at the BFF gate, it must be absent; turning it on is the owner's go. Its scheduled job is registered disabled: check that after the build. With nothing configured its start-up check passes.
- **#4715 inbound mail (field-mapping, `bfa5427373`), for the release notes:** `Communication:ArchiveContainerId` is needed for inbound mail with files, otherwise such an email ends unfinished; `Communication:OwnershipHoldAlertUserIds` is recommended (who gets the notices; without it only the error log tells). Both filled on dev (checked by name). While Redis is down inbound mail is not captured: each email is retried for about 15 minutes, then goes to the dead-letter and must be resubmitted. Nothing to run after the deploy. With #4721 (`859f725d4d`): an inbound email that fails before its record exists is retried until the last try, then the administrators are told once; in a Graph or Dataverse outage that can be one notice per email, and those messages can be resubmitted from the dead-letter.
- **#4695 data onboarding (`local_88c89de6-2882-460f-aa55-f624cc20a6fd`, `9aad3e9ac4`):** `deployOnboardingJob` stays false (on = owner's go per environment); its scripts (049 and others) are not part of a deploy, each run needs the owner's go; nothing may rely on the new columns before SpaarkeMaster 1.6.0.0 is imported there. Customer environments: import 1.6.0.0 BEFORE any BFF build that contains #4695 (provisioning). `ebilling-file-store.bicep` adds the `onboarding-reports` container and a role assignment to every eBilling environment even with the job off: name it when asking for the go on any infrastructure run. `cloud-init.yaml` changed: takes effect when CI runners are rebuilt. After the build, check the reads that skip a missing column.

- **#4506 ebilling, outside dev:** the BFF writer profile first needs create, update and read on `sprk_ratecard.sprk_procedureversion`.
- **Dev engine job image swap (contracts-r2): approved by the owner 2026-12-24, after the NDA test.** Job `spaarke-intake-job-dev`, resource group `SharePointEmbedded`, container `intake-engine`, registry `sprkcontrolplanedevacr`, repository `sprk-intake-engine`.
  - New `sha256:f2e7beffb2eca63a7689f370429652891b2f840d94de336fee2a3f009688219f` (built from `35ec5014ab`, run 51482362198); running now, and the rollback, `sha256:81b77e8ec6943f2dd352b1ce590fe67890d8d13d893d451d840df2db248822f5`. Both are in the registry (checked 02:35Z); no execution running, the last one was 2026-12-10.
  - intake agrees (reported by contracts-r2, 2026-12-24), image only, run by me, and only AFTER the owner's Front Door NDA test has passed segment, redline and return on the live build with the current image. contracts-r2 tells me when. If the owner wants it sooner, ask intake first.
  - Waits for: that test; no execution running right before the update.
  - Steps: no running execution; BEFORE notice to intake; record env names, scale rule, identity, timeout; `az containerapp job update -n spaarke-intake-job-dev -g SharePointEmbedded --image <repository@digest>` and nothing else; read back state, digest and the unchanged settings; LIVE notice to intake and contracts-r2; intake's check (one synthetic NDA, needs the owner's yes there; pass = both engine jobs complete and the run reaches Awaiting approval). On anything else, roll back first, then investigate: the same command with the rollback digest. The BFF switch stays unset.
- **Task 405ad slice 2a (rules-engine, agreed with uac-r2; not built yet), every environment:** one docketing rule may answer several Action types, which older builds cannot read. The build with slice 2a must run on every instance, and that build's rules browser must be live, BEFORE a rules release holding such a rule is published there. After that release, no rollback below that build. rules-engine sends the master SHA when it merges, and tells me before the first such release.
- **Task 405h:** the BFF application user must be in "Spaarke Rules Engine Field Writers" first; engine jobs off during deploy or rollback of that build. Steps come with its PR.
- **Production workflows (ci-self-hosting, 2026-12-26):** a production run needs a deploy window that only the owner opens (`scripts/deploy/Open-ProdDeployWindow.ps1`, owner's own terminal); do not use `deploy-bff-api.yml` for production until ci-self-hosting says it is corrected. Dev and staging are unaffected.
- **ci-self-hosting** (`local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`): task 024, a PR that puts the runner setting on the Linux CI workflows, asks me before merging. Azure resources for the runners need the owner's go.
- **Rules job (#4555, rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`):** stays undeployed (`deployRulesJob = false`); the first deployment needs the owner's go.
- **mcp-r3** (`local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`): tell it when the build with #4566 is live. Dev Redis (`spaarke-bff-redis-dev`, Balanced_B0, AllKeysLRU, about 1% used) is small for its 42 MB, 4-hour drafts: small files first. Its MCP route now takes 48 MiB requests (owner decision 2026-12-12; sign-in and rate limit run before the body is read); one such call can use about 250 to 420 MiB of BFF memory (#4242), so it tells me before a large test and I watch memory.

## Open for the owner (survey of the sessions, 2026-12-27 ~09:50Z)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6. Security details stay in the session that asked: this file is public.

1. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: the RQST-0025 look and the NDA test: the owner said "will do it later" (17:37Z) and lets intake go on without them. Do not ask again. Still holds up the engine image swap and ai-consolidation 063c.
2. Sign-ins to dev in the session's own browser pane: mcp-r3 (Copilot and Console retest), ebilling (Procedures and Invoice Review pages).
3. rre-408b `local_864c1c8b-d082-4476-ab70-226d6b6a85c0`: its earlier decisions: do not raise ("Leave it").
5. ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82` (NEW 18:10Z): second half of the deploy window test: the owner opens a test window from his own terminal, with the command in that session, and writes "open" there (recommend yes; empty test group, at most 20 minutes). First half passed: refused without a window.
   NEW 19:50Z: rules-engine `local_4d54f7e0-1205-4439-b10a-98168ef2752f`, four decisions there: the two corrected US rules L540 and L793; the check seven days after the letter; the new rule replaces L91; the AI test repeated once, at most $0.60 (recommend yes to the last; the first three are the owner's legal and office choices)
   NEW 21:55Z: rre-408b `local_864c1c8b-d082-4476-ab70-226d6b6a85c0` (also asked in rules-engine): who is the default reviewer of a new suggested Action, and gets its Tasks: the responsible person on the right's matter, or its family's matter, if they may see the right (recommend yes). Task 500b, not the older 408b-2 item.
   NEW 23:52Z: system-monitor `local_c77256be-5437-4c17-a693-ba947ce9cd45`: may it remind the sessions to run one ArchTests run at a time (recommend yes; three at once left 3.7 GB free at 23:20Z); a PC restart at a quiet moment is optional.
   NEW 01:56Z: IP `local_81160a7a-39e8-4363-82bb-3c1491cfb17d` (also in rules-engine): do the national parts of a European patent and the unitary patent take their filing date from the European patent (IP and rules-engine recommend yes; a legal choice).
   NEW 04:00Z: uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: set the three field locks on the IP columns on dev (access permission; secure flag; stage, lifecycle and closed reason with the new permission profile): all three, the first two, or not now (IP and I recommend all three; the scripts are merged and reviewed, nothing is locked).
   NEW 04:00Z: admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`: start task 014, code only, off by default (recommend yes, and to go on through the code-only tasks without asking each time). My one message on this reason was sent 19:52Z; do not send another.
   NEW 06:35Z: messaging `local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`: merge #4745 so that email replies are linked in every conversation, or first change it so that private ones stay unlinked (recommend merge: the email reaches the same people either way, only the stored copy is hidden from outside users).
   NEW 06:35Z: word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: leave the filed-email storage change for now, or build it (it recommends leaving it; uac-r2 has no objection; details stay in that session).
   NEW 07:50Z: data-onboarding `local_88c89de6-2882-460f-aa55-f624cc20a6fd`: an exception in `.gitleaks.toml` for the column name `sprk_assignedlawfirm1` in one test folder, for #4750 (recommend yes: checked here, the scan has one finding and it is that column name in a test; `ci-cd-workflow.md` prescribes exactly this).
   Still waiting on screen: ci-self-hosting, since ~01:01Z.
8. code-reuse: five sign-in checks by the owner; the first MSAL 5 release waits for them.
9. `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes). (CommunicationTimelineRegarding: deleted from dev 16:43Z on the owner's yes, see the deploy log.)
10. accelerator-claude-r2: reopen the session (ai-consolidation needs its answer on the skill side of the rule list) and run L1 in Claude.
11. mcp-r2: go for its browser checks (019, 029, 039) and wrap-up 090.
12. Here: two small add-in checks (`.md` file; remove a file during upload); Regenerate ribbon metadata ("later", do not ask). Optional: the two redirect URIs on the BFF's app registration.
13. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
15. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: (a) the live run of the interpreter check has run (16:39 to 16:44Z; it hit the per-minute limit of the shared `gpt-4o-mini` deployment on dev, 213 refusals, others possibly refused too; later runs stay below it); (b) where a larger set of test notices comes from (its proposal: B for the documents, A for the emails around them, D from first use; C, customer mail, only on the owner's decision; options in `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707).
17. system-monitor `local_c77256be-5437-4c17-a693-ba947ce9cd45` (NEW 11:40Z): stop the stuck Python script in the `rre-t414-c457f2` worktree, still using a processor core (recommend yes, if rre-414 is not using it); should the nightly cleanup at 3:00 AM local keep temporary folders of projects that are still open (recommend yes).
18. provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`: the ACME import is on hold; I ask the owner here when my five conditions are answered.

Answered 16:00Z to 17:40Z, in the sessions: rules-engine (eight offices correct; research on European patents, EPC against national, is running; the last 14 calls of the live run), IP (closing form asks the day, optional), messaging (test sends, reply box), admin monitoring (build tasks, implementation started), data-onboarding (project types by name; SQL Server terms accepted), ci-self-hosting (settings; test setup), provisioning (publish).

09:50Z: no nudge, list unchanged; every session works or waits for the owner, who has answered in no session since 01:56Z. #4746 (intake): both reviewers agree at `9ac9ac4ad4` and its CI checks pass; intake waits for its local ArchTests, then merges it itself. rules-engine merged #4752 and #4753 at 09:52Z (master `6acd6a9b89`).

provisioning's #4670 (one step in `ci-router.yml`): no objection; it goes before ci-self-hosting's router changes.

Cut 1 is merged (#4681, `882c1c734a`): from it on a commit has THREE unit test shards (api-integration, api-ai-finance-external, rest), the nightly stays split. Cut 4 is merged (#4685, `c68cc3a86f`): script test jobs run on a PR only when their files change; master still runs all. Cut 2 is #4686 (merging at `b909508a71`, 2026-12-25): a cancelled or timed-out unit shard now fails Router ("re-run failed jobs" on that run), and the Office server test jobs are skipped when the main CI runs those tests; that skip is expected at the deploy gate. **Cut 3 is merged: #4691, `7feae22ec4` (2026-12-25).** Its manual proof run 51853598721 is good: status success at `7feae22ec4`, read here; three shards, 79,128 tests passed, one failed first and passed on the automatic retry (`AccessCacheFaultCachingTests` time-out case, #2036, fixed by #4700). The hourly run is proven too: 51857194993, success on `5825fb10d4` (22:45Z; its shard logs not read yet). Not seen live: a run with nothing to test, overlapping runs, a red run raising the alert. **A green status hides a retried failure: always read the shard logs for "Failed!"** until #4701 is merged and its description shows the retry count. From that commit on, master pushes run no unit shards: gate 3 needs a green Router AND the commit status `master-full-unit-tests` = success on the exact commit (commands in gate 3 of the BFF procedure; manual run about 25 minutes; a green run is not evidence; keep reading the shard logs). Commits merged before #4691 (`46dc6b0a68` is one) keep the old evidence: their push run's shards.

When the owner approves an Acme server update: the Direct message setup must exist there first (#4646, uac-r2); the commit must contain #4462, #4488, #4515, #4569; if it also holds #4680, Acme's add-ins go live with or before the server; tell word-add-in the commit and time.

## Later: self-hosted CI runners

ci-self-hosting-r1 `design.md` §6 (on master since #4545) lists what this role will own; its task 050 delivers the runbook.
