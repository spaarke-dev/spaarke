# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-29 (first live contract reviews on dev; two defects being fixed)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 043 🔄 Golden sets for two profiles, ratchet probes, document checks (`tasks/043-*.poml`). STANDARD; Step 9.5 gates mandatory (testing tags). |
| **Step** | Engine image and `ContractAgents__EngineOperations__Enabled=true` are LIVE on dev since 2026-12-29 (owner go; release coordinator). Profile B (Reasoning): nda, msa, svc, dpa completed with every topic answered; lic failed. Profile A (Standard, the firm default): nda failed. Results: `notes/golden-dev-043-profile-b.json`. |
| **Status** | 001, 002, 003, 010–014, 020, 021, 030, 032, 033, 040–042 ✅; 022, 023, 025 🔄 (portable parts built; rest waits for the shared runner); 031 🔄 (built, page on dev; full end-to-end checks not done); 043 🔄; 024, 044, 090 🔲 |
| **Next Action** | (1) Finish the fix (below): build, tests, review, PR, merge. (2) Send the release coordinator the merge commit for a dev build. (3) Rerun all ten reviews plus probes with `scripts/specialist-legal-agents/Invoke-ContractsGoldenDev.ps1 -Apply` (the owner's 2026-12-29 go covers these test runs). (4) The "which document" check (mcp-r2 N2). (5) `notes/verification.md`, then Step 9.5. |

### Master merge waits
Merging master puts three files in our diff that the restricted scan flags and the owner's exception does not cover (`Spaarke.Rules/Evaluation/Cycles/CycleSeries.cs`, `Spaarke.Rules.Tests/Model/ParametersCycleScheduleTests.cs`, `spaarke-ip-module-r1/notes/ip-fact-contract-v1.md`). Do not merge master before the owner decides. The PR does not need it.

### Findings of the first live runs (2026-12-29)
- **Cut plan (being fixed).** `ActionRunner` caps a non-reasoning answer at 4,000 tokens; a whole position plan does not fit, so the JSON is broken (`contract.review_plan_failed`). Fix: `LinearRunContext.MaxOutputTokens`, set to 16,000 by the position plan only. consolidation-r1 owns `ActionRunner`: they agreed 2026-12-29.
- **Stray topic (being fixed).** lic: `$.outcomes[5].topic` refused the whole review. Fix: the answer schema's topics are limited to the run's positions; the same outcome said twice counts once. No retry: one plan took over 4 minutes and the job lock is renewed for 10.
- **Rules missing on dev (the likely cause of the next point).** `Deploy-ActionMirrors.ps1` stored every string in a list as `{"Length":N}` (#3763), so our four Actions (position-plan, key-terms, obligations, redline-summary) run without constraints. Script fixed. Restoring the rows is a DEV write and needs the owner's go (asked 2026-12-29): `Deploy-ActionMirrors.ps1 -Filter <code>` from this branch; the dry run changes only `sprk_systemprompt`. Intake (2 rows) and ebilling (5 rows) were told.
- **Over-editing (open).** Of the topics expected unchanged, the reasoning model edited 19 across four agreements; one expected edit (svc.transition) was refused by the anchor check. Decide whether the prompt, the positions or the expected rows are wrong.
- **Runner:** documents made through the API need `sprk_filename`; the runner now sets it.
- **Rollback:** remove the switch setting; old image `sha256:81b77e8ec6943f2dd352b1ce590fe67890d8d13d893d451d840df2db248822f5`. Live image `sha256:f2e7beffb2eca63a7689f370429652891b2f840d94de336fee2a3f009688219f`. The release coordinator does both.
- **Owner question to ask with the results:** should the firm profile default to the Reasoning model (3 to 5 minutes a review) or stay on Standard?

### Blocked tasks (owner 2026-12-10: wait for the shared runner, consolidation task 063; still open on 2026-12-28)
- **022** key-term compare: facade 865236b573 + cell rows c3de25421f built. Waits: job start, run plumbing, MCP start call.
- **023** obligations: facade 592d476334 + review fixes 27fafd6a03 (intake accepted both). Waits: extract/confirm tools, proposal storage, gated create.
- **025** Word playbook export: mapper and staging gate 6e284c302c + review fixes ac96b886f5. Waits: start method, completion (store docx, complete the run), file delivery. Topic titles: the BFF has no catalogue; titles come from a lookup or the id slug. Embedding `topics.yaml` is an open choice.
- Document checks in 043 wait for 024; Word Run Review waits for 025.

### Next plugin version (owner decides and uploads)
- Name it "Spaarke"; scope "never draft contract text" to contract review; add instructions for a plain list request and for Word agreements first. Measure routing before the agent becomes the general one. Decision row: 2026-12-23.

### Critical Context
- **Owner gates.** Every DEV Dataverse write needs the owner's go. Deploys go only through the release coordinator.
- **Pre-commit scan.** Run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1` before every commit.
- **Consolidation.** Tell them before adding any field to `sprk_inputcontextjson`.
- **#1576 guard.** Keep `"isdisabled"` a string literal in `PlaybookRunRecordStore.ReviewRunQuery`.
- **Task 030, still to confirm on a live second profile write:** exact own-row version-fault kinds (b050e7060f). Known limits: a matter layer is ratchet-checked against firm only (role still applies at run time); the import port has no catalogue; other attorneys see a matter edit within the 90 s cache.
- **Open for ADR-028:** who may write Firm and Role layers, and who sets the role link.

---

## Waiting on

| From | What | Since |
|---|---|---|
| consolidation-r1 | Task 063 (shared runner); 063c waits for intake's "Phase 1 closed" | 2026-12-10 |

## Open owner questions

- None now.

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Decisions**: `notes/decisions.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
