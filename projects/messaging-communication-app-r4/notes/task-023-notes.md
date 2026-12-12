# Task 023 notes — remove ACS from the BFF (messaging-communication-app-r4)

> Implementer: Sonnet-tier subagent, 2026-12-11. Everything is **uncommitted** in the worktree `demo-w2-ai-content-c381ab` (branch `work/messaging-communication-app-r4`). The task-024 agent edits the same worktree (infrastructure, `src/server/services/**`, `tests/scripts/**`, `CustomerStampKeylessTemplateTests.cs`, its docs and `task-024-notes.md`); none of those files were touched here.

## 1. Result in one table

| Item | Before | After |
|---|---|---|
| Release publish folder (uncompressed, `dotnet publish -c Release`) | 149,237,534 bytes (142.324 MB) | see section 8 |
| `Azure.Communication.*` packages | `Azure.Communication.Identity` 1.3.1, `Azure.Communication.Chat` 1.4.0 | none (no `Azure.Messaging.EventGrid` package ever existed) |
| `POST /api/communications/acs/eventgrid` | anonymous, rate limited | not mapped (404); pinned by `AcsEventGridRouteRetirementTests` |
| Job types | `IncomingMessaging` handled by `IncomingMessagingJobHandler` | removed; a stray one dead-letters as WrongQueue |
| Production files deleted | | 32 |
| Test files deleted | | 11 (10 under `tests/unit/Sprk.Bff.Api.Tests`, 1 KEEP-path seam file) |

Grep (Step 4): see section 9. Build and test results: section 7.

## 2. Production files deleted, by assessment group

- **A (ACS transport):** `Services/Communication/Acs/**` (8 files: `AcsEventGridIngressService`, `AcsIdentityService`, `AcsRateLimitException`, `AcsServiceChatCredential`, `AcsServiceCollectionExtensions`, `AcsThreadService`, `IAcsIdentityService`, `IAcsThreadService`); `Models/{AcsChatToken,AcsIdentityMapping,AcsMembershipChange,AcsThreadCreateResult}.cs`; `Configuration/AcsOptions.cs`.
- **D (Event Grid ingress and inbound job):** `Api/AcsEventGridEndpoints.cs`, `Configuration/AcsEventGridIngressOptions.cs`, `Configuration/AcsChatEventTypes.cs`, `Services/Communication/Engine/AcsEventNormalizer.cs`, `Services/Jobs/Handlers/IncomingMessagingJobHandler.cs`, `Models/IncomingMessagingJobPayload.cs`, `Services/Communication/Channels/MessagingIngestor.cs`.
- **E (membership reconcile):** `Services/Communication/Membership/{MembershipReconciler,MembershipReconcileJob,MembershipReconcileJobPayload,MembershipReconcileSweepService,MembershipReconcileEnqueuer,MembershipReconcileAudit,MembershipReconcileOptions}.cs`.
- **F (per-boundary provisioning):** `Services/Registration/CommunicationProvisioning/**` (4 files) and `Configuration/AcsProvisioningOptions.cs`.

`MembershipReconciliationJob` and `MembershipReconciliationOptions` under `Services/Ai/Membership` are an unrelated AI-membership feature and were not touched.

## 3. Production files edited

