# Current state — release-coordinator

> **Last Updated**: 2026-12-24 ~04:50Z. State, not history: rewrite at every checkpoint.
> Deployed work: `notes/deploy-log.md`. How-to, and uac-r2's handover: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | Nothing is deploying. Build 100 `437893234b` is live on the dev BFF, watch PASSED 05:58:30Z. Console and `sprk_procedurespage` from the same source are live since 06:05Z |
| **Next action** | Wait for: mcp-r3 (one matter and one project created, linked, filed), ebilling (page), intake (the owner's NDA test). **No dev BFF restart before intake reports that test, except a rollback.** When it passes: the engine image swap (approved, steps below). #4581: dev is clear; ci-self-hosting sends its head commit |
| **Console** | The coordinator publishes it after merges, once the server it needs is live. Until the publish-on-merge trigger is gone, check the live Console after every merge that touches the workflow's paths |
| **Ribbons (#4570)** | NOT live in the app (feed old at 07:49Z). Waits for the owner to run Regenerate ribbon metadata (asked 2026-12-24). Then `notes/Test-RibbonAppFeed.ps1 -Entity sprk_procedureversion -Rules @{ 'sprk.sprk_procedureversion.FormExisting.DisplayRule'=$true; 'sprk.sprk_procedure.FormExisting.DisplayRule'=$true }`, then ebilling checks in a browser without saved data |
| **Cleanup** | Build 100's worktrees are removed. Left: rollback folders older than build 99 in `deploy/rollback` |
| **Background jobs** | None that matter |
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
| BFF | Build 100 `437893234b` (master), since 2026-12-24 05:28:30Z, 245 settings | Build 99 `d5723217e0`: snapshot `deploy/rollback/wwwroot-20261224T043812Z`. OpenAI key rotated 2026-12-23 22:05Z: never restore those two settings from an older settings snapshot |
| Console `sprk_spaarkeai` | `3442e94243` (same inputs as `437893234b`), 2026-12-24 06:05:12Z, sha `c482fef0…` | `sprk_spaarkeai-20261224T041845Z.html` |
| `sprk_procedurespage` | `437893234b`, 2026-12-24 06:05:34Z, sha `21739acf…` | `sprk_procedurespage-20261224T042846Z.html` |
| `sprk_communicationconversationpage.html` | `668569bc6b` (2026-12-24 00:17Z) | Restore points |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest CommunicationConversationPanel 1.18.19 (`31c3b40c7d`) and CommunicationMessageActions 1.0.14 (`b6e96807ac`) | Previous solution version |

## Build 100: `437893234b` (asked ~04:35Z)

| Project | Answer |
|---|---|
| mcp-r3, ebilling, rre-414 (their own merges); provisioning (standing) | OK |
| contracts-r2 | OK once CI is complete with a real unit-test pass; no deploy during the owner's NDA test; expects 39 MCP tools afterwards (31 + 8, its own count) |
| rules-engine (whole project), data-onboarding | OK once CI is green; rules switches unchanged |
| uac-r2 (access review) | AGREE at the exact SHA, once Router says "pass". **Condition:** the published DLL holds `Sprk.Bff.Api.Widgets.record-card.html` and `Sprk.Bff.Api.Widgets.record-create.html` (the build script checks all 7) |
| word-add-in, messaging, ai-consolidation, field-mapping | OK once CI is green (no "Failed!" in the logs); no re-seed |
| intake | OK, also before the owner's NDA test. Open-run check last, BEFORE and LIVE. **After 100 is live: no further dev restart until intake reports the NDA test, or ask intake first** |
| ontology | OK at the exact SHA; no infrastructure step belongs to this deploy |

**Rolling back 100 to 99 after the new Console is published: restore the Console too** (`sprk_spaarkeai-20261224T041845Z.html`).

**Watch for:** uac-r2: MCP 4xx/5xx and saves with an unknown outcome, refused share codes, finance routes, start-up, switched-off jobs. mcp-r3: start-up "widget is not embedded" or an exception naming RecordUpdateService, RecordDraftStore or RecordPrefill = stop; Redis memory and evictions. ai-consolidation: one matter and one project pre-fill. **Read-back extra:** an unauthenticated `PUT /api/v1/child-records/sprk_project/<guid>/matters/<guid>` answers 401, not 404 or 405. After the new Console: one matter and one project created, linked, and the project filed under the matter (ask mcp-r3).

**The page with #4583** is live (06:05:34Z).

## Merges and the next build

**Publishing on merge is being removed (owner, 2026-12-24: only the coordinator publishes to dev).**
- Console: in #4581, cleared at `9ca5b74492` once its checks are green (approved by the owner; the one fix since the last cleared head was read: a dev run of the external SPA is no longer taken for the production one). A merge then only builds. Publish with `gh workflow run deploy-spaarke-ai.yml -f environment=dev`. After the merge: check that the push run only built and the live Console is unchanged.
- Office add-ins: #4593 (stacked on #4581), read and OK at `bcc5643e25`. word-add-in agrees at the same head, once checks are green. Waits for the owner's yes (asked here and by ci-self-hosting) and #4581. Then upload with `gh workflow run deploy-office-addins.yml -f commit_sha=<full SHA on master>`, always from master, without `--ref`: a run from a branch cut before the merge still uploads itself without a SHA. Rehearse it once after the merge with a commit whose add-in inputs equal the live ones. Until it merges a matching merge still uploads. After it: tell the other projects.
- Checked, left as they are: `deploy-infrastructure.yml` only validates; the engine image, sidecar and ARM template workflows publish artifacts only.
- #4587 merged `53d8b14e25`: CI files only, nothing to deploy. A new CI job needs the runner expression or an entry in `WorkflowRunnerPolicyGuardTests`; #4589 was told.

First ready merges first. After another PR lands, run `RouteAuthorizationGuardTests` and `TestShardFilterSyncGuardTests` on the combined tree; no new CI round if they pass. **Before clearing a merge, check whether it touches the Console workflow or its paths** (`notes/lessons.md`, 2026-12-24): master's Console needs build 100. Open: #4559 (provisioning, draft), #4581 (below).

In build 99 but off: the reminder feature (#4525). Its table `sprk_docketreminder` on dev and `Rules:ReminderSweep:Enabled` each need the owner's go; until then its routes answer 503 `rules.reminder.off`.

## Merged, not published

Keep one row per surface; add the order it needs (usually BFF first; when a server route is removed or tightened, the client goes first).

| Surface | On dev | Waiting on master |
|---|---|---|
| Console | `3442e94243` | Nothing |
| Office add-ins | `6cca022eba` (last upload) | Nothing (checked ~06:25Z) |
| BFF | `437893234b` | #4592 `1e5e79a593` (rules-engine): server code plus a field-security change on `sprk_rulesimulation`; order and the owner's go to be settled with rules-engine. No BFF restart before the owner's NDA test |

## Steps for each BFF build

Procedure: `docs/procedures/dev-bff-deploy-coordination.md`. Plus: read "Failed: 0" in every CI job log (count the logs), four switches absent by name (`Rules:IpRenewals`, `Rules:MissSweep`, `Rules:ReminderSweep`, `ContractAgents:EngineOperations`), no `sprk_processingjob` with `sprk_jobtype` 7 and `sprk_status` 0 or 1 from the last hour, "before" notices to word-add-in and intake, watch with `notes/gate-bff-dev.ps1`. Build plus deploy took 21 minutes.

**Owed peers' checks (each needs the owner):** ebilling: publishing rates, deleting a draft, publishing the version (cannot be undone); intake: non-internal reader view and the Front Door NDA test; messaging: #4501 with a test message. uac-r2: a refused share write (#4530) has not occurred yet.

## Conditions for later builds (peers' information)

- **#4506 ebilling, outside dev:** the BFF writer profile first needs create, update and read on `sprk_ratecard.sprk_procedureversion`.
- **Dev engine job image swap (contracts-r2): checked, NOT approved.** Job `spaarke-intake-job-dev`, resource group `SharePointEmbedded`, container `intake-engine`, registry `sprkcontrolplanedevacr`, repository `sprk-intake-engine`.
  - New `sha256:f2e7beffb2eca63a7689f370429652891b2f840d94de336fee2a3f009688219f` (built from `35ec5014ab`, run 51482362198); running now, and the rollback, `sha256:81b77e8ec6943f2dd352b1ce590fe67890d8d13d893d451d840df2db248822f5`. Both are in the registry (checked 02:35Z); no execution running, the last one was 2026-12-10.
  - intake agrees (reported by contracts-r2, 2026-12-24), image only, run by me, and only AFTER the owner's Front Door NDA test has passed segment, redline and return on the live build with the current image. contracts-r2 tells me when. If the owner wants it sooner, ask intake first.
  - Waits for: that test; the owner's go; no execution running right before the update.
  - Steps: no running execution; BEFORE notice to intake; record env names, scale rule, identity, timeout; `az containerapp job update -n spaarke-intake-job-dev -g SharePointEmbedded --image <repository@digest>` and nothing else; read back state, digest and the unchanged settings; LIVE notice to intake and contracts-r2; intake's check (one synthetic NDA, needs the owner's yes there; pass = both engine jobs complete and the run reaches Awaiting approval). On anything else, roll back first, then investigate: the same command with the rollback digest. The BFF switch stays unset.
- **IP branch:** needs rules tasks 408b-1 and 405n part 1 together, IP's live steps on dev, a master merge uac-r2 has read, and the owner's go.
- **Task 405h:** the BFF application user must be in "Spaarke Rules Engine Field Writers" first; engine jobs off during deploy or rollback of that build. Steps come with its PR.
- **ci-self-hosting** (`local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`): #4579 merged `963f2e75e7` (CI and tooling only; nothing to deploy); the active PRs (#4566, #4555, #4583, #4559) are told. #4580 merged `4ba4dee2f7` (files only; Azure resources need the owner's go). Next from it: task 024, a PR that puts the runner setting on the Linux CI workflows; it asks me before merging. #4581 (production deploy window) only after the owner's go and my word that dev is free. **Not before build 100 is live and watched, or the Console's automatic publish is off:** its merge publishes master's Console, which build 99 cannot serve (told 2026-12-24). Then save the live page first and read back after. Later a `deploy-office-addins` change, with word-add-in's agreement.
- **Rules job (#4555, rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`):** stays undeployed (`deployRulesJob = false`); the first deployment needs the owner's go.
- **mcp-r3** (`local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`): tell it when the build with #4566 is live. Dev Redis (`spaarke-bff-redis-dev`, Balanced_B0, AllKeysLRU, about 1% used) is small for its 42 MB, 4-hour drafts: small files first. Its MCP route now takes 48 MiB requests (owner decision 2026-12-12; sign-in and rate limit run before the body is read); one such call can use about 250 to 420 MiB of BFF memory (#4242), so it tells me before a large test and I watch memory.

## Small items

- Tell word-add-in-r1 that deploy requests and CI questions come here.
- Fix `code-page-deploy`'s single-page guidance once `Deploy-WizardCodePages.ps1 -Name` is on master (arrives with #4397).

## Open questions for the owner

**Items 2, 3 and 4 below: APPROVED by the owner in this session, 2026-12-24 ~06:00Z.** 2: only after the owner's NDA test passes, with the rollback image restorable (both digests in the registry and the job on the rollback digest, checked 05:57Z); contract reviews stay off. 3: only the coordinator publishes the Console to dev, without asking, once the server it needs is live; the publish-on-merge trigger is to be removed (proposed for #4581). 4: merge once its checks pass and the coordinator says dev is clear.

1. **NDA test:** submit an NDA through the Front Door on dev as Tony Howe (intake). Not started at 04:35Z.
2. **Engine image swap** after that test: go?
3. **Console publishing itself on merge:** I now recommend that the coordinator publishes it (it went out ahead of the BFF on 2026-12-24; uac-r2 supports the change and says it is the second time). Needs a small change to `deploy-spaarke-ai.yml` and a line in `release-coordination.md`.
4. **#4581** production deploy window: go? Takes effect only after build 100 or once 3 is changed.

## Later: self-hosted CI runners

ci-self-hosting-r1 `design.md` §6 (on master since #4545) lists what this role will own; its task 050 delivers the runbook.
