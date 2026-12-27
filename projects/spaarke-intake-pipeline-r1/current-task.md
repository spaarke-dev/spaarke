# Current Task State: spaarke-intake-pipeline-r1

> **Last Updated**: 2026-12-26 (context-handoff). Older state: `notes/handoff-history/current-task-2026-12-26.md`. Standing rules: project `CLAUDE.md` section 8.

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | 040 Intake mailbox (`tasks/040-intake-mailbox.poml`), FULL, opus / high, directional |
| **Step** | Step 7, second fix round. `wt-intake-040` at be948aa073 (master merged, not pushed): 7,674 Intake/Communication tests and all 4,923 ArchTests pass there. The scoped re-check found N1-N7 (table in `notes/040-review-findings.md`) |
| **Status** | in progress. Owner's go 2026-12-26: continue without the two Tony Howe checks ("will do it later") |
| **Worktree** | `C:\code_files\wt-intake-040`, branch `work/intake-040-mailbox` (from master a3c96ea498), local commits not pushed |
| **Next Action** | Finish round 2 in `wt-intake-040` (check `git status` there), rerun the Intake/Communication/Inbound filter and ArchTests, one scoped re-check of that diff, publish size + CVE with the `C:/tmp/pubsize` procedure (`azure-deployment.md`), adr-check, uac-r2 and consolidation-r1 reviews, push, PR. Issue #4741 filed (inbound log line) |

### Critical context
The door ships switched off. The schema script needs the owner's OK before it runs on dev. Never add the new columns to `ReceiveEnabledSelect`: it can stop all inbound mail (see the notes).

## Next actions for 040
1. Settle the open list (owner and link are settled, items 1, 6 and 8 to 13 of the notes); ask uac-r2 (local_94feedd9-4df1-43b0-b64b-8f530ca3626a) about owner and container handling.
2. Build, then tests (`IntakeMailboxStepTests`, `IntakeSenderCapTests`, the guards).
3. One `adversarial-reviewer` pass with the POML path, adr-check, publish size against a fresh master build.
4. PR with Placement Justification; consolidation-r1 (local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f) reviews the `NoThirdDurableHostGuardTests` diff and is told `Services/Intake/**` changes.
5. After merge: remove `wt-intake-040` with the safe script. Then 041, 043, 044 (042 waits for ebilling-r1 task 208).

## Phase 1 close (waits for the owner's two checks as Tony Howe)
1. RQST-0025 shows nothing of the rejected review. 2. A new NDA (`nda-01-bluefin-harbor-mutual3.docx`, NDA review, email updates ON before submitting); follow it to Awaiting approval, Test User 1 approves, then check documents, one bell, one email per transition, one Decision Record, and the non-internal view of decisions.
Then: tell the coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3) and contracts-r2 (local_4b9e6f54-af11-4f41-854e-60f66968649b); close 018 and 029; ONE "Phase 1 closed" message to consolidation-r1 with `notes/phase1-close-063-notes.md` (its item 2 is outdated), and tell specialist-legal-agents.

## Waiting on others or on Phase 1
- **Dev BFF:** build 102 (e25dd1a715, 2026-12-26 02:55Z), rollback 101 (421a7378f5). #4715 and #4721 are merged, not on dev yet.
- **Engine image swap** after check 2 passes: `spaarke-intake-job-dev` from sha256:81b77e8ec6943f2dd352b1ce590fe67890d8d13d893d451d840df2db248822f5 (rollback) to sha256:f2e7beffb2eca63a7689f370429652891b2f840d94de336fee2a3f009688219f. Owner's go in contracts-r2's session, run by the coordinator, no run in flight. Then one synthetic NDA (`Synthetic-NDA-Larkmere-Pellbrook-2.docx`, shared notes folder).
- **063c (consolidation):** AGREE at 19d6c02abd. Merges only after "Phase 1 closed"; a new diff needs a new look unless it is a clean master merge outside Services/Intake and DurableWorkflows/Runner. Then one synthetic NDA before 063d merges.
- **Prompt PR owed, not before check 2:** agreement-edit-plan and -replan plus seed rows. Leave out Model language sentences already stated; the comment says when words were drafted; one comment-only edit for nda.housekeeping; home state only (owner); leave clauses that already meet the fallback unedited (owner, relayed); replan states the no-outside-authority rule. After consolidation task 026 is on master, update the quotes in `src/accelerators/core/shared-references/nda-review-rules.md` and delete the matching baseline entries. Someone else judges the nda-01 output check (this session saw a few expected lines).
- **Docketing harness (task 511, local_864c1c8b-d082-4476-ab70-226d6b6a85c0):** design v2 agreed. Owed by intake after 063c and 063d, with consolidation-r1's agreement: a "nothing to return" path, and an optional unplaced-item list on `IntakeHarnessPersistResult` that ends in Needs triage with one Work Item. Detail in the archived state file.

## Owner-deferred
- A5 cleanup: restore Tony Howe's contact email (original in `notes/handoff-history/current-task-2026-12-12.md`) and decide whether status emails stay on for dev.
- #4346 lands before or with any #3005 fix and before `Create-PlaybookTriggerFields.ps1` runs.
- To mention: quality alert #2866; picklist labels cached per tenant in the first reader's language (not filed); the 2026-12-10 run stuck at Analyse.

No question to the owner is open.

## Working tree
`nda-01-bluefin-harbor-mutual.docx` (shows deleted) and `…mutual3.docx` (untracked) are the owner's test copy: never commit either.
