# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-30, 10:00Z (DEV build 113 live and free for our test; four slices in work).
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Follow-ups after the merge to master (PR #4888, 973580ff5c); functional test on DEV |
| **Step** | On master since: #4900 to #4937, #4946 (a99d53976f, stamps on the row version), #4954 (4590f9232d, renewal facts). No PR of ours is open |
| **Next Action** | Read the runs and agents of the table below as they report. When the owner says the browser is signed in: run `ip-dev-check-build-112.md` (shared notes, last section: names "TEST IP 113", step 14 re-file) on build 113; message the Release coordinator right before the first right and at the end, results per step to it and provisioning-r1. Until then create nothing |
| **Work branch** | `work/spaarke-ip-module-r1`. **Never rebase or force-push** |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. PRIVATE; in each note the later sections win |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes |
| **Owner's go** | "merge when completed and then continue with next work items" (2026-12-29): master only. Deploys and live steps each need a go. Own marked test records on DEV need none |

## In work

| Worktree | Branch | What | After the report |
|---|---|---|---|
| `C:\wt\ipmerge` | `ip-r1/renewal-row-stamp` (87b51545d7) | Renewal rows follow their right's family (D2) | Review done, no fix-now finding. Complete run started 09:31Z (logs `/tmp/d2-*.log`), ArchTests after it (`/tmp/d2-arch.log`; `IpRenewalPeriodWriterCallerGuardTests` had failed once and was corrected). Then size (`size41.ps1`, new SHAs and folder), PR, full SHA to uac-r2: name the change in `NotificationRecipientAccess.cs` (a notice naming a renewal stays refused, also through a parent or a second named record, test that fails without it) |
| `C:\wt\iptype` | `ip-r1/family-by-application` (cd943e9b36, master merged in) | The application writes the family change (A1) | Last fix round being built (ask the row on every fault; base-date change without a change request; unreadable rights answers). Then a scoped check of that diff, complete run with ArchTests, size, PR, SHA to uac-r2. Then the follow-up job slice, the lock (A3), A4 |
| `C:\wt\ipfacts` | `ip-r1/renewal-routes-rights` (from 4590f9232d) | Renewal routes follow the caller's rights (DEF-67, #4943) | One Opus pass, complete run, PR, SHA to uac-r2 |
| `C:\wt\iptypes` | `ip-r1/filing-type-writers-check` (ed3e442f7a + fixes) | Lock script: who may write filing types; token lifetime | Being built: group teams, administrator by template id, two sources that must agree, cut lists, the same gaps in the other person checks. Then scoped check, PR, SHA to uac-r2 |
| `C:\wt\ipstamp` | landed | free | |

`C:\wt\ipsrc` has an uncommitted edit of an old branch: look at it before removing. `C:\wt\ipzone` is an unusable partial checkout.

## Order of the next items
0. Six direct writers run the step after the create (DEF-68, #4948), after D2; choose a family's first filing right (DEF-69, #4958, conditions at the end of `uac-r2-ip-family-and-loop-answer-2026-12-29.md`). Both, and the lock A3, before moving a right to another family is offered anywhere. DEF-70 (#4969): reconciliation job skips tables that are not installed and says "writes are off".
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
- All release conditions: `notes/release-order.md`. DEV runs build 113 (2e60f20634) since 2026-12-30 08:33Z, with the IP module, #4946 and #4954; pages `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_ipadministration` from build 112. No IP right exists there yet; the first one closes the way back to 111.
- The functional test waits for the owner's sign-in in the app's Browser pane; its result decides about the ACME cut.
- Both locks (base dates; type and parent) are asked from the owner by uac-r2; my advice: after the functional test, then the writing steps again. Below this code DEV needs `-Revert` of both first.
- Job type 10 is on DEV. Every other environment needs `Set-IpFactsChangedJobType.ps1 -Verify` before the first build with this code. The PCT setting and its job go on together.
- The buttons of the seven tables are imported but not shown yet; the owner runs "Regenerate ribbon metadata" (the coordinator tells the owner).
- First person with an IP role on DEV: only after the renewal grant and the lock targets; uac-r2 asks for each live step.
- Bundles to rebuild later: `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_spaarkeai`, IP Administration page, PCF FormWizardHost, `sprk_ipright_form.js`.
- Hand close was never run in a browser or against a real BFF; reinstatement form: one run against a real BFF on DEV first.

## Open owner questions
Sign-in to DEV in the Browser pane (asked). In uac-r2's session: when to set the two locks. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7); OQ-5 with 064c-3.

## Working rules
- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`, the Rules, Onboarding and ControlPlane test projects, size; UI tests when client code changes; Pester when scripts change. `*LiveTests`, LoadTests and NightlyTests are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).
