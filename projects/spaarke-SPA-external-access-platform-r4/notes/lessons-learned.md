# Lessons learned — External Access R4

> Written at task 090 (2026-12-02). One lesson per entry. Each records what happened, why it mattered and what to do next
> time. Entries marked **Promote?** are offered for `.claude/FAILURE-MODES.md` or a constraint (owner approval,
> main session only).

### L-1 — A deploy and owner E2E per phase caught design gaps while they were still cheap (confirmed approach)
The first E2E (task 018) produced a full rework round (tasks 008–013: section-level create actions, no To Do, Submit
invoice as a modal over the record). Retest rounds 2 and 3 produced "Events only", collapsible sections and the event
forms (014–016). None of this was visible in the spec. Staged delivery with an owner E2E after each phase turned these
into small tasks instead of a late redesign. Keep it for UI-heavy projects.

### L-2 — Owner E2E decisions override the spec, so record them where tasks are read
"Events only (no To Do)", "access labels match Manage Access" and the Esc rule for child dialogs all changed FRs after the
spec was approved. Writing each one into the project `CLAUDE.md` §3 with its date kept later POMLs and reviews consistent.
The spec and older POMLs were then read through §3 (gotcha: "a POML can contradict the spec").

### L-3 — "Hide, don't disable" needs the server to say what each caller may create
FR-06/FR-07 ("no action the UI offers may answer 403") only worked once every list returned `canCreate` for every root
(task 002). Before that, `/me` held levels for projects only, and the SPA had to guess for matters and work assignments.
For any act-where-you-read UI, design the per-list right into the read contract first.

### L-4 — Requesting a column that is not on the external allow-list fails the whole read
A non-allow-listed column answers 400 `DV_FETCHXML_COLUMN_NOT_PERMITTED` for the entire list; it does not come back blank.
Columns that depend on another project's deploy (ebilling's `sprk_reviewdetail`) had to stay out of every read until
that deploy was live.

### L-5 — A shared BFF surface works when one project owns deploys and the gate (confirmed approach)
uac-r2 ran every dev BFF deploy and a timed gate. R4 sent BEFORE/LIVE notes and dev-check windows (time and role, no
names). The surface was shared by three projects and had no deploy collisions. Keep one deploy owner per shared surface.

### L-6 — The SPA deploy workflow builds the dispatching ref, so dispatch from a tag and check the run's head SHA
On 2026-11-19 a later master SHA went out instead of the agreed one and was reported only afterwards. From then on,
every deploy was dispatched from tag `external-spa-dev-<sha>`, the run's `headSha` was checked, and the owner was told
beforehand what else master carried. **Promoted 2026-12-03** (owner): `.claude/FAILURE-MODES.md` G-28, enforced by
`scripts/quality/Assert-SpaDeployRef.ps1` in `deploy-external-spa.yml`.

### L-7 — Check the latest deploy run before naming a rollback target
On 2026-12-02 another session had redeployed the dev SPA (`e767345bdc`) after our last deploy. The rollback target
recorded in our notes (`690006cb04`) was stale. Read `gh run list --workflow deploy-external-spa.yml` before naming one.

### L-8 — `gh pr view --json files` returns at most 100 files per PR
The wrap-up review scope first missed 23 files from the large first PR (#2681). Use
`gh api --paginate repos/<owner>/<repo>/pulls/<n>/files` for any file inventory. **Promoted 2026-12-03** (owner):
`.claude/FAILURE-MODES.md` G-29, enforced by the PreToolUse hook `scripts/quality/guard-gh-pr-files.py`.

### L-9 — Changing a button's visible style can change its accessible name and break many tests
Switching the record command bar to the labelled variant (icon + text) made each button's name its visible text, and
the longer wording became the description. 25+ tests across 10 files queried the old names. Tests that find record
actions by a stable test id (`record-action-{id}`) or within the bar by role would have needed no change.

### L-10 — Full SPA test runs on a loaded machine produce timeouts that look like failures
Several sign-in and Teams test files time out at 60 s under load and pass alone (D-29 #2964). A large-file rerun in
isolation was the reliable check. Do not read a full-run timeout as a regression without that rerun.

### L-11 — Short branches from master beat a long-lived project branch once the project spans weeks
The project branch fell 1,400 commits behind master. From task 045 on, each fix went out on its own branch cut from
`origin/master`, with the project notes kept by `git checkout --ours` after checking. That made merges routine and kept
PRs small.

### L-12 — A shared component offered from one consumer needs a named second consumer to stay justified (confirmed)
`RecordCommandBar` was added to the shared lib under ADR-012 Path C ("core UX pattern") with one consumer. By wrap-up,
Invoice Review used it too, so the Path C condition was met. Naming the candidate second consumer at task 001 made this
checkable at close.
