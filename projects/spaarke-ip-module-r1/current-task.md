# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-30, 15:45Z.
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Follow-ups after the merge to master (PR #4888, 973580ff5c); functional test on DEV |
| **Step** | On master since: #4900 to #4937, #4946, #4954, #4979, #4983 (fdd9ca884b). Open: #4990 (lock script, group teams; uac-r2 AGREE at 89a574ba40) |
| **Next Action** | 1. #4990: when the complete ArchTests run (`/tmp/l4-arch.log`) is clean and Router says pass: read the logs (`/tmp/joblogs.sh`), merge pinned to 89a574ba408707681b4f96500b4dc6f85a193d6f, landed SHA to uac-r2. 2. Family slice: ArchTests, size, PR, SHA to uac-r2. 3. Report of the renewal routes agent and of the DEF-68 review. 4. Rebuild 038b on the newest master (below) |
| **Work branch** | `work/spaarke-ip-module-r1`. **Never rebase or force-push** |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. PRIVATE; in each note the later sections win |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes |
| **Owner's go** | "merge when completed and then continue with next work items" (2026-12-29): master only. Deploys and live steps each need a go. Own marked test records on DEV need none |

## In work

| Worktree | Branch | What | After the report |
|---|---|---|---|
| `C:\wt\iptypes` | `ip-r1/lock-script-group-teams` (89a574ba40, PR #4990) | Three checks uac-r2 asked for, due before either lock is set outside DEV | See Next Action 1 |
| `C:\wt\iptype` | `ip-r1/family-by-application` (8b376b5061, clean, local only) | The application writes the family change (A1); the three small fixes are in, diff read | Complete run done: BFF unit 95,647 passed, 2 time-outs whose classes pass alone (10/10); Core 64, Cli 298, Migration 342, Rules 3,805, Scheduling 95, Spe 431, BFF integration 424, Rules.Job 34, Onboarding 2,532, ControlPlane 5,656. Left: complete ArchTests, size (`size42.ps1`), PR, SHA to uac-r2 with the known limits. Then the follow-up job slice, the lock (A3), A4 |
| `C:\wt\ipfacts` | `ip-r1/renewal-routes-rights` | Renewal routes follow the caller's rights (DEF-67, #4943) | An implementer makes the review's fixes (report not in yet). Then read the diff, complete run, size, PR, SHA to uac-r2 |
| `C:\wt\ipmerge` | `ip-r1/after-create-stamp` (2e064149d8, clean, local only) | DEF-68 (#4948): a row created directly runs the after-create step | One Opus review is running. Then fixes, complete run, size, PR (name in it: route budget communication-send 12 to 13; the first stamp of a Signal, #1872). Diff at the final head to uac-r2, ontology-r1 (DecisionRecordWriter, SignalWriter) and messaging-r4 (CommunicationService) BEFORE the merge; tell rre-414 and data-onboarding-r1. To raise: incoming mail (messaging-r4) and sprk_analysis creates don't run the step |
| `C:\wt\ipstamp` | landed | remove it with the safe script | |

`C:\wt\ipsrc` has an uncommitted edit of an old branch: look at it before removing. `C:\wt\ipzone` is an unusable partial checkout.

## Order of the next items
0. **038b, IP owner team provisioning, rebuilt on the newest master** (the old local branch `ip-r1/task-038b` is about 4,500 commits behind; `tasks/038-ip-owner-team.poml` constraints, `notes/task-038-notes.md`). Every ordinary IP create needs the team and role it provisions, so the DEV test and the ACME cut wait for it. Asked provisioning-r1 (release with all 10 IP tables? conditions? H7c version?). Order: diff to provisioning-r1 and uac-r2, dry run on DEV, the owner's go, apply, test again. Never make the team by hand.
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
- All release conditions: `notes/release-order.md`. DEV runs build 114 (cd08965c20) since 2026-12-30 14:05Z, with #4979; pages `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_ipadministration` from build 112. No IP right exists there yet; the first one closes the way back to 111.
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
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).
