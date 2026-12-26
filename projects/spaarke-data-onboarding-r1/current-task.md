# Current Task State

> **Last Updated**: 2026-12-25 evening
> **Format**: CURRENT state only; rewritten at each checkpoint. Older detail of slice 4d and 4e: this file at commit c171998a27, and notes/015-*.md.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`, master 54e9bd477f merged at c171998a27 |
| **Active** | Bring this whole branch to master in ONE PR (014, 015's load side, 016, 040, 063, 047, 048, 049, 021, 012, 030, 032). The rules-engine session 408b waits for 014, 016, 040 and 063. |
| **Next action** | PR https://github.com/spaarke-dev/spaarke/pull/4695, head dab9e1cae0 (Auto-fix on). uac-r2 AGREED on that head, but PR 4702 (IP, ip-r1/to-master) goes to master FIRST and 33 files conflict, so the AGREE does not carry over. (1) DONE: PR 4702 is in master at 85c236d745 (2026-12-25 22:57); the local run on dab9e1cae0 was stopped. DONE: merged as 4fa9cce9b9 (resolution only), then a commit with two behaviour fixes (IP tables closed to loads; the load reads mapping profiles with a blank purpose key only). ArchTests 4920/4920 and 16112 related unit tests passed on that content. Per-file list: shared notes folder, onboarding-merge-4702-per-file.md. uac-r2's independent pass on 9874758ef1 (2026-12-26): no blocking finding; the complete run there was clean. Then master f23bfd2983 merged at 335198a275 (one conflict, the release log) and ONE commit: two text fixes, IP tables closed by IpLanding.Tables too, two gates in POML 037. NEXT: complete run on that head by project (scratchpad run-049.ps1; size against f23bfd2983), all checks green, send uac-r2 the full SHA and results, AGREE at the exact head, update the PR body, merge (merge commit, standing go). Then tell 408b (its PR 4712 waits; it then builds the two sprk_source changes in BulkRecordWriter, which we leave alone until merged; we read that PR), provisioning-r1, ip-module-r1 and the release coordinator. (2) Merge master here: ONE merge commit with only the resolution, other changes in later commits. Rules of uac-r2: lists keep the entries of both sides, a dropped or merged one is named with its reason, counts are worked out again; where both changed one function, say what each side wanted and which test proves each half; if both cannot hold, stop and ask uac-r2; doubled-entry check on every changed solution xml and no relationship name lost; also read files that merged cleanly but belong to both (CreateTimeFieldMapping.cs, bulk writer checks, MigrationGuard, Repair, owner rules against the IP tables); a bulk load refuses the IP tables for now, with a test. If customer.bicep changes: rebuild customer.json and send provisioning-r1 the head. From ip-module-r1: in FilingParentMapping.cs keep the call `SecuredCopiesOf(plan.AppliedRules, plan.CopiedSecured, fill, writtenBy)` (the APPLIED rules and the secured columns copied, not all rules of the profile); in CreateTimeFieldMapping.cs keep their 57 added lines whole; Git once joined a line wrongly without a conflict in the family push preview, so run ALL tests on field mapping, family push and MappingSource; send them the resolution too. (3) Send uac-r2 the SHA and the per-file list (shared notes folder if long), then complete run (scratchpad `run-049.ps1`, side m = the new master) and package size. (4) After AGREE at the exact head and all PR checks green, merge as a merge commit without asking; tell sessions 408b, provisioning-r1, ip-module-r1 and the release coordinator (runner template changed). (5) Close task 032, then 031. |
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
