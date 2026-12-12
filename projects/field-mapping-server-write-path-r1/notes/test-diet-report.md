# Test diet report - field-mapping-server-write-path-r1

**Run date**: 2026-12-07
**Branch**: work/field-mapping-server-write-path-r1 (merged with master)
**Scope**: test files added or modified by project commits since 2026-09-28 (spec 2026-10-19), per file; client jest, ArchTests and Pester included. Touch-radius applied: whole files classified. Executed read-only; no file deleted or moved.

**Scope method**: `git log origin/master --since=2026-09-28 --name-only -- tests/ src/**/__tests__ ...` filtered to commits whose subject carries the project markers (scope `field-mapping*`, `fm-*`, or DI-024/038/053/058/060 of this project), excluding merge commits and other projects (intake, ebilling, spa-r4, uac-r2, mcp, provisioning). 329 commits matched (hashes at the end). 346 files touched; 11 no longer exist (removed or renamed in-project); 335 live files classified; `tests/fixtures/**` excluded as data. Caveat: filter is by commit subject, so a few files are swept only (touched, not authored) and are flagged below.

## Summary

| Class | Count | Action |
|---|---|---|
| MAINTAIN (incl. FITNESS FUNCTION and support helpers) | 325 | confirmed |
| SCAFFOLDING (DELETE candidate) | 0 | none |
| AMBIGUOUS (reviewer judgment) | 5 | listed below |
| ORPHAN | 0 | none (11 subjects already removed in-project, see below) |
| DETACHED | 0 | none found by scan |
| PATH-VIOLATION (PATH-MOVE proposed) | 5 | commands below |
| **Total files in scope** | **335** | - |

Mechanical B-ban scan over all files: no `Mock<HttpMessageHandler>` (the one hit is a comment), no `Mock<IServiceClient>`, no constructor null-check tests, no `Test1/DoIt` names that are not scenario-shaped test data. `GetRequiredService<` hits are test-host resolution inside integration tests (B3 targets DI-registration asserts), not wiring tests. `BindingFlags.NonPublic` in non-ArchTest files: 6 files inspected, 3 raised as AMBIGUOUS, the other 3 scan declared constants/fields (source-shape), not private invocation. Reliability-registry lookup: no scoped file is listed, so no stale entry to remove.

## Delete commands (DO NOT auto-execute)

None. No test meets a ban without a security/KEEP-path protection.

## Path-move commands (heuristic 1: files added after 2026-10-12 under tests/unit/Sprk.Bff.Api.Tests/** outside the KEEP folders)

```bash
git mv tests/unit/Sprk.Bff.Api.Tests/Api/FieldMappings/PushSourceValueShapeTests.cs tests/unit/domain/Dataverse/FieldMapping/PushSourceValueShapeTests.cs
git mv tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventOwnershipContextTests.cs tests/unit/domain/Events/EventOwnershipContextTests.cs
git mv tests/unit/Sprk.Bff.Api.Tests/Services/Dataverse/InvoiceFamilyCoreRecordGuardTests.cs tests/unit/domain/Dataverse/InvoiceFamilyCoreRecordGuardTests.cs
git mv tests/unit/Sprk.Bff.Api.Tests/Services/Dataverse/InvoiceFamilyCoreRecordGuardLineSplitTests.cs tests/unit/domain/Dataverse/InvoiceFamilyCoreRecordGuardLineSplitTests.cs
git mv tests/unit/Sprk.Bff.Api.Tests/Services/Dataverse/InvoiceFamilyCoreRecordGuardWorkAssignmentCycleTests.cs tests/unit/domain/Dataverse/InvoiceFamilyCoreRecordGuardWorkAssignmentCycleTests.cs
```

Notes: PushSourceValueShapeTests (DI-189, added 2026-12-02, no mocks) is this project's own and moves cleanly. The three InvoiceFamilyCoreRecordGuard* files were authored by ebilling-r1/uac-r2 and are only swept (they carry 2, 8 and 10 mocks respectively - check B1/B15 before moving); EventOwnershipContextTests (added 2026-10-28) is an events-project file. Move only after the owning projects agree (AI projects alignment rule). Grandfathered, no action: EventDateOnly/ReadPath/RegardingPayload/StatusWritePath tests, FieldMappingRuleProjectionTests, AssociationMappingTests, ThreadResolverTests and the other pre-2026-10-12 files.

