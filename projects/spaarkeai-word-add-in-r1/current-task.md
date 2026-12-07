# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives + gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log + `notes/handoff-history/` (do not load on recovery).

> **Last Updated**: 2026-12-07 ~07:30Z. **ACTIVE: TASK 158 (FULL, Step 9.5: adversarial-review FIX ROUND).** Plan and owner action list: `notes/status-report-2026-12-06.md`.

## Task 158: where it stands
- **Worktree and branch:** `C:\wt158`, branch `task/wai-158-email-filing-safety-net`. NOT pushed. Master f65b053081 is merged in (a3869b8fe8, 40d5be3554). The branch's own diff is `git -C C:\wt158 diff f65b053081..HEAD`.
- **Parts done:**
  - p1, 2A, 2C1a/b, 2C2, 2D, p3: see the git log.
  - **3b**:
    - 197e5e1539: only Resolved is confirmed.
    - f54fc5597b + 9a0b51c53c: the filing PATCH takes a status-only body.
  - **3c**:
    - db321be25a: NFR-01. A status-only body answers one 403, never a 404 (uac-r2's corrected condition a).
    - 89f9a12ba0: the panel's Confirm and Undo go through the BFF.
    - 446399d8e7: PCF solution.xml set to 1.8.0.
  - **3d**:
    - d948e3d7e5: a pair change moves the documents.
    - da14ca871a: `removePrimary` deps fix.
  - **3e**:
    - b9ddf24eb6: `DataverseUpdateHandler`, `UpdateRecordActionCore` and `FieldMappingEndpoints` run the mirror.
    - a6e2382ea2: skipped owner tests, later un-skipped.
  - **3f**:
    - 514bfa344e: the primary-unit owner rule, with the R3-1 amendment.
    - 20138ada39 + 9a6b5e8e75: defect a. A pair-only plain write goes through `ReparentAsync`; there is a `NeverUnfiles` entry for `ReparentPairMoveAsync`, which review 1 judged sound.
    - c3d3873a2c: defect b. The pair goes into `restore`.
- **Gates (after 3f):** BFF tests 9,046 passed, 0 failed; ArchTests 3,096/3,096; uac-r2's three tests unchanged and passing. Publish size +0.06 MB against master.
- **Rulings (2026-12-06/07):**
  - Owner: only Resolved counts as confirmed.
  - Owner: the panel Confirm and Undo go through the filing PATCH.
  - uac-r2: a status-only body answers as a filing body does (NFR-01).
  - uac-r2 and ontology-r1: an email is owned by its PRIMARY record's unit (the pair), inquiry replies included (D-216 R3-1 amended by ontology-r1). A Person or Organization primary keeps lineage order.
  - uac-r2: defects a and b go into 158.
  - uac-r2: the Undo order stays "clear the filing, then reset the status". The conditions are in `scratchpad\uac-r2-undo-rulings.md`; copied below.
- **ISS-047 / #3866 (the family view follows the pair):** 158 takes it AFTER field-mapping-r1 merges #3862 and sends the SHA. Do NOT edit `RecordFamilyReader` before then.

## NEXT ACTION: one implementer fix round
Launch one opus implementer in C:\wt158 with all fixes from both reviews. The review outputs are in `C:\Users\RALPHS~1\AppData\Local\Temp\claude\209538ce9c5d7b60\7f04408f-387f-4eed-87c1-8a2e70d5a445\tasks\` (ab87d1ddfbb9e1708 = review 2, a0cdb1513c4d2f143 = review 1). Do not read those files in the main session; put their findings in the brief.

**Fix now:**
1. **409 that is not a refusal.** A status-only change on a C with a pending marker, where C is now unconfirmed or not an email, answers 409 and never clears the marker. Fix: clear the marker conditionally and treat the alignment as finished. This also fixes retry-job churn.
2. **Client handling of 409 `refile_unfinished`.** The client must treat it as "saved, documents still catching up": confirmed with a warning, prior status recorded. Applies in `bffChildWriteAdapter` / `EmailConnectionsReview`.
3. **PCF `CommunicationConnectionsApp.maybeAdvanceStatus`.** Show the left-behind count, and roll back `confirmedFields` on a refusal.
4. **Undo un-files following documents.** Keep the order. uac-r2's conditions:
   - refuse before any write when the host has no status function;
   - un-filing never loosens, so a document keeps its stored `sprk_issecure`/`sprk_accesspermission` and the Secure Record Owners team owner; tests for a secure C and a Restricted C;
   - if the status reset fails after the un-file, show a defined "filing cleared, status not" with a retry; tested;
   - fix the copy and comments;
   - report the left-behind count on the clear.
5. **`ChildRecordEndpoints.cs:942`.** Wrap `PlainUpdateAsync` in the `RecordOwnerUnsettledException` catch so it answers 409 instead of 500.
6. **Unchanged pair type plus Resolved aligns nothing.** Add `sprk_regardingrecordtype` to `CommunicationColumns`, and/or count `AssociationStatusSet` in `mirrors`.
7. **Inbound engine.** A routed move that is refused logs at Error.
8. **Doc comment and test.** Fix the `ApplyToNewRecordAsync` doc comment, and replace the unreachable-path test `TheEnginesPlainWrite` with the processor's create path.
9. **409 wording.** Reword the 409 so it does not say "re-filed" for a status-only change.
10. **Weak test.** Fix `CommunicationStatusOnlyFilingPatchTests.AnUndoValue_*` so it uses a document that only follows C. Add a Suggested → Resolved transition with a marker.
11. **Archive-children stamp.** `StampArchiveChildrenAsync` stays fill-only, never touches owner, access or record lookups, and stays on the app path. Pin it with a test.

**Ask uac-r2:**
- K7: the subject-first order applies to ALL communication types, chat/ACS included. Confirm, or gate it on email.
- K5: two status writers do not use the caller's own PATCH and person:
  - `ReconciledEmailFiling` writes the status app-only (task 140, owner-ruled);
  - `InquiryDispositionService`'s mirror runs with no person.

  Correct the brief and notes, or file an issue.

**File as issues:**
- K9 (task 154): M5 is not re-asked when the targets change mid-pass.
- K10: `WritesEnabled` does not fail closed.
- K11: the script's SHA check depends on running from the repo; document it.

**PR deploy checklist:** the committed PCF bundle is the 1.7.9 build. Rebuild with `build:prod` and copy before packing.

**After the fixes:** re-run the gates. Then a fix-diff re-check (scoped, not a full review). Then the PR to uac-r2's gate; also send ontology-r1 the R3-1 test diff and send field-mapping-r1 nothing yet. Then the owner's merge go, the dev deploy via uac-r2, the dry run, the reports to uac-r2 (full) and spa-r4 (counts-only), and Apply on the owner's go in uac-r2's session.

## Other open items
- **#3136:** both halves are live on dev. Server: candidate 65 b841ac0897, live 05:36:57Z, gate passed. Client: #3856 merged at 8b6fb366de. Waits for the owner's live check of Generate Profile in Word (action list item 14).
- **#3872:** a flaky `BudgetInquiryComposerAndLinkTests` cancelled-request test, filed. Review 2 says it is not caused by this branch.
- **Not started:** #3135 (needs a new worktree), then #1505, #2356, #2306, #2307, #2355, #3123, #1504, and the Submit Invoice supporting-files wiring.
- **ACME import decision:** the owner's (expect 1.3.8.0). Dev L2 Worker is on master b531468657.
- **Researcher memory:** leave the uncommitted `.claude/agent-memory/researcher/*` files in the main worktree alone.
