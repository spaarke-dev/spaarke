# Task 042 notes — records index fills organizations and people

Status: BUILT (2026-12-09, third run). The first two runs stopped at the POML escalation (which lookup means "organization" or "person", then a column check that found `sprk_billingresponsible` targeting an organization, no billing-contact column, and `sprk_assignedoutsidecounsel` absent from the solution). The owner answered "yes, go ahead" to the recommendation (POML criterion, commit 199faaada6). The POML `<status>`, TASK-INDEX.md and `current-task.md` are not edited by this run.

## What was built

- `RecordSyncJob.cs`: `EntityConfig` gained two optional members, `PersonLookups` and `OrganizationLookups` (the `_<name>_value` select forms). `SelectFields` of matter, project, invoice and contact gained those columns. `MapToSearchDocument` fills `Organizations` and `People` from each column's `@OData.Community.Display.V1.FormattedValue` annotation (`ReadLookupNames`: column order, trimmed, repeats removed ignoring case with the first spelling kept, nothing added for an empty lookup or one with no annotation). The TODO is gone. The `Prefer` text is the shared constant `RecordSyncJob.FormattedValuePreference`.
- `DataverseIndexSyncService.cs`: the admin re-sync's `HttpClient` now sends the same `Prefer` header (include-annotations only; its page size is untouched), so a MergeOrUpload from it carries the names instead of wiping them.
- Final mapping (owner, 2026-12-09):
  - sprk_matter and sprk_project: people = `sprk_assignedattorney1`, `sprk_assignedattorney2`, `sprk_assignedparalegal1`, `sprk_assignedparalegal2`, `sprk_assignedtointernal`, `sprk_assignedtoexternal` (contact); organizations = `sprk_assignedlawfirm1`, `sprk_assignedlawfirm2`, `sprk_billingfirm`, `sprk_billingresponsible` (sprk_organization). No billing contact. No `sprk_assignedoutsidecounsel`.
  - sprk_invoice: organizations = `sprk_vendororg`; people empty.
  - contact: organizations = `sprk_organization`; `parentcustomerid` ignored (still selected, as before); people empty.
  - account: both empty; its select and sync are unchanged.
- No per-record request, no `$expand`, page size 200 unchanged (ADR-016), no names in logs (ADR-015), index schema unchanged. Placement Justification for the PR: BFF, existing scheduled job and existing admin service, no new host or type; no package change, so no publish-size delta.
- Docs: `docs/architecture/AI-SEARCH-INDEX-CATALOG.md` gained "Party names on the records index".

## Tests

- `tests/unit/Sprk.Bff.Api.Tests/Services/Jobs/RecordSyncJobTests.cs` (14 new): matter with law firm + attorney; billing firm + billing responsible (and no outside counsel or billing contact in the select); matter and project with all ten lookups, in order; empty lookups still indexed (matter, project); lookup id with no annotation adds nothing; duplicates ignoring case; a name with a comma kept whole; invoice (vendor in, creator not in people); contact (own organization in, parentcustomerid ignored, people empty); account (both empty, select unchanged; this is the rewritten criterion-3 test, "entity type with no party lookups"); every mapped lookup is selected in `_x_value` form; the sync logs no names.
- `tests/integration/regression/Issue3655_RecordsIndexOneWriterTests.cs` (15 new): every path writes the catalogue's names for every record type (the in-memory Dataverse answers the annotations only to a request that sends the `Prefer` header, so the admin path without it would fail); matter and project fill ten names; the admin bulk, incremental and single-record reads each send the `Prefer` header and the MergeOrUpload keeps the names; the job reads three records in one request (query count per page unchanged), with the new columns in `$select`, `$top=200`, no `$expand`, and the `Prefer` header with include-annotations and `odata.maxpagesize=200`.
- `tests/Spaarke.ArchTests/InvoiceMoneyColumnsAppOnlyWriteGuardTests.cs` (reviewed-readers list): the first full ArchTests run failed one test, "166 K4 C1", because `RecordSyncJob` now names `sprk_vendororg` (one of the seven field-secured invoice columns). It only reads the invoice's firm name app-only and writes nothing, so it is added to `Readers` with a one-line reason (the test's own rule for a new reader).
- Results (run in-repo, no `--artifacts-path`): affected BFF unit/regression tests (RecordSyncJob, Issue3655, Issue3321, DataverseIndexSync, RecordSearch, RecordMatch) 303 passed, 0 failed (29 of them new); `Spaarke.ArchTests` 3139 passed, 0 failed (after the Readers entry; the run before it had that one failure). Note: with `--artifacts-path` outside the repo, the 5 schema-walk tests of Issue3655 cannot find `infrastructure/ai-search` and fail; that is the harness path, not the change.

## Verification of the 2026-12-09 mapping (second run)

Sources: `src/dataverse/solutions/SpaarkeMaster/Entities/<entity>/Entity.xml` (column exists) and `Other/Relationships/{sprk_Organization,Contact,SystemUser}.xml` (lookup target), plus `docs/data-model/sprk_matter-related-tables.md`, `entity-relationship-model.md` and `sprk_invoice-matter-project.md` (live-metadata dumps).

