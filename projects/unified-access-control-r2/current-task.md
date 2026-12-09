# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - Master is ahead of this branch on project files: read master's TASK-INDEX and README for task status.
> - Private details only in `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-09 ~14:30Z (uac-r2, #3980 fix committed; review next).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers' PRs and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. At most 2 agents at once; Opus for authorization reviews; two adversarial passes for auth or security work. |
| **Active task** | **#3980 fix (owner: "Yes, fix it here", 2026-12-09).** Worktree `C:/wt3980`, branch `fix/3980-container-resolver-secure-tables`, commit **93ba14c289** (pushed, no PR yet). Registry gains `GetSecurableContainerOwnersAsync` (securable ∩ carries `sprk_containerid`; throws when empty; cache key v3). `RecordContainerResolver` asks it before naming the column: reverse scans in `ResolveOwningRecordAsync` + 4 forward reads. 25 test files updated (mocks get the new setup; `TestEntityCatalog.EverySecurableTableOwnsAContainer` for classify-only doubles). Tests: 13,801 pass in the access suites (the 1 fail = load-timing ProvisionProjectIdempotency, passes alone 55/55); 4 of the 8 new #3980 tests fail without the resolver change. ArchTests running in background. |
| **Next action** | 1. Read the ArchTests result. 2. Launch the Opus adversarial review of `origin/master...93ba14c289` (auth/security ⇒ 2 passes; brief: read-only, own throwaway worktree, Remove-WorktreeSafe). Focus: the empty set fails closed, the forward refusal never uses a shared fallback, cache v2/v3 coexistence, and a v2 build running beside it. 3. Fix findings, re-run, open the PR (Placement Justification: extends the existing registry, no new DI; CVE check; publish size), then bind it. 4. Tell messaging-r4: my resolver edits land beside their prepared-row branch (merge heads-up). 5. After #3979 merges, the membership sync can switch from its per-run metadata read to this registry set (follow-up). Merge = owner go; dev only via candidate 70. |
| **Live** | Dev BFF `87838be08e` (candidate 69, C:/wtdep69), GATE PASS 2026-12-09 ~01:45Z. Rollback `4db44d0870` (C:/wtdep68). Known failures: secure census, #3391, #3955/#3980 IP-table faults. |
| **Next candidate (70)** | Not built; needs the owner's go. Live 87838be08e + master; mcp-r2 wants #3976 (master ≥ 7173d90ac9); could also carry #3979 and #3980 once merged. Edge precondition and the ACME onboarding hold stand. |

## Gates in flight (peers)
- **data-onboarding 036c:** APPROVED; conditions K-a/K-b/K-d verified at 93c1fe0818. K-c (stage run on every path into Staged) gets checked when 042/045 arrive. Approver role: storedfile/importbatch/processingjob reads at **User (Basic)** only (270a2eff17); live check must use a SAME-unit file. ACME hold stands.
- **word-add-in PR #3987 (task 155):** APPROVED at b20ecc5dcf. Merge = CI (Actions billing block) + their owner's go. Pick-path gap filed as #3988.
- **messaging-r4 task 005:** FIX FIRST sent. Decision 1 = B (new CommunicationRestricted reason in ExternalDocumentNarrowing, before the internal-only continue). Decision 2 = no change. K7 → small top-level type. F1 = attachment file names in thread reads for external callers. Awaiting their fix commit for a scoped check (B touches my component).
- **bff-performance:** 032, 033, 010 (+ follow-up 429b00b421) all OK.
- **#3907 task 158 (word-add-in), CHANGES REQUESTED** (verify current state): waiting on their full fix diff after the master merge, for my scoped re-check.
- **provisioning:** #3973 APPROVED (merge = owner go there); ISS-082 #3978. ACME: (a) the edge-column probe after the 1.3.8.0 import, before the BFF move.
- Waiting on: specialist 030; provisioning ISS-080.

## Owner questions open
- Merge #3979 (the #3955 fix, head 3248d9af26) after CI; build candidate 70.
- Delete the empty folders `C:/wtrv036` and `C:/wtrv036c` (my removal was blocked).
- Older, still open: #1548 option (a); OQ-2 (External Collaborator MDA privileges); #1973 invoice-family guard review.

## Dev state
- Settings (owner go): `RecordRepair__Pass__GoLive`; ExternalTeamShare Writes + ReownWrites, FlaggedUserPlacement Writes, FlaggedOfficeEdit Enabled.
- Import PCFs only through `scripts/Import-SolutionScoped.ps1`. Notification playbooks stay RETIRED (D-100).
- **Deploy notice list (BEFORE / LIVE / GATE):** specialist-legal-agents-r1, mcp-r2, ontology-r1, field-mapping-r1, word-add-in-r1, intake-pipeline-r1, ebilling-r1, consolidation, bff-performance-r1. GATE also goes to provisioning-r1. code-reuse-r1 is UNCONFIRMED: don't send.
- Gate scripts: scratchpad `gate-now.ps1 <t0>`; App Insights via PowerShell `az rest` with a body file; no columns named `first`/`last`.

## My fix round (wrap-up rule)
#3789, #3792, #3747, #3444 part 1, #3264, #3265/#3315, #3391/#3390, #1044, #2800, #3153, #3811, #3908/#3909/#3913, #3836, #3861.

## Scratch
- Worktrees: C:/wt3980 (active), C:/wt3955 (#3979), C:/wtdep69 (live), C:/wtdep68 (rollback), C:/wtrib (do not touch its RibbonDiff.xml). Remove others only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- PowerShell scratch scripts: never name a function `R` (alias of Invoke-History); normalize CRLF before string replacement.
- **Leave alone:** the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs`; stash e7cf90513a; `C:\wtD\scripts\logs\`; secure project `65a3fab2…`.
