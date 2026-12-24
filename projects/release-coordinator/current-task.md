# Current state — release-coordinator

> **Last Updated**: 2026-12-24 ~01:40Z. State, not history: rewrite at every checkpoint.
> Deployed work: `notes/deploy-log.md`. How-to, and uac-r2's handover: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | **Build 98 `35ec5014ab` is LIVE on the dev BFF since 02:22:55Z; read-back passed.** 30-minute watch to 02:53Z running in the background |
| **Next action** | After 02:53Z: `projects/release-coordinator/notes/gate-bff-dev.ps1 -Start 2026-12-24T02:22:55Z`; PASS or FAIL into the log and to all peers. On failure: `scripts/Deploy-BffApi.ps1 -Environment dev -SkipBuild -PublishPath deploy/rollback/wwwroot-20261224T013108Z` from this worktree, then tell the owner and peers |
| **Then** | 2. From ~05:20Z on 2026-12-24 (session cron b9b080a0, lost if the session ends): `scripts/ebilling/Deploy-EbillingProcedureRibbon.ps1 -Table <sprk_procedureversion, sprk_procedure> -Verify`, 8 times each, read-only. All pass: log it, tell ebilling (`local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6`). Otherwise wait; never re-import |
| **Cleanup** | None |
| **Uncommitted** | None |

Panel rollback: see the deploy log.

**Browser checks still to come:** ebilling for #4573 and #4570; field-mapping for #4565 (needs the owner's sign-in to dev in that session, and the owner's go for the rename step).

## Pull request

#4563 is merged. Later commits on this branch (notes only) need a new PR; none is open.

## Owner decisions in force

- Dev BFF: #4397 is on master, so the hold is met; deploy master only, no branch candidates.
- Restore points: standing rule 10 in `CLAUDE.md`.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 98 `35ec5014ab` (master), since 2026-12-24 02:22:55Z, 245 settings | Build 97 `edd015abb0`: snapshot `deploy/rollback/wwwroot-20261224T013108Z`. OpenAI key rotated 2026-12-23 22:05Z: never restore those two settings from an older settings snapshot |
| Console `sprk_spaarkeai` | `35ec5014ab` (merge workflow, 2026-12-24 01:28Z) | Restore points |
| `sprk_communicationconversationpage.html` | `668569bc6b` (2026-12-24 00:17Z) | Restore points |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest CommunicationConversationPanel 1.18.19 (`31c3b40c7d`) and CommunicationMessageActions 1.0.14 (`b6e96807ac`) | Previous solution version |

## Waiting for the first master BFF build

#4540 (uac-r2), #4507 (data onboarding), #4515 (word-add-in), #4463 #4450 #4534 #4550 (intake), #4480 #4535 #4513 (rules engine), #4549 (messaging), #4568 `1e60f7f28e` and #4572 `d10f535eb7` (field-mapping), #4569 (word-add-in), #4397 (contracts-r2). Pages for #4534 and #4549 are already live.
Not BFF: #4521 (Dataverse solution, rules engine), #4519 (provisioning control plane), #4499 (workflow file only).

## OKs for `35ec5014ab` (asked 2026-12-24 ~01:35Z)

