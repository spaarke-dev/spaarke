# Task 145 wire contract (fixed by the main session, 2026-11-28)

Both halves (server in C:\wt145, pane in C:\wt145p) implement exactly this. Every field is additive and optional.

## Request: `SaveRequest.Email` (C# `EmailMetadata`-like record in `Models/Office/SaveRequest.cs`; TS request type in the pane)

New field `SelectedAttachments` (JSON `selectedAttachments`), a list of:

| Field | Type | Meaning |
|---|---|---|
| `attachmentId` | string, optional | The Office.js attachment id, the same value as that attachment's `AttachmentReference.AttachmentId` in THIS request's `email.attachments`. Used in an email save (the request carries every attachment). Valid only within this request; never stored. |
| `fileName` | string, required | The attachment's own name, as in `AttachmentReference.FileName` (for item attachments, the converted `.eml`/`.ics` name the pane already sends). |
| `contentSha256` | string, optional | Lower-case hex SHA-256 of the attachment's decoded bytes as the pane reads them (the same bytes it would send as `ContentBase64`). Used in an ADD to a saved `.eml` (`SavedDocumentId` set), where the request carries no attachment bytes. The pane computes it only for ticked attachments whose name appears more than once in the email. |

Rules:
- `SelectedAttachments` absent (null): the server behaves exactly as today from `SelectedAttachmentFileNames` (old panes; ebilling's `SelectedAttachmentFileNames = []` still means "none").
- `SelectedAttachments` present: it is the selection; `SelectedAttachmentFileNames` is ignored for selection. An empty list means none.
- The pane ALWAYS also sends `SelectedAttachmentFileNames` (the ticked names, as today), so a not-yet-updated server keeps today's behaviour.
- A `SelectedAttachments` entry the server cannot match (unknown id; in an add, a repeated name with no hash or with a hash no stored part has) is not guessed: that attachment is not saved and is reported in the response the way an attachment the `.eml` does not hold is reported today. Never save a different file than the one ticked.

## Response: document URL identity (`FileOperationModels.cs` record with `SavedAttachmentNames`; JSON `savedAttachmentNames`)

New field `SavedAttachmentCounts` (JSON `savedAttachmentCounts`): object mapping an attachment name (as stored in `sprk_documentname`; case-insensitive keys, one key per name, the first-seen spelling) to the number of saved attachment documents of that name the response already lists. Same population, same Read check, same fault rule as `savedAttachmentNames` (a fault omits the field). Present exactly when `savedAttachmentNames` is present. `savedAttachmentNames` keeps its exact current meaning.

## Pane marks (pane only)

For each name, N = attachments of that name in the open email (case-insensitive, same key as today's `nameKey`), K = `savedAttachmentCounts[name]`:
- K >= N: all of that name marked saved (as today).
- K = 0 or absent: unsaved (as today).
- 0 < K < N: all of that name stay tickable, with one line: "1 of 2 files named image001.png is already saved" (K of N, the name). The server decides which one by content.
- `savedAttachmentCounts` absent (old server): fall back to today's name-based marks.
