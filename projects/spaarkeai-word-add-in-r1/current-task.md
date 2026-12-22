# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-22 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Tasks** | 164 (remove email "Save again"), 165 (save enrichment to a background job), 166 (fewer Dataverse calls on Change) |
| **Status** | 164 and 165: worktrees ready, one implementer each. all started 2026-12-22. 166: uac-r2 agreed with conditions (`notes/164-166-slow-save-and-change.md`); build in `C:\wt166` plus a read-only call inventory; uac-r2 reviews the diff twice; expected gain only about 5-6 s of 28 s |
| **Next Action** | Review each implementer's diff when it reports (one full review per task; 166 two), then open PRs. Merge only on the owner's go |

- Worktrees from master 481aec134f: `C:\wt164` (`task/wai-164-remove-email-save-again`), `C:\wt165` (`task/wai-165-save-enrichment-background`). If no agent is running there and there are no commits, start it from the POML.
- Measurements and causes: `notes/164-166-slow-save-and-change.md`.

- 166 step 2 (one walk, approved repeats): rulings in the shared notes folder, `word-add-in-166-call-inventory.md`. Build only after step 1 is reviewed; separate PR.
- 164: built (option A), full review done 2026-12-22: 4 findings, fix round 1 running in `C:\wt164` (withheld-copy card, failed re-check clears a saved email). Older problems filed as #4453 (ISS-054). Next: re-check the fix diff only, then PR.

- 165: built on `task/wai-165-save-enrichment-background` (0b32c66f49), checks green; its one full review is done (2026-12-22). Fix round 1 running: enrich-started marker on redelivery, null subject/sender. Slot risk filed as #4451 (ISS-053). Next: re-check the fix diff only, then PR (merge on the owner's go).
- Filed #4448 (HTML email body missing on rebuild; ISS-052).

## Owner decisions
- OPEN: attachments not stored with a saved email, savable on their own? (recommended yes).
- OPEN: finish part of a Change after the response, in a durable job (needs uac-r2 too).
- 2026-12-22: fix the slow save and Change here; remove "Save again" for emails.
- OPEN: multi-record filing (owner asked for best practice; recommended one document with one home record plus links to others, needs uac-r2 review).
- OPEN: naming convention (owner: customers configure their own convention; asked whether it is AI-assisted. Recommended: rules-based, with AI only suggesting descriptive parts; its own project).
- OPEN: whether to look at moving the dev BFF closer to Dataverse (78 ms floor per call).

## Dev state
- Dev BFF build 95 (e78fd50b83) is live, gate PASS (uac-r2). Signed-in identity probe not run on 95 (owner's go per build).
- Add-in site manifest 1.0.22.

## Other state
- Housekeeping owed: POML 163 + TASK-INDEX row for #3880 (merged #4320).
- Worktrees to remove later (Remove-WorktreeSafe.ps1 only): `C:\wt156`, `C:\wt157`, `C:\wt3880`, `C:\wt4331` (after uac-r2 confirms). `C:\wt160e` is not ours.
- Uncommitted here, leave alone: `.claude/agent-memory/researcher/*`. Stray copies, never commit, delete before merging master: `src/server/api/Sprk.Bff.Api/Api/DocumentPutEmailRefile.cs`, `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs`, `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs`.
- This branch is about 8,300 commits behind master: build code only in fresh master worktrees.

## Other open items (owner's pick)
- D4: delete `DataverseUpdateHandler`. Tasks 125, 126, 128, 135, 090 (`/test-diet`); #3879 follow-up.
- Live checks: 162/162b in Word; DEV `permanentDelete` check (needs go).
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.
