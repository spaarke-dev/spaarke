# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (last archived 2026-12-05 ~18:30Z).
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-06 ~04:45Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. `uac-r2` is authoritative: access gate for peers + runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION for an exact SHA (a relayed go is not a go). ≤ 2 agents at once. |
| **Live** | Dev BFF `4890f7f3fb` (C:/wtdep63), GATE PASS 2026-12-05 22:45Z. Rollback 82100e5dfb (C:/wtdep62). |
| **Merged (not on dev yet)** | #3730 → PR #3771 (4986bbd880). #3731 → PR #3773 (f847882666). |
| **#3732** | **PR #3774 open**, CI running (branch fix/uac-external-flag-cache-3732, C:/wt3732, head b9cd3f2b1f; includes master 4986bbd880). Body at scratchpad `pr3732.md`. NEXT: on green (Router AND Client lint) re-run `git merge-tree` (confirm MERGE-CLEAN printed), `gh pr merge 3774 --squash --match-head-commit <full sha>`. |
| **Candidate 64** | After #3774 merges: build from master per recipe below; carries #3730/#3731/#3732, and #3767 (mcp-r2 #3757 playbook results saved; read its diff for access impact first: it writes sprk_analysis) if merged. **Must NOT contain word-add-in 154** until its marker column exists on dev (word-add-in-r1 hold). Owner exact-SHA go needed. After LIVE: mcp-r2 re-times #3716/#3714. |
| **OQ-1 = (a) (owner, 2026-12-06)** | External Collaborators default team holds NO field-security profile. Recorded: decisions.md (4991271cc2). **Implementer agent (Opus) RUNNING** in C:/wtoq1 (branch fix/uac-191-external-team-no-reader-profile from master f847882666): extend `scripts/common/OntologyWriterUnit.ps1` to a reserved set (ontology writer + External Collaborators from config), all every-default-team scripts follow; access-marker (p2) inverted; Pester + ArchTests; docs; report-only mapping of H7b `SecureRecordSetupProcedure` (provisioning's code) + any BFF assumption. NEXT: review its diff → one adversarial pass (Opus) → suites → PR → merge → tell word-add-in-r1 (local_62e28201) and provisioning-r1 (H7b needs the same exclusion; file issue). **Until merged: no every-default-team -Apply on dev** (incl. word-add-in's Set-ThreadFlagFieldSecurity -Apply — told them). |
| **OQ-2 (open, owner)** | Owner said flagged externals use ONLY the partner SPA, never the model-driven app. Asked whether to drop the role's 28 MDA metadata privileges (Web-API-only role). No answer yet. |
| **191i** | Steps 1–3 DONE on dev. Step 2: unit `cc8d322f-0bf1-f111-a5ed-002248359bb2`, role `c40baa44-0bf1-f111-a5ed-3833c5eb8024`. Step 3 = no-op (OQ-1 a): team `ce8d322f-...` profiles 0, -Verify PASS 04:32Z. Notes in C:/wt3721 (docs/uac-191i-dev-migration) 38d9cfd9ac, a228ee9f7c, 8a45dd3ae5, NOT pushed. **Step 4 (read-only) IN PROGRESS:** the External-team-share heartbeat (every 2 min) shows writes=False, listed=0 swept=0 examined=0 teamGrants=0 sweepPassComplete=False — the sweep plans nothing. NEXT: find out why (read `SecureChildShareReconciliationJob.ExternalTeam.cs` sweep/listing; is the sweep cursor/cadence slow, or does it need flagged users placed first?) before calling step 4 done. KQL from pwsh: double-quoted pwsh string, single-quoted KQL literals (scratchpad `q191i4.ps1`). Steps 5+ each need an owner go. |
| **Access ribbon icons** | DONE. Waiting theme-r3 (local_26cca126) "Regenerate done" → re-run -Verify ×3 from C:/wtrib (master 389364da16): `pwsh -File infrastructure/dataverse/ribbon/AccessRibbons/Set-AccessRibbon.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -SecureTransitionDeployed -Verify -BeforeList C:\Users\RalphSchroeder\AppData\Local\Temp\access-ribbon-20261205-190249\before.json` |
| **Owner decisions pending** | OQ-2 (MDA privileges); candidate 64 go (when built). |

