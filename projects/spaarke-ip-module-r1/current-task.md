# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-27 (hand close part of IP done; one agent on the filing type correction; IP pages partly on DEV)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | The filing date of rights from the PCT (contract 1.11.0), before slice A of the lapse design |
| **Step** | `ip-r1/pct-filing-date` (`C:\wt\ipmerge`), pushed at 66246af047: slices 1, 2 and 4 done and read. `ip-r1/filing-type-correction` (`C:\wt\ippctfix`), pushed at e92f938770, read, rules-engine-r1 agreed; an agent adds one commit (notice `ip_filing_type.action_other_date`, contract sentence, release-order point). `ip-r1/hand-close-2b-fixes` (`C:\wt\iphand2b`), pushed at 7ba1a6dd0d: complete and read, handed to rules-engine-r1. Slice 3 not started |
| **Next Action** | (a) Agent on the filing type correction reports: read the commit, push, send the SHA to rules-engine-r1 (no yes needed), merge the branch into `ip-r1/pct-filing-date`. (b) Merge the work branch into it once rules-engine-r1 has pushed the census commit there (it says when). (c) Slice 3 with `brief-pct-slice-3-followup.md` (the LAST section says who builds the store's create method; check that uac-r2 has not changed it), the fixtures commit and step 1 of the administrators' list. (d) Two Opus passes, uac-r2 reads the code, master in, complete run, land |
| **Work branch** | `work/spaarke-ip-module-r1`. rules-engine-r1 lands here too: **never rebase or force-push**; `git merge --ff-only`. The hand close comes back here as one commit from rules-engine-r1 (its 5c and fixes on top of ours, one complete run, uac-r2 reads that head). Behind master; take master in before the complete run |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7` |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes. |
| **Owner's go** | Finished pieces land on this branch without asking (2026-12-23). Merges to master, deploys and live steps each need a go. |

## PCT filing date and filing type correction
- Design: shared notes `ip-pct-filing-date-design.md` (last sections win), `ip-pct-slice-3-followup-and-store.md` (PRIVATE; its correction of 2026-12-26 wins: the request row belongs to the Secure Record owner team), `ip-second-creating-action.md`.
- With slice 3, one fixtures commit: `pct-national-phase-20.json` (PCT date as filing date, entry day as nationalPhaseEntryDate); `pat-ep-up` and `pat-gb-val` to 2025-01-10. Golden facts are changed by rules-engine-r1.
- The refusal of a type change beside an earlier Action stays off (one constant) until uac-r2's delete route is live.
- Administrators' list: `ip-admin-list-unfinished-raises.md` (PRIVATE; key and states agreed with uac-r2 and rules-engine-r1). Step 1 with slice 3 (K6 included). Step 2 is a design of its own, to both first.
- **Before the first build with the new Action id goes to DEV:** count the rights with a creating Action there, read-only, right before the deploy (DEV runs the earlier id since 2026-12-27 01:21Z). More than 0: stop, ask the owner.
- Screens: bundles to rebuild later: `sprk_createiprightwizard`, `sprk_iprightactions`, `sprk_spaarkeai`, PCF FormWizardHost, `sprk_ipright_form.js`.

## DEV
- Build 2b99622153 is live. IP pages (step 1) and the IP Administration page (step 4) are live, verified. The ribbons (step 2) wait for the owner's answer in the coordinator's session (the file also hides Add Existing on 3 lists and Delete on 3 forms); the forms, views and menus (step 3) wait for step 2. After step 2: compare the buttons read-only.
- Field security: uac-r2 asks the owner and runs it (access permission, secure flag, `Set-OntologyWriterIpRightProfile.ps1` from master 09c6bbb0d4, then IpRightStatus). Until then nobody gets an IP role on DEV, no real plan content.

## After the PCT filing date
1. Slice A of the lapse design, contract text first: list at the end of `lapse-ip-answer-two-writes-2026-12-25.md`; binding notes `405ah-ip-answer-2/3` and `405ah-uac-r2-answer-2/3` (PRIVATE). Then routine close and reopen by the writer identity, chain, leases, delete entry, raise, dialog (with the optional day the right ended, owner 2026-12-26), answer route.
2. Hand close: IP's fixes after pass 2b are complete; what the gateway wiring must pass on was sent to rules-engine-r1. `TakesClosedByMistake` stays false until uac-r2 has read the joined head, the client included. The hand close stays switched off and off master; ask the owner before it goes to master.
3. 064c-4 (inherited instruction in another count): agreed, PRIVATE until the code lands: `ip-064c4-instruction-other-count.md`. Ours first: names and form of the renewal row's columns and the code of the waiting answer.
4. Notes change and what the next merge of master must keep: `ip-next-master-merge.md` (`EngineEventWriter.UpdateAsync` names both NoticeEnd and Intake once rre-408b is on master).
5. DEF-61 (#4728) before customers: `def61-read-conditions.md`. Then DEF-55 + DEF-56; DEF-46 A to D; 064c-2 to 064c-5, 064b, 064d, 064e; DEF-57; DEF-40 rest; DEF-41, 43, 44, 48 to 53; DEF-26 sweep; page 043; task 031 (ask uac-r2 for the reasons of its two conditions first); #4023 before customers. On hold: 064f, 064g-2.
6. Shared library `Spaarke.Rules.Data`: rre-t414 sends a complete list after S8 and slice A.
7. Remove with the safe script: finished worktrees under `C:\wt` (ipfieldsec, iplint, ipreinform, ipreinst, ipreinfact, iponto, iptrace, iprole, ipscope, ipstagefix, iprowstate, ipstanding, ipbasedate, ipbatch, iprowid; ipstagecheck, branch ip-r1/ontology-ip-profile, PR 4749 merged, after the ribbon comparison). `C:\wt\ipzone` is an unusable partial checkout.

## When this branch goes to master
- Tell rules-engine-r1. Release note: with every switch off, accepting a held renewal date can answer "waiting"; recalculation, apply, rollback, acceptance and the timeline read the statements about renewal periods closed by mistake, and a read that fails stops or defers them.

## Live steps known
- Hand close: page `sprk_iprightactions`, `Deploy-IpMatterManagementUi.ps1`, the sprk_iprenewal ribbon of the work branch. Reinstatement form: one run against a real BFF on DEV first. Others: `defer-issues.md`. Each on the owner's go in uac-r2's session.

## Open owner questions

**Asked 2026-12-27, no answer yet:** should the national parts of a European patent (`XX-PAT-VAL`) and the unitary patent (`EP-PAT-UP`) take their filing date from the European patent (recommended: yes)? On yes: uac-r2 reads the plan first, then the same decision with the European parent as source; no rule of the engine breaks. A validation date of its own is DEF-63 (#4744). Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7).

## Working rules

- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`, the Rules, Onboarding and ControlPlane test projects, size; UI tests when client code changes. `*LiveTests`, LoadTests and NightlyTests are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).
