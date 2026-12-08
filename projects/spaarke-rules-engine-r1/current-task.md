# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-08 (after fix D 7bf6267000 and the wave 4b review 47ff5626a2). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535 (Board #2, label `spaarke-rules-engine-r1`).

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency"; "Yes continue when ready"; "status? continue when available") |
| Done | Waves 1–3b (reviewed `notes/review-wave-3b.md`, fixes A/B/R3b-13 in); wave 4a 200, 201, 203, 400 (reviewed `notes/review-wave-4a.md`, fixes C and D in, R4a-8 running); 113, 114, 205 (reviewed `notes/review-wave-4b.md`) |
| Running (4 agents, cap 4) | **206** US maintenance fees (told: grant-date projection fix is separate; declare recordsFact on the grant Action); **207** US trademarks + Madrid; **R4a-8** migration fix (flag legacy "Filing Date" drafts that can apply to a right with a parent; new MG gap, confidence low); **wave 4b fix A** (opus): R4b-2 expected Action sets catalog `recordsFact` date in `Timeline/ProjectionRun.cs`, R4b-3 bitemporal tests + must-fire control, K-4b-1 |
| Queued (next free slot) | **R4b-1** fix: `IpFactDocument` derives earliest ancestor filing date from `parentChain` (null under `parent: null` = NotApplicable, chain without a date = Unknown) + BFF `IpFactMapper` classification + `US-PAT-BENEFIT-CLAIM-PARENT` takes the earliest + CON-of-CON golden case + fix description (plan in `notes/ip-contract-alignment.md` §15 last bullet). Then **208** (US designs), **209** (US signal map), then 202, 212 |
| Next action | On each report: commit by path, run the touched test projects, mark ✅ / fix status, fold hand-offs, validate POMLs, push. 206 needs a golden case per PAT-MAINT rule (SA114 on `catalog/US-PAT-MAINT.json`) |
| Blocked (owner) | 302/303 (U-06 HOLD), 305 (#3933 HOLD), 006 (U-10 Excel report), 015 and 211 (U-13) |
| Dispatch rules | Agents run `task-execute` here; never commit / never edit TASK-INDEX or current-task / never `.claude/` / never `Spaarke.sln`. Main session: read report, `git status`, commit BY PATH with PATH prefixed `C:\code_files\spaarke\node_modules\.bin` (prettier hook). After a commit whose files prettier reformats, the index keeps pre-format copies ("MM"): `git restore --staged -- <paths>`, then check `git diff --ignore-cr-at-eol --stat` is empty. Mark ✅ in TASK-INDEX + POML `<status>completed</status>`, `scripts/check-task-status-drift.ps1 -Project spaarke-rules-engine-r1`, fold hand-offs as `<constraint source="...">` after `<constraints>` (XML-escape; scratchpad `fold-*.ps1` with `Add-Hand`), `scripts/Validate-TaskPoml.ps1`, push |

Startable-tasks query (PowerShell, from `projects/spaarke-rules-engine-r1/tasks`): load every POML, map id → status and `metadata/deps`, print open tasks whose deps are all `completed`.

## Uncommitted right now

- The four running agents' work only. Line-ending-only "M" entries with empty `--ignore-cr-at-eol` diffs are ignored.

## Coordination state

- **IP module** (session `IP module design review (spaarke-ip-module-r1)`): fact contract **1.4.0** (`dates.allowance`, `dates.nationalPhaseEntry`; columns with IP 050, served by 061). `dates.filing` is always the right's own date (R4a-8). IP 017 reference lists in dev (50 filing types; new XX-UM-REG, XX-UM-REGPCT, XX-PAT-PROV; contract-style required-link codes). **Awaiting:** G-1 (owner later list; we keep fail-safe Unknown), IP 031 before any engine write, 061 implements our `IIpFactSource`, 050 columns. To confirm with IP when 061 serves it: `parentChain` order and `filingDate` on every ancestor (R4b-1).
- **Onboarding**: D-ON-23 folded into 401, 415, 416, 608; `ImportTriggerPolicy` with onboarding 040.
- **uac-r2**: absent-record rules and change-set partitions folded (`notes/ip-contract-alignment.md` §14, §14.1).
- **ontology-r1 / uac-r2 / ebilling-r1**: want PRs for 302–305 (held); #3933 filed.
- U-08 purpose key agreed (`sprk_fieldmappingprofile.sprk_purposekey`), folded into 202 and 406.

## Owner questions

Ranked list: `notes/owner-questions.md`. Answered: U-06 HOLD, 305 HOLD, 005 gaps ACCEPTED, D-DK-17 = JPS, U-11 gate YES, U-22, D-ON-23. Open: section B working decisions (incl. Q-203-1 conversion rate) and section C per-task questions (incl. Q-205-1 and counsel items; K-4b-2 golden cases restate uncertain law).

## Standing rules

No `git stash`; no `python -` heredocs (PowerShell + script files, `python -I`); Bash `git ls-files`/`find` over the repo can time out while agents build — prefer Grep/Glob; live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model + effort on every agent launch; legacy/Helios content is draft until verified; never open tblAppToken*, tblUserInfo*, Sessions*; Helios credentials never copied or quoted.
