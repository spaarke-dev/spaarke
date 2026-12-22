# Current Task State

> **Last Updated**: 2026-12-21 evening (064a, 064g-1 merged; 064h in fix round)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1` at **832a536902**, pushed. Master 1932613443 merged in (owner go) and 0 behind master. Contains: 064a (renewal decisions, W5), 064g-1 (decisions changeable until Paid/Lapsed, office-local lapse date). rules-engine-r1 branches 405 from it, so **never rebase or force-push**. |
| **Known failures on the work branch** | 3 tests, confirmed: RecordProcedureDecisionJobTests K1 ×2 (`decision_ip_renewal_lookup_failed` missing from the Signals job's classification table), and the RefuseAppOnlyWriteCharacterization golden file (898 lines expected, 1,117 actual, after the master merge). They are being fixed on 064h. |
| **Active slice: 064h** | Branch ip-r1/task-064h (C:\wt\ip064h), head 1133945353, pushed. Commits: office zone column `sprk_iprenewal.sprk_officetimezone` + `FromIntent(..., string? officeZoneId)`; W3 refuses scope Off (`ip_renewal.scope_off`); fact doc `renewalScope {ENGINE_MANAGED|MONITOR_ONLY|OFF, RIGHT|FAMILY|DEFAULT}`, contract 1.5.0; Pester fix. The implementer agent is running the fix round. |
| **064h fix round (implementer agent)** | (1) classify `decision_ip_renewal_lookup_failed`; (2) golden file: explain every line, then regenerate; (3) W3 refuses a Closed right (lifecycle 659490003), code to be named, to tell rules-engine; (4) uac-r2 F3: the zone guard also catches the collection-initializer write; (5) K4: OfficeZoneOf returns null on `EngineEventColumns.ZoneIdProblem`; (6) K2: correct the note about Abandoned rows with a null zone, plus an Abandoned test; (7) binding notes; (8) FULL unit run and full ArchTests. |
| **Exact next action** | When the agent reports: check its result, push ip-r1/task-064h, send the fix head to uac-r2 (it checks the fixes itself), then ask the owner for the merge go. After the merge, send the merge head to rules-engine-r1 (405a waits for it) and tell it the Closed-right refusal code. |
| **Open owner questions** | None pending. Answered today: merge 064a (yes); Pay → Hold allowed (D-21a: switchable until Paid or Lapsed); lapsed rights can be reinstated (D-21b); D5 (after reinstatement, lapsed-period decisions stay as history); merge 064g-1 (yes); merge master in (yes). |
| **Next slices** | **064g-2:** Will-lapse stage move on Abandon, plus restore. Must land no later than 064f. Needs `sprk_stagebeforelapse` (writer-only) and the stage seed (owner go). **064b/c/d/e/f** as planned. 064c: instruction path, with field security on the instruction columns, setby/seton, stagebeforelapse and officetimezone, all live steps. IpBaseDateCheck goes in the shared registry before onboarding 4f: the result names its code, filing type, action code, column and stage; plus a shared action-code → column map (D-ON-25, agreed with data-onboarding-r1). |
| **Notes** | notes/task-064-notes.md (owner decisions D-21a/b, D5, rules-engine answers, uac-r2 rulings, bindings for 064c/064f/405/410), task-064a-notes.md, task-064g-notes.md (in the 064g worktree, merged), ip-will-lapse-sweep-design.md, defer-issues.md (DEF-40 #4405 with D-ON-25). |
| **DEV live state** | Unchanged today. Dev BFF build 94 (no IP code) passed its gate and is the baseline; rollback is 93. Pending live steps, each needing the owner's go in uac-r2's session: create the officetimezone column; field security per the DEF-40/064c list; earlier items (issecure step 0, Repair, Lock, renewal Create removal, role-XML export). |
| **Master order** | IP branch held off master until the module-merge conditions are met (see project CLAUDE.md; DEF-40; 064 a–f; full uac-r2 module review). |

## Peers

- uac-r2: local_94feedd9-4df1-43b0-b64b-8f530ca3626a (review gate; BFF deploys).
- rules-engine-r1: local_4d54f7e0-1205-4439-b10a-98168ef2752f (405a and 405c on our branch; 410 bindings in task-064-notes.md).
- data-onboarding-r1: local_88c89de6-2882-460f-aa55-f624cc20a6fd (waits for the IpBaseDateCheck heads-up).

## Commit notes

- Before each commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"`. Never use `git stash`. The repo is public. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. Run the FULL unit suite (not only `~Ip`) before any merge; the filtered runs missed 3 failures on 2026-12-21.