- `Sprk.Bff.Api.csproj`: both `Azure.Communication.*` package references and their comments removed.
- `Infrastructure/DI/CommunicationModule.cs`: removed the ACS identity and thread planes, the `ICommunicationChannelIngestor -> MessagingIngestor` registration, the Event Grid options, ingress service, normalizer and `IncomingMessagingJobHandler` registrations. `AddChannelSenders` lost its `configuration` parameter. `AddMembershipReconciliation(services, configuration)` became `AddMembershipDerivation(services)` and keeps only derivation, `DirectThreadAccessService`, the `Lazy<IThreadMembershipDerivationService>` and their peers; the options bind, audit sink, reconciler, enqueuer, job and sweep registrations are gone. No registration was added.
- `Infrastructure/DI/RegistrationModule.cs`: the per-boundary ACS provisioning block and its `using`.
- `Infrastructure/DI/EndpointMappingExtensions.cs`: `MapAcsEventGridEndpoints()` call removed.
- `Services/Communication/CommunicationJobProcessor.cs`: `IncomingMessaging` routing removed; the comment says a stray job dead-letters as WrongQueue.
- `Services/Dataverse/ParentLineage.cs`: `AccessTables` entry `sprk_communicationchannelref` is now a literal (it used to come from `MembershipReconciler.ChannelRefEntity`); it is still refused as a write target (ADR-046 A1 history table). Assertion kept in `AccessTableAppOnlyWriterTests`.
- `Services/Communication/Threads/MessagingThreadKeyStrategy.cs`: parameterless. `ResolveAsync` answers `CreateWhenNoChannelKey ? CreateNew : Skip` (the task-022 owner decision, unchanged); no channel-ref lookup or write.
- `Services/Communication/IThreadResolver.cs` and `ThreadResolver.cs`: `ThreadResolutionRequest.AcsThreadId` and `SenderChatIdentity` removed, and the `senderChatIdentity` parameter chain.
- `Services/Communication/Access/DirectMessageRecipient.cs`: `ChatIdentityColumn`, `MapChatIdentityAsync`, `senderChatIdentity` and the dead "stamped sender is null" branch removed. The sender is the row's `sprk_sentby`; an unmapped sender keeps the existing Error log and returns `None`.
- `Services/Communication/Channels/ICommunicationChannelSender.cs`: `ChannelSendRequest.AcsThreadId` removed; docs de-ACS'd.
- `Services/Communication/CommunicationService.cs`: `AcsThreadId = null` removed from the resolver request; comments and one user-visible detail string (`... cannot act as a message participant.`) reworded.
- `Services/Communication/Models/SendCommunicationResponse.cs`: `AttachmentNotAttached.MessageNotRecorded` ("MESSAGE_NOT_RECORDED") removed (task-022 K2/K3).
- Comment and doc sweep (group G), no behaviour change: `CommunicationEndpoints.cs`, `Access/{DirectThreadAccessService,IDirectThreadAccessService,IThreadPrivateGrantProvider}.cs`, `Channels/{ICommunicationChannelIngestor,MessagingArchiver,MessagingChannelSender}.cs`, `CommunicationArrivedProducer.cs`, `CommunicationInternalOnlyFloor.cs`, `CommunicationParticipantIndexer.cs`, `CommunicationThreadReadService.cs`, `EmailDocumentBackfillResult.cs`, `EmailDocumentFilingMirror.cs`, `EmailUploadCaptureService.cs`, `IncomingCommunicationProcessor.cs`, `Membership/IThreadMembershipDerivationService.cs`, `MessageAttachmentMaterializer.cs`, `Models/{CommunicationParticipantSet,ParticipantReference,SendCommunicationRequest}.cs`, `Threads/IThreadKeyStrategy.cs`.

### Decisions and kept surface

