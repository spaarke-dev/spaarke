# Task 040 notes: frozen-bytes tests of DataverseUpdateRecordHandler

Result: `tests/integration/regression/RecordUpdate/DataverseUpdateRecordHandlerFrozenBytesTests.cs` (42 tests, KEEP path, compiled by the existing regression glob). All pass on unchanged production code. No production file touched.

## What is pinned

- `ValidateChat`: success path; missing `TenantId`; every `TryParseArgs` message (empty, non-object, no/ill-typed/blank/invalid `tablename`, no/invalid `recordId`, no/non-object `item`; malformed JSON by its fixed prefix); `RefuseFixedAfterCreateColumns` (signal, decision record, communication BFF-owned column); `RefuseWriterOnlyTableUpdate` (signal, decision record, budget revision, chat wording); `RefuseWriterOnlyColumns` (invoice AP export claim). Each refusal has the same words in `ExecuteChatAsync`, with the reason code, and zero client calls.
- `ValidateChatBeforeConfirmAsync`: open-inquiry To Do close refusal (exact message, three reads, no PATCH); pass-through when not an inquiry close, when the table metadata read fails, and when the inquiry check is unavailable (503 on the execute leg, fail closed).
- `ExecuteChatAsync`: ordinary `sprk_matter` and `sprk_project` update (call log in order: metadata GET then the 3-argument `PatchAsync`, exact path and body string, full result JSON incl. citations and metadata); 404 and 412 mapped through `MapClientError`; project filed under a matter (application conditional write `UpdateRecordFieldsIfUnchangedAsync` at the version read, no PATCH of either overload on the caller's client; with another column: the caller's 3-argument PATCH last, then the write at the re-read version; conflict: `sdap.inherit.changed_concurrently`).
- Volatile values normalized in one helper, `Frozen`: `toolId`, `execution` (stated in the class XML doc).

## Sanity mutation (acceptance criterion)

Locally changed two literals in `DataverseUpdateRecordHandler.cs` ("NOT written" to "not written" in `FixedAfterCreateMessage`; "Updated" to "Changed" in the success summary), ran the new tests: 6 failed (3 refusal rows, ordinary matter, ordinary project, project filing), 36 passed. Both edits reverted; `git diff -- src/.../Services/Ai` is empty.

## Gap for task 041

No test pins `If-Match: *` on the real `DataverseUserClient.PatchAsync(path, body, ct)` (searched `tests/` for `If-Match` with the client; only the versioned-ETag path in `RouteCallProfile` and comments). These tests pin only the overload the handler calls. 041 should add a real-client header test if the header must survive the extraction.

## Beyond the closed coverage set (one-line justification each)

- Execute-time inquiry To Do row read failure, and 503 unavailable: same block as the refusal at :383-395, the fail-closed legs of the same check.
- Metadata read failure and "no entity-set name" at :368-377: first execute-time exits, cheap, and 041 will move code around them.
- "Dataverse request failed." fallback and table-name trim/lower-case: `MapClientError` and `TryParseArgs` behaviours the PATCH path depends on.
- Project filing conflict and no-application-writer fail-closed: the two refusals that distinguish the versioned application write from the plain PATCH.

## Observations for 041 (frozen as they are; not defects on a real path)

- The success summary and `userSummary` say "under the calling user's permissions" even when the pair was written by the application (project filing). Wording only.
- The no-application-writer refusal reads "The update was NOT written: What a project ..." (capital W mid-sentence) and carries `DATAVERSE_SERVICE_ERROR`.

## Gates

code-review (standard, manual per skill steps): no F-class findings; K-class: malformed-JSON wording pinned by prefix only (System.Text.Json's own text), the ordered call logs depend on the handler's read order by design. adr-check: ADR-038 (KEEP path, no HttpMessageHandler/IServiceClient mocks, no time APIs, no `WithWebHostBuilder`), ADR-002/010/013 not engaged (test-only); `Spaarke.ArchTests` Adr038 / SharedHost / WithWebHostBuilder guards: 98 passed. Format: `dotnet format whitespace --verify-no-changes` clean (file is CRLF).

rework: none task 040
