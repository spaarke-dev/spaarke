# Task 405h: the engine Task seal

This file holds the requirements, the proofs and the live steps of each slice. Slice 1 is below; later slices add their own sections.

## Slice 1: schema script, `-Verify`, start of sealing

Status: built, not run against any environment. Every live step is the owner's go in uac-r2's session.

Files:
- `scripts/rules/Deploy-RulesEventSchema.ps1`
- `tests/scripts/Deploy-RulesEventSchema.Tests.ps1`
- `src/dataverse/solutions/SpaarkeMaster/environmentvariabledefinitions/sprk_RulesSealStartedOn/environmentvariabledefinition.xml` (definition only)

`Entity.xml` and `FieldSecurityProfiles.xml` are exported after the live step. They are not edited by hand.

### What is required

- `sprk_event.sprk_engineseal`: text 100, audited, field-secured from the moment it exists.
- Read, Create and Update on it belong to "Spaarke Rules Engine Field Writers" only. The members of that profile are the BFF application users only. The platform's System Administrator profile is the one exception, matched by its fixed id. The column is not shared on any single record.
- The start of sealing is one value per environment, `sprk_RulesSealStartedOn`: a UTC instant, recorded once, taken from Dataverse's own response.
- No script writes a seal, and rows without one are not backfilled.

### A valid start of sealing

One start, recorded once. A start is valid only when all of these hold:

1. there is exactly one definition of `sprk_RulesSealStartedOn` (text, no default value);
2. it has exactly one value row;
3. that row has the fixed id `405b5ea1-0000-4000-8000-000000000001`;
4. the row's `modifiedon` equals its `createdon`, and both are there;
5. the value is a UTC instant in the one form `yyyy-MM-ddTHH:mm:ssZ`;
6. it is not later than Dataverse's own time at the read;
7. it differs from the row's `createdon` by at most one minute, either way;
8. the row's `overriddencreatedon` is empty.

`-Verify` and `-RecordSealStart` use one function for this, `Get-SealStartGaps`, which names each point that does not hold. It takes the points in order: when point 1 does not hold it names only that, and the points about the row are judged once point 1 holds.

Requirement for every reader in slices 2 to 4: use the same eight points. Without a valid start (also when it cannot be read), the reader fails closed with its own code and logs an error. Rows older than the start are then not treated as fine.

The daily check shows the start, and reports when it differs from the one it last saw.

Nobody adds the value to a solution in the maker portal. The solution holds the definition only.

### Repairing a start that is not valid

The scripts never replace or delete a value. A repair is done by hand, in this order, with the commands as written under "Live commands":

1. The owner's go in uac-r2's session, with the reason. Record the old row's value, `createdon` and `modifiedon` first, outside git.
2. Stop the engine jobs. They stay stopped until step 3 ends the repair or step 7 is done.
3. If point 1 does not hold, correct the definition first, in place. Delete neither the definition nor the value row. Then run `-Verify`, which now judges the row as well:
   - Both parts PASS and the start is the one of step 1: the repair ends here. The recorded start stands and its row is kept. Start the jobs.
   - Part 2 names other points: go on with step 4.
   - Anything else, or a definition that cannot be corrected in place: stop and ask uac-r2.
4. Before anything is deleted, list every engine row created since the earliest known start that has no valid seal. Settle or record each one.
5. Delete the value row by hand, only when point 1 holds and another point does not. The script has no switch for it.
6. Run `-RecordSealStart`, then `-Verify`. Both parts must PASS.
7. The daily check reports that the start changed. A person confirms it against the record of step 1. Then start the jobs.

Rows from before the repair keep their own seal and are verified by it. The start decides only how a row without a seal is reported; it never makes such a row trusted. A use of the start for anything else in slices 2 to 4 goes to uac-r2 before it is built.

### What `-Apply` does, in order

1. Checks, before any write: the existing choices; the writer profile and its members; what already exists of the column, its permissions and its shares; the environment variable definition. A conflict is exit 2 with nothing written.
2. Creates the columns that are missing. `sprk_engineseal` comes last, and its create request sets `IsSecured` and `IsAuditEnabled`.
3. Reads the column back until it reads as secured, then grants the writer profile read, create and update.
4. Alternate key, then the `sprk_source` option.
5. The environment variable definition, in the solution, with no default value. `-Apply` never writes the value.
6. Publishes `sprk_event`.

If the grant fails, the run stops with exit 1 and the column stays secured. A re-run grants what is missing. This differs on purpose from `Invoke-ColumnSecurity` in `Deploy-RulesPolicyStoreSchema.ps1`.

The script does not create the profile, change its members, change an existing permission or share, or secure a column that already exists. Each of these is an owner decision (exit 2).

In a new environment `Deploy-RulesPolicyStoreSchema.ps1 -Apply` therefore runs before this script, because it creates the profile.

### How `-Verify` judges

| Part | Passes when | Fails when |
|---|---|---|
| 1, column checks | every column, the key and the option are as planned, and the field security is exactly as required above | anything differs, or a read fails |
| 2, start of sealing | the start is valid, as defined above | any of the eight points does not hold (named as described above), or a read fails |

