# Test diet report — spaarkeai-mcp-bff-api-r2

**Run date**: 2026-12-30 12:38
**Branch**: work/spaarkeai-mcp-bff-api-r2 (HEAD 63f654c7b9)
**Scope**: .NET test files the project added or changed, found by (a) the origin/master non-merge commit grep for `mcp-r2|spaarkeai-mcp-bff-api-r2|(mcp)` since 2026-11-25 and (b) the diffs of PRs #3259, #3537, #3560, #3595, #3616, #3717, #3946, #3976, #4026, #4070, #4793, #4917, #4959, #4971. The branch log was not used (it is mixed with master merges).

**How the classification was done**: methods were counted by test attribute (a Theory is one). All in-scope files were screened mechanically (no assertion / weak or Verify-only assertions, B1, B3, B4, B8, naming, wall clock); bodies were read for the flagged cases and samples. Not every one of the bodies was read line by line, so MAINTAIN means "KEEP path or grandfathered, and nothing found by the screen or the reading". Nothing was built or run.

## Summary

| Class | Test methods | Action |
|---|---|---|
| MAINTAIN | 1582 | confirmed |
| FITNESS FUNCTION (tests/Spaarke.ArchTests) | 300 | keep |
| SCAFFOLDING (delete candidate) | 1 | review below |
| DETACHED (no production call) | 2 | rewrite or delete |
| AMBIGUOUS (reviewer judgment) | 12 | listed below |
| ORPHAN | 0 | — |
| PATH-VIOLATION | 36 (4 files) | `git mv` below |
| **Total in scope** | **1933** (141 files with tests, plus 28 helper/fixture files with none) | — |

No test in scope is listed in `tests/.reliability-registry.json`.

## Delete commands (DO NOT auto-execute — reviewer judgment required)

No whole-file deletions. All three are **swept** methods: they sit in files the project touched but were written by earlier work.

| File:Method | Class | Reason | Written by |
|---|---|---|---|
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/DataverseCreateRecordHandlerTests.cs:HandlerType_IsRegisteredInDi | SCAFFOLDING (B3) | Only asserts that the DI scan put the type in the service collection. LegacyAgentRouteRetirementTests already resolves the handler from the real host. | ai-redesign-r1 |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventEndpointsMembershipPublishingTests.cs:EventCreateEndpoint_FalseOwnerCommentIsGone | DETACHED | Reads EventEndpoints.cs as text and asserts two old strings are absent. Calls no production code; guards a comment. | uac-r2 |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventDateOnlyTests.cs:DataModelDoc_RecordsDateOnlyBehaviour_ForAllSix | DETACHED | Reads docs/data-model/sprk_event-related-tables.md and asserts its wording. Calls no production code. Date behaviour is covered by the other tests in the file. | events task 098 |

```bash
# Method-level removals (Edit tool; no git rm)
#   DataverseCreateRecordHandlerTests.cs        - DELETE HandlerType_IsRegisteredInDi
#   EventEndpointsMembershipPublishingTests.cs  - DELETE EventCreateEndpoint_FalseOwnerCommentIsGone
#   EventDateOnlyTests.cs                       - DELETE DataModelDoc_RecordsDateOnlyBehaviour_ForAllSix
```

## Path-move commands

Files added after 2026-10-12 outside a KEEP path. All behaviour is worth keeping.

```bash
git mv tests/unit/Sprk.Bff.Api.Tests/Services/Ai/PromptContextHelperUserFocusTests.cs tests/unit/domain/Ai/PromptContextHelperUserFocusTests.cs
git mv tests/unit/Sprk.Bff.Api.Tests/Services/Ai/UserFocusPromptTests.cs tests/integration/regression/Issue3268_UserFocusPromptTests.cs
git mv tests/unit/Sprk.Bff.Api.Tests/Services/Finance/FinanceSummaryLogTests.cs tests/integration/auth/Finance/FinanceSummaryLogTests.cs
# Needs refactoring, not a plain move: it derives from SemanticSearchTestFixture in the Spe.Integration.Tests assembly,
# which KEEP-path tests cannot reference (tests/CLAUDE.md). Rebase it on a Sprk.Bff.Api.Tests host first.
git mv tests/integration/Spe.Integration.Tests/SemanticSearch/Issue3488_SearchCallerCancellationTests.cs tests/integration/regression/Issue3488_SearchCallerCancellationTests.cs
```

