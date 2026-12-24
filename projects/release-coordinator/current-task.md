# Current state — release-coordinator

> **Last Updated**: 2026-12-24 ~01:40Z. State, not history: rewrite at every checkpoint.
> Deployed work: `notes/deploy-log.md`. How-to, and uac-r2's handover: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | Build 99 `d5723217e0` is live on the dev BFF, watch PASSED 04:24:10Z. `sprk_procedurespage` from the same commit is live since 04:28:46Z; ebilling's import check passed. Nothing is deploying |
| **Next action** | Build 100, candidate `437893234b` (#4555, #4566, #4584 since 99). Built ahead in `C:\wtbffe-43789323b` by `C:\tmp\b99\build100.ps1` (log there; "BUILD OK" is needed). CI green (19 job logs, 0 failed, 86,110 passed; fewer than 89,188 because #4579 stopped running the seam tests twice, no test file deleted); uac-r2 AGREE; rollback snapshot of build 99 `deploy/rollback/wwwroot-20261224T043812Z` (190 files, exact version). All OKs in. Still needs: BUILD OK, gates 4 to 6, and no restart during the owner's NDA test or messaging's #4501 check. Then the Console |
| **After build 100** | Publish the Console again (restored to `35ec5014ab` at 04:18:45Z, see the deploy log). Before that: no publish of `sprk_creatematterwizard` or `sprk_createprojectwizard` from `3442e94243` or later; count matters and projects created on dev since 03:55Z once more (0 at 04:19Z; an open tab can still run the faulty page) |
| **Then** | 2. From ~05:20Z on 2026-12-24 (session cron b9b080a0, lost if the session ends): `scripts/ebilling/Deploy-EbillingProcedureRibbon.ps1 -Table <sprk_procedureversion, sprk_procedure> -Verify`, 8 times each, read-only. All pass: log it, tell ebilling (`local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6`). Otherwise wait; never re-import |
| **Cleanup** | After build 99's watch: remove `C:\wtbffe-d5723217` and `C:\wtbffe-d5723217b` |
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
| BFF | Build 99 `d5723217e0` (master), since 2026-12-24 03:54:09Z, 245 settings | Build 98 `35ec5014ab`: snapshot `deploy/rollback/wwwroot-20261224T030605Z`. OpenAI key rotated 2026-12-23 22:05Z: never restore those two settings from an older settings snapshot |
| Console `sprk_spaarkeai` | `35ec5014ab`, restored 2026-12-24 04:18:45Z, sha `c8b40fc1…` | Restore points |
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

**Rolling back 100 to 99 after the new Console is published: restore the Console too** (`sprk_spaarkeai-20261224T012852Z.html`).

**Watch for:** uac-r2: MCP 4xx/5xx and saves with an unknown outcome, refused share codes, finance routes, start-up, switched-off jobs. mcp-r3: start-up "widget is not embedded" or an exception naming RecordUpdateService, RecordDraftStore or RecordPrefill = stop; Redis memory and evictions. ai-consolidation: one matter and one project pre-fill. **Read-back extra:** an unauthenticated `PUT /api/v1/child-records/sprk_project/<guid>/matters/<guid>` answers 401, not 404 or 405. After the new Console: one matter and one project created, linked, and the project filed under the matter (ask mcp-r3).

**Then the page with #4583:** ebilling said go (04:44Z). It is built from `437893234b` in `C:\wtpage-43789323` after the BFF build; publish it, save the live bytes first, tell ebilling.

## Merges and the next build

Holds for #4397 are released. **Merge rule for the waiting PRs (next build):** first ready merges first; #4566, #4555 and #4579 have no pairwise text conflict (02:05Z). After another lands, run RouteAuthorizationGuardTests on the combined tree; no new CI round if it passes. Also in the next build: #4559. **Merged for the next build:** #4578 `062ad7bfae` (field-mapping; no settings, schema or re-seed); #4525 `5d32d5dde5` (rre-412; ships off, routes answer 503 while off; its table on dev and the switch each need the owner's go); #4577 `e40b871bcc` (data-onboarding; shared library only); #4506 `d5723217e0` (ebilling; no setting, schema or role step on dev). **After that BFF build, never before:** web resource `sprk_procedurespage` from the same commit or later (`src/solutions/ProceduresPage`); then ebilling checks import, publish and delete.

## Steps for each BFF build

Procedure: `docs/procedures/dev-bff-deploy-coordination.md`. Plus: read "Failed: 0" in every CI job log (count the logs), four switches absent by name (`Rules:IpRenewals`, `Rules:MissSweep`, `Rules:ReminderSweep`, `ContractAgents:EngineOperations`), no `sprk_processingjob` with `sprk_jobtype` 7 and `sprk_status` 0 or 1 from the last hour, "before" notices to word-add-in and intake, watch with `notes/gate-bff-dev.ps1`. Build plus deploy took 21 minutes.

**Owed for build 98 (peers' checks, each needs the owner):** intake: non-internal reader view and the Front Door NDA test; messaging: #4501 with a test message. uac-r2: a refused share write (#4530) has not occurred yet.

## Conditions for later builds (peers' information)

- **#4506 ebilling, outside dev:** the BFF writer profile first needs create, update and read on `sprk_ratecard.sprk_procedureversion`.
- **#4525 (merged):** its reminder table must exist on dev before the feature is used (schema change: owner's go).
- **Dev engine job image swap (contracts-r2): checked, NOT approved.** Job `spaarke-intake-job-dev`, resource group `SharePointEmbedded`, container `intake-engine`, registry `sprkcontrolplanedevacr`, repository `sprk-intake-engine`.
  - New `sha256:f2e7beffb2eca63a7689f370429652891b2f840d94de336fee2a3f009688219f` (built from `35ec5014ab`, run 51482362198); running now, and the rollback, `sha256:81b77e8ec6943f2dd352b1ce590fe67890d8d13d893d451d840df2db248822f5`. Both are in the registry (checked 02:35Z); no execution running, the last one was 2026-12-10.
  - intake agrees (reported by contracts-r2, 2026-12-24), image only, run by me, and only AFTER the owner's Front Door NDA test has passed segment, redline and return on build 98 with the current image. contracts-r2 tells me when. If the owner wants it sooner, ask intake first.
  - Waits for: that test; the owner's go; build 98's watch passed; no execution running right before the update.
  - Steps: no running execution; BEFORE notice to intake; record env names, scale rule, identity, timeout; `az containerapp job update -n spaarke-intake-job-dev -g SharePointEmbedded --image <repository@digest>` and nothing else; read back state, digest and the unchanged settings; LIVE notice to intake and contracts-r2; intake's check (one synthetic NDA, needs the owner's yes there; pass = both engine jobs complete and the run reaches Awaiting approval). On anything else, roll back first, then investigate: the same command with the rollback digest. The BFF switch stays unset.
- **IP branch:** needs rules tasks 408b-1 and 405n part 1 together, IP's live steps on dev, a master merge uac-r2 has read, and the owner's go.
- **Task 405h:** the BFF application user must be in "Spaarke Rules Engine Field Writers" first; engine jobs off during deploy or rollback of that build. Steps come with its PR.
- **ci-self-hosting** (`local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`): #4579 merged `963f2e75e7` (CI and tooling only; nothing to deploy); the active PRs (#4566, #4555, #4583, #4559) are told. #4580 merged `4ba4dee2f7` (files only; Azure resources need the owner's go). Next from it: task 024, a PR that puts the runner setting on the Linux CI workflows; it asks me before merging. #4581 (production deploy window) only after the owner's go and my word that dev is free. **Not before build 100 is live and watched, or the Console's automatic publish is off:** its merge publishes master's Console, which build 99 cannot serve (told 2026-12-24). Then save the live page first and read back after. Later a `deploy-office-addins` change, with word-add-in's agreement.
- **Merged, for the build after 99:** #4555 `ccb136968f` (rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`; no setting; the rules job stays off, `deployRulesJob = false`, and its first deployment needs the owner's go). Its first secret scan is master CI run 51502393855: send any finding to rre-414.
- **Also for that build:** #4584 `437893234b` (ebilling, #4533; server only, one file, no other step, page order does not matter).
- **Also for that build:** #4566 `3442e94243` (mcp-r3): BFF before any rebuilt Create Matter or Create Project bundle; the deploy script now builds 7 widgets; no setting found. No restart while the owner's NDA test or messaging's #4501 check runs. **Publish the Console again after it.** Any merge touching the Console or shared client code before then republishes it: read back and restore.
- **mcp-r3** (`local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`): tell it when the build with #4566 is live. Dev Redis (`spaarke-bff-redis-dev`, Balanced_B0, AllKeysLRU, about 1% used) is small for its 42 MB, 4-hour drafts: small files first. Its MCP route now takes 48 MiB requests (owner decision 2026-12-12; sign-in and rate limit run before the body is read); one such call can use about 250 to 420 MiB of BFF memory (#4242), so it tells me before a large test and I watch memory.

## Small items

- Tell word-add-in-r1 that deploy requests and CI questions come here.
- Fix `code-page-deploy`'s single-page guidance once `Deploy-WizardCodePages.ps1 -Name` is on master (arrives with #4397).

## Open questions for the owner

"Deploy SpaarkeAi" publishes the Console to dev on every matching master merge, outside this queue (raised by uac-r2): keep it automatic, or put it under the coordinator? Recommendation: keep, and say so in `release-coordination.md`.

## Later: self-hosted CI runners

ci-self-hosting-r1 `design.md` §6 (on master since #4545) lists what this role will own; its task 050 delivers the runbook.
