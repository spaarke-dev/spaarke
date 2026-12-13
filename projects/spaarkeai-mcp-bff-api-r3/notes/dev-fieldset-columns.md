# DEV field-set column check (task 003)

Checked 2026-12-12 against DEV (`spaarkedev1.crm.dynamics.com`) with read-only Web API GETs (`EntityDefinitions(...)/Attributes` and `ManyToOneRelationships`, metadata only, no record data). Compared with SpaarkeMaster `Entities/sprk_Matter|sprk_Project/Entity.xml` and spec FR-14 / D-005. IsSecured is false on every column below.

## sprk_matter

| Logical name | Type | DEV display name | Lookup target | IsSecured | vs solution / FR-14 |
|---|---|---|---|---|---|
| sprk_matternumber | String | Matter Number | - | false | match |
| sprk_mattername | String | Matter Name | - | false | match |
| sprk_matterdescription | Memo | Matter Description | - | false | match |
| sprk_mattertype | Lookup | Matter Type | sprk_mattertype_ref | false | match (column name differs from spec text, see Differences) |
| sprk_practicearea | Lookup | Practice Area | sprk_practicearea_ref | false | match (same note) |
| sprk_assignedtointernal | Lookup | Assigned To Internal | contact | false | match |

## sprk_project

| Logical name | Type | DEV display name | Lookup target | IsSecured | vs solution / FR-14 |
|---|---|---|---|---|---|
| sprk_projectnumber | String | Project Number | - | false | match |
| sprk_projectname | String | Project Name | - | false | match |
| sprk_projectdescription | Memo | Project Description | - | false | match |
| sprk_projecttype_ref | Lookup | Project Type | sprk_projecttype_ref | false | match |
| sprk_practicearea | Lookup | Practice Area | sprk_practicearea_ref | false | match (same note) |
| sprk_assignedtointernal | Lookup | Assigned To Internal | contact | false | match |

## Not-editable set (both tables; all exist on DEV and in the solution, none secured)

| Logical name | Type | DEV display name | Lookup target |
|---|---|---|---|
| sprk_assignedtoexternal | Lookup | Assigned To External | contact |
| sprk_assignedattorney1 / 2 | Lookup | Assigned Attorney 1 / 2 | contact |
| sprk_assignedparalegal1 / 2 | Lookup | Assigned Paralegal 1 / 2 | contact |
| sprk_assignedlawfirm1 / 2 | Lookup | Assigned Law Firm 1 / 2 | sprk_organization |

## Differences (for task 010)

- Spec FR-14 names `sprk_mattertype_ref` and `sprk_practicearea_ref` as matter columns. These are the target entities, not columns. DEV has no attribute with either name on sprk_matter. Use column `sprk_mattertype` (target `sprk_mattertype_ref`) and `sprk_practicearea` (target `sprk_practicearea_ref`) on both tables where applicable. This is the known naming difference, not an escalation.
- Project type column is `sprk_projecttype_ref` (target entity `sprk_projecttype_ref`); there is no `sprk_projecttype` column.
- DEV display name of `sprk_assignedtointernal` is "Assigned To Internal". The spec's user-facing label "Assigned To" is a RecordFieldSets label (owner decision D-005), not the Dataverse display name; task 010 should keep the label "Assigned To" and the logical name as is.
- `sprk_assignedto` does not exist on either table (as the project gotcha states).
- No field-set column is secured; no column is missing.
- Observation only: the solution's sprk_Project Entity.xml also mentions `sprk_mattertype` (not part of the field set).