## Gates in flight (peers)
- **Intake Console door**: GATE PASS (00:03–00:33Z). intake-pipeline-r1 (local_9e0e5cb3-a0cf-483b-a2be-4dc192253bb1) sends the owner's E2E-6 submit UTC (+ row id) → check requests + owner/access on the created row.
- **#3702 search**: PASS (owner 00:24Z; told doc-twins). D-57 module requests still not exercised (spa-r4).
- **Secure census** fails every run on the same two users since candidate 58 (`q58.log`): known.
- **word-add-in-r1 task 154**: PR to come; deploy hold until marker column on dev (schema -Apply, then Set-ThreadFlagFieldSecurity -Apply/-Verify, owner go each; and only after the OQ-1 fix merges). K3 = #3750.
- **theme-r3 ribbon**: my steps done → owner Regenerate (theme-r3 session) → my -Verify ×3 → theme-r3 re-export.

## Dev state
- **BFF live `4890f7f3fb`** = 82100e5dfb + master 582fa06fa7; deploy zip 43.81 MB; dev-only patch-id 28f83e6137. Rollback `82100e5dfb` (C:/wtdep62); before `2c7a4879e3` (C:/wtdep61), `e0d810b019` (C:/wtdep53).
- Lineage: master + specialist spike 999b061224 + mcp-r2 file probe, as local merge commits, never pushed. Keep until the owner says remove.
- `RecordRepair:Pass:GoLive` UNSET. `/healthz/catalog` 503 = baseline. SPA 1d1f0c481e. Do NOT deploy SemanticSearch v1.1.95 (#3482).
- Web resources incl. `sprk_AccessLock.svg` (389364da16). ACME: production slot gated 3e619c5ed0; provisioning-r1 owns ACME.
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1 local_5b209673, doc-twins local_31d5d378, specialist-legal-agents-r1 local_a9bd8869, mcp-r2 local_d05d2f6b, mcp-r1 local_1bb4529b, ontology-r1 local_72ca5a70, field-mapping-r1 local_b58f031d, word-add-in-r1 local_62e28201, spa-r4 local_32df59f7, intake-pipeline-r1 local_9e0e5cb3, ebilling-r1 local_04b9d03a, consolidation-r1 local_eb6b8a72. GATE also to provisioning-r1 local_5ce4ec98.

## Candidate recipe (next BFF)
1. Fresh `C:/wtdepNN` detached at the live build; `git -c core.hooksPath=/dev/null merge --no-ff <master SHA>`. Conflicts with the spike/probe: union (master entries, then spike).
2. Verify: `git diff <live> <cand> -- src/server src/client/widgets | git patch-id --stable` == master range's; `git diff <master> <cand>` patch-id == previous dev-only patch-id (28f83e6137).
3. Build: scratchpad `buildNN.sh` (copy build63.sh/gate63.sh pattern).
4. Owner exact-SHA go → BEFORE → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, from the candidate worktree) → after → LIVE → gate → qNN.ps1 → GATE → checkpoint.

## Test-run lessons this session
- Full unit run takes ~80 min on this machine; host-based tests fail under load. Re-run failures in isolation before calling them real.
- ADR-038 B4 bans constructor null-guard tests (an ArchTest catches them).
- Size baseline: publish-folder total of master f816144132 = 139.23 MB (C:/wtsz, now at f847882666).

## Waiting on the owner
- OQ-2. #3323 ruling; #3424 enable; standalone invoice wizard browser check; #3423 second-identity check; hand checklists (`notes/owner-test-checklist-2026-11-13.md`, ebilling W/X, word-add-in 136-138). Partner-SPA 16:39Z notification tab (spa-r4 asked).
- Known issues on dev: #3391, #2549, #2142/#2776/#2850. Quality alerts #1821, #1906, #2866: mention only.

## My next fix round (wrap-up rule)
- **#3747** document primary rank; count affected dev rows first; re-own pass needs owner go.
- #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; secure-child `record_owner_parent_unresolved` should not fail the run.

## Scratch
- Keep: `C:/wtdep63` (live), `C:/wtdep62`, `C:/wtdep61`, `C:/wtdep53`, `C:/wt3730`, `C:/wt3731`, `C:/wt3732`, `C:/wt3721`, `C:/wticon`, `C:/wtrib`, `C:/wtsz`, `C:/wtoq1`, plus the earlier keep list. Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
