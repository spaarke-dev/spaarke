# Current Task State

> **Last Updated**: 2026-12-29
> **Format**: CURRENT state only; rewritten at each checkpoint. Older detail of slice 4d and 4e: this file at commit c171998a27, and notes/015-*.md.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`; last merge to master: PR #4876 (314d0cb403, slice 5 of 034; uac-r2 agreed at 2c80acc7e6) |
| **Active** | Task 034 (validation stage and report), FULL. Task 035 is closed (parts 1 and 2 merged). Design: `notes/034-validation-design.md`, ten slices, each its own PR. uac-r2 ruled on U1 to U6 on 2026-12-28: section 9 of the note, which wins over the sections above it. |
| **Next action** | (a) Slices 1 to 6 are on master. Slice 7 (owners and people) is built and committed locally (23ec63f1ca on d566ec6793, not pushed; job tests 1965 passed, 75 skipped; ArchTests with Onboarding 992 passed). Its one Opus review runs (2026-12-29, commit range d566ec6793..23ec63f1ca). Exact next steps: (1) triage the findings (F fixed, K one line in the note), fixes by one Sonnet implementer, scoped re-check; also stop collecting questions as soon as the call limit is passed (OwnerPreviewCheck, PeopleCheck hold all distinct questions first); (2) `git merge --no-edit origin/master`; (3) complete run: copy scratchpad `run-034d.ps1` and `size-034d.ps1` with 034d to 034e and the master commit 8da470be79 replaced by the merged origin/master; (4) push, pull request (rules only, no BFF change, size), `get_status`; (5) full SHA to uac-r2 with review, run and the new caller lines in OnboardingAnswersClientCallerGuardTests; (6) merge after its AGREE at that head, checks green, Router log `UNIT_TESTS: pass`; landed SHA to uac-r2. (b) Owner question below; if yes: a refused or missing `sprk_primarycontact1` to `3` of an organization becomes a warning, the value is left out by a decision-list line, no other lookup changes. (c) Then 8, 9, 10. Before the job is deployed anywhere: a BFF build with 0a8d645cbe is live there. (e) After 034: 042 with 043. The three fallback-team columns on DEV wait for 042 and go with the live step of 049: a fresh read-only dry run then, sent to uac-r2, which asks the owner. (f) Before the first load: `-Verify` and `-VerifyRoles` in one session. A BFF build with #4695 goes to a stamp only after SpaarkeMaster 1.6.0.0 is imported there. |
| **Owed** | PR #4720 (origin rules in `BulkRecordWriter`): agreed and merged (cb4f72af90). The organization's import policy and registry entry (uac-r2 reviews). A MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled, when 4f starts, before any rename of the batch lookup. |
| **Open owner questions** | (1) Asked 2026-12-28, unanswered: if a main contact of a company is refused or missing, import the company without it and list a warning (recommended), or refuse the company too (as built)? (2) Before the first load: the import identity's extra Read, its field security profile (now with the two IP dates, task 070), and CREATE only on the communication's access record. |

## State

- **Last complete run, at 3e652a9b06 (PR #4876):** ArchTests 5089, BFF 89370, job 1877 (75 skipped), Spe 431, BFF integration 428, control plane 5655; 3 time-outs under load, their classes passed alone and CI was green. At the merged head 2c80acc7e6: job 1919, ArchTests 5089. Package 45.967 MB, master the same.
- **Owner decisions of 2026-12-28:** D-ON-28 (an import may update a record matched by name or email; rules in the 034 note, section 9, O2) and D-ON-29 (IP rights carry their renewal values; conditions in POML 070). Both agreed with uac-r2.
- **Release:** build 109 for DEV (edbca08cb3) was agreed for our part. Back to 108 is safe while the fallback-team columns are not on DEV and no batch exists; after that the coordinator asks us first. Tell it when 049's live step is planned.
- **Slice 3, choices to keep:** creates and updates are null until a `dedupe` check is registered; the first owner call reports under `ownerAnswers`; guests are asked about again in `UnresolvedUsersCheck`; no real batch can become Validated until slices 4 to 8 are built
- **Before the first load:** the gates in POML 037 (origin rules, filing under an IP right, Restrict on delete, secured batch lookup). Each live DEV step goes to uac-r2 first with the merged SHA, the dry-run list and the exact members; uac-r2 asks the owner.
- **IP rights (4f, 070), agreed 2026-12-29 with uac-r2 and ip-module-r1:** parents load first, one level per call, the parent set on create; the second pass sets the family's first filing only. The conditions stand in the shared notes folder, file `onboarding-4f-ip-nine-columns-PRIVATE.md`; uac-r2's terms for slice 5 and 10 in `onboarding-034-slice5-uac-r2-PRIVATE.md`. Neither goes into git.
- **Slice 4f:** send uac-r2 the email-document shape first; `DocumentLinkFields` must gain the two IP links; the IP tables' batch lookup is `sprk_importbatchid`, elsewhere `sprk_importbatch`. Judge every `not-a-consumer` line that names slice 4f again (`IpWizardRunCompletionJobHandler`, `OdpPollerJob`: it watches rights by office and type, so migrated ones too).
- **Schema in an environment:** nothing may rely on the new columns until SpaarkeMaster 1.6.0.0 is imported there (release owner: provisioning-r1).
- **SpaarkeMaster after 1.6.0.0:** 049's export (`sprk_loadedby` and the rest are not in the source yet) and Restrict on delete go into ONE later version, so a stamp needs one import (provisioning-r1, 2026-12-26). No customer batch is loaded before that version is imported.
- **Still to write:** 012's Don't Monitor section (with 043 and 041).
- **Owner's go still needed for:** 049's live step (after 042 and 031 on DEV), 047 what-if and deploy, the roles of 021, the app role `Onboarding.OwnerAnswers`, every further DEV change.
- Pester runs in pwsh with 3.4.0. ArchTests take turns on this PC.

## Open PRs / owner gates
- **PR #4312** (ADR-002 WP-1/3/7 amendment): merged to master at dbbe6ea0d4 (2026-12-15).
- Owner-gated:
  - the 002 push to SPAARKE-DATA-CLI;
  - the 003/004 DEV runs;
  - PR #3963;
  - the 036 approver role on DEV;
  - field-security profile grants for five sprk_importbatch columns before ship (tasks 022, 036). Source fix MERGED: #4389 via PR #4394 (master d2db8f778d, 2026-12-20): reader 4/0/0 + writer 4/4/4 rows in SpaarkeMaster, guarded by ScriptSecuredColumnsSourceGuardTests. The DEV grant stays an owner gate.

## Follow-ups to report
- #4266 (filed): the duplicate-id create fault is logged as Error.
- scripts/README.md (in PR #3963) still says eight landing tables.
- The 062 resync must cover the batch's projects, contacts and invoices too.
- The InvoiceAttachmentClassification producer (intake task 042) must not queue batch rows.
- The ADR-002 PR #4312 cites the contract note, which arrives with this branch.

## Standing rules (from the owner)
- Agents never commit, stash, checkout or create worktrees; the main session commits. Every live change needs the owner's OK. **Merges (owner, 2026-12-23, typed here):** this project's PRs are merged without asking each time, once checks and test logs are clean and uac-r2 has agreed any access change at that head. Deploys, DEV changes, roles and settings still need the owner's go.
- Use Remove-WorktreeSafe.ps1 only.
- Agents' break-and-restore test proofs once left a broken edit in THIS worktree (2026-12-15, RagIndexingJobHandlerTests.cs; restored). Check `git status` here before merging.
