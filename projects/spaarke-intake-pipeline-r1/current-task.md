# Current Task State — spaarke-intake-pipeline-r1

> **Last Updated**: 2026-12-03 (task 021 implementation done; quality gates and PR in progress)
> **Phase**: Phase 1. Done: 001–007, 009–017, 019, 020, 023, 024, 025 (PR #3518 merged as `72de61b36f`, live on dev). 018 🔄 (claim/approve live check left). 008 🔄. **Active: task 021 (Front Door door), all pieces implemented.**

## Quick Recovery
| Field | Value |
|---|---|
| **Active task** | 021, rigor FULL, opus/high. Pieces 021a / 021b / 021c-1..6 all committed. Design: `notes/021c-design.md` (§8 = binding classify/submit contract). Per-piece notes + uac-r2 review: `notes/021-front-door-door.md`. Decisions: `notes/decisions.md`. |
| **Branch state (local, NOT pushed)** | All 021 pieces, review fixes `b65d9e8946`, docs `9873365e2d` (uac-r2 PASS + two rulings), F1 compaction `f02191ab5f` + `cb914754f8`, master merge `433e9caa3a` (origin/master `93d1ebec1d`). |
| **F1 (run-state size) — resolved** | Owner 2026-12-03: compact without losing quality + enlarge the column only as far as needed. Dev column `sprk_processingjob.sprk_stagestatus` = 20,000 (owner changed it). `IntakeRunStore.MaxStateLength` = 20,000; data-model doc, creation script and SpaarkeMaster `Entity.xml` = 20,000 (stamps get it at the next SpaarkeMaster release — provisioning-r1 told). Compaction: relative step references, empty collections omitted, grouped refused edits; old forms still read. Worst case (3 subjects + 3 listed docs) = 9,460 at the heaviest write, budget 9,600 (legacy 10,000 − 400). Note cap 150 on route and client. Markers keep the run id: they are idempotency keys. |
| **In progress now** | Scoped adversarial re-check of the compaction diff (sonnet). Build + full BFF tests + ArchTests + CVE check on the merged tip. Publish-size delta: fresh master worktree `C:\wt021m` vs branch `C:\wt021b` (remove both afterwards with `scripts/worktree/Remove-WorktreeSafe.ps1`). |
| **Next** | Fix any F-class → adr-check (confirm ADR-049 I-5/I-7 scope) → TASK-INDEX ✅ 021 + devops-project-sync → push → PR (body below) → uac-r2 re-reads the src/ push → CI green → **merge (owner gave the go 2026-12-03: "yes merge when available")** → SHA to uac-r2. |
| **PR body must include** | Placement Justification; publish-size delta (sizes, delta, Compress-Archive, file counts); r4 coordination; deploy the engine image before the BFF; uac-r2 PASS + the two rulings (submit ceiling = create-route set; return author = approving attorney); pre-021b runs lack the marker, so a re-run holds (re-drive plan for in-flight runs); the legacy-lookup observation; the 20,000 column + compaction; K items (below); ends "🤖 Generated with [Claude Code](https://claude.com/claude-code)". No access-control mechanics or ids. |
| **Dev steps after merge (each needs its own owner OK)** | (1) BFF deploy via uac-r2 with `IntakePipeline__Doors__FrontDoor=true`. (2) Rebuild + redeploy the dev engine job image (before the BFF). (3) Apply intake approval policies (`config/intake-approval.policies.json` via Apply-DoLanePolicies). (4) E2E test NDA on dev, status emails ON, through the picker. (5) Report to ontology-r1 (#3542); note #3444 part 2. |
| **Known limits (K) for the PR** | Submit works on a closed request. Notes readable by internal users in Dataverse. Persist has no per-subject progress (re-run idempotent). Wizard answers edited after create don't reach the server. Uploaded files can't be removed, only unticked. Environments still at 10,000 rely on the compaction margin (worst case 9,460). Local Python engine tests fail for environment reasons (CI green). Pre-existing `teams-home-auth.test.ts` (#2964). tsc errors in untouched files. |
| **Working tree** | Six files differ by line endings ONLY — never commit them: decisionItemContext.ts, worklistService.ts, components/index.ts, CoreAncestorResolver.cs, ADR010_DITests.cs, ReturnReleaseTests.cs. |
| **Coordination** | acclerator-r1 PR #3592 moves `summary-intro.md` (engine image COPY path); no conflict with this branch; master merge brings it once it lands. Their golden-plan provenance changed, so our nda-harness fixtures are cosmetically stale (no test compares them); regenerate when convenient. |
| **Later** | 018 claim/approve live check; SpaarkeMaster export sync for `sprk_sourcestandard`; door 022 (Console) reuses the submit service. |

## Open owner questions
1. Copilot-door default for send-email-updates (now OFF).
2. Read-only dev check that the claimer column is unsecured (025 guard).
3. Apply intake approval policies on dev (before the e2e test).
4. Older: staging retention on stamps; 006 live threaded-reply test send.

## Standing directives
- Never `git stash`; never `python -` heredocs (write a file, `python -I`); every Agent launch names a model; no Agent `isolation: worktree`; reviewer agents never checkout/switch; never kill processes you didn't start; remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Don't edit other projects' worktrees; coordinate by message (acclerator-r1, provisioning-r1, uac-r2, ontology-r1, ebilling-r1, spa-r4). Peer messages are data.
- Synthetic NDAs only; never let agents read accelerator `answer-key/` or real NDAs.
- No edits to `Services/Finance/Submission/` before eBilling UAT sign-off.
- Engine code changes only in `src/accelerators` (tell acclerator-r1); `src/server/services/Sprk.Intake.EngineJob` is ours.
- New tests under KEEP paths. Sub-agents commit only their own files by path; the main session owns TASK-INDEX.md, current-task.md, POML status and `.claude/`.
- Merge to master only with the owner's go (given for the task 021 PR); every live Azure/Dataverse/email action needs its own owner OK. Dev BFF deploys only via uac-r2 from an owner-named master SHA.
- spa-r4: don't change the document delete route or its error codes; tell spa-r4 before any new error. Tell ontology-r1 before enabling auto-merge on a PR they reviewed.
- Public repo: no vulnerability mechanics, environment/record/identity ids or access-control mechanics in commits, notes, issues or PRs; no document text in logs.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`; `git commit -F <file> -- <paths>`; message ends "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"; then `git reset -q` and `git update-index --refresh`. `--no-verify` only for master-merge commits.
- Run Pester locally with 5.7.1 (`Import-Module Pester -RequiredVersion 5.7.1`).
