# Current state — release-coordinator

> **Last Updated**: 2026-12-24 ~00:50Z. State, not history: rewrite at every checkpoint.
> Deployed work: `notes/deploy-log.md`. How-to, and uac-r2's handover: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | PCF CommunicationConversationPanel 1.18.19 (#4574, `31c3b40c7d`, asked by field-mapping-r1, messaging-r4 agrees). Background build in `C:\wtpcf-31c3b40c`; not imported |
| **Next action** | 1. When the build ends: the fresh bundle must equal the committed one apart from CR and hold "Couldn't load more threads.". Copy `bundle.js`, `ControlManifest.xml`, `styles.css` from `out/controls/*/` to `Solution/Controls/*/`; `cd Solution; pwsh -File pack.ps1`; `scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath <zip> -SolutionUniqueName CommunicationConversationPanelSolution`. Verify solution 1.18.19, job 100%, live bundle sha256 = build (ignore the `customcontrols` row). Log, then tell field-mapping (`local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`) and messaging (`local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`) |
| **Then** | 2. From ~05:20Z on 2026-12-24 (session cron b9b080a0, lost if the session ends): `scripts/ebilling/Deploy-EbillingProcedureRibbon.ps1 -Table <sprk_procedureversion, sprk_procedure> -Verify`, 8 times each, read-only. All pass: log it, tell ebilling (`local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6`). Otherwise wait; never re-import |
| **Cleanup** | Remove `C:\wtrr-7252a4c7` now and `C:\wtpcf-31c3b40c` after the import, with `Remove-WorktreeSafe.ps1` |
| **Uncommitted** | None |

Panel rollback: solution 1.18.18 (source `b6e96807ac`); live bytes `cc_Spaarke.Controls.CommunicationConversationPanel__bundle.js-20261223T221109Z` in the restore folder.

**Browser checks still to come:** ebilling for #4573 and #4570; field-mapping for #4565 (needs the owner's sign-in to dev in that session, and the owner's go for the rename step).

## Pull request

#4563 is merged. Later commits on this branch (notes only) need a new PR; none is open.

## Owner decisions in force

- Dev BFF deploys are on hold until #4397 is on master, then master is deployed. No branch candidates.
- Restore points: standing rule 10 in `CLAUDE.md`.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 97 `edd015abb0` (`deploy/build97` = master `b52043428c` + unmerged #4397; not on master), since 2026-12-23 13:13:26Z, 245 settings | Build 96 `677b7e8079` from `C:\wtdep96`; no snapshot of 97 yet. OpenAI key rotated 22:05Z: two settings are now Key Vault references; never restore them from an older snapshot |
| Console `sprk_spaarkeai` | `668569bc6b` (merge workflow, 23:30Z, #4565 marker present; read it back again if a later merge redeployed it) | Restore points |
| `sprk_communicationconversationpage.html` | `668569bc6b` (2026-12-24 00:17Z) | Restore points |
| `sprk_recorddecisions` | `28fa3ef6a6` (19:45Z) | Restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest CommunicationMessageActions 1.0.14 and CommunicationConversationPanel 1.18.18 (`b6e96807ac`) | Previous solution version |

## Waiting for the first master BFF build

#4540 (uac-r2), #4507 (data onboarding), #4515 (word-add-in), #4463 #4450 #4534 #4550 (intake), #4480 #4535 #4513 (rules engine), #4549 (messaging), #4568 `1e60f7f28e` and #4572 `d10f535eb7` (field-mapping). Pages for #4534 and #4549 are already live.
Not BFF: #4521 (Dataverse solution, rules engine), #4519 (provisioning control plane), #4499 (workflow file only).

## #4397 (contracts-r2) and the merge order

- 2026-12-24 00:50Z: #4572 changed two files #4397 also changes. contracts-r2 (`local_4b9e6f54-af11-4f41-854e-60f66968649b`) reports the combined tree with master `d10f535eb7` builds and passes the three guard classes (209/209); full ArchTests, provisioning and BFF unit tests still running. It also waits for uac-r2 to confirm its agreement still holds.
- **Merge hold (requests, not a lock) on PRs touching `src/server` or `tests/Spaarke.ArchTests`:** asked #4577 data-onboarding, #4566 mcp-r3, #4555 rre-414 (`local_40bb426b-9bac-41c2-a50a-b7093d6ec210`), #4559 provisioning (`local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`); already holding #4578 field-mapping, #4506 ebilling, #4525 rre-412. #4575 may merge.
- Head `47b2ac7756`: that session reports CI clean (60 pass, 3 skipped) and the owner's merge go. Its session merges and sends the SHA.
- **When it lands, tell everyone in the hold above**, plus ip-module and ci-self-hosting (hold any PR that edits `projects/INDEX.md`, as do mcp-r3 and data-onboarding).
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

- Tell word-add-in-r1 that deploy requests and CI questions come here.
- Fix `code-page-deploy`'s single-page guidance once `Deploy-WizardCodePages.ps1 -Name` is on master (arrives with #4397).

## Open questions for the owner

None.

## Later: self-hosted CI runners

ci-self-hosting-r1 `design.md` §6 (on master since #4545) lists what this role will own; its task 050 delivers the runbook.
