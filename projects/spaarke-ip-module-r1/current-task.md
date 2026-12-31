# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-31, 00:20Z.
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Follow-ups after the merge to master (PR #4888, 973580ff5c); functional test on DEV |
| **Step** | On master since: #4900 to #4937, #4946, #4954, #4979, #4983, #4990, #5003 (e81be54b7c), #5019 (5fc1b3e6f5), #5031 (c3f30e53a5). Open, all agreed: #5018 (038b), #5024 (after-create step), #5050 (follow-up job for renewals) |
| **Next Action** | 1. **Merge each PR when its complete online run on the exact head is clean** (Router, unit-test verdict, three ArchTests parts read from the logs with 0 failed and 0 skipped; both reviewers accept the online run, no local ArchTests needed; pin the merge to the head): **#5018** at 5b412e7ca4 (local ControlPlane 5,665/0, Pester 98/0; PR text still says 5,664 and "the complete run follows"; new head, numbers and SHA to provisioning-r1, SHA to uac-r2). **#5024** at 18d71059c1 (size 46.676 MB, master 46.673; SHA with numbers to uac-r2, messaging-r4 for #5023, ontology-r1, rre-414, data-onboarding-r1). **#5050** at fa4b0287bc (size 46.674 MB; SHA to uac-r2 and rules-engine-r1, which adds the job to the remarks of `IpRenewalsOptions.cs`). A conflict in `projects/` notes only: keep both sides, compare with master, merge, send uac-r2 the SHA; any other conflict goes back to the reviewers. 2. **DEV:** build 118 passed its watch, DEV is free. The owner's yes in THIS session for the IP owner team and its role is asked and open; after it: tell the coordinator, dry run again from `C:\tmp\ip038b-c57f3221a1`, `-Apply` (private notes `ip-dev-check-build-112.md`, `038b-dev-dry-runs-2026-12-30.md`), then the DEV test. 3. **Slice "caller answers"** (`C:\wt\ipcall`, `ip-r1/caller-answers`): an implementer routes five caller questions through one shared class; then one Opus review, PR, SHA to uac-r2. 4. Rules 414's follow-up PR (required record filter) sends its SHA with the IP diff before it merges. 5. Then DEF-69, the family lock (A3), DEF-66, DEF-70, DEF-71 (without `MoveOnAsync`, done in #5050) |
| **Work branch** | `work/spaarke-ip-module-r1`. **Never rebase or force-push** |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. PRIVATE; in each note the later sections win |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes |
| **Owner's go** | "merge when completed and then continue with next work items" (2026-12-29): master only. Deploys and live steps each need a go. Own marked test records on DEV need none |

## In work

| Worktree | Branch | What | After the report |
|---|---|---|---|
| `C:\wt\iptype` | `ip-r1/facts-job-for-renewals` (fa4b0287bc, #5050) | The follow-up job also runs for the renewals setting; reviewed and agreed | Next Action 1 |
| `C:\wt\ipcall` | `ip-r1/caller-answers` (local) | A question about the caller without an answer is a fault, at five callers | Next Action 3 |
| `C:\wt\ipmerge` | `ip-r1/after-create-stamp` (18d71059c1, #5024) | A row created directly runs the after-create step (#4948); all agreements are in | Next Action 1 |
| `C:\wt\ipstamp` | `ip-r1/owner-team-provisioning` (5b412e7ca4, #5018) | 038b, the IP owner team; all agreements are in | Next Action 1 and 2 |

`C:\wt\ipsrc` has an uncommitted edit of an old branch: look at it before removing. `C:\wt\ipzone` is an unusable partial checkout.

## Order of the next items
0. **038b** and the DEV test: Next Action 1 and 2. Every ordinary IP create needs the team and role it provisions, so the DEV test and the ACME cut wait for it. Never make the team by hand.
0a. Choose a family's first filing right (DEF-69, #4958). DEF-68, DEF-69 and the lock A3 come before moving a right to another family is offered anywhere. DEF-70 (#4969), DEF-71 (#4980).
1. DEF-66 (#4925), change the decision on a renewal period: agreed by uac-r2 and rules-engine-r1 (`ip-change-renewal-decision-shape-2026-12-29.md`). May start now; its routes use the question object of DEF-67. The payment condition of 064c-4 and the contract text to rules-engine-r1 come first.
2. Forms, views and menus that exist on DEV only go into the SpaarkeMaster source, with the next IP change.
3. Entering a deleted creating Action again: `ip-second-creating-action.md`, last sections. Before uac-r2's delete route.
4. Registration, publication and design numbers with the grant and registration dates and the priority statement: `ip-registration-number-task-2026-12-28.md` (PRIVATE until rre-408b says 511 is through; then file it).
5. Slice A of the lapse design (with DEF-64, #4860), contract text first: end of `lapse-ip-answer-two-writes-2026-12-25.md`; binding notes `405ah-*`. Then routine close and reopen, chain, leases, delete entry, raise, dialog, answer route.
6. IpRenewalRow lock with the role lines for sprk_iprenewal and the two-way guard (DEF-51); 064c-2 with the shared check of renewal values (`ip-onboarding-renewal-values-2026-12-28.md`; tell data-onboarding-r1 its name); 064c-3; 064c-5.
7. Administrators' list step 2: own design, to uac-r2 and rules-engine-r1 first.
8. DEF-61 (#4728) before customers: `def61-read-conditions.md`. Then DEF-55 + 56 + 65; DEF-46 A to D; 064b, 064d, 064e; DEF-57; DEF-40 rest; DEF-41, 43, 44, 48 to 53; DEF-26 sweep; DEF-63; page 043; task 031 (ask uac-r2 for the reasons of its two conditions first); #4023 before customers. On hold: 064f, 064g-2.

Order on master agreed with rules-engine-r1 and task 414: the renewal facts slice (landed), 405ap S3 (landed, 8cbaf35210), 414's pure move (its final list comes to us first), then the rest. The priority claim fact and slice A wait for the move.

## DEV and releases
- All release conditions: `notes/release-order.md`. DEV runs build 115 (0a3b89d1bf) since 2026-12-30 17:43Z, without IP changes against 114. Build 116 (e81be54b7c, with #5003) is planned; AGREE given; no right before its watch ended; pages `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_ipadministration` from build 112. No IP right exists there yet; the first one closes the way back to 111.
- The functional test (private note `ip-dev-check-build-112.md`, last section) is paused at step 3: the first create was refused as designed (409, IP owner team), nothing stored. The owner is signed in in the Browser pane. It goes on after 038b is applied on DEV, with a matter of a customer unit; message the coordinator again before the first right.
- Both locks (base dates; type and parent) are asked from the owner by uac-r2; my advice: after the functional test, then the writing steps again. Below this code DEV needs `-Revert` of both first.
- Job type 10 is on DEV. Every other environment needs `Set-IpFactsChangedJobType.ps1 -Verify` before the first build with this code. The PCT setting and its job go on together.
- The buttons of the seven tables are imported but not shown yet; the owner runs "Regenerate ribbon metadata" (the coordinator tells the owner).
- First person with an IP role on DEV: only after the renewal grant and the lock targets; uac-r2 asks for each live step.
- Bundles to rebuild later: `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_spaarkeai`, IP Administration page, PCF FormWizardHost, `sprk_ipright_form.js`.
- Hand close was never run in a browser or against a real BFF; reinstatement form: one run against a real BFF on DEV first.

## Open owner questions
None from us now; the go for 038b on DEV comes after its dry run. In uac-r2's session: when to set the two locks. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7); OQ-5 with 064c-3.

## Working rules
- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`, the Rules, Onboarding and ControlPlane test projects, size; UI tests when client code changes; Pester when scripts change. `*LiveTests`, LoadTests and NightlyTests are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- CI runs the complete ArchTests in three parts (about 12 minutes); the local run stays part of a complete run.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).
