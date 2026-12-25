# Task 004 — `WithWebHostBuilder` inventory and ratchet notes

> Task: `tasks/004-withwebhostbuilder-ratchet-baseline.poml` (FR-12). Guard: `tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`.
> Inventory taken 2026-12-09 on branch `claude/ths-p0-004` (base `97e28b4afc`).

## Inventory

Scanned: `tests/unit/Sprk.Bff.Api.Tests`, `tests/integration/{auth,regression,data-mutation,tenant,contract,seam}`,
`tests/unit/domain` (2,595 `.cs` files; `obj`/`bin` excluded). Grep for `WithWebHostBuilder`: 75 lines.

| Class | Lines | Sites | Files |
|---|---|---|---|
| Comment / XML doc only (not a call) | 6 | — | — |
| Fixture construction (allowed) | 3 | 3 | 3 |
| Per-test (baselined) | 66 | 66 | 60 |

The classifier reproduces this exactly: the ratchet's main test passes with the 60-entry baseline, which is the per-test
column below (one entry per file, count = per-test sites in the file). Design §4.7 estimated ~70 sites in 63 files.

Fixture construction (not baselined):
- `contract/Api/Communication/CommunicationTemplateListHost.cs:104` — lazy `??=` property of a class fixture (`IClassFixture<CommunicationTemplateListHost>` in two classes).
- `contract/Api/Communication/DirectThreadContractTests.cs:235` — constructor of `DirectThreadContractHost` (`IClassFixture<DirectThreadContractHost>`).
- `contract/Api/Communication/PrivateMessageSendHost.cs:55` — constructor of a class fixture (two consumers).

Per-test sites that look like fixture construction but are not: the nested `Host` constructors in
`OfficeAttachmentContentDuplicateTests`, `OfficeCollisionDocumentNarrowingTests` and `OfficeContentDuplicateJobStatusTests`
(`using var host = new Host();` in each test). They are baselined.

