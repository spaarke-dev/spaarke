# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-29, night (master merged in as af12defdf8; four slices in work).
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Follow-ups after the merge to master (PR #4888, 973580ff5c) |
| **Step** | On master since: #4900, #4906, #4907, #4911, #4912, #4914, #4918 (fc88693685), #4930 (12659ed492). No PR of ours is open. Four slices are being built or tested, see "In work" |
| **Next Action** | Read the agents' reports as they come. First the renewal facts slice (others wait for it): scoped check of f634221b76 against c469f1bab9, merge master, complete run, PR, full SHA to uac-r2 |
| **Work branch** | `work/spaarke-ip-module-r1`. **Never rebase or force-push** |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. PRIVATE; in each note the later sections win |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes |
| **Owner's go** | "merge when completed and then continue with next work items" (2026-12-29): master only. Deploys and live steps each need a go |

## In work

| Worktree | Branch | What | After the report |
|---|---|---|---|
| `C:\wt\ipfacts` | `ip-r1/renewal-facts-rights` (f634221b76) | Renewal facts follow the caller's rights on the renewal rows | As above. Landed SHA to rules-engine-r1, task 414 and rre-408b |
| `C:\wt\ipstamp` | `ip-r1/stamp-on-version` (b87c896c70 + edits) | A stamp is written only on the row version it was planned from (D1) | Scoped check, merge master, complete run, PR, SHA to uac-r2 with the answer on rows created during a re-file and the guard entry. Then D2 (`uac-r2-stamp-write-and-renewal-rows-2026-12-29.md`, final ruling) |
| `C:\wt\iptype` | `ip-r1/family-by-application` (f5ff0a0e97) | The application writes the family change (A1) | TWO Opus passes (owner, access), complete run, PR, SHA to uac-r2. Then the follow-up job slice, the lock (A3), A4 (`ip-family-change-and-parent-loop-2026-12-29.md` and uac-r2's answer) |
| `C:\wt\iptypes` | `ip-r1/party-list-reads` (ca73f91117 + edits) | List reads of `Set-IpPartySchema.ps1` pass only on a returned list | Read the diff, merge master, PR, SHA to uac-r2. Lands before any `-ApplyRoles` |

`C:\wt\ipmerge` is free. `C:\wt\ipsrc` has an uncommitted edit of an old branch: look at it before removing. `C:\wt\ipzone` is an unusable partial checkout.

## Order of the next items
1. DEF-66 (#4925), change the decision on a renewal period: agreed by uac-r2 and rules-engine-r1 (`ip-change-renewal-decision-shape-2026-12-29.md`). After the renewal facts slice has landed. The payment condition of 064c-4 and the contract text to rules-engine-r1 come first.
2. Forms, views and menus that exist on DEV only go into the SpaarkeMaster source, with the next IP change.
3. Entering a deleted creating Action again: `ip-second-creating-action.md`, last sections. Before uac-r2's delete route.
4. Registration, publication and design numbers with the grant and registration dates and the priority statement: `ip-registration-number-task-2026-12-28.md` (PRIVATE until rre-408b says 511 is through; then file it).
5. Slice A of the lapse design (with DEF-64, #4860), contract text first: end of `lapse-ip-answer-two-writes-2026-12-25.md`; binding notes `405ah-*`. Then routine close and reopen, chain, leases, delete entry, raise, dialog, answer route.
6. IpRenewalRow lock with the role lines for sprk_iprenewal and the two-way guard (DEF-51); 064c-2 with the shared check of renewal values (`ip-onboarding-renewal-values-2026-12-28.md`; tell data-onboarding-r1 its name); 064c-3; 064c-5.
7. Administrators' list step 2: own design, to uac-r2 and rules-engine-r1 first.
8. DEF-61 (#4728) before customers: `def61-read-conditions.md`. Then DEF-55 + 56 + 65; DEF-46 A to D; 064b, 064d, 064e; DEF-57; DEF-40 rest; DEF-41, 43, 44, 48 to 53; DEF-26 sweep; DEF-63; page 043; task 031 (ask uac-r2 for the reasons of its two conditions first); #4023 before customers. On hold: 064f, 064g-2.

Order on master agreed with rules-engine-r1 and task 414: the renewal facts slice, 405ap S3, 414's pure move (its final list comes to us first), then the rest. The priority claim fact and slice A wait for the move.

## DEV and releases
- All release conditions: `notes/release-order.md`. DEV runs build 111 (a8c6a2a492), without the IP merge.
- Told the Release coordinator 2026-12-29: a Console from master goes out in the same window as the next server build, not before; pages `sprk_createiprightwizard` and `sprk_iprightactions` likewise.
- For the first DEV build with this code we owe the coordinator: the read-only count of creating Actions at an old id for that moment (0, else stop and ask the owner), the list of pages and Console parts, the safe rollback builds (with rules-engine-r1).
- Job type 10 is on DEV. Every other environment needs `Set-IpFactsChangedJobType.ps1 -Verify` before the first build with this code. The PCT setting and its job go on together.
- The buttons of the seven tables are imported but not shown yet; the owner runs "Regenerate ribbon metadata" (the coordinator tells the owner).
- First person with an IP role on DEV: only after the renewal grant and the lock targets; uac-r2 asks for each live step.
- Bundles to rebuild later: `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_spaarkeai`, IP Administration page, PCF FormWizardHost, `sprk_ipright_form.js`.
- Hand close was never run in a browser or against a real BFF; reinstatement form: one run against a real BFF on DEV first.

## Open owner questions
None open. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7); OQ-5 with 064c-3.

## Working rules
- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`, the Rules, Onboarding and ControlPlane test projects, size; UI tests when client code changes; Pester when scripts change. `*LiveTests`, LoadTests and NightlyTests are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).
