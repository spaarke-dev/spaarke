# Task 025 notes: D7-2, intake's engine image takes engines only from src/accelerators

Guard: `tests/Spaarke.ArchTests/D7EngineImageSourceGuardTests.cs` (blocking tier). No Dockerfile, workflow, `Services/Intake/**` or `src/accelerators/**` change.

## What the guard checks (send this summary to intake-pipeline-r1 and acclerator-r1 before merge)

**Dockerfile rule** (`src/server/services/Sprk.Intake.EngineJob/Dockerfile`). The Dockerfile is parsed (line continuations, comment lines, `--chown`/`--from` flags, several sources, the JSON array form, a relative destination resolved against `WORKDIR`). Every `COPY` or `ADD` whose destination is `/app/engines` or below must take **every source** from `src/accelerators/core/engines/` (or that folder itself) in the build context, with no `--from=`. If no such `COPY` exists, the guard fails. Every other `COPY` is outside the rule: line 68 (`requirements.txt`), line 75 (`summary-intro.md`), line 78 (`entrypoint/*.py`, intake's own code). Line 74 is the one engines `COPY` today and passes.

**Copy rule.** The engine modules are read from disk each run (`src/accelerators/core/engines/*.py`, top level), so engines ADDED there (acclerator-r1's `render_word_playbook.py`, contracts-r2's `review-segment`, `markup`, `library-grid`) are compared with no change to the guard. A file anywhere else in the repo whose content equals an engine's (CRLF, trailing blanks, BOM and trailing blank lines ignored), under ANY name, fails with its path. A name match alone is not a finding (intake-r1's condition): `projects/ebilling-r1/notes/spikes/extraction/probe.py` shares a name with `core/engines/probe.py` on master and has different content; it passes, and `projects/**` is not excluded.

**Excluded folders** (any depth), each with its reason in `ExcludedFolders`: `.git` (VCS metadata; a pointer file in a worktree), `node_modules` (restored third-party packages), `bin` and `obj` (.NET build output). No owner named another folder. Symbolic links and junctions are not followed.

**Failure message** names the rule, the owners (intake-pipeline-r1 for the image, acclerator-r1 for the engines) and the fix (take engines from `src/accelerators/core/engines/` only; change an engine there, never in a copy; delete the copy).

**Known limits** (K-class, recorded in the class summary): a `RUN cp` into `/app/engines`, or a source reached through a symbolic link, is not seen; a copy with one character changed is not identical and is not found by the copy rule (the Dockerfile rule is what stops the image taking it); a copy with more than two trailing blanks per line is outside the read window (performance bound, see below).

**One-line justifications for items beyond the POML's list** (acceptance criterion 6): `ADD` treated like `COPY` (it can pull from a URL); `--from=` fails (a stage/image is not the accelerator source); relative destination resolved against `WORKDIR` (otherwise `COPY x engines/` slips past); engine modules shorter than 200 characters not compared (an empty `__init__.py` would match every empty file); only files whose size lies in a per-engine window are read (reading all ~23,000 candidate files took minutes on this machine; the window cuts it to the few files that can match).

## Master state (escalation trigger 1)

Scanned this branch (2026-12-08, `scan025.py`, same normalisation): no file outside `src/accelerators/core/engines/` has the content of an engine module. The only name match is `projects/ebilling-r1/notes/spikes/extraction/probe.py` (different content). The escalation trigger did not fire; baseline is empty (0 entries).

## Seeding proof (step 4)

`SeedingProof_RealDockerfileWithAChangedEnginesPath_Fails` reads the real Dockerfile text, confirms it passes, replaces `src/accelerators/core/engines/` with `src/server/engines-copy/` in memory, and asserts the guard reports `src/server/engines-copy/*.py`. No file is edited.

## Coordination (step 5; for task 070 to log)

No replies yet. Owed: send intake-pipeline-r1 the final test text (`tests/Spaarke.ArchTests/D7EngineImageSourceGuardTests.cs` at the commit named in the task report, with the summary above) and acclerator-r1 the same. Merge needs both agreements (POML escalation trigger 2). intake-r1's 2026-12-08 conditions (content identity not name; line 74 the one engines COPY; lines 68/75/78 out of scope; send the text before merge) are all met by the build. Note for acclerator-r1: moving `render_word_playbook.py` into `core/engines/` needs no guard change, but a COPY left behind in `src/accelerators/build/` would fail the copy rule (move, do not copy).

## Results

Built and run in-repo (no `--artifacts-path`, which breaks the repo-root walk), `-c Release` because another session's test host held the Debug `Spaarke.ArchTests.dll` locked for 20+ minutes (MSB3027 after 10 retries).

- Guard class: 8 of 8 pass. Real tree: Dockerfile rule passes, copy rule passes (no engine copy; scan took 1 m 17 s on a heavily loaded machine; sizes come from the directory listing and only files inside a per-engine size window are read). Must-fire: other path, other stage (`--from`), ADD from URL, path that only starts like the engines folder, path with `..`, no engines COPY, empty Dockerfile, relative destination; planted engine content under its own name, under another name, with CRLF and trailing blanks; a copy of an engine added later; an absent engines folder. Must-not-fire: the real shapes (flags, several sources, continuation with a comment, JSON form, folder source, `./`, lower-case, relative destination, CRLF file), lines 68/75/78 style COPYs, a commented-out COPY, same name with different content (the `probe.py` case under `projects/**`), added engines, the engines folder's `tests/`, `node_modules`, `bin`, `obj`, an empty `__init__.py`.
- Whole `tests/Spaarke.ArchTests` (`-c Release`, 2026-12-08, with tasks 020-022's files as they were on disk): 3121 passed, 0 failed, 0 skipped.
- Baseline: none (0 entries, nothing to shrink).
- Step 9.5: self-review of the one test file against ADR-038 bans B1-B17 (no mocks, no reflection, no sleeps, names state the invariant) and `.claude/constraints/testing.md`; ADR check: test-only, no ADR touched. Pattern grep (Step 9.5 rule 6, "copy of an engine under another name"): the scan itself is the grep; nothing else found. No out-of-scope defects found.

## Deviations

- Step 5 (send the check to intake-r1 and acclerator-r1) and step 7 (TASK-INDEX) are not done by this session: the main session sends the text above and records status. Both agreements are still needed before merge (acceptance criterion 5 stays open until the replies are logged).
- The POML says "a file named like a module ... or with identical content fails"; the later intake-r1 condition (content identity only) is what is built.

rework: none task 025

## Rework 2026-12-08 (main session): git scope for the copy rule
acclerator-r1 found that a local accelerator build writes engines into `src/accelerators/build/out/` (gitignored, inside the repo) by design. The disk walk reported 33 hits there, so ArchTests would fail in any worktree after a build. Fix (acclerator-r1's option 1): the real-tree scan takes its candidates from `git ls-files -z --cached --others --exclude-standard` (what git would commit, so untracked-but-not-ignored copies still fail locally), with the disk walk as the fallback when git is unavailable. New control `Copies_GitScope_IgnoredBuildOutputIsNotACopy` (temp `git init`, an ignored build/out copy is not reported, an unignored copy is). Guard class 9/9 in-repo (-c Release). acclerator-r1: OK to merge with this change; the renderer move will be a `git mv`.