## Ambiguous - reviewer judgment

| File | Reason |
|---|---|
| tests/integration/data-mutation/RecordOwnership/RecordRepairModeTests.cs | method Repair_RunsAsTheSystemPrincipal_NoCallerIdentity_NoWhoAmI reads RepairAsync parameter types by reflection (B8-shaped), but the rest of the method asserts behaviour and the test guards the no-caller-identity security invariant. Suggest keep; optionally drop the reflection line only. |
| tests/unit/domain/Dataverse/RegardingPairTableAccessorTests.cs | shape-only reflection over a private static accessor (B8/B14: asserts internal visibility, read-only, return type). Guards the closed regarding-pair table list that the write path walks; keep unless the list is covered by a behavioural test. |
| tests/integration/contract/Api/Office/OfficeCallerDataverseDoubleTests.cs | method TheWorldsId_IsTheSuitesFixtureId reads private constants from other suites by reflection (B8) - a test-of-the-test fixture-consistency check; the other methods are MAINTAIN. |
| tests/integration/Sprk.Bff.Api.IntegrationTests/ChildRecords/BusinessOwnedAppendToLiveTests.cs | added 2026-10-16 outside the KEEP folders (heuristic 1 path violation); it is a live-environment data-mutation test. Move to tests/integration/data-mutation/ChildRecords/ if it is kept in the CI-run set, else leave as a live-only suite; reviewer to decide. |
| tests/integration/Sprk.Bff.Api.IntegrationTests/Signals/SignalReadRouteTests.cs | 3,509-line file added 2026-10-14 by the signals work, only swept here (touched by a field-mapping commit). Path violation under heuristic 1; not this project's authorship. Owner of the signals project should decide a move to tests/integration/contract/Api/Signals/. |

## Removed or renamed within the project (not counted)

- src/client/shared/Spaarke.UI.Components/src/services/__tests__/FieldMappingService.test.ts
- src/solutions/DocumentUploadWizard/src/components/searchIndexResolver.test.ts
- tests/Spaarke.ArchTests/RouteAuthorizedLookupColumnsCallSiteTests.cs
- tests/integration/Shared/Dataverse/OfficeCallerRightsSetup.cs
- tests/integration/data-mutation/CreatorPerson/SecureRootAccessColumnsNeverMappedOfficeTests.cs
- tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.CoreRecordPair.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Office/RecordCreationAssignedInternalTests.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Office/RecordCreationNumberReadBackTests.cs
- tests/unit/domain/Ai/BulkRagIndexingJobHandlerReplaceStaleChunksTests.cs
- tests/unit/domain/Ai/PostUploadIndexingEnqueuerReplaceStaleChunksTests.cs
- tests/unit/domain/Communication/SendTimeFieldMappingTests.cs

## Maintain - confirmed (no action), one line per file

