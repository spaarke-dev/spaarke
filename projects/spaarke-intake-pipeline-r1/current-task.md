# Current Task State — spaarke-intake-pipeline-r1

> **Last Updated**: 2026-12-02 late (checkpoint after 021c-4; 021c-3 agent running)
> **Phase**: Phase 1. Done: 001–007, 009–017, 019, 020, 023, 024, 025 (PR #3518 merged as `72de61b36f`, live on dev). 018 🔄 (claim/approve live check left). 008 🔄. **Active: task 021 (Front Door door).**

## Quick Recovery
| Field | Value |
|---|---|
| **Active task** | 021, rigor FULL, opus/high. Split 021a / 021b / 021c-1..6. Design: `notes/021c-design.md` (§8 = binding classify/submit contract). Per-piece notes: `notes/021-front-door-door.md`. Decisions: `notes/decisions.md` (last ~9 rows). |
| **Committed (local, NOT pushed)** | 021a `ee736dec89` · 021b `5c102d43d0` `ce7d954aaa` · 021c-1 `87fad3f57b` (run core, subject keys) · 021c-6 `44eaa5e579` `41fa463aa5` (picker + wizard steps, client) · docs `69383ecfa2` · 021c-2 `30c27438bd` (NDA harness per subject) · 021c-2b `3a20d5f685` (engine job reads each subject's draft) · 021c-4 `8dd2b2679a` (classify route + `IntakeSubjectClassifier` + 24 h cache; error-code field `errorCode`). |
| **Running** | 021c-3 implementer (opus, background): Return over N subjects (one transaction of 2N rows, one message), refused-edit identity fixed to (Subject, Edit) in `IntakeRefusedEditsView`, `Subject` on `DecisionPlanRefusedEdit` + FoundStep "Document k+1", round-robin fair cap of 25, return author = shared legal mailbox (investigate first; ESCALATE if it needs a new identity model/column/permission). On its report: verify commit, tests, author finding. |
| **Next: 021c-5** (opus, after 021c-3; builds collide) | Submit route `POST /api/v1/external/servicerequests/{id}/submit` (body `{subjectDocumentIds 1..3, assertions?}` → 202 `{runId}`; §8 errors) · `FrontDoorIntake.SubmitAsync` reusing `StartRunOnceAsync` · DELETE the upload trigger (`ExternalProjectDataEndpoints.cs` ~2260-2271) · create columns move to Submit, remove `IntakeColumnsFor` · `appsettings.json` FrontDoor=false · 021a findings 1 (release claim when hold write fails) + 2 (outer catch holds the run) · assertion reasons to `IFeedbackService`/`IPreferenceMemoryCapture` (ids-only logs) · validate `MaxSubjectsPerRun` 1..3 at startup · make the run current at create (or widen the classify route's "already submitted" check) · **uac-r2 gate ruling**: the requester-content gate (`IntakeRunStore.IsRequesterContentAsync`) uses the SAME creator rule as `ExternalDataService.StampCreator` via ONE shared helper — systemuser principal ⇒ person column must match; else contact column; never "either"; fail closed uniform 404; record gate stays first. Tests: 2 must-pass + 3 must-fail (uac-r2 list). Applies to classify AND submit. · Do NOT touch the document delete route or its errors (spa-r4); tell spa-r4 before any new error. |
| **Then** | One adversarial review of all of 021 (`adversarial-reviewer`, top tier, twice for auth/security) → fix F-class → task-execute 9.5–11 (code-review, adr-check, TASK-INDEX ✅ 021, devops-project-sync) → PR (Placement Justification, publish-size delta vs fresh master, r4 coordination, engine-image redeploy note) → uac-r2 access diff vs merge base (021b, 021c-3/4/5) → merge on owner's go → SHA to uac-r2. |
| **Dev steps (each needs its own owner OK)** | (1) BFF deploy via uac-r2 with app setting `IntakePipeline__Doors__FrontDoor=true`. (2) Rebuild + redeploy dev engine job image (old image rejects `subject` → multi-subject runs fail; single-subject stays compatible). (3) Ask owner: apply intake approval policies (`config/intake-approval.policies.json` via Apply-DoLanePolicies) — NOT applied on dev. (4) E2E test NDA on dev, status emails ON (owner-approved), through the picker. (5) Send request id, time, threaded-reply outcome to ontology-r1 (#3542 shared-mailbox mode); note #3444 part 2 for Phase 2. |
| **Known limits / product points** | Persist has no per-subject progress (re-run idempotent). Wizard answers edited after the request is created don't reach the server (no update route; picker warns). Uploaded files can't be removed, only unticked. For a type with no classifier the run still does one Dataverse read for the profile label. Local Python engine-job tests: 10 fail before and after (env: no pytest, `-I` hides azure pkgs); CI runs them in the image (green). Pre-existing failure `teams-home-auth.test.ts` (#2964, spa-r4). |
| **Working tree** | ~15 files modified by line endings ONLY (no diff with `--ignore-cr-at-eol`). Never commit them; agents restore with `git checkout -- <file>` after confirming no content diff before editing. |
| **Merge / deploy path (uac-r2)** | Master into branch, CI green, access diff vs merge base to uac-r2, their answer, master merge on owner's go, SHA to uac-r2. Dev BFF deploys only from a master SHA the owner names in the uac-r2 session. Any src/ push needs uac-r2's re-read. Don't enable auto-merge on a PR ontology-r1 reviewed until told them. |
| **Dev state** | Engine job `spaarke-intake-job-dev` on CI image (master d944ac83df). Queues `intake-engine-requests`/`-completions`, staging 7-day rule. 010/011/015 columns live. Worktype option 100000006 imported. NDA routing seeded (behind harness kill switch). `sprk_recorddecisions` page + ribbon live. |
| **Later** | 018 claim/approve live check; SpaarkeMaster solution export sync for `sprk_sourcestandard`; door 022 (Console) reuses the submit service. |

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
- Merge to master only with the owner's go; every live Azure/Dataverse/email action needs its own owner OK.
- Public repo: no vulnerability mechanics, environment/record/identity ids or access-control mechanics in commits, notes, issues or PRs; no document text in logs.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`; `git commit -F <file> -- <paths>`; message ends "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"; then `git reset -q` and `git update-index --refresh`. `--no-verify` only for master-merge commits.
- Run Pester locally with 5.7.1 (`Import-Module Pester -RequiredVersion 5.7.1`).
