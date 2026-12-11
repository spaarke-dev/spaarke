# Task 060 notes: sprk_iprenewal schema, renewal form, subgrid and views (2026-12-11)

> Script: `scripts/Set-IpRenewalSchema.ps1` (dry run by default; `-Apply`, `-Verify`, `-Probe`). Doc: `docs/data-model/sprk_iprenewal.md`. UI: additive extension of `scripts/Deploy-IpMatterManagementUi.ps1` (renewal pieces), `src/client/webresources/js/sprk_ipright_form.js` (`RENEWAL_READ_ONLY`, `onLoadRenewal`).
> Rigor: the POML says STANDARD; run as FULL because the change edits C# (`SecureChildLineage`, `RecordFamilyEdges`, `RecordFamilyReader`, `IpLanding`), tests, JS and config. Step mode prescriptive, model sonnet @ high. Branch `ip-r1/task-060` (worktree `C:\wt\ip060`), cut from `work/spaarke-ip-module-r1` at fe1888a7f9.
> Rule for this run: NOTHING was written to DEV. Only dry runs and read-only reads (REST GET, `-Verify`) ran. Every live step below needs the owner's OK in chat. Not edited, by the wave rules: `tasks/TASK-INDEX.md` and `current-task.md`.

## Live steps still to do (all need the owner's OK; order matters) and how to roll each back

| # | Live step | Command | Rollback |
|---|---|---|---|
| 1 | Create the table, columns, relationships and keys in DEV (about 45 minutes in task 050: key index builds) | `pwsh scripts/Set-IpRenewalSchema.ps1 -Apply`, then `-Verify`, then `-Probe` | The table is empty: delete `sprk_iprenewal` (its relationships and keys go with it). No other table gets a column from this script, so nothing else to undo. `-Probe` creates and deletes its own rows (family, rights, design items, renewal rows named `IP060 PROBE ...`) and removes them on exit; if it dies half way, delete the rows named `IP060 PROBE*` |
| 2 | IP roles: privileges on the new table for `Spaarke IP User` and `Spaarke IP Administrator` (the script already lists `sprk_iprenewal` in `$CoreTables`: no code change) | `pwsh scripts/Set-IpPartySchema.ps1 -ApplyRoles -IpUserRoleName "Spaarke IP User" -IpAdministratorRoleName "Spaarke IP Administrator"`, then `-Verify` | Remove the five privileges (Create, Read, Write, Append, AppendTo, Deep) for `sprk_iprenewal` from the two roles and their business-unit copies. Party `-Verify` may still fail on DEF-1 (D1 of task 050), which is outside this task |
| 3 | Refusal probe, then the Secure Record Owners Read grant. Evidence in `config/secure-record-owner-role.json` says PENDING for this table | Probe: `POST sprk_iprenewals` with `ownerid@odata.bind` = the Secure Record Owners team must answer HTTP 403 `0x80040299` (record the time, privilege id and OTC in the entry, as task 050 did). Then `pwsh scripts/Set-SecureRecordOwnerRolePrivileges.ps1` (dry run, `-Apply`, `-Verify`): a security-role change, the owner's | Remove the `prvReadsprk_iprenewal` row from the role (the script's `-Verify` prints the id) |
| 4 | Forms, subgrid, views, sub areas, app table, web resource, scoped publish | `pwsh scripts/Deploy-IpMatterManagementUi.ps1` (dry run), `-Apply`, `-Verify`. Prerequisite: step 1. The same run also applies task 054's pending pieces (see "Dry run" below) | Restore the saved form copies from the backup folder the script prints, delete the renewal views by stable id (`savedquery` ids come from `Get-ViewId`), remove the two sub areas `area_ip_all_4` and `area_ip_all_5`, re-upload the previous `sprk_ipright_form.js` |
| 5 | Task 067 | Source sync of the table, form, views and site map into the unpacked SpaarkeMaster solution (ADR-027). No solution ZIP was created or committed | None |

Not needed: Redis eviction (no `sprk_containerid` or `sprk_issecure` is added to any table).

## Dry run (read-only, 2026-12-11, against `spaarkedev1`)

