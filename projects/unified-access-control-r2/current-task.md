# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (none exist under the new account).

> **Last Updated**: 2026-12-13 ~05:10Z (uac-r2). **LIVE 81 e919ae9070, GATE PASS** (started 03:31:55Z, gate to ~04:02Z). Rollback = 80 8599517c8b (C:/wtdep80). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>` (column `firstAt`; `first` and `last` are reserved in KQL).
>
> **New-account environment:**
> - az: device-code sign-in with `--tenant a221a95e-…`, `core.enable_broker_on_windows=false`, default subscription 484bc857 (dev).
> - ACME is in subscription 2ff9ee48 (Spaarke Demo Environment), rg-spaarke-acme-prod, app sprk-acme-prod-api, App Insights sprk-acme-prod-insights.
> - Node: prepend `C:\nvm\v22.18.0` to PATH for every commit (husky needs npx). Never `--no-verify`.
> - pac is signed in by the owner (2026-12-13).
> - The az CLI can't get a token for ACME's BFF scope api://b4882848…/.default (AADSTS65001). Never change consent.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs. ACME steps: provisioning-r1 runs every one; uac-r2 only reviews (agreed 2026-12-13, after a double apply). |
| **Live** | Dev BFF 6f3618bc63 (82), started 06:48:10Z 2026-12-13, GATE PASS 07:18Z. Rollback = 81 e919ae9070 (C:/wtdep81). C:/wtdep80 and older can go. |
| **NEXT ACTION** | Two Opus pass-2 reviews are running: #4177 @ 575e85ae31 (fix/notificationoutbox-recipient-read; includes the question whether the regarding record needs a check) and 413a-4 @ c7cd41444b (code = 846be8144d). When they finish: triage, send verdicts to rules-engine-r1, record them in decisions.md. Then a code review of 421 K3 confirmassign @ 7c84e4204f (it writes assignees, which drive Assigned-To grants; two passes). Then the owner decides whether candidate 82 deploys now or waits for #4177. |

## Open owner questions
1. **Candidate 82 timing:** deploy now (#4186 5479c230d3, #4232 a1ed10ca6e, and removal of the `Communication__Acs__Endpoint` setting in the same restart), or wait for #4177? Asked; no answer yet.
2. **ACME B (DocumentContainerMigration -Verify):** blocked on a token. I recommended the owner's own user-level consent (`az login --scope api://b4882848-d094-4f17-b87b-c9b9cd8f7ec6/.default` in their terminal), not a tenant-wide Azure CLI pre-authorization. provisioning-r1 asks the owner. StrictDerivedContainer stays unset until I've read B's report.
3. **Pairing column on dev:** run `scripts/Deploy-ExternalRecordAccessPairedSystemUser.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d,1e40baad-e065-4aea-a8d4-4b7ab273458c -Apply`, then `-Verify`. Fixes #4183 cause (1).
4. **Delete the 5 orphan dev work assignments** (425fa95a, 4dbaa0c7, 778e74d1, c725d730, 8a39fc23) and their children, via the grant lifecycle/R4 (#4187 cascade rule). Fixes #4183 cause (2).
5. Optional (#4226 K1): should gate Decision Records be owned by the communication's BU instead of the winning core's? Mentioned to the owner; default is to leave as is.

## Candidate 82 (queued, not cut)
#4186 (5479c230d3), #4232 (a1ed10ca6e), #4231 (tests and comment, when merged), plus removal of the dev setting Communication__Acs__Endpoint (ACS resource deleted; no reader in 81). word-add-in's signed-in probe after LIVE needs the owner's go. ontology confirms /healthz/catalog clears after the 2026-12-14 02:30Z nightly (#4226).

## Reviews / waiting on peers
- **#4177:** pass 2 running (see NEXT ACTION).
- **413a-4:** pass 2 running. The index column is an owner schema decision before 413b.
- **421 K3 confirmassign** 7c84e4204f: rulings sent (K3-a fill no slot, coded, counted and visible; K3-b drop the misleading warning; no-loader = unreadable OK). Code review pending.
- **ACME:** ECR applied; RCPS verified; access-marker lock applied, -Verify 59/60 (p1 = #4228, known); backfill flag on (prod slot). B blocked (Q2).
- **IP:** #4227 merged (5dc7c23670); CodeLandsLater exception to be removed by the IP branch's master PR. IP Pester counts pending (Pester 5 install = owner OK).
- **#4179:** PR #4196 open; live long-query probe after the deploy that carries it.
- **mcp-r3:** told to repair its index (33 missing blobs).

## Issues this session
#4182, #4183, #4187, #4198, #4228 (Access Marker Writers profile not in SpaarkeMaster source), #4233 (chat message > 2000 chars fails to persist), #4234 (chat tool registry FR-10 throws on every chat turn).

## Notice list
- Take ids from the app's "Linked sessions now" list or list_sessions, never from notes.
- **BEFORE / LIVE / GATE:** specialist-legal-agents, mcp-r2, field-mapping-r1, word-add-in-r1, intake-pipeline-r1, ebilling-r1, ai-consolidation-r1, rules-engine-r1, messaging-r4, bff-performance-r1, ontology-r1. **GATE only:** provisioning-r1.
- **Known gate noise:**
  - SECURE-CENSUS (about 48 per 30 min);
  - sprk_userpreferences 404;
  - FR-10 chat handler refusals (#4234);
  - HttpClient 15 s timeouts;
  - /healthz/catalog Unhealthy until the 2026-12-14 nightly.
- **Deploy:**
  1. Fresh worktree `git worktree add --detach C:\wtdepNN <sha>`.
  2. Build the API and unit tests in Release, run the unit tests, then build and test ArchTests on their own.
  3. Remove publish, record t0, then from the worktree run `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` in the background, with Node 22.18 on PATH.
  4. Find "Application started" after t0.
  5. Send LIVE notices.
  6. In the background, `Start-Sleep 1700` then `notes/gate-bff-dev.ps1 -Start <start>`.
  7. Compare any exception against the prior 7 days.
  8. Send GATE notices.

## Worktrees
C:/wtdep81 = live; C:/wtdep80 = rollback (keep); C:/wtdep79, C:/wtdep78p, C:/wtdep77, C:/wtdep76 can go (Remove-WorktreeSafe); C:/wtqdv = #4179; C:/wtaa4183 unused.

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib's RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted.
