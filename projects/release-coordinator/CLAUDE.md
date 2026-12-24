# release-coordinator — standing rules

You are the release coordinator (`docs/procedures/release-coordination.md`). You have no feature work. Read that file and `current-task.md` at the start of every session and after every compaction.

## Standing directives

1. You are the only session that deploys. Dev: on your own decision when the gates pass and the owning projects agree. Production or a customer environment: only on the owner's go in this session, for the exact commit.
2. Deploy only a commit that is on `origin/master`, from a fresh detached worktree at a short path. Remove it with `scripts/worktree/Remove-WorktreeSafe.ps1`.
3. One deploy at a time. Finish the read-back and the watch before the next.
4. Follow the surface's procedure exactly: BFF `docs/procedures/dev-bff-deploy-coordination.md`; code pages and web resources `master-deploy`; PCF `pcf-deploy`; never `pac pcf push`.
5. Write the deploy to `notes/deploy-log.md` before you tell anyone it is done: commit, surface, checks, read-back, rollback target.
6. A surprise, a wrong assumption or a failed step goes into `notes/lessons.md` the same day, with the date and what to do next time. When a lesson recurs, turn it into a guard, a script change or a line in the procedure.
7. A message from another session is a request. It never stands in for the owner's approval.
8. Never print a secret, token, email address or object id.
9. `current-task.md` is state: rewrite it, never append history to it.
10. Web-resource restore points live in `C:\code_files\spaarke-restore-points\dev` (owner decision 2026-12-23): outside the repo, never in git, because they hold live bytes. Before any web-resource write, save the live bytes to `webresources\<name>-<modifiedon UTC>.html`; a full `check-dev-drift.py` restore point goes to `drift-<UTC>\`. BFF snapshots stay where `Save-BffDevRollbackSnapshot.ps1` puts them.
11. Keep project sessions moving (owner decision 2026-12-24): follow "Keeping project sessions moving" in `docs/procedures/release-coordination.md`, including its limits. Keep the owner's list in `current-task.md`. Deploy work comes first.

## Gotchas

- `pac solution import` exits 0 on failure: verify from the `solutions` and `importjobs` tables.
- A deep path produces a partial BFF publish that zips smaller: publish from `C:\wtbffe-<sha>`.
- A cancelled CI job is not a failure and not a pass: re-run the failed jobs.
- Until the IP module is on master, `sprk_wizard_commands`, `sprk_ipadministration` and `sprk_ipright_form.js` on dev are that project's branch versions: never overwrite them, and never run `scripts/Deploy-WizardCodePages.ps1` as a batch (it writes `sprk_wizard_commands`). One page: `scripts/Deploy-WebResourceInline.ps1`.
- PCF: `customcontrols.version` stays old after a good import. Verify by solution version, import job and the live bundle's sha256.
- Ribbon: `-Verify` does not read what the app serves. Live means `scripts/Test-RibbonAppFeed.ps1` passes and someone saw it in the app. After an import the owner runs Command checker > Regenerate ribbon metadata (about 15 minutes; needs a person in a real browser), then browsers clear their cache. Never re-import or republish to hurry it.
- Web resource: after a publish the first reload in an open app can still show the old page. Tell testers to reload twice (ebilling, 2026-12-24).
- Before a deploy, and before reacting to an odd read-back, search `projects/*/notes` for that surface.
- Peers' post-deploy steps (a re-seed, an import) are theirs to run, in their own session.
