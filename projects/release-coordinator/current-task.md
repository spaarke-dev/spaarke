# Current state — release-coordinator

> **Last Updated**: 2026-12-23 ~22:15Z. State, not history: rewrite at every checkpoint.
> Deployed work: `notes/deploy-log.md`. How-to, and uac-r2's handover: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | #4565 (field-mapping, thread list paging): conversation page building in `C:\wtcp-668569bc` from `668569bc6b`; not deployed. Asked messaging-r4 (page owner) to agree. BFF waits for #4397 |
| **Last done** | #4567 (ebilling: Rule Review page), #4562 (ebilling: read-only Procedure forms, version ribbon) and both messaging PCF controls, live and verified on dev (`notes/deploy-log.md`) |
| **Next action** | On messaging's yes: build the page, deploy with `Deploy-WebResourceInline.ps1`, read back (marker "Couldn't load more threads."), log, tell field-mapping and messaging, remove the worktree. When contracts-r2 sends the merge SHA of #4397: release the held PRs, then "Then: the BFF deploy" below |

## Pull request

#4563 (this branch): notes and the settings count only. Auto-fix is on. Merge it once CI is clean and no review finding is open.

## Owner decisions in force

- Dev BFF deploys are on hold until #4397 is on master, then master is deployed. No branch candidates.
- Restore points: standing rule 10 in `CLAUDE.md`.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 97 `edd015abb0` (`deploy/build97` = master `b52043428c` + unmerged #4397; not on master), since 2026-12-23 13:13:26Z, 245 settings | Build 96 `677b7e8079` from `C:\wtdep96`; no snapshot of 97 yet. OpenAI key rotated 22:05Z: two settings are now Key Vault references; never restore them from an older snapshot |
| Console `sprk_spaarkeai` | `668569bc6b` (merge workflow, 23:30Z, #4565 marker present; read it back again if a later merge redeployed it) | Restore points |
| `sprk_communicationconversationpage.html` | `095fe54491` (20:07Z) | Restore points |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest CommunicationMessageActions 1.0.14 and CommunicationConversationPanel 1.18.18 (`b6e96807ac`) | Previous solution version |

## Waiting for the first master BFF build

#4540 (uac-r2), #4507 (data onboarding), #4515 (word-add-in), #4463 #4450 #4534 #4550 (intake), #4480 #4535 #4513 (rules engine), #4549 (messaging), #4568 (field-mapping, `1e60f7f28e`). Pages for #4534 and #4549 are already live.
Not BFF: #4521 (Dataverse solution, rules engine), #4519 (provisioning control plane), #4499 (workflow file only).

## #4397 (contracts-r2) and the merge order

- Head `47b2ac7756`: that session reports the owner's merge go; CI was running at the last look (50 pass, 7 pending); uac-r2's agreement on this head not seen yet. Its session merges and sends the SHA.
- **When it lands, tell:** rre-412 (`local_52bf83b9-7ac4-4740-9c89-e8672c8ec736`, holds #4525); ebilling (holds #4506); and mcp-r3, data-onboarding, ip-module, ci-self-hosting (hold any PR that edits `projects/INDEX.md`).
- Until then check every merge request against #4397's files (`git merge-tree --write-tree --name-only origin/master <head>`).

## Then: the BFF deploy

1. Read uac-r2's records and copy its gate query (paths in `notes/lessons.md`).
2. Fix the SHA on master; check Router on it; send it to uac-r2 (access review) and intake; collect OKs from every project in the waiting list.
3. Snapshot build 97 (fresh, after the 22:05Z key rotation); run the gates; check by name that `Rules:IpRenewals:Enabled`, `Rules:MissSweep:Enabled` and `ContractAgents__EngineOperations__Enabled` are off.
4. Deploy, read back, watch 30 minutes, log, then notices.

**Notices owed after it:** contracts-r2 (dev is free for its read-only check of profile routes and the MCP tool list; the build first brings `7b8aa47543`); intake (non-internal reader view, and #4550); messaging (#4501); word-add-in (timing comparison); rules engine including rre-414; uac-r2 (#4530 refused-share code).

## Conditions for later builds (peers' information)

- **#4506 ebilling:** after #4397 it merges master in, gets uac-r2 and ontology-r1 to read the new head, merges, sends the SHA. Deploy the BFF, then `src/solutions/ProceduresPage`; ebilling checks. Outside dev, the BFF writer profile first needs create, update and read on `sprk_ratecard.sprk_procedureversion`.
- **#4525:** its reminder table must exist on dev before the feature is used (schema change: owner's go).
- **IP branch:** needs rules tasks 408b-1 and 405n part 1 together, IP's live steps on dev, a master merge uac-r2 has read, and the owner's go.
- **Task 405h:** the BFF application user must be in "Spaarke Rules Engine Field Writers" first; engine jobs off during deploy or rollback of that build. Steps come with its PR.
- **ci-self-hosting tasks 024 and 025** (wide workflow PRs): sequence them when announced.

## Small items

- **CommunicationConversationPanel 1.18.19:** the panel bundles #4565's component. Asked field-mapping-r1 for a bump PR agreed with messaging; deploy with `pcf-deploy` when the merge commit arrives.
- **#4572 (field-mapping, BFF access check, not merged):** no request yet; uac-r2 agreed at `a7228cf04b` per field-mapping.
- **#4570 (ebilling, not merged):** fixes the version form's hidden button. ebilling sends the merge commit and the ribbon steps for both tables; then a second ribbon deploy.
- Tell word-add-in-r1 and provisioning-r1 that deploy requests and CI questions come here.
- Fix `code-page-deploy`'s single-page guidance once `Deploy-WizardCodePages.ps1 -Name` is on master (arrives with #4397).

## Open questions for the owner

None.

## Later: self-hosted CI runners

ci-self-hosting-r1 `design.md` §6 (on master since #4545) lists what this role will own; its task 050 delivers the runbook.
