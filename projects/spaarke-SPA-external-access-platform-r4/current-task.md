# Current task: spa-r4 (state at 2026-12-30 21:45Z)

Session branch: `work/spa-r4-notes-1206` (notes only, no PR). Older narrative is in git history of this file.

## The portal shows a message without its filing reference (PR #4963, merged)
- Landed `2eb49265ba` (checked head `c9a1ad1e1b`, uac-r2 agreed) on 2026-12-30 08:23Z. Live on dev since 14:05:14Z (server build 114, `cd08965c20`). Leftover folder `C:\tmp\wt-msgtext` (no longer a worktree; Windows refused the delete): a person may delete it.
- Checked on dev 2026-12-30 (partner test user, read only): 54 messages on all 5 projects, 16 matters and 5 work assignments the user can open. No filing reference in the server's answers, none with the replacement sentence, none empty; an ordinary "Matter Ref:" line stayed.
- **Open:** not known whether any of the 54 holds a filing reference as stored, so the removal itself is proven by the tests only. A read-only Dataverse count (ids and dates of messages with a reference) was shown to the owner; run it only on their yes.
- Public wording at most: "the portal shows a message without its filing reference". uac-r2's reasons stay out of git, PR and issues.
- With the next change here (uac-r2): a line at the `MessageTemplate` setting or in the deployment guide that an own footer wording gets its own test case first (wrapped, HTML, quoted); a warning with the message id only when the replacement sentence is used.
- The page keeps its order: the server's text first, `sanitizeEmailHtml` last.

## The portal gives an archived email without its blind-copy line (PR #5008, merged, live on dev in build 116, checked)
- Landed `28bf259069` on 2026-12-30 17:49:53Z (checked head `2d5d7ded23`, uac-r2 agreed, all checks green). An email's versions are listed without a size. Worktree removed. Function `PortalEmailFile`, guard in `ExternalFileStoreRouteCensusTests.DocumentFiles.cs`.
- Checked on dev 2026-12-30 19:35Z (server `e81be54b7c`, partner test user, Project 6 = PRJT.10006.01): one marked test email, all recipients in the testuser1 mailbox; communication `f8b07721-8804-f211-b017-7ced8dda31f8`, document `01b17721-8804-f211-b017-7ced8dda31f8` (own test records, still there). The portal's file has From, To, Cc and body and no blind-copy line; the internal route still gives the stored file with it; the version is listed without a size. Not checked: opening the file in a mail program; the other three record types on dev (tests cover them).
- **Next action:** none for this item; result sent to uac-r2 and the Release coordinator.
- Known limits: `.msg` files; an email inside an email; a file of several messages (first one only); a flagged document whose file is not an email text answers 404 "Document content is not available."
- Git wording only neutral, no reasons.

## Open owner questions (asked 2026-12-30)
- Events list dates (settings record `2783b41c-d54c-43e2-82f4-52d2d18ca5fa`, definition `config/external-record-events.gridconfiguration.json`): the owner said yes to narrowing Event and Description, but measured on PRJ-000046 that changes nothing at 1280x720 and 1440x900 (all columns sit at heading-based minimums). Not written. Measured in the page only: configured widths Due 300 and Added 420 show both dates in full (105 and 147 px) at both sizes, no sideways scroll; wider screens not measured. Needs the owner's yes; then file + `EventsCalendar.sharedGrid.test.tsx` width assertion in a PR, apply script on dev, look at a wide screen too. Alternative: D-60 (#4214).
- Answered 2026-12-30: the read-only list ran; nine messages on dev are stored with a filing reference (created 2026-10-06 to 2026-12-03). Nothing changed.

## #4236 message threads: PR #4947 merged `c6fecc13f0`, issue closed
- Heading = subject of the thread's oldest message the reader sees, else "Conversation"; newest thread first and open. `sprk_name` stays on the server (uac-r2; a name for outside readers would be a separate design, to it first).
- Live on dev since 2026-12-30 05:47:16Z and checked (open/close, order, Refresh). Not checked: dark theme, sending, a workforce account.
- Not measured or checked further; nothing left here.
- Leftover folder `C:\tmp\wt-4817bell` (no longer a worktree; Windows refused the delete): a person may delete it.

## Notification bell: PR #4938 merged `cc4de21355`, live and checked on dev (reads five minutes apart)

## #4817 (portal makes too many Dataverse calls)
- PR #4879 merged and on dev (server build 110, now 111). PR #4919 merged `3f9acbfe92`; portal live on dev since 2026-12-30 00:43:31Z.
- Measured, licensed user, build 110: 1,172 -> 979 calls; `EXT_SCOPE_NOT_COMPOSED` 0; no `[WF-STANDING]` warnings. CIAM partner checked too. Both on the issue.
- Partner walk on the new portal: 2026-12-30 00:47:58Z to 00:48:58Z, 37 requests, none failed, `/me` asked once (three times in the walk of 2026-12-29 22:07:17Z to 22:12:05Z).
- Counted: 776 -> 587 calls; `/me` 75 -> 24. 129 of the difference is the notification timer (the first walk took longer), not this change.
- Portal change checked on dev and reported (#4817 comment, Release coordinator); invoice wizard fine up to the File step. Not checked: workforce account on the new portal.
- **Still open on #4817:** a workforce contact without a Spaarke licence is not measured. At the first such sign-in on dev, and at the latest before a customer gets this code: count the calls and check both log texts. Any hit goes to uac-r2 before a change. The issue stays open.
- uac-r2 rules: no further narrowing of record types without it; if the portal's `/me` answer ever decides which records or fields are asked for, it goes there first; new writers of `sprk_standinggrant` or its level go there first.

## Open owner questions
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

## Older open questions (status report section 6, listed 2026-12-06; re-check which are still open)
- A2 empty Project/Matter/WA rows on a request-only document's Information: hide / show the service request / leave as is.
- A3 #3149 checks 2 and 3: close as unit-tested or run later.
- A4 #1840: a read-only dev query for references to `sprk_communication_send`, then removal on the owner's go.
- A5 #1562 mailbox decision (provisioning-r1); it unblocks #1737.
- A6 word-add-in-r1 task 158 backfill: the owner's portal OK after their dry-run report.
- (Shared `/me` cache: decided by the owner and built, PR #4919.)

## Dependencies and rules carried over
- D-61 #4213: auto-fit measures the padded scroll container | — | Filed 2026-12-12 from the D-60 review. Predates D-60; not checked in a browser. Open. |
- `C:\tmp\wt-d60`: root dev tools are now installed (the pre-commit hook needs prettier and lint-staged), and `src/client/shared/Spaarke.Auth` is built. Without them, the shared-lib build and two jest suites fail with "Cannot find module '@spaarke/auth'".
- Node: prefix PATH with `C:\nvm\v22.18.0` until the shell restarts.
- uac-r2: dev BFF deploys and UAC gates (D-25's BFF id admission); #2800 to-do routes; D-39 #3153 shape (do not start the SPA side before it arrives); D-43 #3264; perf #3811.
- Peer messages are not owner approval.
- SPA deploys only from a tag (G-28): tell the owner what master carries, create the rollback tag first, then run `gh workflow run deploy-external-spa.yml --ref external-spa-dev-<sha> -f environment=dev`.
- No python. (Broken once on 2026-12-12 to edit a PR body in the scratchpad, because the rule was not yet known.)
- Must-fire and must-not-fire tests for every fix.
- Commit with `git commit -F`.
