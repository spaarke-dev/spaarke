# Current Task State

> **Last Updated**: 2026-12-23 (4d-3: building uac-r2 ruling R1)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`. Master was merged 2026-12-13 at 9ec6ae2537 (31 conflicts, both sides kept). 063 was merged at ce159bc7db and pushed. 016 was merged at 165372061d and pushed (head 48c7ea250d). |
| **Active** | 015 step 4. 4a, 4b, 4c live in DEV build 95. **4d-1 MERGED** (#4461, 8cfee131984e; uac-r2 told; live with their next BFF build). 4d design, reviews and rulings: notes/015-invariant-registry.md "Slice 4d: design". Order: 4d-2 (stamp taxonomy move, then stamp derivation), 4d-3 (Access Permission; sprk_accessinheritance derived, option B; column-supply table), 4e (owner/secure), 4d-4 (mapping), 4f (IP). Review passes (uac-r2): one for 4d-2, two for 4d-3 and 4d-4; field-mapping-r1 reviews 4d-2 and 4d-4. Load-side rulings of 2026-12-22 (DEF-45, loader identity, Restrict, renewals) are bound in tasks 034, 037, 039, 049 (new) and 070; reconcile capacity in notes/import-staging-plan.md. |
| **Next action** | **4d-3 is PR #4507** (branch `work/onboarding-015-accesspermission`, worktree `C:/code_files/spaarke-wt-onboarding-015-ap`, pushed head 30c41a42a0). **uac-r2: both passes AGREE at 0e7586cd33**, on condition of the full runs. **Run done 2026-12-23:** BFF suite clean but for one time-out that passes alone; size +29,976 raw, +21,688 compressed; ArchTests found one real failure (PrivateContextColumnGuardTests), fixed in 017471878f; uac-r2 told. CI unit logs on 0e7586cd33 read: clean. 30c41a42a0 (uac-r2: a reference bound by alternate key is private) has full ArchTests 3,637 green. **uac-r2: AGREE at 30c41a42a0.** Open: the owner's merge go; CI on 30c41a42a0 must be green (ArchTests is blocking) and its unit logs read. Before asking to merge, read the CI unit test job LOGS for "Failed!" (the jobs show success either way). **No owner merge go yet.** Next slice 4d-4: its design opens with the 4e conditions (coordination-log.md). **uac-r2 ruling R1 (2026-12-23), built:** on an Update the load may RAISE a level only when every filing lookup and the pair were stored empty and read, the stored level is Standard or empty, a readable access record is empty (a communication's unread one is a known limit), and the judgment completed and is stricter. Value only, never the record. `RaisedAccessPermission` (new shared type) gives its value only for the judged row version; the bulk writer refuses the unknown type until taught. **Then:** uac-r2 reads the last diff. Then the owner's merge go (asked, not answered). **Owed on this branch after the merge:** teach `BulkRecordWriter.ApplyDecision` the raise (`For(row.Stored.RowVersion)`; updates already use IfRowVersionMatches), with tests that the version sent is the one passed and that a conflict writes nothing. **uac-r2 conditions for 4e, before any table opens:** coordination-log.md, 2026-12-23 (five). **After it:** 4e (owner and Secure), then 4d-4 (field mappings), 4f (needs the IP merge; `DocumentLinkFields` must gain the two IP links). Import identity: CREATE only on the communication's access record. **Owed:** the organization's import policy and registry entry; a MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled and when 4f starts. **Owner answered 2026-12-22:** field mappings same as Repair, secured values included (D-ON-26). **Open owner questions:** (1) migrated IP rights carry renewal instruction, from-period, scope, service start: yes when the source has them (recommended; uac-r2 must also approve) / no; set-by and set-on stay empty; tell ip-module-r1 the answer. (2) the migration identity's extra Read and field security profile (same note), before the first load. |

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
