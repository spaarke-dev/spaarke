# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (none exist under the new account).

> **Last Updated**: 2026-12-13 (uac-r2). **LIVE 83 d05d1c3e10 (contracts-r2 + master 432693bf2f), GATE PASS** (started 21:14:03Z, second process start 21:16:33Z, gate to 21:46Z). Rollback = 82 6f3618bc63 (C:/wtdep82). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>` (column `firstAt`; `first` and `last` are reserved in KQL).
>
> **New-account environment:**
> - az: device-code sign-in with `--tenant a221a95e-…`, `core.enable_broker_on_windows=false`, default subscription 484bc857 (dev).
> - ACME: subscription 2ff9ee48, rg-spaarke-acme-prod, app sprk-acme-prod-api.
> - Node: prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.
> - pac is signed in (owner).
> - Never change Entra consent (AADSTS65001 for ACME's BFF scope).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs (pass the owner's verbatim go to the owning session). ACME: provisioning-r1 runs every step; uac-r2 reviews only. |
| **Live** | Dev BFF d05d1c3e10 (83). Rollback 82 (C:/wtdep82). C:/wtdep81 and older can go (Remove-WorktreeSafe). Candidate 84 queue: #4261 78bfbeb4c2, #4263 19cf72f232; #4268 (407a) after the owner go in rules-engine and the #4168 role -Verify on dev. |
| **NEXT ACTION** | 1) Run 407a pass 1 (Opus) when rules-engine sends its final head (it is folding in my rulings 1, 3 and 4; the base was cce984d557 on work/spaarke-rules-engine-r1-t407a), then pass 2. 2) Candidate 83 is on hold: owner said "If other projects are waiting on deploy 83 then proceed"; master since 82 has only #4248 (05aeab8523) as server code and nobody is waiting. Cut 83 when someone needs it or the next server change merges (likely #4240's PR or #3971). |

## Open owner questions
1. **#4240 private threads:** skip people who aren't on a private message (my default, implemented: B only on a confirmed Open thread), or notify them? It also covers C, a user owner who isn't on the message (still notified today, unchanged from master).
2. **#3971 K4:** 11 new /api/rules routes have no caller yet (no UI). Round 10 item 1 says delete; keep them (exception) or remove until the UI exists? rules-engine must not ask for the master go before this is answered.
3. **ACME B (DocumentContainerMigration -Verify):** blocked on a token; recommended the owner's own user consent. StrictDerivedContainer stays unset until I've read B's report.
4. **Pairing column on dev:** `scripts/Deploy-ExternalRecordAccessPairedSystemUser.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d,1e40baad-e065-4aea-a8d4-4b7ab273458c -Apply`, then `-Verify` (#4183 cause 1).
5. **Delete 5 orphan dev work assignments** (425fa95a, 4dbaa0c7, 778e74d1, c725d730, 8a39fc23) and their children (#4187; #4183 cause 2).
6. word-add-in's signed-in probe on 82: owner said yes (automated part now; manual steps later). Awaiting its results, then check App Insights for the probe window.

## State of reviews
- **Accepted today:** #4177/#4248 (merged 05aeab8523); 413a-4; 421 K3 confirmassign; 420 timeline (5b164ab536, into the rules branch); #3971 route pass + f366c81edf (clear except K4); #4240 at b15871ba67 (PR next; merge on the owner's go); IP 061 at 8f8e4828b3 (K3 doc items to fold in); IP 038a Pester 892/0.
- **Rulings given:** 407a (P3 outbox must-fires; contact→user rules; transient faults retry; check every record the notice names); 406×061 (constant caveat only; never split hidden from absent; commit re-evaluates on the background path after caller checks; OPEN design question before any RightSource); synthetic facts (hard refusal plus an assignee-source pin).
- **Waiting on peers:** 407a final head; the IP 038a test-fix choice (owner-team code); #4196 (#4179) still open.

## Issues this session
#4182, #4183, #4187, #4198, #4228, #4233 (chat > 2000 chars), #4234 (FR-10 chat tool refusals), #4240 (RI target; fix accepted), #4247 (ping timeout filter), #4259 (shared fresh resolver), #4260 (IP sequential reads).

## Notice list
- Take ids from "Linked sessions now" or list_sessions.
- **BEFORE / LIVE / GATE:** specialist-legal-agents, mcp-r2, field-mapping-r1, word-add-in-r1, intake-pipeline-r1, ebilling-r1, ai-consolidation-r1, rules-engine-r1, messaging-r4, bff-performance-r1, ontology-r1. **GATE only:** provisioning-r1.
- **Known gate noise:**
  - SECURE-CENSUS (about 48 per 30 min);
  - sprk_userpreferences 404;
  - FR-10 (#4234);
  - HttpClient timeouts;
  - Organization.svc 500 (background, about 1150 a week);
  - externalrecordaccesses 400 (#4183);
  - /healthz/catalog until the 2026-12-14 nightly (ontology confirms).
- **Deploy:**
  1. `git worktree add --detach C:\wtdepNN <sha>`.
  2. Release build of the API and unit tests; run the unit tests; re-run failing classes alone; ArchTests.
  3. Send BEFORE notices.
  4. Remove publish; t0; in the background, with Node 22.18 on PATH, run `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev`.
  5. Find "Application started" after t0.
  6. Send LIVE notices.
  7. In the background, `Start-Sleep 1700`, then `notes/gate-bff-dev.ps1 -Start <start>`.
  8. Compare against the prior 7 days.
  9. Send GATE notices.

## Worktrees
C:/wtdep82 = live; C:/wtdep81 = rollback (keep); C:/wtdep80, 79, 78p, 77, 76 can go (Remove-WorktreeSafe); C:/wtqdv = #4179; C:/wtaa4183 unused.

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib's RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted; C:\wt\ip061 (ip-module's worktree; read-only).