| Project | Answer |
|---|---|
| contracts-r2 | OK; `ContractAgents__EngineOperations__Enabled` stays unset; tell it when dev is live and free |
| provisioning-r1 | Standing OK (uac-r2's record) |
| uac-r2 (access review) | AGREE at `35ec5014ab`, once Router says "pass"; deploy that SHA only |
| intake, data-onboarding, word-add-in, rules-engine, messaging, field-mapping, ebilling, ontology | OK (messaging and ontology: once CI is green). intake: BFF only, no engine image or setting |
| ai-consolidation (`local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f`) | OK, once CI is green with no "Failed!" in the logs |

All gates passed: CI green, Router UNIT_TESTS pass, 0 failed in every job log, no open intake runs; 245 settings; the four switches absent; both schema verifies PASS; content checks clean; role files equal to build 97's. Snapshot `deploy/rollback/wwwroot-20261224T013108Z` (build 97, 190 files).

**Watch for (peers):** uac-r2: Dataverse codes of refused share writes (#4530), Outlook filing calls and seconds (97: 239 calls/20 s per filing change, 64/16.5 s per new save), 401/403/5xx per route (agent-profile, office/todo, communication), start-up registrations, switched-off jobs idle. ontology: steady 503s on the decision plan, "the caller's external flag could not be read". rules: `[RULES-` exceptions; reminder sweep sends nothing. intake: engine dispatch/completion errors. Rules:Extraction, OfficeNotice and Facts:SyntheticPortfolio switches unchanged.

Holds for #4397 are released. **Merge rule for the waiting PRs (next build):** first ready merges first; #4506, #4566, #4555 and #4579 have no pairwise text conflict (02:05Z). After another lands, run RouteAuthorizationGuardTests on the combined tree; no new CI round if it passes. Also in the next build: #4559. **Merged for the next build:** #4578 `062ad7bfae` (field-mapping; no settings, schema or re-seed); #4525 `5d32d5dde5` (rre-412; ships off, routes answer 503 while off; its table on dev and the switch each need the owner's go); #4577 `e40b871bcc` (data-onboarding; shared library only).

## Then: the BFF deploy

1. Read uac-r2's records and copy its gate query (paths in `notes/lessons.md`).
2. Fix the SHA on master; check Router on it; send it to uac-r2 (access review) and intake; collect OKs from every project in the waiting list.
3. Snapshot build 97 (fresh, after the 22:05Z key rotation); run the gates; check by name that `Rules:IpRenewals:Enabled`, `Rules:MissSweep:Enabled`, `Rules:ReminderSweep:Enabled` and `ContractAgents__EngineOperations__Enabled` are off.
4. Deploy, read back, watch 30 minutes, log, then notices.

**Notices owed after it:** contracts-r2 (dev is free for its read-only check of profile routes and the MCP tool list; the build first brings `7b8aa47543`); intake (non-internal reader view, and #4550); messaging (#4501); word-add-in (timing comparison); rules engine including rre-414; uac-r2 (#4530 refused-share code).

## Conditions for later builds (peers' information)

- **#4506 ebilling:** after #4397 it merges master in, gets uac-r2 and ontology-r1 to read the new head, merges, sends the SHA. Deploy the BFF, then `src/solutions/ProceduresPage`; ebilling checks. Outside dev, the BFF writer profile first needs create, update and read on `sprk_ratecard.sprk_procedureversion`.
- **#4525 (merged):** its reminder table must exist on dev before the feature is used (schema change: owner's go).
- **Dev engine job image swap (contracts-r2): checked, NOT approved.** Job `spaarke-intake-job-dev`, resource group `SharePointEmbedded`, container `intake-engine`, registry `sprkcontrolplanedevacr`, repository `sprk-intake-engine`.
  - New `sha256:f2e7beffb2eca63a7689f370429652891b2f840d94de336fee2a3f009688219f` (built from `35ec5014ab`, run 51482362198); running now, and the rollback, `sha256:81b77e8ec6943f2dd352b1ce590fe67890d8d13d893d451d840df2db248822f5`. Both are in the registry (checked 02:35Z); no execution running, the last one was 2026-12-10.
  - intake agrees (reported by contracts-r2, 2026-12-24), image only, run by me, and only AFTER the owner's Front Door NDA test has passed segment, redline and return on build 98 with the current image. contracts-r2 tells me when. If the owner wants it sooner, ask intake first.
  - Waits for: that test; the owner's go; build 98's watch passed; no execution running right before the update.
  - Steps: no running execution; BEFORE notice to intake; record env names, scale rule, identity, timeout; `az containerapp job update -n spaarke-intake-job-dev -g SharePointEmbedded --image <repository@digest>` and nothing else; read back state, digest and the unchanged settings; LIVE notice to intake and contracts-r2; intake's check (one synthetic NDA, needs the owner's yes there; pass = both engine jobs complete and the run reaches Awaiting approval). On anything else, roll back first, then investigate: the same command with the rollback digest. The BFF switch stays unset.
- **IP branch:** needs rules tasks 408b-1 and 405n part 1 together, IP's live steps on dev, a master merge uac-r2 has read, and the owner's go.
- **Task 405h:** the BFF application user must be in "Spaarke Rules Engine Field Writers" first; engine jobs off during deploy or rollback of that build. Steps come with its PR.
- **ci-self-hosting** (`local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`): #4579 after #4506: **message it when #4506 merges**, or if I decide not to wait (it asks again if that is still open at ~04:10Z); then tell open PRs to merge master in. #4580 after #4579 (my condition is met). #4581 (production deploy window) only after the owner's go AND when I say dev is free: merging it deploys the Console to dev, so save the live page first. Tell it when the watch has passed. A deploy-office-addins change comes later; word-add-in must agree.

## Small items

- Tell word-add-in-r1 that deploy requests and CI questions come here.
- Fix `code-page-deploy`'s single-page guidance once `Deploy-WizardCodePages.ps1 -Name` is on master (arrives with #4397).

## Open questions for the owner

"Deploy SpaarkeAi" publishes the Console to dev on every matching master merge, outside this queue (raised by uac-r2): keep it automatic, or put it under the coordinator? Recommendation: keep, and say so in `release-coordination.md`.

## Later: self-hosted CI runners

ci-self-hosting-r1 `design.md` §6 (on master since #4545) lists what this role will own; its task 050 delivers the runbook.
