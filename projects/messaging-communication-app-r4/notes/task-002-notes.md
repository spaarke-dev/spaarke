# Task 002 notes — shared attachment check-and-read extracted from `DownloadAndBuildAttachmentsAsync`

Rigor FULL. Files changed:

- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` — the diff is inside the region that starts at the old
  `DownloadAndBuildAttachmentsAsync` (5087 onward). The call sites (2616, 3044) are unchanged because the method keeps its signature.
  Nothing in 293–4620 (open PR #3907) is touched.
- `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceAttachmentCheckTests.cs` (new, 4 tests)

## 1. Final signatures (task 004 reads these)

```csharp
// nested in CommunicationService
internal sealed record AttachmentSourceCaps(
    int MaxCount, long MaxTotalBytes, long? MaxBytesPerFile = null, Func<string, bool>? IsContentTypeAllowed = null)
{
    public static AttachmentSourceCaps Email { get; }   // (MaxAttachmentCount = 150, MaxTotalAttachmentSizeBytes = 36,700,160)
}

internal sealed record CheckedAttachmentSource(
    int Index, string DocumentId, string DriveId, string ItemId, string FileName, string ContentType, long SizeBytes);

// CHECK step: no byte read. Owns one DI scope (SpeFileStore + RecordContainerResolver), as the email path always has.
internal Task<IReadOnlyList<CheckedAttachmentSource>> CheckAttachmentSourcesAsync(
    string[] attachmentDocumentIds, AttachmentSourceCaps caps, string correlationId, CancellationToken ct,
    Func<CheckedAttachmentSource, SpeFileStore, Task>? onChecked = null);

// READ step: bytes through SpeFileStore (ADR-007).
internal Task<byte[]> ReadAttachmentSourceAsync(
    CheckedAttachmentSource source, SpeFileStore speFileStore, string correlationId, CancellationToken ct);
