# Current Task State — spaarke-intake-pipeline-r1

> **Last Updated**: 2026-11-29
> **Phase**: Phase 0 done except 008's BFF steps; Phase 1 in progress. Done: 001–007, 009–014, 016, 017, 023. 014, 017, 023, 016 are in **PR #3352** (open, not merged). 008 🔄. Last master merge: PR #3253 at `a7712744d4` (live on dev in uac-r2's `5fb5cfb389`).

## Quick Recovery
| Field | Value |
|---|---|
| **Active** | Merge path (owner "Yes merge and 016 and 023", 2026-11-28). **PR #3352** open against master at `adc50a6622` (master merged at `a8eab5449f`), bound in ccd_pr, CI pending; Auto-fix not on. Verified on the merged tree: build 0 errors; ArchTests 2,915/0; Signals+Intake+OntologyAdminAuthoring 6,662/0; integration project 333/0; publish +0.08 MB zipped (41.90 MB vs master 41.83 MB, 194 files each); no vulnerable packages. Full unit suite locally: load timeouts only (a failing class passes alone), plus `EventStatusDeprecationTests` red on master (#3246/#3175/#3182, not ours); CI unit run is the confirmation. Fixed `OntologyAdminAuthoringEndpointTests:233` for the 3 new Decide-lane entries (told ontology-r1). PR number sent to ontology-r1 and uac-r2 |
| **Next action** | (1) CI green on #3352 (known stalls below are not ours). (2) Peer acks in. (3) Owner's final go → merge #3352; send the master SHA to uac-r2 (patch check vs `7c42d229d9`; it rides a later dev candidate). Later: revise 018/019 POMLs for the Decide lane (019 carries the DecisionWizard fixes, items 1–6 in its notes, before either intake policy is enabled). Open from 017: execute-time refusal 500 vs 403 (ontology task 240, after merge); Work Item owner team vs claim team; #3340 second cycle (before doors 021/022/043/044); unclaim not built; claimer not cleared after triage. Policy seeds (`scripts/intake/Apply-IntakeApprovalPolicy.ps1`, triage policy) written, not run (owner go). Infra prerequisites (owner OK): BFF receive rights on the engine queues' DLQs. **014** dev deploy needs `ServiceBus__IntakeEngineCompletionQueueName=intake-engine-completions`, `IntakePipeline__Engine__StagingBlobEndpoint` (staging account endpoint), and blob data rights on `intake-staging` for the BFF identity (owner OK). 015 must use a new, higher dispatch attempt on re-drive and name engine steps by operation (014 notes) |
| **Merge / deploy path (uac-r2)** | For each later merge: master into branch, CI green, access diff vs merge base to uac-r2, their answer, master merge with owner go, SHA to uac-r2. Dev BFF deploys only from a master SHA the owner names in the uac-r2 session |
| **Known CI stalls (not ours)** | advisory `api-insights-integration` 40-min stall (#3255, quality alert #2060); `Server tests (office scope)` 20-min cap (#1474, #2767). Required checks are only `Router` + `Client lint` |
| **After master deploy (008 follow-ups)** | `Seed-PlaybookConsumers.ps1` for the agreement-edit-plan Binding (held: catalog health drift until the BFF has `ConsumerTypes.AgreementEditPlan`); redeploy `notes/spikes/dev-intake-engine.bicep` step 3 with the CI `latest.json` digest (dev runs spike image `spike-9bad3f4815`); `ServiceBus__IntakeEngineCompletionQueueName=intake-engine-completions` with task 014 |
| **Dev state** | Engine: `mi-intake-engine-dev`, queues `intake-engine-requests`/`-completions` (spaarke-servicebus-dev), `spaarke-intake-cae-dev` + `spaarke-intake-job-dev`, `intake-staging` in `sprkspaarkedevebillsa` (7-day rule; eBilling knows the one-policy rule), AcrPull on `sprkcontrolplanedevacr`. Dataverse: 010 columns live; 011 columns live; `agreement-edit-plan` Action row `22172ab1-82ea-f111-84ea-00224820fd20`. Dev `/healthz/catalog` was already 503 (8 bindings without constants, 3 tool description drifts) before us |
| **Spike facts (008)** | 3/3 NDAs completed, 9/9 .docx byte-identical to local; replica start ~47–50 s dominates (~2.2–2.5 min per NDA for segment + redline); consider one execution for both ops in 014 if needed |
| **Decided 2026-11-27 (owner)** | 010 column names/values agreed with ontology-r1 (notes/decisions.md; intake reads exclude null `sprk_intakestage`); assigned attorney = existing `sprk_assignedtointernal` (contact) via `ResolveContactForUserAsync`; 010 dev run OK; 008 dev deploy OK; 013 run ownership routed + role/column changes "do it now" |
| **Open owner questions** | (1) Staging retention on stamps: stamp storage has 7-day blob soft delete, so a deleted staged NDA stays recoverable ~14 days; accept or isolate staging (before customer rollout). (2) Copilot-door default for send-email-updates (column default No for now). (3) 006 live threaded-reply test send (recipient, shared mailbox) |
| **Unresolved (spec)** | (2) ADR-049 scope → `/adr-check` (090) |
| **External gates** | eBilling UAT (ebilling-r1 task 163) → 050; Model 2 registry import → before any Model 2 rollout |
| **CI** | PR #3253 draft, Auto-fix on, green at `d00ec01ca1`. Engine-image push leg is master-only (OIDC trusts master); a branch workflow_dispatch fails by design |
| **Commit hook gotcha** | `$env:PATH="C:\code_files\spaarke\node_modules\.bin;$env:PATH"` before `git commit`; message via `git commit -F <file>`; a bad pathspec in `git add` aborts the whole add |

## Standing directives
- Never `git stash`; never `python3`/`python -` heredocs in Bash (use the PowerShell tool); every Agent launch names a model.
- Don't edit other projects' worktrees; coordinate by message (accelerator "acclerator-r1", provisioning "provisioning-r1", access gate "uac-r2", ontology "ontology-r1", eBilling "ebilling-r1").
- Never put accelerator `answer-key/` or real NDAs where an agent can read them.
- No edits to `Services/Finance/Submission/` before eBilling UAT sign-off.
- Change accelerator engine code in `src/accelerators` when our requirements need it (never fork); tell acclerator-r1.
- New tests go under KEEP paths (`tests/CLAUDE.md`).
- Sub-agents commit only their own files by path; the main session owns TASK-INDEX.md, current-task.md and `.claude/`.
- Merge to master only with the owner's go-ahead; live Azure/Dataverse/email actions need the owner's OK; dev BFF deploys only via uac-r2 from master.
