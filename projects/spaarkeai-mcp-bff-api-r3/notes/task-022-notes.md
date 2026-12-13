# Task 022 — StagedDocumentPersistService (notes)

Rigor: FULL (tags auth/tenant-isolation; modifies tests). Owner option A (explicit HttpContext) — decisions.md "Task 022 auth inputs".

## Files

- NEW `src/server/api/Sprk.Bff.Api/Services/Documents/StagedDocumentPersistService.cs` (service + request/result records + codes)
- `Infrastructure/DI/DocumentsModule.cs` — one Scoped registration
- `Api/DataverseDocumentsEndpoints.cs` — `EnqueueAttachedFileIndexingAsync` private → internal, returns `bool` queued (route ignores it)
- `Api/DocumentOperationsEndpoints.cs` — `BuildDocumentProfileJob(documentId, correlationId, source)` extracted (route passes "MatterCreationWizard")
- `Api/OBOEndpoints.cs` — `ValidatePathForOBO` private → internal (the service asks the route's own path rule; review F2 "copied, drifted")
- Tests: NEW `tests/integration/data-mutation/DocumentContainer/StagedDocumentPersistServiceTests.cs` (+ shared `StagedSaveRig`),
  NEW `tests/integration/auth/Documents/StagedDocumentPersistServiceAuthTests.cs`,
  NEW `tests/integration/contract/Api/Documents/DocumentProfileAnalyzeContractTests.cs` (characterization, green BEFORE the helper move),
  `tests/integration/contract/Api/Documents/DocumentFileAttachContractTests.cs` (+1 characterization test of the index request, green BEFORE)

## ArchTest roster edit needed (NOT made — main session's)

`tests/Spaarke.ArchTests/SpeWriteSinkContainerProvenanceGuardTests.cs` AllowList, next to the `Api/OBOEndpoints.cs` rows:

```csharp
        new SinkSite("Services/Documents/StagedDocumentPersistService.cs", "UploadSmallAsync", 1,
            Provenance.ServerDerivedRecord, "",
            "RecordContainerResolver.ResolveForRecordAsync(table, request.RecordId) -> decision.ContainerId",
            "spaarkeai-mcp-bff-api-r3 task 022: the server-side save of a Copilot-staged file to an existing matter or project, "
            + "composing the record-keyed upload route's steps. The record is decided first as the caller "
            + "(RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync, entity.associate_document), and the container is "
            + "derived from THAT record with the two-argument overload (no fallback; a secure record with no container throws "
            + "secure_record_container_missing). Nothing in the request names a container or drive (ADR-003; ADR-007)."),

        new SinkSite("Services/Documents/StagedDocumentPersistService.cs", "DeleteFileAsync", 1,
            Provenance.ServerDerivedRecord, "",
            "the (driveId, item.Id) THIS call just uploaded — driveId from the record's server-derived container, item.Id from "
            + "Graph's upload response",
            "Task 022: best-effort cleanup of the item this same call created under conflictBehavior=fail when no document keeps "
            + "it (attribution not recorded, row not created, or file not attached) — never a caller-named item, so no orphan "
            + "blocks a retry with a name collision (ADR-003; ADR-007). Same shape as the OBO route's DeleteFileAsync #1."),
```

## Gates

- Adversarial review pass 1 + pass 2 (Opus, independent). Fixed: 4 ArchTest families (flat upload path, ISS-010 K2/D1,
  048 fix 2), exception messages in logs (409 names the file), cancellation after the row exists, the orphan upload that blocked
  retries, the copied path rule, the 10 MB copy, the "removed document" log text, the concurrency note. Every fix proven: 8 tests
  fail on the pre-fix service, pass after.
- Known limits / to file (main session — `/project-defer-issue-tracking` writes a GitHub issue, outside this agent's brief):
  - K2 (NFR-05 vs ADR-015): `UploadSessionManager.UploadSmallAsync` logs and tags the upload path (the file name) at Information on
    every app-only upload (and in its 403/409/429 catches) — shared code, the wizard's too. Owner decides before 026/043.
  - K4: the index job carries `http.TraceIdentifier` (attach route's helper), the profile job `request.CorrelationId`.
  - K4: no auth test drives an external caller through the narrowing (rig uses AllVisibleDocumentNarrowing); the ArchTest
    `EveryDocumentResourceGrant_GoesThroughTheNarrowingHelper` holds the call shape.
  - K1: a row whose delete fails stays without its file (logged), as in the wizard.
- uac-r2 review of the caller path is owed at PR (that session was not reachable from this agent).

## Publish size and CVE

- CVE: `dotnet list src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj package --vulnerable --include-transitive` → no vulnerable
  packages (2026-12-13).
- Publish-size delta: NOT measured by the task agent. The branch side cannot be a fresh worktree of this task alone (the work is
  uncommitted and shares the tree with 012/020/021/041). The change adds one source file and no package or asset, so the delta is
  expected to be ~0 MB; the main session measures master vs the commit that carries 022.
