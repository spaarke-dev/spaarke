# Current Task State

> **Last Updated**: 2026-12-25 evening
> **Format**: CURRENT state only; rewritten at each checkpoint. Older detail of slice 4d and 4e: this file at commit c171998a27, and notes/015-*.md.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`, master 54e9bd477f merged at c171998a27 |
| **Active** | Bring this whole branch to master in ONE PR (014, 015's load side, 016, 040, 063, 047, 048, 049, 021, 012, 030, 032). The rules-engine session 408b waits for 014, 016, 040 and 063. |
| **Next action** | PR https://github.com/spaarke-dev/spaarke/pull/4695 is open (first head b48e7331c2, master cbb43e0449 merged; Auto-fix on). NOW: (1) five red checks fixed in the worktree, being verified and committed: duplicate relationship blocks in SpaarkeMaster, deployOnboardingJob excluded in Prereqs-Recipes.Tests.ps1 (uac-r2; provider list NOT extended; provisioning-r1 confirmed the bicep at b48e7331c2, valid while infrastructure/bicep is unchanged; conditions before the switch goes on: notes/047) and guide §6.0 + NewEnvironmentContentsTests; uac-r2 findings are in (six fixes, 2026-12-25): three implementer agents work on them (a7af68e7 Bulk ledger codes; a4a79f1f family/stored-file reads, NotRepairedTables sprk_organization, approve route team check; ae716320 background reads, MigrationGuard keeps its rule + a reason code for a flag without a batch; the three gate steps before the first load are in POML 037); limits written into POMLs 034/037/061/062; no SpaarkeMaster version set here (release PR 1.6.0.0 by provisioning-r1; it must be imported in an environment before a BFF there relies on the new columns); PUSH after all of these, `sprk_importbatch` and `sprk_organization` in native-create-surfaces.json with its ribbon, the job image base and OS upgrade, cloud-init.yaml rebuilt. (2) Codex comment 5057654041: suppressed documents use up the scan of `UnindexedDocumentCatchUpJob`; an implementer agent fixes it (and checks the other guarded scans); then reply in the thread and resolve it. (3) Complete run on the new head (`run-049.ps1`; master side of `size-049.ps1` is cbb43e0449), numbers and head to uac-r2 (asked 2026-12-25 for its passes, plus a ruling on transaction writes to R1 tables). (4) Merge without asking after uac-r2 AGREE at the exact head and clean runs; tell sessions 408b, provisioning-r1 (PRQ-S-03, customer.bicep), ip-module-r1 and the release coordinator. (5) Close task 032, then 031. |
| **Owed** | The organization's import policy and registry entry. A MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled, when 4f starts, and the owner's renewal answer. 4f needs the IP merge; `DocumentLinkFields` must gain the two IP links. |
| **Open owner questions** | (1) Migrated IP rights carry renewal instruction, from-period, scope and service start: yes when the source has them (recommended; uac-r2 must also approve) / no. (2) Before the first load: the import identity's extra Read, its field security profile, and CREATE only on the communication's access record. None blocks work now. |

## State

- **Done on this branch:** 012 on DEV and in the source (its Don't Monitor section is still to be written, with 043 and 041), 021 code, 030, 032 (a542bde940, 53387160e3: one adversarial pass, fixes in; close its POML and index row after the full ArchTests run), 047 code, 049 code, 4d-4.
- **Complete run at c171998a27:** ArchTests 4,231; BFF 75,367 passed, 2 time-outs (#1633, #4594; both classes pass alone), 49 skipped; job 581, 42 skipped; Spe 431; BFF integration 424; script tests 751; package 44.181 MB on master, 44.436 MB here.
- **Merge-condition guards** (tests only): `BulkMessageSenderCensusTests`, `RecordInvariantRegistrySourceGuardTests`, the job's assembly in 15 guards.
- **To tell uac-r2 with the PR:** the transaction writes to R1 tables outside the bulk messages (`EngineEventWriter`, `CoreAncestorResolver`, `InvoiceSubmissionPersister`, and helpers that take the table) are not in the census; the host that wires the registry must be listed in the new guard, with their review.
- **The PR text says:** `ebilling-file-store.bicep` adds the `onboarding-reports` container and its role assignment to EVERY eBilling environment, also with our job off (proposed by ebilling-r1, coordination-log). List every file resolved by hand: `customer.bicep`, `customer.json`, `FieldSecurityProfiles.xml`, `RecordOwnershipResolver.cs`, `RecordCreationService.Repair.cs`, `ServiceBusClientGuardTests.cs`, the deployment guide, and those of earlier merges.
- **After the merge:** 031, then 033, 035, 034; 042 with 043; slice 4f and design 0i when the IP merge lands (IP links, `sprk_purposekey`, Restrict on delete).
- **Owner's go still needed for:** 049's live step (after 042 and 031 on DEV), 047 what-if and deploy, the roles of 021, the app role `Onboarding.OwnerAnswers`, every further DEV change.
- Test runs: scratchpad `run-049.ps1` (complete, with package size), `arch-030.ps1` (ArchTests and job tests), `pester-all.ps1`. Pester runs in pwsh with 3.4.0. ArchTests take turns on this PC.

## Open PRs / owner gates
- **PR #4312** (ADR-002 WP-1/3/7 amendment): merged to master at dbbe6ea0d4 (2026-12-15).
- Owner-gated:
  - the 002 push to SPAARKE-DATA-CLI;
  - the 003/004 DEV runs;
  - PR #3963;
  - the 036 approver role on DEV;
  - field-security profile grants for five sprk_importbatch columns before ship (tasks 022, 036). Source fix MERGED: #4389 via PR #4394 (master d2db8f778d, 2026-12-20): reader 4/0/0 + writer 4/4/4 rows in SpaarkeMaster, guarded by ScriptSecuredColumnsSourceGuardTests. The DEV grant stays an owner gate.

## Follow-ups to report
- #4266 (filed): the duplicate-id create fault is logged as Error.
- scripts/README.md (in PR #3963) still says eight landing tables.
- The 062 resync must cover the batch's projects, contacts and invoices too.
- The InvoiceAttachmentClassification producer (intake task 042) must not queue batch rows.
- The ADR-002 PR #4312 cites the contract note, which arrives with this branch.

## Standing rules (from the owner)
- Agents never commit, stash, checkout or create worktrees; the main session commits. Every live change needs the owner's OK. **Merges (owner, 2026-12-23, typed here):** this project's PRs are merged without asking each time, once checks and test logs are clean and uac-r2 has agreed any access change at that head. Deploys, DEV changes, roles and settings still need the owner's go.
- Use Remove-WorktreeSafe.ps1 only.
- Agents' break-and-restore test proofs once left a broken edit in THIS worktree (2026-12-15, RagIndexingJobHandlerTests.cs; restored). Check `git status` here before merging.