| File | Line | Classification | Owner |
|---|---|---|---|
| `tests/unit/Sprk.Bff.Api.Tests/EndToEnd/Phase1SmokeTest.cs` | 588 | per-test | 042 |
| `tests/unit/Sprk.Bff.Api.Tests/Eval/PredictMatterCostEvalHarnessTests.cs` | 786 | per-test | 042 |
| `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/AssignTaskNotifierRegistrationTests.cs` | 41 | per-test | 051 |
| `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/BillingDecisionRecorderRegistrationTests.cs` | 31 | per-test | 051 |
| `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/EmailDocumentCreateShareeMirrorRegistrationTests.cs` | 68 | per-test | 051 |
| `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/GateDecisionRecordSharingRegistrationTests.cs` | 43 | per-test | 051 |
| `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/RefileWriterReconcilerRegistrationTests.cs` | 105 | per-test | 051 |
| `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/OfficeVersionSaveFactoryTests.cs` | 22 | comment (not a call) | 014 |
| `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/OfficeVersionSaveFactoryTests.cs` | 35 | per-test | 014 |
| `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/OfficeVersionSaveFactoryTests.cs` | 77 | per-test | 014 |
| `tests/integration/auth/ExternalAccess/BinderFaultStatusTests.cs` | 213 | per-test | 035 |
| `tests/integration/auth/ExternalAccess/LicensedFirstSignInHintTests.cs` | 158 | per-test | 035 |
| `tests/integration/auth/Mcp/McpCallerPathTests.cs` | 349 | per-test | 041 |
| `tests/integration/auth/UnifiedAccessControl/AccessCacheInvalidationTests.cs` | 342 | per-test | 041 |
| `tests/integration/auth/UnifiedAccessControl/AccessCacheInvalidationTests.Shares.cs` | 385 | per-test | 041 |
| `tests/integration/regression/Issue2756_RateLimitRejectionLogTests.cs` | 41 | per-test | 042 |
| `tests/integration/regression/Issue2762_AuthFailureLogTests.cs` | 92 | per-test | 035 |
| `tests/integration/regression/Issue3232_BriefingAppliesSavedPreferencesTests.cs` | 176 | per-test | 035 |
| `tests/integration/regression/Issue3313_ExternalAccessLogHygieneTests.cs` | 157 | per-test | 035 |
| `tests/integration/regression/Mcp/McpSizeMeasurement.cs` | 407 | per-test | 042 |
| `tests/integration/regression/PreAuthTokenClaimLoggingRetirementTests.cs` | 78 | per-test | 035 |
| `tests/integration/data-mutation/DocumentModifiedByPerson/DocumentModifierPersonToleranceTests.cs` | 859 | per-test | 034 |
| `tests/integration/data-mutation/ExternalAccess/AssignedAccessWriterTriggerTests.cs` | 115 | per-test | 040 |
| `tests/integration/data-mutation/ExternalAccess/ProvisionAssignCascadeChildOwnerTests.cs` | 546 | per-test | 040 |
| `tests/integration/data-mutation/ExternalAccess/ProvisionProjectIdempotencyTests.cs` | 470 | per-test | 040 |
| `tests/integration/data-mutation/ExternalAccess/SecureChildTransitionTests.cs` | 539 | per-test | 040 |
| `tests/integration/data-mutation/ExternalAccess/SecureChildTransitionTests.cs` | 564 | per-test | 040 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeAttachmentContentDuplicateTests.cs` | 58 | per-test | 010 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeAttachmentSaveNamingTests.cs` | 216 | per-test | 014 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeCollisionDocumentNarrowingTests.cs` | 54 | per-test | 013 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeContentDuplicateJobStatusTests.cs` | 85 | per-test | 010 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeEmailAttachmentsAddReviewTests.cs` | 255 | per-test | 011 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeEmailAttachmentsAddSameNameTests.cs` | 150 | per-test | 011 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeEmailDocumentCommunicationLinkTests.cs` | 754 | per-test | 010 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeEmailReSaveAddsAttachmentsTests.cs` | 146 | per-test | 012 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeEmailReSaveFailClosedTests.cs` | 202 | per-test | 012 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeEmailSaveMessageKeyTests.cs` | 198 | per-test | 012 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeEmailSentDateTests.cs` | 163 | per-test | 012 |
| `tests/integration/data-mutation/OfficeVersionSave/OfficeSaveConfirmsSuggestedFilingTests.cs` | 668 | per-test | 013 |
| `tests/integration/contract/Api/Ai/AiSpendLimitContractTests.cs` | 91 | per-test | 036 |
| `tests/integration/contract/Api/CatalogHealthMemoContractTests.cs` | 301 | per-test | 036 |
| `tests/integration/contract/Api/Communication/CommunicationSendContractBaselineTests.cs` | 144 | per-test | 036 |
| `tests/integration/contract/Api/Communication/CommunicationTemplateListHost.cs` | 104 | fixture construction |  |
| `tests/integration/contract/Api/Communication/DirectThreadContractTests.cs` | 235 | fixture construction |  |
| `tests/integration/contract/Api/Communication/PrivateMessageSendHost.cs` | 55 | fixture construction |  |
| `tests/integration/contract/Api/Compose/ComposeIdentityKeyHealthCheckContractTests.cs` | 251 | per-test | 036 |
| `tests/integration/contract/Api/ContentUnderstandingHostContractTests.cs` | 44 | per-test | 036 |
| `tests/integration/contract/Api/ContentUnderstandingHostContractTests.cs` | 70 | per-test | 036 |
| `tests/integration/contract/Api/Documents/DocumentEmailIdentityContractTests.cs` | 616 | per-test | 031 |
| `tests/integration/contract/Api/Documents/DocumentEmailIdentitySavedAttachmentsBatchTests.cs` | 126 | per-test | 031 |
| `tests/integration/contract/Api/Documents/DocumentEmailIdentitySavedAttachmentsContractTests.cs` | 196 | per-test | 031 |
| `tests/integration/contract/Api/Documents/DocumentEmailIdentityStandaloneAttachmentsContractTests.cs` | 346 | per-test | 031 |
| `tests/integration/contract/Api/Insights/InsightEndpointsContractTests.cs` | 874 | per-test | 030 |
| `tests/integration/contract/Api/Insights/InsightEndpointsContractTests.cs` | 906 | per-test | 030 |
| `tests/integration/contract/Api/Insights/InsightsAssistantEndpointContractTests.cs` | 593 | per-test | 030 |
| `tests/integration/contract/Api/Insights/InsightsSearchEndpointContractTests.cs` | 688 | per-test | 030 |
| `tests/integration/contract/Api/Mcp/Briefing/GetBriefingToolTests.cs` | 390 | per-test | 036 |
| `tests/integration/contract/Api/Mcp/Briefing/GetBriefingToolTests.cs` | 555 | per-test | 036 |
| `tests/integration/contract/Api/Mcp/Finance/GetMatterFinanceToolContractTests.cs` | 282 | per-test | 036 |
| `tests/integration/contract/Api/Mcp/Finance/GetMatterFinanceToolContractTests.cs` | 350 | comment (not a call) | 036 |
| `tests/integration/contract/Api/Mcp/McpHostContractTests.cs` | 236 | per-test | 036 |
| `tests/integration/contract/Api/Mcp/Portfolio/GetPortfolioToolTests.cs` | 245 | per-test | 036 |
| `tests/integration/contract/Api/Memory/PinnedMemoryEndpointsContractTests.cs` | 646 | per-test | 033 |
| `tests/integration/contract/Api/Office/OfficeEndpointsContractTests.cs` | 2306 | comment (not a call) |  |
| `tests/integration/contract/Api/Office/OfficeEndpointsContractTests.cs` | 2493 | comment (not a call) |  |
| `tests/integration/contract/Api/Office/OfficeEntitySearchAuthorizationContractTests.cs` | 330 | per-test | 024 |
| `tests/integration/contract/Api/Office/OfficeMatterTypeLookupContractTests.cs` | 26 | comment (not a call) | 024 |
| `tests/integration/contract/Api/Office/OfficeMatterTypeLookupContractTests.cs` | 86 | per-test | 024 |
| `tests/integration/contract/Api/Office/OfficeMatterTypeLookupContractTests.cs` | 190 | per-test | 024 |
| `tests/integration/contract/Api/Office/OfficeQuickCreateAdapterContractTests.cs` | 469 | per-test | 021 |
| `tests/integration/contract/Api/Office/OfficeQuickCreateFieldsContractTests.cs` | 429 | per-test | 021 |
| `tests/integration/contract/Api/Office/OfficeQuickCreateMembershipPublishTests.cs` | 103 | per-test | 020 |
| `tests/integration/contract/Api/Office/OfficeTestHostHermeticityTests.cs` | 45 | comment (not a call) |  |
| `tests/integration/contract/Integration/Workspace/WorkspaceEndpointsContractTests.cs` | 699 | per-test | 033 |
| `tests/integration/seam/Signals/RecordProcedureRepairSeamTests.cs` | 353 | per-test | 042 |
## Owner assignment for files no conversion POML names

These files have per-test sites but appear in no conversion POML's file list. Assigned here by namespace/folder; the
owning POMLs should add them (reported to the main session):

| File | Assigned | Why |
|---|---|---|
| `tests/integration/auth/ExternalAccess/LicensedFirstSignInHintTests.cs` | 035 | Integration.Auth.ExternalAccess, same shape as `BinderFaultStatusTests` |
| `tests/integration/contract/Api/Compose/ComposeIdentityKeyHealthCheckContractTests.cs` | 036 | remaining Api classes, health check |
| `tests/integration/regression/Issue2756_RateLimitRejectionLogTests.cs` | 042 | `Sprk.Bff.Api.Tests.Regression` namespace |
| `tests/integration/regression/Issue3313_ExternalAccessLogHygieneTests.cs` | 035 | `Sprk.Bff.Api.Tests.Integration.Regression` namespace |
| `tests/integration/regression/Mcp/McpSizeMeasurement.cs` | 042 | `Regression.Mcp`; a measurement run by `Mcp.Conformance.Host`, not an xUnit test — 042 keeps (FR-05-style entry) or converts it |

## Deviations from the POML

- **Classifier over a C# syntax tree, not `SourceScan.CodeText`.** Step 2 names `CodeText`; the guard reads source through
  `SourceScan.ReadText` and parses it with Roslyn (`Microsoft.CodeAnalysis.CSharp`, already referenced by
  `Spaarke.ArchTests`, used by `ContactCreateAroundRemovalGuardTests` and others). Telling a test method from a fixture
  constructor needs the enclosing member, which brace matching over `CodeText` gets wrong when `//` appears inside a string
  (CodeText cuts the line) or a string holds a brace. A syntax tree is not a semantic model, so the escalation trigger did
  not fire: every site separates by source shape (enclosing member + fixture type names).
