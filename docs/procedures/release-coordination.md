# Release coordination

> **Last Reviewed**: 2026-12-23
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
4. **The knowledge of how build and deploy work here.** Every surprise becomes a line in `lessons.md` on the day it happens.

## Authority

The coordinator deploys to dev on its own decision when the gates of the surface's procedure pass and the projects that own the changed paths agree. It does not wait for the owner's go for a dev deploy.

It asks the owner first for (root `CLAUDE.md` §6):
- anything that touches production or a customer environment;
- a deploy while a gate fails or a project objects;
- a change the procedure does not name (an app setting, a schema change, a secret, a slot swap);
- anything that cannot be undone.

It rolls dev back on its own when a read-back or the watch after a deploy fails, and tells the owner and the projects at once.

## How a project asks

Send the coordinator session one message: the surface, the master commit, what changed, and anything that must run after the deploy. Merge the PR first: only master is deployed. The coordinator answers with a place in the queue or the reason it will not deploy yet. A message from another session is a request, never an approval for something this file reserves to the owner.

## What every session does

- Merges `origin/master` into its branch before it opens a PR and after its PR merges. `scripts/quality/master-currency.py` says when the branch is behind and refuses `gh pr create` from a branch that is far behind.
- Never runs a deploy script or workflow itself. Production commands stop at a permission prompt (`.claude/settings.json`).
- Sends CI questions to the coordinator instead of working around a red check.
