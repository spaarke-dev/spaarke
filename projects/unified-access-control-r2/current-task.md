# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status (master's TASK-INDEX still shows 191b–f and 193 as open/wip although merged: flip at 191 close).

> **Last Updated**: 2026-12-06 ~19:20Z (desktop session `uac-r2`; 191i 5–7 done, step 8 awaits owner go; #1548 commit 7a37a86556 in C:/wt1548, final report requested from agent aff05136b4a18a661; D-57 PASS; #3811 filed). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. `uac-r2` is the authority: the access gate for peers, and it runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. ≤ 2 agents at once. |
| **Live** | Dev BFF `4ade5f9186` (candidate 64, C:/wtdep64) since 2026-12-06 14:01:26Z (owner go here); GATE PASS 14:33Z (one transient Dataverse reset on comms by-regarding → #3792). Rollback 4890f7f3fb (C:/wtdep63). |
| **ebilling 121** | Owner chose A ("Run 191i steps 5–7"). Steps 5–7 PASSED 2026-12-06. Written agreement sent to ebilling-r1 with conditions 1–6 (`notes/decisions.md` e876f5b6ff): O-6 Read → Core User; external role nothing on Procedure tables + stored file; no privilege on procedureassignment; stored file stays dark; **dev live run only after candidate 65 (191e) is live — tell ebilling-r1 when it is**; other envs only with placement on + census 0 Placement findings. ebilling-r1 acked; it sends its PR to me for the gate. |
| **Dev settings (2026-12-06)** | `ExternalAccess__ExternalTeamShare__WritesEnabled=true` (17:25:33Z) and `ExternalAccess__FlaggedUserPlacement__WritesEnabled=true` (17:54:05Z), owner go. `ExternalAccess__ExternalTeamShare__ReownWritesEnabled=true` (19:37:59Z, step 8, owner go). OTEL sampler settings set by mcp-r2 19:14:55Z (their owner go; #3801). |
| **Next candidate (65)** | master incl. 191e (#3786 e92d589816) + #3777 (18c8aa0d1c, task 154) + provisioning #3765/#3766/#3768/#3776/#3785 (9e99de6868; #3776 BFF side reviewed: comments + pinned-test exclusion, no logic change) + word-add-in task 158 when merged + 6fe1bc196d (PR #3793, #3093 session: stale-index-name-reindex job; after deploy check jobs list + manual run heartbeat EventId 9492 staleFound=0, report to that session). Owner go for it must come in uac-r2. Marker column + its field security are LIVE on dev (owner go 2026-12-06; both -Verify PASS). Build from a fresh short worktree; keep the spike + mcp-r2 file probe; exact-SHA owner go needed. |
| **word-add-in task 158** | Design check answered: rulings 1–3 OK under my binding conditions a–n (recorded in their `notes/158-notes.md` §3). Backfill: dry-run report to me first; -Apply only on the owner's go in uac-r2 for the exact script SHA, after S18. Gate their PR when they ask. |
| **191i** | Steps 1–9 DONE on dev (9: read-only, PASS — flaggedUserRevokes=0 every sweep, flagged user only 3 non-lineage shares, External team 0 shares on Restricted rows; notes 0af1825a18) (8: re-own writes on 19:37:59Z, 0 re-owns, notes 7f604a86ba); (5: 2,051 External-team shares, none on never tables; 6: markers locked, -Verify PASS; 7: flagged user placed, census 0 Placement findings at 18:00Z). Notes in C:/wt3721 (docs/uac-191i-dev-migration) through bb5e737bb9, NOT pushed. Private before-state of the moved user: `private-191i-step7.md`. NEXT needs owner go: 10 (Office item grants, marker gate first), 11 (AC-1..AC-10 live gate); then 191j. Note: the 17:56Z placement heartbeat is missing from App Insights (info traces sampled?) — evidence is the Dataverse read-back. |
| **#1548 FIX ROUND (2026-12-06 ~20:00Z)** | Owner chose (a) (relayed by ontology; confirm here): keep, scoped to NotificationActionCore + ActionSeam (ebilling approver bell, CommunicationArrivedProducer, OutputRouter); drop executor wiring (D-100, #1507). Adversarial pass 1: F1 secure-parent No Access missed for threads/WA/project; F1/F4 veto on non-secure records (align to Q4/N3); F1 Direct-thread 197b exception missing; F2 fault == duplicate (typed Unverified + SkipReason); F3 ActionSeamTests duplicate test passes via fault path; F3 mocked logic. Fix brief sent to implementer aff05136b4a18a661 (C:/wt1548, not pushed). K7 filed #3814. NEXT: re-check fix diff, adversarial pass 2, PR to ontology-r1 for their files, candidate 65. Master KnowPromotion failure = #3809 (not ours). |
| **#1548 (taken from ontology-r1, 2026-12-06)** | Notification playbooks name records the recipient cannot read. uac-r2 owns it end to end (check + playbook wiring). Opus implementer running in C:/wt1548, branch fix/uac-1548-notification-recipient-access (not pushed). Scope: D-98 (per record+recipient RetrievePrincipalAccess, No Access on record/governing record excludes, fail closed, membership stays the source) + flagged-external recipients through ExternalVisibility. NEXT: review its report → 2 adversarial passes (auth) → PR → candidate. ontology keeps New Docs/Emails/Events paused on dev until live. |
| **Owner questions open** | (1) 191i step 10 GO given 2026-12-06 ~20:30Z. Kudu console has no MI endpoint (Route B probe: absent) → Route A: owner pastes C:/tmp/191i-step10-marker-gate-paste.txt (= scratchpad c191g/probe-paste.txt, gate mode; throwaway SprkPrb key, 39 chars, option-B value) into spaarke-bff-dev SSH and returns output. PASS = PASS GATE line + UNDO-VERIFIED → BEFORE notices → set ExternalAccess__FlaggedOfficeEdit__Enabled=true. FAIL → owner pastes again with `bash /tmp/191g-probe.sh probe`, setting stays OFF. (1b) Confirm #1548 option (a) in this session (ontology relayed "Keep it, option (a)"). (2) OQ-2: drop the External Collaborator role's 28 MDA metadata privileges? (3) ebilling-r1 proposes handing #1973 (invoice-family guard review) to uac-r2 — owner decides; ebilling relabels only after owner yes + my confirm. |
| **Peer gates 2026-12-06** | field-mapping #3803 (DI-024) and #3804 (DI-058): access gate PASS sent (3804 known limit: number column copied app-only; fine while no catalog row names a secured column). Their adversarial review may still send findings. |
| **Access ribbon** | DONE 2026-12-06. After theme-r3 import + owner Regenerate (~18:05Z), -Verify ×3 from master (18:40Z) failed only on 3 commands the owner removed on purpose (Navigator Open on matter/project = decision 11; Matter Playbook Library = #3642 agreement; issue #3642 comments 7460395630, 7440515121). Re-run against a before-list without those 3 (scratchpad before-amended-3642.json): PASS on project (84), matter (85), work assignment (79), exit 0. No further ribbon action. |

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
- External Collaborators unit `cc8d322f-0bf1-f111-a5ed-002248359bb2`, role `c40baa44-0bf1-f111-a5ed-3833c5eb8024`, default team `ce8d322f-…` (0 roles, 0 profiles). Placement and External-team share writes are ON since 2026-12-06 (191i steps 5, 7); re-own writes ON since 19:37:59Z.
- `sprk_communication.sprk_documentfilingpending` exists on dev and is field-secured (9 columns locked).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1, specialist-legal-agents-r1 (holds messages: different permission mode, notices expire), mcp-r2 ("mcp-r2: project-pipeline and Phase 0"), mcp-r1, ontology-r1, field-mapping-r1, word-add-in-r1, spa-r4, intake-pipeline-r1, ebilling-r1, consolidation ("Spaarke AI platform consolidation project (r1)"). doc-twins not listed in ListAgents. GATE also to provisioning-r1. Gate scripts: scratchpad `gate64.sh` / `after64.ps1` / `gate-now.ps1`.

## Test-run lessons
- Pester: import **5.7.1** explicitly; 6.2.0 breaks these suites. The ebilling Deploy-*Schema suites need **3.4.0**.
- A full unit run takes ~80–90 min; under load ~33 host-start/timing classes fail: re-run the failed classes alone before calling them flakes. A TaskStop of a bash loop does NOT stop its dotnet children.
- `tests/Spaarke.ArchTests` is not in Spaarke.sln: build it on its own.
- Size baseline: master 3b09e06f6a publish folder 139.25 MB.

## My next fix round (wrap-up rule)
- #3789 (re-file write conditional on its read version; ours). #3792 (Dataverse transport failure → 503). #3747 document primary rank (count dev rows first; the re-own needs an owner go). #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; #3391/#3390 repair jobs fail each dev run.
- Promised 2026-12-06: #3789 this week, after #1548 (told word-add-in: no wait for 158; new "changed since plan" outcome = skip-and-report). #1044: run 152 live gate (team-owned to-do in its creator's briefing) then close. #2800: delete external to-do routes once spa-r4 confirms no caller in the LIVE SPA (route list). #3153 D-39: send spa-r4 the server shape (per-tab entitlements in /me) next week. D-58 #3744: spa-r4 implements, I gate.
- #3806 (ontology-r1, GET /api/communications/templates): design OK with 4 changes sent (503 not 502; truncated flag at 500; resolver must refuse home-directory tokens + test; strict app-only mock; /draft zero-reads test). Gate their PR.
- D-57: PASS 18:57:01Z ("2 of 2 own service request(s)", 5/7 rows, 2 own_restricted hidden); spa-r4 told. Portal perf (owner report): no regression vs the #2845 baseline; repeated per-request reads + 3 parallel Organization.svc calls on notifications filed as #3811 (mine, BFF access resolution).
- ebilling 121 Q1 (A) + Q2 (a) SENT to ebilling-r1 (e0d6279d0a); its PR comes to me for the gate.
- word-add-in 158: owner chose (ii) narrow mirror (one classifier; hand-linked docs get no write). My gate adds: no write on any path, unknown sourcetype = hand-linked, a single classifier method. Built in their part 2C1.

## Scratch
- Keep: `C:/wtdep64` (live), `C:/wtdep63` (rollback), `C:/wtdep62`, `C:/wtdep61`, `C:/wtdep53`, `C:/wt191e` (merged; removable), `C:/wtoq1` (merged; removable), `C:/wt3721`, `C:/wtrib`, `C:/wtsz` (master checkout, detached), reviewer throwaway `C:/wtr3777` (at 038df139a2), `C:/wtadv1`. Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
