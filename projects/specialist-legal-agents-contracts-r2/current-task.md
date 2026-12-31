# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-30 (firm default Reasoning live on dev as version 3)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 043 🔄 Golden sets for two profiles, ratchet probes, document checks (`tasks/043-*.poml`). STANDARD; Step 9.5 gates mandatory (testing tags). |
| **Step** | Engine image, switch, PR #4899 (build 112) and our four restored prompts are LIVE on dev. Ten reviews completed 2026-12-30: 31 of 110 topics differ with Standard, 18 with Reasoning. Results and causes: `notes/verification.md`; raw: `notes/golden-dev-043.json`. |
| **Status** | 001, 002, 003, 010–014, 020, 021, 030, 032, 033, 040–042 ✅; 022, 023, 025 🔄 (portable parts built; rest waits for the shared runner); 031 🔄 (built, page on dev; full end-to-end checks not done); 043 🔄; 024, 044, 090 🔲 |
| **Next Action** | Rerun with fallbacks done: Standard 34 of 110 topics differ, Reasoning 12, all needless edits (`notes/verification.md`). (1) Done: PR #5063 merged as `f4cf3622f6` (firm default Reasoning, version 3 live on dev; no deploy needed). (2) Owner decided "Whole clause"; the prompts and (3) the second attempt after a refused answer are merged (PR #5117, `794e94f9bb`); the BFF part waits for the coordinator's next dev build. Waiting for the owner's go for the two dev prompt rows and a rerun, and time a redline summary on Reasoning against its 4-minute limit. (4) The "which document" check (mcp-r2 N2). (5) Step 9.5. |

### Findings of the first live runs (2026-12-29)
- **Cut plan, stray topic:** fixed in PR #4899, live; did not come back in the 2026-12-30 run.
- **Rules missing on dev (restored 2026-12-29, owner go "Yes, restore them").** `Deploy-ActionMirrors.ps1` had stored every string in a list as `{"Length":N}` (#3763). position-plan, key-terms, obligations and redline-summary were patched one by one with the fixed script; each readback equals its file, and only `sprk_systemprompt` changed. The 2026-12-30 runs had them; earlier ones did not. Intake (2 rows) and ebilling (5 rows) restore their own.
- **Over-editing (fix: PR #5000, merged `1375b14b1c`; live on dev 2026-12-30).** 22 of 49 differences: the firm profile holds only the Preferred line, never the Fallback, so the model edits clauses the playbook accepts. Owner 2026-12-30: add the fallbacks. Since 2026-12-31 a clause that meets the fallback is accepted whole (PR #5117, merged `794e94f9bb`; dev prompt rows not written yet); it is never mentioned in comments (prompt rule only; no output check). The playbook's Prohibited line is still not shown to the model: decide after the rerun.
- **Plan call can outlast the job: fixed, not on dev yet.** PR #4965 merged 2026-12-30 as `b03fb11881`; the release coordinator has the SHA. One Reasoning plan took 516 s, most likely a silent retry after the 300 s limit (not proven); the job lock is renewed for 10 minutes. Now: 9 minutes in total for the call, and a log line per retry ("OpenAI call retried"). Other jobs with the same gap: issue #4964.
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


---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Decisions**: `notes/decisions.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
