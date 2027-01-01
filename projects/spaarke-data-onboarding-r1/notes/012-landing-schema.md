# Task 012 - landing columns, alternate keys, choice values, labels: notes

**Status 2026-12-25: applied on DEV and verified** (owner's go in chat that day). The evidence is in "Live run on DEV" below; the sections after it describe the state before the run.

## Live run on DEV, 2026-12-25

- Dry run right before it: exit 0, 46 to create, 0 to change, no conflict. Live run: exit 0, **46 created, 0 changed, 0 skipped**. Second live run: exit 0, **0 created, 0 changed, 46 skipped**, "Nothing to create or change".
- Verify: all columns, lengths, DateTimeBehavior, options, lookups and keys read back as planned.
- The option values of `sprk_event.sprk_source` on DEV were 0, 1, 2, 3 and 5 (Engine) before the run; 4 (Migration) was free and is now added.

| Table | Rows | Key Active after | Empty-pair rows |
|---|---|---|---|
| `sprk_organization` | 6 | 1:27 | 6 of 6, no collision |
| `contact` | 28 | 1:25 | 28 of 28, no collision |
| `sprk_matter` | 67 | 1:23 | 67 of 67, no collision |
| `sprk_project` | 38 | 1:20 | 38 of 38, no collision |
| `sprk_event` | 154 | 1:17 | 154 of 154, no collision |
| `sprk_communication` | 456 | 1:15 | 456 of 456, no collision |
| `sprk_document` | 835 | 1:13 | 835 of 835, no collision |

The keys were created one after another and polled together, so the times differ by when each was created, not by row count. Build time on a customer-sized table is still unmeasured (M-ON-5).

## State before the run (2026-12-08)

Status 2026-12-08: script, fake-Dataverse tests and docs are done. **The DEV live apply is pending the owner's OK, and cannot start before task 011 is applied** (`sprk_importbatch` does not exist in DEV; the script refuses a live run with exit 2 until it does). Nothing was written to Dataverse.

## Live state read (read-only Web API GET with Consistency: Strong; the Dataverse MCP `describe` was refused again: "not entitled")

| Table | Rows | Existing alternate keys (status) | Name collision with the new columns, lookup or key |
|---|---|---|---|
| `sprk_organization` | 6 | none | none |
| `contact` | 28 | `sprk_ExternalObjectIdUniqueKey` (Active) | none |
| `sprk_matter` | 60 | `sprk_MatterNumber` (Active) | none |
| `sprk_project` | 34 | `sprk_ProjectNumber` (Active) | none |
| `sprk_externalidentifier` | 0 | `sprk_externalidentifier_firm_type_value_record` (Active) | none (no longer a target: owner decision Q-O5) |
| `sprk_event` | 143 | none | none |
| `sprk_communication` | 425 | `sprk_InternetMessageIdKey` (Active) | none |
| `sprk_document` | 744 | `sprk_ComposeTransientKey`, `sprk_EmailActivityKey`, `sprk_graphitemid_uk` (all Active) | none |
| `sprk_importbatch` | absent | - | task 011 not applied |

The seven landing tables that get source keys (`sprk_organization`, `contact`, `sprk_matter`, `sprk_project`, `sprk_event`, `sprk_communication`, `sprk_document`) are user-owned and exist; every one has far fewer than 10 keys, so a slot is free. (`sprk_externalidentifier` is listed for the record only: it left R1, Q-O5. `sprk_invoice` is not in the table: it gets the `sprk_importbatch` lookup only, no keys and no source columns, owner decision E-4.) The counts come from `$count` (exact below 5,000), so the key builds on DEV are small (hours-long builds are a customer-environment risk, not a DEV one). `sprk_event.sprk_source` is a **local** choice (`sprk_event_sprk_source`): 0 User, 1 System, 2 Workflow, 3 External; 4 is free. No column on `sprk_event` or `sprk_document` matches migrated / content / missing / legacy / label (`sprk_document` has only `sprk_sourcetype`, `sprk_sourcestandard`, `sprk_classificationsource`, which are different names). `sprk_event` carries 192 attributes and `sprk_document` 214. No landing, legacy-label or content-not-migrated name exists anywhere, so no POML escalation trigger fires.

## Dry run (DEV, read calls only)

`pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -DryRun` -> exit 0: **51 would-create** (8 tables x 5 = 40, plus `sprk_legacytypelabel`, `sprk_contentnotmigrated`, option 4, and 8 keys), 0 changed, 0 skipped; no write call; section 0 printed the table above and noted that `sprk_importbatch` is absent (the dry run assumes it will exist; a live run refuses). Keys are planned in design 6.2 order: organization, contact, matter, project, externalidentifier, event, communication, document. **Superseded (2026-12-15, Q-O5 and E-4):** this run predates both decisions. A dry run now plans 46 would-create: 7 source-key tables x 5 = 35, the `sprk_invoice` lookup, `sprk_legacytypelabel`, `sprk_contentnotmigrated`, option 4 and 7 keys (organization, contact, matter, project, event, communication, document). Re-run the dry run before the live apply.

## Tests

`tests/scripts/Setup-OnboardingLandingSchema.Tests.ps1` (Pester 3.4, 26 tests; 30 since task 016 part C, see "Amendment" below) against a stateful fake Dataverse (`tests/scripts/fixtures/Invoke-OnboardingLandingSchemaAgainstFake.ps1`): dry run writes nothing and lists everything; a live run on a fresh world creates everything, waits, verifies, and **a second run writes nothing**; `sprk_sourceasof` is created with an explicit behaviour and Verify fails when it reads back otherwise; the empty-pair check reports PROVEN / NOT PROVABLE per table; exit 2 before any write for option 4 taken, label at another value, wrong existing DateTimeBehavior or length, missing batch table, a full key table, a key name used on other columns; exit 3 for a key that ends Failed (names the table) and for one that already is Failed (before any write); exit 4 for a key still building when the wait ends (no DELETE, no re-create). Mutation check: neutralising the DateTimeBehavior check and the exit-3 mapping made 4 tests fail; restored, 26 pass.

## Decisions and deviations from the POML

1. **Own key routine instead of `Add-AlternateKey`.** The shared module's helper waits a fixed 400 s and throws a plain error on Failed, so it cannot give "bounded by `-KeyWaitMinutes`", exit 3 naming the table, or exit 4. The script creates every key first (parents first), then polls all of them together, reporting each table's elapsed time and row count. Existing keys by name or by attribute set are recognised; a name used on other columns, or 10 keys already, exits 2.
2. **Exit codes.** 0 done, 1 error or failed Verify, 2 escalation (before any write), 3 key Failed, 4 key not Active within `-KeyWaitMinutes` (new; the POML names 2 and 3 only). A key that is Pending or InProgress is only waited for.
3. **Empty-pair check (ontology-r1 binding constraint) is in Verify, after the keys are Active.** Per table it counts rows with both `sprk_sourcesystem` and `sprk_sourceid` null; two or more such rows plus an Active key is PROVEN (the index built over them), fewer is reported NOT PROVABLE (a warning, not a failure). On DEV today every source-key table should prove it, because every existing row predates the columns (`sprk_externalidentifier`, with 0 rows, is no longer a target: Q-O5). Precedent: the ebilling D-68 key on `sprk_externalidentifier` already accepted rows with empty key columns (checked live, see that page). Record each table's line here after the live run. The check covers existing rows; the writer must store **null, never an empty string** (documented in the contract page) so new native rows behave the same.
4. **`DateTimeBehavior`.** Set to UserLocal in the create body, refused (exit 2) on an existing column with another behaviour, and read back on all seven source-key tables in Verify (a created column that reads back otherwise fails the run with exit 1).
5. **Second key on `sprk_externalidentifier`: withdrawn.** Owner decision Q-O5 (2026-12-10) removed the table from `$Targets`; it gets no landing columns and keeps the D-68 key as its only key.
6. **Lookup relationship names** follow task 011's shape: `sprk_{table}_importbatch_importbatch` (`sprk_contact_importbatch_importbatch` for contact). The lookups are RemoveLink and have no Related-menu entry (DoNotDisplay) on the batch table.
7. **One entity-scoped publish** of the eight tables (the seven source-key tables and `sprk_invoice`) when something changed; the local option on `sprk_event` is part of that publish.
8. **Column security.** None of these columns is field-secured: Dataverse refuses an alternate key on a secured column. The columns are protected by the write path (only the onboarding writer writes them), as in the contract page. If uac-r2 later wants the lookup secured, the key columns must stay unsecured.
9. **Key size.** The two key columns total at most 150 characters (300 bytes), far below the 900-byte index limit.

## Pending owner OK: the live DEV apply

Preconditions: the owner's OK in chat; **task 011 applied in DEV first** (`Setup-OnboardingBatchSchema.ps1 -Apply`, notes/011-batch-schema.md); the main session has recorded ontology-r1's answer on the column names in `notes/decisions.md` (the answer exists: coordination-log.md, reply from ontology-r1, 2026-12-07, "All four pointer columns match") and told spaarke-ip-module-r1 when `sprk_importbatch` lands.

```
pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -DryRun    # once more, after 011 is applied: the batch note disappears
pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -Apply     # live; waits up to 180 min for every key to be Active
pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -Apply     # 2nd run: must print "Nothing to create or change", exit 0
```

Then: copy the "Key build report" (per-table elapsed time and row count) and the empty-pair lines into this file (evidence for M-ON-5), read back one table with `describe`, update `docs/data-model/onboarding-landing-contract.md` status from Draft to Current, TASK-INDEX row 012 to `✅ [done]` and the POML status to `complete`.

If a key reports Failed (exit 3) or is still building (exit 4): stop and report; do not delete rows or the key (POML escalation).

## Noticed, not done (outside this task)

- Dataverse MCP `describe` is refused for this user on DEV ("not entitled") - read-only Web API GETs were used instead (same as task 011).
- Task 011's note asks to tell spaarke-ip-module-r1 when `sprk_importbatch` lands (coordination-log "ACTION"); that belongs to 011's live step.

## Q-O5 dependency (main session, 2026-12-08)

**Resolved.** The owner answered Q-O5 "drop" (2026-12-10). Task 016 part C (2026-12-15) removed `sprk_externalidentifier` from `$Targets` and fixed the contract page and `sprk_externalidentifier.md`, before any DEV apply.

## Amendment: task 016 part C (owner decisions Q-O5 and E-4, 2026-12-15)

- **Q-O5.** `sprk_externalidentifier` is no longer a target: no landing columns, no lookup, no `sprk_externalidentifier_sourcekey`. The script, the fake fixture and the Pester counts were updated (landing columns and keys 8 -> 7; key order organization, contact, matter, project, event, communication, document; the NOT PROVABLE example is now a one-row `sprk_organization` in the fixture).
- **E-4 (2026-12-14).** `sprk_invoice` gets the `sprk_importbatch` lookup **only** (RemoveLink, DoNotDisplay, relationship `sprk_invoice_importbatch_importbatch`): no source-key columns, no alternate key. The script holds a per-table spec (`$SourceKeyTargets`, `$LookupOnlyTargets`): pre-flight checks the invoice lookup like every other (conflict -> exit 2) but plans no key; phase 1 creates only the lookup; phases 2-3 and the empty-pair check run over the source-key tables only; Verify reads the invoice lookup back (target and RemoveLink) and fails if any target's lookup was not planned. New Pester tests: the dry run lists the invoice with the lookup only; the live run writes nothing else to `sprk_invoice`; Verify fails (exit 1) when the invoice lookup reads back with another delete behaviour; nothing names `sprk_externalidentifier`. 30 tests pass; against the HEAD script 23 of them fail.
- MigrationGuard (task 016) guards `sprk_invoice` on this lookup only; its readers select it only where it exists, so the BFF keeps working before this apply.
