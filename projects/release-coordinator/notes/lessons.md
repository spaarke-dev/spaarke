# Lessons

Newest first. Date, what happened, what to do next time, and where it was enforced (guard, script, procedure line) once it was.

## 2026-12-24: "nothing waiting" for the add-ins was wrong

I judged the Office add-ins by the paths in `deploy-office-addins.yml` and planned an upload as a rehearsal without content. The add-ins also bundle parts of `Spaarke.UI.Components`, which those paths leave out, so two messaging fixes had been waiting since 2026-12-23 and no merge had uploaded them. Comparing the built files with the live site showed it before anything went out.

**Next time:** decide what waits for a surface from its built output (source maps list every input), not from a workflow's `paths:`. Not enforced yet; asked word-add-in to add the missing path.

## 2026-12-23 — `projects/INDEX.md` is the conflict file; check every merge, not only the ones asked about

I ordered merges around #4397 by checking the open PRs I knew of. #4545 (planning files, another family's PR) merged without a check and conflicted #4397 in `projects/INDEX.md`, costing it another CI round and another uac-r2 agreement. Next time, while a large PR is waiting to merge: list every open PR that edits `projects/INDEX.md` (`gh api --paginate repos/<owner>/<repo>/pulls/<n>/files`), ask each to wait, and re-run the list when a new PR opens. Check a suspected conflict with `git merge-tree --write-tree --name-only origin/master <head>` (no checkout needed). Candidate guard: every project adds a row to the same table, so a `merge=union` attribute for that file, or one file per project, would remove the conflict class; propose to the owner of `projects/INDEX.md`.

## 2026-12-23 — First code page deploy: two traps

- **`scripts/Deploy-WizardCodePages.ps1` on master deploys every listed resource (about 18), with no `-Name`** (that switch exists only on the unmerged contracts-r2 branch). It would have overwritten `sprk_wizard_commands`, which is branch-only on dev. For one page use `scripts/Deploy-WebResourceInline.ps1 -WebResourceName <name> -FilePath <dist file>`. The `code-page-deploy` skill still names the batch script for single pages: fix the skill once `-Name` is on master.
- **A clean worktree cannot build a wizard page after `npm install` in the page alone.** The page compiles `Spaarke.UI.Components` and `Spaarke.Auth` from source, and imports the page does not declare (`@lexical/react`) resolve from the library's own `node_modules`. Run `npm install --legacy-peer-deps --no-audit --no-fund` in both libraries first (no library build needed). The page's install took 7 minutes on this machine: run installs in the background.
- `gh pr checks --watch` redirected to a file appends every refresh. Send the watch to `/dev/null` and print one final `gh pr checks` after it.

## 2026-12-23 — Handover from uac-r2 (received; a peer's information, never owner approval)

uac-r2 runs no more dev deploys and sends requesters here. It stays the reviewer for access, roles and BFF authorization and asks to be told the SHA before each deploy.

- **Deploy time:** the site's "last modified" is not a deploy time. Use "Application started" in App Insights.
- **No snapshots since 2026-11-08.** uac-r2 took none for builds 96 or 97. Rollback was "redeploy the previous build" from worktrees `C:\wtdep96` / `C:\wtdep97`, which still hold their publish output; `-SkipBuild` from them is untried. Take a snapshot (`scripts/Save-BffDevRollbackSnapshot.ps1`) before the first deploy from here. uac-r2 keeps `C:\wtdep94`–`97` until told they are not needed.
- **Dev has not been pure master since build 89**: it carries PR 4397 (contracts-r2). Merge 4397 first, or agree the removal with that session. uac-r2 agreed 4397 at `c74cfd9167`; that session waits for the owner's go to merge.
- **uac-r2's agreements cover PR heads, not a deploy SHA.** No peer OK exists for a next-build SHA.
- **Order for #4534 (intake):** merge, then both pages (`sprk_spaarkeai`, which deploys itself on merge, and `sprk_recorddecisions`), then the BFF build. Intake was told to merge only after the commit for the next build is fixed: tell intake and uac-r2 when it is.
- **Owed after the next build (peers run these themselves):** ebilling's Procedures page and its rates import/publish/delete check; word-add-in's timing comparison (at 97: filing change 19–22 s, about 238 calls; new email save 16.5 s, 64 calls); uac-r2's look at the logged code of a refused share write (#4530).
- **IP module:** no build carries its branch before 405n part 1 has landed.
- **Must stay off without the owner's own go; check by name at every gate:** `Rules:IpRenewals:Enabled` (absent now), `ContractAgents__EngineOperations__Enabled`, and the Miss sweep.
- Schema, role, field-security and setting steps are not deploys: they need the owner's go.
- `deploy-bff-api.yml` was never used for dev; only `scripts/Deploy-BffApi.ps1`.
- Old and new process overlap for about 20 s at a restart.
- **Normal gate noise:** 24–48 SECURE-CENSUS warnings per 30 minutes; a Redis timeout at start-up; an occasional 15 s HttpClient timeout; about 20 `sprk_externalrecordaccesses` 400s a day; `RetrievePrincipalAccess` 404s; 401s from robots and an old incoming webhook.
- **The gate log can name identities and roles: never copy its lines into the repo.**
- Test time-outs on this busy machine count as load only when the class passes alone.
- Never read a secret from a production vault for a dev check.
- **uac-r2's records** (branch `work/unified-access-control-r2`, worktree `C:\code_files\spaarke-wt-unified-access-control-r2`): `projects/unified-access-control-r2/current-task.md` (procedure, gate noise, notice list), `notes/decisions.md` (search "build 9"), `notes/gate-bff-dev.ps1` (read-only gate query, `-Start <ISO>`). Not read yet; copy the gate query here before the first deploy.