```

`DownloadAndBuildAttachmentsAsync` is now the check step with `AttachmentSourceCaps.Email`. Its `onChecked` callback calls the read
step and builds the `ChannelAttachment`. Name, content type and size come from the descriptor.

### Why a callback and not "check all, then read all"

Task 001's throw-site inventory is per document: document N is checked and then read before document N+1 is checked. If the email
path checked every document before reading any, the returned code would change whenever two documents fail. Example: document 1's
download faults (502 `ATTACHMENT_DOWNLOAD_FAILED`) and document 2 is missing (404 `ATTACHMENT_NOT_FOUND`). Today the send returns
502. Check-all-first would return 404. That is the POML's second escalation case. The `onChecked` callback runs after each document
passes and before the next is checked, so the email order stays the same without escalating.

The count check stays first, before the scope is created, as it is today.

### How task 004 uses it

- **Pre-flight, before the transport send:** call `CheckAttachmentSourcesAsync(ids, messageCaps, correlationId, ct)` with no
  callback. It returns every descriptor or throws the refusal, and reads no bytes.
- **After the message row exists:** open a scope through `_scopeFactory`, the same pattern as the email path. Resolve `SpeFileStore`
  and call `ReadAttachmentSourceAsync(descriptor, store, …)` for each descriptor, then pass the bytes to `MaterializeAsync`.
- **Scope rule:** the `SpeFileStore` passed to `onChecked` belongs to the check step's scope. Use it only inside the callback.
- **Total cap:** task 004 still chooses the Message total cap (its POML: the policy doc's figure, or the email's 35 MB).

## 2. Refusal codes

The ten email throw sites are unchanged: same order, codes, statuses, titles, details and extensions. `failedDocumentId` is still the
sprk_document id up to site 5 and the SPE item id from site 6 on. The two new parameters can only refuse when a caller sets them, and
the email path never sets them. They sit after site 7 (metadata missing) and before site 8 (running total):

| New site | Condition | Status | Code | Title | Extensions |
|---|---|---|---|---|---|
| 7a | `MaxBytesPerFile` set and the file's reported size is above it | 413 | `ATTACHMENT_TOO_LARGE` | Attachment too large | `failedDocumentId` (item id), `attachmentIndex`, `maxFileSizeBytes`, `fileSizeBytes` |
| 7b | `IsContentTypeAllowed` set and returns false for the inferred type | 415 | `ATTACHMENT_TYPE_NOT_ALLOWED` | Attachment type not allowed | `failedDocumentId` (item id), `attachmentIndex`, `contentType` |

**Decision to confirm (caller or task 004):** ADR-019 here says "no code renamed or added". The email path has no per-file or type
refusal, so neither has an email code. I reused the codes and statuses of `MessageAttachmentMaterializer.EvaluatePolicy`, the gate the
same file meets at materialize time. A file is then refused with one code whether pre-flight or the materializer catches it, and no new
code string exists in the BFF.

design.md §4.2 says "(422 / 409 / 400)". If the owner wants per-file to be 400 `ATTACHMENT_LIMIT_EXCEEDED` instead, it is one literal
in the check step plus one test assertion.

## 3. Root CLAUDE.md §11 — the two nested records (new types inside an existing class; no DI, no service, no endpoint)

1. **Existing:** no caps or descriptor type in `Services/Communication`. `MessageAttachmentMaterializer.MaterializeAttachmentRequest` is
   the materializer's input (stream plus record ids), not a checked-source descriptor. `OutboundAttachmentSource` holds only the
   document id and drive id, for archiving. CAPABILITY-INDEX has no row for either.
2. **Extension:** `OutboundAttachmentSource` cannot carry the item id, name, type, size and index without changing the archive code that
   reads it (outside this task's diff boundary). The caps record is the parameter object POML step 2 asks for.
3. **Cost of doing nothing:** without the caps parameter, task 004 cannot apply 5 files, 25 MB per file and the allow-list in the shared
   check. It would have to fork the pointer and container checks, or skip them, which is the #3881 gap. Without the descriptor, the read
   step and the materializer cannot get the verified drive/item, file name and content type without re-reading the row.

## 4. Placement Justification (for the PR; `.claude/constraints/bff-extensions.md`)

This is a behaviour-preserving extraction inside the existing email and Message send path in `CommunicationService`, which already
lives in the BFF. It adds no endpoint, DI registration, service, package or background work. The check and read run inside the user's
send request, because the user waits for the send outcome and the pre-flight must refuse before anything is sent. That is synchronous
request work, so there is no ADR-052 signal (no queue, schedule, long run or separate scaling need). There is no AI dependency, so
ADR-013 and the facade do not apply. SPE bytes are read only through `SpeFileStore` (ADR-007), and the scoped `RecordContainerResolver`
is still resolved through the same scope (ADR-010).

`git diff` on `src/server/api/Sprk.Bff.Api/Infrastructure/DI/` and on `Sprk.Bff.Api.csproj` is empty, so there is no new package.

## 5. Publish size (fresh worktrees at short paths; root §10 bullet 4)

Method:
- Command: `dotnet publish -c Release src/server/api/Sprk.Bff.Api -o <wt>\deploy\api-publish`. The csproj pins framework-dependent
  linux-x64.
- Zip: `Compress-Archive -CompressionLevel Optimal` over `deploy\api-publish\*`, PDBs included.
- Worktrees: two fresh detached worktrees at short paths, both removed afterwards with `Remove-WorktreeSafe.ps1`:
  - `C:\wt002m` = `origin/master` @ `8489a2081b`;
  - `C:\wt002b` = branch HEAD `9f44cfaeae` plus this task's `CommunicationService.cs`.
- The MCP widget html files are not built on either side, so both are equal.

| Side | Files | Zip |
|---|---|---|
| origin/master 8489a2081b | 186 | 42.10 MB (44,143,016 bytes) |
| branch + task 002 | 186 | 42.09 MB (44,133,965 bytes) |

The delta is -0.01 MB (-9,051 bytes). File counts match. The branch is 54 commits behind master, so the small negative delta is master
drift, not this change: a pure refactor with no package change adds about 0 MB. Well under +5 MB and the 60 MB stop.

## 6. Tests

- **Fails before, passes after:** with the old `CommunicationService.cs` copied back, the new test file does not compile (CS0426:
  `AttachmentSourceCaps` / `CheckedAttachmentSource` do not exist). With the new file, it passes. The current file was then restored.
- **Characterization:** `CommunicationServiceEmailAttachmentReadCharacterizationTests` passes 26 of 26 and was not edited.
- **New file:** `CommunicationServiceAttachmentCheckTests` passes 4 of 4:
  - per-file cap gives 413 before any download;
  - predicate gives 415 for a disallowed second file, which is never downloaded;
  - email caps pass a 30 MB file of any type (`.pdf` and `.exe`), one theory with 2 cases.
  The scope is the POML's step 5 and negative criteria only.
- **`FullyQualifiedName~Services.Communication`:** 2280 of 2280 pass. That is 2270 at task 001 plus 4 here; the remaining 6 are
  task 003's in-flight materializer tests in the same tree.
- **ArchTests:** `tests/Spaarke.ArchTests` passes 3088 of 3088. The run includes task 003's in-flight parity guard file from the same tree.
- **Build:** `dotnet build src/server/api/Sprk.Bff.Api/` has 0 warnings and 0 errors.

## 7. Review (Step 9.5): adr-check and code-review on the diff

adr-check found no violation:

- ADR-007: no Graph type in the diff; bytes go through `SpeFileStore`.
- ADR-010: no registration; two internal nested records and two internal methods.
- ADR-019: existing codes only (§2).
- ADR-045: one send path, unchanged.
- ADR-052: synchronous request work.
- ADR-038: see K2.
- ADR-008, ADR-013 and ADR-028: not touched.

code-review found no F-class finding. Known limits, one line each:

- **K1 (#3903, in moved code):** the lookup, metadata and download refusals still put raw `ex.Message` in ProblemDetails `detail`.
  Fixing that changes email behaviour, and the unmodified characterization tests assert it (`Contain("dataverse down")` and others),
  so it stays with #3903.
- **K2:** the new test file sits in the grandfathered `Services/Communication` folder, not a KEEP path, because the POML fixes the
  location. `/test-diet` at task 090 decides.
- **K3 (task 004 must handle):** the per-file cap reads SPE's reported size. A file with no reported size counts as 0 bytes, as the
  email total always has, so it passes pre-flight. The materializer's own gate re-checks the real stream length after the send. Graph
  always reports a file's size, so no real path is known.
- **K4 (task 004 must handle):** content type is inferred from the extension by `InferContentType`, which has no `.md` mapping. A
  Markdown document gets `application/octet-stream` and would fail a predicate built on the allow-list (which includes
  `text/markdown`). Adding `.md` changes the email's content type for `.md` files, so it is not done here. Task 004 either adds the
  mapping (an email change it must declare) or makes its predicate extension-aware.
- **K5:** `onChecked` comes after `ct` because an optional parameter must come last. This is style only.

No adversarial-reviewer pass was run inside this sub-agent. The session that runs task-execute decides whether to run the per-task pass
(root §8.5).

## 8. Conflict-check

The main session ran `/conflict-check` before launch. PR #3907 (word-add-in-r1) edits 293–4620 of master. This diff is entirely at
5084 onward, inside the method region and its new helpers.
