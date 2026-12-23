# Current Task State

> **Last Updated**: 2026-12-22 (4d-2 in PR #4486, in review)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`. Master was merged 2026-12-13 at 9ec6ae2537 (31 conflicts, both sides kept). 063 was merged at ce159bc7db and pushed. 016 was merged at 165372061d and pushed (head 48c7ea250d). |
| **Active** | 015 step 4. 4a, 4b, 4c live in DEV build 95. **4d-1 MERGED** (#4461, 8cfee131984e; uac-r2 told; live with their next BFF build). 4d design, reviews and rulings: notes/015-invariant-registry.md "Slice 4d: design". Order: 4d-2 (stamp taxonomy move, then stamp derivation), 4d-3 (Access Permission; sprk_accessinheritance derived, option B; column-supply table), 4e (owner/secure), 4d-4 (mapping), 4f (IP). Review passes (uac-r2): one for 4d-2, two for 4d-3 and 4d-4; field-mapping-r1 reviews 4d-2 and 4d-4. Load-side rulings of 2026-12-22 (DEF-45, loader identity, Restrict, renewals) are bound in tasks 034, 037, 039, 049 (new) and 070; reconcile capacity in notes/import-staging-plan.md. |
| **Next action** | (1) **4d-2 is PR #4486**, head 8edd451dda (uac-r2's review fixes), worktree C:\code_files\spaarke-wt-onboarding-015-stamp clean. Diff c498025e5c..8edd451dda is with BOTH reviewers; uac-r2 AGREES at this head (condition: no `Failed!` in the CI logs); field-mapping-r1 AGREES at this head too (condition: CI green). ONLY CI is left before the merge. Note for any later change of the check list: the moved-pair rule relies on NEW-7 staying registered on both tables. After the merge: send uac-r2 the SHA (build 97) and tell ip-module-r1 its merge must add both IP lookups to `CoreAncestorTaxonomy` and take them out of `R1UnsupportedRegardingLookups`. PR body is current. Read the CI logs (workflows CI and CI Standalone Checks) for `Failed!`, not only the check colour. The repo is PUBLIC: PR, commit and note text states rules, never gaps. **Owner 2026-12-22: "Yes, merge when green"** = merge #4486 (merge commit) once uac-r2 and field-mapping-r1 approve the final head AND its checks pass. Then tell uac-r2 the merge SHA, remove the worktree (Remove-WorktreeSafe.ps1), start 4d-3. **IN PROGRESS, uncommitted: `git merge --no-commit origin/master` in the onboarding worktree; all 11 conflicts resolved, builds clean; commit it once ArchTests and the BFF suite pass (logs in the session scratchpad: arch-merge.log, dm.log).** (2) Merge origin/master into THIS branch: 726 behind, 11 conflicting files previewed (ADR-002, DATAVERSE-WRITE-PATH-ARCHITECTURE, RecordInvariantRegistry + tests, 4 ArchTests files, WriterOnlyTablesUpdateRefusalTests, OwnershipDirectory, RecordTableRulesTests). For Invariants files take master's. (3) After that merge, the owed writer work: BulkRecordWriter passes StoredColumns.All; dropped-blank test (source and derivation); a check that fails when a judged column is field-secured and the loader has no Read. Tell ip-module-r1 when 070 is about to be scheduled. **Open owner questions:** (1) bulk field-mapping exception (3b): same as Repair incl. secured values (recommended) / skip secured values / no exception; (2) migrated IP rights carry renewal instruction, from-period, scope, service start: yes when the source has them (recommended) / no. set-by and set-on stay empty. Tell ip-module-r1 the answer to (2). |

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
