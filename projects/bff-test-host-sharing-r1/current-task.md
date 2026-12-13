# current-task — bff-test-host-sharing-r1

**State (2026-12-13):** Phases 0–3 complete. Phase 3 close-out (task 039) merged: #4256 (bb431b5ed6).
Phase 3 = 7 conversion PRs merged (#4215 #4218 #4222 #4223 #4241 #4244 #4245); numbers in `notes/phase-results.md`.

**Active task:** none in progress. Next: Phase 4 wave, tasks 040, 041, 042 (Group G, parallel, each its own worktree and PR),
now unblocked. Then 043 (serial close-out). Task 060 (FR-14 cap) not before 2026-12-16.

**Next action:** start Phase 4 (tasks 040–042) when the owner says so; check the first nightly host-budget run against the new rows (FR-13).
Briefs: copy the Phase 3 PR bodies (#4244, #4245) as the template of record; conversion procedure `notes/conversion-procedure.md`
(now has the strict FR-05 definition and the per-host-state rows). At most 3 conversion agents at once (CLAUDE.md §5;
Phase 3 wave 2 ran 4, a deviation).

**Open items:** #4254 (CommunicationSetThreadPinnedContractTests unassigned, 5 hosts; fold into a Phase 4/5 task), #4138
(remaining private slot-or-default forwarders), #2460 (CallerRecordAccessProbe real IMDS/OBO call). #4255 (relabel OfficeGenerateProfile's AI-off host). Not host sharing:
#4246, #4216 (`notes/defer-issues.md`). Leftover folder `C:\code_files\spaarke-worktrees\ths-p3-036` (unregistered,
1.8 GB) for the owner to delete.

**Owner decisions:** `notes/decisions.md` (Phase 3: 2026-12-12 task 032 exception, OfficeAttachmentSaveNaming 2 hosts,
X-Test-Anonymous header; 2026-12-13 task 031 exception; 2026-12-13 two-harness rows accepted and api-ai-finance-external cap kept at 40, both via "Yes merge" on #4256). Standing: "Merge when clean" covered the Phase 3 conversion PRs.

**Gotchas:** fresh worktrees lack node_modules → `export PATH=/c/code_files/spaarke/node_modules/.bin:$PATH` before
commit; working tree is CRLF — edit with Python byte-level or restore CRLF before the format check; a heredoc `\\n` in
Python becomes a newline (use chr(92)). Tier 2 runs through `ci-router.yml` (list master runs with
`gh run list --workflow ci-router.yml --branch master --event push`).
