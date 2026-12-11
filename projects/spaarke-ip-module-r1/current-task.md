# Current Task State

> **Last Updated**: 2026-12-11 (wave 9 running; checkpoint at 86% context)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch tip** | `work/spaarke-ip-module-r1` at aa1811e997 (pushed). Done this wave: 029 (a-e, uac-r2 accepted), 036 (accepted), 054 (merged, not applied to DEV). 042/044 are live in DEV. |
| **Running agents** | **037** (`C:\wt\ip037`, opus): slice **037a only** (DecisionRecordWriter wizard kind with no Signal, as 023), then report; 037a goes to uac-r2 before 037b. **051** (`C:\wt\ip051`): fixing the concurrent-create race + jest + code-review; uac-r2 is running an independent Opus review of 0d8949a4a0..c691c84ae7 — HOLD merge for its verdict; send it the fix SHA if the fix touches the key-field route, sibling check or its lists. **046** (`C:\wt\ip046`): SpaarkeMaster source sync from DEV + #3954; stops before the verification import (owner OK). **060** (`C:\wt\ip060`): renewal schema script (dry run only) + secure-list plumbing (uac-r2 review). |
| **Owner decisions 2026-12-11** | 037: Decision kind like 023; NO copied inventor/owner rows (rights inherit at read time; design 5.6 corrected); rights created synchronously within ~5 s, priority links + Decision in an ADR-004 background job; measure in DEV after 047. Recorded in notes/decisions.md and the 037 POML. Rules engine told. uac-r2 asked for conditions on the background job (answer pending). |
| **051 probe** | PASS on DEV (owner go): Secure Record Owners owns family, class row, design family, design item; 6 test rows deleted. Evidence sent to uac-r2. |
| **Browser checks (owner said use the pane)** | Matter Management: Patents area (families, patents, utility models, SPCs) and Trademarks area open; **New IP Right** replaces platform New and opens the Create IP Right wizard. The wizard Type picker and the IP Administration page cannot load data because the DEV BFF has no IP routes yet (IP routes reach DEV only with task 047); the admin page shows its designed retry state. |
| **Owner to-dos** | 054 DEV apply (form sections + class/design ribbon) — owner declined the ask for now; do not re-ask until they raise it. 046 verification import needs OK when 046 reports. #4055, #4056. |
| **Merge routine** | After a task reports: full ArchTests (only 3 known failures: ISS-039, Core User ratchet, 022b = #3954). Merge into the work branch, build, push, mark TASK-INDEX, `Remove-WorktreeSafe.ps1`, delete branch. Access/secure-list/guard/ledger changes go to uac-r2 before merge. |

## Next after this wave

037b (commit) after uac-r2 accepts 037a; 052 after 051+037; 061 after 051; 043 after 037; 062 after 061+037; 063 after 060+062.

## Commit notes

- Before each commit: `$env:PATH = "C:\code_files\spaarke\node_modules\.bin;" + $env:PATH`. Merge commits may skip hooks. Never `git stash`. A fresh restore may need `-p:NuGetAudit=false`.