- `Set-IpRenewalSchema.ps1`: exit 0. Prerequisites checked (`sprk_ipright`, `sprk_ipfamily`, `sprk_ipdesignitem`, `systemuser`). WOULD CREATE: the table, 46 columns, `sprk_importbatchid`, 2 alternate keys (`created : 47, changed : 0, skipped : 0, DRY RUN: nothing was written`).
- `Set-IpRenewalSchema.ps1 -Verify` (read only): exit 1 only because the table is MISSING (expected before the apply). The negative checks pass: no annuity, renewal-rule, schedule or fee-table table among the 12 `sprk_ip*` and renewal-named tables; no rule or future-period column on `sprk_ipright`, `sprk_ipfamily` or `sprk_countryregion_ref`.
- `Deploy-IpMatterManagementUi.ps1` (dry run): exit 0. With the table absent it reports one new PENDING line (the renewal table does not exist, so the renewal views, form, subgrid, sub areas and app table are skipped) and writes no `WOULD` for them. It also shows `WOULD` lines that are not from this task: task 054's three views (classes, design items, designations) and the IP Right form rewrite are not applied in DEV yet, so step 4 above applies those too.
- Read-only DEV facts: `sprk_importbatch` exists (UserOwned), so `sprk_importbatchid` is created now, not deferred. `sprk_iprenewal` does not exist (404). The four global choices exist.

## Acceptance criteria

