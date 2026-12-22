# Current Task State

> **Last Updated**: 2026-12-22 (015 slice 4c PR #4415 AGREE, auto-merge on, blocked by a repo-wide YamlDotNet CVE gate)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`. Master was merged 2026-12-13 at 9ec6ae2537 (31 conflicts, both sides kept). 063 was merged at ce159bc7db and pushed. 016 was merged at 165372061d and pushed (head 48c7ea250d). |
| **Active** | 015 step 4. 4a (#4380) and 4b (#4411, live in DEV build 94) merged. **4c = PR #4415** (branch work/onboarding-015-search-number, worktree C:\code_files\spaarke-wt-onboarding-015-number, head bad7df119d): rows 9 (search index, refuse on bulk) and 10 (record number; FoldForCollation). uac-r2 AGREE at bad7df119d, field-mapping-r1 AGREE. Owner said "Yes, merge when green"; auto-merge ON. BLOCKER: CI "Dependencies audit (dotnet, transitive)" fails on YamlDotNet GHSA-r5w3-c3gf-w53h (High; fixed 18.1.2) in Sprk.Bff.Api.Tests (8.1.0 transitive) and Sprk.Provisioning.ControlPlane.Tests (18.1.0, from ControlPlane.Core.csproj:252). Pre-existing, not caused by 4c; master last passed 2026-12-21 15:08. Contract rev 4.5 applied. Then: 4d (derivations; K1 merge conditions incl. SearchIndexColumns on derived keys, before 4e), 4e (owner/secure), 4f (IP; waits on IP 029f + IpBaseDateCheck + BulkRecordWriter). Job obligations: RecordNumberTaken loader (spec in notes), K3 escape Column. field-mapping-r1 fixed the BFF renumber gap in PR #4417 (#4416). |
| **Next action** | Resolve the YamlDotNet CVE gate blocking #4415 (bump to 18.1.2 or coordinate with whoever owns it; it blocks every PR), then let auto-merge land #4415, send uac-r2 the merge SHA, remove worktree spaarke-wt-onboarding-015-number. No open owner questions. |

## Tasks

- **063 batch signals**: built and merged (branch work/onboarding-063-batch-signals, head 595523e7c8).
  - Lease-based claim, agreed with rules-engine-r1: Claimed/Done/Held, Complete/Renew → LeaseLost, 30-min lease.
  - uac-r2 conditions: createdby AND modifiedby must be the app user, else ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW. Census waiver accepted.
  - Loaded is sent while Verified or Baselining (owner).
  - Size +24,496 B; no CVEs.
  - TASK-INDEX row 063 is wip ONLY for the deferred queue Bicep. UNBLOCKED 2026-12-16: provisioning-r1 says #3514 and #2638 are long merged; edit customer.bicep and recompile customer.json from current master. Their condition: before a release that sets deployOnboardingJob=true reaches any stamp, tell provisioning-r1, so the queue and role assignments go to the owner in that stamp's H2 run (flag false changes nothing on stamps).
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
- The 030 POML still names sprk_externalidentifier.
- TASK-INDEX row 012 note is stale (the removal is done).
- The 062 resync must cover the batch's projects, contacts and invoices too.
- The InvoiceAttachmentClassification producer (intake task 042) must not queue batch rows.
- The ADR-002 PR #4312 cites the contract note, which arrives with this branch.

## Standing rules (from the owner)
- Agents never commit, stash, checkout or create worktrees; the main session commits. Every live change needs the owner's OK. No merge to master without the owner's go.
- Use Remove-WorktreeSafe.ps1 only.
- Agents' break-and-restore test proofs once left a broken edit in THIS worktree (2026-12-15, RagIndexingJobHandlerTests.cs; restored). Check `git status` here before merging.
