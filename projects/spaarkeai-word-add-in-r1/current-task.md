# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives + gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log + `notes/handoff-history/` (do not load on recovery).

> **Last Updated**: 2026-12-07 (night). **ACTIVE: TASK 158 (FULL) — PR OPEN, awaiting uac-r2 gate + owner merge go.** Plan and owner action list: `notes/status-report-2026-12-06.md`.

## Task 158: where it stands
- **PR [#3907](https://github.com/spaarke-dev/spaarke/pull/3907)** from `task/wai-158-email-filing-safety-net` (worktree `C:\wt158`), head `8a922f1bb9`, pushed. 38 commits behind origin/master at push; `git merge-tree` clean. Body: scratchpad `pr158-body.md` (amendments, guard edits, known limits, deploy checklist, gates, publish size +0.071 MB).
- **Fix rounds done:** R1–R4b, #3866, RR 1.6.12 bump, R5a–R5f (round-4 review items 1–9; uac-r2 rulings: NotConfirmed/Undecided entries bound to a fresh read of C; stamped copy left as built; copies follow a person's re-file as the .eml does; item-4 overflow deviation accepted; #3896 secure-exit limit with Warning + dry-run `pendingOnSecure` proxy + `createEntries`). Scoped re-checks after R5, R5d, R5e: no F1–F3 left.
- **Final gates (4cd8abdf73):** BFF build 0/0; filtered BFF 8121/8121; uac-r2 three 3/3 (files unchanged); ArchTests 3097/3097; jest CommComponents 664, adapters 179, CC 80, RR 161; tsc 0/0; build:prod CC 1.8.0 + RR 1.6.12; Pester 22/22. R5f (8a922f1bb9): job/enrichment/route/create-path 144/144, Pester 23/23, ArchTests 3097/3097.
- **Rulings:** scratchpad `uac-r2-create-path-conditions.md` (all, incl. round 5/5d/5e sections), `uac-r2-undo-rulings.md`.
- **Issues:** Fixes #3876, #3877, #3866. Related #3878, #3879, #3880, #3882, #3896 (filed 2026-12-07, bug, secure-exit during create).
- **uac-r2 gate verdict (8a922f1bb9): CHANGES REQUESTED.** Round 6: items 1,2,4,5 DONE (51a7f82dd4, acadbb225e, b3f4893019, 2eeb2e3229; not pushed; gates 6882/3097/Pester 25); item 3 STOPPED — asked uac-r2 for the Restricted predicate + scope (a) marker tag vs (b) hold all no-person moves off Restricted; new K: secure C doc created during Undo stays on secure (Warning). Was: (opus implementer `r6`, brief scratchpad `brief158fix6.md`): (1) Undo racing a create → helper un-files under Undo conditions 1-4; (2) Error when an entry is consumed without filing; (3) hold moves OFF a Restricted record for a person + `pendingOnRestricted` dry-run count; (4) consume parked emails' entries in the job skip path; (5) script `-Apply` needs whole-checkout clean + HEAD on origin/master. Item 6 is MINE: PR text — three guard edits WIDEN (uac-r2-approved: DocumentAccessPermissionWriter `DecideAsync`, ExternalDocumentNarrowing `StampOneAsync`, RefileWriterUnfileRuleGuard `ReparentPairMoveAsync`); field-mapping-r1 AGREED on RecordFamilyReader #3866 (recorded in PR); PR body item-6 text DONE; list K: EmailWorkspace chip resets to null (B5), `TheStatusBesideAnyOtherKey_Is400NotFiling` is a regression pin (B2); link #3908, #3909. ReconciledEmailFiling mirror: told uac-r2 the owner already approved it (2026-12-06 option A row). After round 6: merge master, CI, send uac-r2 the fix diff for a scoped re-check.
- **uac-r2 gate (earlier)** (two independent Opus passes: filing core; routes/clients/guards). Condition-k stamp ruled fine for marked communications (no follow-up); de-parented archive-child edge = K-class, listed in PR known limits + commented on #3882 (second case). PR body re-posted 2026-12-07 (scratchpad `pr158-body.md`, 105 lines — PowerShell gotcha: `gh … --json body` returns string[]; never `Set-Content -NoNewline` it, that joins lines).
- **ontology-r1: PASS** on the R3-1 change vs D-216 (amended 2026-12-07), no findings.
- **Told:** uac-r2 (PR for gate), field-mapping-r1 (PR link; no overlap — they touch ChildRecordEndpoints.CreateAsync only, we touch the update core; second to merge rebases), ontology-r1 (R3-1 test diff).
- **Owner question pending:** may I merge #3907 once uac-r2 approves and Router is green, or ask again then? (No answer yet; until answered, ASK before merging.)

## NEXT ACTIONS
1. When uac-r2's passes report: fix any finding in C:\wt158 (re-gate touched classes); then merge origin/master into the branch (uac-r2 asked: CI on the merged result; branch was 38 behind, `git merge-tree` clean), re-run BFF build + filtered classes + ArchTests on the merged tree, push, watch Router.
2. Merge only on the owner's explicit go (`gh pr merge 3907 --merge`, or `--auto --merge --match-head-commit <full sha>`; never `--delete-branch`; re-check `git merge-tree` first).
3. After merge: send merge SHA to provisioning-r1 (H4b app setting `EmailDocumentFilingAlignment__WritesEnabled`), field-mapping-r1 (#3879 helper `EmailDocumentFilingMirror.CreateFiling` / `AtCreate.CreateAsync`), messaging r4 session "Message attachments" (final helper signature); start #3880 follow-up (new "Message Attachment" source type needs owner go on dev).
4. Deploys (owner go each): BFF via uac-r2; PCFs CC 1.8.0 / RR 1.6.12; code pages EmailPage, CommunicationReconciliation, SpaarkeAi (LegalWorkspace inside); WritesEnabled at candidate 66 (separate go); dev backfill ~66 docs (owner runs dry run then -Apply).
5. Remove `C:\wt158` only after merge, with `scripts/worktree/Remove-WorktreeSafe.ps1`.

## Other open items
- **#3136:** live on dev; waits for owner's live check of Generate Profile in Word (action list item 14).
- **#3872:** flaky BudgetInquiry cancelled-request test, filed. Also seen once: `CallerChecksConcurrencyTests.TheWholeCheck_TakesItsLongestChain_NotTheSumOfItsReads` (wall-clock, 1.226 s vs 1.2 s under load; passes alone).
- **Not started:** #3135, #1505, #2356, #2306, #2307, #2355, #3123, #1504, Submit Invoice supporting-files wiring; tasks 155, 156, 157, 144.
- **ACME import decision:** the owner's (expect 1.3.8.0).
- **Researcher memory:** leave the uncommitted `.claude/agent-memory/researcher/*` files in the main worktree alone.
