# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-27 (PCT slice 3 parts C and D built; part E with an agent; both owner questions answered)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | The filing date of rights from the PCT (contract 1.11.0), before slice A of the lapse design |
| **Step** | `ip-r1/pct-filing-date` (`C:\wt\ipmerge`) at 43a9db36e3, complete ArchTests passed (5,032). Slice 3 parts C and D plus ENTRY_DATE/ACTION_DATE: `ip-r1/pct-slice-3-rest` (`C:\wt\ippct3`), pushed at 9973bcab06, read. An agent builds part E there (`brief-pct-slice-3-part-e.md`: list, screens, fixtures, two hand close points, pass start in the engine call, ClaimWriters entry), local commits |
| **Next Action** | (a) Part E reports: read, push. (b) Fresh agent for part F (`brief-pct-slice-3-part-f.md`: uac-r2's two changes, list of writers). (c) Merge the branch into the PCT branch, two Opus passes on slices 1 to 4, uac-r2 reads, take the work branch in, complete run, tell rules-engine-r1 BEFORE landing, land. (d) Then the European filing date (`ip-european-filing-date-plan.md`, contract 1.12.0; agreed by uac-r2 with conditions and by rules-engine-r1; tell both before it lands). (e) Then entering a deleted creating Action again (`ip-second-creating-action.md`, last section): design first, to both; before uac-r2's delete route is offered |
| **Work branch** | `work/spaarke-ip-module-r1`. **No code here until rules-engine-r1 has pushed the merge of master** (it prepares it from e7408fb5c3; sends the SHA; we read the files changed on both sides and the doubled-entry check, uac-r2 the conflicts, it does the one complete run). Then tell rre-408b that the branch contains 500b. **Never rebase or force-push**; `git merge --ff-only` |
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
- Build 2b99622153 is live. IP pages (step 1) and the IP Administration page (step 4) are live, verified. The ribbons (step 2) are live since 2026-12-27 17:51Z and equal the prepared file on all 9 tables (read-only comparison; no person has opened the pages yet). Step 3 (forms, views, menus) is live since 18:04Z, -Verify passed. `sprk_iprenewal` is a table of the Matter Management app (its list opened, no form). Open: the platform's New on the list pages and forms of seven IP tables. PR 4765 (`ip-r1/hide-native-new`, `C:\wt\ipstagecheck`) goes to master when green; on DEV the Release coordinator asks the owner about `IpRibbons_hide-new-lists-and-forms_2026-12-27.zip` (shared notes; SHA-256 f9cc2124...), then we compare read-only.
- Field security: uac-r2 asks the owner and runs it (access permission, secure flag, `Set-OntologyWriterIpRightProfile.ps1` from master 09c6bbb0d4, then IpRightStatus). Until then nobody gets an IP role on DEV, no real plan content.

## After the PCT filing date
1. Slice A of the lapse design, contract text first: list at the end of `lapse-ip-answer-two-writes-2026-12-25.md`; binding notes `405ah-ip-answer-2/3` and `405ah-uac-r2-answer-2/3` (PRIVATE). Then routine close and reopen by the writer identity, chain, leases, delete entry, raise, dialog (with the optional day the right ended, owner 2026-12-26), answer route.
2. Hand close: landed here, switched off, not on master; ask the owner before it goes to master. With the next IP change: a period met while the switch is off is logged as Warning or lower (a fault stays Error), and the rule on the Ontology writer identity goes into `release-order.md` (both in `ip-next-master-merge.md`). `TakesClosedByMistake` stays false. No run in a browser or against a real BFF yet.
3. 064c-4 (inherited instruction in another count): agreed, PRIVATE until the code lands: `ip-064c4-instruction-other-count.md`. Ours first: names and form of the renewal row's columns and the code of the waiting answer.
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
