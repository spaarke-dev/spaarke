# Current Task State — spaarke-intake-pipeline-r1

> **Last Updated**: 2026-12-01 (checkpoint during wave P1-E)
> **Phase**: Phase 1. Done: 001–007, 009–017 (015 as 015a), 019, 020, 023, 024, 025. Wave P1-E complete. 018 🔄 (only claim/approve live check left). 008 🔄 (BFF steps after master merge). Next open: 015b (refused-edit repair, P1-E2), then the doors 021/022.

## Quick Recovery
| Field | Value |
|---|---|
| **Active** | Task 015b (refused-edit repair), FULL, opus/high. The first implementer stopped with 7 design questions; the main session settled them from the owner's 2026-11-26 rules (decisions.md, last row) and split the task. Running in parallel, each in its own worktree off `agent/015b-refused-repair` (7336d9fc1d): 015b-1 engine (`agent/015b-engine`, sonnet), 015b-2 facade (`agent/015b-facade`, sonnet), 015b-4 approval item (`agent/015b-item`, sonnet). NEXT: merge the three into `agent/015b-refused-repair` → 015b-3 orchestrator + harness (opus: step `redline.repair` names operation `redline`, attempt + 1; repair-plan AI step; notes from the first pass; new plan blob + hash) → one adversarial review (opus) → fixes → merge to project branch, build, tests, ArchTests, publish size → ✅; tell acclerator-r1 (engine flags) and ontology-r1 (if Signals files touched). The empty worktree `spaarke-wt-agent-015b-repair` holds the parent branch. |
| **015 (015a)** | ✅ merged `9795b6cc60` + follow-up merge (re-check F3/K fixes `e52c516830`). Publish size +0.01 MB (41.96 → 41.97, 194 files). Filed #3498 (analysis routes refuse a service-request analysis; fix must keep it hidden from the requester until return; with uac-r2). Schema script `scripts/Add-IntakeSourceStandardColumns.ps1` NOT run: every NDA Persist fails until it is (owner OK needed). Agent worktree removed. |
| **024** | ✅ merged `296ee787ec` (pushed). AccessTableReaderScanTests lists sprk_processingjob as not access (runs read per request after the caller-scoped request check, both routes; uac-r2 accepts on that condition and verifies in the diff). PR must: send uac-r2 the access diff vs merge base, state the route depends on #2393 off dev (403 fail closed), and answer how the internal route is guarded (IntakeRunStatusAuthorizationFilter, caller OBO Read on the request). Worktree removed.
| **020** | ✅ merged `0f5fe458a7`, completion `c4808a1fa0`. Worktree removed.
| **Next action** | Ask the owner the open questions below → 015b → PR (019+025+018+020+024+015) with master merged in on the owner's go: re-measure publish size vs fresh master, send uac-r2 the access diff vs merge base (they accept sprk_processingjob as not-access on condition: runs read only per request after the caller-scoped request check; both routes answered), PR states 024's dependency on #2393. |
| **018** | Ribbon "Decisions" button renders on dev (2026-12-01 07:20Z 8/8 `-Verify`; real click opens the dialog, close refreshes the form). App reads its ribbon from `GetClientMetadata` (separate cache; check it if the button vanishes). Claim/approve live check needs 025 merged + deployed. Details `notes/018-record-decisions.md`. |
| **Merge interaction** | mcp-r1 PR #3448 (`WizardDialog.tsx`): whichever merges second rebases, re-points `wizardClaim.test.tsx` `openItem`, keeps `claimElsewhere: true`. Theme guard: whichever merges second deletes the DecisionItemWizard line from `scripts/quality/theme-guards.baseline.txt`. Branch is ~340 commits behind master. |
| **Merge / deploy path (uac-r2)** | For each merge: master into branch, CI green, access diff vs merge base to uac-r2, their answer, master merge on the owner's go, SHA to uac-r2. Dev BFF deploys only from a master SHA the owner names in the uac-r2 session. |
| **Known CI stalls (not ours)** | advisory `api-insights-integration` (#3255), `Server tests (office scope)` 20-min cap (#1474, #2767). Required checks: `Router` + `Client lint`. |
| **After master deploy (008)** | `Seed-PlaybookConsumers.ps1` for the agreement-edit-plan Binding; redeploy `notes/spikes/dev-intake-engine.bicep` step 3 with the CI `latest.json` digest. |
| **Dev state** | Engine `mi-intake-engine-dev`, queues `intake-engine-requests`/`-completions`, `spaarke-intake-cae-dev` + `spaarke-intake-job-dev`, `intake-staging` (7-day rule). 010/011 columns live. 014 settings applied. `sprk_recorddecisions` page + launcher + ribbon on dev. |

## Open owner questions
1. Which NDA outputs return to the requester on approval: external + clean (as built in 015a) or external only?
2. OK to run `scripts/Add-IntakeSourceStandardColumns.ps1` on dev (`sprk_sourcestandard` on sprk_document + sprk_analysis)?
3. Copilot-door default for send-email-updates (now OFF).
4. Read-only dev check that the claimer column is unsecured (025 guard).
5. PR of 019+025+018+020+024+015 with master merged in, on the owner's go.
7. 015b: should edits refused by the facade's exact-match pre-check get the same one AI rewrite as engine refusals (the facade does not return their content today)?
6. Older: staging retention on stamps (7-day soft delete); 006 live threaded-reply test send.

## Decisions this session (2026-12-01, all in notes/decisions.md)
015 split (owner); sprk_sourcestandard on document + analysis (owner); 015 persist writer; 020 single-owner notify + cycle-aware marker. Notes added to 021/022/043 POMLs (Submitted stage at create, release only ReturnRoles at Return, pre-check draft container at submit).

## Standing directives
- Never `git stash`; never `python -` heredocs (PowerShell tool); every Agent launch names a model.
- Don't edit other projects' worktrees; coordinate by message (acclerator-r1, provisioning-r1, uac-r2, ontology-r1, ebilling-r1).
- Never put accelerator `answer-key/` or real NDAs where an agent can read them.
- No edits to `Services/Finance/Submission/` before eBilling UAT sign-off.
- Change accelerator engine code in `src/accelerators` when our requirements need it (never fork); tell acclerator-r1.
- New tests under KEEP paths. Sub-agents commit only their own files by path; the main session owns TASK-INDEX.md, current-task.md, POML status and `.claude/`.
- Merge to master only with the owner's go; live Azure/Dataverse/email actions need the owner's OK.
- Public repo: no vulnerability mechanics, environment/record/identity ids in commits, notes, issues or PRs.
- Commits: `$env:PATH="C:\code_files\spaarke\node_modules\.bin;$env:PATH"`; `git commit -F <file> -- <paths>`.