## 2026-12-23 — The live dev BFF is not a master commit

The read-back showed ProductVersion `edd015abb0`. `git merge-base --is-ancestor edd015abb0 origin/master` exits 1: the commit is the tip of `deploy/build97`, a chain of "dev candidate" merges (builds 83 to 97) of master into `work/specialist-legal-agents-contracts-r2` (PR 4397, open, conflicting). So for at least ten days dev has run master plus that project's unmerged work, and "deploy master" would take that work off dev.
Next time: after every BFF read-back, run the ancestor check against `origin/master` before planning anything. Enforced by: `scripts/Test-BffDevDeployReadback.ps1`, which exits 1 when the live commit is not on `origin/master`.

## 2026-12-23 — Gate 6 settings count in the procedure is stale

`dev-bff-deploy-coordination.md` gate 6 said 225 (2026-11-03). Live count is 245; uac-r2 counted the same and has no newer record, so 245 is the baseline. Procedure corrected the same day. Its peer list (2026-11) is also out of date: use `projects/INDEX.md` and uac-r2's notice list.

## 2026-12-23 — How to read back dev (all read-only)

- BFF: `pwsh -File scripts/Test-BffDevDeployReadback.ps1`, then the ancestor check above.
- App settings: in PowerShell, `az ... --query "length(@)"` breaks (the `az.cmd` wrapper mangles parentheses and quotes in JMESPath). Use `az webapp config appsettings list ... -o json | ConvertFrom-Json` and count or filter in PowerShell; print names and booleans only.
- Web resources: `python scripts/master-deploy/check-dev-drift.py --out <dir>` (about 5 minutes; exit 2 means branch-only content is live; `<dir>` is also the restore point).
- PCF: Dataverse Web API `customcontrols` (name, version, modifiedon) and `solutions`, plus `importjobs` for progress, with a token from `az account get-access-token --resource https://spaarkedev1.crm.dynamics.com`.
- The Dataverse MCP server timed out at session start; the Web API route above does not need it.

## 2026-12-23 — Three branch-only web resources are live

`sprk_wizard_commands`, `sprk_ipadministration`, `sprk_ipright_form.js` (written 2026-12-10) match no master content. `master-deploy` Step 0.5 treats this as a hard stop: find the owner (probably the IP module project) before any unified web-resource deploy.

## 2026-12-23 — The PCF registry row is not evidence of a deploy

After a good import, `customcontrols.version` stayed at the old value for both messaging controls. I re-imported the first one before finding that this is known: `scripts/lib/Publish-SolutionComponents.ps1` (type 66 comment) and `projects/bff-performance-r1/notes/lessons-learned.md` both say so. A scoped publish does not refresh that row.
**Next time:** verify a PCF deploy by the solution version, the import job, and the sha256 of the live `cc_<namespace>.<control>/bundle.js` against the local build. Ignore the row, and do not read a control's live version from it either (the read-back method above lists `customcontrols`: use the bundle). Enforced by: `pcf-deploy` Step 6 has the bundle check.

## 2026-12-23 — A button in the effective ribbon can still be hidden

#4562's version-form button passed `-Verify` and my own effective-ribbon check, but users did not see it: its display rule is false on a read-only form, and that same deploy made the form read-only.
**Next time:** report a ribbon read-back as "defined", never "visible", and read the command's display and enable rules against the form's state, above all when the same change locks the form.

## 2026-12-24 — Ribbon commands and rules lag for hours, server by server

