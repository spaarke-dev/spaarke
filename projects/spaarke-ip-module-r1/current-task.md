# Current Task State

> **Last Updated**: 2026-12-22 afternoon (064c-1 and base-date check in review; PeriodStanding and DEF-40 (c) building)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`, pushed. Holds 064a, 064g-1, 064h, engine 405a and the renewal switch (f6cb4619b8, off by default). rules-engine lands its tasks here: **never rebase or force-push**; update with `git merge --ff-only origin/work/spaarke-ip-module-r1`. |
| **Public repo rule** | Commits, notes, issues and test names say what is REQUIRED, not what is missing (uac-r2, 2026-12-22). Detail lives in the shared notes folder: `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7` (`renewal-switch-on-list-full-2026-12-22.md`, `renewal-input-table-full.md`, `405k-daily-renewal-check-shape.md`). |
| **With uac-r2 (one pass each)** | 064c-1: ip-r1/task-064c at 44d38219de (C:\wt\ip064c). Base-date check: ip-r1/basedate-check at e1669084e8 (C:\wt\ipbasedate). Both pushed, merge cleanly. **Base-date: CHANGES** (a lookup supplied without an id must be refused as undecided); the fix is being built in C:\wt\ipbasedate, then only the fix diff goes to uac-r2. ArchTests 3,915/0 each; full unit runs had 51 and 31 failures on an overloaded PC, all passed on rerun. After AGREE: ask the owner's go to merge each. |
| **PeriodStanding (agent a65ddfcfd9c3b9922 running)** | C:\wt\ipstanding, branch ip-r1/period-standing-final: shape 260f9fb2c0 (cherry-pick of rules' d7f60d6d57), logic e67d7ac11d. Finishing a SEPARATE writer-only commit: due date, grace end, periods covered on the renewal; service start, set-by, set-on on the right and family; right and design item on the expected secured list. When it reports: check, run full suites, push, send BOTH shas to rules-engine-r1 (405c waits, local 4936e79dfa) and uac-r2. |
| **DEF-40 (c) (agent a35a90dca8ac5b3c8 running)** | C:\wt\ipstagecheck, branch ip-r1/stage-change-check. Shape: notes/def40-c-stage-change-shape.md (§15 rulings win). The stage is secured too. When it reports: check, full suites, push, two uac-r2 Opus passes. |
| **Next IP slices (all before switch-on)** | (1) links on the right: caller check + app write, then secured (after (c), short shape first); (2) grant and registration dates: typed change, form and dialog follow; (3) filing types: admin route only, role change, audit, creating code refused on generic updates; (4) fact source and W3 read one history, and a W3-id row by another application = "can't be read"; (5) batched application reads (#4260), after (4); (6) milestone Action for a first fee, with 405k slice 7: separate milestone map, not the base-date map. Then 064c-2..5, 064b, 064d, 064e, 064f, 064g-2. Shapes for (2) and (4) go to uac-r2 before building. |
| **Filed today** | DEF-42 #4444 (closing a right with the IP roles), DEF-43 #4445, DEF-44 #4446, DEF-45 #4447 (import batch: Loading with approval held; IP builds the fact when onboarding starts 4f). |
| **Open owner questions** | 1. Who may close a right: IP users + administrators (recommended) or administrators only (role grant on `sprk_ipclosedreason_ref`; live step needs a separate go). 2. A visible "changed by" person column on the right before the first customer (recommended), or the log only. 3. ASKED (OQ-12): may 405g come after switch-on if 405k is live first (gap about 24 h, 48 h if a check fails)? 405g stays required until yes; then tell rules-engine-r1 in the owner's words. 4. Must the reinstatement record say whether the lapsed fee was paid (recommended yes)? |
| **Exact next action** | **064c-1 fix is being built** (Opus agent a10201d4da5449221; brief `ip-064c-1-fix-brief.md` in the shared notes folder). **Renewal key removal** AGREED by uac-r2 (ip-r1/renewal-key-removal; its two small requests added after): ask the owner's go to merge. **New slice, needs a free agent slot after PeriodStanding merges:** a field-security script for the sprk_iprenewal list and the instruction columns (scripts/common/IpRenewalExpectedSecuredColumns.psd1 is only the list; copy the pattern of Set-InvoiceFamilyFieldSecurity.ps1); send uac-r2 its name and dry-run format. Live order: notes/renewal-key-removal.md. Wait for: three agents (PeriodStanding, DEF-40 (c), base-date fix a6d1d37c1147001b8), uac-r2's 064c-1 verdict, the owner's go to merge the renewal key removal (repo only, built in C:\wt\iprenewalkey, branch ip-r1/renewal-key-removal; onboarding said yes; conditions at the end of defer-issues.md; both live steps wait for the owner's go in uac-r2's session). While waiting, draft the shapes for slices (2) and (4). |
| **Master hold** | 405c and the module-merge conditions, then the owner's go. Merge master first (YamlDotNet #4425; until then `-p:NuGetAudit=false`). A merge to master can publish the Console to DEV: say so when asking. |
| **DEV live state** | BFF build 95, no IP code, gate PASS. Dev holds no IP rights. Nothing IP applied today. |

## Peers

- uac-r2: local_94feedd9-4df1-43b0-b64b-8f530ca3626a (review gate; BFF deploys).
- rules-engine-r1: local_4d54f7e0-1205-4439-b10a-98168ef2752f (405a and 405c on our branch; 410 bindings in task-064-notes.md).
- data-onboarding-r1: local_88c89de6-2882-460f-aa55-f624cc20a6fd (waits for the IpBaseDateCheck heads-up).

## Commit notes

- Before each commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"`. Never use `git stash`. The repo is public. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. Run the FULL unit suite (not only `~Ip`) before any merge; the filtered runs missed 3 failures on 2026-12-21.
