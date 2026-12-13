# Task 021 — pre-fill entry point taking tenant + staged files

## Gate

consolidation-r1's OK was not obtainable (session not accepting messages); the owner approved the task in its place on 2026-12-12 (`decisions.md`, "Peer OKs for tasks 012, 020, 021"). consolidation-r1 reviews at PR time.

## What changed

| File | Change |
|---|---|
| `Services/Workspace/PreFillStagedFile.cs` (new) | `record PreFillStagedFile(FileName, ContentType, ReadOnlyMemory<byte> Content)`; `ValidateStagedFiles` (per-file rule, returns `PreFillFileProblem(Index, PreFillFileRefusal, Message)`); internal `ValidateFormFiles` (the routes' rule), `FromFormFilesAsync` (route adapter), `OpenReadStream` (no copy). One copy of the 10 MB / extension / content-type rules, previously duplicated in both services. |
| `MatterPreFillService.cs`, `ProjectPreFillService.cs` | New `AnalyzeStagedFilesAsync(string? tenantId, string callerOid, IReadOnlyList<PreFillStagedFile> files, string traceId, CancellationToken ct)` holds the former body. `AnalyzeFilesAsync(IFormFileCollection, userId, HttpContext, ct)` reads the uploads into memory, takes `tid` (or the long tenant-id claim) and `TraceIdentifier`, and delegates. `ValidateFiles` delegates to `PreFillStagedFile.ValidateFormFiles`. The 45 s cap, reason strings, log templates and parse path are unchanged. |

No user token, OBO or other claim is used anywhere on the linear path (checked: `WorkspacePrefillAi.RunPrefillActionAsync` → `ActionResolver` / `ActionRunner` / `LookupChoicesResolver`, `ConsumerRoutingService`, `TextExtractorService`); escalation trigger 2 did not fire.

## Deviations from the POML

- `tenantId` is `string?`, not `string`: the Console route passes whatever the claim gives (possibly nothing), exactly as before, and the facade already takes `string?`. The job (023) always passes a tenant.
- Added `PreFillFileRefusal` + `PreFillFileProblem` (in `PreFillStagedFile.cs`). Justification (root §11): existing — the services' private `ValidateFiles` returns messages only; extension — not possible without a kind, because task 024 must map each refusal to `record.files_too_large` / `record.file_type_not_allowed` / `record.file_invalid`; cost of doing nothing — 024 would parse English messages to pick a reason code.
- `ValidateStagedFiles` is per-file only; an empty list returns no problems. "At least one file" stays in the routes' `ValidateFiles`; the count and 30 MB total are 024's (FR-02).
- Step 1 merge of origin/master and step 6 (TASK-INDEX/POML status) were not done: the shared-worktree brief forbids them; the main session does both. consolidation-r1 task 065 (e4b139499c) is already in the branch.

## Tests (tests/unit/Sprk.Bff.Api.Tests/Services/Workspace/)

- Characterization first (passed on the unchanged services, 40/40 with the existing tests): route passes the `tid` claim and `TraceIdentifier`; route TIMEOUT result (matter `TIMEOUT: …`; project empty + timeout log); `ValidateFiles` exact messages (both services).
- Overload: same response and same extractor bytes as the route for the same file (matter, project); not configured; NO_TEXT; TIMEOUT; sentinel file name + sentinel text never in a log (matter: success / not-configured / timeout; project: success); signature takes no `HttpContext`, `IFormFileCollection` or token. All built with no `HttpContext` or `IHttpContextAccessor`.
- `ValidateStagedFiles`: empty, > 10 MB, `.txt`, disallowed content type refused with the same messages as `ValidateFiles`; `.eml`, empty content type and exactly 10 MB accepted.
- Mutation check: route passing `null`/`"mutant"` for tenant/trace and a debug log of the file name made 4 tests fail; restored.
- Results: pre-fill classes + PrefillParityTests + WorkspaceEndpointsContractTests 90/90; all `Workspace|PrefillParity` tests 656/656; ArchTests `ADR013|Adr038|LayerDependency` 28/28. BFF builds with 0 warnings (TreatWarningsAsErrors). `dotnet format whitespace --verify-no-changes` clean on the 5 files.

## BFF hygiene (root §10, ADR-029)

- Placement: in the BFF, inside the existing `Services/Workspace` pre-fill services — an overload of existing surface plus its input record; no endpoint, DI registration, package or background work (`bff-extensions.md` A). AI only through `IWorkspacePrefillAi` (ADR-013).
- Publish size (2026-12-12), `dotnet publish -c Release src/server/api/Sprk.Bff.Api -o …\deploy\api-publish` from fresh worktrees under `C:\tmp\pubsize\mcpr3-021`, framework-dependent (default RID), Release, `Compress-Archive -CompressionLevel Optimal`, PDBs included, 185 files each side:
  - origin/master `ed91dc456b`: 42.864 MB (44,945,730 bytes)
  - branch HEAD `14cb6b39cb` (pre-task): 42.894 MB (44,977,806 bytes)
  - HEAD + task 021: 42.898 MB (44,981,802 bytes)
  - Task delta +0.004 MB (+3,996 bytes); branch vs master +0.034 MB. Far below +5 MB / 55 MB / 60 MB.
  - The branch-side worktree held copied files, so `Remove-WorktreeSafe.ps1` refused it until `-Force`; all three removed, folder deleted.
- CVE: `dotnet list src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj package --vulnerable --include-transitive` — no vulnerable packages. No package changed.

## Found in passing (not fixed; out of scope)

- ADR-015: `MatterPreFillService.ParseAiResponse` logs up to 500 chars of the model response when every parse fails ("AI response could not be parsed by any method. First 500 chars …") and the entity path logs `documentType`; `ProjectPreFillService.ParseAiResponse` logs up to 500 chars on a JSON error. Both the Console route and the new overload reach them. Not changed here because the brief keeps the Console's log lines unchanged and the files are consolidation-r1's. Needs filing (`/project-defer-issue-tracking`) by the main session.
- The routes' 400 message still says "Only PDF, DOCX, and XLSX files are accepted." although `.eml` is accepted (kept verbatim).

## Fix round 1 (ADR-015 parse-failure logs; owner decision 2026-12-13, option A)

Defect (adversarial review F4 + F2): `MatterPreFillService` / `ProjectPreFillService` logged up to 500 chars of the model's output on a parse failure, and the matter service logged the model's `documentType` string. Model output echoes document content; the staged path (Copilot job, task 023) and the Console route both reached these lines, and the `AnalyzeStagedFilesAsync` remarks ("no file name and no extracted text") were false.

Change (both services; endpoints' responses unchanged):
- Matter, direct-parse `JsonException`: the exception is no longer passed to the logger (its `Message` quotes the offending character). Logs `ResponseLength`, `ResponseShape`, `ErrorPath` (only when it is exactly a DTO property name or `$`; otherwise `(other)`), `ErrorLine`, `ErrorBytePosition`.
- Matter, all-methods-failed: logs `ResponseLength`, `ResponseShape`, `DirectParse` (`json-error` | `no-fields`), `EntityExtraction=no-fields`, `PartialJsonExtraction=no-fields`. The first-500-chars text is gone from the log.
- Matter, entity extraction: `documentType='<raw>'` became `DocumentTypePresent=<bool>`. No known-value set exists in the code to normalise against, and nothing uses the value, so presence is all that can be logged without content.
- Project `JsonException`: same fields as the matter direct-parse line; no exception object, no raw text.
- `ResponseShape` = `empty` | `object` | `array` | `object-unterminated` | `array-unterminated` | `text` (first/last non-whitespace char class; `*-unterminated` is the truncation signature). Private helpers in each service, matching the existing duplicated `StripMarkdownCodeFences`.
- `PreFillResponse.DebugRawAiResponse` (`PARSE_FAILED: <500 chars>` / `OK: ...`) is a response field and is unchanged; confirmed nothing in `src/` logs it.
- Remarks on both `AnalyzeStagedFilesAsync` now state what a parse failure logs.

Tests: sentinel theories extended (matter: `parse-failed-prose`, `parse-failed-truncated`, `parse-failed-no-fields`, `document-type`; project's single fact became a theory with `parse-failed-prose`, `parse-failed-wrong-type`) plus two diagnostics theories asserting the logged fields and the unchanged PARSE_FAILED / empty response. Fail-before: with the old log calls restored, 11 of the new cases failed (the 3 pre-existing sentinel cases still passed); after, 0. No existing test pinned the old log text.

Found outside the two services (not fixed): the Console endpoints log `Errors={Errors}` on a 400 (`WorkspaceMatterEndpoints.cs` ~112, `WorkspaceProjectEndpoints.cs` ~80), and those messages embed the uploaded file name (`File '<name>' is empty.`), an ADR-015 file-name leak on the Console route only. See the report for the full list.

## Fix round 2 (2026-12-13)

Owner decision: fix the pre-fill logging properly. Round 1 removed model output from the parse-failure logs; round 2 closes the two defects it found on the same path, plus the `.eml` message gap.

1. **ADR-015 file-name leak on the 400 log.** `WorkspaceMatterEndpoints.HandlePreFill` and `WorkspaceProjectEndpoints` logged `Errors={Errors}`, and the messages embed the upload's file name ("File '<name>' is empty."). The log now carries `ErrorCount` and `RefusalKinds` (`no_files`, `empty`, `too_large`, `unsupported_type`, `unsupported_content_type`), from the new `PreFillStagedFile.DescribeFormRefusalKinds` (it reuses the per-file rule's `PreFillFileRefusal`; no new validation). The HTTP 400 body (`detail`, `errors`) is unchanged. Test: `PreFillValidationLogContractTests` (in `WorkspaceEndpointsContractTests.cs`, own host with a log-capture provider) posts sentinel-named files to both routes, asserts the body still names the file and no log line contains the sentinel. Fails on the old endpoints, passes now.
2. **`TryParseEntityExtractionFormat` threw on a non-string value.** `documentType` (and the entity `name`/`value` and key/value `key`/`value`, same call) used `JsonElement.GetString()`, which throws `InvalidOperationException` (not a `JsonException`) on a number, object, array or boolean, so a well-formed response became an `EXCEPTION` response plus a `LogError`. A `StringOrNull` helper now treats a non-string as absent. Test: `AnalyzeStagedFiles_EntityFormatWithNonStringDocumentType_ParsesTheFields_NotAnException` (42, object, array, true, null); fails before for the first four.
3. **`.eml` message gap.** `AllowedExtensions` is `.pdf .docx .xlsx .eml` and the content-type list includes `message/rfc822`, but the 400 text said "Only PDF, DOCX, and XLSX files are accepted." Text now reads "Only PDF, DOCX, XLSX, and EML files are accepted." (acceptance unchanged). Both `ValidateFiles_RefusedFiles_*` characterisation tests updated. `WorkspaceFileEndpoints.cs` has its own list (PDF, DOCX, XLSX, TXT, MD, CSV) for a different route; not touched.

Not fixed (reported): `entity.TryGetProperty` / `kv.TryGetProperty` in the same method throw `InvalidOperationException` when an array element is not an object (e.g. `"entities":["x"]`); same EXCEPTION outcome, not in the brief.

## Main session follow-up (2026-12-13)

TryParseEntityExtractionFormat skips non-object elements of `entities` / `keyValuePairs` (`JsonElement.TryGetProperty` threw InvalidOperationException -> EXCEPTION response). Test `AnalyzeStagedFiles_EntityFormatWithNonObjectListElements_SkipsThem_AndParsesTheRest`: 2/2 failed before, pass after.

