# Spaarke Document Naming (r1): Design

> **Status**: DRAFT. Owner decisions in §8 are open; `/design-to-spec` runs after they are answered.
> **Created**: 2026-12-22
> **Evidence**: read from code at `8cfee131`. Creation paths were located by search, not traced end to end; §9 lists what was not checked.

## 1. Purpose

Documents get their names from whatever the user or the source system supplied: `scan0001.pdf`, `FW_ final v3.docx`. An admin should be able to configure a naming format once, and every place that creates a document should apply it to both the document record and its file.

**Example** (illustrative; the real formats come from the owner, D1): the format `{recordNumber} - {date:yyyy-MM-dd} - {originalName}` turns `engagement letter.docx`, filed to matter MAT-000123, into `MAT-000123 - 2026-12-22 - engagement letter.docx`.

## 2. How naming works today

Nothing is configurable. Each path builds its own name; they share only `SpeUploadPath` (illegal characters, `" (2)"` repeats).

A document has three names:

| Name | Where | Who sees it |
|---|---|---|
| Document name | `sprk_document.sprk_documentname` | Lists, forms, search |
| File name | `sprk_document.sprk_filename` | Downloads, attachment chips, matching code |
| Stored file name | The SharePoint Embedded item | Word's title bar; internal paths |

The surfaces in the request:

| Surface | Document name today | File name today | Code |
|---|---|---|---|
| Document Upload wizard | The file's own name | Same | `uploadOrchestrator.ts:475`, `DocumentRecordService.ts:284` |
| Word add-in save | The name typed in the pane, else the file name | Sanitized file name | `OfficeService.cs:1600-1615` |
| Outlook, email | `{yyyy-MM-dd}_{typed name or subject}.eml` | Same plus a unique suffix | `OfficeEmailEnricher.cs:545-590` |
| Outlook, attachment saved on its own | The attachment's name | Same plus a unique suffix | `OfficeService.cs:1482` |
| Outlook, attachments saved with an email | The attachment's name | Same; stored as `{parentDocumentId}_{name}` | `UploadFinalizationWorker.cs:1690-1780` |

Other creators, each with its own naming: Create Matter/Project/Event/To Do/Work Assignment wizards, Create Analysis, Compose, inbound and outbound mailbox capture, message attachments, the external portal, intake and the NDA harness.

## 3. Facts that shape the design

1. **The file is uploaded before the record is created** on all the surfaces in the request except attachments saved with an email, whose parent document exists first. The name must be decided before the upload, or the file renamed afterwards.
2. **There is no operation to rename a stored file.** `ISpeFileOperations` has none.
3. **Naming only the record does not last.** A Word version save copies the stored file's name back into `sprk_filename` (`OfficeDocumentPersistence.cs:935`), so the stored file needs the configured name too.
4. **Document type is not known at creation.** The AI profile sets `sprk_documenttype` later. A format that uses it needs a second naming step after profiling, and that needs fact 2 fixed.
5. **Existing features match on the original file name.** Renaming without keeping the original breaks them:
   - suggesting a matter for incoming mail: exact `sprk_filename` (`AttachmentDocumentAssociationRung.cs`);
   - marking Outlook attachments "already saved" (`savedEmailAttachments.ts`);
   - finding the document behind a name collision (`OfficeDocumentPersistence.cs:830`);
   - planning attachments added to a saved email (`EmailAttachmentAddPlanner.cs`).
6. **Some stored names are load-bearing.** Email archive files must start with `{communicationId}_`, which a security check reads (`RecordContainerResolver.DocumentPointer.cs:1079`). Those stored names must not change; only the document and file names may.
7. **Configured formats collide more often.** Dropping the original name from a format gives two files the same name. Uploads refuse a taken name today, which already causes #4422 and #4192.

## 4. Proposed solution

One server-side naming service in the BFF. Every in-scope creation path asks it for the name; no client builds a name itself.

```
Upload wizard ─┐
Word add-in   ─┼─► BFF ─► DocumentNamingService ─► document name + file name ─► upload ─► record
Outlook       ─┘              │
                              └─ reads the naming rules (Dataverse, cached)
```

### 4.1 Configuration

A new Dataverse table, `sprk_documentnamingrule`, edited by admins in the model-driven app:

| Setting | Meaning |
|---|---|
| Name, Active, Order | Identification; the first matching active rule wins |
| Applies to | Upload, Word, Outlook email, Outlook attachment (blank = all) |
| Record type | Lookup to `sprk_recordtype_ref`, e.g. Matter (blank = any, including unfiled) |
| Format | Text with placeholders |
| User can edit | Whether the user may change the generated name (D2) |

**No matching rule means today's behaviour, unchanged.** An environment with no rules sees no difference.

### 4.2 Placeholders (closed list)

| Placeholder | Source |
|---|---|
| `{originalName}` | The incoming file name without its extension, or the name typed by the user |
| `{recordNumber}`, `{recordName}` | The record the document is filed to |
| `{date:format}` | Date of saving; for an email, its sent date |
| `{user}` | The person saving |
| `{emailSubject}`, `{emailFrom}` | Outlook only |

`{documentType}` and `{sequence}` depend on D3 and D4.

