# Current Task State

> **Last Updated**: 2026-12-22 evening (renewal key removal merged; base-date check agreed; four agents running)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`, pushed. Holds 064a, 064g-1, 064h, engine 405a, the renewal switch (off by default) and, since 04cc31d1f1, the renewal key removal (repo only, no live step). rules-engine lands here too: **never rebase or force-push**; update with `git merge --ff-only origin/work/spaarke-ip-module-r1`. |
| **Public repo rule** | Commits, notes, issues and test names say what is REQUIRED, not what is missing. Detail and agent briefs live in the shared notes folder: `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. |
| **Base-date check** | ip-r1/basedate-check at 50fc70db1b (C:\wt\ipbasedate). uac-r2 AGREE, if the full unit run (background task bh0b8a9xq; trx in the scratchpad `basedate-full`) shows no failure caused by it. Rerun failed classes; send uac-r2 any names. Then ask the owner's go to merge, then send data-onboarding-r1 the API. |
| **064c-1** | C:\wt\ip064c, ip-r1/task-064c. uac-r2: CHANGES. Fix being built (Opus agent a10201d4da5449221, brief `ip-064c-1-fix-brief.md`), with the shared fixture tests/fixtures/ip-renewal-instruction-levels/cases.json. Then: check, push, send the diff to uac-r2, tell rules-engine-r1 (405f). Goes live only behind the switch, together with 405f. |
| **PeriodStanding** | C:\wt\ipstanding, ip-r1/period-standing-final, built and pushed at 5f22d0acc8 (on 064c-1 a40aca299c). uac-r2 reviews it with engine 405c; rules-engine-r1 has the shas. Full suites queued (trx `standing-arch`, `standing-full`). Merge the 064c-1 fix into it when that lands. **Then send rules-engine-r1 that merged sha**: 405c merges once, on it. uac-r2 reviews 260f9fb2c0 and 5e730bcec8 with 405c now, and sees the merged result before it lands. Its golden file (RefuseAppOnlyWriteCharacterization) conflicts with the stage-change branch: regenerate at the second merge and compare answers by column name. |
| **DEF-40 (c)** | C:\wt\ipstagecheck, ip-r1/stage-change-check, pushed at 86168dbe3c. uac-r2 requires one change first: after the caller's check, compare stage, lifecycle and closed reason with the application's read at the same version (building: agent "Fix DEF-40 (c): compare status columns"). Then: check, push, full suites, publish-size delta, send that head for the two Opus passes. Owner's go to merge; then tell rules-engine-r1 and data-onboarding-r1 (closed reason writer-only). |
| **Import batch lookups** | C:\wt\ipbatch, ip-r1/import-batch-restrict (building, repo only): the IP tables' lookups to sprk_importbatch become Restrict on delete. Then uac-r2; the live step needs the owner's go. |
| **Two shapes, agreed** | `ip-shape-grant-registration-dates.md` and `ip-shape-one-renewal-history.md` (shared notes folder); uac-r2 and rules-engine-r1 agreed 2026-12-22, rulings at the end of each file. Order: history slice 1 (building: C:\wt\iprowid, ip-r1/renewal-row-id, agent "Build renewal history slice 1: row id"; needs the base-date merge first), slice 2 (two passes, after PeriodStanding merges), then grant dates slice 1 (two passes) and 2. Open with uac-r2: the durable trace of a corrected date (proposed: table audit on sprk_ipright plus the log). Owner questions to ask: is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal, an administrator corrects); are renewal rows imported at all (OQ-7); table audit on the right (live setting). |
| **Next slices** | (1) field-security targets, after PeriodStanding merges (brief `ip-field-security-script-brief.md`; one Opus pass); uac-r2 holds the live request until then. Live order: notes/renewal-key-removal.md. (2) grant and registration dates. (3) one renewal history, with RowIdOf moved to Spaarke.Dataverse and the id check. (4) W3 expected row state, before engine 405n (end of defer-issues.md; IP also makes the small handler edit; base it on 405c). (5) links on the right, after (c). (6) filing types admin route. (7) milestone Action for 405k. (8) batched reads #4260. Then 064c-2..5, 064b, 064d, 064e, 064f, 064g-2. |
| **Open owner questions (asked, no answer yet)** | A. OQ-12: may 405g come after switch-on if 405k is live first (wait about 24 h, 48 h if a check fails)? Recommended yes; 405g stays required until then; pass the answer to rules-engine-r1 in the owner's words. B. Must a reinstatement say whether the lapsed fee was paid? Recommended yes. C. Who may close a right: IP users + administrators (recommended) or administrators only; the role grant is a separate live go. D. A visible "changed by" on the right before the first customer (recommended), or the log only. |
| **Exact next action** | Wait for the four agents (064c-1 fix, history slice 1, DEF-40 (c) fix, import batch) and the full unit run; handle each as above. At most 4 agents run at once. |
| **Master hold** | 405c and the module-merge conditions, one full run with 0 failures on this branch, then the owner's go. Merge master first (YamlDotNet #4425; until then `-p:NuGetAudit=false`). A merge to master can publish the Console to DEV: say so when asking. |
| **DEV live state** | BFF build 95, no IP code. Dev holds no IP rights. Nothing IP applied. |

## Peers

- uac-r2: local_94feedd9-4df1-43b0-b64b-8f530ca3626a (review gate; BFF deploys).
- rules-engine-r1: local_4d54f7e0-1205-4439-b10a-98168ef2752f (405a and 405c on our branch; 410 bindings in task-064-notes.md).
- data-onboarding-r1: local_88c89de6-2882-460f-aa55-f624cc20a6fd (waits for the IpBaseDateCheck heads-up).

## Commit notes

- Before each commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"`. Never use `git stash`. The repo is public. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. Run the FULL unit suite (not only `~Ip`) before any merge; the filtered runs missed 3 failures on 2026-12-21.
