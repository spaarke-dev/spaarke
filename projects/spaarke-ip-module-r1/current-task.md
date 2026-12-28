# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-28 (work branch has 405an and master up to 5dec955e46, complete run passed; both reviews of the PCT work are done, their fixes run).
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | The filing date of rights from the PCT (contract 1.11.0), before slice A of the lapse design |
| **Step** | PCT slices 1 to 4 with the filing type correction: reviewed at 59048f70ad by two independent passes. Two implementer agents fix the findings: review A (server writes) in `C:\wt\ippct3`, branch `ip-r1/pct-slice-3-rest`, brief `brief-pct-review-a-fixes.md`; review B (list, screens) in `C:\wt\ipmerge`, branch `ip-r1/pct-filing-date`, brief `brief-pct-review-b-fixes.md`. The two load-sensitive tests of #4512 are done (1dfbab4d8d). Don't edit either worktree until its agent has reported |
| **Next Action** | (a) Read both fix sets, merge `ip-r1/pct-slice-3-rest` into `ip-r1/pct-filing-date`. (b) Merge this work branch in: five test files conflict (MigrationGuardConsumers.baseline.txt, RecordOwnerAssignmentCensusTests.cs and .SecureTeamRunRow.cs, IntakeRunsAdminEndpointsContractTests.cs, ExternalIntakeRunStatusEndpointsContractTests.cs). (c) Complete run with size; uac-r2 reads the exact head; tell rules-engine-r1 BEFORE landing (it changes three golden files: `pct-family-ep-regional-phase`, `pct-family-us-national-phase`, `patent-us-continuation`); land. (d) Then the European filing date (`ip-european-filing-date-plan.md`, contract 1.12.0; tell both before it lands). (e) Then entering a deleted creating Action again (`ip-second-creating-action.md`, last sections; rules-engine-r1 puts `ReadDeletedByPersonAsync` on this branch): design first, to both; before uac-r2's delete route is offered. (f) The lock of the base date columns (`ip-base-date-columns-lock-2026-12-28.md`): the list of columns and writers to uac-r2 before code |
| **Work branch** | `work/spaarke-ip-module-r1`: 405an, master up to 5dec955e46, and the corrections of `ip-next-master-merge.md` (checks outside DEV, change tracking of sprk_iprenewal, release-order.md). Still open from that list: the role lines for sprk_iprenewal with the two-way guard, WITH or AFTER the IpRenewalRow lock (DEF-51). rules-engine-r1 tells us before it pushes here. **Never rebase or force-push** |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7` |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes. |
| **Owner's go** | Finished pieces land on this branch without asking (2026-12-23). Merges to master, deploys and live steps each need a go. |

## PCT filing date and filing type correction
- Design: shared notes `ip-pct-filing-date-design.md` (last sections win), `ip-pct-slice-3-followup-and-store.md` (PRIVATE; its correction of 2026-12-26 wins: the request row belongs to the Secure Record owner team), `ip-second-creating-action.md`.
- With slice 3, one fixtures commit: `pct-national-phase-20.json` (PCT date as filing date, entry day as nationalPhaseEntryDate); `pat-ep-up` and `pat-gb-val` to 2025-01-10. Golden facts are changed by rules-engine-r1.
- The refusal of a type change beside an earlier Action stays off (one constant) until uac-r2's delete route is live.
- Administrators' list: `ip-admin-list-unfinished-raises.md` (PRIVATE; key and states agreed with uac-r2 and rules-engine-r1). Step 1 with slice 3 (K6 included). Step 2 is a design of its own, to both first.
- **Before the first build with change requests runs in an environment:** job type 10 there and `Set-IpFactsChangedJobType.ps1 -Verify` passes (on DEV uac-r2 asks the owner).
- **Before the renewal switch:** grant and registration dates are entered on the form; agree with rules-engine-r1 how a change of them reaches the engine.
- **Before the first build with the new Action id goes to DEV:** count the rights with a creating Action there, read-only, right before the deploy (DEV runs the earlier id since 2026-12-27 01:21Z). More than 0: stop, ask the owner.
- Screens: bundles to rebuild later: `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_spaarkeai`, PCF FormWizardHost, `sprk_ipright_form.js`.

## DEV
- The IP pages, IP Administration page, forms, views, menus and buttons are live. The buttons of all nine tables equal the prepared files (read-only comparison after the import of 2026-12-28 00:37Z); nobody has looked at them in the app yet.
- Field security: the three IP locks are set (uac-r2). Order for the first person with an IP role (joining the team Spaarke IP Users counts): the IpRenewalRow lock and its -Verify, then the roles' rights on sprk_iprenewal, then uac-r2's -Verify without a FAIL, first holders of both roles together, full -Verify exit 0 before they work. uac-r2 asks the owner for each live step.

## After the PCT filing date
1. Slice A of the lapse design, contract text first: list at the end of `lapse-ip-answer-two-writes-2026-12-25.md`; binding notes `405ah-ip-answer-2/3` and `405ah-uac-r2-answer-2/3` (PRIVATE). Then routine close and reopen by the writer identity, chain, leases, delete entry, raise, dialog (with the optional day the right ended, owner 2026-12-26), answer route.
2. Hand close: landed here, switched off, not on master; ask the owner before it goes to master. The log level of a period met while the switch is off comes with the PCT slices. `TakesClosedByMistake` stays false. No run in a browser or against a real BFF yet.
3. 064c-4 (inherited instruction in another count): PRIVATE until the code lands: `ip-064c4-instruction-other-count.md`; column and waiting answer in `ip-064c4-column-and-waiting-answer-2026-12-27.md`, agreed by uac-r2 and rules-engine-r1 (sections 9, 11 and 12 win).
4. Notes change and what the next merge of master must keep: `ip-next-master-merge.md` (`EngineEventWriter.UpdateAsync` names both NoticeEnd and Intake once rre-408b is on master).
5. DEF-61 (#4728) before customers: `def61-read-conditions.md`. Then DEF-55 + DEF-56; DEF-46 A to D; 064c-2 to 064c-5, 064b, 064d, 064e; DEF-57; DEF-40 rest; DEF-41, 43, 44, 48 to 53; DEF-26 sweep; page 043; task 031 (ask uac-r2 for the reasons of its two conditions first); #4023 before customers. On hold: 064f, 064g-2.
6. Shared library `Spaarke.Rules.Data`: rre-t414 sends a complete list after S8 and slice A.
7. Remove with the safe script: finished worktrees under `C:\wt` (ipfieldsec, iplint, ipreinform, ipreinst, ipreinfact, iponto, iptrace, iprole, ipscope, ipstagefix, iprowstate, ipstanding, ipbasedate, ipbatch, iprowid; ipstagecheck, branch ip-r1/ontology-ip-profile, PR 4749 merged). `C:\wt\ipzone` is an unusable partial checkout.

## When this branch goes to master
- Tell rules-engine-r1. Release note: with every switch off, accepting a held renewal date can answer "waiting"; recalculation, apply, rollback, acceptance and the timeline read the statements about renewal periods closed by mistake, and a read that fails stops or defers them.

## Live steps known
- Hand close: page `sprk_iprightactions`, `Deploy-IpMatterManagementUi.ps1`, the sprk_iprenewal ribbon of the work branch. Reinstatement form: one run against a real BFF on DEV first. Others: `defer-issues.md`. Each on the owner's go in uac-r2's session.

## Open owner questions

None open. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7).

## Working rules

- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`, the Rules, Onboarding and ControlPlane test projects, size; UI tests when client code changes. `*LiveTests`, LoadTests and NightlyTests are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).
