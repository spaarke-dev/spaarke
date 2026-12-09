# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md` (every ruling of 2026-12-09 is there). **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-12.md`.
> - Private details only in `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-09 ~19:30Z (uac-r2; #3995 merged; candidate 70 in tests).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers' PRs and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. At most 2 agents at once; Opus for authorization reviews; two adversarial passes for auth or security work. |
| **Active** | **Candidate 70 build (owner go: "Yes, build 70").** Worktree `C:/wtdep70`, SHA **b929f9c416** = live 87838be08e + master a44741cf09 (with #3995, #3976, #3959, #3962, #3989). Clean merge. BFF, unit-test and ArchTests projects build. Edge precondition PASSES: no new lineage/family/regarding column (only #3995, which removes reads); #3976 is a tool schema change only, and #3959 reads no new column. **Background task bgb5b08ru**: ArchTests then the full unit suite; logs in the scratchpad (`c70-arch.log`, `c70-unit.log`, trx in `trx70`). |
| **Next action** | 1. When bgb5b08ru finishes, read both logs. Compare any failure with master (known: none expected; `DataverseEntitySchemaTests` was fixed by #3962). 2. Report SHA b929f9c416 to the owner and ask for the DEPLOY go (separate from the build go). 3. On the go: `/bff-deploy` from C:/wtdep70 (`pwsh -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev`). Send BEFORE/LIVE/GATE notices; gate with the scratchpad `gate-now.ps1 <t0>`. After deploy, expect the #3980 faults on sprk_ipfamily/sprk_ipright to stop, and the `[SECURABLE-ENTITIES] Derived …` line to show a non-zero container-owner count. Rollback = 87838be08e (C:/wtdep69). |
| **Live** | Dev BFF `87838be08e` (candidate 69), GATE PASS 2026-12-09 ~01:45Z. Dev candidates carry the specialist spike code (live + master); never ship one to a customer stamp. |

## Gates in flight (peers)
- **IP module task 030 + fix:** APPROVED with conditions (two Opus passes). C2 done (a9e19e7341, checked). **C1 in progress** (branch `ip-r1/task-030-c1`: `sprk_relatedipfamily`/`sprk_relatedipright` in `DocumentLinkFields`, so those documents are Hidden externally, narrowed, and refused storage); check that diff when it arrives. C3: the DEF-10 gate stands. The IP branch cannot reach master before task 046 (DEF-4/13, #3954). Filed #4000 (pair-only parent, predates 030).
- **rules-engine 305:** OK. C1 (caller-guard ArchTest) is due before 402. 402's create exemption is acceptable on C2–C5. Read their commits locally only: private repo, never push.
- **word-add-in #3987 extension:** the standalone attachment follows its email; the source type AND `IsEmailArchive` are written at create (internal `[JsonIgnore]`). Check their commit range before their owner's merge go; also ask them to show that no create-time reader changes behaviour.
- **ebilling PR #4004 (task 203):** NEW. Not yet reviewed; this is the next item after the checkpoint.
- **provisioning (ACME):** SHA ruled = master **e5c2fe84e9** (69 minus the spike; additive diff; contains #3722 and 154); rollback = ACME's current 582fa06fa7. They re-run the edge probe on an e5c2fe84e9 build. The move is the owner's go in provisioning-r1.
- **messaging-r4 005:** FIX FIRST outstanding; they must merge master (#3995) first.
- **bff-performance 010 (+429b00b421), 032, 033:** OK. **data-onboarding approver role:** live check PASSED (f87c9847a8); the processingjob Deep read was closed as consistent with the model.

## Owner questions open
- **Deploy go for candidate 70 (b929f9c416)**, once the tests are green.
- #3979 merge (CI); then switch the membership sync to `GetSecurableContainerOwnersAsync` (a follow-up).
- Delete the empty folders `C:/wtrv036`, `C:/wtrv036c`, `C:/wtrv030b`, `C:/wtrv3980b`.
- Older: #1548 option (a); OQ-2; #1973.

## Dev state
- Settings (owner go): `RecordRepair__Pass__GoLive`; ExternalTeamShare Writes + ReownWrites; FlaggedUserPlacement Writes; FlaggedOfficeEdit Enabled. Notification playbooks stay RETIRED (D-100). Import PCFs only through `scripts/Import-SolutionScoped.ps1`.
- **Deploy notice list (BEFORE / LIVE / GATE):** specialist-legal-agents-r1, mcp-r2, ontology-r1, field-mapping-r1, word-add-in-r1, intake-pipeline-r1, ebilling-r1, consolidation, bff-performance-r1. GATE also goes to provisioning-r1. Don't send to code-reuse-r1 (unconfirmed).

## Scratch
- Worktrees: C:/wtdep70 (candidate), C:/wtdep69 (live), C:/wtdep68, C:/wt3980 (#3995 merged; removable), C:/wt3955 (#3979), C:/wtrib (do not touch its RibbonDiff.xml). Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Perl/sed on CRLF files: match `\r?\n`, check `git diff` for hits on the wrong line, and never name a PowerShell function `R`.
- **Leave alone:** the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs`; stash e7cf90513a; `C:\wtD\scripts\logs\`; secure project `65a3fab2…`.
