# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2027-01-02, 15:05Z.
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Follow-ups after the merge to master (PR #4888, 973580ff5c); functional test on DEV |
| **Step** | On master since: #4900 to #4937, #4946, #4954, #4979, #4983, #4990, #5003 (e81be54b7c), #5019 (5fc1b3e6f5), #5031 (c3f30e53a5), #5018 (d48d37724b, 038b), #5024 (bd57b61692, after-create step), #5050 (c11d2e554c, follow-up job for renewals), #5052 (bef8b7971d, Support User account in the readers check), #5062 (cadad5d875, caller answers), #5079 (1e05f1f5cc, script tests in two parts). #5089 (205ee0c960, first filing right), #5100 (a6011ea88e, conflict after our own write). Look on DEV build 124 passed and cleaned up. #5137 (308ee96cd4, fact priorityClaim), #5149 (16b451d140), #5160 (1d57543b58), #5166 (ed766b2f0f), #5170 (5dd8bd0ff8), #5175 (ad79acde55). Open: none |
| **Next Action** | 1. DEF-78 is on master (PR #5170, 5dd8bd0ff8); its lock on DEV is uac-r2's run on the owner's own go, after our look on DEV. DEF-79 is on master (PR #5175, ad79acde55), not in build 128; the rules engine's part follows it. Documents on master (PR #5176, 19bd2e8637). In work: DEF-66 (#4925), agreed by uac-r2 and rules-engine-r1 on 2027-01-01 (`def66-contract-text-2027-01-01.md`, `def66-build-brief-2027-01-01.md`, `def66-hand-close-payment-text-2027-01-01.md` in the shared notes; last blocks win). Worktree `C:\wt\ipdecide`, branch `ip-r1/renewal-decision-change`. PR #5208 landed (1cfb9b5319), SHA sent to uac-r2 and rules-engine-r1; switched off. Button slice landed: PR #5213 (9c9fd07a15), SHA sent to both; not imported anywhere. Payment rule of the standing decision landed: PR #5214 (71096bde96), SHA sent. Next slice: its contract text is agreed by rules-engine-r1 and uac-r2 (private note and build brief of 2027-01-02); PR #5215 merged (9393f5759b). PR #5220 merged (894cc93d3d, #4860). PR #5221 merged (0d89b4ae54, #5101). PR #5236 OPEN: routine close and reopening with a Decision Record, `C:\wt\ipclose`, branch `ip-r1/routine-close-record`, head fa6a466934; running: agent `revclose` (Opus review), size measurement (output of /tmp/psizec.ps1), online run. EXACT NEXT ACTION: take over the review's findings, fix, put size and ArchTests numbers into the PR (/tmp/prc.md: SIZE, TESTS), then full SHA to uac-r2 (name: re-sending a closed right's own state with approval columns is now 400; an import may land a closed right without a record) and to ontology-r1; merge pinned on a green run; SHA to both. Then the chain slice (shape to uac-r2: raises at both steps of Closed to Planned to active, leases, delete entry). rules-engine-r1: gateway date is on master (3729c25eb4), `LastPayableDateAtStageAsync` (d3f4340d0f) has my yes and goes to uac-r2. Slice B's code waits for rules-engine-r1's gateway change and its second date question. PRs that change `Services/Signals/**` also go to ontology-r1 before the merge, with the head (asked 2027-01-02; this slice is one). After it: slice A of the lapse design (contract text first). TakesDecisionChange stays false; rules-engine-r1 sends S2c-2's SHA and its gateway diff. Agreements: end of the private build brief. Docs changes of 2027-01-02 on this branch go to master with the next PR. Dev build 129 is live; the short look waits for the owner's sign-in. Then slice A's contract text (405ah). 2. Short look on DEV (plan in the private `ip-dev-check-build-112.md`): build 128 (5dd8bd0ff8) is live since 12:29:52Z, watch passed; when the owner is signed in to the Browser pane with their own account (Test User 1 now). 3. Slice A of the lapse design: contract text first. 4. DEF-66: contract text and the payment condition first; its capability waits for rules' 405o. Done 2026-12-31: `sprk_priorityclaim` is on DEV (-Apply and -Verify exit 0) and the fact `priorityClaim` is on master (PR #5137, 308ee96cd4, contract 1.14.0), not deployed. No open owner question on it. |
| **Work branch** | `work/spaarke-ip-module-r1`. **Never rebase or force-push** |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. PRIVATE; in each note the later sections win |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes |
| **Owner's go** | "merge when completed and then continue with next work items" (2026-12-29): master only. Deploys and live steps each need a go. Own marked test records on DEV need none |

## In work

| Worktree | Branch | What | After the report |
|---|---|---|---|

`C:\wt\ipsrc` has an uncommitted edit of an old branch: look at it before removing. `C:\wt\ipzone` is an unusable partial checkout.

## Order of the next items
0. DEF-68 and DEF-69 (both landed) and the lock A3 come before moving a right to another family is offered anywhere; then A4. DEF-70 (#4969), DEF-71 (#4980).
1. DEF-66 (#4925), change the decision on a renewal period: agreed by uac-r2 and rules-engine-r1 (`ip-change-renewal-decision-shape-2026-12-29.md`). May start now; its routes use the question object of DEF-67. The payment condition of 064c-4 and the contract text to rules-engine-r1 come first.
2. Forms, views and menus that exist on DEV only go into the SpaarkeMaster source, with the next IP change.
3. Entering a deleted creating Action again: `ip-second-creating-action.md`, last sections. Before uac-r2's delete route.
4. Registration, publication and design numbers with the grant and registration dates and the priority statement: later item, see the shared notes.
5. Slice A of the lapse design (with DEF-64, #4860), contract text first: end of `lapse-ip-answer-two-writes-2026-12-25.md`; binding notes `405ah-*`. Then routine close and reopen, chain, leases, delete entry, raise, dialog, answer route.
6. IpRenewalRow lock with the role lines for sprk_iprenewal and the two-way guard (DEF-51); 064c-2 with the shared check of renewal values (`ip-onboarding-renewal-values-2026-12-28.md`; tell data-onboarding-r1 its name); 064c-3; 064c-5.
7. Administrators' list step 2: own design, to uac-r2 and rules-engine-r1 first.
8. DEF-61 (#4728) before customers: `def61-read-conditions.md`. Then DEF-55 + 56 + 65; DEF-46 A to D; 064b, 064d, 064e; DEF-57; DEF-40 rest; DEF-41, 43, 44, 48 to 53; DEF-26 sweep; DEF-63; page 043; task 031 (to uac-r2 first); #4023 before customers. On hold: 064f, 064g-2.

Order on master agreed with rules-engine-r1 and task 414: the renewal facts slice (landed), 405ap S3 (landed, 8cbaf35210), 414's pure move (its final list comes to us first), then the rest. The priority claim fact and slice A wait for the move.

## DEV and releases
- All release conditions: `notes/release-order.md`. DEV runs build 128 (5dd8bd0ff8) since 2027-01-01 12:29Z, with #5137, #5149, #5160, #5166 and #5170; #5175 comes with the next one. Build 111 stays closed.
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
