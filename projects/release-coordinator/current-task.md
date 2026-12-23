# Current state — release-coordinator

> State, not history. Rewrite at every checkpoint.

## Status (2026-12-23, first session)

Took the role. Two code page deploys so far (`sprk_recorddecisions` at `28fa3ef6a6`, `sprk_communicationconversationpage.html` at `095fe54491`). No BFF deploy. Read-backs done at about 19:00Z; master was `d58574d0ec` (#4542).
uac-r2's handover is received and recorded (`notes/lessons.md`, `notes/deploy-log.md`). **Owner decision 2026-12-23 (in this session): hold dev BFF deploys until PR 4397 merges, then deploy master.** No "master + 4397" branch candidates are built from here. The decision is not a go to merge 4397: that session gets the owner's go in its own session.

## Live on dev (read back 2026-12-23 ~19:00Z, not inferred)

| Surface | Commit / version | Deployed | Rollback target |
|---|---|---|---|
| BFF (`spaarke-bff-dev`) | `edd015abb0` = branch `deploy/build97` ("build 97"): master `b52043428c` (#4476) plus unmerged `specialist-legal-agents-contracts-r2` work (PR 4397). **Not on `origin/master`.** healthz 200, healthz/dataverse 200, anonymous /api/me 401, runtime `DOTNETCORE\|10.0`, 245 app settings, the four gate-6 switches at their expected values, three `Finance__FileStore__*` names present | Started 2026-12-23 13:13:26Z by uac-r2; its 30-minute gate passed | Build 96, `677b7e8079`, redeployed from `C:\wtdep96` (kept by uac-r2). No snapshot exists: take one before the first deploy |
| Code pages and web resources (`spaarkedev1`) | No single commit. 301 Spaarke web resources: 77 match master, 19 match an older master version, 169 match only the solution snapshot, 33 are built artefacts that cannot be attributed, **3 are branch-only** (`sprk_wizard_commands`, `sprk_ipadministration`, `sprk_ipright_form.js`, written 2026-12-10; the IP module's, confirmed). `sprk_agentprofile` (2026-12-14) has no source on master (PR 4397) | Newest writes, 2026-12-23: `sprk_communicationconversationpage.html` 20:07Z (from here) and `sprk_spaarkeai` 19:58Z (merge workflow), both from master `095fe54491`; `sprk_recorddecisions` 19:45Z from `28fa3ef6a6` | Restore points are in `C:\code_files\spaarke-restore-points\dev` (standing rule 10): the full set of 301 from 2026-12-23 ~19:00Z, before any write from here, plus the previous bytes of each page deployed since |
| PCF controls | 24 controls, per-control versions. Newest: CommunicationConversationPanel 1.18.17 (2026-12-22 15:32Z), RecordSection 1.0.4 (12-13), VisualHost 1.4.46 (12-11); 15 controls imported in one batch 2026-12-10 ~14:00Z. Import jobs for these show 100% | See left | Previous solution version per control (none recorded yet) |

How to repeat the read-backs: `notes/lessons.md`, entry "How to read back dev".

## Waiting for a deploy

Merged to master after `b52043428c` (the master base of the live BFF build) and not live:

| PR | Surface | Owning project |
|---|---|---|
| #4540 share write error | BFF | unified-access-control-r2 |
| #4507 access permission | BFF | customer data onboarding |
| #4515 change filing, one walk | BFF | spaarkeai-word-add-in-r1 |
| #4463, #4450 signals fixes | BFF | intake-pipeline-r1 session (signals) |
| #4480 reminder sweep | BFF | spaarke-rules-engine-r1 |
| #4499 deploy workflow dev option | `deploy-bff-api.yml` (no server code) | claude-code-autonomy-r1 |
| #4535 one rule index (merged 2026-12-23, `b98af7b13f`) | BFF | spaarke-rules-engine-r1 |
| #4534 decision reader rule (`28fa3ef6a6`; pages already live) | BFF | intake-pipeline-r1 |
| #4549 Direct message files (`095fe54491`; pages already live) | BFF | messaging-communication-app-r4 |
| #4550 intake fix (`f690c9aac5`; BFF only, nothing to run) | BFF | intake-pipeline-r1 |
| #4513 task 405h | BFF + Dataverse solution files | spaarke-rules-engine-r1 |
| #4521 405h solution | Dataverse solution / web resources | spaarke-rules-engine-r1 |
| #4519 document pointer settings | Provisioning control plane service (not the BFF) | customer-provisioning-orchestration-r1 |

No PCF source changed on master in that range.

uac-r2 has agreed these open PR heads (PR heads, not a deploy SHA): #4397 at `c74cfd9167`, #4506 at `2ebfab18fc`, #4525 at `528f621c4e`, #4535 at `976cd36609`; #4534's new head is not yet read by it. #4534 order: merge, then `sprk_spaarkeai` and `sprk_recorddecisions`, then the BFF build. No peer OK exists for any next-build SHA.

Open PRs that will need a deploy once merged: #4397 (specialist-legal-agents; its code is already live on dev through build 97; conflicts with master), #4535 and #4525 (rules engine, BFF), #4534 (signals, BFF), #4506 (ebilling, BFF), #4547 (consolidation, tests only), #4214 (spa-r4 grid, PCF or shared lib), #4196 and #4118 (older BFF/auth fixes). #4543 (one PCF procedure, docs) changes my PCF runbook when it merges.

## Queue

1. **#4534 (intake): done 2026-12-23.** Merged as `28fa3ef6a6`; both pages are live and read back (`notes/deploy-log.md`), so a BFF build containing it may go to dev. Intake's #4550 merged as `f690c9aac5` and is on the waiting list. **Owed after the next BFF deploy:** tell intake when a BFF with #4534 is on dev (it then checks the non-internal reader view).

2. **Merge order around #4397** (contracts-r2 asked 2026-12-23). Master does not require up-to-date branches, so only conflicting merges matter. #4525 (rules-engine) and #4506 (ebilling) share guard-test ledger files with #4397: both were asked to merge after it; tell them when it lands. #4534, #4535, #4547, #4543 share no file and may merge. #4397 at `d94284fa5d` conflicts with master again (`projects/INDEX.md` only, caused by #4545): contracts-r2 must merge master in, then clean CI and uac-r2's agreement on the new head, then the owner's go in that session. No other recent open PR edits `projects/INDEX.md`; check every new merge request against #4397's files.
3. **After the first master BFF deploy:** tell contracts-r2 when dev is free for its read-only check of the profile routes and MCP tool list (the deploy first brings the external-caller refusal `7b8aa47543` to dev).
4. **Conditions from rules-engine-r1 (2026-12-23; a peer's information).** No objection to a master BFF build with #4480, #4513, #4521 (#4513's schema script already ran on dev; no master BFF code writes that column yet). rre-412 holds #4525 until told #4397 is on master (session `local_52bf83b9-7ac4-4740-9c89-e8672c8ec736`); rre-414 merges #4535 when green and sends the merge commit. Later builds:
   - #4525: its reminder table must exist on dev before the feature is used; the table is a schema change and needs the owner's go.
   - IP branch (`work/spaarke-ip-module-r1`, not on master): a BFF build with it needs tasks 408b-1 and 405n part 1 together, IP's live steps on dev first, a master merge uac-r2 has read, and the owner's go.
   - `Rules:IpRenewals:Enabled` and `Rules:MissSweep:Enabled` stay off; each needs its own owner go. Check both by name at every gate.
   - Task 405h (in progress): before a build that writes the engine seal, the BFF application user must be in "Spaarke Rules Engine Field Writers" in that environment; engine jobs are off during a deploy or rollback of such a build until the old process stops. Exact steps come with that PR.
5. **#4506 (ebilling), agreed 2026-12-23.** Held until told #4397 is on master; ebilling then merges master in, gets uac-r2 and ontology-r1 to read the new head, merges and sends the merge commit. Deploys, both from here: the BFF first, then the Procedures page (`src/solutions/ProceduresPage`). ebilling runs its own check afterwards (rates import, publish, delete; row version moves on a same-value write). For any environment other than dev: the BFF writer profile needs create, update and read on `sprk_ratecard.sprk_procedureversion` before this build (in place on dev per uac-r2; not verified from here).
6. **#4549 (messaging-r4, `095fe54491`).** Done: Console and conversation page live and read back 2026-12-23 (`notes/deploy-log.md`). Open: (a) PCF CommunicationMessageActions 1.0.14 and CommunicationConversationPanel 1.18.18: wait for messaging to merge bump PR #4556 and send the merge SHA, then `pcf-deploy` both from that commit and notify messaging; (b) BFF part (#4501) with the first master build; notify messaging when live.

## Next actions

1. Before the first BFF deploy: read uac-r2's records (paths in `notes/lessons.md`), copy its gate query, take a snapshot of build 97, and check the three must-stay-off switches by name. Tell uac-r2 and intake the SHA once the commit for the next build is fixed; uac-r2 reviews access-touching content at that SHA.
2. When PR 4397 merges: fix the next-build commit on master (it must not contain #4534 unless both pages are live), collect peer OKs for that SHA, send it to uac-r2 and intake, then run the BFF procedure.
3. Tell the active project sessions (`projects/INDEX.md`) that deploy requests and CI questions come here (first action 4, not done yet).
4. **Do not overwrite the 3 branch-only web resources** (`sprk_wizard_commands`, `sprk_ipadministration`, `sprk_ipright_form.js`): they are the IP module's (`work/spaarke-ip-module-r1`, confirmed by that session 2026-12-23; owner OK recorded in its task 042/044 notes). Master's `sprk_wizard_commands` lacks the IP launchers, so replacing it breaks the "New IP Right" buttons on dev. A newer master version on dev needs a merge of both files and the owner's decision. So: never run `Deploy-WizardCodePages.ps1` as a batch, and exclude these three from any `master-deploy` until the IP module is on master.
5. CI on master `d58574d0ec` was still running at the read-back: check Router before using that commit.

## Open questions for the owner

None.

## Owned after CI moves to self-hosted runners (ci-self-hosting-r1 design §6, draft PR 4545)

Runner health; weekly capacity numbers; flipping `CI_SELF_HOSTED`; restart, clean and re-image; removing runner registrations; refusing deploys from CI runners; a monthly read-back of repository settings; the monitoring table in §6.5. The owner keeps spend, resource-group and identity changes, adding registrations, repository settings and the production deploy window. Task 050 delivers the runbook; tasks 024 and 025 are wide workflow PRs to sequence against other `.github/workflows/**` PRs.
