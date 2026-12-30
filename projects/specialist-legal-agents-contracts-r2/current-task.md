# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-30 (ten reviews ran; time-limit fix in PR #4965; two owner answers open)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 043 🔄 Golden sets for two profiles, ratchet probes, document checks (`tasks/043-*.poml`). STANDARD; Step 9.5 gates mandatory (testing tags). |
| **Step** | Engine image, switch, PR #4899 (build 112) and our four restored prompts are LIVE on dev. Ten reviews completed 2026-12-30: 31 of 110 topics differ with Standard, 18 with Reasoning. Results and causes: `notes/verification.md`; raw: `notes/golden-dev-043.json`. |
| **Status** | 001, 002, 003, 010–014, 020, 021, 030, 032, 033, 040–042 ✅; 022, 023, 025 🔄 (portable parts built; rest waits for the shared runner); 031 🔄 (built, page on dev; full end-to-end checks not done); 043 🔄; 024, 044, 090 🔲 |
| **Next Action** | (1) PR #4965 (worktree `C:\code_files\spaarke-wt-contract-review-deadline`, branch `fix/contract-review-deadline`): fix the ArchTest failure below, then merge when CI is truly clean (owner standing rule), send the merge commit to the release coordinator, remove that worktree with `scripts/worktree/Remove-WorktreeSafe.ps1`. (2) Owner decision on fallbacks. If yes: `positions_seed_lint.py` + `build_firm_layer.py` + one prompt rule, tests, PR; then ask for the DEV write (firm profile and prompt row). (3) Rerun with `Invoke-ContractsGoldenDev.ps1 -Apply` (two at a time; ask the release coordinator first). (4) The "which document" check (mcp-r2 N2). (5) Step 9.5. |

### Master merge waits
Merging master puts three files in our diff that the restricted scan flags and the owner's exception does not cover (`Spaarke.Rules/Evaluation/Cycles/CycleSeries.cs`, `Spaarke.Rules.Tests/Model/ParametersCycleScheduleTests.cs`, `spaarke-ip-module-r1/notes/ip-fact-contract-v1.md`). Do not merge master before the owner decides. The PR does not need it.

### Findings of the first live runs (2026-12-29)
- **Cut plan, stray topic:** fixed in PR #4899, live; did not come back in the 2026-12-30 run.
- **Rules missing on dev (restored 2026-12-29, owner go "Yes, restore them").** `Deploy-ActionMirrors.ps1` had stored every string in a list as `{"Length":N}` (#3763). position-plan, key-terms, obligations and redline-summary were patched one by one with the fixed script; each readback equals its file, and only `sprk_systemprompt` changed. All reviews recorded so far ran without these rules. Intake (2 rows) and ebilling (5 rows) restore their own.
- **Over-editing (cause found).** 22 of 49 differences: the firm profile holds only the Preferred line, never the Fallback, so the model edits clauses the playbook accepts. The restored rules changed nothing here.
- **Plan call can outlast the job (fix in PR #4965).** One Reasoning plan took 516 s, most likely a silent retry after the 300 s limit; the job lock is renewed for 10 minutes. The fix: 9 minutes in total for the call, and a log line per retry. consolidation-r1 approved the `OpenAiClient` part at 93cd97006b; any further change to `OpenAiClient.cs` or `OpenAiRetryLogPolicy.cs` goes back to them. CI: `RouteAuthorizationGuardTests` reads the client library's `AddPolicy(...)` as an authorization policy (3 failures). Other jobs with the same gap: issue #4964.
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

- Put the playbook fallbacks into the positions the model sees? (asked 2026-12-30)
- May the three "Helios" files on master be treated as false positives in the restricted scan? (asked 2026-12-29; see "Master merge waits")

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Decisions**: `notes/decisions.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
