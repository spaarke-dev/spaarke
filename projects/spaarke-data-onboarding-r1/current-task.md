# Current Task State

> **Last Updated**: 2026-12-15 (tasks 063 and 016 merged into the branch; 015 steps 2 and 3 next)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`. Master was merged 2026-12-13 at 9ec6ae2537 (31 conflicts, both sides kept). 063 was merged at ce159bc7db and pushed. 016 was merged at 165372061d, locally, NOT pushed yet. |
| **Active** | Verifying the 016 merge. Background run: build, full ArchTests, filtered BFF tests and job tests. Uncommitted: the 036a test fix in `tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.ImportBatchStampCitation.cs` (processingjob is now writer-only, so the refile answer is Invalid, not Denied; it failed at 9ec6ae2537 too). |
| **Next action** | 1. When the run is green: commit the 036a test fix, measure the 016 publish delta (fresh worktrees of 165372061d~1 and HEAD under C:\tmp\pubsize; remove them with Remove-WorktreeSafe.ps1), write it in notes/016-migration-guard.md, push. 2. Then start 015 step 2 (mapping core) as a PR off master, which has 407b (e0af18050e) and #4220 (432693bf2f); field-mapping-r1 reviews. |

## Tasks

- **063 batch signals**: built and merged (branch work/onboarding-063-batch-signals, head 595523e7c8).
  - Lease-based claim, agreed with rules-engine-r1: Claimed/Done/Held, Complete/Renew → LeaseLost, 30-min lease.
  - uac-r2 conditions: createdby AND modifiedby must be the app user, else ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW. Census waiver accepted.
  - Loaded is sent while Verified or Baselining (owner).
  - Size +24,496 B; no CVEs.
  - TASK-INDEX row 063 is wip ONLY for the deferred queue Bicep. provisioning-r1 has not answered about #3514 and #2638 touching customer.bicep; messaging-r4's #4181 is already merged.
- **016 MigrationGuard**: built, reviewed (opus) and re-checked (sonnet); fix commits 6e4a335ef3, 41d33de462, 52fd7aa552, 80241cf508. Owner decisions 2026-12-14:
  - RolledBack is not suppressed;
  - interactive reads are tolerant (LandingColumnProbe), so the BFF may deploy before 012;
  - E-2: access reconcilers unguarded;
  - E-3: follow-up for 041/045;
  - E-4: sprk_invoice gets a lookup-only landing spec; Rule 4 and EligibleApproverRefresh are guarded;
  - E-5: RecordSyncJob is guarded, and 062 resyncs on release (POML note).
  - Row 016 is wip ONLY for E-1 (the Signals/rules test waits for 041 and PR #4263).
- **015**: step 3b part 1 is merged (PR #4220, 432693bf2f). Steps 2 and 3 are next, each a PR off master.

## Open PRs / owner gates
- **PR #4312** (ADR-002 WP-1/3/7 amendment to master): field-mapping-r1 AGREES (history row fixed, 04b5294670). Needs the owner's go to merge.
- Owner-gated:
  - the 002 push to SPAARKE-DATA-CLI;
  - the 003/004 DEV runs;
  - PR #3963;
  - the 036 approver role on DEV;
  - field-security profile grants for five sprk_importbatch columns before ship (tasks 022, 036).

## Follow-ups to report
- #4266 (filed): the duplicate-id create fault is logged as Error.
- scripts/README.md (in PR #3963) still says eight landing tables.
- The 030 POML still names sprk_externalidentifier.
- TASK-INDEX row 012 note is stale (the removal is done).
- The 062 resync must cover the batch's projects, contacts and invoices too.
- The InvoiceAttachmentClassification producer (intake task 042) must not queue batch rows.
- The ADR-002 PR #4312 cites the contract note, which arrives with this branch.

## Standing rules (from the owner)
- Agents never commit, stash, checkout or create worktrees; the main session commits. Every live change needs the owner's OK. No merge to master without the owner's go.
- Use Remove-WorktreeSafe.ps1 only.
- Agents' break-and-restore test proofs once left a broken edit in THIS worktree (2026-12-15, RagIndexingJobHandlerTests.cs; restored). Check `git status` here before merging.
