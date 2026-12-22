# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-22 (uac-r2, after the owner restart). **LIVE 95 e78fd50b83** (started 2026-12-22T15:40:53Z; GATE PASS 2026-12-22). Rollback = 94 (68a98ce725).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **Owner question (open)** | Asked in the closing message 2026-12-22: make the GitHub repository private? (recommended yes; first check what depends on it being public). No answer yet. |
| **NEXT ACTION** | (1) IP 064c-1 (ip-r1/task-064c 44d38219de): one Opus pass RUNNING (scratchpad r064c1, r064c1.diff), do not spawn again; verdict to local_81160a7a. (2) IP base-date check (ip-r1/basedate-check e1669084e8): CHANGES sent, check the fix diff only. (3) #4443: AGREE at 0ff1101a52, small list sent to local_30cf05b5; check that push, then their merge, role script dry run and rate card Read check, -Apply on the owner go here, -Verify, build. |

## Live: build 95
e78fd50b83 = build 94 (68a98ce725) + master ba6be44292 (#4415, #4417). API Release 0/0; ArchTests 3,683/0; unit 69,669 passed + 35 load timeouts, all 35 passed when re-run alone (79/79). Test builds used -p:NuGetAudit=false (YamlDotNet advisory, fixed on master by #4425, test projects only). Deploy t0 15:02:24Z; "Application started" 15:40:53Z; /healthz 200. BEFORE + LIVE sent (bff-performance archived). GATE PASS 16:14Z (no 5xx since start; baselines only). Worktree C:\wtdep95. Rollback 94 (C:\wtdep94).

## Queued for build 96
- #4437 (rules 409c) once merged; #4443 once merged, and only after its role step on DEV.
- Warn rules 414 (local_40bb426b) before any deploy. At every gate, check by name that Rules:IpRenewals:Enabled is absent or off on DEV.

## In review (2026-12-22)
- **AGREE, waiting for merges:** #4437 at fcb8428e82 (when its PR checks are green); #4424 at 36eb39c7b0 (Console only); #4434 at e5a670f11d (after #4427); IP 064h deac7d978c; rules switch e13650f4dc (on the IP branch as f6cb4619b8).
- **ebilling, own PR on top of #4443 (two passes):** the right to change a Procedure version = the caller's Write on its Procedure plus Read on the version; roles unchanged.
- **Shapes coming from rules-engine-r1:** 405k daily renewal check; 405h seal over an engine Task's fixed stamps. 405g may leave the switch-on list only if 405k recovers a refused period safely AND the owner says yes (the owner named 405g).
- **Heads coming:** 405b part 1; 405c with IP PeriodStanding and the writer-only commit (two passes); IP DEF-40 (c), shape agreed (two passes); IP parent and family links (short shape first); IP dates, history and identity shape; IP role change for closing a right (AppendTo on the closed reasons; DEV grant on the owner go here); 064c-1 to 064c-4; onboarding 4d-1, 4d-2 (one pass each), 4d-3, 4d-4 (two), batch columns script with refusals (two); word-add-in 166 step 1, then step 2 (two each); intake #4155 (two).
- **Mine:** #4449, the External-team share pass during bulk loads; design after onboarding's DEV trial numbers.
- **Owner item to bring later, with rules-engine's inventory:** Core User's Delete on events.
- **Rules 414:** about 9,500 tagged rows (2,001 events) agreed by me; waits for its owner's yes; it sends start and finish messages.
- **Temporary DEV test role** (ebilling): kept by the owner until the Procedure test is done; ebilling removes it with notices.
- **Full renewal notes** (kept out of git): shared notes folder, renewal-input-table-full.md and renewal-switch-on-list-full-2026-12-22.md. Notes on public branches say what is required, not what is missing.

## Reviews (state 2026-12-20; details in notes/decisions.md)
- **IP 064a (f8abaf0cc2) and 064g-1 (cb2185ace4) AGREE and merged into the module branch (fcbaba00cf). Owner 2026-12-21: users switch instructions freely until Paid or Lapsed; reinstatement allowed. Open: 064g-2 (Will-lapse move and restore, stage seed needs the owner go) no later than 064f; 064c (instruction field security, setby/seton writer-only, Write on every right, person record); 405/410 (#4414 note agreed: Write on the right leaving Abandon, stale final for users, task reconcile serialized, reinstatement pin); 064f (office-zone lapse, pairing rule).**
- **IP module merge conditions (open):** DEF-40 (native-write lockdown: (c) stage/key-field write-as-app first, then field security, then Create removal; two passes); 064 slices (064a standing path ruled option (b), two passes when sent; 064d two passes; 064f lapse sweep design AGREE, two passes when built); live applies with the IP owner's go; role-XML export of sprk_iprenewal privileges; column + seed before the BFF; full module review. CLOSED: dateless slice (merged into the module branch df1195de29), Right actions (d7d54937cb) and the wizard date field (27efba41d5).
- **Rules:** BaseDateChanged signal and lapse-related engine work come as designs first. Miss sweep waits 700/702.
- **Onboarding:** 4e must route derived keys through row 2 (K1) before any derivation is registered; the BulkRecordWriter PR must add the bulk-writer census ArchTest and escape Column in logs (K3).
- **contracts-r2 030/011:** AGREE 7b8aa47543. **ACME:** closed.
- **Worktrees removable** via Remove-WorktreeSafe: C:/wtam, C:/wtdep90 to C:/wtdep93 (rollback is now 94).

## Gate baseline noise
SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old/new process ~20 s.

## Deploy procedure
BEFORE notices (11) → remove publish, t0 to scratchpad t90.txt → background `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (from C:\wtdep90, node on PATH) → "Application started" after t0 in App Insights (appId 6a76b012-46d9-412f-b4ab-4905658a9559) → LIVE (11) → background sleep 1700 + `projects/unified-access-control-r2/notes/gate-bff-dev.ps1 -Start <ISO>` → compare baseline → GATE (12) → record.

## Notice list
- **BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6, contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b, mcp-r2 local_78d748ef-bf3a-4c12-8666-8435eaf67108 (offline), field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b, word-add-in by name `word-add-in-r1`, intake local_2df7a54d-6642-484c-b142-188761c4df4e, ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f, rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f (pipe uds:\\.\pipe\LOCAL\cc-msg-9d0db3fb2da0841bde650c8f70da7785), messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca, ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d, onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd, ontology local_b4304758-3423-4111-9df5-9f6286f31743. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. Others: ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d.

## Older owner items (unchanged)
ACME B consent; dev pairing column (#4183); delete 5 orphan dev work assignments (#4187); Console deploy for #4271.

## Worktrees
C:/wtdep95 (live), C:/wtdep94 (rollback). Removable with Remove-WorktreeSafe: C:/wtam, C:/wtdep90 to C:/wtdep93.

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted; peers' worktrees C:\wt\ip037, C:\wt\ip061, C:\wt156, C:\wt3880, C:\wt4331.
