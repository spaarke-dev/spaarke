# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-29, later (review points of 064c-4 fixed; both build agents of `IpRightTypeAndParent` still running).
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | (1) Lock target `IpRightTypeAndParent`; (2) 064c-4 beside it |
| **Step** | (1) Two build agents run: server `C:\wt\iptype` (`ip-r1/type-and-parent-lock`), script and role files `C:\wt\iptypes` (`ip-r1/type-and-parent-lock-script`); both from f9013abbe1, local. All parts agreed (private note, sections 6 to 10). (2) Our part is 15805136d54781002a0c70bcea34363715230638 on `ip-r1/064c4-numbered-levels` (`C:\wt\ipeurev`, LOCAL ONLY): five review points plus the scope read in W3; BFF tests of IP and rules 15,170 passed; its ArchTests filter is green (one control corrected, its class rerun). rules-engine-r1 made the join, both Opus passes are done, and it starts the complete run on the head that holds this commit |
| **Next Action** | (2) ArchTests result to rules-engine-r1; take its joined SHA and numbers, uac-r2's look, land on this branch. Then (1) both agents done: read the diffs against the private note, merge the script branch into the server branch, two Opus passes (auth), one complete run with size, full SHA to uac-r2, the mapping commit to field-mapping-r1. Tell rules-engine-r1 BEFORE anything else lands on the work branch. Nothing on DEV |
| **Plan** | Shared notes, PRIVATE, later sections win: `ip-type-and-parent-lock-2026-12-29.md` (1 to 10), `ip-base-date-columns-lock-2026-12-28.md` (p, r, t), `064c4-smaller-first-version-2026-12-28.md` |
| **Work branch** | `work/spaarke-ip-module-r1`: aa6224cca5 holds the European filing date (contract 1.12.0) and the joined head of rules-engine-r1 (405ap S1, 405am, planner 7; complete run clean, uac-r2 agreed, master up to ea08a26ec2). **Never rebase or force-push** |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7` |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes |
| **Owner's go** | Finished pieces land on this branch without asking (2026-12-23). The move of this branch to master, deploys and live steps each need a go |

## Order of the next items
1. The second lock target `IpRightTypeAndParent` with the rests of sections r and t (section p; settle slice 4f with data-onboarding-r1).
2. Forms, views and menus that exist on DEV only go into the SpaarkeMaster source, with the next IP change.
3. Entering a deleted creating Action again: `ip-second-creating-action.md`, last sections. Design to rules-engine-r1 and uac-r2 together, before uac-r2's delete route.
4. Registration, publication and design numbers together with the grant and registration dates and the priority statement (`asset.priorityClaim.code`): `ip-registration-number-task-2026-12-28.md` (PRIVATE until rre-408b says 511 is through; then file it). Tell rre-408b and data-onboarding-r1 when it has landed.
5. Slice A of the lapse design (with DEF-64, #4860), contract text first (it holds `ClosingsAsync`, which rules-engine-r1 waits for): list at the end of `lapse-ip-answer-two-writes-2026-12-25.md`; binding notes `405ah-*` (PRIVATE). Then routine close and reopen, chain, leases, delete entry, raise, dialog (optional day the right ended), answer route.
6. 064c-4 (above; PRIVATE until the code lands): lands together with rules-engine-r1's planner 8 on one joined head, one complete run, two Opus passes, uac-r2 reads that head.
7. IpRenewalRow lock with the role lines for sprk_iprenewal and the two-way guard (DEF-51); 064c-2 with the shared check of renewal values (`ip-onboarding-renewal-values-2026-12-28.md`; tell data-onboarding-r1 its name before its slice 4f); 064c-3; 064c-5.
8. Administrators' list step 2: own design, to uac-r2 and rules-engine-r1 first.
9. DEF-61 (#4728) before customers: `def61-read-conditions.md`. Then DEF-55 + 56; DEF-46 A to D; 064b, 064d, 064e; DEF-57; DEF-40 rest; DEF-41, 43, 44, 48 to 53; DEF-26 sweep; DEF-63; page 043; task 031 (ask uac-r2 for the reasons of its two conditions first); #4023 before customers. On hold: 064f, 064g-2.
10. Shared library `Spaarke.Rules.Data`: rre-t414 sends its list after S8 and slice A.
11. Remove finished worktrees with the safe script: ippct3 after the lock, ipeurev after 064c-4. `C:\wt\ipzone` is an unusable partial checkout git no longer knows; `C:\wt\ipsrc` (12b654822c) is not on master: check whether its work arrived another way first.

## DEV and releases
- All release conditions: `notes/release-order.md`. DEV runs build 106.
- Job type 10 is on DEV and verified by uac-r2. Every other environment needs `Set-IpFactsChangedJobType.ps1 -Verify` before the first build with this code. The option is in the SpaarkeMaster source of this branch.
- The PCT setting and its job go on together, only with an engine that takes changed rights, with this build live and the base date lock set.
- Before the first build with the new creating Action id goes to DEV: count the creating Actions there, read-only. More than 0: stop, ask the owner. Tell the Release coordinator when that change reaches master.
- The buttons of the seven tables are imported but not shown in the app yet; the owner runs "Regenerate ribbon metadata" (the Release coordinator tells the owner).
- First person with an IP role on DEV: only after the renewal grant and both targets of the base date lock; uac-r2 asks for each live step.
- Bundles to rebuild later: `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_spaarkeai`, IP Administration page, PCF FormWizardHost, `sprk_ipright_form.js`.

## When this branch goes to master
Ask the owner. Tell rules-engine-r1, provisioning-r1 and the Release coordinator. Release note: with every switch off, accepting a held renewal date can answer "waiting"; recalculation, apply, rollback, acceptance and the timeline read the statements about renewal periods closed by mistake, and a read that fails stops or defers them. Hand close: never run in a browser or against a real BFF yet; reinstatement form: one run against a real BFF on DEV first.

## Open owner questions
OPEN (asked 2026-12-29): when does this branch go to master? 1. after the renewal step 064c-4 is in (recommended, one round of checks), 2. now. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7).

## Working rules
- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`, the Rules, Onboarding and ControlPlane test projects, size; UI tests when client code changes. `*LiveTests`, LoadTests and NightlyTests are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).