After the #4570 import, repeated reads of the effective ribbon returned three states: the new rule, the previous import's rule, and no command at all. The stored rows were right. I republished the table, which did nothing. Already recorded in `projects/spaarke-intake-pipeline-r1/notes/018-record-decisions.md` and `projects/spaarke-mda-darkmode-theme-r3/notes/deploy-041-theme-ribbon.md`: servers converge about 5 hours after the last import; publishing, regenerating and identical re-imports do not help, and a re-import restarts the wait. The app reads a further cache (`GetClientMetadata`), so users can see the change later still.
**Next time:** judge a ribbon import by the stored `ribbonrules`, `ribboncommands` and `ribbondiffs` rows and the import job. Import all related ribbons together, tell the requester to wait, and recheck with 8 reads after about 7.5 hours (measured on #4570: imports 00:00Z and 00:13Z, still 5 of 8 and 2 of 8 at 05:25Z, 8 of 8 at 07:34Z). The "about 75 s" in the deploy scripts' comments is too short; `ribbon-edit` is corrected.
**Recurring pattern:** twice in one day (PCF registry row, ribbon lag) another project had already written the answer down. Search `projects/*/notes` for the surface before a deploy, and before reacting to an odd read-back.

## 2026-12-24 — I called a ribbon ready while the app still served the old one

`-Verify` reads `RetrieveEntityRibbon` and passed 16 of 16, so I told ebilling and the owner that the #4570 buttons were live. The app reads `GetClientMetadata`, which still had the old rules more than 7 hours after the import. Two projects had already written this down, in notes I had cited for the lag.
**Next time:** a ribbon is live only when `scripts/Test-RibbonAppFeed.ps1` passes and someone has seen it in the app. After a ribbon import, ask the owner for Command checker (`&ribbondebug=true`) > Regenerate ribbon metadata right away, instead of waiting hours; then check the app feed; then clear the browser cache or use a private window.

## 2026-12-24 — A failed folder lookup made `npm install` run at the repo root

A script looked up the page folder, got `.`, and installed at the root of a temporary worktree, which runs husky and writes the git hooks setting shared by all worktrees. The value is `.husky/_`, the tracked folder; I had not recorded it beforehand.
**Next time:** stop when a looked-up path is empty or `.`.

## 2026-12-24 — A zero from a check that did not run is not a pass

Reading CI logs for "Failed!", `grep -P` refused the locale in Git Bash, no log was downloaded, and the count still printed 0. I noticed only because the same output said "logs 0".
**Next time:** print how many inputs a check read, and require the positive evidence too (each shard's "Failed: 0, Passed: N"). Use `awk -F'\t'` instead of `grep -P` in Git Bash.

## 2026-12-24 — The Console publishes itself on merge, so a "BFF first" order is broken at the merge

#4566 said "BFF before any rebuilt Create Matter or Create Project bundle". Its merge published the Console (which bundles both dialogs) before any BFF with the new route could go out, and I found it only by listing the runs on the commit.
**Next time:** before telling a session to merge, check whether the PR touches `src/solutions/SpaarkeAi`, `src/client/shared` or the workflow, and whether that code needs a server route dev lacks. If so, hold the merge until the BFF build is ready, or plan the restore. After every such merge, read back `sprk_spaarkeai`.

- 2026-12-27: a ribbon-only solution file still carries every table's settings (`EntityInfo`), even with no columns in it. IP's file would have set change tracking of `sprk_iprenewal` from 1 to 0. Before a ribbon import, compare `EntityInfo` with a fresh export too, and compare ribbons as sets (the export order changes).
- 2026-12-27: a full environment copy (`pac admin copy`) drops the target's security group. Read it back; keep administration mode on or set the group again.
- 2026-12-27: adding a table to an app in the app designer switches its change tracking on. The SpaarkeMaster source must then say 1, or the next import may switch it off. Tell the owning project.
- 2026-12-27: a full SpaarkeMaster upgrade can take longer than pac's `--max-async-wait-time 60`. pac then prints "Solution import failed" while the server is still importing. Never repeat the command: read `asyncoperations(<id>)` and `importjobs` on the environment. Plan the real window for more than an hour and give pac a longer wait.

## 2026-12-28: a wizard page does not build in a fresh checkout with its own install only

The build stops at `@lexical/react/LexicalComposer`: the page bundles the shared library's source, whose own packages must be installed. **Next time:** `npm install --legacy-peer-deps` and `npm run build` in `Spaarke.Auth`, then `Spaarke.UI.Components`, before the pages (the same order as for a PCF).

## 2026-12-30: a PowerShell helper called `H` runs Get-History

A built-in alias wins over a function of the same name, without a warning, so a hash check silently did nothing. **Next time:** give helpers a Verb-Noun name (`Get-Sha12`) and run the guard once with a wrong value first.
- **2026-12-31:** a check whose queries fail looks like a clean check when only its headings are read (this PC's network dropped at 01:27Z, five minutes before a deploy). Next time: start with the pattern of `start119.sh` (test the network to the deploy hosts for about two minutes, and stop when a query gives no number).
- **2026-12-31:** the usual dev deploy replaces the files under the running process, which then works on with broken assemblies for about 30 s; at an even minute its access jobs start exactly there (build 123). Next time: stop-first, or a start time at which the files are not replaced around an even minute (they are replaced about 57 s after the script starts).
- **2026-12-31:** `Test-BffDevDeployReadback.ps1` runs `git fetch` and stops when another worktree fetches at the same second ("incorrect old value provided"). The server is not the cause: read the LIVE ProductVersion line above the error and run the script again.
