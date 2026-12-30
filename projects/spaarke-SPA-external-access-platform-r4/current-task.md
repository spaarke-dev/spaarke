# Current task: spa-r4 (state at 2026-12-30 00:50Z)

Session branch: `work/spa-r4-notes-1206` (notes only, no PR). Older narrative is in git history of this file.

## Active: #4817 (portal makes too many Dataverse calls)
- PR #4879 merged and on dev (server build 110, now 111). PR #4919 merged `3f9acbfe92`; portal live on dev since 2026-12-30 00:43:31Z.
- Measured, licensed user, build 110: 1,172 -> 979 calls; `EXT_SCOPE_NOT_COMPOSED` 0; no `[WF-STANDING]` warnings. CIAM partner checked too. Both on the issue.
- Partner walk on the new portal: 2026-12-30 00:47:58Z to 00:48:58Z, 37 requests, none failed, `/me` asked once (three times in the walk of 2026-12-29 22:07:17Z to 22:12:05Z).
- **Next action:** count that walk with `C:\tmp\measure-4817.ps1 -FromUtc -ToUtc` (read-only, owner approved for #4817); look at the invoice submission wizard up to but NOT including the submit (focus moves to the new step after Next/Back, #4851); post the result on #4817; send both call counts to the Release coordinator.
- **Still open on #4817:** a workforce contact without a Spaarke licence is not measured. At the first such sign-in on dev, and at the latest before a customer gets this code: count the calls and check both log texts. Any hit goes to uac-r2 before a change. The issue stays open.
- uac-r2 rules: no further narrowing of record types without it; if the portal's `/me` answer ever decides which records or fields are asked for, it goes there first; new writers of `sprk_standinggrant` or its level go there first.

## Open owner questions
1. #4236 message threads: "Match the panel" (names, open/close, newest first; needs a server change and uac-r2) or "Today's is enough" (then close #4236). Checked on dev: grouping works, also in both directions (PRJ-000046). Why no threads were seen on 2026-12-13 is not known.
2. Events dates cut off in the portal: narrow the Event and Description columns (recommended, configuration only) or leave as is.
3. D-60 (#4185, PR #4214, head `205af8af27`): OK for the shared-grid change once refreshed from master and checked at 1280x720 and 1440x900. Worktree `C:\tmp\wt-d60`.

## Done since the last version
- D-25 (#2960): PR #4210 merged, three grid settings records on dev, signed-in checks passed. Its worktree `C:\code_files\spaarke\.claude\worktrees\agent-a54cc83e35a7bd828` can go (safe script).

## Standing directives
- Only the Release coordinator deploys to dev; production and customer environments need the owner's go.
- Merge own finished PRs when all checks are green; pin to the checked head; tell the owner afterwards. Access, roles or BFF authorization: uac-r2 agrees on the exact head first.
- Dataverse changes on dev need the owner's yes. Live reads: show the owner the command first.
- Never submit, post or change portal data in a check without the owner's yes.

## Gotchas
- PR CI does NOT run the external SPA's vitest suite (nightly only): run it locally with `--maxWorkers=4` before merging (~9 min; more workers cause load failures on this PC).
- Files in `src/client/external-spa` are CRLF in the working copy: multi-line regex edits miss silently.
- `npm install` there changes `package-lock.json`: restore it.
