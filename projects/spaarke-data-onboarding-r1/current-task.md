# Current Task State

> **Last Updated**: 2026-12-20 (015 slice 4b: commits 1-4 pushed; uac-r2 pass 1 fixes pending)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`. Master was merged 2026-12-13 at 9ec6ae2537 (31 conflicts, both sides kept). 063 was merged at ce159bc7db and pushed. 016 was merged at 165372061d and pushed (head 48c7ea250d). |
| **Active** | 015 step 4 slice 4b (row 2 access columns, NEW-3, U2/U4/U10). Worktree C:\code_files\spaarke-wt-onboarding-015-access, branch work/onboarding-015-access-columns, pushed; NO PR yet. Commits: 0dc30b2355 characterization baseline; ae39bed0d5 refactor to shared AppOnlyColumnRule (record byte-identical); dcc138e435 one normaliser + malformed keys (B' order; 913 null->refused only); 00880cf1a8 diff script; b6524a36d1 AccessColumnsCheck registered + writer-only mismatch Warning + copy pins. Design and all uac-r2/field-mapping-r1 conditions: notes/015-invariant-registry.md "Slice 4b". Filed #4408 (copies) and #4409 (externalobjectidkey gap). Publish-size measurement was running in background (pub-master vs pub-4b in C:\tmp; temp worktree C:\tmp\wt-master-pub to remove with Remove-WorktreeSafe.ps1). |
| **Next action** | Fix uac-r2 Opus pass 1 (CHANGES) on top of b6524a36d1: (1) append padded forms "sprk_threadtype @odata.bind" and "sprk_accessinheritance @odata.bind" to the characterization column list (deliberate refused->refused code changes, signed off); (2) diff script counts every refused->other code as forbidden except an explicit printed allow-list of those two (by table, key, identity); (3) notes: K malformed check reaches only the app-only path callers (not UpdateRecordActionCore:211 confirmed proposal, not RCS:573 system create); K ParentLineage:1615 default unreachable. Then publish-size delta + CVE in PR, open PR, uac-r2 pass 2. OPEN OWNER QUESTION: task 063 Bicep edit now or hold. Old worktrees to remove: spaarke-wt-onboarding-015-mapping, -015-stamps, -column-sets, -015-registry, spaarke-wt-fix-4389. |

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
