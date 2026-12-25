# Current state — release-coordinator

> **Last Updated**: 2026-12-25 ~13:50Z. State, not history: rewrite at every checkpoint.
> Deployed work: `notes/deploy-log.md`. How-to, and uac-r2's handover: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | No deploy running. Panel PCF 1.18.20 live 22:31Z from `3a9fd07b69` (deploy log). Next: the BFF build and the Console, both after the owner's NDA test. Console and conversation page live from `2e832e1017` (deploy log). Both pages and the message timeline checked inside the app ~19:05Z: PASS. The owner's incognito check inside the app: PASS (code-reuse). Open: field-mapping's result. Optional, not asked for now: the two redirect URIs on the BFF's app registration (direct-URL sign-in only; owner's decision). Tell code-reuse before any later publish that changes `@spaarke/auth` or a page's MSAL version. Dev now: BFF build 100 `437893234b`, Console and conversation page `2e832e1017`, `sprk_procedurespage` `6b3637be4d`, add-ins `95ed14b0dc`, timeline PCFs 1.0.14/1.0.12, panel 1.18.20; engine image `81b77e8e`; owner's NDA test not started at 18:02Z |
| **Next action** | (1) Keep project sessions moving: approved by the owner in this session, 2026-12-24 ~14:39Z (rule: `docs/procedures/release-coordination.md`). The check runs every two hours at :17 plus an offset, from a schedule that lives only in this session (CronList; ends after 30 days; set it again after a restart). (2) Wait for the owner's look at the add-ins' Email tab, mcp-r3's live checks, and the owner's NDA test. **No dev BFF restart before intake reports that test, except a rollback.** When it passes: the engine image swap (approved, steps below), then the next BFF build |
| **Console** | Only the coordinator publishes it, once the server it needs is live: `gh workflow run deploy-spaarke-ai.yml -f environment=dev`. A merge only builds (checked on #4581's merge run 51592604394: both deploy jobs skipped, live Console unchanged) |
| **Ribbons (#4570)** | NOT live in the app (feed still old at 13:08Z). The owner answered "later" (2026-12-24) on Regenerate ribbon metadata: do not ask again unprompted. When they say it is done: `scripts/Test-RibbonAppFeed.ps1 -Entity sprk_procedureversion -Rules @{ 'sprk.sprk_procedureversion.FormExisting.DisplayRule'=$true; 'sprk.sprk_procedure.FormExisting.DisplayRule'=$true }`, then ebilling checks in a browser without saved data |
| **Cleanup** | None. Only build 99's rollback copy is left in `deploy/rollback` |
| **Background jobs** | The two-hourly session check (this session's schedule) |
| **Uncommitted** | None |

Panel rollback: see the deploy log.

**Browser checks still to come:** ebilling for #4570; field-mapping for #4565 (needs the owner's sign-in to dev in that session, and the owner's go for the rename step).

## Pull request

#4601 (deploy checks) is merged. Later commits on this branch are notes only and need a new PR at a natural point; none is open.

## Owner decisions in force

- Dev BFF: #4397 is on master, so the hold is met; deploy master only, no branch candidates.
- Restore points: standing rule 10 in `CLAUDE.md`.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 100 `437893234b` (master), since 2026-12-24 05:28:30Z, 245 settings | Build 99 `d5723217e0`: snapshot `deploy/rollback/wwwroot-20261224T043812Z`. OpenAI key rotated 2026-12-23 22:05Z: never restore those two settings from an older settings snapshot |
| Console `sprk_spaarkeai` | `3442e94243` (same inputs as `437893234b`), 2026-12-24 06:05:12Z, sha `c482fef0…` | `sprk_spaarkeai-20261224T041845Z.html` |
| `sprk_procedurespage` | `6b3637be4d`, 2026-12-24 14:14:33Z, sha `e7245548…` | `sprk_procedurespage-20261224T060534Z.html` |
| `sprk_communicationconversationpage.html` | `668569bc6b` (2026-12-24 00:17Z) | Restore points |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest CommunicationTimeline 1.0.14 and CommunicationTimelineRegarding 1.0.12 (`45996df8f8`, 15:49Z; browser check passed), CommunicationConversationPanel 1.18.20 (`3a9fd07b69`) and CommunicationMessageActions 1.0.14 (`b6e96807ac`) | Previous solution version |

## Build 100: conditions still running

- After 100: no dev restart until intake reports the NDA test, or ask intake first.
- **Rolling back 100 to 99: restore the Console too** (`sprk_spaarkeai-20261224T041845Z.html`).
- Record create and update: PASS in the Console and Cowork, FAIL in Copilot Chat (#4621), no rollback asked (mcp-r3). Still unproven on 100: large files (mcp-r3 tells me first), finance writes, shares, the intake engine. Tell uac-r2 if `NoAccessShareReconciliationJob` times out two runs in a row or clearly more often.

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
| Console | `2e832e1017` | #4632 (row below), after the BFF. It touches shared client code: check which other pages bundle it |
| Office add-ins | `95ed14b0dc` (2026-12-24 13:45Z) | Nothing |
| BFF, then Console | `437893234b` | #4632 `26d98fd6f8` (mcp-r3: Copilot create/update loop #4621, new-record lookup #4622, same-named files #4623): uac-r2 and mcp-r2 agree at `e8d233f26f`; +0.003 MB (44.122); no setting or schema. BFF first, then the Console; tell mcp-r3 when each is live, it retests |
| BFF, then `sprk_invoicereview` and `sprk_procedurespage` | `437893234b`; pages before it | #4642 `0a1a13b4f7` (ebilling: an unanswered permission check says so; still refused): uac-r2 and ontology agree; no schema, role or setting; pages also work with the older BFF. Tell ebilling the build; it checks both pages |
| BFF | `437893234b` | #4646 `8d62006b57` (uac-r2: one owner rule for unfiled Messages). **Only where the Direct message setup is complete** (business unit, owner team, role, settings `DirectMessage__BusinessUnitName` and `DirectMessage__OwnerTeamName`): dev has both settings (read 2026-12-25 ~00:10Z; dev has no staging slot). **Never to ACME until it has the setup.** Send uac-r2 the SHA before deploying. uac-r2 confirmed the unit, team and role on dev. After: send uac-r2 the start time; rollback to `437893234b` is safe, no data step (missing shares aren't repaired until the new build is back; note the time for messaging); keep both settings; it runs the test Message with messaging's marked test users (no session sends as the owner) and reports; a 503 or a wrong owner means a rollback decision here |
| BFF | `437893234b` | messaging: #4640 `dd5559c5e9`, #4649 `12eaf4b32a`, #4653 `f7beae0f68` (a Message is answered before its follow-up work; no new queue, setting or right), #4655 `dd914fa083`. **Rollback: let the job queue drain first;** the old build finishes queued Message jobs under its email rules (nothing lost; a deleted message could still be announced, a Direct message's readers may miss its review log). #4656 `104fee2e03`. The request is complete. **Build from master at or after `2700b36dac`** (rules-engine #4660, readers only: 45 passed, 9 skipped, 0 failed). Send messaging the SHA; uac-r2 does a live check. #4643 (Console, conversation page, five PCFs) is a separate request, on hold for the owner |
| BFF | `437893234b` | #4619 `be28ba564b` (filing parents in create and Repair; uac-r2 agreed; +430 bytes; nothing to run after) |
| BFF | `437893234b` | #4608 `5663dfd408` (no file names in Office save logs); word-add-in agrees |
| BFF | `437893234b` | #4607 `1a08045aec` (two access columns never copied between records); uac-r2 and field-mapping agreed to it, notices for the build still to be asked |
| BFF | `437893234b` | #4592 `1e5e79a593` (rules-engine): order does not matter; the field lock is live on dev (read 13:20Z), run by uac-r2 on the owner's go. rules-engine OK, no rules switch changes. No BFF restart before the owner's NDA test |
| `sprk_agentprofile`, `sprk_rulereviewpage` | Before #4598 | #4598 `e9ee1c1f5c`: a refactor with no behaviour change. Goes out with the next deploy of either page |

**First build with the IP module (not on master; merges only on the owner's go):** the column `sprk_ipright.sprk_familyvalues` must exist in the environment BEFORE the build runs there, dev included; otherwise field-mapping pushes into IP rights are refused and Repair fails. Gate: `scripts/Set-IpFieldOwnershipSchema.ps1 -Verify` passes (script on `work/spaarke-ip-module-r1`, `3ad2d8f440`). On dev the column exists since 2026-12-25 03:27Z (read by me; `-Verify` still to be run at the gate). At every gate, check whether the diff brings in `sprk_familyvalues`.

**Second IP condition (rules-engine, 2026-12-25), every environment:** the IP branch stores rules plans that older builds cannot read. Before a build with the IP branch goes to an environment, a master build with `c76d5cd3de` (#4487), `4e04483487` (#4490) and `2700b36dac` (#4660) must already have been live there. After an IP build has run, roll back there only to a build that contains all three. Dev build 100 has the first two, not #4660: so the next dev build must be master at or after `2700b36dac`, without IP, and once an IP build has run on dev, build 100 is no longer a rollback target. A brand-new environment may start directly on an IP build, according to IP reading the code (reported by provisioning ~12:50Z); rules-engine has still to confirm it.

**Control plane (provisioning-r1): NEEDS THE OWNER'S GO HERE (asked 2026-12-25 ~04:00Z), because it also reaches ACME.** Also first: the owner gives the Worker's identity the Graph permission `CrossTenantInformation.ReadBasic.All` (not there yet; read it back; ids are in provisioning-r1's message of ~04:00Z). I run it: `scripts/provisioning/Deploy-ControlPlane.ps1 -Environment dev -Target Both -Swap` from a clean checkout of `8e32dd6d35` (without #4559). Right before: `sprk_currentrunid` empty on every environment row, queue `sprk-provisioning-jobs` 0 active and 0 scheduled (leave its 10 dead letters), no BFF deploy or watch running. Way back: API swaps back; Worker redeploys `b531468657`, safe ONLY while the new version has started no run; after a run, fix forward. provisioning-r1 starts no run until I call it good, and checks afterwards.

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

## Open for the owner (survey of the sessions, 2026-12-25 ~13:47Z)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` §6 (#4610, on master `3ee8f7f82a`); intake, ebilling and mcp-r3 were pointed to it ~16:05Z.

1. intake: (a) the test NDA as Tony Howe (RQST-0025 to look at first), not started; holds up the engine image and the next BFF build. (b) The state rule: use another state only when it is a party's home state and the standard calls for it (intake's recommendation), or keep today's rule; one answer covers ai-consolidation too.
2. word-add-in: add all three safeguards to its email text fix (Quick Save only on a sure match; tasks found in sent emails wait for approval; the demo welcome email stored without its password)? Recommend yes to all. Its fix is on hold until then.
3. ci-self-hosting: benchmark finished, VM shut down. (a) Work out design and cost for one reserved VM plus extras on demand, (b) the production deploy gate (five GitHub environment settings), (c) a PR for the firewall fix, (d) keep the switched-off VM (about $25-40 a month). Recommend yes to all; (a) is a study, no purchase. Flaky timing tests: #4647.
4. field-mapping: sign in to dev in its browser pane (its thread list check). Panel PCF 1.18.20 is live. #4619 waits for the next BFF build.
5. code-reuse: (a) Console sign-in after a slow silent sign-in needs one click instead of a window opening by itself (recommends yes), (b) the new INV-2 and INV-10 wording, (c) the cookie check. The MSAL 5 library is not pushed yet.
6. messaging: #4643 on hold: who is notified of a reply, everyone in the conversation (its recommendation) or only the people the sender picks. Archiving waits for #4643.
7. mcp-r2: go for its browser checks (019, 029, 039) and wrap-up 090.
8. accelerator-claude-r2: run L1 in Claude (since 2026-12-22).
9. ai-consolidation: when a clause already meets the NDA standard's fallback position, should the server accept it (recommends yes) or keep editing?
10. system-monitor: update `C:\code_files\spaarke` to master before Sunday 06:00, so the weekly cleanup uses the new rules. New: may it ask the session that made 86 old code review copies in Temp (about 92 GB) whether they can go? Recommend yes; nothing is deleted by asking.
11. Here: **go for the control plane deploy (row in "Steps")**; the add-ins' Email tab (`.md` file; remove a file during upload); Regenerate ribbon metadata ("later"). Optional: the two redirect URIs on the BFF's app registration.
12. rules-engine: ten questions on lapse and reinstatement (listed under "Open owner questions" in its `current-task.md`, worktree `spaarke-wt-rre-t405`). Its recommendation: "yes to all", plus the name of the person who confirms the legal rules per country (question 10). Holds up the lapse and reinstatement design, not the IP merge.
13. provisioning: run the two Worker permission commands (part of item 11).
14. uac-r2: may ordinary users keep deleting contacts that their whole business unit shares (imported ones included), or administrators only? It recommends keeping it. Holds up the import account's role check (data-onboarding task 021), so also the first import.
15. Daily quality-alert triage (`local_66265b0f-2d0e-43be-8529-dc63cfd08a91`): move the daily run (about 10:09Z) until after the nightly checks and the Monday sweep (10:40Z)? Recommend yes. It also found worktree `C:\code_files\spaarke-wt-qa-4046` with one uncommitted change (`host-budget.json`) and no PR found; left alone.
16. data-onboarding: run the task 012 script on dev, adding the import's columns, links and keys (its read-only preview: 46 additions, no conflicts, no change to anything that exists)? Recommend yes. A schema change, so the owner's go; task 030 and the building work after it wait for it.

No nudge open: data-onboarding waits for item 16 (a full test run of its merged branch was under way), rre-414 merged #4665 and waits for IP. IP has merged master into its branch (field-mapping: no objection to the push; its agreement for master comes on the PR); IP is working. #4664 (rules-engine, script and tests only) is on master: nothing to deploy, and its live steps need the owner's go.

When the owner approves an Acme server update: the Direct message setup must exist there first (#4646, uac-r2); the commit must contain #4462, #4488, #4515, #4569; tell word-add-in the commit and time.

#4608 and #4610 are merged.
Working or nothing to do: uac-r2, ip-module, data-onboarding, provisioning (release PR being built), rules-engine, rre-414 (waits for IP's data source and tables), ebilling, ontology, contracts-r2, ai-consolidation. rre-408b: the owner said leave it; do not raise 408b-2 again.

## Later: self-hosted CI runners

ci-self-hosting-r1 `design.md` §6 (on master since #4545) lists what this role will own; its task 050 delivers the runbook.
