# Canonical import format

> Generated from the table descriptors by `Sprk.Onboarding.Job.Sources.Canonical.CanonicalFormatGenerator`. Do not edit by hand.
> To regenerate this file and the manifest schema, set the environment variable `ONBOARDING_REGENERATE_CANONICAL_FORMAT=1` and run
> `dotnet test tests/unit/Sprk.Onboarding.Job.Tests --filter CanonicalFormatDriftTests`.

Format version: 1. The mapping's source format is `canonical`.

## Files

One `manifest.json` and one file per table, all in one folder. A table you have no rows for is left out.

- Each table's file is UTF-8 CSV (RFC 4180) with a comma as delimiter and a header row.
- The header holds the table's columns below, all of them, in that order.
- An empty field is no value.
- A date is `yyyy-MM-dd`, a date with a time `yyyy-MM-ddTHH:mm:ss`; a number is plain digits with a point; a two-option value is `true` or `false`.

## Manifest

Its JSON Schema is `src/server/services/Sprk.Onboarding.Job/Sources/Canonical/canonical-manifest.schema.json`.

| Member | Holds |
|---|---|
| `formatVersion` | 1 |
| `sourceSystem` | The code of your source system: lower-case letters, digits and hyphens, 50 characters at most. It must be the source system of the import batch, or nothing is read. |
| `tables` | One entry per file: `table`, `file` (the file's name) and `rows` (the number of rows, the header not counted). |

## Table `contact`

File, for example: `contact.csv`

| Column | Holds |
|---|---|
| `sprk_sourceid` | The row's id in your system. Required, and unique in the file. |
| `firstname` | The column's value. |
| `lastname` | The column's value. |
| `jobtitle` | The column's value. |
| `emailaddress1` | The column's value. |
| `telephone1` | The column's value. |
| `mobilephone` | The column's value. |
| `address1_line1` | The column's value. |
| `address1_line2` | The column's value. |
| `address1_city` | The column's value. |
| `address1_stateorprovince` | The column's value. |
| `address1_postalcode` | The column's value. |
| `address1_country` | The column's value. |
| `sprk_contacttype` | A text that a code list translates into a row of `sprk_contacttype_ref`. |
| `sprk_organization` | The `sprk_sourceid` of a row of `sprk_organization`. |

Set by the load, so not in the file: `sprk_importbatch`, `sprk_source`, `sprk_sourceasof`, `sprk_sourceetag`, `sprk_sourcesystem`.

## Table `sprk_communication`

File, for example: `sprk_communication.csv`

| Column | Holds |
|---|---|
| `sprk_sourceid` | The row's id in your system. Required, and unique in the file. |
| `sprk_name` | The column's value. |
| `sprk_subject` | The column's value. |
| `sprk_body` | The column's value. |
| `sprk_bodyformat` | The column's value. |
| `sprk_from` | The column's value. |
| `sprk_to` | The column's value. |
| `sprk_cc` | The column's value. |
| `sprk_bcc` | The column's value. |
| `sprk_sentat` | The column's value. |
| `sprk_receiveddate` | The column's value. |
| `sprk_direction` | The column's value. |
| `sprk_communicationtype` | The column's value. |
| `sprk_internetmessageid` | The column's value. |
| `sprk_inreplyto` | The column's value. |
| `sprk_hasattachments` | The column's value. |
| `sprk_attachmentcount` | The column's value. |
| `sprk_ishighpriority` | The column's value. |
| `sprk_privilegeclassification` | The column's value. |
| `statuscode` | The column's value. |
| `sprk_regardingmatter` | The `sprk_sourceid` of a row of `sprk_matter`. |
| `sprk_regardingproject` | The `sprk_sourceid` of a row of `sprk_project`. |
| `sprk_regardingevent` | The `sprk_sourceid` of a row of `sprk_event`. |
| `sprk_regardingorganization` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_regardingperson` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedtoexternal` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedtointernal` | The `sprk_sourceid` of a row of `contact`. |

Set by the load, so not in the file: `sprk_importbatch`, `sprk_source`, `sprk_sourceasof`, `sprk_sourceetag`, `sprk_sourcesystem`.

## Table `sprk_document`

File, for example: `sprk_document.csv`

| Column | Holds |
|---|---|
| `sprk_sourceid` | The row's id in your system. Required, and unique in the file. |
| `sprk_documentname` | The column's value. |
| `sprk_document_number` | The column's value. |
| `sprk_documentdescription` | The column's value. |
| `sprk_documenttype` | The column's value. |
| `sprk_documentstatus` | The column's value. |
| `sprk_filename` | The column's value. |
| `sprk_filetype` | The column's value. |
| `sprk_filesize` | The column's value. |
| `sprk_mimetype` | The column's value. |
| `sprk_createddatetime` | The column's value. |
| `sprk_lastmodifieddatetime` | The column's value. |
| `sprk_highpriority` | The column's value. |
| `statuscode` | The column's value. |
| `sprk_matter` | The `sprk_sourceid` of a row of `sprk_matter`. |
| `sprk_project` | The `sprk_sourceid` of a row of `sprk_project`. |
| `sprk_relatedmatter` | The `sprk_sourceid` of a row of `sprk_matter`. |
| `sprk_relatedproject` | The `sprk_sourceid` of a row of `sprk_project`. |
| `sprk_relatedevent` | The `sprk_sourceid` of a row of `sprk_event`. |
| `sprk_relatedcontact` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_relatedorganization` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_relatedvendororg` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_assignedtoexternal` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedtointernal` | The `sprk_sourceid` of a row of `contact`. |

Set by the load, so not in the file: `sprk_importbatch`, `sprk_source`, `sprk_sourceasof`, `sprk_sourceetag`, `sprk_sourcesystem`.

## Table `sprk_event`

File, for example: `sprk_event.csv`

| Column | Holds |
|---|---|
| `sprk_sourceid` | The row's id in your system. Required, and unique in the file. |
| `sprk_eventname` | The column's value. |
| `sprk_eventnumber` | The column's value. |
| `sprk_description` | The column's value. |
| `sprk_eventtypecode` | The column's value. |
| `sprk_legacytypelabel` | The column's value. |
| `sprk_basedate` | The column's value. |
| `sprk_duedate` | The column's value. |
| `sprk_finalduedate` | The column's value. |
| `sprk_completeddate` | The column's value. |
| `sprk_approveddate` | The column's value. |
| `sprk_remindat` | The column's value. |
| `sprk_meetingdate` | The column's value. |
| `sprk_meetinglink` | The column's value. |
| `sprk_meetingtype` | The column's value. |
| `sprk_plannedstart` | The column's value. |
| `sprk_plannedend` | The column's value. |
| `sprk_plannedduration` | The column's value. |
| `sprk_actualstart` | The column's value. |
| `sprk_actualend` | The column's value. |
| `sprk_actualduration` | The column's value. |
| `sprk_reassigneddate` | The column's value. |
| `sprk_rescheduleddate` | The column's value. |
| `sprk_priority` | The column's value. |
| `sprk_highpriority` | The column's value. |
| `sprk_isurgent` | The column's value. |
| `sprk_estimatedminutes` | The column's value. |
| `statuscode` | The column's value. |
| `sprk_eventtype_ref` | A text that a code list translates into a row of `sprk_eventtype_ref`. |
| `sprk_regardingmatter` | The `sprk_sourceid` of a row of `sprk_matter`. |
| `sprk_regardingproject` | The `sprk_sourceid` of a row of `sprk_project`. |
| `sprk_regardingevent` | The `sprk_sourceid` of a row of `sprk_event`. |
| `sprk_regardingcommunication` | The `sprk_sourceid` of a row of `sprk_communication`. |
| `sprk_regardingorganization` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_regardingcontact` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedattorney1` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedattorney2` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedparalegal1` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedparalegal2` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedlawfirm1` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_assignedlawfirm2` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_assignedtoexternal` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedtointernal` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedto` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedto1` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedto2` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_approvedby` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_completedby` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_reassignedby` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_rescheduledby` | The `sprk_sourceid` of a row of `contact`. |

Set by the load, so not in the file: `sprk_importbatch`, `sprk_source`, `sprk_sourceasof`, `sprk_sourceetag`, `sprk_sourcesystem`.

## Table `sprk_matter`

File, for example: `sprk_matter.csv`

| Column | Holds |
|---|---|
| `sprk_sourceid` | The row's id in your system. Required, and unique in the file. |
| `sprk_mattername` | The column's value. |
| `sprk_matternumber` | The column's value. |
| `sprk_matterdescription` | The column's value. |
| `sprk_openeddate` | The column's value. |
| `sprk_closeddate` | The column's value. |
| `sprk_lastreviewdate` | The column's value. |
| `sprk_nextreviewdate` | The column's value. |
| `sprk_highpriority` | The column's value. |
| `sprk_billingstatus` | The column's value. |
| `statuscode` | The column's value. |
| `sprk_mattertype` | A text that a code list translates into a row of `sprk_mattertype_ref`. |
| `sprk_practicearea` | A text that a code list translates into a row of `sprk_practicearea_ref`. |
| `sprk_assignedattorney1` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedattorney2` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedparalegal1` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedparalegal2` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedlawfirm1` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_assignedlawfirm2` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_assignedtoexternal` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedtointernal` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_billingfirm` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_billingresponsible` | The `sprk_sourceid` of a row of `sprk_organization`. |

Set by the load, so not in the file: `sprk_importbatch`, `sprk_source`, `sprk_sourceasof`, `sprk_sourceetag`, `sprk_sourcesystem`.

## Table `sprk_organization`

File, for example: `sprk_organization.csv`

| Column | Holds |
|---|---|
| `sprk_sourceid` | The row's id in your system. Required, and unique in the file. |
| `sprk_organizationname` | The column's value. |
| `sprk_organization_number` | The column's value. |
| `sprk_domain` | The column's value. |
| `statuscode` | The column's value. |
| `sprk_organizationtype` | A text that a code list translates into a row of `sprk_organizationtype_ref`. |
| `sprk_primarycontact1` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_primarycontact2` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_billingcontact` | The `sprk_sourceid` of a row of `contact`. |

Set by the load, so not in the file: `sprk_importbatch`, `sprk_source`, `sprk_sourceasof`, `sprk_sourceetag`, `sprk_sourcesystem`.

## Table `sprk_project`

File, for example: `sprk_project.csv`

| Column | Holds |
|---|---|
| `sprk_sourceid` | The row's id in your system. Required, and unique in the file. |
| `sprk_projectname` | The column's value. |
| `sprk_projectnumber` | The column's value. |
| `sprk_projectdescription` | The column's value. |
| `sprk_openeddate` | The column's value. |
| `sprk_closeddate` | The column's value. |
| `sprk_lastreviewdate` | The column's value. |
| `sprk_nextreviewdate` | The column's value. |
| `sprk_highpriority` | The column's value. |
| `sprk_billingstatus` | The column's value. |
| `statuscode` | The column's value. |
| `sprk_projecttype_ref` | A text that a code list translates into a row of `sprk_projecttype_ref`. |
| `sprk_mattertype` | A text that a code list translates into a row of `sprk_mattertype_ref`. |
| `sprk_practicearea` | A text that a code list translates into a row of `sprk_practicearea_ref`. |
| `sprk_assignedattorney1` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedattorney2` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedparalegal1` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedparalegal2` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedlawfirm1` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_assignedlawfirm2` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_assignedtoexternal` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_assignedtointernal` | The `sprk_sourceid` of a row of `contact`. |
| `sprk_billingfirm` | The `sprk_sourceid` of a row of `sprk_organization`. |
| `sprk_billingresponsible` | The `sprk_sourceid` of a row of `sprk_organization`. |

Set by the load, so not in the file: `sprk_importbatch`, `sprk_source`, `sprk_sourceasof`, `sprk_sourceetag`, `sprk_sourcesystem`.
