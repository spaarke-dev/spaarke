# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-08 (context 85%). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535 (Board #2, label `spaarke-rules-engine-r1`).

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — **Wave 2 in progress**. Wave 1 DONE (9/9, reviewed, all review F-findings fixed; ArchTests 3106/3106, BFF 0/0) |
| Wave 2 done | 008, 009, 300 (committed + pushed) |
| Wave 2 running (background agents) | **101** rule model + canonical hash (sonnet xhigh) · **102** catalog/signal-map/parameter models (sonnet; may report a seam shared with 101 — merge after both) · **103** date library (opus) · **004** migration spike 4–7 (opus) |
| Wave 2 still to start | **013** extraction probe (opus; its CU arm needs an owner-approved resource — run the other arms) |
| Dispatch rules | Concurrent agent cap = **4**. Agents run `task-execute` in this worktree and never commit / never edit TASK-INDEX or current-task. Main session: read report, `git status`, commit task files by path, mark ✅ in TASK-INDEX, run `scripts/check-task-status-drift.ps1`, fold hand-offs into later POMLs as `<constraint source="task NNN">` (insert after `<constraints>`), re-lint (`scripts/Validate-TaskPoml.ps1`), push |
| Next action | (1) Commit the uncommitted review fold-ins below. (2) On each Wave 2 completion do the commit routine; start 013 when a slot frees. (3) After Wave 2: build BFF + full ArchTests (background), ONE adversarial review of the wave diff (from 1911550251.. HEAD, minus docs), fix F-findings, push, checkpoint, then Wave 3 (W03a 104/105/106/115 after W02a; W03b 302/303/305 blocked on U-06 owner sign-off; W03c 005 needs owner schema acceptance) |

## Uncommitted right now

- `notes/policy-store-fit.md` §10.2 (uac-r2 review), constraints added to `tasks/303-*.poml`, `tasks/414-*.poml`, `tasks/305-*.poml`. Commit as "docs(rules-engine): record uac-r2 review of sprk_rulesimulation".
- Agent work in progress (do not commit until each reports): `src/server/shared/Spaarke.Rules/**`, `tests/unit/Spaarke.Rules.Tests/**`, `src/server/tools/Spaarke.Rules.Migration/Assemble/**`, `content/docketing/drafts/**`.

## Coordination state

- **IP module** (`IP module design review (spaarke-ip-module-r1)`): fact contract 1.2.0 agreed; U-18 split agreed. Sent task-011 gaps (G-2 right-level last paid period → propose in 1.3.0 with W5; Q-1 header; Q-2 ownership note; OQ-6; Q-6 code lists). Awaiting reply. Pending: 1.3.0 (W5), OQ-2 (blocks 405).
- **ontology-r1**: technical review of U-06 received and recorded (`notes/policy-store-fit.md` §10.1): 9/11 agree; Q4 narrowed to DocketingSettings only; Q8(a) field-securing `sprk_domain` rejected. Folded into 302/303/305. Wants the 302 PR and the §3 terminology PR.
- **uac-r2**: reviewed `sprk_rulesimulation` (§10.2): not secure-family under conditions (a) org-level settings version only, (b) report omits secure-matter lines. Folded into 303/414/305. Wants the 305 diff.
- **ebilling-r1**: asked (Q2 Official scope, Q3 release columns, Q7 L-1 ProcedureResolver, storedfile lookups). Awaiting reply.
- **Onboarding**: WP-7 amendment awaits field-mapping-r1 review + owner approval (blocks 416). `sprk_source` Engine = 5 ours.
- Filed **#3933** (pre-existing multi-owner `sprk_event` status/due writes).

## Open owner questions (collected; tell the owner at the end of the wave)

U-05 trust order (A recommended) · U-06 policy-store sign-off (with reviews in §10) · U-09 `sprk_blockid` column · U-17 ADR-038 KEEP paths for `Spaarke.Rules.Tests` + `Spaarke.Rules.Migration.Tests` · U-21 assign email for engine Tasks (305 suppresses bulk by default) · U-22 secure-record aggregate in simulation counts (show one unidentified number vs exclude) · SV-10 `authored-draft` value · task 300: confirmation-state option set (Pending/Confirmed/Corrected/Auto-created/Dismissed) and optional extra columns (date-library version, numeric confidence, family sequence) — option values are permanent · task 008 Q1–Q3 (to-do rules out of R1; to-do domain may read open-work status?; live flows unchecked) · golden cases 011/012/017/030/031/032 · volume Q1–Q6 · confirm live `sprk_eventset` = 0 rows (MCP reads "not entitled") · earlier: U-02, U-03, U-04, U-07, U-08, U-10–U-15, U-19 (OQ-2), U-20 · Helios tree has hard-coded credentials at six locations (`notes/review-helios-docketing-2026-12.md` §6.6).

## Standing rules

No `git stash`; no `python -` heredocs (Bash hangs — PowerShell + script files); live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model on every agent launch; legacy/Helios content is draft until verified; never open tblAppToken*, tblUserInfo*, Sessions*.