- `IThreadMembershipDerivationService.DeriveAuthorizedSetAsync`: **kept** (coordinator decision, doubt = keep). Its only production caller was `MembershipReconciler`; it now has no production caller. Its 10 tests stay. No guard flagged it as dead code (ArchTests result in section 7). The interface doc says so.
- `ICommunicationChannelIngestor` and `CommunicationChannelDispatcher.ResolveIngestor` kept with zero implementations (ADR-046 A1). `ChannelSendRequest.SenderParticipant` and `ParticipantReference` kept.
- No `Communication:Acs` keys exist in any `appsettings*.json` under `Sprk.Bff.Api` (the assessment's note that the template had none was correct); nothing to remove there.

## 4. Tests deleted (every one with its A3 evidence)

ADR-038 Amendment A3 test: (a) subject deleted, (b/c) a retirement test where a route or security path went, (d) invariant still tested elsewhere.

### Whole files (scaffolding, per assessment section 5.1)

| File | Tests | Class | Evidence |
|---|---|---|---|
| `Services/Communication/AcsBootSafetyTests.cs` | 3 | scaffolding | subject `AcsServiceCollectionExtensions` deleted |
| `Services/Communication/AcsEventGridIngressServiceTests.cs` | 7 | scaffolding | subject deleted; route retired, see `AcsEventGridRouteRetirementTests` |
| `Services/Communication/AcsEventNormalizerTests.cs` | 3 | scaffolding | subject deleted |
| `Services/Communication/AcsIdentityServiceTests.cs` | 5 | scaffolding | subject deleted |
| `Services/Communication/AcsThreadServiceTests.cs` | 11 | scaffolding | subject deleted |
| `Services/Communication/MessagingIngestorTests.cs` | 4 | scaffolding | subject deleted |
| `Services/Communication/IncomingMessagingJobHandlerTests.cs` | 8 | scaffolding | subject deleted; job type removed |
| `Services/Registration/AcsBoundaryProvisioningTests.cs` | 8 | scaffolding | subject deleted |
| `Services/Communication/Membership/MembershipReconcileJobTests.cs` | 7 | scaffolding | subject deleted |
| `Services/Communication/Membership/MembershipReconcilerTests.cs` | 7 | scaffolding | subject deleted |
| **KEEP path** `tests/integration/seam/Communication/MessagingSpineSeamTests.cs` | 2 | A3 | (a) it drove `IncomingMessagingJobHandler` end to end; (d) "a message persists thread-stamped" continues on the send path: `CommunicationServiceMessageSendCharacterizationTests.cs:345` (`SendMessage_OnTheDirectPairRoute_RunsPrepareSendCreateJoinEnrichOwnDirectArrivedInThatOrder`) and the seam test `ThreadResolverSeamTests.cs:232` |

(The first ten paths above are under `tests/unit/Sprk.Bff.Api.Tests/`.)

### Individual tests deleted inside kept files

- `tests/unit/domain/Communication/DirectMessageRecipientStampTests.cs` (KEEP path), three tests classified in section 5.1: `InboundJoin_IntoAThreadCreatedByThreadsDirect_StampsTheMappedSender_AndTheOtherParticipantAsRecipient`, `AnUnmappableInboundSender_GetsNoRecipient_LogsOneErrorWithTheCode_AndTheMessageIsStillCreated`, `AnInboundMessage_IntoARecordThread_LogsNoErrorAndStampsNothing`. Also removed: the `InboundHandler`, `InboundJob`, `InMemoryIdempotency` helpers, the `SenderChatId` and `AcsThreadId` constants and the `sprk_communicationuserid` branch of `SystemUsers`; `CannedMessagingSender.Canned()` returns `FromAddress` only (no provider ids). The send-side twins of these invariants stay in the same file and its partials.
- `tests/integration/seam/Communication/ThreadResolverSeamTests.cs` (KEEP path), section 5.1: `ResolveAndAssign_ChatMessageWithExistingAcsThread_JoinsThreadViaChannelRef` and `ResolveAndAssign_FreshChatMessage_CreatesThreadAndChannelRefRow` (the ACS channel-ref join and create). Replaced by `ResolveAndAssign_ChatMessageAskingToCreateWithNoChannelKey_CreatesADirectThreadAndWritesNoChannelRefRow` (added, `:232`); the skip test was renamed `ResolveAndAssign_ChatMessageWithoutChannelKey_SkipsWithoutCreatingOrphanThread` (`:215`).
- `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationParticipantIndexerTests.cs`: `MessagingIngestor_WithIndexer_WritesParticipantRowsForInboundMessage`, `MessagingIngestor_WhenParticipantWriteFails_StillReturnsPersistedMessageId` (subject deleted; the other 8 indexer tests keep the indexer's behaviour).
- `tests/integration/data-mutation/Communication/InboundInternalOnlyFlagTests.cs` (KEEP path), the seven `MessagingIngestor_*` tests (writer 1 of 3; A3: subject deleted; (d) the internal-only floor is still tested on the two surviving inbound writers `EmailUpload_*` and `Mailbox_*` and on `CommunicationInternalOnlyFloor_LowerWhenSafe_PropagatesCancellation_NotSwallowedAsAFault`, 27 tests kept).

### The five unclassified KEEP-path tests (main-session approval 2026-12-11)

The assessment's search S4' missed them because the partial files `DirectMessageRecipientStampTests.ColumnMissing.cs` and `.OwnerStep.cs`, and `ThreadResolverSeamTests`' MessagingIngestor test, contain no "Acs" string. They are the same class as section 5.1's "delete the inbound joins"; the main session approved the deletion on 2026-12-11 as within the confirmed section 5.1 class. Per test:

| Test (deleted) | (a) Subject deleted | (d) Invariant still tested by |
|---|---|---|
| `DirectMessageRecipientStampTests.ColumnMissing.cs`: `InboundJoin_WhenTheRecipientColumnIsMissing_...` | `IncomingMessagingJobHandler` and `MessagingIngestor` (the inbound join path) | `SendJoin_WhenTheRecipientColumnIsMissing_...` (`ColumnMissing.cs:36`), `SendCreate_...` (`:46`), `Respond_...` (`:59`) |
| `DirectMessageRecipientStampTests.OwnerStep.cs`: `InboundJoin_WithAResolvedLookup_MovesTheMessageToTheDirectTeam` | same | `SendJoin_WithAResolvedLookup_MovesTheMessageToTheDirectTeam` (`OwnerStep.cs:177`) |
| `OwnerStep.cs`: `InboundJoin_WithAResolvedLookup_TheParticipantRowsTheCaptureWrites_...` | same | `SendJoin_WithAResolvedLookup_TheParticipantRowsTheSendWrites_AreOwnedByTheDirectTeam` (`OwnerStep.cs:201`; was `:213` before the neighbouring deletion) |
| `OwnerStep.cs`: `InboundJoin_RunsTheOwnerStep` | same | `SendJoin_RunsTheOwnerStep` (`OwnerStep.cs:368`; was `:396`) |
| `ThreadResolverSeamTests.cs`: `MessagingIngestor_InboundChatMessage_PersistsThenStampsResolvedThread` | `MessagingIngestor` | native-send persist-then-thread-stamp from task 022: `CommunicationServiceMessageSendCharacterizationTests.cs:345` (`SendMessage_OnTheDirectPairRoute_RunsPrepareSendCreateJoinEnrichOwnDirectArrivedInThatOrder`: prepare, create, join, enrich, own, announce in order) and `:219` (`SendMessage_UnfiledSendNotRoutedToAPair_CreatesANewDirectThread_...`), plus the seam `ThreadResolverSeamTests.cs:232` |

(Line numbers are the current ones; the coordinator's `:177`, `:213`, `:396` were pre-deletion.)

## 5. KEEP-path changes (complete list)

- Deleted: `tests/integration/seam/Communication/MessagingSpineSeamTests.cs` (2 tests).
- Edited: `tests/unit/domain/Communication/DirectMessageRecipientStampTests{,.ColumnMissing,.OwnerStep}.cs`; `tests/integration/seam/Communication/{ThreadResolverSeamTests,CommunicationWorkspaceReadSeamTests}.cs` (strategy built parameterless; `AcsThreadId` dropped); `tests/integration/data-mutation/Communication/InboundInternalOnlyFlagTests.cs`; `tests/integration/contract/Api/ExternalAccess/ExternalMessageSendTests.cs:426` (the resolver-request matcher is now `r.ChannelType == CommunicationType.Message && !r.CreateWhenNoChannelKey`); `tests/integration/data-mutation/ChildAccessPermission/AccessTableAppOnlyWriterTests.cs:489` (literal `"sprk_communicationchannelref"`, still asserted refused); `tests/integration/auth/Communication/MessageAttachmentSecureSourceRuleTests.cs` (K3: the Message-sender double returned `FromAddress = "8:acs:sender-identity"` and `ProviderMessageId`; it now returns `FromAddress = request.FromAddress` and no ids, as the native sender does).
- Added: `tests/integration/regression/AcsEventGridRouteRetirementTests.cs` (4 tests: the endpoint table does not map `POST /api/communications/acs/eventgrid`; signed-in call answers 404/405; anonymous call answers 401/404/405; the sibling `POST /api/communications/send` is still mapped).
- ArchTests (section 6).

Tests moved: none. Tests edited outside KEEP paths: `ThreadResolverTests.cs` (`Request(...)` helper lost its `acsThreadId` parameter, 17 call sites), `CommunicationServiceMessageSendCharacterizationTests.cs` (strategy constructor), `CommunicationParticipantIndexerTests.cs`.

## 6. ArchTests (assessment section 5.2), BFF ones only

- `InboundIngestionDedupeGuardTests`: chat-path rules retired (`HandlerFile`, `ChatHandlerViolations`, `ChatKeyViolations`, `IngestCallerViolations`, the chat test and controls); mailbox, upload and race-proof rules and their must-fire and must-not-fire controls kept.
- `InboundIngestionCreatorsGuardTests`: `MessagingIngestorFile` removed from the creator inventory and the create counts; removed the C1 always-unfiled rule and the Direct-owner-step-after-join rule for the ingestor with their controls; `DirectOwnerStepCallers` is now `{ OutboundFile }` and its must-fire control targets the outbound send.
- `RecordOwnerAssignmentCensusTests`: `MessagingIngestor.cs` Waived entry, `MessagingThreadKeyStrategy.cs` Waived entry and the `PersonLessWriters` entry removed; one doc line reworded.
- `RouteAuthorizationGuardTests.Ledger.cs` / `RouteAuthorizationGuardTests.cs`: the `AcsEventGridEndpoints.cs` governed file, the `PublicRoute` and the Pending 161 row removed; pins moved with them: `ExpectedEndpointFileCount` 163 to 162 and the explicitly-anonymous route count 15 to 14. `TheSweepLedgerIsPinnedAndResolvesOnlyByCredit` passed unchanged (its totals did not move).
- `WorkloadPlacementGuardTests`: `MembershipReconcileSweepService` baseline entry removed and `TimerServiceBaseline` lowered 9 to 8 (found by the first full ArchTests run).
- `InboundIngestionCreatorsGuardTests` control `DirectOwnerStepCallers_FireWhenAnInventoryCallerStopsCalling` also replaces `.GrantThenOwnDirectAsync(` (the outbound send calls the step through that member too); it was vacuous after the retarget until the first full run caught it.
- `KeyCredentialCensusTests`: no change needed. `CustomerStampKeylessTemplateTests.cs`: not touched (task 024).

## 7. Build and test results

- BFF build `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- Unit project `tests/unit/Sprk.Bff.Api.Tests` (compiles the KEEP folders): builds. The one full run (1 h, machine saturated by other sessions plus the ArchTests run) produced load-induced host failures (Documents, Office, Mcp, auth contract classes; Compose corpus failures are the Git LFS pointer fixtures, pre-existing); it was stopped before its summary line. Every non-Compose class that failed there passed on a re-run: focused filter over Communication, ThreadResolver, DirectMessageRecipient, InboundInternalOnlyFlag, MessageAttachment, ExternalMessageSend, AccessTableAppOnlyWriter, DeadRouteRetirementTests, DocumentIdentityContractTests, OfficeEndpointsContractTests, AcsEventGridRouteRetirementTests: **5492 passed, 0 failed, 9 skipped (5501)**. `AcsEventGridRouteRetirementTests`: 4 of 4 pass. A clean full-project run was not repeated.
- Client: jest `ConversationView.attachments.test.tsx` + `communicationApi.messageAttachments.test.ts`: 38 passed (the new 503 keep-draft test fails without the change); `tsc --noEmit` in Spaarke.UI.Components: exit 0.
- ArchTests, full run: 3387 tests, 5 failed, 3382 passed; all 5 were my pins/controls (WorkloadPlacement timer baseline, the vacuous owner-step control, census file count, census registration-vocabulary control, anonymous route count). Fixed; re-run of RouteAuthorizationGuardTests, InboundIngestion*, WorkloadPlacementGuardTests, RecordOwnerAssignmentCensusTests: **295 passed, 0 failed**.

## 8. Publish size

Before: 149,237,534 bytes (142.324 MB). After: 148,536,260 bytes (141.655 MB). Delta: -701,274 bytes (-0.669 MB). Both are `dotnet publish src/server/api/Sprk.Bff.Api -c Release` folder sums at a scratch path (the after folder was deleted). Deviation: uncompressed sum, not the root section 10 method (zipped, short path, against a fresh master build).

## 9. Grep

`Azure.Communication` and `\bAcs[A-Z]` over `src/server` and `src/client`: zero matches (also `\bIAcs`, `MapAcs`, `Communication:Acs`). Remaining prose "ACS" in comments is intentional history wording (for example "removed with ACS, r4 task 023") plus the retained history Dataverse column names `sprk_acsmessageid` and `sprk_acsthreadid` (lowercase, not matched by the pattern).

## 10. Deviations

- `MessagingThreadKeyStrategy` constructor dropped (it took the channel-ref service dependencies).
- `AddMembershipReconciliation` renamed `AddMembershipDerivation` and trimmed.
- `ICommunicationChannelIngestor`, `SenderParticipant` and `ParticipantReference` kept.
- The unmapped-sender Error log branch in `DirectMessageRecipient` is kept.
- Publish size measured as an uncompressed folder (see section 8).
- Client composer: `describeSendError` (`src/client/shared/Spaarke.UI.Components/src/components/ConversationView/ConversationView.tsx`) now shows the server's own detail for a 503 `sdap.communication.message_not_saved` instead of `sendCommunication failed (503): ...`. The composer already kept the draft and every file on any failure (`ConversationView.tsx`, the `catch` after `sendTimelineMessage`: `setStatus('failed')`, "draft and every file intentionally retained"); the new test `ConversationView.attachments.test.tsx` ("a Message whose record could not be saved (503, nothing sent)") proves text, file, no discard and Send re-enabled, and fails without the wording change (1 failed before, pass after).
- The client still tolerates a 2xx Message response with no `communicationId` (defensive; the server no longer produces it). Its test is relabelled and its example reason changed from `MESSAGE_NOT_RECORDED` to `ATTACHMENT_NOT_STORED`.

## 11. Follow-ups (not done here)

- `.claude/**` cannot be written by a sub-agent. Docs there that still describe ACS: `.claude/adr/ADR-046-acs-messaging-channel.md` (amendment A1 text is the source of truth), `.claude/adr/INDEX.md`, `.claude/patterns/**` or `.claude/constraints/**` entries that name `AcsEventGridEndpoints`, `AcsIdentityService`, `MessagingIngestor`, `IncomingMessaging` or `Communication:Acs` (the main session should grep `.claude` for those names).
- `docs/architecture/communication-intelligence-architecture.md` section 9: only an amendment banner and the section 3 table row were changed; sections 9.1 and 9.3 to 9.5 still describe the removed r1 design in the body and need a rewrite. `docs/architecture/SPAARKE-AUTH-ARCHITECTURE.md`: ACS rows are annotated "removed", not deleted. `docs/adr/ADR-046-acs-messaging-channel.md` (42 mentions) and `docs/adr/INDEX.md` untouched. `docs/guides/PROVISIONING-PREREQUISITES.md`, `SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` and the Azure inventory docs belong to task 024.
- `docs/data-model/sprk_communication.md`: only the two `sprk_acs*` rows were marked history; `sprk_communicationchannelref` and `sprk_communicationuserid` rows were not changed.
- Prose comments in `ThreadMembershipDerivationService.cs`, `MembershipDerivationModels.cs` and `IThreadExplicitParticipantReader.cs` still say "ACS reconcile/membership" (derivation is kept; wording is historical).
- Client wording only ("no client-side ACS SDK") remains in `CommunicationMessageActionsApp.tsx`, `hostContext.ts`, `CommunicationTimeline.tsx`, `index.ts`, `ConversationView.types.ts`, `communicationTimelineApi.ts`, `quoteBody.ts`, `EmailCardList*`.
- The CommunicationTimeline form binding to `sprk_acsthreadid` is a hand-off to the form owner (the column stays readable).
- Nothing in task 031 (history-column retirement decision) or any Azure resource was touched.

## Review (main session, 2026-12-11)

Adversarial review (Opus, one full pass): no F1, no authorization regression, no fail-open; routes/DI/jobs/config/Bicep references clean; client 503 path correct (jest 38/0).

- F2 fixed: comments in IThreadMembershipDerivationService, CommunicationModule, DirectThreadAccessService, ThreadMembershipDerivationService, IThreadExplicitParticipantReader and MembershipDerivationModels still described the ACS reconcile and a task-042 read filter as live consumers. Rewritten to name the live ones: DeriveAnchorGranteeUserIdsAsync (DirectThreadAccessService grant path) and NotificationRecipientAccess, which relies on the share-read throw in GetParticipantSystemUserIdsAsync to fail closed. DeriveAuthorizedSetAsync and the explicit reader are stated as kept unused by decision.
- K: DirectMessageRecipient's unmapped-sender branch (lines ~159-166) lost its only test with the inbound twin; unreachable on current paths (Message send always stamps sprk_sentby; external posts are filed).
- K: dev's Event Grid subscription still targets the retired route; events would 401/404 and dead-letter until task 031 deletes it. Native sends produce none. Run 031 with this deploy.
- K: a stray queued IncomingMessaging job dead-letters as WrongQueue (untested, switch default); a reconcile job dead-letters as NoHandler.
- K: an unmounted compose bar keeps uploads after a 503 message_not_saved (treated as may-have-sent); orphaned uploads only in that edge.
- Stale prose left for follow-up: ADR-046:65, ParticipantReference.cs:6, .claude/**.

## Publish size (main session, 2026-12-11)

Fresh worktrees under C:\tmp\pubsize\r4-023 (removed afterwards through Remove-WorktreeSafe), dotnet publish -c Release framework-dependent, PDBs included, Compress-Archive Optimal. m = merge-base 2e9a5871db: 43.119 MB (45,213,938 B), 188 files. b = b4f9ee4767: 42.846 MB (44,926,922 B), 185 files. Delta -0.274 MB. The 3 missing files are Azure.Communication.{Chat,Common,Identity}.dll. No vulnerable packages (dotnet list package --vulnerable --include-transitive).