- **Count-based entries.** Entries carry a per-file site count, so a conversion that keeps a start-up site (FR-05) lowers the
  count and rewrites the reason ("keeps its own host (FR-05): …") instead of removing the entry. `conversion-procedure.md`
  §5 says only "remove the entries"; it should mention this case (main session; not edited here).

## Test scope (beyond the acceptance criteria's named behaviours)

- Must-fire rows for a factory method called per test (`this?.WithWebHostBuilder`), a nested `Host` built per test and a
  deferred call in a fixture constructor; must-not-fire rows for `InitializeAsync`, a lazy `??=` property, a static field
  and a comment/string: each is a branch of the classifier, and ADR-038 A1 asks for a control per accepted shape.
- Layout control (sorted, reason above, blank line after, owner 010–051): acceptance criterion 4 made mechanical, because
  parallel conversion PRs edit the baseline and a layout drift brings back merge conflicts.

## Verification and review

- `WithWebHostBuilderRatchetTests`: 14/14 pass. Mutations (classifier forced to "never per-test" / "always per-test"):
  6 and 11 of 14 fail, so the must-fire and must-not-fire controls bite. The guards that scan `tests/**` (Adr038TestBan,
  TestHostCredential, RouteAuthorization, TenantIsolation I1-I6, SourceScanSnapshot, others): 170 + 229 tests pass.
- Code review fix: the planted fixture first derived from `WebApplicationFactory<Program>`, which made
  `TestHostCredentialGuardTests` (it scans `tests/**` by regex, string literals included) fail. Planted types now derive
  from a fictional `PlantedFactoryBase`. Gotcha for later guards: planted source text in `tests/Spaarke.ArchTests` is read
  by the other `tests/**` scans.
- Known limits (K1/K4, one line each): a `??=` into a local in a fixture method counts as a cache; fixture types are
  matched by name (suffix of the nested path), not resolved; a `Lazy<T>` host in a fixture fires; granularity is per file.

rework: fix-round-1 task 004
