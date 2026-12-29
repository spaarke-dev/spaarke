# Current Task State - spaarke-ip-module-r1

> **Last Updated**: 2026-12-29, evening (renewal step landed; `IpRightTypeAndParent` built and in review).
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Follow-ups after the merge to master |
| **Step** | On master 2026-12-29: PR #4888, #4900, #4906, #4907, #4911 no parent loop (69bb1eabda), #4912 script read errors (6e1e4fc08f), #4914 a check passes only on a proof (35b1c51131). Four slices being built |
| **Next Action** | (1) Answer the Release coordinator: may a Console from master (f636406ab5 or later) run on dev against build 111 (a8c6a2a492, without PR #4888)? (2) PR #4918 shared script checks, head 200cfa5658: merge pinned when uac-r2 agrees and it is green. (3) Stamp slice: uac-r2's answer to the proposed fixes (note `uac-r2-stamp-write-and-renewal-rows-2026-12-29.md`, last section), then one commit, a scoped check, the complete run. (4) The two agent reports below |
| **Plan** | Shared notes, PRIVATE, later sections win: `ip-type-and-parent-lock-2026-12-29.md` (1 to 14), `ip-base-date-columns-lock-2026-12-28.md` (p, r, t) |
| **Work branch** | `work/spaarke-ip-module-r1`: 3e3e553c89 holds the renewal step (contract 1.13.0, planner 8; complete run clean but one time-out that passes alone, uac-r2 agreed). **Never rebase or force-push** |
| **Shared notes** | `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7` |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes |
| **Owner's go** | Finished pieces land on this branch without asking (2026-12-23). This branch goes to master right after `IpRightTypeAndParent` (2026-12-29). Deploys and live steps each need a go |

## Order of the next items
1. Follow-up to the lock targets, before either script is used outside DEV, SHA to uac-r2: `Set-DocumentPointerFieldSecurity.ps1` prints step, table, column and status code only when a step fails; `Set-IpPartySchema.ps1` reports the same three deviations for business-unit copies as for the root role.
1a. Right after it: `DecidedOn` on the renewal writers' standing answer, which rules-engine-r1 waits for (private note `064c4-smaller-first-version`, last section). Own branch, SHA to that session.
1b. A right can't become its own parent, directly or in a circle: own small slice (private note, section 13), before the first IP role outside DEV.
2. Forms, views and menus that exist on DEV only go into the SpaarkeMaster source, with the next IP change.
3. Entering a deleted creating Action again: `ip-second-creating-action.md`, last sections. Design to rules-engine-r1 and uac-r2 together, before uac-r2's delete route.
4. Registration, publication and design numbers together with the grant and registration dates and the priority statement (`asset.priorityClaim.code`): `ip-registration-number-task-2026-12-28.md` (PRIVATE until rre-408b says 511 is through; then file it). Tell rre-408b and data-onboarding-r1 when it has landed.
5. Slice A of the lapse design (with DEF-64, #4860), contract text first (it holds `ClosingsAsync`, which rules-engine-r1 waits for): list at the end of `lapse-ip-answer-two-writes-2026-12-25.md`; binding notes `405ah-*` (PRIVATE). Then routine close and reopen, chain, leases, delete entry, raise, dialog (optional day the right ended), answer route.
6. How a right's family is changed is decided before the renewal switch goes on: a short shape to uac-r2 before code (private note, section 12).
7. IpRenewalRow lock with the role lines for sprk_iprenewal and the two-way guard (DEF-51); 064c-2 with the shared check of renewal values (`ip-onboarding-renewal-values-2026-12-28.md`; tell data-onboarding-r1 its name before its slice 4f); 064c-3; 064c-5.
8. Administrators' list step 2: own design, to uac-r2 and rules-engine-r1 first.
9. DEF-61 (#4728) before customers: `def61-read-conditions.md`. Then DEF-55 + 56; DEF-46 A to D; 064b, 064d, 064e; DEF-57; DEF-40 rest; DEF-41, 43, 44, 48 to 53; DEF-26 sweep; DEF-63; page 043; task 031 (ask uac-r2 for the reasons of its two conditions first); #4023 before customers. On hold: 064f, 064g-2.
10. Shared library `Spaarke.Rules.Data`: rre-t414 sends its list after S8 and slice A.
11. Remove finished worktrees with the safe script: iptypes and iptype after the lock. `C:\wt\ipzone` is an unusable partial checkout git no longer knows; `C:\wt\ipsrc` (12b654822c) is not on master: check whether its work arrived another way first.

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
No question open. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7).

## Working rules
- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`, the Rules, Onboarding and ControlPlane test projects, size; UI tests when client code changes. `*LiveTests`, LoadTests and NightlyTests are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- A new head goes to uac-r2 after its AGREE (except notes; a clean merge of master keeps the AGREE after a file comparison).

## In work

- `C:\wt\iptypes`, branch `ip-r1/script-reports`, 418b6baca9: the two script reports for uac-r2. Pester 604 passed; the ArchTests that read the scripts still to be read. SHA to uac-r2, with the places found that also print raw error text (OntologyWriterUnit.ps1, Set-IpPartySchema.ps1, Set-SecureFlag-, Set-ThreadFlag- and Set-RegardingPairFieldSecurity.ps1).
- Family change and loop of parents: `ip-family-change-and-parent-loop-2026-12-29.md` and uac-r2's answer beside it (PRIVATE; its conditions win). Order: the access fix, the loop check, then the application write (two passes), the lock last.
- For the first DEV build with this code (after build 111, no date yet) the Release coordinator needs from us: the count of creating Actions at an old id for that moment (0, else stop), which pages or Console parts go out before or with the server, and the safe rollback builds (with rules-engine-r1).
- In work: `C:\wt\ipfacts` `ip-r1/renewal-facts-rights` (review fixes, then `dates.nextRenewal`; scoped check; SHA to uac-r2, later to rules-engine-r1, task 414, rre-408b). `C:\wt\iptype` `ip-r1/family-by-application` (A1; TWO Opus passes, owner and access). `C:\wt\ipstamp` `ip-r1/stamp-on-version` (built, both passes done, fixes wait for uac-r2). `C:\wt\iptypes` `ip-r1/script-plugin-check` (PR #4918; next small one: negative -Verify checks and raw error text in five scripts).
- After that: `sprk_iprenewal` entry (note `uac-r2-stamp-write-and-renewal-rows-2026-12-29.md`, D2); the follow-up job for the renewals setting (note `ip-family-change-and-parent-loop-2026-12-29.md`, section E), the lock (A3), A4.
- `C:\wt\ipmerge` is free for the next slice.
- Order on master agreed with rules-engine-r1 and task 414: PR #4900 and the renewal facts fix, then 405ap S3, then 414's pure move, then the rest. The priority claim fact and slice A of the lapse design wait for the move.
- Master's own run on 973580ff5c was green.
- No owner question is open. Owner, 2026-12-29: "merge when completed and then continue with next work items". Asked of uac-r2: section D of the family note (the follow-up job also runs with `Rules:IpRenewals:Enabled`).
- Worktrees: `C:\wt\ipsrc` has an uncommitted edit of an old branch, leave it until looked at.