Part 2 is judged only when the column exists. Each part is reported on its own line. The exit code is 0 only when both pass.

The answer counts only for a System Administrator of the environment. `-Verify` and `-RecordSealStart` say so on every run, before the first part, and a PASS says "as the signed-in account reads". The script does not check the account: a role can also be held through a team, so a small check would not be certain.

`-RecordSealStart` runs part 1 itself and is refused until it passes. It does not depend on part 2. It says `RECORDED` or `ALREADY RECORDED` only when the stored start is valid; otherwise it names what is wrong and exits 1. It never replaces or deletes a value. It sends the create once: after a failure, run it again, and it takes the time of that moment.

### Criteria and tests

All in `tests/scripts/Deploy-RulesEventSchema.Tests.ps1`, against an in-memory Dataverse.

| Criterion | Test |
|---|---|
| `-Verify` passes on a correct setup; System Administrator does not fail it | "passes on a correct setup, with the System Administrator profile holding its own permission" |
| Column missing | "fails when the column is missing, and does not judge the start then" |
| Wrong shape, not secured, writers' grant missing or incomplete, granted by another profile, a member that is not a BFF application user | "fails in part 1 only, and names it", one case each |
| Start missing, not valid (each of the eight points), or cannot be read; `-RecordSealStart` then reports no success | "fails while part 1 passes, and changes nothing", one case each |
| Exactly one minute passes, one second more does not | "passes a start exactly one minute from its row ...", and the two 61-second cases of the test above |
| `-RecordSealStart` applies the rule to its own write | "reports no success for its own write when the stored start is not valid ..." |
| The column shared on a record, or shares not readable | "fails in part 1 only, and names it"; before a write: "checks the field security before the first write" and "asks for shares before the first write only when the column exists ..." |
| Only the start missing: column checks pass and `-RecordSealStart` works | "runs when the missing start is the only thing -Verify reports ..." |
| A failed grant leaves the column secured | "a failed grant stops with exit 1 and leaves the column secured ..." |
| Two writer profiles with the same name | "checks the field security before the first write" and "fails in part 1 only, and names it" |
| A member of the profile is named by its id only | the same two tests; for the neighbour script "stops (exit 2, nothing written) when the writer profile exists with a human member" |
| The output says for which account the answer counts | "says for which account the answer counts, whatever the answer is ..." |
| The script requires PowerShell 7 | "the script requires PowerShell 7 before it runs anything" |
| Created already secured | "the create request itself secures and audits the column ..." |
| Start written once, also after a rollback and redeploy | "a second run keeps the first time ..."; "two runs at once record one time ..." |
| `-RecordSealStart` writes nothing while the definition is not as required | "writes nothing while the definition is not as required and there is no value row", one case each |
| The definition is created in the solution | "-Apply creates the definition in the solution, with no default and no value" |
| `-RecordSealStart` refused before the column checks pass | "is refused until the column checks pass, and writes nothing" |
| No BFF code writes the variable; the solution folder has no default and no value | "the start of sealing in the repository", with controls |
| A re-run changes nothing | "a second run creates nothing and changes nothing (idempotent)" |

### Platform facts

| Fact | Source |
|---|---|
| `IsSecured` can be set in the create request of a column | `AttributeMetadata.IsSecured` is get and set (Microsoft Learn, .NET API reference). Learn shows only the update of an existing column, so this rests on repository precedent: `scripts/Set-ExternalAccessContactSecuritySchema.ps1` sends it in the create request, was applied on DEV, and its `-Verify`, which reads the columns as secured, passed (`projects/spaarke-SPA-external-access-platform-r3/notes/contact-identity-dev-rollout-record.md`). That record does not show the create on its own, so the script reads the column back, and live check L1 repeats it. |
| A permission is 0 (not allowed) or 4 (allowed); profiles hold users and teams | Learn, "Column-level security by using code" |
| The System Administrator profile has the fixed id `572329c1-a042-4e22-be47-367c6374ea45` | same page; it is system managed (Learn, "Use field security to control access to field values") |
| A grant right after the create can be refused for a short time, as "is NOT secured" (0x8004f508) or "doesn't contain attribute" | `scripts/Set-AccessInheritanceSchema.ps1`, from earlier runs on DEV. Retried 12 times, 5 seconds apart. |
| A definition needs no default value; type 100000000 is text; a value is a separate row | Learn, "Environment variables overview" and the `environmentvariabledefinition` and `environmentvariablevalue` table references |
| A second create with the same row id is refused (`0x80040237`) | Learn, "Web service error codes". The value row has one fixed id, so there is one start. |
| The id of a new row can be chosen by the caller | Learn, "Create a table row using the Web API"; the value table lists `EnvironmentVariableValueId` as writable |
| `Invoke-RestMethod` returns a JSON text that looks like an instant as a `DateTime`, which hides its form | measured on PowerShell 7.6 against a local listener. The value row is therefore read as text, and the test stand-in answers with text. |
| A share of a secured column on one record is a row of `principalobjectattributeaccess` (entity set `principalobjectattributeaccessset`); `attributeid` holds the column's `MetadataId` | Learn, "Column-level security by using code" and the table reference |
| `createdon` and `modifiedon` of a value row are read-only; `overriddencreatedon` is writable, so it must be empty | Learn, `environmentvariablevalue` table reference. That `createdon` and `modifiedon` are equal right after a create is live check L2. |

