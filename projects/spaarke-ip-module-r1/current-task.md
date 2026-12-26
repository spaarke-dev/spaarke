# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-26 late evening (PCT filing date, slice 2 in progress; rules slices 5 and 5b landed)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | The filing date of rights from the PCT (contract 1.11.0), before slice A of the lapse design |
| **Step** | Slice 1 of 4 (facts) done: b3ef2dc78b on `ip-r1/pct-filing-date`, pushed. Slice 2 (write rule): an implementer agent works in `C:\wt\ipmerge` on that branch, commits locally, does not push |
| **Next Action** | Read the slice 2 report and diff against `brief-pct-slice-2-write-rule.md`; then the filing type correction (`ip-second-creating-action.md`, last sections win), slice 4 (`brief-pct-slice-4-screens.md`), slice 3 (`brief-pct-slice-3-followup.md`); two Opus passes; uac-r2 reads the code; join the work branch and master, complete run, land |
| **Work branch** | `work/spaarke-ip-module-r1`. rules-engine-r1 lands here too: **never rebase or force-push**; `git merge --ff-only`. Head b1483f4290 has rules slices 5 and 5b. Behind master; take master in before the complete run |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7` |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes. |
| **Owner's go** | Finished pieces land on this branch without asking (2026-12-23). Merges to master, deploys and live steps each need a go. |

## PCT filing date
- Design: shared notes `ip-pct-filing-date-design.md` (last sections win: drafts 3, 3a, 3b, 3c, 3d). Contract text: `ip-contract-1.11.0-draft.md`. Brief: `brief-pct-slice-1-facts.md`.
- uac-r2 AGREED for access with four additions (taken in); code may start. rules-engine-r1 agreed with the text; it plans from such dates only through the application's read (its own task).
- Third commit of slice 2: one entry for `dates.filingBasis` in `RenewalInputsFingerprint.Facts` (not counted, agreed by rules-engine-r1) with the corrected dates in `patent-family.json`; the Rules tests run in full; a Rules test that relied on the old dates goes to rules-engine-r1 by name.
- The filing type correction changes the id of the creating Action: rules-engine-r1 agrees at the exact SHA before it lands. The refusal stays off until the delete route is live.
- Slices: (1) facts; (2) one write rule for create, base-date route, key-field change, import, field mapping and generic update, with a guard; (3) a corrected PCT date follows to rights whose parent IS that application, the signal to all descendants, the stored rest; (4) labels and texts on the screens. All in one build.

## DEV
- First IP build planned at 2b99622153, no date, ON HOLD until `sprk_creatingactioncode` and its 50 codes are there. uac-r2 has asked the owner in its session and runs both steps. Full list: shared notes `ip-dev-open-conditions.md`, "THE COMPLETE LIST".
- Script for the codes: `Set-IpFilingTypeCreatingActions.ps1`. uac-r2 agreed with a7fab26133 (customer environments use it); on DEV it runs 906713be6c, which writes the same 50 codes.
- Ribbon import file ready (`IpRibbons_ip-screens_2b99622153.zip`, shared notes); the Release coordinator runs it after its END notice; then compare the ribbons read-only.
- Repeat our counts on request (`/tmp/devcount.py`; token file must be made again). HOLD from the coordinator's BEFORE to its END notice: nothing of ours on DEV.

## After the PCT filing date
1. Slice A of the lapse design, contract text first: list at the end of `lapse-ip-answer-two-writes-2026-12-25.md`; binding notes `405ah-ip-answer-2/3` and `405ah-uac-r2-answer-2/3` (PRIVATE). Then routine close and reopen by the writer identity, chain, leases, delete entry, raise, dialog (with the optional day the right ended, owner 2026-12-26), answer route.
2. Pass 2b with uac-r2 on b1483f4290 (joined; asked 2026-12-26). The hand close stays switched off and off master; ask the owner before it goes to master.
3. 064c-4 (inherited instruction in another count): agreed, PRIVATE until the code lands: `ip-064c4-instruction-other-count.md`. Ours first: names and form of the renewal row's columns and the code of the waiting answer.
4. Notes change and what the next merge of master must keep: `ip-next-master-merge.md` (`EngineEventWriter.UpdateAsync` names both NoticeEnd and Intake once rre-408b is on master).
5. DEF-61 (#4728) before customers: `def61-read-conditions.md`. Then DEF-55 + DEF-56; DEF-46 A to D; 064c-2 to 064c-5, 064b, 064d, 064e; DEF-57; DEF-40 rest; DEF-41, 43, 44, 48 to 53; DEF-26 sweep; page 043; task 031 (ask uac-r2 for the reasons of its two conditions first); #4023 before customers. On hold: 064f, 064g-2.
6. Shared library `Spaarke.Rules.Data`: rre-t414 sends a complete list after S8 and slice A.
7. Remove with the safe script: finished worktrees under `C:\wt` (ipfieldsec, iplint, ipreinform, ipreinst, ipreinfact, iponto, iptrace, iprole, ipscope, ipstagefix, iprowstate, ipstanding, ipbasedate, ipbatch, iprowid; ipstagecheck after the DEV build). `C:\wt\ipzone` is an unusable partial checkout.

## When this branch goes to master
- Tell rules-engine-r1. Release note: with every switch off, accepting a held renewal date can answer "waiting"; recalculation, apply, rollback, acceptance and the timeline read the statements about renewal periods closed by mistake, and a read that fails stops or defers them.

## Live steps known
- Hand close: page `sprk_iprightactions`, `Deploy-IpMatterManagementUi.ps1`, the sprk_iprenewal ribbon of the work branch. Reinstatement form: one run against a real BFF on DEV first. Others: `defer-issues.md`. Each on the owner's go in uac-r2's session.

## Open owner questions

None now. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7).

## Working rules

- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`, the Rules, Onboarding and ControlPlane test projects, size; UI tests when client code changes. `*LiveTests`, LoadTests and NightlyTests are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).