- The extension is always kept and is never part of the format.
- An empty placeholder is removed with its separator, so an unfiled document is not named ` -  - letter`.
- If the result is empty, the original name is used.
- The syntax follows the `{field}` placeholders field mapping already uses.

### 4.3 Rules the service guarantees

- **Saving never fails because of naming.** A bad rule or an unreadable record falls back to today's name and logs a warning.
- **The original name is kept** in a new column, `sprk_document.sprk_originalfilename`. The matching code in fact 5 reads it, falling back to `sprk_filename` for older documents.
- **An email's subject is never changed.** Naming writes only name fields (#2416 was this bug).
- **Name collisions get `" (2)"`** when the name was generated. A name the user typed keeps today's prompt in Word ("Keep both" / "Save as new version").
- **A new version keeps the document's name.** Rules run at creation only.
- **Names do not leak.** Record values are read only if the person saving can read that record, and field-secured columns are never used, as in field mapping (`MappingSourceReadProbe`). Note that `{recordName}` puts a matter's name on a document that may later be shared more widely.

### 4.4 What users see

- **Word and Outlook panes**: the generated name fills the Document Name field before saving, and updates when the user picks a different record.
- **Upload wizard**: each file shows its generated name before upload.
- **Preview for admins**: the same preview endpoint, so a format can be tried before it is activated.

The preview is only a preview. The server works the name out again when saving.

## 5. Scope

**In (r1)**: Document Upload wizard, Word add-in save, Outlook email and attachment saves; the rules table and its admin form; preview; keeping the original name.

**Out (r1, proposed)**:
- renaming documents that already exist;
- renaming when a document is re-filed or its matter's name changes;
- Compose, mailbox capture, message attachments, the external portal, intake and the other create wizards. The service is built so each can be connected later; D5 decides whether any move into r1;
- fixing #4421, #4422, #4192 and #2180, which stay with their own projects. r1 must not make them worse.

## 6. Governance

```xml
<hot-path-declaration>
  <bff>Y</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>N</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

**Placement**: in the BFF. Naming is part of the save request, runs in-process and needs the caller's identity. There is no background work and no new package. Active projects also change the Office save path and `RecordCreationService`, so run `/conflict-check` before starting.

**New components (CLAUDE.md §11)**

| New | Overlaps with | Why not extend it | Without it |
|---|---|---|---|
| `DocumentNamingService` | `SpeUploadPath`; `CreateTimeFieldMapping` Template rules | `SpeUploadPath` only cleans names, and the service calls it. Field mapping only fills blank columns (the name is never blank), reads only the parent record, and runs after the file is uploaded | Each surface keeps its own naming; no configured format can apply |
| `sprk_documentnamingrule` | `sprk_fieldmappingprofile` / `sprk_fieldmappingrule` | Those are keyed by source and target table; there is no "which surface" and no rule for unfiled documents | Nowhere to store the format |
| `sprk_document.sprk_originalfilename` | `sprk_filename` | `sprk_filename` will hold the configured name | Mail matching and "already saved" checks stop working for renamed files |
| Name preview endpoint | None found | — | Users see the final name only after saving |

**ADR tensions**: none found so far. ADR-002 (server owns the rule, clients only preview), ADR-007 (file access through `SpeFileStore`) and ADR-008 (endpoint filters) are followed. The spec step repeats this check.

## 7. Success criteria

1. With one active rule, the same file saved to the same matter from Upload and Word gets the same name format on the record and the stored file. For Outlook, the document name and file name follow the format; protected stored names stay as they are.
2. With no rules, names are identical to today's on every surface.
3. Changing a rule changes the next save without a deployment.
4. A broken rule never blocks a save.
5. Two files that generate the same name both save, and neither overwrites the other.
6. Mail matching and "already saved" still recognise a renamed attachment.
7. An email saved under a naming rule keeps its real subject everywhere.
8. A Word version save leaves the configured name in place.

## 8. Owner decisions needed

| # | Question | Proposed | Why it matters |
|---|---|---|---|
| D1 | What formats do you want? Two or three real examples, and do they differ by record type or by surface? | One format per record type | Tests the placeholder list and the rule settings |
| D2 | Can users change the generated name? | Yes by default, with a per-rule lock | Changes all three save screens |
| D3 | Must the format include document type? | Not in r1 | It is known only after AI profiling, so the file would be renamed minutes after saving, possibly while open in Word |
| D4 | Do you need a running number per matter (001, 002…)? | Not in r1 | Needs a new counter that is safe when two people save at once; none exists |
| D5 | Are Upload, Word and Outlook enough for r1? | Yes | Each extra path adds work and testing; Compose and mailbox capture are the likeliest next |
| D6 | Should existing documents be renamed? | No | Bulk renaming needs a rename operation and affects files people have open or linked |

## 9. Not yet checked

- Live Dataverse was unreachable, so columns come from the repo's solution files. No client column was found on the matter; if a format needs the client's name, its source has to be identified.
- Documents created by playbooks, Copilot tools, finance, chat export and Power Automate.
- How search and indexing use the names.
- What a rename does to a file open in Word (matters only if D3 or D6 is yes).