| Entity | Column | In solution Entity.xml | Lookup target (relationship XML) | Owner named | Result |
|---|---|---|---|---|---|
| sprk_matter, sprk_project | sprk_assignedattorney1, sprk_assignedattorney2, sprk_assignedparalegal1, sprk_assignedparalegal2, sprk_assignedtointernal, sprk_assignedtoexternal | yes (all six, both entities) | contact (`sprk_matter_AssignedAttorney1_contact_n1` and the same pattern for the rest; project: `sprk_project_AssignedAttorney1_contact_n1`, `sprk_project_AssignedParaleagl1_contact_n1` (typo in the relationship name, column is `sprk_AssignedParalegal1`), ...) | people (contact) | OK |
| sprk_matter, sprk_project | sprk_assignedlawfirm1, sprk_assignedlawfirm2 | yes | sprk_organization (`sprk_matter_AssignedLawFirm1_sprk_organization_n1`, `sprk_project_AssignedLawFirm1_sprk_organization_n1`, and the 2s) | organizations | OK |
| sprk_matter, sprk_project | sprk_billingfirm | yes | sprk_organization (`sprk_matter_billingfirm_organization`, `sprk_project_billingfirm_organization`) | organizations | OK |
| sprk_matter, sprk_project | **sprk_billingresponsible** (the only "billing" lookup that is not the firm) | yes | **sprk_organization** (`sprk_matter_billingresponsible_organization`, `sprk_project_billingresponsible_organization`); description: "The client's billing entity" | **a contact ("billing contact", people)** | **MISMATCH**. It is an organization, not a contact. |
| sprk_matter, sprk_project | **a billing contact lookup to contact** | **no** (`sprk_billingcontact` is not on matter or project; the only such column is `sprk_organization.sprk_billingcontact` -> contact, relationship `sprk_organization_billingcontact_contact`) | n/a | people | **MISSING** |
| sprk_matter | **sprk_assignedoutsidecounsel** | **no** (absent from the solution's Entity.xml and relationship XML) | the dumps say sprk_organization (`entity-relationship-model.md:186`, `sprk_invoice-matter-project.md:29`: "Targets: sprk_organization") | organizations | **NOT IN SOLUTION FILES.** Exists only in the live-metadata dump docs (a pre-existing dev column, not deployed from this repo's solution). Target agrees with the owner. |
| sprk_project | **sprk_assignedoutsidecounsel** | **no** | not in any dump either; `sprk_invoice-matter-project.md` lists it for Matter only | organizations | **MISSING** on project (no evidence it exists) |
| sprk_invoice | sprk_vendororg | yes | sprk_organization (`sprk_sprk_organization_sprk_invoice_sprk_vendororg`) | organizations | OK |
| sprk_invoice | sprk_createdbyperson | yes | systemuser (`sprk_systemuser_sprk_invoice_createdbyperson`) | not a person | OK (excluded as decided) |
| contact | sprk_organization | yes | sprk_organization (`sprk_contact_Organization_sprk_organization`) | organizations | OK |
| account | none | n/a | n/a | both lists empty | OK |

Matter and project lookups that are `sprk_organization` targets besides those above: none other that is a party. So, per the owner's rule "organizations = sprk_organization rows only", `sprk_billingresponsible` itself belongs in organizations if kept at all.


### Resolved by the owner (2026-12-09, "Yes, go ahead")

- Billing contact: not read. `sprk_billingresponsible` goes to organizations (it targets sprk_organization); people has no billing entry.
- `sprk_assignedoutsidecounsel`: not read, on matter or project. It can be added in a follow-up once the column is in the solution files or confirmed on dev, because a select naming a missing column fails the whole page.

## Deploy-order and backfill notes

- The index schema already holds `organizations` and `people` (`spaarke-records-index.json:58`, `:69`), so there is no schema change and no schema-before-BFF constraint for this task. (Task 041's FILES-index change is separate: that schema must be deployed before its BFF.)
- Existing rows are rewritten only when their record changes (the sync is watermark-based), so names appear in old rows only after an admin full re-sync (`BulkSyncAsync`) on dev. That is an owner-go dev action through the uac-r2 session, not part of this task.
- Matter and project selects gain up to 8-10 `_x_value` columns; the formatted-value annotation doubles each lookup in the response. Page size stays 200. No publish-size effect (no package, no new type); Placement Justification for the PR: BFF, existing job, no new host.

## Owed items

- Admin full re-sync on dev to backfill names into existing rows (owner-go, through the uac-r2 session); not part of this task.
- Follow-up, owner's call: `sprk_assignedoutsidecounsel` (matter only, per the dumps) once it is in the solution files or confirmed on dev.
- Deviations: none from the owner's final mapping. Beyond the stated contract: the "lookup with no annotation adds nothing", "comma name kept whole" and "sync logs no names" tests are edge cases of the same mapping (one line each in the test names above).
- Defects found outside scope: none filed.
- The rework line is written when the task completes.
