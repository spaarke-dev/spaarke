# Current Task State — spaarke-intake-pipeline-r1

> **Last Updated**: 2026-12-01 (checkpoint during wave P1-E)
> **Phase**: Phase 1. Done: 001–007, 009–014, 016, 017, 019, 020, 023, 025. 018 🔄 (only claim/approve live check left). Wave P1-E running: 015 (as 015a), 024. 015b written (open). 008 🔄 (BFF steps after master merge).

## Quick Recovery
| Field | Value |
|---|---|
| **Active** | Wave P1-E via task-execute (multi-task). Each task runs in its OWN git worktree cut from the project branch (the Agent `isolation: worktree` option cuts from master and auto-removes unchanged worktrees: do not use it). |
| **015 (015a)** | Worktree `C:\code_files\spaarke-wt-agent-015-nda`, branch `agent/015-nda-harness` (commits 6592bc39bc, 6ebe76b45f, 16dc6a13e2, 28d8d138ed). Opus review found 4 F1 + F2 + F4; FIX ROUND RUNNING (agent a0e45a83…): outputs Restricted until return; target ids + plan SHA-256 kept on the BFF-written step result, not engine-writable blobs; secure/different-container draft → hold `output_container_refused`; provenance check on existing rows at deterministic ids; analysis + clause table via canonical CreateAnalysisAsync/CreateAnalysisOutputAsync (extended with fixed id + service-request regarding); upload path `{run:N}_{role}.docx`; AgreementAiException classified; run /adr-check (ADR-049 Path C). NEXT: scoped sonnet re-check of the fix diff, then merge, then publish-size. Schema script `scripts/Add-IntakeSourceStandardColumns.ps1` NOT run (owner OK needed before any NDA run on dev). |
| **024** | Worktree `C:\code_files\spaarke-wt-agent-024-runstatus`, branch `agent/024-run-status` (996c7c501e, ceeddd8ace, c4e81b48ee, 568def78be). Two opus reviews done (auth task = 2 passes). uac-r2 ruling (a) implemented: `ReadServiceRequestRuns` ceiling set; role source tracked in issue #2393 (PR must say the route depends on #2393 off dev; off dev fails closed 403). Review 2 FIX ROUND RUNNING (agent a232d973…): F4 workforce ceiling missing in `ListedDocumentIdsAsync` (add `ReadCeiling(parentKind)`), internal route drops output ids the caller cannot Read (per-document caller probe, fault → 503), F2 stale ledger citations. NEXT: scoped re-check of the fix diff, merge, send uac-r2 the diff vs merge base with the PR. |
| **020** | ✅ merged `0f5fe458a7`, completion `c4808a1fa0`. Worktree `C:\code_files\spaarke-wt-agent-020-status` can be removed (8 files show M with empty diff = line endings) via `scripts/worktree/Remove-WorktreeSafe.ps1`. |
| **Next action** | Wait for the two fix rounds → scoped re-checks → merge 024 and 015 into the project branch (expect small conflicts in JobProcessingModule.cs, IntakeRunStore.cs, IntakeRunTestBed.cs) → `dotnet build` + scoped Intake tests + ArchTests on the merged tree → mark 015/024 ✅ (POML notes with rework line, TASK-INDEX, drift check) → remove agent worktrees with Remove-WorktreeSafe → file the out-of-scope defect `AnalysisAuthorizationFilter.cs:217` (no access path for a service-request-regarding analysis → 404) via /project-defer-issue-tracking if the 015 fix round leaves it → ask the owner the open questions below → then PR (019+025+018+020+024+015) with master merged in, publish-size vs fresh master, uac-r2 access diff. |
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
5. PR of 019+025+018(+020, 024, 015) with master merged in, on the owner's go.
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