### Checks that need the live environment

- L1: the new column reads `IsSecured = true` straight after its create. The script checks this and stops with exit 2 if it does not hold.
- L2: Dataverse accepts the fixed id for the value row, the new row's `modifiedon` equals its `createdon`, and a second `-RecordSealStart` reports the stored time. Look at this on DEV first: if the platform writes the two times a second apart, stop and ask uac-r2. That is not a repair.
- L3: the recorded time and the row's `createdon`, both printed by the script, are at most one minute apart. The script checks this.
- L4: after the first sealed row exists (deployment step 7), an ordinary user who may see audit history, not an administrator, sees the seal neither on the row nor in its audit history. If the seal shows there, stop and ask uac-r2.
- L5: the solution export holds the definition with no default and no value, the column with `IsSecured` 1, and the writers' permission.

### Live commands

Run from the repository root in PowerShell 7 (`pwsh`), signed in with `az login` as a System Administrator of the environment. Every command names its environment with `-EnvironmentUrl`, on DEV too: without it, `$env:DATAVERSE_URL` decides. Put the environment's own URL for `<url>` (DEV: `https://spaarkedev1.crm.dynamics.com`) and check it in the `Environment:` line of the output. Outside DEV, also add `-BffApplicationIds <that environment's ids>` to every command.

| Step | Command | Expected |
|---|---|---|
| 1 | Count the rows of `sprk_event` with `sprk_source` = 5 | Outside DEV: 0, otherwise stop for a ruling |
| 2a | `pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -WhatIf -EnvironmentUrl <url>` | exit 0. On an environment that has the earlier columns, `created : 3`: the column, its permission and the definition |
| 2b | `pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Apply -EnvironmentUrl <url>` | exit 0, `CREATED sprk_engineseal`, `GRANTED`, `CREATED environment variable definition`, `created : 3` |
| 2c | `pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Apply -EnvironmentUrl <url>` again | exit 0, `created : 0`, `skipped : 28` |
| 3 | `pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Verify -EnvironmentUrl <url>` | exit 1. `Part 1, column checks: PASS`, and `Part 2, start of sealing: FAIL. the start of sealing is not recorded`. Any other failure stops the rollout. |
| 4, 5 | Stop the engine jobs; deploy the sealing build (slices 2 to 4) | the old process has stopped |
| 6a | `pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -RecordSealStart -EnvironmentUrl <url>` | exit 0, `RECORDED: sealing started on <UTC time>` |
| 6b | `pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -RecordSealStart -EnvironmentUrl <url>` again | exit 0, `ALREADY RECORDED`, the same time. If 6a or 6b ends with exit 1 and `there is no valid start of sealing`, stop: the named points need an owner decision (see "Repairing a start that is not valid"; first L2 for `was modified after it was created`). The one exception is `is in the future` straight after 6a: wait a few seconds and run it again. |
| 6c | `pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Verify -EnvironmentUrl <url>` | exit 0, both parts PASS |
| 7, 8 | Create and check one engine row (L4); start the jobs | see the task's deployment order |

After step 3, export the solution source and review it as a separate change.

### Rollback

- Schema: nothing to roll back. The column is optional and unused by an older build. Never un-secure it. If the grant failed, fix the cause and run step 2b again.
- Build: after a rollback to a build that does not seal, the engine jobs stay off until a sealing build is back.
- Start of sealing: a rollback, a redeploy or a later sealing build does not change it and does not record it again.

### Proof

- `tests/scripts/Deploy-RulesEventSchema.Tests.ps1` (Pester 5.7.1): 128 passed, 0 failed. `tests/scripts/Deploy-RulesPolicyStoreSchema.Tests.ps1`: 7 passed, 0 failed.
- First version of slice 1, against the script as it was before this task: 63 of its 97 tests failed.
- Seeded defects, one at a time, each caught by at least one test: 21 for the first version (secured create, read-back, checks before the first write, the grant, each column check, the start of sealing, `-RecordSealStart`) and 21 for the rule for a valid start and the shares (each point left out, the limits of one minute and of Dataverse's own time from both sides, the create sent more than once, shares ignored by `-Verify` or by `-Apply`, shares not filtered on the column), and 3 for `overriddencreatedon` (not asked for, its value ignored, its absence from the answer ignored).
- Review fixes: 15 more seeds, one at a time, each caught (a member named by its name, alone or beside its id, in both scripts; the solution header; the check of the definition before the value is written; two profiles with the same name; the PowerShell version; the statement about the account and the wording of each PASS).
- `ScriptMetadataStrongConsistencyGuardTests` (2 tests) passes; it covers scripts that read `IsSecured`.