| File | Why maintain |
|---|---|
| src/client/pcf/CommunicationConnections/__tests__/CommunicationConnectionsApp.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/pcf/RegardingResolver/__tests__/RegardingResolverApp.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/__tests__/CreateAnalysisWizardWidget.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/__tests__/architecture/noClientFieldMapping.test.ts | client FR-27 / engine-deleted guard (source-scan fitness function); never delete |
| src/client/shared/Spaarke.UI.Components/src/__tests__/architecture/noClientRegistryCreate.test.ts | client FR-27 / engine-deleted guard (source-scan fitness function); never delete |
| src/client/shared/Spaarke.UI.Components/src/__tests__/fieldMappingPush.opensFamily.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/__tests__/recordFamilyPage.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateEventWizard/__tests__/eventService.fieldMapping.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateMatterWizard/__tests__/CreateMatterWizard.associateToRecord.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateMatterWizard/__tests__/CreateMatterWizard.projectFiling.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateMatterWizard/__tests__/matterService.fieldMapping.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateProjectWizard/__tests__/CreateProjectWizard.secureHoldBack.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateProjectWizard/__tests__/projectService.fieldMapping.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateProjectWizard/__tests__/secureFromCreation.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateReportCardWizard/__tests__/reportCardService.payload.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateTodoWizard/__tests__/TodoWizardDialog.create.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateTodoWizard/__tests__/todoService.fieldMapping.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateTodoWizard/__tests__/todoService.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateTodoWizard/__tests__/todoWizardHostSupport.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateWorkAssignmentWizard/__tests__/workAssignmentService.cascade.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateWorkAssignmentWizard/__tests__/workAssignmentService.followOnAssignee.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/CreateWorkAssignmentWizard/__tests__/workAssignmentService.payload.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/EmailComposer/__tests__/createXrmEmailComposeHandlers.attachmentCreate.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/Playbook/__tests__/analysisService.warnings.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/PlaybookLibraryShell/__tests__/PlaybookLibraryShell.warnings.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/RecordFamilyModal/__tests__/RecordFamilyActionPanel.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/RecordFamilyModal/__tests__/RecordFamilyModal.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/SummarizeFilesWizard/__tests__/SummarizeAnalysisStep.documentCreate.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/TodoDetail/__tests__/TodoDetail.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/WizardFollowOns/__tests__/AddTodoFollowOnStep.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/components/WizardFollowOns/steps/__tests__/SendEmailFollowOnStep.composer.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/services/document-upload/__tests__/BffChildRecordDataverseClient.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/services/document-upload/__tests__/BffChildRecordDataverseClient.warningsAndCleanup.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/services/document-upload/__tests__/DocumentRecordService.payload.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/utils/__tests__/safeRegardingRecordUrl.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/utils/__tests__/webApiCreateError.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/utils/__tests__/xrmContext.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/utils/adapters/__tests__/bffChildWriteAdapter.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/utils/adapters/__tests__/projectMatterSubgridCommands.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/client/shared/Spaarke.UI.Components/src/utils/adapters/__tests__/secureChildRibbonScript.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/solutions/DocumentUploadWizard/src/components/SuccessScreen.warnings.test.tsx | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/solutions/DocumentUploadWizard/src/services/uploadOrchestrator.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/solutions/EventCommands/__tests__/ribbonAddMemo.test.mjs | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/solutions/EventDetailSidePane/src/__tests__/uiComponentsTestSeam.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| src/solutions/EventDetailSidePane/src/services/__tests__/sidePaneService.parentRecord.test.ts | client jest test of behaviour (engine removal, BFF create route wiring, push UI); no KEEP path defined for client tests, assertions behavioural |
| tests/Spaarke.ArchTests/ADR013_AiBoundaryTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/AccessModelSourceColumnsGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/AccessTableReaderScanTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/BootedBff.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/ChildRowOwnershipBuilderGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/ContactCreateOwnerPolicyGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/CoreUserWizardLinkingGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/CreateOwnerResolutionGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/DirectMessageOwnerStepGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/DirectMessageRecipientDiWiringTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/DocumentAccessPermissionWriterGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/DryRunNoWriteGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/ExternalDocumentNarrowingGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/ExternalInvoiceVisibilityGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/FeatureRolePrivilegeGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/FieldMappingSeederAccessColumnTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/FieldMappingSeederSyncModeClassTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/FieldSecuredSourceRuleGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/GenericUpdatePathsPreparePairGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/InboundIngestionCreatorsGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/InvoiceFirmHoldAppOnlyGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/InvoiceMoneyColumnsAppOnlyWriteGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/MappingSourceCallerMaskGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/OfficeDocumentSaveGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/OwnedChildWriteCallerWriteAuthorizationNameGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/PrivateMessageWriteGuardCensusTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/ProcedureRolePrivilegeGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/RecordOwnerAssignmentCensusTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/RecordRepairReachabilityTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/RecordTableCopiedDefaultGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/RecordTableRulesRegistryGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/RefileWriterUnfileRuleGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/RegardingPairTypeImpliesIdGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Ledger.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/RouteAuthorizedLookupsCallSiteTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/RuleSetRolePrivilegeGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/SearchIndexDropGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/SecureChildNewCommandAgreementTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/SignalWriterRoleGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/WriterOnlyTablesDeleteGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/Spaarke.ArchTests/WriterOnlyTablesUpdateGuardTests.cs | FITNESS FUNCTION - ArchTests KEEP path (A1); structural invariant over source |
| tests/integration/Shared/Dataverse/MappingSourceGateRows.cs | integration support / helper for the KEEP suites |
| tests/integration/Sprk.Bff.Api.IntegrationTests/WorkAssignments/WorkAssignmentCreateLiveTests.cs | integration support / helper for the KEEP suites |
| tests/integration/auth/Admin/RecordRepairPassTriggerAuthTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/FieldMapping/CallerChecksConcurrencyTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/FieldMapping/MappingSourceCallerMaskTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/FieldMapping/MappingSourceReadProbeTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/Office/OfficeQuickCreateSourceFieldSecurityTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/UnifiedAccessControl/AssignedAccessMaterializerTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/UnifiedAccessControl/AssignedAccessStoreODataTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/UnifiedAccessControl/AssignedAccessSyncEndpointTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/UnifiedAccessControl/AssignedAccessTestDoubles.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/UnifiedAccessControl/DelegationRuleSharedPredicateTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/auth/UnifiedAccessControl/NoAccessEnforceEndpointTests.cs | integration/auth KEEP: authorization / access behaviour |
| tests/integration/contract/Api/Ai/AnalysisEndpointsAuthorizationContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Ai/RagSendToIndexIndexNameContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Communication/DirectUnfileRouteContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Events/EventEndpointsAuthorizationContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/ExternalAccess/ExternalEventResolverFieldsContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/FieldMappings/FieldMappingPushAuthorizationContractTests.FieldSecuredSource.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/FieldMappings/FieldMappingPushAuthorizationContractTests.TypedWriterTargets.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/FieldMappings/FieldMappingPushAuthorizationContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/FieldMappings/FieldMappingPushDocumentSourceTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/FieldMappings/FieldMappingPushFamilyContractTests.EmailDocumentLinks.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/FieldMappings/FieldMappingPushFamilyContractTests.FieldSecuredSource.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/FieldMappings/FieldMappingPushFamilyContractTests.RestrictedSource.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/FieldMappings/FieldMappingPushFamilyContractTests.TypedWriterTargets.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/FieldMappings/FieldMappingPushFamilyContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeCallerDataverseDouble.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeQuickCreateAdapterContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeQuickCreateContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeQuickCreateFieldsContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeQuickCreateMembershipPublishTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeQuickCreateProjectContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeQuickCreateRefusalMapTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeTodoCreateThroughServiceContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeTodoRecordCreationHost.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeTodoRegardingContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/OfficeTodoSourceAuthorizationContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Office/RecordCreationWriteCapture.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/contract/Api/Records/ChildRecordCreateRefusalContractTests.cs | contract KEEP: route, status, ProblemDetails, authorization shape |
| tests/integration/data-mutation/ChildAccessPermission/AccessColumnPushTargetTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ChildAccessPermission/AccessTableAppOnlyWriterTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ChildAccessPermission/CommunicationBffOwnedColumnRefusalTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ChildAccessPermission/DocumentAccessPermissionPushTargetTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ChildAccessPermission/DocumentBffOwnedColumnAppOnlyWriterTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ChildAccessPermission/DocumentLinkAppOnlyWriterTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ChildAccessPermission/OwnerCreatorColumnAppOnlyWriterTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/Communication/ReplyRegardingCopyTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/Communication/SendTimeFieldMappingTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/CoreAncestorStamping/RefilePathRestampTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/CoreAncestorStamping/StampWorld.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/CreatorPerson/RecordCreatorPersonStampTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/DocumentContainer/RelocatedFileIndexingTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/Ebilling/InvoiceFirmHoldAndAmountRepairTargetTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/AssignedAccessCreateGrantJobTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/AssignedAccessWriterTriggerTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/ExternalEventResolverFieldsWriteTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/ProvisionProjectSecureFromCreationTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/SecureRootCreateRouteTests.OfficeFiling.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/SecureRootCreateRouteTests.OfficeSecureOwner.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/SecureRootCreateRouteTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/SecureRootInheritanceWriterTests.ChildRecordRoute.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/SecureRootInheritanceWriterTests.SecureFromCreation.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/SecureRootInheritanceWriterTests.WorkAssignmentAssignedToDefault.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/SecureRootInheritanceWriterTests.WorkAssignmentPrimaryOwner.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/ExternalAccess/SecureRootInheritanceWriterTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/RecordOwnership/ChatCreatedChildStampTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/ChatPreSuspendServiceRefusalTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/ChatServerWrittenTableBlockTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/CrossSurfaceOwnerTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/CustomerContactOwnerTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/DocumentPutSearchIndexTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/EmailDraftRecordCreationTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/ExistingRowOwnershipParityTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.AllFamilyTables.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.FixRound2.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.FixedAfterCreate.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.OrphanAndD96.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.PairAgreement.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.RegardingRecordUrl.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.ResolverFields.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.UpdateOnly.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.WorkAssignmentCycle.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/InvoiceFamilyGenericUpdatePathTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/OfficeRecordOwnershipTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RecordRepairAssignCascadeTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RecordRepairColumnMetadataTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RecordRepairCrossUnitTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RecordRepairModeTests.EmailDocumentLinks.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RecordRepairModeTests.RestrictedSource.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RecordRepairPassJobOnDemandTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RecordRepairPassJobTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RecordRepairPassReportTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RefileWriterBindShapeTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RouteCreatePreCreateStampTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RouteDecisionCreateParityTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/RouteRecordCreation.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SearchIndexDefaultTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SearchIndexGenericUpdatePathTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.BusinessOwnedAppendTo.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.ChatPlatformTables.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.ChildRecordRoutes.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.CommunicationFilingSignal.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.DecisionCommit.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.DecisionRouteInvoiceFamily.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.DirectUnfileStillLinked.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.InvoiceFamilyFixedAfterCreate.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.InvoiceFamilyGuard.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.InvoiceFamilyPairAgreement.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.InvoiceFamilyResolverFields.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.OwnerIsRecordFirst.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.RegardingPair.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.RegardingPairUpdate.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.RegardingRecordUrl.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.SearchIndexCreateRoute.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.SearchIndexUpdatePaths.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.WorkAssignmentCreate.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.WriterOnlyTableUpdate.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipEndpointTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipWriterTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/ServerBindSpellingTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/TypedRouteCreateInvariantsTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/UpdateFailureLogPrivacyTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/RecordOwnership/WriterBuilderOwnershipParityTests.cs | data-mutation KEEP: ownership stamping / write-path invariant |
| tests/integration/data-mutation/Signals/CorePairFieldSecurityAgreementTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/Signals/CoreRecordPairUpdateWriterTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/Signals/DecisionCommitServiceTests.cs | data-mutation KEEP: write semantics |
| tests/integration/data-mutation/Signals/WriterOnlyTablesUpdateRefusalTests.cs | data-mutation KEEP: write semantics |
| tests/integration/regression/Issue2919_DirectOwnerStepRowVersionTests.cs | regression KEEP: past production bug |
| tests/integration/seam/Ai/PublicContracts/ActionSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/Auth/ConfidentialClientMigrationSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/ChildRecords/ChildRecordCreateTablesAgreementTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/ChildRecords/ChildRecordMatterProjectCreateSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/ChildRecords/ChildRecordSecureProjectCreateSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/ChildRecords/MatterSecureFlagChatRefusalTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/ChildRecords/MatterSecureFlagServiceRefusalTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/ChildRecords/SecureRootServerColumnRefusalTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/Office/VersionSaveAiRefreshSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/README.md | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceInvoiceChildRuleSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceInvoiceFamilyRuleSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.AnalysisSource.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.AppOnlyRefusedTargets.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.EmailDocumentLinks.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.InvoiceAccessTargets.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.MappingSourceRule.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.PostMappingDefaults.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.RegardingRecordUrl.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.RegardingTypeOnly.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.RestrictedSource.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.SecureRootAccessColumns.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.Task039.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.Task064.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.Task064c.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.TypedRoutes.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceOutcomeSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServicePipelineSeamTests.PreCreateStamp.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServicePipelineSeamTests.PrincipalFailure.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServicePipelineSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServicePreWriteRuleSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/integration/seam/RecordCreation/RecordCreationServiceSecureRootSeamTests.cs | seam KEEP: vertical-slice create pipeline |
| tests/scripts/Set-FeatureRolePrivileges.Harness.ps1 | Pester guard for provisioning/ribbon scripts; no KEEP path covers PowerShell, behavioural (not a B-ban) |
| tests/scripts/Set-FeatureRolePrivileges.Tests.ps1 | Pester guard for provisioning/ribbon scripts; no KEEP path covers PowerShell, behavioural (not a B-ban) |
| tests/scripts/Test-NativeCreateSurfaces.Tests.ps1 | Pester guard for provisioning/ribbon scripts; no KEEP path covers PowerShell, behavioural (not a B-ban) |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventDateOnlyTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventEndpointsMembershipPublishingTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventReadPathTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventRegardingPayloadTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventStatusWritePathTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Api/FieldMappings/FieldMappingRuleProjectionTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Api/Office/OfficeMembershipPublishingTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/FileIndexingServiceTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/DataverseCreateRecordHandlerTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/DataverseDeleteRecordHandlerTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/DataverseUpdateRecordHandlerTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/EmailDraftToolHandlerPerItemToolsTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/EmailDraftToolHandlerTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/PostUploadIndexingEnqueuerTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/SearchIndexNameResolverTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Communication/AssociationMappingTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Communication/ThreadResolverTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/ExternalAccess/AssignedAccessReconciliationJobTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/Services/Jobs/Handlers/RagIndexingJobHandlerTests.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/DirectMessageOwnerTeamDouble.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/EntitySetNameFixtures.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/OwnershipDirectory.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/RecordOwnershipResolverDouble.cs | grandfathered path (existed on master before 2026-10-12) - behavioural, only modified |
| tests/unit/domain/Access/SecureChildReconcilerDirectUnfileCascadeTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Ai/RagIndexingJobHandlerIndexRoutingTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Communication/DirectMessageOwnerStepTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Communication/DirectMessageRecipientStampTests.ColumnMissing.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Communication/DirectMessageRecipientStampTests.OwnerStep.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Communication/DirectMessageRecipientStampTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Communication/PrivateMessageWriteGuardTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/AssignCascadeProjectionTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/ColumnMetadataProjectionTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/DanglingRegardingPairReportJobTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/DirectMessageOwnerTeamTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/DirectUnfileGenericPathTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/CreateTimeFieldMappingFillOnlyTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/CreateTimeFieldMappingTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/EmailDocumentMappingTargetsTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/FieldMappingPushSourceGateTests.RestrictedSource.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/FieldMappingPushSourceGateTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/FieldMappingRuleFieldTypeMappingTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/FieldMappingRuleSyncModeMappingTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/FieldMappingSelectColumnsTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/MappingSourceResolverTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/PermissivePushSourceGate.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/PushCopyParityTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/PushRuleSelectionTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/FieldMapping/SyncModeMigrationClassDataTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/InvoiceFamilyPairTablesTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/InvoiceFamilyRegardingPairAgreementTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RecordCreation/RecordCreationMappedValueTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RecordCreation/RecordCreationProblemMapTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RecordCreation/RecordTableRulesInvoiceFamilyDeriveTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RecordCreation/RecordTableRulesInvoiceFamilyRuleTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RecordCreation/RecordTableRulesPreWriteRatchetTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RecordCreation/RecordTableRulesTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RecordFamilyReaderTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RecordOwnershipResolverDirectParentTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RecordOwnershipResolverDirectUnfileTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RegardingPairMovedDisplayReaderTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RegardingPairResolverParityTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RegardingPairUpdatePlannerTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Dataverse/RegardingRecordUrlDecisionTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Membership/InvoiceDisplayCopyRegistryGuardTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Membership/InvoicePeopleTargetingAfterDisplayCopyTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Membership/TargetingOnlyColumnsGuardTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/RecordCreation/MappingWriteGatesTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Signals/CorePairAppOnlyFakes.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Signals/CorePairAppOnlyReadTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Signals/DecisionActionCatalogTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Signals/DoLanePrivacyTests.cs | unit/domain KEEP: pure domain / mapping logic |
| tests/unit/domain/Signals/SignalSuppressionTests.cs | unit/domain KEEP: pure domain / mapping logic |