| Criterion | Result |
|---|---|
| `-Verify` reports every §9.2 column present and the key right + design item + period number | MET IN CODE; live proof is step 1 (the table does not exist yet). The Pester suite (28 tests) pins the closed column set and the key members |
| Renewal form, renewals subgrid on the right form and renewal views exist in Matter Management | MET IN CODE (spec, 3 views, form, subgrid, 2 sub areas, 12 Pester + 4 jest tests, dry run clean); live proof is step 4 |
| Data-model doc states only the next period is a row and later periods are projected | MET (`docs/data-model/sprk_iprenewal.md`; two Pester tests read it) |
| Negative: no annuity or renewal rule column or table, no later or projected period column, on `sprk_iprenewal`, `sprk_ipright` or the office table | MET IN CODE: `Test-RuleColumn` detector in the script, must-fire and must-not-fire cases (a `sprk_annuityrule`, a rule-named column and a `sprk_nextperioddue` column each turn the suite red; `sprk_lifecycle` stays green); `-Verify` negative checks passed read-only against the existing tables |
| Negative: no plugin; no solution ZIP; re-running changes nothing | MET (no plugin or ZIP anywhere in the diff; every write is compare-then-write like task 050's script; `-Verify` also checks there is no non-platform plugin step on the table) |
| Onboarding landing contract (4 columns, alternate key on source system + id created while empty, import batch lookup only if `sprk_importbatch` exists) | MET IN CODE. Key `sprk_iprenewal_source` is created in the same apply as the table, so while empty. The lookup is included because `sprk_importbatch` exists in DEV |
| R-07 fields | MET IN CODE: outcome (6 labels), periods covered (1..200), original due date, manually pinned, agent confirmation, agent confirmed by, agent confirmed on, due with grant fee. Decision actor (User, Standing instruction) and decided by are columns too |
| Global choices not copied locally | MET (Pester: the closed column set has no local copy of `sprk_iptype`, `sprk_iplifecycle`, `sprk_ipst27state`, `sprk_ipst27stage`; the renewal table has none of them) |
| Secure-root plumbing | MET in code and tests (below); the live Read grant is step 3 |
| IP roles re-run | NOT RUN (live). Step 2 above. No code change needed: `$CoreTables` of `Set-IpPartySchema.ps1` already lists the table |

## Access, secure-list, writer-only and guard changes (for uac-r2)

Each row is a change that exists only because `sprk_iprenewal` is a new child of the right. The template is task 050 (commit 939638b593).

| File | Change | Reason |
|---|---|---|
| `src/server/api/Sprk.Bff.Api/Services/Access/SecureChildLineage.cs` | `T("sprk_iprenewal", "sprk_iprenewals", ExternalMarker.Never, ("sprk_rightid", IpRight), ("sprk_regardingipfamily", IpFamily))` | The renewal is the right's child (one hop, ADR-034) with the family stamp. Never externally visible, like the right. `sprk_designitemid` (a citation) and `sprk_decidedbyid` (a user) are deliberately not lineage lookups |
| `src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyEdges.cs` | `Secure("sprk_iprenewal", stamp, right)` | Edge registry mirror of the row above (`RecordFamilyEdgesGuardTests` pins both edges) |
| `src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyReader.cs` | name column `sprk_iprenewal` = `sprk_name` | Display name of the child in the family view |
| `config/secure-record-owner-role.json` | `child` entry `prvReadsprk_iprenewal` | Under a walled family the row is owned by the Secure Record Owners team, which needs Read on the table or the create is refused. Evidence is PENDING (the table does not exist, so the refusal probe could not be made without a DEV write); this is the codified target, as for `sprk_budgetbucket` |
| `config/external-collaborator-role.json` | `never` entry `sprk_iprenewal` | Internal-only data; mirrors `SecureChildLineage` `Never` (`ExternalCollaboratorRoleGuardTests`) |
| `scripts/Set-FieldMappingRuleSyncMode.ps1` | `$FilingColumns['sprk_iprenewal'] = @('sprk_regardingipfamily', 'sprk_rightid')` | The filing-column list that must equal the lineage lookups |
| `src/server/shared/Spaarke.Dataverse/Ip/IpLanding.cs` | `"sprk_iprenewal"` added to `Tables` | The table carries the landing columns |
| `tests/Spaarke.ArchTests/IpLandingColumnGuardTests.cs` | `sprk_iprenewal` listed by name in `Unregistered` with the reason | No create-registry entry yet (task 063 adds the engine-output write path), so the landing columns cannot be declared writer-only in `RecordTableRules` yet; the generic create refuses an unregistered table, so no caller can write them. When task 063 registers the table, move it to the registered set with the landing columns writer-only and mapping-protected |
| Pinned lists in 7 tests (`ExternalCollaboratorRoleGuardTests`, `ExternalDocumentNarrowingGuardTests`, `RecordFamilyEdgesGuardTests`, `RecordOwnerAssignmentCensusTests`, `SecureChildLineageTests`, `RecordFamilyEdgesTests`, `ExternalVisibilityTests`) | `sprk_iprenewal` added | Each pins one of the lists above by exact content |
| `infrastructure/dataverse/ribbon/IpRibbons/ip-create-surfaces.json` + its README and `Merge-IpCreateRibbon.Tests.ps1` | `{ "table": "sprk_iprenewal", "hideWrites": true }` | The new Renewals subgrid on the right form must not offer Add New, Add Existing or Delete: a row written there skips the BFF. Needs the IpRibbons merge to be run again in the live step (not done here) |

No Dataverse privilege was granted live. No `sprk_issecure`, `sprk_accesspermission` or `sprk_containerid` column exists on the table, so `AccessPermissionTablesGuardTests` (22b) and the Redis eviction note do not apply.

## Decisions and deviations

1. **Currency is the platform's `transactioncurrencyid`**, created with the first money column (one per row, shared by the three money columns). No separate currency column. Verify checks it exists.
2. **`sprk_paidon` (date) is an addition beyond §9.2.** The fact contract 1.3.0 `renewal.lastPaidOn` and the completion Action's base date need a paid date. Flagged for the owner's veto; dropping it is a one-line change before the live apply.
3. **`sprk_basiskind` includes "Term expiry"** (contract 3.3 `basisDateKind` EXPIRY), besides filing, grant, registration and international registration date.
4. **Quote, order and invoice links are URL text columns (500)**, not lookups. If they should be lookups to ebilling's `sprk_invoice`, change the spec before the live apply (a lookup cannot be swapped for text afterwards without a migration).
5. **`sprk_agentconfirmedby` is text (100)**, not a lookup: an agent is often a person outside the user table.
6. **`periodKind` (ANNUITY, RENEWAL_TERM, MAINTENANCE) from the W3 payload is not stored.** A column for it would be a rule-shaped value; task 063 decides whether the BFF derives it. No Decision Record lookup either: task 064 decides.
7. **OQ-8 stamp columns:** only the two engine rule reference columns were added (`sprk_engineruleref` 100, `sprk_engineruleversion` 50). They are the only rule-named columns allowed, by name, and the detector fails on any third.
8. **Alternate keys.** `sprk_iprenewal_rightperiod` = right + design item + period number, and `sprk_iprenewal_source` = source system + source id. The design item is nullable, so Dataverse may not enforce the right + period rule for a whole-right row (a key with a null member is switched off, task 050 finding). **The one-row-per-period rule for a whole right is the BFF's (task 063).** `-Probe` records the actual behaviour as INFO and checks the per-design key.
9. **Entity size applied** is a local choice with the same four labels as the right's `sprk_entitysize`; a Pester test pins parity against `Set-IpRecordSchema.ps1`.
10. **Form: the decision group, outcome, pipeline and paid-on are read-only on the native form; the payer, the money and the agent confirmation are editable.** The project CLAUDE.md says users edit "decision, payer, money and pipeline fields", but the 2026-12-08 ownership split (`notes/ownership-split-rules-engine-2026-12.md`) says renewal decisions are recorded only through W5, and a native form save writes straight to Dataverse and would skip the Decision Record. I followed the ownership split. If the owner wants the pipeline editable by hand, remove `sprk_pipeline` and `sprk_outcome` from `RENEWAL_READ_ONLY` (one list, read by both the form XML and the script).
11. **The Renewals subgrid sits inside the existing `sec_dates` section** ("Dates and renewal"), which every filing type lists, so no section vocabulary and no `sprk_formsections` seed row changed. The IP Renewal form's sections are named `ren_*`, so the filing-type script never switches them.
12. **Views.** Three: the subgrid view, All Renewals and Renewals Awaiting a Decision. They sort by due date and one filters on the decision (four-value choice); the table is tiny (the next period of each right), so this is a documented exception to "indexed columns only". The new optional `Filter` key of `New-ViewXml` is tested with `ContainsKey` (a hashtable key named `Where` would collide with the `.Where()` method).
13. **Money control class.** The deploy script mapped Money to the Decimal control class; no existing form had a money column. Now `Money = {533B9E00-756B-4312-95A0-DC888637AC78}` (currency control). No other form is affected.
14. **Soft table dependency in the deploy script.** If `sprk_iprenewal` is absent at run time every renewal piece is dropped from the run and one PENDING line says so; `-Verify` then still passes for the rest. After step 1 the same script builds them. Chosen so the dry run works today and so the script never fails before the schema step.
15. **No solution ZIP, no unpacked source** (task 067); the form and views are authored in DEV by the script (ADR-027).

## Deferred items (not filed as GitHub issues, by the wave rules; the main session files them)

| ID | Title | Failure scenario | Owner |
|---|---|---|---|
| D1 | Whole-right one-row-per-period rule is not in the database | With a null design item the key `sprk_iprenewal_rightperiod` may not be enforced, so a second write of the same period for a right would succeed. No write path exists until task 063, which must check before create (or use an upsert on a computed key) | Task 063 |
| D2 | Secure Record Owners Read grant and refusal-probe evidence for `sprk_iprenewal` | Until `Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` runs, a renewal under a walled family cannot be owned by the Secure team (create refused `0x80040299`), so task 063's write fails closed for walled families | Owner (security-role change), before task 063 deploys; uac-r2 reviews the diff |
| D3 | Create-registry entry, landing columns writer-only, family stamp and container wiring for the new table | `RecordTableRules.Ip.cs`, `CoreAncestorResolver`'s stamp maps, its TypeScript mirror and `RecordContainerResolver` do not know the table. The edge registry rows say `Stamp` before anything stamps it. No write path exists, so no row can be wrong today | Task 063 (with uac-r2 review) |
| D4 | Renewals on a right with design items: the family compensation delete must remove renewal rows first | Both new lookups are Restrict, so a right with a renewal row cannot be deleted; a wizard rollback or a family compensation delete would fail with a dependency error once task 063 writes renewal rows | Tasks 063, 036 and 021's compensation path |
| D5 | IpRibbons merge must be re-run for the Renewals subgrid | `ip-create-surfaces.json` now hides Add and Delete on the renewal subgrid, but nothing is applied live until the ribbon is merged and imported through `ribbon-edit` (the 042 live step); until then the subgrid shows platform buttons that write around the BFF | Main session with the owner, in the 042 ribbon step |
| D6 | Task 054's views and the IP Right form rewrite are still `WOULD` in DEV | The deploy dry run shows the class, design item and designation views as missing and the right form as different: task 054 was merged without a live apply. Applying step 4 applies both tasks together | Main session with the owner |
| D7 | `periodKind`, Decision Record lookup and the payer / agent value sets are first guesses | The labels of payer kind (Provider, Agent, In-house), amount basis (Estimate, Actual) and pipeline (9 states) are this task's proposal from design §9.2; a different set after rows exist needs a data migration (a local choice is never edited by script). The owner may change them while the table is empty | Owner, before step 1 |

Fix-the-class check (Step 9.5 rule 6): the repeated defect shape is "a new right child added without the lockstep lists". One Grep for `sprk_ipdesignitem` across `src`, `config`, `scripts` and `infrastructure` (excluding tests and docs) lists every place a child of the right appears; the places this task did not wire are exactly D3. The guards that catch a missing list are `SecureFamilyConsistencyTests`, `RecordFamilyEdgesGuardTests`, `ExternalCollaboratorRoleGuardTests` and `RecordOwnerAssignmentCensusTests`; all fired in the fail-before run below.

## Adversarial self-check

- **Can a second period row for one right exist?** For a design right, no (key members right, design item, period, all SystemRequired except the design item). For a whole-right row, not by Dataverse alone (D1). The BFF (task 063) owns that rule; no write path exists today.
- **Can a future-period or rule column creep in?** The script's detector fails the dry run, the Verify and the Pester suite on any column matching the rule pattern outside the two named engine references, on the renewal table, the right, the family and the office table. The deploy form and views are covered by a second Pester test with the same pattern.
- **Can a person write a decision or a period around the BFF from the form?** The 27 engine-written columns are disabled in the form XML and locked again at run time; the jest test proves both lists agree with the schema script. A person could still call `Xrm.WebApi` or an import, as for every other IP table (the BFF is not the only door in Dataverse; the project accepts this and the guards watch product code).
- **Does the secure-list diff weaken access?** It adds the table as an internal-only child (`Never`, in `never` of the external role). It grants nothing live (D2).
- **Is a green guard hiding a gap?** Yes, as in task 050: the edge rows say `Stamp` and green does not mean the resolver stamps (D3).
- **Did the run touch anything it should not?** No DEV write of any kind. Only GET requests and `az account show`.

## Test results

- `tests/scripts/Set-IpRenewalSchema.Tests.ps1`: 28 passed. Fail before: 26 passed and 2 failed with the doc missing; three mutation runs (an injected `sprk_annuityrule`, a rule pattern with `schedul` dropped plus a third allowed rule name, an injected `sprk_nextperioddue`) turned 3, 2 and 4 tests red; the script was restored each time and the final run is 28/28.
- `tests/scripts/Deploy-IpMatterManagementUi.Tests.ps1`: 33 passed (21 existing + 12 new). Fail before: with the previous script restored, 21 passed and 12 failed.
- `tests/scripts/Merge-IpCreateRibbon.Tests.ps1`: 13 passed.
- `ipRightForm.test.ts` (jest, 37 tests, 4 new): 37 passed. Fail before: with the previous `sprk_ipright_form.js` restored, 33 passed and 4 failed. Run with the main checkout's `node_modules` through a scratch config (the worktree has none).
- `tests/Spaarke.ArchTests` full run: 3423 tests, 3420 passed, **3 failed, all the known failures** (ISS-039 seed, Core User linking ratchet, 022b). None names `sprk_iprenewal`.
- **Plumbing, fail before.** With the lists, config and tests in place but the four source files (`SecureChildLineage.cs`, `RecordFamilyEdges.cs`, `RecordFamilyReader.cs`, `IpLanding.cs`) restored to their previous text, a 191-test filtered run of the lockstep guards (`SecureFamilyConsistency`, `RecordFamilyEdgesGuard`, `ExternalCollaboratorRoleGuard`, `IpLandingColumnGuard`, `RecordOwnerAssignmentCensus`, `ExternalDocumentNarrowingGuard`) failed 5: the Task 182 negative control, the Task 182 lineage / role / census agreement, the Task 029d landing-column guard (the `Unregistered` entry names a table `IpLanding.Tables` does not list), the Task 070 RecordFamilyEdges pin and the uac-r2 191b communication-content guard. With the source restored: 191 passed, 0 failed.
- `tests/unit/Sprk.Bff.Api.Tests` filtered to `Domain`, `ExternalVisibility`, `CoreAncestor`, `RecordFamilyEdges`, `SecureChildLineage`: 8283 passed, 0 failed.
- `dotnet format whitespace --verify-no-changes` on the 12 changed C# files: clean. `dotnet build` of the BFF and ArchTests: 0 errors, 0 warnings.

## Open items for the main session

- TASK-INDEX: task 060 status cell should read `✅ [done]` (not edited here). Code is done; the live steps 1 to 4 are not, so the owner may prefer to mark it "code done, live pending".
- `docs/data-model/INDEX.md` has no row for the new doc (shared file; not edited, as for tasks 012 to 014 and 050).
- File the GitHub issues for D1 to D7.
- Task 051 (parallel) also edits the secure lists, the census and the landing guard (`Unregistered`): expect a textual merge conflict in `IpLandingColumnGuardTests.cs` and the pinned lists, resolved by keeping both sides (my line is one added entry per list).

rework: none task 060
