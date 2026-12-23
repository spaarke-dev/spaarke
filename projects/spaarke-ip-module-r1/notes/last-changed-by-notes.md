# Last changed by: slice 1 (2026-12-23)

`sprk_ipright.sprk_keychangebyid`, "Key Change By": the person whose change of the right's stage, key details or dates the application wrote. One definition in code: `Services/Ip/IpKeyChangePerson.cs`. Rulings: uac-r2, 2026-12-23.

## The rule

- An application write that changes a watched column sets the name to the checked person, or clears it when no person made the change, in the same request under the same row version.
- A write that restates what is stored leaves the name.
- A write made as the user (their own token, or impersonated) sets nothing: its audit row names them.
- The person is the server's own `systemuserid` of the caller, never a request or mapped value. An unresolved person is refused by the route.

**Reading the audit history.** (a) The audit row's user is a person: that person made the change. (b) It is the application: the name is the column's value in that row, or, when the row does not list the column, its latest value before it. (c) That value is empty: an automatic change or an import.

**A screen shows the column as "last changed by" only once key fields are written as the application too.** Until then the timeline reads the audit history by the rule above. No external route or export returns it.

**Watched columns:** stage, closed reason, lifecycle, ST.27 state and stage, the two approved-to-file-by lookups, the approval date, the two base dates, and the key fields (office, IP type, filing type, application and international number, family, parent, entity size, mark form, kind of mark, register). The family stamp (`sprk_regardingipfamily`) and the normalised numbers are copies derived from a watched column and are not watched.

## Inventory: every path in `src/server` that writes a watched column

| Path | Columns | Written as | The checked person | Name in this slice |
|---|---|---|---|---|
| `IpStageChange.WriteStageAsync` (move, routine close, reopen, approval) | stage, closed reason, status, approval | application | `CallerOnRight.ActingUser` (WhoAmI under their token) | Set when a value changes |
| `IpStageChange.CloseNonRoutineAsync` → `DecisionRecordWriter.CommitIpCloseAsync` | stage, closed reason, status | Ontology writer identity | the same | Set; the re-send of a close already held writes nothing |
| `IpBaseDateChange.ApplyAsync` (plain update, and the transaction with the creating Action) | base dates | application | WhoAmI in `CallerWriteAsync` (added here) | Set when a date changes |
| `RecordCreationService` create, one right or the wizard's members (`IpWizardMemberWriter`) | all but the closed reason | application | `RecordOwnerResolution.CreatedByPerson`, else the caller of step 1 | Set |
| `RecordCreationService.RepairAsync` (field mapping onto a stored right, fill-only) | the approval columns only; the rest are fixed after create | application | none | Cleared when a watched column is filled |
| `IpKeyFieldChange` (PATCH, and the family move) | key fields, parent, family | the user | the user | Nothing (audit row names them) |
| `RecordOwnershipResolver.PutBackFilingAsync` (a family move whose owner assignment failed) | family | application | to be passed in by the key-field change | Later: key-field slice |
| `DataverseUpdateHandler`, `UpdateRecordActionCore` (playbook Update Record) with a person | approval columns only | the person, impersonated | the person | Nothing |
| The same two, with no person | approval columns only | application | none | Later: DEF-44 |
| Field-mapping push, child-record PATCH, AI update | approval columns only | the user | the user | Nothing |
| Import (onboarding), lapse sweep (064f), engine W2, grant and registration dates | their own | application | none / none / none / the caller | Not in the repository yet; each joins in its slice |

The generic paths can reach only the three approval columns: every other watched column is writer-only or fixed after create (`RecordTableRules.Ip.cs`, pinned by `IpKeyChangePersonGuardTests`).

## Enforced by

`tests/Spaarke.ArchTests/IpKeyChangePersonGuardTests.cs`: every application writer of a watched column, with controls for a write that sets, one that clears and one with neither; the later writers named with a reason, stale entries fail. It also requires every watched column to be audited in the solution source, and refuses field security on a column compared on the caller's read (all but stage, lifecycle and closed reason).

**Known limits.** The writer scan does not see columns built in another type, raw Web API JSON, a table name passed as a parameter, or a new write inside a reviewed type that uses only its listed columns. The field-security check reads the solution source, not an environment: the field-security script's `-Verify` reports that. A caller without Write whose identity can't be read either gets 500, not 403. `Set-LookupAudit` sends the whole column back: in a new environment an old metadata read could set `sprk_familyid`, made required just before, back to optional. The check at the end of `-Apply` reports that as FAIL and a second `-Apply` repairs it; keep the order, because the other way round could switch the audit off with only an INFO line.

## Order of the live steps (each on the owner's go)

1. **The column first, then the BFF.** A stage change, a base-date change and a create of a right all write the column, so the environment must have it before a BFF with this change is deployed there. `scripts/Set-IpRecordSchema.ps1 -Apply` creates it; the solution source carries it for the next SpaarkeMaster release (version not bumped here). Check in the same step that the BFF's own identity and the Ontology writer can write it.
2. Audit: a new lookup is not audited, so the same `-Apply` turns on the audit of the lookups in `$AuditedRightColumns` (the name, stage, closed reason, both approvers, family, filing type, office and parent; the dry run names each one that is off). `-Verify` reports the organisation, table and column settings and changes none. A setting counts as on only after the live check: two changes by one person, then an automatic one.
3. Column security: a later slice. Only the writer profile creates or updates the column; everyone who reads the right reads it; `-Verify` proves both halves. Both identities that write it need the profile: the BFF and the Ontology writer.
4. The runbook states the audit retention period of the customer's organisation.

## Open

- **DEF-44 (#4446)** decides whether the three approval columns become fixed after create. If yes, the two generic updates leave the guard's list with no code change. If no, both compare the write with the stored values and clear the name on a change.
- **The put-back of a family** after a failed owner assignment joins with the key-field slice, which also brings the caller to that write.
- **An import that later updates a right** clears the name (ruling 9): the import writer calls `IpKeyChangePerson.Clear` when a watched value changes.
- **uac-r2:** the stage change's reviewed column list is now nine (`IpStageChangeFieldSecurityGuardTests`), and the base-date route asks WhoAmI. The acting user's own lookup is not put to the caller's AppendTo check: it is the server's record of them, not a value they chose.
- **Compared with the caller's read.** Whether a write changes a value is decided on the right as the caller read it. A column secured against that caller reads as empty; the stage, lifecycle and closed reason are compared with the application's read first (DEF-40 (c)). If the approval columns or the dates are ever secured for reading, compare them the same way.
- The solution source marks the audited columns; nothing here was applied or checked in an environment.
