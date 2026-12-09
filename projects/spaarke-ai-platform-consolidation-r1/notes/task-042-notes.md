# Task 042 notes — records index fills organizations and people

Status: STOPPED again (2026-12-09 second run) at the owner-decision verification: two columns in the owner's mapping are missing or point at a different table than the owner named, so no code, test or index change was made. The POML `<status>`, TASK-INDEX.md and `current-task.md` are untouched. Section "Verification of the 2026-12-09 mapping" below is the finding; the earlier first-run list follows it unchanged.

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

### What the owner must decide before this task can resume

1. Billing contact. Two readings, neither is a column that exists as the owner described:
   - (a) `sprk_billingresponsible` is the "billing" party the notes meant, but it targets sprk_organization, so it goes to `organizations`, and `people` has no billing entry on matter and project. (Matches the owner's own table rule.)
   - (b) The billing contact is the contact on the billing organization (`sprk_organization.sprk_billingcontact`). That is not a column on matter or project; reading it needs a second hop (an expand or a join), which the agreed design and ADR-016 rule out, or a new column.
   - (c) Drop the billing contact from people.
   Recommended: (a) plus (c): add `sprk_billingresponsible` to `organizations` and leave `people` without a billing entry.
2. `sprk_assignedoutsidecounsel`. It is not in `SpaarkeMaster` Entity.xml or relationships (matter or project) and the dumps show it on matter only. Options: (a) include it for matter only, selected as `_sprk_assignedoutsidecounsel_value`, after reading it on dev to confirm it exists and targets sprk_organization (a query against a missing column would fail the whole page, so this check matters); (b) leave it out until it is added to the solution. Recommended: (b) now, because an unverified column in the select can break every matter sync page; add it in a follow-up once it is in the solution files or confirmed on dev by an owner-go read. For project: leave out (no evidence the column exists).
3. If the owner prefers (a) for the outside counsel, say who reads dev (uac-r2 owner-go) to confirm the column and its target before the code is written.

The design in the section below is unchanged and ready: with the answers it is about one source file, one admin-path line and one test file.

## What was checked

- Trigger 2 does not fire: task 012 is in. `RecordSyncJob.MapToSearchDocument` / `WriteBatchWithRetryAsync` are the one writer, and `DataverseIndexSyncService` delegates to them (`DataverseIndexSyncService.cs:18-22`, `:366`, `:403`). The TODO is still at `RecordSyncJob.cs:891-892` (the POML says :886-887).
- The POML's acceptance criterion 1 ("a matter with an account lookup and a contact lookup set") does not match the schema. `sprk_matter` has no `account` lookup. Its party lookups are below.

## The list the trigger asks for

Sources: `docs/data-model/sprk_matter-related-tables.md` §1.1 and §4; `MembershipOptions.CanonicalAccessConferringRegistry` (`Services/Ai/Membership/MembershipOptions.cs:300-337`). Column names are logical names; the Web API select form is `_<name>_value`.

| Record type | Person lookups (target `contact`) | Organization lookups (target custom `sprk_organization`, not `account`) | Other |
|---|---|---|---|
| `sprk_matter` | `sprk_assignedattorney1`, `sprk_assignedattorney2`, `sprk_assignedparalegal1`, `sprk_assignedparalegal2`, `sprk_assignedtointernal`, `sprk_assignedtoexternal` | `sprk_assignedlawfirm1`, `sprk_assignedlawfirm2`, `sprk_billingfirm`, `sprk_billingresponsible` | `sprk_assignedoutsidecounsel`: target not stated in the docs (verify on dev) |
| `sprk_project` | same six as matter | same four as matter (the registry lists `assignedlawfirm1/2`; the doc §4 adds `billingfirm`, `billingresponsible` for matter, project and workassignment) | |
| `sprk_invoice` | `sprk_createdbyperson` (target `systemuser`, field-secured, BFF-only writes) | `sprk_vendororg` (target not verified) | `sprk_matter` / project lookups are parents, not parties |
| `contact` | none (the record is itself a person) | `parentcustomerid` (polymorphic: account or contact; already selected as `_parentcustomerid_value`) | |
| `account` | none (`primarycontactid` exists on the OOTB table) | none (`parentaccountid` exists on the OOTB table) | |

Why it is ambiguous: several contact lookups with different roles (two attorneys, two paralegals, internal, external) and several organization lookups with different roles (the assigned law firms against the billing firm and the client's billing entity, which the doc says confers no access and means something else). The index fields carry no role, so "all of them" is one reading, "assigned parties only" is another, and neither is stated in the spec or the POML.

## Decisions needed from the owner

1. Matter and project: do `people` and `organizations` take every lookup in the table, or only the assigned-party ones (attorney 1/2, paralegal 1/2, internal, external; law firm 1/2) and not `sprk_billingfirm` / `sprk_billingresponsible`? Recommended: the assigned-party set only (the same set as the access registry), no roles kept, duplicates removed ignoring case (the same rule as `ProfilePartyNames`).
2. `sprk_assignedoutsidecounsel`: in or out? Its target is not documented. Recommended: leave out until its target is read on dev.
3. Invoice: is `sprk_vendororg` an `organizations` entry and `sprk_createdbyperson` a `people` entry? Recommended: vendor org yes; created-by person no (an internal requester, field-secured).
4. Contact and account: contact's `parentcustomerid` into `organizations` when it points at an account (read `@Microsoft.Dynamics.CRM.lookuplogicalname`), nothing else; account: both lists empty. Recommended: yes. This also changes the meaning of acceptance criterion 3 ("an entity type with no party lookups has empty lists"): only `account` would then be empty, and the criterion's test would use it.
5. Acceptance criterion 1 needs rewording to the real schema ("a matter with an assigned law firm and an assigned attorney set"). The POML is the project's contract, so the owner or the project session rewords it, not this run.

## Design I would implement once 1-4 are answered (not started)

- Names come from the formatted value of each selected `_x_value` column (`_x_value@OData.Community.Display.V1.FormattedValue`), which the job's query already asks for with `Prefer: odata.include-annotations=...FormattedValue`. No `$expand`, no per-record request, page size unchanged (ADR-016). If the contact case needs the lookup's target type, the Prefer value becomes `odata.include-annotations="OData.Community.Display.V1.FormattedValue,Microsoft.Dynamics.CRM.lookuplogicalname"` (quoted, because the comma would otherwise start a new preference).
- `EntityConfig` gets two optional members (person lookup columns, organization lookup columns), and `SelectFields` gains the `_x_value` forms. `MapToSearchDocument` reads the annotations into `Organizations` / `People`. Empty or missing lookup gives an empty list and the record is still indexed. ADR-015: no names in logs.
- Admin re-sync gap to close in the same change: `DataverseIndexSyncService` builds its own `HttpClient` headers and sends no `Prefer` header, so its records would carry empty lists and, on a MergeOrUpload, would overwrite the names the scheduled job wrote. Add the same `Prefer` header to its client (one line in `DataverseIndexSyncService.cs`) and test it in `Issue3655_RecordsIndexOneWriterTests` or a unit test.
- Tests in `RecordSyncJobTests.cs`: matter with law firm + attorney set; lookups empty (still indexed); `account` (no party lookups); query-count test (one request per page, the select carries the new columns); the admin path sends the `Prefer` header.

## Deploy-order and backfill notes

- The index schema already holds `organizations` and `people` (`spaarke-records-index.json:58`, `:69`), so there is no schema change and no schema-before-BFF constraint for this task. (Task 041's FILES-index change is separate: that schema must be deployed before its BFF.)
- Existing rows are rewritten only when their record changes (the sync is watermark-based), so names appear in old rows only after an admin full re-sync (`BulkSyncAsync`) on dev. That is an owner-go dev action through the uac-r2 session, not part of this task.
- Matter and project selects gain up to 8-10 `_x_value` columns; the formatted-value annotation doubles each lookup in the response. Page size stays 200. No publish-size effect (no package, no new type); Placement Justification for the PR: BFF, existing job, no new host.

## Owed items

- Owner answers to decisions 1-5 above (this is the escalation).
- Re-run the task after the answers; it is a small change (about one source file, one admin-path line, one test file).
- Defects found outside scope: none filed. `DataverseIndexSyncService` sending no `Prefer` header is in scope of this task once it resumes.
- The rework line is written when the task completes.
