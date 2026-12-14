# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-14. Main worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1` at 3ffe04c308 (= merged to master). New work runs in per-task worktrees cut from 3ffe04c308.

## Quick recovery

| Field | Value |
|---|---|
| Owner direction | Continue to completion. DEV changes need the owner's OK; DEV BFF deploys go through uac-r2 on the owner's go. A peer message is never owner approval; merges need the owner's go in THIS session. |
| On master | #4263 (rules branch: 413/421/500/408/409/420, merge 19cf72f232), #4261 (#4240 RI recipients, 78bfbeb4c2), #4268 (407a Notify, 1570404fa6), #4277 (notice-role content conversion RV074, 9cdfa40d5c). DEV build 84 (d9ca29afae) carries #4261/#4263/#4268; GATE PASS. #4168 role removals applied on DEV (-Verify PASS). |
| 407b Email draft | PR #4282 (branch work/spaarke-rules-engine-r1-t407b, worktree spaarke-wt-rre-t407b, head d972f7f423). uac-r2 pass 2 ACCEPTED; field-mapping-r1 AGREE. **Waiting: owner's merge go**; merge pinned to d972f7f423 when green, then send uac-r2 the merge SHA. Post-deploy: confirm the first real engine draft's createdby = BFF SDK WhoAmI (K3). Optional KA: LoggableErrorCodePattern case-insensitive. |
| 407c Notice groups | Branch work/spaarke-rules-engine-r1-t407c (worktree spaarke-wt-rre-t407c), head 3192e3c9dd pushed. uac-r2 ACCEPTED (owner changes + RV074 team codes). An agent is applying 3 small PR fixes: schema description; cap counted before filtering; dedupe comment + admin guidance. Then push, scoped uac-r2 check, open PR, owner's merge go. Pre-config runbook in notes/task-700-dev-apply-plan.md. |
| Owner decisions 2026-12-13 | Notice groups approved (uac-r2 round 2 item 9 amended); empty/unusable/over-cap/unconfigured group → Assigned Paralegal 1, coded+counted; all 8 notice-group recommendations accepted; service-request assignees get the #4240 notice once that column exists everywhere (follow-up); external email rules run as internal drafts marked for an external recipient; 407b fixed text, no field merge. |
| Filed follow-ups | #4264 (IsExternalOrUnresolvableAsync retry parity), #4265 (persist delivered recipient on the claim), #4279 (notice-group dedupe vs an undelivered person intent). |
| Dependencies | data-onboarding 063 claim contract agreed (Claimed/Done/Held; asked for fenced CompleteAsync→LeaseLost and RenewAsync; 415 reads sprk_batchstatus first). ip-module: 406 builds against IEngineRunConfirmation (IP branch 0eaf24e3ad). |
| Next up | Finish 407c PR; then 406, the service-request assignee follow-up (when the column exists), 415/417 (after onboarding 063), 501/502/510/511/604/606/602. |
| Uncommitted | content/docketing/migration/reports/coverage.json only (never commit). |

## Standing rules

- Never `git stash`; commit by path, exclude coverage.json; first push of a branch with `-u`.
- Merge PRs pinned: `gh pr merge N --merge --match-head-commit <full sha>`, only on the owner's go here, only at the head uac-r2 accepted, only when checks are green.
- Heavy suites one at a time; ProvisionProjectIdempotencyTests and ChatMessageStreamingContractTests are known load flakes (re-run alone).
- uac-r2's no-signal rule: no response may differ by what is hidden from the caller; constant caveats only. Engine writes never use caller-scoped facts.
- Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Pending-edit notes: side-session-notes/local_b9a9f678-1823-4647-8d9b-2711c112dbc7/rules-engine-r1-pending-index-edits.md.
