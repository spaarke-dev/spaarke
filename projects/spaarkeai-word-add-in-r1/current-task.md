# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives + gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log + `notes/handoff-history/` (do not load on recovery).

> **Last Updated**: 2026-12-07 (evening). **ACTIVE: TASK 158 (FULL, Step 9.5 fix rounds → PR).** Plan and owner action list: `notes/status-report-2026-12-06.md`.

## Task 158: where it stands
- **Worktree/branch:** `C:\wt158`, `task/wai-158-email-filing-safety-net`. NOT pushed. Master merged in twice (latest 05c8fe5de8, incl. #3862 8ffab01acc). Branch's own diff: compare against the merge base with master.
- **Parts 3b–3f done** (see git log): Resolved-only, status-only filing PATCH (NFR-01 one 403), panel Confirm/Undo via BFF, pair change moves documents, generic writers run the mirror, primary-unit owner rule (R3-1 amended), defects a/b.
- **Fix rounds (all committed, gates green):**
  - R1 (31b6122c8c..d5b93500dc): marker on status change, 409 `refile_unfinished` as "saved, still filing", PCF left-behind count + rollback, Undo conditions (uac-r2), 500→409, pair type read, 409 wording, weak tests.
  - R2 (2a9fa1bd31..ce65792d91, 8dfc17327e): inbound Error log + real create-path test, K5 disposition mirror as caller, #3876 WritesEnabled fail-closed, status-clear via generic writers, archive-children stamp pinned, K7 non-email tests, #3877 repair script commit check; -Apply only from a commit on origin/master (uac-r2).
  - Scoped re-check of R1–R2 → R3 (ea23da8fdb..db1d07e246): chip remove reads result, Undo PARKS the marker (not clears), PCF refresh on refusal, 409 mapping on all filing writers incl. RegardingResolver PCF, WritesEnabled-absent log, Pester az cleanup.
  - R4a (1211ebe831, b2b3361b81): shared create-time helper `EmailDocumentFilingMirror.CreateFiling.cs` (TargetsOf → owner ForChild(document) → access in the create); send .eml/attachments + on-demand archive paths on it; "unfiled at create" marker entries + retry (F1 amendment).
  - R4b (11442e2b0d, fcc0198714, e15372ea82): inbound steps 5/6 on the helper; only the retry consumes valid entries; hook test.
  - Latest gates (R4b): BFF filtered 8063 pass/2 skipped; uac-r2 three 3/3; ArchTests 3097/3097; jest Communication.Components 465; tsc 0.
- **#3866 fixed** (7cd83ec191, "Fixes #3866"): the reader selects the pair for every communication type; same SubjectColumnOf rule; no access change.
- **RegardingResolver 1.6.12** (e581599529; dev 1.6.9, master 1.6.11). CommunicationConnections stays 1.8.0 (dev 1.7.9).
- **Publish size:** branch 42.157 MB vs fresh master 42.086 MB (+0.071 MB; Release, linux-x64 framework-dependent, Compress-Archive Optimal, PDBs included); no vulnerable packages either side.
- **Round-4 adversarial review (opus, extra pass: new create-time owner/access writes + F1 amendment):** 3 F + 8 K. **Running now: round 5** (agent continues from round 4; brief `scratchpad\brief158fix5.md`): secure-source copy LEFT AS BUILT (2026-10-06 ruling), stale-C re-read + post-create binding check → marker, test fixes, retry consumption before RunAsync, overflow keeps entries, helper calls app-only create itself (no delegate), sharee sync on filed create, plan_fault → Undecided, CoreAncestorRestamper doc/surface. uac-r2 told (FYI) incl. 3 known limits: file-then-unfile within one */2 window; retry = mirror core two writes; entry-only marker triggers full retry over C.
- **Rulings (2026-12-07), all recorded in scratchpad `uac-r2-undo-rulings.md`, `uac-r2-create-path-conditions.md`:** Undo keeps order with 4 conditions; archive-children stamp limits; K7 all types; K5 fix; -Apply token = 12-char commit + clean tree + on origin/master; file-at-create (option 1) with 8 conditions; Q1 option A (narrow F1 amendment, 6 limits); Q2 owner from the document (ForChild).
- **Guard-list edits uac-r2 must see in the PR:** `DocumentAccessPermissionWriterGuardTests` (+CreateFiling.PlanAsync writer of sprk_accesspermission), `ExternalDocumentNarrowingGuardTests` (WriteMarkerAtVersionAsync), `InvoiceFamilyCoreLookupWriterGuardTests` (+CreateEmailDocumentAsync), `InboundIngestionCreatorsGuardTests`.
- **Known limits for the PR:** 42000-char marker overflow (Critical log, backfill); documents hidden externally while an entry is pending (fails closed); field-mapping push cannot clear a status (source null skipped); #3880 message attachments (owner decided: follow; do after 158); #3878 ReconciledEmailFiling; #3879 Office save (field-mapping-r1, DI-062).
- **Dev counts** (scratchpad `dev-count-unfiled-email-docs.md`): ~46 incoming + 20 outgoing follower docs of Resolved emails unfiled (backfill, owner go); 0 send .eml would change unit.

## NEXT ACTIONS
1. When round 5 reports: verify commits (`git -C C:\wt158 log --oneline e581599529..HEAD`), then a scoped re-check of the round-5 diff only (sonnet adversarial-reviewer, read-only; brief like `scratchpad\recheck158.md`).
2. (done) PCF version bumps.
3. Re-run full gates on the final tree (filtered BFF incl. create-path classes, uac-r2's three, ArchTests, jest Communication.Components + both PCFs, tsc, Pester). Publish size done (re-measure only if a package changes).
4. Open the PR to uac-r2's gate: R3-1 amendment, F1 amendment, guard-list edits, known limits, issues #3876/#3877 (Fixes), #3866 (Fixes), #3878/#3879/#3880, deploy checklist (PCF build:prod + version; EmailPage, CommunicationReconciliation, LegalWorkspace, SpaarkeAi code pages; `EmailDocumentFilingAlignment__WritesEnabled=true` separate owner go on candidate 66), dev counts. Send ontology-r1 the R3-1 test diff.
5. After merge: send the merge SHA to provisioning-r1 (H4b app setting) and field-mapping-r1 (#3879 helper name `EmailDocumentFilingMirror.CreateFiling` / `CreateEmailDocumentAsync`); start #3880 follow-up.

## Other open items
- **#3136:** live on dev; waits for owner's live check of Generate Profile in Word (action list item 14).
- **#3872:** flaky BudgetInquiry cancelled-request test, filed.
- **Not started:** #3135 (new worktree), #1505, #2356, #2306, #2307, #2355, #3123, #1504, Submit Invoice supporting-files wiring; tasks 155, 156, 157, 144.
- **ACME import decision:** the owner's (expect 1.3.8.0).
- **Researcher memory:** leave the uncommitted `.claude/agent-memory/researcher/*` files in the main worktree alone.