FR-27 guards (RecordOwnerAssignmentCensusTests Task 061 facts, noClientRegistryCreate.test.ts, noClientFieldMapping.test.ts), push parity, repair-pass (RecordRepair*), ownership and tenant/access tests are all in the MAINTAIN list above and are protected.

## Count delta

- Test files in scope: 335 (plus 11 removed in-project)
- MAINTAIN: 325
- SCAFFOLDING: 0
- AMBIGUOUS: 5
- PATH-MOVE: 5
- Net post-diet file count: 335 (unchanged; no deletions)

## Commits counted in scope (329)

01567904ed 01a254e72a 02c410e8bb 03229fce7e 0368ef1e3d 040cd11e41 048058b8fe 07e92bbebc 08935ea808 08ba672339 08ca7f4ad9 08f1c682fa 091f46981b 09ec9d7d35 0a46acad7f 0aaa37af40 0abfd7abc4 0b80aac6e0 0bd424c42e 0c3f397d9b 0d75de255d 0e005619b0 0ecd0bb982 113ff1d841 123b632315 123f19783f 125ac691ee 1392035123 139c7ea90b 13ef3356de 1418f4ce05 1519eb77d3 152ba139c9 155da7b5e8 15e2990564 167a483d86 175d5eaf04 17abdb2d0d 1a93e23351 1b446196d6 1b4bde163f 1b4f297d9f 1bec899552 1c3e3d7d7c 1c75169f1b 1c7692e899 1ffefa6629 2156330275 22f816ad18 253efa6cab 259637ee54 27944b0727 2800860348 2869ce166b 28dc2416cc 290051c7fb 29d06d80f3 2a1507a980 2a7cf1d6bd 2aa3b69650 2c46237fd4 2c60a1b09e 2cf77f5004 2dd280099f 2e9e9093f9 2f00bd90ed 2f507ebf48 304b70c587 30ef8be63c 30f09a316a 36ec35d62e 37215df6ee 3740e1a105 375ac83eca 379805d97f 39d8474f62 3a97cce150 3b0fe6c07e 3c4577c050 3d1ff16cc3 3d4ff315ac 3d8d36ca90 3e5c5d56c1 3ee68d10a6 3f4ad4b8be 407dbdddd7 42b02a7756 432d2bfcce 43365bcb47 452fe01f4e 4530b1d8bc 47dd89ba00 495639ce81 4ade009ee7 4b44fbc8bc 4ba383a399 4c210fd3e4 4d24082a95 4d7336a9c3 4e0c8d256d 4efea58bea 4f31121481 509e67c005 50c8c68c52 517d0a7bc1 51d1b1a076 524e2d31dd 5288c7d9c5 546e557e93 54951aab85 54f0220def 5520e1b7d1 563a478f64 5707daf258 584f06cb14 5866a98140 58e846040b 5935b5d371 595cc071d5 595d273f5a 59d9c1d18e 5a2d256455 5ab498dbc1 5c7c2791d4 5d07382481 5d079d1508 5eb0ae7f00 5f289763aa 5f4d6863fe 5f595baeba 60962dd568 60af5adaf4 611484f57c 6116774b66 6168e1dfd2 61f4a113b9 63af06492d 63ee9caf44 64e61f88a8 69b3a33047 69ba3435a6 6af07d11ac 6c7dcb7a9e 6eb53d821a 6f6a62ab99 70841ff11f 71566f90f2 72464ed6a5 72a626a35b 73754b0e55 737d2c9bbd 73ef4e0845 745186b5d4 746cc724a5 74b384578c 74e74104db 74efbf10ee 7544f27dd5 75acc8bda7 7698c5c2a8 771b9f9b24 77eefca8d8 79302346c3 79b1aab39c 7a09762cdc 7a6e870505 7a8ec11fca 7b31722b5e 7b6e785d21 7c39f35b41 7e5aca52ed 7e5ed289ef 7f0739b48e 8262535b25 8325a8f5ab 833ac9ea76 847e6215d9 84d2add15b 866d647e6f 874ce0adcf 885167b644 89027b1a76 8938c11d65 8b45f8dfd0 8dadd5fb0f 8f896d5872 91a310988e 9296df6965 92d09dd1c3 934c1a2a89 94c2ce27ff 9594f3e7a1 95ac47b423 961c6846af 98813dcaa2 9b1d878e01 9b60222577 9c2b33b7bc 9c3df450c2 9cf5c0fa39 9d45875bed 9e20911e4d a30ccb2046 a3eb0226d7 a3f7415998 a50ada7330 a52566957b a555b5e2e2 a5a7f4ea2d a5b11bcb72 a620880de1 a648360da9 a8360fff0d a88ed67431 a8c2ee086d a9ff2af184 aa8e7a668f aacb9b67e5 aaefc40f49 abfba9f828 ac8103c793 ad88f1f9b7 ae97419a1c af06e2469b af2f08eb98 af3cc0e957 b188946b6c b1c4d8fe19 b1f211d190 b1f287c4c3 b29bb1f5f5 b601e3027c b629550198 b63fd7706a b661e42f46 b695480cf9 b8b7179949 b8d48727ef b914980437 b94df0eaba bab5a81622 bcaea4250b bcd40aecba c05aa73886 c06b2ad0dd c0947e7e08 c09c73c1f7 c0fbc125ee c12c2e9244 c1aae35792 c2689cd9b8 c306ddce43 c5dc57bb67 c615cea5e0 c6859433dc c780cafaaf c7ee5bcd0a c91b1f7304 cafd7986bc cbd41da487 cc1f968928 cc72483dc0 cc7bf1b8ea ccd4fff6b9 cf8ba2c2d9 cfb7e0cfab d05a87f74b d129de94fb d1b5775bcb d2466ae60e d384bdb9b4 d3b460290b d4224ede43 d53d3005b3 d6dce26626 d6de065bb3 d70cf205bd d7ab6de7dc d7ea086144 d88d8a35f2 d8a493e8bc da917c4061 dba8ea567a ddfbf1c816 de96647095 dfa0cd1742 e106b19d7c e142ea47f7 e2c9ce024e e3791a1b69 e4fe6dfa45 e6a83845b3 e6c0c94fa3 e6e272085e e8b001e57c e8da405eb0 e8f51b0d49 e99922491b e9a4d4f641 ea8b020638 ed1cf9b5d1 edb1a784ba efb21e604a efe25a80c9 f07ae17916 f0e2ec4b7e f234982f68 f2524adf1d f2537d6958 f3cdd234f2 f49b41f92a f49e475290 f7b8e84510 f7dc247883 f81a282a2e f821e040dd f8fe9c5e65 f9960195c8 f9f7e57bce fa27261a47 fa92efe766 faf7a373f4 fb10f30031 fc71cd65ad fca6adcf22 fd0cc67726 ff89f7001b ff8b2edbde ff8d6fc4e1