| File | Methods | Note |
|---|---|---|
| PromptContextHelperUserFocusTests.cs | 9 | pure static, no mocks; added 2026-11-26 (#3268) |
| UserFocusPromptTests.cs | 24 | prompt captured at the model-client boundary; added 2026-11-26 (#3268) |
| FinanceSummaryLogTests.cs | 1 | no amounts in logs (NFR-05); added 2026-11-26 |
| Issue3488_SearchCallerCancellationTests.cs | 2 | added 2026-12-01. Leaving it in place as a documented exception is also reasonable |

`HandoffUrlBuilderTests.cs` is not flagged: task 001 renamed it from `Api/Agent/`, so it predates 2026-10-12 (grandfathered).

## Ambiguous — reviewer judgment

| File:Method | Ambiguity reason | Suggestion |
|---|---|---|
| ChatContextAuthorizationContractTests.cs:Dispatch_TheFilterIsKeyedOnTheDeclaredBodyType_AndANullBodyNeverReachesTheHandler (swept, uac-r2) | B8: reflects two private handlers; but asserts a real security behaviour and says why the black-box test cannot | keep |
| LegacyAgentRouteRetirementTests.cs:DataverseCreateRecordHandler_ResolvesTheRelocatedHandoffUrlBuilder_FromDi | B3 shape, but guards the relocation task 001 made and asserts the URL the real host builds | keep |
| McpToolResultsGeneralTests.cs:ANullError_IsAProgrammingError | B4-like (argument-null only, though not a constructor) | delete (in contract/, so protected unless replaced; low value) |
| EventStatusWritePathTests.cs:TheSidePaneAnalyser_FlagsThePreFixMap | exercises only the test file's analyser; it is the must-fire control for the sibling test | keep as control |
| GetMatterFinanceToolAuthTests.cs:TheMatcher_CatchesAnInvoiceWorkflowType, TheMatcher_CatchesAnyOtherFinanceServiceReference, TheMatcher_DoesNotCatchTheAllowedTypes_OrAComment (3) | exercise a test-file source matcher, not production; controls for the EB-D-194 scan | keep as controls |
| DataverseToolNameFreezeTests.cs:ReadToolIds_MatchGaDataverseMcpNames, WriteToolIds_MatchGaDataverseMcpNames, Namespace_IsDataverse (3, swept) | constant equals string (B6/B16 shape), but it is the ADR-039 frozen-name contract | keep |
| DataverseCreateRecordHandlerTests.cs:Handler_IsDiscoverableByHandlerClassName (swept) | one-line mirror (B6); the value is the runtime routing key | keep or fold into another test |
| BriefingWidgetResourceTests.cs:TheToolDescriptor_PointsAtThisResource | constant equality (B6); a mismatch would break the widget | keep |

## Not class findings, worth fixing

Wall-clock bounds (tests/CLAUDE.md bans Stopwatch in tests); none is in the reliability registry, and the fix is to remove the dependence, not to register them: PlaybookRunResultsToolTests.cs:289 (< 500 ms, the tightest), PlaybookRunPersistenceTests.cs:439 (< 20 s), Issue3232_BriefingAppliesSavedPreferencesTests.cs:392. Real delays used for ordering: DetachedBindingRunTests.cs:151, AssignedAccessCreateGrantJobTests.cs:165.

## Stale registry entries (not caused by this project)

Both name a test that no longer exists under tests/; delete them per the registry's `_exitRule`:

- `Sprk.Bff.Api.Tests.Integration.JobStatusSseIntegrationTests.PublishStatusUpdate_LatencyUnder1Second_MeetsSpecRequirement` (the class exists, the method does not)
- `Sprk.Bff.Api.Tests.Services.Ai.ScopeResolverServiceTests.SearchScopesAsync_PerformanceUnder1Second_ForTypicalQuery` (no such class)

## Gone from HEAD (no action)

- tests/unit/Sprk.Bff.Api.Tests/Api/Agent/AgentConfigurationServiceTests.cs (legacy agent removal, task 001)
- tests/unit/Sprk.Bff.Api.Tests/Api/Agent/AgentConversationServiceTests.cs (same)

## Left out of scope (other projects)

Matched by the commit grep but not added or changed by the listed PRs, and owned by specialist-legal-agents-contracts-r2, ai-platform consolidation, spaarkeai-mcp-bff-api-r3 (records tools), uac-r2, ebilling, Signals/Decisions. Judgment call: ShowDecisionsToolTests.cs (created by mcp-r1, has two `(mcp)` commits in the window) is left out as Decisions; check it if those commits were this project's.

- tests/Spaarke.ArchTests/ContractReviewJobNeverSendsGuardTests.cs
- tests/Spaarke.ArchTests/DurableWorkflowRoutingGuardControls.cs
- tests/Spaarke.ArchTests/DurableWorkflowRoutingGuardTests.cs
- tests/Spaarke.ArchTests/ExternalDocumentNarrowingGuardTests.cs
- tests/Spaarke.ArchTests/McpAndAssistantFacadesOnlyRatchetTests.cs
- tests/Spaarke.ArchTests/OnBehalfOfProducerGuardTests.cs
- tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.RecordsUpdate.cs
- tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.RecordsView.cs
- tests/Spaarke.ArchTests/RunnerCoreConsumerCensusTests.cs
- tests/Spaarke.ArchTests/RunnerCoreDependencyDirectionTests.cs
- tests/Spaarke.ArchTests/RunnerCoreGuardFixtures.cs
- tests/Spaarke.ArchTests/SpeWriteSinkContainerProvenanceGuardTests.cs
- tests/integration/auth/Ai/PlaybookRunOnBehalfOfScopeTests.cs
- tests/integration/auth/Ai/PlaybookRunReadAccessTests.cs
- tests/integration/auth/Ai/RunOnBehalfOfResolverCompositionTests.cs
- tests/integration/auth/Ai/RunOnBehalfOfResolverTests.cs
- tests/integration/auth/Mcp/ProfileNarrowing/McpProfileNarrowingProbeTools.cs
- tests/integration/auth/Mcp/ProfileNarrowing/McpProfileNarrowingTests.cs
- tests/integration/auth/Mcp/Records/ShowRecordToolsMustNotLeakTests.cs
- tests/integration/auth/Signals/DecisionCapabilityCallerTests.cs
- tests/integration/contract/Api/Mcp/DecisionToolsTestHost.cs
- tests/integration/contract/Api/Mcp/PlanAndLookupToolTests.cs
- tests/integration/contract/Api/Mcp/Playbooks/RunPlaybookToolArgumentsTests.cs
- tests/integration/contract/Api/Mcp/Records/CreateRecordToolsContractTests.cs
- tests/integration/contract/Api/Mcp/Records/RecordToolsHost.cs
- tests/integration/contract/Api/Mcp/Records/RecordUpdateHost.cs
- tests/integration/contract/Api/Mcp/Records/ShowRecordToolsContractTests.cs
- tests/integration/contract/Api/Mcp/Records/UpdateRecordToolContractTests.cs
- tests/integration/contract/Api/Mcp/ShowDecisionsToolTests.cs
- tests/integration/data-mutation/DocumentContainer/StagedDocumentPersistServiceTests.cs
- tests/integration/data-mutation/DurableRuns/DurableRunRowStoreTests.cs
- tests/integration/data-mutation/Mcp/Records/CommitRecordCreateToolTests.cs
- tests/integration/data-mutation/PlaybookRuns/PlaybookRunEveryKindTests.cs
- tests/integration/data-mutation/PlaybookRuns/PlaybookRunOnBehalfOfTests.cs
- tests/integration/regression/Ebilling/Issue3832_FinanceSummaryCountedSpendTests.cs
- tests/integration/regression/Signals/DecideLanePagingTests.cs
- tests/integration/seam/Ai/RunArgumentsStartValidationSeamTests.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Chat/Gate/RiskTierResolverFloorTests.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/ContractEngine/ContractEngineDispatchServiceTests.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/ContractEngine/ContractEngineRegistrationTests.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/ContractEngine/ContractEngineRig.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/ContractEngine/ContractReviewCompletionTests.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/ContractEngine/ContractReviewJobTests.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/ContractEngine/ContractReviewRig.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/PlaybookRuns/EngineNodeRunStoreTests.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/PlaybookRuns/ReviewIdentityTests.cs
- tests/unit/Sprk.Bff.Api.Tests/Services/Ai/PlaybookRuns/ReviewRunStoreTests.cs
- tests/unit/domain/Ai/AgentProfiles/AgentProfileCompilerTests.cs
- tests/unit/domain/Ai/AgentProfiles/AgentProfileResolverTests.cs
- tests/unit/domain/Ai/AgentProfiles/AgentProfileTestRig.cs
- tests/unit/domain/Ai/DurableRuns/DurableRunCoreDomainTests.cs
- tests/unit/domain/Ai/DurableRuns/DurableRunHeartbeatTests.cs
- tests/unit/domain/Mcp/McpProfileNarrowingRuleTests.cs

## Maintain and fitness functions — confirmed (no action)

Grouped by file: every method is in the file's class except those named above (already subtracted). Files with no test methods (worlds, hosts, fixtures, ArchTests ledger partials) are not listed.

| File | Methods | Class | KEEP path |
|---|---|---|---|
| tests/Spaarke.ArchTests/ADR010_DITests.cs | 5 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/ADR013_AiBoundaryTests.cs | 4 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/DetachedHttpContextGuardTests.cs | 5 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/EventsCapabilityCoreCallerGuardTests.cs | 2 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/FeatureRolePrivilegeGuardTests.cs | 55 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/McpWidgetEmbedListGuardTests.cs | 5 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/PlaybookRunAnalysisIdGuardTests.cs | 4 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/RecordOwnerAssignmentCensusTests.cs | 73 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/RegardingPairTypeImpliesIdGuardTests.cs | 3 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.cs | 15 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.ProvenByTest.cs | 6 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.cs | 85 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/RouteAuthorizedLookupsCallSiteTests.cs | 7 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/SearchAuthorizationPhaseCallerGuardTests.cs | 3 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/SessionOwnershipGuardTests.cs | 6 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/TenantIsolation/I6_ObAppRegDerivationTests.cs | 7 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/TenantIsolation/SpeAppOnlyContainerGuardTests.cs | 8 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/Spaarke.ArchTests/WriterOnlyTablesDeleteGuardTests.cs | 7 | FITNESS FUNCTION | Spaarke.ArchTests |
| tests/integration/auth/Ai/DetachedBindingRunTests.cs | 23 | MAINTAIN | integration/auth |
| tests/integration/auth/Ai/DetachedPlaybookRunnerTests.cs | 38 | MAINTAIN | integration/auth |
| tests/integration/auth/Ai/MatterSummaryFinanceAuthorizationTests.cs | 3 | MAINTAIN | integration/auth |
| tests/integration/auth/Ai/PlaybookListSharedMethodTests.cs | 7 | MAINTAIN | integration/auth |
| tests/integration/auth/Ai/PlaybookRunAuthorizationSharedMethodTests.cs | 10 | MAINTAIN | integration/auth |
| tests/integration/auth/Ai/RecordTopicReaderTests.cs | 11 | MAINTAIN | integration/auth |
| tests/integration/auth/Ai/SearchAuthorizationSharedMethodTests.cs | 9 | MAINTAIN | integration/auth |
| tests/integration/auth/Events/EventCallerScopeTests.cs | 13 | MAINTAIN | integration/auth |
| tests/integration/auth/ExternalAccess/AuthorizationModuleCiamTests.cs | 33 | MAINTAIN | integration/auth |
| tests/integration/auth/ExternalAccess/AuthorizationModuleCopilotAudienceTests.cs | 6 | MAINTAIN | integration/auth |
| tests/integration/auth/ExternalAccess/AuthorizationModuleWorkforceHomeTests.cs | 27 | MAINTAIN | integration/auth |
| tests/integration/auth/ExternalAccess/ExternalWorkforceLinkEndpointsTests.cs | 20 | MAINTAIN | integration/auth |
| tests/integration/auth/Finance/MatterFinanceReadSharedMethodTests.cs | 6 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/Analysis/AnalysisToolsAuthTests.cs | 10 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/Documents/DocumentToolsNotFoundTests.cs | 18 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/Email/SendEmailToolAuthTests.cs | 30 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/Finance/GetMatterFinanceToolAuthTests.cs | 18 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/McpAuthTests.cs | 21 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/McpCallerPathTests.cs | 9 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/Playbooks/PlaybookRunResultsAuthTests.cs | 11 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/Playbooks/PlaybookRunToolsAuthTests.cs | 8 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/Search/SearchToolsMustNotLeakTests.cs | 8 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/Tasks/TaskReadToolsMustNotLeakTests.cs | 7 | MAINTAIN | integration/auth |
| tests/integration/auth/Mcp/Tasks/TaskWriteToolsAuthTests.cs | 5 | MAINTAIN | integration/auth |
| tests/integration/auth/UnifiedAccessControl/OperationAccessPolicyCompletenessTests.cs | 8 | MAINTAIN | integration/auth |
| tests/integration/auth/UnifiedAccessControl/OperationPolicyCharacterizationTests.cs | 11 | MAINTAIN | integration/auth |
| tests/integration/contract/Api/Ai/AnalysisCreateContractBaselineTests.cs | 9 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Ai/BusinessSliceDeterminismContractTests.cs | 6 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Ai/ChatAgentRouteProofTests.cs | 1 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Ai/ChatContextAuthorizationContractTests.cs | 43 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Ai/DispatchCodedHostRecordContractTests.cs | 5 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Ai/PlaybookListRoutesFrozenBytesTests.cs | 8 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Ai/PlaybookRouteAuthorizationContractTests.cs | 45 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Ai/RecordSearchRequestBoundsContractTests.cs | 3 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Ai/SearchRefusalGoldenBytesContractTests.cs | 4 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Ai/WorkProductEnvelopePersistenceContractTests.cs | 4 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Communication/CommunicationSendContractBaselineTests.cs | 10 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Documents/FileAccessLinkRoutesFrozenBytesTests.cs | 4 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Events/EventEndpointsAuthorizationContractTests.cs | 37 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Events/EventRoutesContractBaselineTests.cs | 38 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Analysis/AnalysisToolsContractTests.cs | 18 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Briefing/BriefingWidgetResourceTests.cs | 6 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Briefing/GetBriefingToolTests.cs | 27 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/DecisionsWidgetResourceTests.cs | 7 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Documents/DocumentToolsContractTests.cs | 21 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Email/EmailComposeWidgetResourceTests.cs | 7 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Finance/GetMatterFinanceToolContractTests.cs | 7 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/MatterSummary/GetMatterSummaryToolTests.cs | 18 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/McpHostContractTests.cs | 21 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/McpLongRunningTests.cs | 11 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/McpOriginCheckTests.cs | 28 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/McpTextTests.cs | 4 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/McpToolResultsGeneralTests.cs | 6 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Playbooks/ListPlaybooksToolTests.cs | 15 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Playbooks/PlaybookRunResultsToolTests.cs | 20 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Playbooks/PlaybookRunToolsContractTests.cs | 24 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Playbooks/PlaybookRunWidgetResourceTests.cs | 7 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Portfolio/GetPortfolioToolTests.cs | 11 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Search/SearchResultsWidgetResourceTests.cs | 7 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Search/SearchToolsContractTests.cs | 23 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Search/SearchToolsPagingTests.cs | 16 | MAINTAIN | integration/contract |
| tests/integration/contract/Api/Mcp/Tasks/TaskReadToolsContractTests.cs | 28 | MAINTAIN | integration/contract |
| tests/integration/contract/Eval/P2LoopInjectionEvalSuiteTests.cs | 20 | MAINTAIN | integration/contract |
| tests/integration/data-mutation/ExternalAccess/AssignedAccessCreateGrantJobTests.cs | 18 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/ExternalAccess/AssignedAccessGrantorTests.cs | 3 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/ExternalAccess/AssignedAccessWriterTriggerTests.cs | 21 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/ExternalAccess/SecureRootInheritanceWriterTests.cs | 65 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/Mcp/Email/SendEmailTimeLimitTests.cs | 5 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/Mcp/Email/SendEmailToolTests.cs | 21 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/Mcp/Tasks/TaskWriteToolsTests.cs | 20 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/PlaybookRuns/AnalysisNodeRunSaveTests.cs | 6 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/PlaybookRuns/PlaybookRunAnalysisSaveTests.cs | 14 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/PlaybookRuns/PlaybookRunPersistenceTests.cs | 18 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/RecordOwnership/ChatCreatedChildStampTests.cs | 26 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/RecordOwnership/ChatPreSuspendServiceRefusalTests.cs | 13 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/RecordOwnership/ChatServerWrittenTableBlockTests.cs | 17 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.SearchIndexCreateRoute.cs | 10 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.cs | 36 | MAINTAIN | integration/data-mutation |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipEndpointTests.cs | 4 | MAINTAIN | integration/data-mutation |
| tests/integration/regression/Ai/Issue3198_HandoffUrlBuilderNoDefaultEnvironmentTests.cs | 3 | MAINTAIN | integration/regression |
| tests/integration/regression/Ai/Issue3218_RecordSearchEmptyPageCountLeakTests.cs | 1 | MAINTAIN | integration/regression |
| tests/integration/regression/AiPlaybookPromptRecordMatchRouteRetirementTests.cs | 3 | MAINTAIN | integration/regression |
| tests/integration/regression/Graph/GraphOboTokenCacheTtlTests.cs | 2 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue2762_AuthFailureLogTests.cs | 2 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue3178_StaleRunningRunTests.cs | 10 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue3181_EventCreateRegardingNeedsReadTests.cs | 5 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue3212_SemanticSearchFailureDetailTests.cs | 2 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue3231_IdempotencyLockAtomicityTests.cs | 28 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue3231_TenantCacheRedisLiveTests.cs | 5 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue3231_TenantCacheSetIfAbsentTests.cs | 8 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue3232_BriefingAppliesSavedPreferencesTests.cs | 17 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue3496_SearchAccessCheckUnavailableTests.cs | 5 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue3615_PlaybookRunFailureCategoryTests.cs | 11 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue4063_BriefingTldrAttemptTimeoutTests.cs | 4 | MAINTAIN | integration/regression |
| tests/integration/regression/Issue4894_CompletedRunResultsInCardTests.cs | 1 | MAINTAIN | integration/regression |
| tests/integration/regression/LegacyAgentRouteRetirementTests.cs | 4 | MAINTAIN | integration/regression |
| tests/integration/regression/Mcp/Issue3556_ComposeSuggestedAttachmentSizeTests.cs | 3 | MAINTAIN | integration/regression |
| tests/integration/regression/Mcp/McpResultSizeTests.cs | 8 | MAINTAIN | integration/regression |
| tests/integration/regression/PreAuthTokenClaimLoggingRetirementTests.cs | 2 | MAINTAIN | integration/regression |
| tests/integration/regression/RecordSearch/RecordSearchCacheIsolationTests.cs | 5 | MAINTAIN | integration/regression |
| tests/integration/regression/RecordSearch/RecordSearchQueryConstructionTests.cs | 7 | MAINTAIN | integration/regression |
| tests/integration/seam/Auth/ConfidentialClientMigrationSeamTests.cs | 4 | MAINTAIN | integration/seam |
| tests/integration/seam/Auth/ConfidentialClientSharingSeamTests.cs | 4 | MAINTAIN | integration/seam |
| tests/integration/seam/ChildRecords/MatterSecureFlagChatRefusalTests.cs | 1 | MAINTAIN | integration/seam |
| tests/integration/tenant/Ai/SearchToolsTenantPinTests.cs | 4 | MAINTAIN | integration/tenant |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventDateOnlyTests.cs | 14 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventEndpointsMembershipPublishingTests.cs | 10 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventReadPathTests.cs | 15 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventRegardingPayloadTests.cs | 16 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Api/Events/EventStatusWritePathTests.cs | 11 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/DataverseCreateRecordHandlerTests.cs | 22 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/DataverseToolNameFreezeTests.cs | 8 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handoff/HandoffUrlBuilderTests.cs | 31 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Workflows/CodedWorkflowConventionTests.cs | 3 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Services/Communication/AttachmentDocumentAssociationRungTests.cs | 13 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceFooterTests.cs | 11 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/Sprk.Bff.Api.Tests/Services/Communication/TrackingTokenRungTests.cs | 11 | MAINTAIN | grandfathered (pre-2026-10-12) |
| tests/unit/domain/Ai/RecordTopicParseTests.cs | 9 | MAINTAIN | unit/domain |
| tests/unit/domain/Ai/Workflows/MatterSummaryWorkflowTests.cs | 23 | MAINTAIN | unit/domain |

## Count delta

- Methods in scope: 1933
- MAINTAIN + FITNESS: 1882
- Delete candidates (SCAFFOLDING + DETACHED): 3
- Ambiguous: 12
- Path violations: 36
- Expected after approved deletes: 1930

## Basis

ADR-038 section 7 (B1-B17) and amendments A1-A3; tests/CLAUDE.md.

## Applied (task 090, 2026-12-30)

- **Deleted (3 methods):** `HandlerType_IsRegisteredInDi`, `EventCreateEndpoint_FalseOwnerCommentIsGone`, `DataModelDoc_RecordsDateOnlyBehaviour_ForAllSix`. None was in a KEEP path. I read each one first.
- **Moved (3 files):** `PromptContextHelperUserFocusTests.cs` to `tests/unit/domain/Ai/`; `UserFocusPromptTests.cs` to `tests/integration/regression/Issue3268_UserFocusPromptTests.cs`; `FinanceSummaryLogTests.cs` to `tests/integration/auth/Finance/`.
- **Left in place:** `Issue3488_SearchCallerCancellationTests.cs`. It uses a fixture of the `Spe.Integration.Tests` assembly, which the KEEP paths cannot reference.
- **Ambiguous (12):** all kept, for the reasons in the table. `ANullError_IsAProgrammingError` has low value, but it is in the protected `contract/` path.
- **Wall-clock bounds:** kept. Each checks a time limit that is the behaviour under test (a linear scan, a bounded write, a read budget).
