---
description: Merge completed branch work into master with safety checks and build verification
tags: [git, merge, master, branches, reconciliation, operations]
techStack: [all]
appliesTo: ["merge to master", "ship to master", "promote to master", "open merge PR", "auto-merge to master", "check unmerged branches", "reconcile branches", "sync master"]
alwaysApply: false
exemplar: none-too-volatile
last-reviewed: 2026-10-10
---

# merge-to-master

> **Category**: Operations
> **Last Reviewed**: 2026-10-10
> **Reviewed By**: ai-procedure-quality-r1 (Phase 2b Wave 2b-A); auto-merge path added 2026-06-02 (R4 PR #331 ship); worktree-safe Step 2 + no `reset --hard` on the main checkout 2026-10-10
> **Exemplar rationale**: Every merge is a snapshot of branch state — no canonical reference holds.

---

## Purpose

Ensure completed project branch work is merged back into master so new projects always start from the latest codebase. This skill prevents the accumulation of "stranded" commits on feature branches that were pushed to origin but never merged to master.

**Problem this solves**: Feature branches are pushed to `origin` via `push-to-github`, but pushing to origin and merging to master are two different things. Without this skill, completed work stays on branches and new projects created from master start with stale code.

**Three operating modes:**

| Mode | When to Use | What It Does |
|------|-------------|--------------|
| **Audit** | Before starting new projects, periodic checks | Non-destructive scan of all branches — reports what's stranded |
| **Single Merge** | After completing a project or milestone | Merges one specific branch into master. **If master is a protected branch (default for this repo)**, creates a PR and enables GitHub auto-merge — GitHub merges the PR automatically once required CI checks pass. **If master is unprotected**, falls back to direct local merge + push. |
| **Full Reconciliation** | When multiple branches have accumulated | Merges all unmerged branches in safe order. Always uses PR + auto-merge when master is protected — one PR per branch. |

> **Protected-branch default (added 2026-06-02)**: As of R4 PR #331, `spaarke-dev/spaarke` master enforces branch protection (PR required + 4 CI checks: `Build & Test (Debug)`, `Build & Test (Release)`, `Code Quality`, `actionlint`). Direct push is rejected. The Single Merge mode auto-detects this and uses the **PR + auto-merge** path. The legacy direct-merge path remains as a fallback for unprotected branches.

---

## When to Use

### Explicit Triggers (User-Invoked)

| User Says | Mode |
|-----------|------|
| "merge to master" | Single Merge (current branch) |
| "merge {branch} to master" | Single Merge (specific branch) |
| "check for unmerged branches", "audit branches" | Audit |
| "reconcile branches", "reconcile all branches" | Full Reconciliation |
| "sync master", "update master from branches" | Full Reconciliation |
| `/merge-to-master` | Audit (default) → user chooses action |

### Auto-Trigger Points (Called by Other Skills)

| Calling Skill | When | Mode |
|---------------|------|------|
| `task-execute` | After completing the **final task** in a project | Single Merge, without a prompt (root §6) |
| `project-pipeline` | Before Step 1 (validate spec.md) | Audit only — warn if master is stale |
| `project-continue` | During Step 2 (sync with master) | Audit only — warn if branches have unmerged work |
| `push-to-github` | After successful push | Reminder: "Branch pushed. Run `/merge-to-master` when ready to merge to master." |

---

## Prerequisites

- Git repository with `origin` remote configured
- `origin/master` reachable after `git fetch origin` (no local `master` checkout is needed — a project worktree cannot have one)
- User has push access to origin/master

---

## Workflow

### Step 0: Fetch and Discover

**Always runs first in all modes.**

```
FETCH:
  git fetch origin

DISCOVER all work branches:
  git branch -r | grep "origin/work/"

FOR EACH branch:
  unmerged_count = git rev-list --count origin/work/{branch} --not origin/master

  IF unmerged_count > 0:
    divergence_point = git merge-base origin/master origin/work/{branch}
    divergence_date = git log -1 --format=%ci {divergence_point}
    last_commit_date = git log -1 --format=%ci origin/work/{branch}

    ADD to report: {branch, unmerged_count, divergence_date, last_commit_date}
```

**Output:**
```
🔍 Branch Audit Report
━━━━━━━━━━━━━━━━━━━━━

| Branch | Unmerged | Diverged | Last Commit |
|--------|----------|----------|-------------|
| ai-rag-pipeline | 17 | Jan 19 | Jan 25 |
| financial-module-r1 | 19 | Feb 1 | Feb 13 |
| ... | ... | ... | ... |

Total: {N} unmerged commits across {M} branches

Already merged (0 unmerged): {list of clean branches}
```

---

### Step 1: Determine Action (Audit Mode Stops Here)

**If Audit mode**: Report findings and stop. Suggest next steps:
```
📋 Recommended Actions:
  - "merge {branch} to master" — merge a single branch
  - "reconcile all branches" — merge all {N} branches
  - No action needed — master is current ✅ (if no unmerged branches)
```

**If Single Merge mode**: Proceed to Step 2 with the specified branch.

**If Full Reconciliation mode**: Proceed to Step 2 with all unmerged branches, sorted by divergence date (oldest first).

---

### Step 2: Pre-Merge Safety Checks

```
FOR EACH branch to merge:

CHECK 1 - Working tree clean:
  git status --porcelain
  IF dirty: STOP — "Commit or stash changes before merging"

CHECK 2 - Know the current master (read-only — never `git checkout master` here):
  git fetch origin
  → Every comparison below uses `origin/master`. Run all of Step 2 in the PROJECT WORKTREE.

  ⚠️ Corrected 2026-10-10. This check used to read `git checkout master` + `git pull origin master`.
  In a worktree that fails with "'master' is already checked out at 'C:/code_files/spaarke'"
  (git allows a branch in one worktree only), which blocked every project's merge. Nothing in this
  skill needs a local `master`: Path A merges on GitHub, and Step 2.5 merges `origin/master` INTO
  the branch.

CHECK 3 - Divergence analysis:
  master_ahead = git rev-list --count origin/work/{branch}..origin/master
  branch_ahead = git rev-list --count origin/master..origin/work/{branch}

  REPORT: "Master is {master_ahead} commits ahead, branch has {branch_ahead} to merge"

CHECK 4 - Conflict preview (read-only; touches no working tree, no checkout needed):
  git merge-tree --write-tree --name-only origin/master {branch_ref}
    # {branch_ref} = HEAD when merging the current branch (the normal case; Step 2.5a requires it)
    #              = work/{branch} when previewing a branch this worktree is not on
    #                ("merge {branch} to master", Full Reconciliation) — branch refs are shared
  → exit 0 = clean (the output is the single tree id); exit 1 = conflicts — the lines after the
    first (the tree id) up to the first blank line are the conflicted files, one per line.
    Sanity: line 1 must be a 40-hex tree id — an unknown ref ALSO exits 1, with
    "merge-tree: {ref} - not something we can merge" as its only line. Needs git ≥ 2.38.
  (Previously a trial `git merge --no-commit` on a checked-out master, then `--abort` —
  impossible from a worktree; see CHECK 2.)

  IF conflicts:
    REPORT: "{N} files will have conflicts: {list}"
    Merge master into the branch, resolve there, re-run the build and affected tests, continue. Ask (root §6) only when a conflict forces a choice between two projects' behaviour.
  ELSE:
    REPORT: "Clean merge — no conflicts expected ✅"
```

---

### Step 2.5: Update the BRANCH from master first (MANDATORY)

> Added 2026-08-29 by owner direction: *"whenever we invoke `/merge-to-master` we always want the
> worktree to first update and check for conflicts to ensure no issues."*

Step 2's CHECK 4 only *previews* conflicts (a read-only `git merge-tree`). That is detection,
not resolution — it leaves the branch unchanged and defers the real merge to a moment when the
resolution lands **on master**. This step inverts that: bring master INTO the branch, resolve there,
and let master only ever receive an already-reconciled branch.

**Why the direction matters.** A conflict resolved on the feature branch is reviewable in the PR, is
re-runnable by CI before it reaches master, and is revertable by closing the PR. The same conflict
resolved during a merge to master is none of those things — it lands unreviewed on the branch every
other worktree pulls from.

```
FOR EACH branch to merge (run this IN the worktree that owns the branch):

STEP 2.5a - Confirm we are on the branch, tree clean:
  git rev-parse --abbrev-ref HEAD      # must be the feature branch, NOT master
  git status --porcelain               # must be empty (Step 2 CHECK 1 already enforced this)

STEP 2.5b - Fetch and measure drift:
  git fetch origin master
  behind = git rev-list --count HEAD..origin/master

  IF behind == 0:
    REPORT: "Branch is current with master — nothing to update. ✅"
    → SKIP to Step 3

STEP 2.5c - Choose the update method (see decision rule below):
  → merge (DEFAULT)  or  rebase (narrow case only)

STEP 2.5d - Apply it:
  # DEFAULT
  git merge origin/master
  # NARROW CASE (branch never pushed, no PR)
  git rebase origin/master

STEP 2.5e - Resolve any conflicts HERE, on the branch:
  IF conflicts:
    REPORT: "{N} conflicted files: {list}"
    RESOLVE per the Conflict Resolution Strategy section below
    → re-run the build/test relevant to the touched surface (Step 4 criteria)
    → commit the resolution
  ELSE:
    REPORT: "Branch updated from master, no conflicts ✅"

STEP 2.5f - Push the updated branch so CI re-validates the RECONCILED state:
  git push                              # merge path — fast-forward, no force needed
  git push --force-with-lease           # rebase path ONLY; never bare --force

  → WAIT for checks to reach a TERMINAL state before proceeding to Step 3.
    A zero-failure count while checks are still `pending` is a measurement taken too
    early, not a green build. See push-to-github Step 8.
```

#### Decision rule — merge vs rebase

**Default to `merge`. Reach for `rebase` only in one narrow case.**

| Situation | Method | Why |
|---|---|---|
| Branch is pushed / has an open PR (**the normal case**) | **`merge`** | No history rewrite, so no force-push. A force-push mid-review detaches existing review comments from their commits and cancels in-flight CI runs. |
| Branch exists only locally — never pushed, no PR | `rebase` | Nothing downstream to invalidate, so the rewrite is free. |
| Branch is shared with another person or worktree | **`merge`** — never rebase | Rewriting shared history forces everyone else into a recovery they did not ask for. |
| Conflict spans many commits | **`merge`** | Merge resolves each conflict **once**. Rebase replays it per commit, and a mis-resolution mid-replay is easy to make and hard to spot. |

**The repo-specific clincher: this repo squash-merges PRs** (`gh pr merge --squash`). Branch commit
history is discarded at merge time regardless, so rebasing to obtain "clean linear history" buys
nothing that survives the merge — while still costing a force-push and its side effects. When in
doubt, **merge**.

---

### Step 3: Execute Merge

**FIRST: detect whether master is protected** — this determines which path runs.

```
DETECT branch protection (rulesets — NOT the classic endpoint on this repo):
  gh api repos/{owner}/{repo}/rules/branches/master     # what actually applies to master
  gh api repos/{owner}/{repo}/rulesets                  # the ruleset objects themselves

  → Path A (Auto-Merge PR) is the DEFAULT **regardless of what this returns**.
  → Path B (Direct Local Merge) requires an EXPLICIT user instruction. "Protection
    looks off" is NOT that instruction — and on this repo it would simply be refused.
```

> **Master IS protected as of 2026-08-29 — Path B is now refused by the server.**
>
> A repository **ruleset** (`id 21824191`) enforces on the default branch: **PR required** (0
> approvals), required status check **`Router`**, `strict` **false**, plus force-push and deletion
> blocked. `git push origin {branch}:master` fails.
>
> **Two traps worth knowing before you debug this:**
>
> 1. **Classic branch protection does not work on this repo.** `GET`/`PUT` on
>    `/branches/master/protection` return `404 "Branch protection has been disabled on this
>    repository"` even with `admin: true` and a `repo`-scoped token. Do not conclude "protection is
>    off" from that 404 — check **rulesets**. This is why task CICD-071's planned cutover command
>    (a `PUT` to the classic endpoint) will not work as written.
> 2. **The required context is `Router`**, the literal check-run name — **not** `CI / Router` as the
>    spec and several planning notes say. Setting a context string that never reports blocks every PR
>    permanently, so verify with `gh api .../rules/branches/master` after any change.
>
> **This detection previously read *"NOT protected → use Path B (Direct Local Merge)"***, which
> inverted the intent — it turned a missing guardrail into an instruction to skip review, and while
> protection was off it would have routed **every** invocation to a direct push. Path A is the default
> regardless of protection state, because:
>
> - **A direct push starves the CI cutover measurement.** `scripts/ci/shadow-window-status.ps1`
>   enumerates merged **PRs** and compares legacy vs. new verdicts per merge commit. No PR → no
>   comparison → the window takes *longer* to close.
> - **Absence of a guardrail is not permission.** If protection is ever removed again (e.g. a CI
>   outage), the correct response is to keep using PRs, not to start pushing directly.
>
> Path B remains documented for genuine emergencies and requires both an explicit user request **and**
> a temporary ruleset bypass.

#### Path A: Auto-Merge PR (DEFAULT for protected master)

**Why this path**: protected master rejects direct push. GitHub's auto-merge handles the actual merge once required CI checks pass, but you must still verify locally before opening the PR so you're not relying on CI as the first line of defense.

```
STEP A.1 — Verify branch is pushed to origin (push-to-github skill auto-runs):
  current_branch = git branch --show-current
  git push origin {current_branch}
  IF push fails (e.g., needs --set-upstream): rerun with --set-upstream

STEP A.2 — Local build verification (MANDATORY before PR):
  Proceed to Step 4 (build verify). If build fails, STOP — do not open the PR.

STEP A.3 — Create the PR:
  gh pr create \
    --base master \
    --head {current_branch} \
    --title "{branch-derived title, e.g. 'Merge {project-name} into master'}" \
    --body "{see template below}"

  PR body template (HEREDOC, preserves formatting):
    ## Summary
    {1-3 bullet points describing what this branch ships}

    ## Verification
    - Local build: ✅ `dotnet build src/server/api/Sprk.Bff.Api/` 0 errors
    - {Add any additional local smoke verifications}

    ## Conflict resolution
    {If merging via this PR — document conflict decisions; "None — clean merge" if conflict-free}

    🤖 Generated with [Claude Code](https://claude.com/claude-code)

STEP A.4 — Enable auto-merge (merge commit, not squash or rebase: it keeps branch history), only when:
  - `gh pr checks {pr-number}` shows zero fail and zero pending;
  - the unit-test verdict in the Tier 2 PR comment is pass. fail: fix or delete the test in this PR (root §6).
    no verdict / cancelled: `gh run rerun {run-id} --failed` once, wait; still none → 🔔 report, do not merge;
  - a review another project owns for the touched paths (root §6) is done at this head commit.
  gh pr merge {pr-number} --auto --merge

STEP A.5 — Wait for auto-merge:
  Set a Monitor watching `gh pr view {pr-number} --json state,mergedAt` for state→MERGED.
  Typical wait: time-to-CI-green (15–25 min for this repo with full Build & Test).

  IF CI fails: investigate, fix, push to PR branch — auto-merge re-evaluates automatically.
  IF auto-merge fails (e.g., new master commits cause conflicts): rebase + force-push the
  branch (with-lease), then auto-merge resumes.

STEP A.6 — Post-merge cleanup (main checkout; fast-forward only, never over someone's state):
  main_repo = dirname(git rev-parse --git-common-dir)        # ONE dirname — see worktree-sync Step 4
  main_head = git -C {main_repo} symbolic-ref -q --short HEAD # empty / exit 1 = detached HEAD

  IF main_head == "master":
    git -C {main_repo} pull --ff-only origin master
    IF it refuses (dirty files master also touched, untracked files master adds, or local
    commits on master): STOP and report it. The merge already happened on GitHub.
  ELSE (detached HEAD, or another branch checked out in the main repo):
    REPORT: "Main checkout is on '{main_head or detached HEAD}' — not touching its working tree."
    git -C {main_repo} fetch origin master:master   # ff-only ref update, no working-tree change;
                                                     # refused if local master diverged → report
  NEVER `git reset --hard` / `git stash` / `git checkout --` / `git checkout master` there: the main
  checkout can hold ANOTHER session's uncommitted work, and those commands destroy it silently.
  The merge already happened on GitHub; a stale main checkout is an inconvenience, lost work is not
  recoverable. Why the HEAD guard: `pull --ff-only origin master` fast-forwards WHATEVER is checked
  out — on a detached HEAD it moves HEAD and leaves `master` stale while reporting success; on another
  branch it moves that branch's tip to origin/master (verified git 2.51, 2026-10-10).
  (Corrected 2026-10-10; this step used to run `git checkout master && git reset --hard origin/master`.)

REPORT: "PR {N} created (URL). Auto-merge enabled. GitHub will merge when CI green."
  After merge fires: "✅ {branch} merged into master via PR {N} (commit {sha})"
```

#### Path B: Direct Local Merge (legacy — only for unprotected master)

> Runs in the MAIN checkout (`{main-repo-path}`), never in a project worktree — `master` can be
> checked out in one worktree only. Server-refused today anyway (ruleset 21824191).

```
git checkout master
git merge origin/work/{branch} --no-edit

IF conflicts:
  FOR EACH conflicted file:
    ANALYZE conflict type:
      - add/add (both sides created): Compare, keep richer version or merge both
      - content conflict: Examine both sides, resolve preserving all functionality
      - package-lock.json: Take master's version (npm install will regenerate)

    RESOLVE conflict
    git add {file}

  git commit  (merge commit auto-generated)

REPORT: "Merged {branch} ({N} commits) into master"
```

#### Full Reconciliation

```
CREATE reconciliation branch (safety net):
  git checkout -b reconcile/branch-cleanup master

FOR EACH branch (oldest divergence first):
  git merge origin/work/{branch} --no-edit

  IF conflicts:
    RESOLVE (same strategy as single merge)
    git commit

  REPORT progress: "✅ {branch} merged ({N}/{total} complete)"

AFTER all merges:
  PROCEED to Step 4 (verify build)
  THEN fast-forward master (MAIN checkout only — never from a project worktree):
    git checkout master
    git merge reconcile/branch-cleanup --ff-only
```

---

### Step 4: Verify Build

**MANDATORY before pushing. Never push without build verification.**

```
dotnet build src/server/api/Sprk.Bff.Api/

IF build fails:
  REPORT: "❌ Build failed after merge. Errors:"
  SHOW error output
  ASK: "Fix build errors before pushing? [y/n]"

  IF yes: Fix errors, re-run build, loop until green
  IF no: STOP — do NOT push broken code to master

IF build succeeds:
  REPORT: "✅ Build passed — 0 errors, {N} warnings"
```

---

### Step 5: Push and Report

#### Path A (Auto-Merge PR) — no direct push

GitHub handles the merge via auto-merge once required CI checks pass (Step A.5 above).
Do NOT `git push origin master` on this path — direct push is rejected by branch protection.

After the auto-merge fires, run **Step A.6** exactly as written there (HEAD guard + fast-forward only;
never `reset --hard`).

#### Path B (Direct Local Merge) — push to master

```
git push origin master

REPORT final status:
```

**Output (both paths):**
```
✅ Master Updated Successfully
━━━━━━━━━━━━━━━━━━━━━━━━━━━━

Branches merged: {list}
Total commits integrated: {N}
Conflicts resolved: {N}
Build status: ✅ Passed
{If Path A: PR URL + merge commit SHA}

Master is now at: {commit-hash} {commit-message}

🧹 Optional cleanup:
  - Delete merged remote branches: git push origin --delete work/{branch}
  - Delete local reconciliation branch: git branch -d reconcile/branch-cleanup
```

**Wait for user** before deleting any branches.

---

### Step 6: Post-Merge Worktrees (remove or sync)

```
AFTER the PR shows MERGED (not merely auto-merge enabled), for each worktree on a merged branch:
  TEMPORARY and created by THIS session -> remove it, one path per call, never with -Force:
      pwsh scripts/worktree/Remove-WorktreeSafe.ps1 -Path {path}
    Only when HEAD equals the PR's headRefOid and it is clean, ignored files included.
    Checks: docs/procedures/parallel-claude-sessions.md "Remove your temporary worktrees"
  A project's long-lived worktree -> keep it; run worktree-sync (Update Only mode) in it
  The main checkout, a session's home folder, another session's worktree -> leave it alone
```

---

## Conflict Resolution Strategy

The merge-to-master skill uses a consistent conflict resolution approach:

### Resolution Priority

| Conflict Type | Strategy | Rationale |
|--------------|----------|-----------|
| **add/add** (project-specific files: tasks, notes, readmes) | Take master's version | Master continued developing these after branch diverged |
| **add/add** (shared source code) | Merge both sides carefully | Both contributions likely needed |
| **content** (shared libraries) | Examine both sides, keep all functionality | Never silently drop methods, registrations, or model classes |
| **content** (Program.cs / DI registrations) | Keep ALL registrations from both sides | Missing DI = runtime failures |
| **content** (Models.cs / type definitions) | Keep ALL types from both sides | Missing types = compile errors |
| **package-lock.json** | Take master's version | Regenerated on next `npm install` |
| **package.json** | Merge both sides (may need both dependency additions) | Dependencies from both branches needed |

### Post-Merge Audit

After resolving conflicts in shared files, verify:

```
CHECK 1: No conflict markers remain
  Search for <<<<<<< in all .cs, .ts, .tsx files

CHECK 2: DI registrations complete
  Compare Program.cs endpoint mappings against branch tips

CHECK 3: Interface/implementation alignment
  Verify IDataverseService.cs methods match DataverseServiceClientImpl.cs

CHECK 4: Build compiles
  dotnet build (catches missing types, broken references)
```

---

## Error Handling

| Situation | Response |
|-----------|----------|
| Working tree dirty | STOP — ask user to commit or stash first |
| Main checkout `master` diverged from origin / A.6 refuses | STOP and report. Never pull-merge, reset, stash or checkout there — the owner resolves it in the main checkout. The GitHub merge is already done; a stale main checkout is only an inconvenience. (Previously: "Pull origin/master first, then proceed" — that creates an unpushable merge commit on a protected master.) |
| Build fails after merge | Fix errors before pushing; never push broken code |
| Merge conflicts in >20 files | Warn user, suggest doing one branch at a time |
| Branch doesn't exist | Report error, list available branches |
| No unmerged branches found | Report "Master is current ✅" and stop |
| Worktree on merged branch | Warn user, suggest rebase or fresh checkout |
| Push rejected | Pull and retry; if force needed, ask user explicitly |

---

## Integration with Other Skills

| Skill | Integration Point | Details |
|-------|-------------------|---------|
| `push-to-github` | Post-push reminder | After pushing branch to origin, remind about merge-to-master |
| `task-execute` | Final task completion | After last project task, prompt to merge branch to master |
| `project-pipeline` | Pre-Step 1 audit | Check if master has unmerged branches before creating new project |
| `project-continue` | Step 2 audit | Check for stale master during project resumption |
| `pull-from-github` | Complementary | pull-from-github syncs branch with origin; merge-to-master flows branch into master |
| `repo-cleanup` | Post-merge cleanup | Suggest deleting merged remote branches |

---

## Related Skills

- `push-to-github` - Pushes branch to origin (prerequisite — branch must be pushed before merging)
- `pull-from-github` - Pulls latest from origin (complementary — different direction)
- `conflict-check` - Detects file overlap between PRs (useful pre-merge)
- `repo-cleanup` - Repository hygiene after merge (branch cleanup)
- `worktree-sync` - Bidirectional worktree sync (replaces manual rebase after merge)

---

## Tips for AI

- **Default to Path A (Auto-Merge PR) for this repo** — master is protected (verified 2026-06-02). Direct push is rejected and you will waste a cycle trying. Always run the branch-protection detection at Step 3 before choosing path.
- **Path A always requires local build verification BEFORE opening the PR** — CI is a safety net, not the first line of defense. If `dotnet build` fails locally, fix it before `gh pr create`, not after.
- **Use `gh pr merge --auto --merge` (not `--squash`)** — preserves the branch's commit history in master. Critical for projects with structured task commits (R4 task `XXX:` prefixes etc.).
- **One-line PR+auto-merge for already-pushed branches**: `gh pr create --title "..." --body "..." && gh pr merge --auto --merge`
- **Auto-merge does not bypass CI** — GitHub still runs all required checks. Auto-merge is "merge when checks pass," not "merge skipping checks." If checks fail, auto-merge stays pending; fix and push to re-trigger.
- **Audit mode is safe** — always run it first when unsure. It's read-only.
- **Merge order matters** for full reconciliation — always merge oldest-diverging branches first to minimize cascading conflicts.
- **Never skip the build step** — a compiling codebase is the minimum bar. Missing DI registrations or types cause runtime failures that are harder to debug than compile errors.
- **For add/add conflicts on shared source files**, always examine both sides. The branch likely added functionality (methods, types, registrations) that master doesn't have.
- **Program.cs is the highest-risk file** — every branch registers services and maps endpoints there. Always verify ALL registrations from ALL branches are present after merge.
- **After full reconciliation**, consider running `dotnet test` if tests exist — build passing doesn't guarantee functional correctness.
- **Worktree awareness** — if the repo uses worktrees, merged branches may still have active worktrees. Don't delete branches with active worktrees.
- **The reconciliation branch pattern** (`reconcile/branch-cleanup`) provides a safety net — if anything goes wrong, master is untouched until the final fast-forward.

---

## Failure Modes & Recovery

| Failure | Cause | Prevention / Recovery |
|---|---|---|
| Merged to master without building first — broken master | Build verification step skipped because "the branch was already passing" | MANDATORY: `dotnet build src/server/api/Sprk.Bff.Api/` before push to master. CI catches issues post-push but master is broken in the meantime. |
| Pushed to master with conflict markers still in files | `git merge` produced conflicts; user resolved some but missed others | Run `git diff --check` AFTER merge resolution to catch unresolved markers (`<<<<<<<`, `=======`, `>>>>>>>`). |
| Force-pushed to master | User reached for `--force` instead of `--force-with-lease` (or worse — pushed master force) | NEVER force-push to master. NEVER use `--force` on shared branches (use `--force-with-lease` on feature branches only). |
| Deleted branch before verifying CI passed | Cleanup ran too eagerly after merge | Wait for CI green before deleting the source branch. The reconciliation pattern explicitly preserves the branch until verified. |
| Master diverges from origin after local merge | `git pull --rebase` produced conflicts; user committed without re-pushing | After merge to local master, immediately push. If push fails, fetch + rebase + push again. Don't leave local master ahead/behind silently. |
| `git push origin master` rejected with "protected branch" / "repository rule violations" | Path B (Direct Local Merge) attempted against a protected master | **R4 PR #331 incident (2026-06-02)**: skill defaulted to Path B and burned ~30 min discovering protection mid-push. Fix: Step 3 detects protection BEFORE merging and routes to Path A (Auto-Merge PR). ⚠️ **Probe the RULESET endpoint** `gh api repos/{owner}/{repo}/rules/branches/master` — **NOT** `…/branches/master/protection`, which returns `404 "Branch protection has been disabled"` on this repo and reads as "unprotected", sending you straight back into the rejected direct push. (This row named the classic endpoint until 2026-09-01; Step 3 itself was already correct — see its note.) |
| Merged on a green **required** check while other checks were red | Gated on the required checks alone (`Router` + `Client lint (type-aware ratchet)`), so `mergeable` reads `MERGEABLE` even with failing jobs | Gate on the FULL rollup: `gh pr checks {N}` with zero `fail` and zero `pending`. `mergeStateStatus: UNSTABLE` = non-required checks failed → STOP; only `CLEAN` proceeds. Near-miss 2026-09-01 (#858): `Router` passed while two test jobs were red from a broken solution build. |
| Auto-merge enabled but PR never merges | Required CI checks failing OR a new master commit landed and the branch is no longer up-to-date with `strict: true` | Run `gh pr checks {N}` — if checks fail, fix + push to PR branch. If "branch out of date", merge master into the PR branch OR rebase + force-push-with-lease — auto-merge will re-evaluate. |
| Auto-merge uses squash by default (collapses commit history) | `gh pr merge --auto` without explicit `--merge` flag — gh may use repo default (often squash) | Always specify `gh pr merge --auto --merge` for projects with structured commits (R4 task `XXX:` prefixes etc.). Use `--squash` only if the repo prefers linear history and you're OK losing per-commit task fingerprints. |

---

*This skill ensures completed project work flows back into master, preventing code drift between branches and ensuring new projects always start from the latest codebase.*

---

## Portfolio Hook (added 2026-06-23 by spaarke-devops-project-tracking-r1 task 038 · FR-24)

**After merge succeeds**:

1. Capture merged PR #M (`gh pr list --head <merged-branch>` if not already known).
2. Add comment to the Project Issue: `Merged via PR #M (commit {hash})`.
3. Invoke `/devops-project-sync` to refresh fields.

**Conditional archive prompt** (per F3 — explicit gate, NOT auto-archive):

If after sync `Tasks Completed == Task Count` AND PR merged → prompt:

```
All tasks complete + PR merged. Archive project? [y/N]
```

On explicit `y`: invoke `/devops-project-archive --status Completed --pr-number #M`. Default N. **Never auto-archives** (F3 binding).

Silent on success when no archive needed. Failure degrades to ⚠️ warn.

See: [`.claude/skills/devops-project-sync/SKILL.md`](../devops-project-sync/SKILL.md), [`.claude/skills/devops-project-archive/SKILL.md`](../devops-project-archive/SKILL.md).
