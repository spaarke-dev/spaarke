# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status (master's TASK-INDEX still shows 191b–f and 193 as open/wip although merged: flip at 191 close).

> **Last Updated**: 2026-12-06 ~17:30Z (desktop session `uac-r2`, context checkpoint). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. `uac-r2` is the authority: the access gate for peers, and it runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. ≤ 2 agents at once. |
| **Live** | Dev BFF `4ade5f9186` (candidate 64, C:/wtdep64) since 2026-12-06 14:01:26Z (owner go here); GATE PASS 14:33Z (one transient Dataverse reset on comms by-regarding → #3792). Rollback 4890f7f3fb (C:/wtdep63). |
| **ASKED OWNER (pending answer)** | How to unblock ebilling-r1 task 121 (flip `UntilTask191` in `tests/Spaarke.ArchTests/ProcedureRolePrivilegeGuardTests.cs`; ebilling gate: "191 merged+deployed on dev AND uac-r2's written agreement"). My view: do NOT agree yet. Dev's 1 flagged user still holds its 3 original roles in its own unit, so a procedure privilege on any of them reaches it. Options: (A, recommended) run 191i steps 5→6→7 with a go each, deploying candidate 65 (has the 191e guard) before step 7; (B) agree to 121 now only for roles no flagged user holds, enforced by ebilling 080's live verify. I haven't checked which roles O-6 covers: check before B. |
| **Next candidate (65)** | master incl. 191e (#3786 e92d589816) + #3777 (18c8aa0d1c, task 154) + provisioning #3765/#3766/#3768/#3776/#3785 (9e99de6868; #3776 BFF side reviewed: comments + pinned-test exclusion, no logic change) + word-add-in task 158 when merged. Marker column + its field security are LIVE on dev (owner go 2026-12-06; both -Verify PASS). Build from a fresh short worktree; keep the spike + mcp-r2 file probe; exact-SHA owner go needed. |
| **word-add-in task 158** | Design check answered: rulings 1–3 OK under my binding conditions a–n (recorded in their `notes/158-notes.md` §3). Backfill: dry-run report to me first; -Apply only on the owner's go in uac-r2 for the exact script SHA, after S18. Gate their PR when they ask. |
| **191i** | Steps 1–3 DONE; step 4 report-only measured (~5,950 examined, ~2,040 planned, ~2,280 undecided, 0 flagged revokes). Notes in C:/wt3721 (docs/uac-191i-dev-migration) through 7e8603d114, NOT pushed. Steps 5 (`ExternalAccess:ExternalTeamShare:WritesEnabled`, restarts BFF), 6 (`Set-AccessMarkerFieldSecurity.ps1 -Apply`), 7 (placement writes on), 8–11 each need an owner go; then 191j. |
| **#1548 (taken from ontology-r1, 2026-12-06)** | Notification playbooks name records the recipient cannot read. uac-r2 owns it end to end (check + playbook wiring). Opus implementer running in C:/wt1548, branch fix/uac-1548-notification-recipient-access (not pushed). Scope: D-98 (per record+recipient RetrievePrincipalAccess, No Access on record/governing record excludes, fail closed, membership stays the source) + flagged-external recipients through ExternalVisibility. NEXT: review its report → 2 adversarial passes (auth) → PR → candidate. ontology keeps New Docs/Emails/Events paused on dev until live. |
| **Owner questions open** | (1) 191/ebilling path above. (2) OQ-2: drop the External Collaborator role's 28 MDA metadata privileges? (3) Per-table breakdown of the ~2,040 shares before step 5? (K8 CONFIRMED 2026-12-06, decisions.md bfebfad092.) |
| **Access ribbon** | theme-r3 is running a ThemeSwitch PrimaryControl ribbon import on dev now (I confirmed no import of mine is running; start none until it reports done). After the owner's Regenerate it tells me → -Verify ×3 from C:/wtrib (update to master first): `pwsh -File infrastructure/dataverse/ribbon/AccessRibbons/Set-AccessRibbon.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -SecureTransitionDeployed -Verify -BeforeList C:\Users\RalphSchroeder\AppData\Local\Temp\access-ribbon-20261205-190249\before.json` |

## Project status (given to the owner 2026-12-06)
- 196 tasks: 170 done, 10 cancelled, 6 deferred, 8 open (191 family), 2 wip (193 merged #2700 but row not flipped; 090 wrap-up waits on 191).
- Owner UAT U-1..U-13 (notes/wrap-up-uat-and-decisions-2026-11-11.md): none recorded as run.
- 105 open issues labeled unified-access-control-r2. Roadmap: #1303 attestation, #2362 record family, D-7 agreement core record.

## Gates in flight (peers)
- **Intake Console door**: GATE PASS. intake-pipeline-r1 sends the owner's E2E-6 submit UTC and row id → check the requests, and the owner and access on the created row.
- **Secure census** fails every run on the same two users since candidate 58: known.
- provisioning-r1: no L2 Worker deploy from master ≥ 18c8aa0d1c and no ACME BFF past it until SpaarkeMaster 1.3.7.0 is published/imported.

## Dev state
- `RecordRepair:Pass:GoLive` UNSET. Do NOT deploy SemanticSearch v1.1.95 (#3482). Keep the specialist spike + the mcp-r2 file probe (local merge commits in each candidate).
- External Collaborators unit `cc8d322f-0bf1-f111-a5ed-002248359bb2`, role `c40baa44-0bf1-f111-a5ed-3833c5eb8024`, default team `ce8d322f-…` (0 roles, 0 profiles). Placement and External-team share writes are OFF (report-only).
- `sprk_communication.sprk_documentfilingpending` exists on dev and is field-secured (9 columns locked).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1, specialist-legal-agents-r1 (holds messages: different permission mode, notices expire), mcp-r2 ("mcp-r2: project-pipeline and Phase 0"), mcp-r1, ontology-r1, field-mapping-r1, word-add-in-r1, spa-r4, intake-pipeline-r1, ebilling-r1, consolidation ("Spaarke AI platform consolidation project (r1)"). doc-twins not listed in ListAgents. GATE also to provisioning-r1. Gate scripts: scratchpad `gate64.sh` / `after64.ps1` / `gate-now.ps1`.

## Test-run lessons
- Pester: import **5.7.1** explicitly; 6.2.0 breaks these suites. The ebilling Deploy-*Schema suites need **3.4.0**.
- A full unit run takes ~80–90 min; under load ~33 host-start/timing classes fail: re-run the failed classes alone before calling them flakes. A TaskStop of a bash loop does NOT stop its dotnet children.
- `tests/Spaarke.ArchTests` is not in Spaarke.sln: build it on its own.
- Size baseline: master 3b09e06f6a publish folder 139.25 MB.

## My next fix round (wrap-up rule)
- #3789 (re-file write conditional on its read version; ours). #3792 (Dataverse transport failure → 503). #3747 document primary rank (count dev rows first; the re-own needs an owner go). #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; #3391/#3390 repair jobs fail each dev run.

## Scratch
- Keep: `C:/wtdep64` (live), `C:/wtdep63` (rollback), `C:/wtdep62`, `C:/wtdep61`, `C:/wtdep53`, `C:/wt191e` (merged; removable), `C:/wtoq1` (merged; removable), `C:/wt3721`, `C:/wtrib`, `C:/wtsz` (master checkout, detached), reviewer throwaway `C:/wtr3777` (at 038df139a2), `C:/wtadv1`. Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