## Industry citation

Build-vs-maintain criteria per ADR-038 section 7 and Amendments A1-A3.
## Reviewer decisions (main session, 2026-12-08)

- **DELETE**: none proposed, none made.
- **PATH-MOVE**:
  - `PushSourceValueShapeTests.cs` (this project's file): moving to `tests/unit/domain/Dataverse/FieldMapping/` on `fix/fm-090-defer-fixes`, if it compiles there without copying helpers; otherwise it stays, with the reason in that PR.
  - The other four (`InvoiceFamilyCoreRecordGuard*Tests.cs` from ebilling-r1 and unified-access-control-r2; `EventOwnershipContextTests.cs` from events): **not moved**. This project only touched them, and their owners decide.
- **AMBIGUOUS**: all five are **kept**.
  - `RecordRepairModeTests.cs` and `RegardingPairTableAccessorTests.cs` guard security or closed-list invariants (no caller identity in Repair; the closed regarding-pair table list). ADR-038 never deletes such a test without an owner decision, and the reflection lines are the cheapest way to pin them today.
  - `OfficeCallerDataverseDoubleTests.TheWorldsId_IsTheSuitesFixtureId` is kept: it stops two suites drifting onto different fixture ids.
  - `BusinessOwnedAppendToLiveTests.cs` stays a live-only suite where it is.
  - `SignalReadRouteTests.cs` is ontology's to place.
- **Security-invariant tests deleted**: none (task 090 negative criterion).
