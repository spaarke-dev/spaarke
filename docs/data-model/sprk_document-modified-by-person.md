# sprk_modifiedbyperson — who last changed a document, as a person

> Owner decision 2026-12-07 (GitHub #3677, "Modified by" half). Schema: `scripts/Set-DocumentModifiedByPersonSchema.ps1`.
> Code: `src/server/shared/Spaarke.Dataverse/DocumentModifierPersonColumn.cs` (the column), `DataverseServiceClientImpl`
> (`AddModifierLink`, `ModifierName`: the read), `src/server/api/Sprk.Bff.Api/Services/Documents/DocumentModifierPerson.cs` (who the caller is).
> Not field-secured: informational. The sibling for "Created by" is `sprk_createdbyperson` (secured, an access rule reads it).

## What it is

| | |
|---|---|
| Table | `sprk_document` only |
| Logical name | `sprk_modifiedbyperson` (SchemaName `sprk_ModifiedByPerson`), display name "Modified By (Person)" |
| Type | Lookup to `systemuser`, not required |
| Navigation property | `sprk_ModifiedByPerson` (the BFF's Web API write binds `sprk_ModifiedByPerson@odata.bind`) |
| Relationship | `sprk_systemuser_sprk_document_modifiedbyperson`; Assign, Share, Unshare, Reparent, Merge `NoCascade`; Delete `RemoveLink` |
| Field security | **None, on purpose.** Nothing decides access from it; it is only displayed. A secured column would be hidden from users without a profile and would refuse the BFF's own write, so `-Verify` FAILs if it is secured |
| Solution | SpaarkeCore |

## Why it exists

The BFF writes `sprk_document` app-only, so a document's `modifiedby` is usually the BFF application user ("Spaarke BFF
Application"), not the person who changed it. Document search showed an empty "Modified by" because an application user is never
shown as who modified a document. The owner decided (2026-12-07) that the column must show a person.

## Who stamps it (ADR-002: the BFF is the single writer; no plugin)

The calling person's `systemuserid`, from `ICallerSystemUserResolver` (the same cached claims-to-systemuser resolver the record
ownership code uses), on the changes a person makes through the BFF:

| Write | Where | Stamped with |
|---|---|---|
| Document PUT (rename, refile, metadata edit) | `DataverseDocumentsEndpoints` `PUT /{id}` | the caller, resolved server-side. A `modifiedByPersonId` in the request body is ignored (`[JsonIgnore]`) |
| Office save, new document | `OfficeDocumentPersistence` follow-up update | the person who asked for the save |
| Office save, new version of an existing document | `OfficeService.CompleteVersionSaveAsync` -> `RecordNewVersionAsync` | the person who asked for the save |
| Check-in | `DocumentCheckoutService.ClearDocumentCheckoutStatusAsync` | the person who checked it in (a discard does not stamp) |
| Compose save of an existing document (and the first save that creates it) | `ComposeCreateOnSavePromoter` | the person who saved, resolved from the signed-in caller |
| Document create through the BFF (`CreateDocumentAsync`) | `DataverseServiceClientImpl` | the creating person, beside `sprk_createdbyperson` |
| File attach (`POST /documents/{id}/file`) | `DocumentContainerRelocator.AttachFileAsync` | the caller, when they resolve (a relocation stamps nobody) |

The SDK write (`UpdateDocumentAsync`) uses `DocumentModifierPersonColumn.StampIfKnown`; the Web API write (check-in) uses
`BindIfKnown`. A person who cannot be resolved leaves the column untouched (the write itself still succeeds).

Writers that act for nobody never stamp it: the indexing jobs (`RagIndexingJobHandler`, `BulkRagIndexingJobHandler`,
`PostUploadIndexingEnqueuer`, `IndexingWorkerHostedService`), the AI analysis profile writes (`AppOnlyAnalysisService`),
`OfficeProfileQueue` and the upload-finalization worker. The intake submit follow-ups (`IntakeRequestSubmitService`,
`NdaIntakeHarness`) set file columns after a create and also do not stamp it. A background job that touches a document therefore
never replaces the person who last changed it.

## How it is read (document search "Modified by")

One round trip: the details query selects `modifiedby` and `sprk_modifiedbyperson`, and left-outer joins the `modifiedby` user
(`systemuserid`, `applicationid`, `accessmode`, `fullname`; alias `modifier`). The name shown is:

1. the `modifiedby` user's name when that user is a person (the join returns a `systemuserid`, no `applicationid`, and an access mode other than 3 or 4): a person's
   own form or client edit is the latest change, so it wins;
2. otherwise the name in `sprk_modifiedbyperson`;
3. otherwise nothing. The application user is never shown.

A caller who is not an internal user (flagged external, or whose flag could not be read) gets neither the creator's nor the
modifier's name: `SemanticSearchAuthorizationFilter` clears both in the same withholding step.

## Known limits

- Documents changed before the column existed have no stamped person; their "Modified by" shows the `modifiedby` user's name only
  when that user is a person, else nothing. There is nobody to backfill.
- A person's direct edit (form or client) shows as a person through rule 1, but a LATER app-only change (for example an AI profile
  write by a background job) does not replace it; the column keeps the last person the BFF stamped.
- If a person edits a document on a form after an Office save, rule 1 shows that person, even though the stamped person is older;
  that is intended (the form edit is the latest change).
- The column is needed for the feature, not for the BFF to work: a read or write that names a missing column is repeated once without
  it (`DocumentModifierPersonAvailability`, shared, about ten minutes) and logs one Warning (event 36771
  `DocumentModifiedByPersonColumnMissing`) per latch. Run `Set-DocumentModifiedByPersonSchema.ps1 -Verify` before and after a BFF deploy
  carrying this change; exit 0 means the column is there.
- A modifier that is a Support User (access mode 3) or Non-interactive (4) account is not a person, the same rule as the thread read
  (`SystemUserPerson`); disabled people still show.
