# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-31, 20:48Z.
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Follow-ups after the merge to master (PR #4888, 973580ff5c); functional test on DEV |
| **Step** | On master since: #4900 to #4937, #4946, #4954, #4979, #4983, #4990, #5003 (e81be54b7c), #5019 (5fc1b3e6f5), #5031 (c3f30e53a5), #5018 (d48d37724b, 038b), #5024 (bd57b61692, after-create step), #5050 (c11d2e554c, follow-up job for renewals), #5052 (bef8b7971d, Support User account in the readers check), #5062 (cadad5d875, caller answers), #5079 (1e05f1f5cc, script tests in two parts). #5089 (205ee0c960, first filing right), #5100 (a6011ea88e, conflict after our own write). Look on DEV build 124 passed and cleaned up. Open: none |
| **Next Action** | 1. **Fact `priorityClaim`** (PRIVATE notes `ip-priority-claim-contract-draft-2026-12-31.md` and `ip-priority-claim-build-plan-2026-12-31.md`, last sections win). PR A, the column `sprk_priorityclaim`: PR #5111 MERGED 2026-12-31, master 5a012a87f436627916c364e7dabb1730c68dd7d0. Dry run of the merged script on DEV done (one new column); uac-r2 has no objection. OPEN OWNER QUESTION: may the field be added to `sprk_ipright` on DEV? On the yes: write to the Release coordinator, wait for the 20 minutes, `pwsh scripts/Set-IpRecordSchema.ps1 -Apply`, then `-Verify`, both outputs to the private notes folder and the exit codes to uac-r2; stop if anything else than this one column changes. Same slot or later: the postponed short look (plan in the private `ip-dev-check-build-112.md`), when the owner is signed in to the Browser pane with their own account (Test User 1 now; ebilling-r1 lets us go first). PR B, the fact: an agent builds it in `C:\wt\ipfact`, branch `ip-r1/priority-claim-fact` (brief and conditions in the private notes `ip-priority-claim-fact-brief-*` and `ip-priority-claim-build-plan-*`), its test runs are going. Then: my check, one Opus pass, complete run, PR, IpFactPageReader part to task 414, full SHA to uac-r2. Merged only after the column is on DEV; rules task 414 (c2c, `IpFactPageReader`) reads the same facts, whoever lands second adapts (private build plan, last section). Then DEF-70 (#4969), DEF-74 (#5112), then the lock A3. 4. Slice A of the lapse design: contract text first. 5. DEF-66: contract text and the payment condition first; its capability waits for rules' 405o. |
| **Work branch** | `work/spaarke-ip-module-r1`. **Never rebase or force-push** |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. PRIVATE; in each note the later sections win |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes |
| **Owner's go** | "merge when completed and then continue with next work items" (2026-12-29): master only. Deploys and live steps each need a go. Own marked test records on DEV need none |

## In work

| Worktree | Branch | What | After the report |
|---|---|---|---|
| `C:\wt\ipconf` | `ip-r1/priority-claim-column` | PR A (#5111) merged, worktree removed | gone |

`C:\wt\ipsrc` has an uncommitted edit of an old branch: look at it before removing. `C:\wt\ipzone` is an unusable partial checkout.

## Order of the next items
0. DEF-68 and DEF-69 (both landed) and the lock A3 come before moving a right to another family is offered anywhere; then A4. DEF-70 (#4969), DEF-71 (#4980).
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
- All release conditions: `notes/release-order.md`. DEV runs build 122 (5b3e41f0cd) since 2026-12-31 08:10Z; 123 (74fdbe80a6) follows, without IP changes. Build 111 stays closed.
- 038b is applied on DEV. The functional test (119/120) and the looks on 121 and 122 are done and accepted by uac-r2; all ten IP tables are empty again (private note `ip-dev-check-build-112.md`, facts in `ip-facts-build-121/122.json`).
- Both locks (base dates; type and parent) are set on DEV. Below this code DEV needs `-Revert` of both first.
- Job type 10 is on DEV. Every other environment needs `Set-IpFactsChangedJobType.ps1 -Verify` before the first build with this code. The PCT setting and its job go on together.
- The buttons of the seven tables are imported but not shown yet; the owner runs "Regenerate ribbon metadata" (the coordinator tells the owner).
- First person with an IP role on DEV: only after the renewal grant and the lock targets; uac-r2 asks for each live step.
- Bundles to rebuild later: `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_spaarkeai`, IP Administration page, PCF FormWizardHost, `sprk_ipright_form.js`.
- Hand close was never run in a browser or against a real BFF; reinstatement form: one run against a real BFF on DEV first.

## Open owner questions
None from us now. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7); OQ-5 with 064c-3.

## Working rules
- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`, the Rules, Onboarding and ControlPlane test projects, size; UI tests when client code changes; Pester when scripts change. `*LiveTests`, LoadTests and NightlyTests are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- CI runs the complete ArchTests in three parts (about 12 minutes); the local run stays part of a complete run.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).
