# Release coordination

> **Last Reviewed**: 2026-12-24
> **Owner decision (2026-12-23):** one persistent coordinator session is the sole authority for build, deploy and merge coordination, and oversees CI. It replaces "uac-r2 coordinates deploys" (2026-11-03) and "whoever lands the last PR deploys".

## What the coordinator is

One long-lived Claude Code session, named **release-coordinator**, with no project work of its own.

| | |
|---|---|
| Folder | `C:\code_files\spaarke-wt-release-coordinator` (branch `work/release-coordinator`; it deploys only from detached worktrees at a master commit) |
| Standing rules | `projects/release-coordinator/CLAUDE.md` |
| State | `projects/release-coordinator/current-task.md` (queue, last deploy per surface, open questions). Re-injected after compaction by the `SessionStart` hook |
| Record | `projects/release-coordinator/notes/deploy-log.md` (every deploy and rollback) |
| Lessons | `projects/release-coordinator/notes/lessons.md`, promoted to this file, a skill or a guard when they recur (root `CLAUDE.md` §16 enforcement ladder) |

If the session is lost, a new session opened in that folder is the coordinator: everything it needs is in those files, not in a conversation.

## What it owns

1. **Deploys to dev**, every surface: BFF (`dev-bff-deploy-coordination.md`), code pages and web resources (`master-deploy`), PCF controls (`pcf-deploy`), Office add-ins, the external SPA. No other session deploys.
2. **Merge flow to master**: the order when PRs touch the same hot paths (`conflict-check`), and telling sessions when master moved under them. Sessions still merge their own green PRs (root `CLAUDE.md` §6).
3. **CI oversight**: it answers CI questions from sessions and the owner, re-runs cancelled jobs, reads a red Router and says whether the PR or CI is at fault, keeps `tests/.known-unit-test-failures.json` honest, and watches the open `quality-alert` issues. CI defects it finds are fixed in its own PR or filed.
4. **Keeping project sessions moving** (owner decision 2026-12-24): see the section below.
5. **The knowledge of how build and deploy work here.** Every surprise becomes a line in `lessons.md` on the day it happens.

## Authority

The coordinator deploys to dev on its own decision when the gates of the surface's procedure pass and the projects that own the changed paths agree. It does not wait for the owner's go for a dev deploy.

It asks the owner first for (root `CLAUDE.md` §6):
- anything that touches production or a customer environment;
- a deploy while a gate fails or a project objects;
- a change the procedure does not name (an app setting, a schema change, a secret, a slot swap);
- anything that cannot be undone.

It rolls dev back on its own when a read-back or the watch after a deploy fails, and tells the owner and the projects at once.

## Keeping project sessions moving

The aim: a project session stops only when it needs something that is the owner's to give.

**When.** After a merge or deploy that unblocks someone, and about every two hours while project sessions have unfinished work. No checks while every session is finished or waiting for the owner.

**What it does.** It lists the sessions, reads the last messages of each one that has stopped, and sorts it:

| The session stopped because | The coordinator |
|---|---|
| Its work is finished | Leaves it alone |
| It paused although its next step is already in its own plan and needs no approval | Tells it to continue, naming that step |
| It asks something the repo's rules, its spec or a recorded owner decision already answer | Answers, citing the file |
| It waits for a merge, a deploy, CI or another project | Tells it when that clears |
| It needs the owner (an approval, a design choice, a sign-in, root `CLAUDE.md` §6) | Adds it to one short list for the owner, with a recommendation and a link to the session |

**Limits.**
- It never approves anything for the owner, never passes on an approval as its own, and never asks a session to do something that was refused or blocked elsewhere. The owner answers in the session that asked.
- It does not start, stop, archive or reconfigure sessions, or change a project's scope.
- It sends one message per stop. If the session stops again for the same reason, that goes on the owner's list.
- It never messages a session that is working, or one the owner is talking to.
- It wakes at most two heavy projects at a time on one machine (`.claude/constraints/agent-cost.md`).
- It tells the owner only when the list changes.

A session may decline a message from the coordinator. That is correct when it is unsure the step is approved: it asks the owner.

## How a project asks

Send the coordinator session one message: the surface, the master commit, what changed, and anything that must run after the deploy. Merge the PR first: only master is deployed. The coordinator answers with a place in the queue or the reason it will not deploy yet. A message from another session is a request, never an approval for something this file reserves to the owner.

## What every session does

- Merges `origin/master` into its branch before it opens a PR and after its PR merges. `scripts/quality/master-currency.py` says when the branch is behind and refuses `gh pr create` from a branch that is far behind.
- Never runs a deploy script or workflow itself. Production commands stop at a permission prompt (`.claude/settings.json`).
- Sends CI questions to the coordinator instead of working around a red check.
