# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-06 ~07:10Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text). New today: `private-191e-placement-unit-guard.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. `uac-r2` is the authority: the access gate for peers, and it runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. ≤ 2 agents at once. |
| **Live** | Dev BFF `4890f7f3fb` (C:/wtdep63), GATE PASS 2026-12-05 22:45Z. Rollback 82100e5dfb (C:/wtdep62). |
| **Candidate 64** | `4ade5f9186` (C:/wtdep64) = live 4890f7f3fb + master 1d8f6e0a59 (#3730, #3731, #3732, #3767 + master). Patch-ids verified (server/widgets 363548d80d = master range; dev-only 28f83e6137). No 154. Built and green (`build64.log`): BFF 0 warnings, unit tests in the changed areas 31,474 pass, ArchTests 3,014. **ASKED THE OWNER for the exact-SHA go; no answer yet.** On go: BEFORE notice → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, from C:/wtdep64) → LIVE → gate (copy gate63.sh) → GATE → checkpoint. After LIVE: mcp-r2 re-times #3716/#3714 and checks #3767. |
| **OQ-1 = (a)** | DONE: PR #3784 MERGED as **3b09e06f6a** (scripts keep the External Collaborators team off every profile). Told provisioning-r1 and word-add-in-r1. The every-default-team -Apply hold is lifted on my side. |
| **#3780 (H7b, provisioning-r1)** | Their branch fix/h7b-external-collaborators-no-profile (procedure 15; refuses the team in any profile; refuses a unit that is the root, the customer unit, or not a direct child of the root). They merge master, drop my two "#3780" clauses, then send the PR for my GATE. |
| **191e placement guard** | Branch fix/uac-191e-placement-unit-guard (C:/wt191e): acef2f6e70 + fix round 412d3697c7. NOT pushed. Two Opus passes done (A: no F; B: F1–F4, all fixed). Decision recorded (decisions.md 573e513908): revokes only on team-count/role problems; refuse on collision or customer unit. **RUNNING:** a scoped Opus re-check of the fix diff, and the full suites (`suites191e.log`). Filtered tests 640/640 and ArchTests 3,014/3,014 already pass. NEXT: on a clean re-check plus suites → publish-size delta (vs master) + CVE → push → PR (neutral text; NO scenario) → merge on green. The details are only in the private file. |
| **#3777 (word-add-in task 154)** | GATE FAIL on 8edec238ab (F1: the mirror moved documents filed elsewhere on their own). Agreed fix: documents "follow C" only when their filing ⊆ C's prior filing; a person pass needs that person's Write per document; a refused document is treated as filed on its own (no laundering). The marker is renamed `sprk_documentfilingpending`, a memo holding JSON {since, prior, pending}; overflow writes a capped marker (still hides); unparseable → the mirror moves nothing; conditional writes. The marker moves to the ACCESS-MODEL column list. K1 re-read, K2 comment, K7 text. NEXT: they send the head and the commits since 8edec238ab → one fix-diff pass. Dev hold: no candidate with 154 until the marker column exists on dev. |
| **Owner questions open** | (1) Candidate 64 go. (2) K8 from #3777: a service request's requester sees the .eml and attachments of emails filed to their request (sprk_relatedservicerequest), accept or hide? (3) OQ-2: drop the role's 28 MDA metadata privileges? (4) Per-table breakdown of the ~2,040 planned shares before 191i step 5? (5) Step 5 go (`ExternalAccess:ExternalTeamShare:WritesEnabled`; restarts the BFF). |
| **191i** | Steps 1–3 DONE (step 3 a no-op by OQ-1 (a)); step 4 report-only measured (~5,950 examined, ~2,040 planned, ~2,280 undecided, 0 flagged revokes per hourly pass). Notes in C:/wt3721 (docs/uac-191i-dev-migration) through 7e8603d114, NOT pushed. Steps 5+ each need an owner go. |
| **Access ribbon** | Done on my side. theme-r3 (Theme and record-modal session) imported 6 New/Add icons at 04:58Z, keeping my Access nodes. Waiting for its "Regenerate done", then -Verify ×3 from C:/wtrib: `pwsh -File infrastructure/dataverse/ribbon/AccessRibbons/Set-AccessRibbon.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -SecureTransitionDeployed -Verify -BeforeList C:\Users\RalphSchroeder\AppData\Local\Temp\access-ribbon-20261205-190249\before.json` |

## Gates in flight (peers)
- **Intake Console door**: GATE PASS. intake-pipeline-r1 sends the owner's E2E-6 submit UTC and row id → check the requests, and the owner and access on the created row.
- **Secure census** fails every run on the same two users since candidate 58: known.
- ACME: provisioning-r1 run da05e524 Completed 05:42Z (BFF 582fa06fa7, SpaarkeMaster 1.3.6.0, H7b procedure 14). No External Collaborators unit on ACME.

## Dev state
- BFF live `4890f7f3fb`; deploy zip 43.81 MB. `RecordRepair:Pass:GoLive` UNSET. Do NOT deploy SemanticSearch v1.1.95 (#3482). Keep the specialist spike + the mcp-r2 file probe (local merge commits in each candidate).
- External Collaborators unit `cc8d322f-0bf1-f111-a5ed-002248359bb2`, role `c40baa44-0bf1-f111-a5ed-3833c5eb8024`, default team `ce8d322f-…` (0 roles, 0 profiles). Placement and External-team share writes are OFF (report-only).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1, doc-twins, specialist-legal-agents-r1, mcp-r2, mcp-r1, ontology-r1, field-mapping-r1, word-add-in-r1, spa-r4, intake-pipeline-r1, ebilling-r1, consolidation-r1 (by session name via ListAgents). GATE also to provisioning-r1.

## Test-run lessons
- Pester: import **5.7.1** explicitly (`Import-Module Pester -RequiredVersion 5.7.1 -Force`); 6.2.0 breaks these suites (Export-ModuleMember). The ebilling Deploy-*Schema suites need **3.4.0** (old `Should Be`).
- A full unit run takes ~80 min; one was killed (exit 143) mid-run 2026-12-06. A TaskStop of a bash loop does NOT stop its dotnet children: kill the wtNNN testhost/vstest PIDs you started.
- `tests/Spaarke.ArchTests` is not in Spaarke.sln: build it on its own. ADR-038 B4 bans constructor null-guard tests.
- Size baseline: master f816144132 publish folder 139.23 MB (C:/wtsz).

## My next fix round (wrap-up rule)
- #3747 document primary rank (count dev rows first; the re-own needs an owner go). #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; secure-child `record_owner_parent_unresolved` should not fail the run.

## Scratch
- Keep: `C:/wtdep64` (candidate), `C:/wtdep63` (live), `C:/wtdep62`, `C:/wtdep61`, `C:/wtdep53`, `C:/wt191e`, `C:/wtoq1` (merged; removable), `C:/wt3721`, `C:/wtrib`, `C:/wtsz`, reviewer throwaways `C:/wtr3777`, `C:/wtadv1`. Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
