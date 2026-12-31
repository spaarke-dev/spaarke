# Conditions in force for later deploys

> Moved here from `current-task.md` on 2026-12-28 (last long version: commit `cd0ba2a0c8`). Read it at every BFF gate and before any SpaarkeMaster, ACME, engine image or control plane step. Remove a condition when it is met.

## Switches that stay absent or off (check by name at every BFF gate)

- **Exception since 2026-12-30 18:31Z:** `SystemAlerts:Enabled` is TRUE on dev only (owner). Every other environment stays off; `SystemAlerts:AdministratorTeamId` and `SystemAlerts:AzureResourceGroupId` stay unset everywhere, each needs its own yes, and so does giving anyone the role. Rows stay out of git, issues and PRs, except counts and codes.

`IntakePipeline:Doors:Copilot` (from #5032 on), `OnboardingAdmin:JobResourceId` and `OnboardingAdmin:MigrationApplicationUserId` (from #5049 on; setting them is a live step through uac-r2 on the owner's go, after the three fallback-team columns exist) (from #5034 on), `Rules:IpRenewals:Enabled`, `Rules:MissSweep:Enabled`, `Rules:ReminderSweep:Enabled`, `Rules:Interpreter:Enabled`, `Rules:Connectors:Odp:Enabled`, `Rules:Connectors:Tsdr:Enabled`, `Rules:DocketCandidates:Enabled`, `IntakePipeline:Doors:Email`, `IntakePipeline:Doors:JobBSuggest`, `Communication:FiledEmailContainerSince`. Scheduled job `rules-candidate-resume` and the poller jobs stay disabled. Leave unchanged: `Rules:Extraction:Enabled`, `Rules:OfficeNotice:Enabled`, `Rules:Facts:IpAdapterEnabled` (all absent), `Rules:Facts:SyntheticPortfolio:Enabled` (true). 246 settings on dev: `ContractAgents__EngineOperations__Enabled` is true on dev since 2026-12-29 17:32Z (owner's go); in every other environment it stays absent without the owner's own go.

Before `Rules:DocketCandidates:Enabled` is ever switched on in an environment: its Console must contain #4810 (`9e3b69b9e8`, merged 2026-12-28, client only; goes with the next Console publish).

From the first build with #4809 (`32ccf61ab0`, data-onboarding, 2026-12-28; not in 107): no schema step needed. Without the three new `sprk_importbatch` columns its approve, fallback-team, owner-answer and person-answer routes answer 503: expected. Keep `deployOnboardingJob` false; the columns need the owner's go.

IP PCT work: the job type is on dev since 2026-12-28 (see "Schema steps on dev by uac-r2" at the end); every other environment needs it before the build.

## Rollback floor on dev

Never 102 or older (sealing since 2026-12-27 01:58:50Z). From 106 on: 105; 104 only if 105 itself is the problem and `sprk_event` has 0 rows with `sprk_source` 5 and 0 with `sprk_eventtypecode` 'SYS.DOCKET_CANDIDATE'. After a rules release with the new renewal conditions: nothing below 105 (rules-engine tells me BEFORE it). Before a rollback let `office-upload-finalization` and the `CommunicationPostSend` jobs run empty; if urgent, do not wait, note the time and tell uac-r2 and messaging. Tell uac-r2, intake, rules-engine.

## Stop condition (IP's creating Action id)

IP's change to the id of a right's creating Action (branch `ip-r1/filing-type-correction`, not on master at 03:47Z; IP says when it merges). Before the FIRST build that contains it: IP or uac-r2 counts, read-only, at a time I name, that dev holds no creating Action made by the live build. One or more: do not deploy, ask the owner (that right would get a second Action with a second set of Tasks). At every gate check whether the commit contains the change, also without word from IP

## Before any SpaarkeMaster import or release

- HOLD on cutting a release from master (since `8a1fcac69b`): see "docket candidate store" below. Dev read 2026-12-28: `sprk_candidatepayload` exists, not secured; `sprk_candidatefinished` missing.
- Field-secured on dev: `sprk_accesspermission`, `sprk_issecure` on `sprk_ipright` and `sprk_ipfamily`; `sprk_stageid`, `sprk_lifecycle`, `sprk_closedreasonid` on `sprk_ipright`. NEVER import an older SpaarkeMaster, or any package with these columns, on dev.
- Change tracking must agree between dev and source: `sprk_CommunicationChannelRef` (messaging), `sprk_billingexport`, `sprk_ebillingsetting`, `sprk_invoiceapproval`, `sprk_invoicecorrection`, `sprk_invoicesubmission`, `sprk_ratecard`, `sprk_ratecardrate` (ebilling), `sprk_systemalert` (admin monitoring). `sprk_iprenewal` corrected in the source by #4795.
- A release packs master's source only; `Export-SpaarkeMasterSource.ps1` is not needed. The upgrade took 67.5 minutes: `--max-async-wait-time 180`, the server's status decides, never start twice.

## Every environment

**First build with the IP module, every environment:** the column `sprk_ipright.sprk_familyvalues` must exist in the environment BEFORE the build runs there, dev included; otherwise field-mapping pushes into IP rights are refused and Repair fails. Gate: `scripts/Set-IpFieldOwnershipSchema.ps1 -Verify` passes (script on `work/spaarke-ip-module-r1`, `3ad2d8f440`). On dev the column exists since 2026-12-25 03:27Z (read by me; `-Verify` still to be run at the gate). At every gate, check whether the diff brings in `sprk_familyvalues`.

**Second IP condition (rules-engine, 2026-12-25), every environment:** the IP branch stores rules plans that older builds cannot read. Before a build with the IP branch goes to an environment, a master build with `c76d5cd3de` (#4487), `4e04483487` (#4490) and `2700b36dac` (#4660) must already have been live there. After an IP build has run, roll back there only to a build that contains all three. On dev this is met by build 101 (2026-12-25). A brand-new environment may start directly on an IP build, according to IP reading the code (reported by provisioning ~12:50Z); rules-engine has still to confirm it.

When the owner approves an Acme server update: the Direct message setup must exist there first (#4646, uac-r2); the commit must contain #4462, #4488, #4515, #4569; if it also holds #4680, Acme's add-ins go live with or before the server; tell word-add-in the commit and time.

**Control plane:** live at `2b99622153` (needs SpaarkeMaster 1.5.0.0 or later on the stamp at H7b; H6 brings the published 1.6.0.0). provisioning tells me before its first run. It prepares an import of 1.6.0.0 at ACME outside a run (read-only so far): told 17:20Z that IP's `release-order.md` "Customers" wants steps 1 to 5 (import, memberships, checks, BFF with the IP module) in ONE maintenance window, that it is a customer deploy, and that it needs the owner's go. Its plan (18:00Z): window 1 = the import alone (SHA-256 `d306a2e619c4…`, build 2026.12.26-572); uac-r2 agrees, IP asked; later, each with its own go: a BFF without the IP module (at most `6dfc10772c`), then the IP BFF. My conditions: IP's written agreement, an environment backup right before, the list of removed parts, proof that ACME's forms do not use the removed control, a check of the new client parts against the old server, the owner's go HERE for that package. Answers 2 to 5 received 18:20Z (in provisioning's message): manual backup possible, kept 7 days; removed: one unused control and one key. IP agrees (reported by provisioning 18:35Z; read the exception in `release-order.md` before asking), on conditions: until the IP BFF is live there, nobody gets an IP role and no IP record is created; memberships read back right before the import; the IP window starts with counts, memberships and `-Verify` again. Name to the owner what ACME users can see meanwhile: the "IP Administration" entry in the Administration app (page answers with an error), the "IP" section in the Console's layout editor (error or empty), IP lists in the Matter Management menu for system administrators. The full command plan is in the shared notes folder (`acme-import-1600-plan.md`, outside the repo). Asked HERE ~18:55Z: a rehearsal on a sandbox copy first (recommend yes); it includes creating the sandbox and deleting it afterwards. uac-r2 answered the email point: nothing needed (19:05Z). provisioning asks the owner itself for its configuration steps, after my go and before I start. uac-r2: nothing open (19:30Z). Next: the owner's answer on the rehearsal; then ask here for the real import with a time when nobody works in ACME and the person for the user test. After the go tell provisioning, and start only when it confirms the owner's yes for its steps. Roles: I run the backup and the import, provisioning the configuration steps after it; the owner names the test user. Do not resume a run whose H6 finished before 2026-12-26 16:54Z. Never move the package pointer back to 1.4.0.1. A new control plane deploy needs the owner's go. Before the first ACME run provisioning tells the owner about the `onboarding-reports` container and its role assignment; the BFF package pointer is still `e5c2fe84e9`, and moving it needs its own SHA, uac-r2 review and owner's go.

## By change (peers' information)

- **rre-408b, task 500b (docket candidate store, merged 2026-12-27 15:47:17Z, `8a1fcac69b`):** `Rules:DocketCandidates:Enabled` stays absent everywhere (own owner's go per environment, conditions not met); check it by name from the build that contains it. The scheduled job `rules-candidate-resume` stays disabled. No schema step belongs to the build; the columns `sprk_candidatefinished` and `sprk_candidatepayload` on `sprk_event` go into no SpaarkeMaster release before their own step on dev is done and checked. **HOLD, IN FORCE since that merge: no SpaarkeMaster release is cut from master** until rre-408b says the dev column step is checked (it needs the owner's yes, which uac-r2 asks for, not given yet; provisioning, which cuts the releases, was told the hold is in force). BFF deploys are not affected.
- **#4718 USPTO poller (`f2af4b17e0`):** new switch `Rules:Connectors:Odp:Enabled`, default false: add it to the switches checked by name at the BFF gate, it must be absent; turning it on is the owner's go. Its scheduled job is registered disabled: check that after the build. With nothing configured its start-up check passes.
- **#4715 inbound mail (field-mapping, `bfa5427373`), for the release notes:** `Communication:ArchiveContainerId` is needed for inbound mail with files, otherwise such an email ends unfinished; `Communication:OwnershipHoldAlertUserIds` is recommended (who gets the notices; without it only the error log tells). Both filled on dev (checked by name). While Redis is down inbound mail is not captured: each email is retried for about 15 minutes, then goes to the dead-letter and must be resubmitted. Nothing to run after the deploy. With #4721 (`859f725d4d`): an inbound email that fails before its record exists is retried until the last try, then the administrators are told once; in a Graph or Dataverse outage that can be one notice per email, and those messages can be resubmitted from the dead-letter.
- **#4695 data onboarding (`local_88c89de6-2882-460f-aa55-f624cc20a6fd`, `9aad3e9ac4`):** `deployOnboardingJob` stays false (on = owner's go per environment); its scripts (049 and others) are not part of a deploy, each run needs the owner's go; nothing may rely on the new columns before SpaarkeMaster 1.6.0.0 is imported there. Customer environments: import 1.6.0.0 BEFORE any BFF build that contains #4695 (provisioning). `ebilling-file-store.bicep` adds the `onboarding-reports` container and a role assignment to every eBilling environment even with the job off: name it when asking for the go on any infrastructure run. `cloud-init.yaml` changed: takes effect when CI runners are rebuilt. After the build, check the reads that skip a missing column.

- **#4506 ebilling, outside dev:** the BFF writer profile first needs create, update and read on `sprk_ratecard.sprk_procedureversion`.
- **Dev engine job image:** swapped 2026-12-29 (deploy log, with the rollback digest).
- **Task 405ad slice 2a (rules-engine, agreed with uac-r2; not built yet), every environment:** one docketing rule may answer several Action types, which older builds cannot read. The build with slice 2a must run on every instance, and that build's rules browser must be live, BEFORE a rules release holding such a rule is published there. After that release, no rollback below that build. rules-engine sends the master SHA when it merges, and tells me before the first such release.
- **Task 405h:** the BFF application user must be in "Spaarke Rules Engine Field Writers" first; engine jobs off during deploy or rollback of that build. Steps come with its PR.
- **Production workflows (ci-self-hosting, 2026-12-26):** a production run needs a deploy window that only the owner opens (`scripts/deploy/Open-ProdDeployWindow.ps1`, owner's own terminal); do not use `deploy-bff-api.yml` for production until ci-self-hosting says it is corrected. Dev and staging are unaffected.
- **ci-self-hosting** (`local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`): task 024, a PR that puts the runner setting on the Linux CI workflows, asks me before merging. Azure resources for the runners need the owner's go.
- **Rules job (#4555, rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`):** stays undeployed (`deployRulesJob = false`); the first deployment needs the owner's go.
- **mcp-r3** (`local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`): tell it when the build with #4566 is live. Dev Redis (`spaarke-bff-redis-dev`, Balanced_B0, AllKeysLRU, about 1% used) is small for its 42 MB, 4-hour drafts: small files first. Its MCP route now takes 48 MiB requests (owner decision 2026-12-12; sign-in and rate limit run before the body is read); one such call can use about 250 to 420 MiB of BFF memory (#4242), so it tells me before a large test and I watch memory.

## CI gate

Cut 1 is merged (#4681, `882c1c734a`): from it on a commit has THREE unit test shards (api-integration, api-ai-finance-external, rest), the nightly stays split. Cut 4 is merged (#4685, `c68cc3a86f`): script test jobs run on a PR only when their files change; master still runs all. Cut 2 is #4686 (merging at `b909508a71`, 2026-12-25): a cancelled or timed-out unit shard now fails Router ("re-run failed jobs" on that run), and the Office server test jobs are skipped when the main CI runs those tests; that skip is expected at the deploy gate. **Cut 3 is merged: #4691, `7feae22ec4` (2026-12-25).** Its manual proof run 51853598721 is good: status success at `7feae22ec4`, read here; three shards, 79,128 tests passed, one failed first and passed on the automatic retry (`AccessCacheFaultCachingTests` time-out case, #2036, fixed by #4700). The hourly run is proven too: 51857194993, success on `5825fb10d4` (22:45Z; its shard logs not read yet). Not seen live: a run with nothing to test, overlapping runs, a red run raising the alert. **A green status hides a retried failure: always read the shard logs for "Failed!"** until #4701 is merged and its description shows the retry count. From that commit on, master pushes run no unit shards: gate 3 needs a green Router AND the commit status `master-full-unit-tests` = success on the exact commit (commands in gate 3 of the BFF procedure; manual run about 25 minutes; a green run is not evidence; keep reading the shard logs). Commits merged before #4691 (`46dc6b0a68` is one) keep the old evidence: their push run's shards.

Arch Tests run in three parts since #4777 (`ad7b18224b`, limit 25 minutes): tell ci-self-hosting if a part takes over 18. Not every page follows a merge: #4632 changed `EntityCreationService` and the email composer (goes out with the create wizards' next deploy); #4598 is in `sprk_agentprofile` and `sprk_rulereviewpage` at their next deploy. Office add-ins: `gh workflow run deploy-office-addins.yml -f commit_sha=<full SHA on master>`, without `--ref`; compare the artifact with the live site first.

## Rollback to 107 or older after data-onboarding's columns (its answer, 2026-12-28)

From the moment the three new `sprk_importbatch` columns are on dev (its task 049 live step, on the owner's go), 107 (`c439983a87`) and older are NOT a safe step back for onboarding: a batch may hold a fallback team that 107 neither reads nor compares. Ask data-onboarding first. It says when the step is planned. Before the columns: 107 is safe.

## Schema steps on dev by uac-r2 (reported 2026-12-28 ~17:28Z, on the owner's go in its session)

- **`sprk_event`:** `sprk_candidatepayload` and `sprk_candidatefinished` are there and field-secured, `-Verify` passed. Imports and schema steps on `sprk_event` may run again. **The SpaarkeMaster hold (#4760) is LIFTED** (rules-engine, 2026-12-28 ~17:33Z, after uac-r2's `-Verify` and rre-408b's comparison) for a release BUILT FROM THE SOURCE at `063d8d31ee` or later. No go for a release. Only the description of `sprk_candidatepayload` is still the old text on dev; the source is right, uac-r2 asks the owner for the change. **Until then no export of `sprk_event` from dev over the source.**
- **Timeline widget before the server (rre-414, 2026-12-29):** the first server build with IP's branch (`aa6224cca5` or later on `work/spaarke-ip-module-r1`) needs the docketing timeline widget (`Spaarke.AI.Widgets`, in the Console bundle) deployed before it or together with it: that server writes a new note "No renewal rule found", which an older widget titles "Note". Before a rules release with the new renewal rules is used in an environment, its server must be able to read them, and no later step back below that server: `projects/spaarke-rules-engine-r1/notes/task-405am-s8.md` on that branch, "Condition for a rules release".
- **Job type 10 "IP facts changed"** is on dev's background job table: a build with IP's code (`4944b52dd7` or later) no longer waits for it ON DEV. In every other environment, ACME included, it comes first. `Ip:PctFilingDateCorrection` stays off: check it by name at every gate. IP's other stop condition (creating Action id) stands.
- **ebilling #4482** (nine columns, a lock on Procedure, Procedure version and rate card): DONE on dev 2026-12-28 20:46Z (columns and locks verified; #4841 agreed by uac-r2 at `bee54bdf68`). It also locks `sprk_procedureversion.sprk_publishedon`. #4841 merges only after the step and ebilling's publish test on 108. **No build with #4841 to any environment that lacks the nine columns, ACME included.** No build that writes those columns goes to dev before uac-r2 says the step is done and checked.

## Docket interpreter thresholds (rre-414, 2026-12-28; #4774 condition 8)

At every BFF gate, any environment: if `Rules:Interpreter:HighThresholds` has a value there, the build goes only when the workflow "Interpreter eval CI" is green on that exact commit (start it by hand if it did not run); otherwise the threshold is taken out first. That is a setting change: the owner's go. No threshold exists today (dev has no `Rules:Interpreter` setting, names read 16:58Z); rre-414 tells me before the first one is proposed. Until then every `Rules:Interpreter:*` name stays absent, `CalibratedModel` and `CalibratedActionVersion` too.

- **Known in every dev watch (uac-r2, 2026-12-28):** HTTP 400 on a read of `sprk_externalrecordaccesses`, 14 to 32 a day: a lookup column is not on dev yet (issue #4183; its script needs the owner's go, uac-r2 asks). Handled by the code; not a fault of a build.
- **Onboarding job, every environment (data-onboarding, 2026-12-28):** before the job is deployed anywhere, a server build containing #4852 (`0a8d645cbe`) must be live there: the server reads the validation report under a new blob name. The job is off everywhere today; `deployOnboardingJob` stays false.
- **`sprk_event` export from dev is free again** (2026-12-29 ~00:30Z): uac-r2 corrected the description of `sprk_candidatepayload` on dev on the owner's yes and published the table; I compared it with master's `Entity.xml`: equal. This replaces the "no export" wording above.

## Docketing as a workspace (rre-601's hand-over, 2026-12-29)

Publish `ae92ff8e48` or later. No server, schema or settings change.

1. Console: `Deploy-SpaarkeAi.ps1`, as usual.
2. Only with the owner's yes, directly after 1: `scripts/Deploy-SystemWorkspaceLayouts.ps1 -WhatIf` must show one new row, "Docketing", and skip the rest. Anything else (another row, a new column): stop, tell rre-601. Then the same without `-WhatIf`. Never `-Force` (it overwrites existing system rows).

The look, in a real Console on dev, light and dark; look only (no confirm, correct, dismiss or change) except item 7:

1. No Docketing button in the workspace header.
2. "Docketing" is in the workspace list, opens as an ordinary tab, one scroll bar, no empty strip, also in a low window.
3. Notices opens first; a number only when the list was read; a failed read shows a message and no number.
4. Suggested Actions shows the queue, or says plainly that it is switched off.
5. Keyboard alone: open the workspace, change between the views, open a notice's target, open a suggestion, go Back; focus always visible and back on the row.
6. No record name where the target can't be opened, only a plain sentence. "Date passed", never "Missed".
7. Only with Suggested Actions on, and only on a suggestion the tester made and marked as a test: type a correction, change tab, come back (card open with the text), save, recorded once.

uac-r2's condition before `Rules:DocketCandidates:Enabled` goes on anywhere. With the switch off on dev, item 7 cannot be done and stays open.

## Reopened chat sessions (#4884, ai-consolidation, 2026-12-29)

First server build containing `58a80c01f2`, every environment:

1. Server and Console from the same master commit, in one window. Order, agreed by ai-consolidation and uac-r2 2026-12-29: the CONSOLE FIRST, then the server directly after it (today's Console with the new server brings closed draft tabs back until a reload; no access problem).
2. Old and new server instances never serve at the same time; one instance, no scale-out during the swap. More than one instance needs a change in the session store first (PR text).
3. Before, a MUST: people save open Compose drafts AS DOCUMENTS (old autosaves are not shown after the reload; treat them as lost), and nobody works in the Console between the two steps (minutes), above all no chat messages. After the server is live: EVERYONE reloads the Console, also pages opened before the deploy; the access checks start only then. Announcement, in uac-r2's words: "save open Compose drafts AS DOCUMENTS before the update"; text only autosaved in the browser is not shown any more after it. The owner knows the time beforehand.
4. No new setting, column, package or role.
5. The Docketing Console goes out on its own first, from `ae92ff8e48` (before #4884, so no draft is affected), when the owner says yes. Then this window.
6. Way back: prefer a fix forward. Server only, new Console stays; uac-r2's agreement first unless dev is down; people save Compose text as documents first. The Console is not put back. If dev is down: go back at once and tell uac-r2 directly after. Going up again afterwards is a new question to uac-r2, with the time dev was on the old build. Agreed for dev only; an environment with customer data needs uac-r2's own answer for each step. Read the full answer before any rollback: `release-coordinator-4884-rollback.md` in the shared notes folder outside the repo.
7. After it: tell ai-consolidation the build number and time; it runs the access checks in a browser and reports to uac-r2.
8. uac-r2: not a condition for ACME; its AGREE is still needed on the exact SHA of the build.

## First master SHA with IP's branch: `973580ff5cac4eaa90a46df67703cc8f29723f4b` (#4888, merged 2026-12-29 18:16Z): NOT deployable to dev until all of these hold

Applies to every later master SHA too, whatever project asks for the build. The last SHA without it is `58bd8d462b` (#4890). Build 111 (`a8c6a2a492`) does not contain it. Full list: `projects/spaarke-ip-module-r1/notes/release-order.md` on master; read it again when the build is planned (also: reinstatement Decision Records 0, no field-mapping profile from `sprk_ipright`, `sprk_purposekey` exists, the writer's identity resolves).

1. Job type 10: done on dev (2026-12-28). Every other environment needs it before its first build with this code.
2. Name IP a time for the build. Right before it IP counts, read-only, the creating Actions with an old id on dev and sends the result to me and uac-r2. Above 0: no deploy, IP asks the owner.
3. IP's gate 10: done on dev (IP, 2026-12-29: 50 of 50 filing types have their code, checked read-only).
4. The seal column readable by the server, as before; 0 IP rights, renewals and engine rows, or tell rules-engine first.
5. Off or absent by name: `Rules:Interpreter:*`, `Rules:IpRenewals:Enabled`, `Rules:MissSweep:Enabled`, `Rules:ReminderSweep:Enabled`, `Rules:DocketCandidates:Enabled`, `Rules:Connectors:Odp:Enabled`, `Rules:Connectors:Tsdr:Enabled`, `Ip:PctFilingDateCorrection:Enabled`; its job `ip-facts-changed` disabled.
6. EventDetailSidePane, the Console, `sprk_createiprightwizard` and `sprk_iprightactions` in the same window as the server, from the same SHA; the two IP pages and the Console not before it. IP sends the full page list and its safe rollback builds when the SHA is named. Order of IP's own screens: ask IP.
7. No rules release or import without telling rules-engine first.
8. Rollback from the first build with this code (rules-engine and rre-408b, 2026-12-29, read from the source up to `482ccab81a`, never run): only to 111 `a8c6a2a492`, nothing older, and only while ALL of this holds, counted read-only right before: (a) 0 IP rights, families, renewals and creating Actions made by the new build; (b) 0 `sprk_event` rows with `sprk_source` = 5 and 0 with a value in `sprk_engineseal`; (c) 0 `sprk_processingjob` rows of job type 9 or 10 written since the build went live; (d) no waiting or dead-lettered `rules.evaluate`, `rules.recalculate`, `rules.reminder` message; (e) every rules switch and `Ip:PctFilingDateCorrection` off and never on since then; (f) no rules release or import since then; (g) EventDetailSidePane and the Console go back together with the server to what was live beside 111 (save both first; the Console beside 111 is `58a80c01f2`, so this does not break #4884). One not met: don't step back, ask rules-engine. Before the build: send rules-engine the exact SHA to check again, and ask IP and uac-r2 for their own rollback conditions.
9. After the build, each on the owner's own go and not part of it: the column locks for the base dates and for type and parent, the role change, the form script, the ribbon. Once those locks are on, a rollback to a build without this code needs `-Revert` of BOTH lock targets first.

## Damaged AI action rows on dev (#3763, read by me 2026-12-29 18:23Z)

- 11 of 92 `sprk_analysisaction` rows hold their constraints as `{"Length":N}` in `sprk_systemprompt`, so they run without their rules: `agreement-edit-plan`, `-edit-replan`, `-position-plan`, `-key-terms`, `-redline-summary`, `-obligations`, `invoice-codeset-match`, `-classify`, `-line-code`, `-firm-notice`, `billing-rule-draft`. Last changed between 2026-11-01 and 2026-12-11, so not by a build of this week.
- **The five invoice and billing rows: restored** 19:31Z by ebilling on the owner's go ("Yes, restore them", 19:22Z, read in its transcript), from `46a393baa1`; a real run is not tested. **The four contract rows: restored** 22:08Z to 22:09Z by specialist-legal-agents on the owner's go; my read at 22:14Z finds no damage marks in them; no real run tested. **The two NDA rows: restored** 22:15Z by intake on the owner's go (its read-back: 0 damaged). So none of the 11 is left as damaged.
- Cause: `scripts/Deploy-ActionMirrors.ps1`. Fixed on master from `46a393baa1` (#4899); never run an older copy.
- Restoring rows is the owning project's step on the owner's go: intake asks for the two edit rows. A build does not repair them. Results of NDA, contract and invoice AI runs on dev say nothing about quality until then.

## Sign-in library 2.2.0 (#4897, code-reuse, 2026-12-29)

- Request: publish the Console and `bff_auth.js` (both copies: `sprk_/scripts/bff_auth.js` and `sprk_bff_auth.js`) from `bca7946f89702ab2f4f52d91113d1f10695773c7` or later, same window, dev only. Save the live files first. No server, schema, setting or app registration change. Send code-reuse the SHA and time; it starts its sign-in checks.
- **#4908 merged 2026-12-29 21:49Z as `f636406ab5958b6b9bd8feee369a0032de3c93b5`** (read on master; uac-r2 agreed to its head, says code-reuse). Dev: publish the Console, both `bff_auth.js` copies and one page on MSAL 5 (SmartTodo or DailyBriefing, for code-reuse's check) together from `f636406ab5` or later. Send code-reuse the SHA, the time and the list of pages.
- **ACME and every other environment: not released.** Every page built with `@spaarke/auth` 2.2.0, the Console included, waits for code-reuse's browser checks on dev (uac-r2's condition) and the owner's go. Name no ACME commit with such pages before code-reuse says that the checks passed.
- **In the same window as the next server build, not on 111** (IP, 2026-12-29, read from the code): a Console from `973580ff5c` or later against the server of 111 saves a right without its filing date, silently (Create IP Right; Right actions, new parent). The same holds for the pages `sprk_createiprightwizard` and `sprk_iprightactions`: never before that server. code-reuse told.
- **The 14 pages on MSAL 5, on dev only from `f636406ab5` or later, never from `bca7946f89` up to it:** AgentProfile, ApExport, CommunicationReconciliation, DailyBriefing, EmailPage, InvoiceFiles, InvoiceReview, IpAdministration, ProceduresPage, RecordProcedures, RuleReview, RulesBrowser, SmartTodo, `sprk_communicationconversationpage`. A sign-in window abandoned on one of them can block the Sign in button of an older page in the same tab for up to 5 minutes. An ACME cut includes pages: ask code-reuse before naming it.
- Form controls, MSAL 3 and 4 pages and the add-ins take it at their next normal rebuild.

## ACME cut: one more commit it must contain (uac-r2, through provisioning, 2026-12-30)

- **mcp-r2, 2026-12-30:** no build with `a743357419` (#4959) to ACME or any other environment than dev without mcp-r2's follow-up fix (`8917bd47e0`, #4971). The check on build 114 is accepted by the owner ("Accept and close", 15:48Z, mcp-r2's session; #4894 closed), so #4971 itself holds nothing back. Reason: with #4959 alone Copilot Chat refuses to answer about a completed playbook run.
- **uac-r2, 2026-12-30:** the second-person check of #4901 (same browser profile) must PASS on dev before ACME's users get the version; it does not hold up naming it. If it fails, the version is not released. The source withdrawn and given back is no condition. Still needed: #4928 in the build. The marked chat delete on dev PASSED 2026-12-30 06:17Z.

ai-consolidation's "fix(chat): the session files cleanup job keeps one wait per timer and signal". Name no cut commit before it is on master; on master since 2026-12-30 as `38c840e04947832806f7b38fee070068b137a648` (#4928), condition met for any cut from there on. The other open items are unchanged.

## Customer alert e-mails (#4920, `6192bfeb0d3cddb33c3c344eade1bf4c0beaad11`, ci-self-hosting, 2026-12-30)

From this commit on, an H2a run for a customer creates the alerts and starts mailing Spaarke. NOT approved by the owner for ACME; ci-self-hosting asks separately. So no H2a run for ACME from a commit that contains it before that yes. A deployment of the BFF alone is not affected.

## USPTO pollers (#4931, `1208b74b72b7bbb740208ac712094028a8db057c`, rules-engine, 2026-12-30)

- On master, so it is in build 112 with both pollers off (names checked at every gate, jobs disabled).
- **Order rule, every environment:** the docket review queue widget (Console) from this commit or later is live BEFORE `Rules:Connectors:Odp:Enabled` or `Rules:Connectors:Tsdr:Enabled` is switched on; an older widget cannot read the new kind of case. Switching one on is its own go of the owner, after rules-engine's private conditions list (IP task 031 is on it).
- It also changes shared server code that runs with the pollers off (`CoreAncestorResolver`, `CoreAncestorRestamper`, `ParentLineage`): name it to uac-r2 when build 112's SHA is named.
- Follow-up #4933 is open, with uac-r2. Questions: rre-408b.

## Office save jobs: #4924 (#4858) and #4932 (#4868) only together (word-add-in, 2026-12-30)

No build, for dev or any other environment, from a commit that contains #4924 without #4932. Both on master: #4924 `05d57c9fa2f3bc5d5409f95c362c1b90551163ba`, #4932 `346bb9f7e7388afd48e01c1917c44c49a32c956b`. So any build from `346bb9f7e7` or later is fine; none from a commit that has the first and not the second. No schema, setting or add-in package change.

## Search index definitions in the control plane (#4945, `635ba74afd5a335ddfa9f43e4061c708fd036f46`, provisioning, 2026-12-30)

- No provisioning run for an existing or new customer before a control plane deploy that contains it, without telling provisioning first: the live one installs outdated copies of the invoices and files index.
- That deploy needs the owner's OK in provisioning's session and has not been asked for.

- **One control plane deploy for #4945 and IP's 038b** (provisioning, 2026-12-30): none before 038b is on master (H7c version 3 to 4). It needs the owner's go in provisioning's session. 038b changes neither the package nor the BFF.

## Onboarding job after #4972 (data-onboarding, 2026-12-30)

A server with #4972 (`9480c4d9ca`) must be live in an environment before an onboarding job build with its follow-up (slice 10b, not merged yet) runs there. The job is not deployed anywhere.

## Invoice dates to Date Only (#5017, #3859, ebilling, 2026-12-30)

- **One way, cannot be undone:** `sprk_invoice.sprk_invoicedate` and `sprk_billingevent.sprk_eventdate`. ebilling reports the owner's yes for DEV ONLY (read it in its session before running).
- **On dev:** code live first; then the script's dry run (lists what it cannot place, saves the old values), then `-Apply`, after `docs/data-model/sprk_invoice-date-columns.md` section 3.
- **Every other environment:** importing a SpaarkeMaster package that contains #5017 makes the change by itself. So first the owner's yes for that environment and the dry run there. At ACME the package goes in before the server: check that the server running there copes.
- **Split (ebilling, 18:33Z):** #5017 holds page code and script only and may merge. The two `Entity.xml` files wait on branch `fix/ebilling-3859-package-source`, without a PR: ebilling opens it only when I say the ACME commit is named. On dev the Console bundle with #5017 must be live before the script runs; no server build needed. An older server should cope (by reading), except a generic update that passes on a value with a time (400).
- **Once dev is converted:** no SpaarkeMaster import on dev until the source carries the change (`fix/ebilling-3859-package-source` merged); what an import with the old setting does to the column is not known. The Console (`sprk_spaarkeai`) is the only page to update before the script: `sprk_corporateworkspace` no longer exists on dev (ebilling looked, 2026-12-30). A Signal rule may filter on the invoice date; works before and after (ontology-r1, by reading).

## From #5069 (`dc959cb03a`, ai-consolidation, uac-r2's condition, 2026-12-31)

- Before a build with it goes to any environment other than dev: the field `chunkIndex` must be sortable in that environment's `spaarke-session-files` search index, or reading a full file answers with an error. On dev it is (uac-r2 read it).

## To come: `sprk_dontmonitor` (data-onboarding, 2026-12-31, not built yet)

- A later server build stops ALL Signal evaluation in an environment that lacks the column `sprk_dontmonitor` and its three field-security profiles. The schema script and its `-Verify` must pass in that environment first, dev included (schema and field security: the owner's go). data-onboarding names the build before it merges.
- #5090 (scripts and the lock on general edits; data-onboarding, 2026-12-31): its server part runs safely WITHOUT the column, no setting, no order; way back free while the column is not on dev. Once records are flagged there, ask data-onboarding before going back. The build that needs the column first is part C (the reader), named before it merges.
- The dev step for the column goes through uac-r2 to the owner and never during a build: it publishes ten tables one at a time plus `sprk_signal`; data-onboarding tells when it is planned.

## From #5072 (`dcd904ea3e`, rules-engine 405l, 2026-12-31)

- `Rules:RenewalCheck:Mode` stays absent in every environment (default Off: a tick reads and writes nothing). Setting it, and creating its table `sprk_renewalcheck` with `scripts/rules/Deploy-RenewalCheckTable.ps1`, are steps of their own on the owner's go.

## Saved .msg files (uac-r2, #5084, 2026-12-31)

- Before #5084 a .msg that comes from storage is not read: no text for index, profile and intake. Want it in the ACME cut. After it is live in an environment other than dev: count the documents with a .msg file name first; indexing or profiling them again is its own step with its own go. Dev has none.

## ACME commit: also #5088 and #5091 (uac-r2, 2026-12-31)

- The commit named for ACME must contain `ce38d4707f` and `74fdbe80a6`. ai-consolidation's look on dev must have passed before ACME's users get the build; it is no condition for naming the commit. One more line for before the assistant opens there is in the private file.
