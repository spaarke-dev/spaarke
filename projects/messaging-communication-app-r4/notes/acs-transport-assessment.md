# ACS transport assessment (task 020, FR-13)

**Owner confirmation: CONFIRMED 2026-12-07.** The owner's words, in the project session: "Yes, confirm 020". Tasks 021–024 may
start (021 first; 022 after 004 merges; 031's Azure deletion still needs its own owner go).

| | |
|---|---|
| Prepared | 2026-12-07, branch `work/messaging-communication-app-r4` (worktree base `1a4f6f03f0`) |
| Scope | Every ACS dependency in `src/**`, `tests/**`, `infrastructure/**`, `docs/**`; the Message send trace; thread targeting without an ACS thread id; ACME exposure; test classification; removal order |
| Method | Read-only. Ripgrep / `git grep` and file reads only. No live Azure or Dataverse call was made (no `az` query: the repo evidence settled the ACME question, §4) |
| Escalation triggers | **Neither fired.** No user-visible feature depends on ACS (§2.3). No current send resolves its thread only through the ACS key (§3.4) |

---

## 0. Summary

1. **The ACS footprint is larger than the preliminary count suggests, but it is self-contained.** The design's 38 BFF files
   and 2 packages are confirmed exactly. Because the search pattern `\bAcs[A-Z]` misses `IAcs…`, `_acs…` and
   `MapAcs…`, eight more BFF files hold real code dependencies (§1.2). The "55 test files" figure counted 19 false positives
   from `HmacSha256`/`HMACSHA256`; 37 tracked test files really mention ACS, and 5 more depend on ACS code without
   naming it (§1.3).
2. **No user-visible feature depends on ACS.** No client holds an ACS token or SDK. Every surface reads Dataverse through
   the BFF. ACS's only job is to carry the bytes of an outbound internal message to a thread nobody else reads: every send
   with no `ThreadId` creates a **fresh one-member ACS thread** (`MessagingChannelSender.cs:72-84`).
3. **Thread targeting never needs the ACS id on any current send.** `request.ThreadId` and the Direct pair thread are
   ACS-free today. The record-default-thread path (the external post) already runs with no ACS id. The ACS-key JOIN
   (`MessagingThreadKeyStrategy.cs:46-51`) is reachable only from the inbound ACS ingest, which retires.
   `MessagingThreadKeyStrategy` is rewritten in place as an ACS-free key strategy (§3.5).
4. **ACME: Message sends fail today.** Confirmed from the code path and the repo configuration (§4). An internal user's
   Message send on any stamp that provisioning built returns **500 `CHANNEL_SEND_FAILED`** and persists nothing. External
   contacts' posts still work, because they never touch ACS.
5. **Removal order:** 021 ADR-046 amendment → 022 native sender (ACS no longer called on send) → 023 BFF removal →
   024 provisioning removal (reviewed by customer-provisioning-orchestration-r1) → 031 dev resource deletion (needs the
   owner's go). Details and hand-offs: §6.

---

## 1. Inventory

### 1.1 Searches run (2026-12-07; ripgrep, which honours `.gitignore`, cross-checked with `git grep`)

| # | Search | Scope | Files | Note |
|---|---|---|---|---|
| S1 | `Azure\.Communication` | `src/` | 15 (14 BFF `.cs` + csproj) | Real `using` in only 5 files: `AcsIdentityService`, `AcsServiceChatCredential`, `AcsServiceCollectionExtensions`, `AcsThreadService`, `MessagingChannelSender`. The other 9 are doc comments |
| S2 | `\bAcs[A-Z]` | `src/` | 35 (all BFF) | Misses `IAcs*`, `_acs*`, `MapAcs*`, `NoAcs*` (no word boundary) |
| S1∪S2 | | BFF | **38** | **= design.md §12.2's 38** |
| S3 | `Acs\|acs[A-Z_:]\|\bacs\b\|\bACS\b\|sprk_acs` | BFF `.cs`+csproj | 62 | Every BFF file that names ACS at all, comments included |
| S3' | same | `src/` outside BFF | 20 | 13 client files (comments/JSDoc only), 3 Dataverse solution files, 4 provisioning files |
| S4 | `acs` case-insensitive | `tests/` | 56 tracked (57 with an untracked task-001 file) | Includes 19 false positives (`HmacSha256`, `HMACSHA256`, `HmacSigningKey`, `UacSaysNo`) and 1 `package-lock.json` hash |
| S4' | `Acs\|acs\|ACS` case-sensitive | `tests/` | 37 tracked | Includes 4 `HMACSHA256` false positives → **33 genuine** |
| S5 | `deployAcsMessaging` | repo | `customer.bicep`, `customer.json`, 2 comments in `SubscriptionReadinessOptions.cs` | **No intake key, handler, script or parameter file sets it** |
| S6 | `Microsoft\.Communication` | repo | `customer.json` (module), `SubscriptionReadinessOptions.cs:78`, `H1SubscriptionReadinessHandlerTests.cs:69`, `Prereqs-Recipes.Tests.ps1:193`, `CustomerStampKeylessTemplateTests.cs:29`, `PROVISIONING-PREREQUISITES.md:14,216` | |
| S7 | `Microsoft\.EventGrid` / `EventGrid` | repo | Only ACS uses Event Grid (BFF ingress, `acs-communication.bicep`, readiness list). `ArmStampKeylessVerifier.cs:63` has a generic `Microsoft.EventGrid/topics` rule, not the ACS system topic | |
| S8 | `sprk_acs` | repo | `sprk_acsmessageid`, `sprk_acsthreadid` (Entity.xml:532,572; main form; BFF writers; `docs/data-model/sprk_communication.md:69-70`) | Related identity and channel-ref columns: §1.5 |
| S9 | `docs/**` for S1/S2/S5–S8 + `\bACS\b` | docs | 13 files | §1.6 |

Search S4 versus the design's 55: S4 now returns 56 tracked files. One file was added since `origin/master 7639101098` (the
reuse-scan base). The genuine figure is in §1.3.

### 1.2 BFF dependency table (`src/server/api/Sprk.Bff.Api/`)

Task key: **022** native sender · **023** BFF removal · **024** provisioning · **031** dev resource. "Hist." = retained as history.

**A. ACS SDK boundary and wiring (delete in 023)**

| Item | file:line | Role | Breaks on removal | Task |
|---|---|---|---|---|
| Packages `Azure.Communication.Identity` 1.3.1, `Azure.Communication.Chat` 1.4.0 | `Sprk.Bff.Api.csproj:105,113` | ACS SDKs (Common is transitive) | Build, until every file in A is gone. Publish size about −0.22 MB (csproj:103) | 023 |
| `AddAcsIdentityPlane` / `AddAcsThreadPlane`: lazy clients that **throw when `Communication:Acs:Endpoint` is empty** | `Services/Communication/Acs/AcsServiceCollectionExtensions.cs:28-58, 74-103` (throws :37-42, :82-87) | DI for the identity and chat clients | Nothing, once their consumers are gone | 023 |
| Called from | `Infrastructure/DI/CommunicationModule.cs:9, 404, 413` | | | 023 |
| `AcsIdentityService` / `IAcsIdentityService` | `Acs/AcsIdentityService.cs:52-99` (create + map), `:102-119` (mint) | Creates ACS users; writes `sprk_communicationuserid`; mints chat tokens | The sender (022 removes it) and the reconciler (023) | 023 |
| `AcsThreadService` / `IAcsThreadService` | `Acs/AcsThreadService.cs:45-76` (create, 30-day retention), participant ops | ACS thread plane | The same two consumers | 023 |
| `AcsServiceChatCredential`, `AcsRateLimitException` | `Acs/AcsServiceChatCredential.cs`, `Acs/AcsRateLimitException.cs` | Service chat token; the 429 type | `MembershipReconcileJob.cs:97` catches the exception type | 023 |
| Models `AcsChatToken`, `AcsIdentityMapping`, `AcsMembershipChange`, `AcsThreadCreateResult` | `Services/Communication/Models/Acs*.cs` | DTOs | Nothing outside A | 023 |
| `AcsOptions` (`Communication:Acs`) | `Configuration/AcsOptions.cs:20,26` | Endpoint + token validity | The sender (`MessagingChannelSender.cs:37,43,155`) | 023 |

**B. Outbound send (rewrite in 022, dead code removed in 023)**

| Item | file:line | Role | Breaks on removal | Task |
|---|---|---|---|---|
| `MessagingChannelSender` (the Message `ICommunicationChannelSender`) | `Channels/MessagingChannelSender.cs:54-139` (identity :66, token :67, **new ACS thread per send** :72-84, transmit :92-93/:148-180); registered `CommunicationModule.cs:426` | The only transport step of a Message send | Removing it **without a replacement** makes `ResolveSender(Message)` throw 400 `CHANNEL_NOT_SUPPORTED` (`CommunicationChannelDispatcher.cs:38-41, 62-68`), so every Message send fails. Hence 022 rewrites it in place (§5) | **022** |
| `SendMessageAsync` ACS steps | `CommunicationService.cs:1010-1023` (dispatch, `AcsThreadId = null` :1021); `:1031-1034` (write `sprk_acsmessageid`/`sprk_acsthreadid` only when present); `:1053-1056` (echo mark only when `ProviderMessageId` is present); `:1066-1068` (thread step gets `ProviderThreadId`) | Persist-on-send + echo dedupe | All are already guarded by "id present", so a sender returning no ids makes them no-ops. 023 deletes the dead branches | 022 / 023 |
| `MarkOutboundEchoProcessedAsync` | `CommunicationService.cs:1730-1764` (key `IncomingMessagingJobHandler.IdempotencyKeyFor`, :1739) | Marks the echo key | Compile link to the handler; delete with it | 023 |
| `ChannelSendRequest.AcsThreadId`; `ChannelSendResult.ProviderThreadId` doc | `Channels/ICommunicationChannelSender.cs:60-75, 108-117` | Seam fields | `AcsThreadId` has no reader once the sender is rewritten; delete. `ProviderMessageId`/`ProviderThreadId` stay (channel-neutral, email uses `ProviderMessageId`) | 023 |
| `ResolveMessageSenderAsync` doc | `CommunicationService.cs:1140-1195` | Resolves the sender systemuser | Nothing: the systemuser resolution stays (the row needs `sprk_sentby`); only the comment changes | 023 (comment) |

**C. Thread key (rewrite in 022)**

| Item | file:line | Role | Breaks on removal | Task |
|---|---|---|---|---|
| `MessagingThreadKeyStrategy` | `Threads/MessagingThreadKeyStrategy.cs:26-55` (lookup by ACS id, Skip when absent :28-30), `:57-72` (writes `sprk_communicationchannelref`); registered `CommunicationModule.cs:628` | Message-channel `IThreadKeyStrategy` | **Deleting it unreplaced breaks the external post and drops internal sends' threads.** With no Message strategy, `ThreadResolver` returns `null` before the fallback ladder (`ThreadResolver.cs:153-158`). `PostToRecordThreadAsync` then retires the row and answers 503 (`CommunicationService.cs:2435-2445`), and an internal send is left unthreaded. Rewrite in place (§3.5) | **022** |
| `ThreadResolutionRequest.AcsThreadId`, `SenderChatIdentity` | `IThreadResolver.cs:364-370, 381-386`; set at `CommunicationService.cs:924, 2222`, `MessagingIngestor.cs:126` | Request fields | No reader after 022/023; delete (or rename `ChannelThreadKey` if 021 keeps the channel-ref concept) | 023 |

**D. Inbound ingest — Event Grid echo (delete in 023)**

| Item | file:line | Role | Breaks on removal | Task |
|---|---|---|---|---|
| `POST /api/communications/acs/eventgrid` (AllowAnonymous, 600/min/IP) | `Api/AcsEventGridEndpoints.cs:26-41`; mapped `Infrastructure/DI/EndpointMappingExtensions.cs:438-441` | Public webhook | The route ledger rows (§5.3). Removing the route closes an anonymous endpoint (ledger `Pending 161`, `RouteAuthorizationGuardTests.Ledger.cs:3517-3522`) | 023 |
| `AcsEventGridIngressService`, `AcsEventGridIngressOptions` (`Communication:Acs:EventGridIngress`), `AcsChatEventTypes` | `Acs/AcsEventGridIngressService.cs:34-300`; `Configuration/AcsEventGridIngressOptions.cs:29`; registered `CommunicationModule.cs:453-457` | Validation, topic allow-list, enqueue | Nothing outside D | 023 |
| `AcsEventNormalizer` | `Engine/AcsEventNormalizer.cs:22-80`; `CommunicationModule.cs:464` | Event → `NormalizedMessage` | Nothing outside D | 023 |
| `IncomingMessagingJobHandler` + `IncomingMessagingJobPayload` | `Services/Jobs/Handlers/IncomingMessagingJobHandler.cs:43-200` (key `acs-msg:` :72; check/lock/re-check/ingest/mark :109-165); `Models/IncomingMessagingJobPayload.cs`; `CommunicationModule.cs:475` | Dedupe + persist the echo | `CommunicationJobProcessor.cs:147-163` routes the job type. After removal a stray `IncomingMessaging` message dead-letters as "WrongQueue" (:157-163): a defined outcome | 023 |
| `MessagingIngestor` (the only `ICommunicationChannelIngestor`) | `Channels/MessagingIngestor.cs:95-243` (thread resolve :119-126, writes `sprk_acs*` :281-283); `CommunicationModule.cs:442` | Persists inbound chat | The `ICommunicationChannelIngestor` seam is left with **zero implementations** (ADR-046 point A3, §7). `CommunicationChannelDispatcher.ResolveIngestor` has no other caller | 023 (+021 decision) |
| Inbound Direct sender mapping | `Access/DirectMessageRecipient.cs:97, 133, 457` (`sprk_communicationuserid` → systemuser) | Stamps an inbound sender | Reached only from ingest (`SenderChatIdentity`); dead after D | 023 |
| Participant index MRI branch | `CommunicationParticipantIndexer.cs:112-114` | Skips contact lookup for an MRI | Comment + branch become dead; harmless | 023 (comment) |

**E. Membership reconcile — ACS projection (delete in 023)**

| Item | file:line | Role | Breaks on removal | Task |
|---|---|---|---|---|
| `MembershipReconciler` / `IMembershipReconciler` | `Membership/MembershipReconciler.cs:43-230` (reads the channel ref :187-210; ACS list/add/remove :107, :129, :147); `CommunicationModule.cs:767` | Projects the Dataverse set onto ACS | **`ParentLineage.cs:1074` references `MembershipReconciler.ChannelRefEntity`** in the `AccessTables` write-refusal set (a security guard). Re-target it to the literal `"sprk_communicationchannelref"` and **keep the table refused**. So does `AccessTableAppOnlyWriterTests.cs:489` | 023 |
| `MembershipReconcileJob` (`IJobHandler`) | `Membership/MembershipReconcileJob.cs:9-100`; `CommunicationModule.cs:773` | Job | Nothing outside E | 023 |
| `MembershipReconcileSweepService` (hosted, `SweepEnabled` default **off**) | `Membership/MembershipReconcileSweepService.cs:23, 50, 77-88`; `CommunicationModule.cs:776`; options `MembershipReconcileOptions.cs:7-17`, bound `CommunicationModule.cs:715-716` | Periodic sweep | Its ratchet-baseline entry `WorkloadPlacementGuardTests.cs:71` must be removed (debt paid down) | 023 |
| `MembershipReconcileEnqueuer`, `MembershipReconcileAudit` (+ `LoggingMembershipReconcileAuditSink`) | `Membership/MembershipReconcileEnqueuer.cs:22`; `MembershipReconcileAudit.cs`; `CommunicationModule.cs:764, 770` | Enqueue + audit | Only the sweep calls the enqueuer | 023 |
| `IThreadMembershipDerivationService.DeriveAuthorizedSetAsync` | `IThreadMembershipDerivationService.cs:28`; `ThreadMembershipDerivationService.cs:52` | Full authorized set | **Its only production caller is `MembershipReconciler.cs:94`.** The service itself stays (Direct access uses `DeriveAnchorGranteeUserIdsAsync`, `DirectThreadAccessService.cs:220`). 023 decides whether to delete this member, which would orphan 10 tests (§5.1). Doubt = keep | 023 (decision) |

**F. Per-boundary provisioning stub inside the BFF (delete in 023)**

| Item | file:line | Role | Breaks on removal | Task |
|---|---|---|---|---|
| `AcsBoundaryProvisioningService`, `AcsProvisioningPlan`, `IAcsBoundaryProvisioner`, `DeferredAcsBoundaryProvisioner`, `AcsProvisioningOptions` | `Services/Registration/CommunicationProvisioning/*.cs`; `Configuration/AcsProvisioningOptions.cs`; registered `Infrastructure/DI/RegistrationModule.cs:92-105` | A Null-Object stub (live provisioning is Bicep) | **No production caller** (grep: registration only). Dead code today | 023 |

**G. Comment-only mentions (wording fixed in 023, no behaviour)**

`Api/CommunicationEndpoints.cs:228`, `Access/DirectThreadAccessService.cs:167-171`, `Access/IDirectThreadAccessService.cs:27,51`,
`Access/IThreadPrivateGrantProvider.cs:17`, `Channels/ICommunicationChannelIngestor.cs:18,50-84`, `Channels/MessagingArchiver.cs:8,40`
(the archiver itself is channel-neutral and stays), `CommunicationThreadReadService.cs:18`, `EmailDocumentFilingMirror.cs:46`,
`EmailUploadCaptureService.cs:26`, `Membership/IThreadExplicitParticipantReader.cs:7`, `Membership/MembershipDerivationModels.cs:7,74,106`,
`Membership/ThreadMembershipDerivationService.cs:26-29,128,155,198,224,285`, `MessageAttachmentMaterializer.cs:12-14,62-64,139,306,439,473`
(the materializer stays; r4 uses it), `Models/CommunicationParticipantSet.cs:11,19,24`, `Models/ParticipantReference.cs:6-7`,
`Models/SendCommunicationRequest.cs:115-118`, `ThreadResolver.cs:180,844`, `Threads/IThreadKeyStrategy.cs:26,34-35`,
`CommunicationService.cs:81, 940-951, 1007-1009, 1019-1020, 1059-1060, 1142, 1208-1217, 2184-2186, 2251, 2318-2326, 2582-2585`.

**Count reconciliation (BFF):** the design's 38 files (S1∪S2) are confirmed. Real code dependencies = 38 − 4 comment-only
(`EmailUploadCaptureService`, `ICommunicationChannelIngestor`, `MessageAttachmentMaterializer`, `CommunicationModule`'s S1 hit is
comment-only but the file is in S2 anyway) + 8 that S2 misses: `MembershipReconciler`, `MembershipReconcileSweepService`,
`MembershipReconcileEnqueuer`, `MembershipReconcileAudit`, `MembershipReconcileOptions`, `CommunicationJobProcessor` (:152-153),
`EndpointMappingExtensions` (:441), `ParentLineage` (:1074). S3 = 62 files in all, the rest comments (G).

### 1.3 Tests (dependency summary; classification in §5)

- **33 genuine test files** match S4' after removing the HMAC false positives (`ConsentCallbackE2ETests`, `ConsentCallbackEndpointTests`,
  `HmacSignatureVerifierTests`, `ComposeSpeDocChangedWebhookSeamTests`).
- **5 more depend on ACS code without naming it:** `Spaarke.ArchTests/InboundIngestionCreatorsGuardTests.cs:47` (`MessagingIngestorFile` rules),
  `integration/data-mutation/ChildAccessPermission/AccessTableAppOnlyWriterTests.cs:489` (compile link to `MembershipReconciler.ChannelRefEntity`),
  `Spaarke.ArchTests/WorkloadPlacementGuardTests.cs:71` (baseline entry), `src/server/services/Sprk.Provisioning.ControlPlane.Tests/Handlers/H1SubscriptionReadinessHandlerTests.cs:62-69`,
  `tests/scripts/Prereqs-Recipes.Tests.ps1:193`.
- **In flight:** task 001's untracked `CommunicationServiceMessageSendCharacterizationTests.cs` also mentions ACS. Classify it at 022, when it has landed.
- **Reconciliation with "55":** that number is S4 (case-insensitive) over tracked tests. It counted 19 HMAC/`Uac` false positives and a
  `package-lock.json` hash, so the genuine figure is 33 (+5 indirect = 38 affected files). S4 is 56 today because one file was added after the scan.

### 1.4 Infrastructure and provisioning

| Item | file:line | Role | Breaks on removal | Task |
|---|---|---|---|---|
| `param deployAcsMessaging bool = false`, `acsDataLocation`, `acsWebhookEndpointUrl` | `infrastructure/bicep/customer.bicep:120, 123, 126` | Module gate + inputs | Nothing (no caller sets them, S5) | 024 |
| `acsResourceName`, `acsDeadLetterContainerName`, conditional container | `customer.bicep:211, 252, 265` | | | 024 |
| `module acsCommunication` (conditional) | `customer.bicep:650-672` | ACS + Event Grid system topic + subscription + dead-letter role | | 024 |
| Outputs `acsMessagingDeployed`, `acsResourceId`, `acsHostName`, `acsDataLocation`, `acsSystemTopicName`, `acsEventSubscriptionName` | `customer.bicep:1083-1089`; `customer.json:6043-6065` | | **No consumer** (`src/server/services` has no reader) | 024 |
| Comment | `customer.bicep:395-402`; `modules/storage-account.bicep:156` | Points at the ACS module's dead-letter writer | Wording only | 024 |
| Compiled template | `customer.json:154-172, 285, 297, 302, 3642-3860, 6043-6065` | Regenerate with `az bicep build` after editing `customer.bicep` | `CustomerStampKeylessTemplateTests` reads it | 024 |
| Module | `infrastructure/bicep/modules/acs-communication.bicep` (resources :70, :83, :119, :141) | | Delete | 024 |
| H1 readiness list: `Microsoft.EventGrid`, `Microsoft.Communication` | `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/SubscriptionReadiness/SubscriptionReadinessOptions.cs:37-40, 76, 78` | Registers resource providers | `H1SubscriptionReadinessHandlerTests.cs:62-69`; `Prereqs-Recipes.Tests.ps1:193` (PRQ-S-03 parity); `PROVISIONING-PREREQUISITES.md:13-14, 216`. Event Grid is used **only** by ACS (S7), so both entries go | 024 |
| Comments | `ArmDeploymentRunner.cs:40`; `ArmStampKeylessVerifier.cs:11` (`:63`'s generic `EventGrid/topics` rule may stay) | | | 024 |
| Dev resource | `spaarke-acs-dev` in `rg-spaarke-dev` (`projects/messaging-communication-app-r3/notes/task-060-notes.md:28`; `docs/assessments/azure-resource-group-review-2026-08-30.md:18,187`), its Event Grid system topic + subscription, and the dev BFF settings `Communication__Acs__*` | | Live; confirm names read-only at 031 | **031** (owner's go) |

### 1.5 Data columns and solution (all **retained as history**, ADR-046 constraint; no data migration)

| Column / table | Where | Writer today | After removal |
|---|---|---|---|
| `sprk_communication.sprk_acsmessageid` | `Entity.xml:532`; writers `CommunicationService.cs:1032`, `MessagingIngestor.cs:281` | Send + ingest | **Retained as history**; no writer |
| `sprk_communication.sprk_acsthreadid` | `Entity.xml:572`; writers `CommunicationService.cs:1034`, `MessagingIngestor.cs:283` | Send + ingest | **Retained as history**; no writer. **The main form binds to it** (see the hand-off below) |
| `systemuser.sprk_communicationuserid`, `contact.sprk_communicationuserid` | `SystemUser/Entity.xml:9`, `Contact/Entity.xml:57`; writer `AcsIdentityService.cs:83-87` | First send per user | **Retained as history**; no writer |
| `sprk_communicationchannelref` (table) | `sprk_CommunicationChannelRef/Entity.xml`; writer `MessagingThreadKeyStrategy.cs:63-71` | First message per ACS thread | **Retained as history**. **Stays in `ParentLineage.AccessTables`** (refused as a playbook/field-mapping write target) |

**Form hand-off (023, or a solution-change follow-up):** the `sprk_communication` main form
(`FormXml/main/{b58ec3d8-…}.xml:279-284` and `_managed.xml`) shows an "ACS Thread Id" field. It also binds the `CommunicationTimeline`
PCF's required `anchorField` to `sprk_acsthreadid` (`:450-476`). The PCF reads its record from context, not from the bound value
(`src/client/pcf/CommunicationTimeline/CommunicationTimeline/ControlManifest.Input.xml:17`, which says to bind `sprk_name`). So nothing
breaks while the column exists, and it does exist (history). Before anyone ever deletes the column, rebind the PCF to `sprk_name` and
remove the field. Doing that is a Dataverse import (owner).

### 1.6 Client and docs

- **Client (13 files):** comments and JSDoc only. Examples: `communicationApi.ts:70,111,122,137,148,433` ("ACS Chat"),
  `CommunicationMessageActionsApp.tsx:23`, `ConversationView.tsx:20,475`. No ACS SDK, token or endpoint anywhere in `src/client`. Wording
  fix in 023 or 025; no behaviour.
- **Docs (13 files):** `docs/adr/ADR-046-acs-messaging-channel.md` (021), `docs/adr/INDEX.md:56,135` (021),
  `docs/architecture/communication-intelligence-architecture.md:7,31,168-220,243,327,368-391` (§9 rewrite, 023),
  `communication-service-architecture.md:20`, `SPAARKE-AUTH-ARCHITECTURE.md:82,94,153,245,569,873,937`, `DATAVERSE-WRITE-PATH-ARCHITECTURE.md:311`,
  `ADR-047-notification-action-spine.md:14` (023); `SPAARKE-ENVIRONMENT-RESOURCE-INVENTORY.md:145`, `AZURE-RESOURCE-NAMING-CONVENTION.md:245`,
  `guides/PROVISIONING-PREREQUISITES.md:13-14,216`, `guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md:334` (024); `data-model/sprk_communication.md:23,69-70`
  (mark the columns "history, no writer since r4"; 023); `assessments/azure-resource-group-review-2026-08-30.md` (dated, leave as is).

---

## 2. End-to-end trace of a Message send today

### 2.1 Send

1. `POST /api/communications/send` → `CommunicationService.SendAsync` branches on `CommunicationType.Message` to `SendMessageAsync` (`CommunicationService.cs:2582-2593`).
2. Validation: body required (:960-968); an authenticated `HttpContext` is required (:972-980). The sender systemuser is resolved from `oid` (:982-983, :1140-1195).
3. Private-message gate (:988-990). The record is **prepared before the send**: filing, regarding, core ancestor and owner (`BuildMessageDataverseRecordAsync`, :996-998, :1220-1270). The Direct-team refusal runs (:1002). A refusal here sends nothing.
4. **Transport:** `_channelDispatcher.ResolveSender(Message).SendAsync(…, AcsThreadId = null)` (:1010-1023) → `MessagingChannelSender.SendAsync`:
   - `EnsureIdentityAsync` (:66) reads `sprk_communicationuserid`. If it is absent, it creates an ACS user and writes the column (`AcsIdentityService.cs:57-87`).
   - `MintChatTokenAsync` (:67; `AcsIdentityService.cs:102-119`).
   - **Always creates a new ACS thread** seeded with only the sender, because `AcsThreadId` is always null (:72-84, 30-day retention `AcsThreadService.cs:54-60`). Recipients are never added; only the default-off sweep would add them.
   - `TransmitAsync` posts the text (:148-180) and returns `ProviderMessageId` = the ACS message id and `ProviderThreadId` = the new ACS thread id (:132-138).
5. **Persist-on-send:** writes `sprk_acsmessageid`/`sprk_acsthreadid` on the prepared row and creates it (:1031-1036). A create fault is logged, and the echo is left to persist the message (:1038-1047).
6. **Echo mark:** `IIdempotencyService` key `acs-msg:{id}` (:1053-1056, :1737-1764; key `IncomingMessagingJobHandler.cs:72`).
7. **Thread:** `ResolveSentMessageThreadAsync(…, ProviderThreadId)` (:1066-1068). See §3.
8. Enrichment (:1072-1090), participant index (:1095-1099), Direct owner step (:1103), `communication-arrived` (:1108-1109). Response: id + status only (:1114-1122).
9. Any exception other than `SdapProblemException` becomes 500 `CHANNEL_SEND_FAILED` "Unexpected error: {ex.Message}" (:1124-1136).

### 2.2 Echo (ACS → Spaarke)

ACS raises `ChatMessageReceivedInThread` → Event Grid system topic → `POST /api/communications/acs/eventgrid`
(`AcsEventGridEndpoints.cs:30`). That validates the topic and the optional secret and enqueues an `IncomingMessaging` job
(`AcsEventGridIngressService.cs:62-167, 183-192`). `CommunicationJobProcessor.cs:152-153` → `IncomingMessagingJobHandler`:
`IsEventProcessed("acs-msg:{id}")` → **true for our own send → no-op** (:109-118). Otherwise it locks, re-checks
(:122-140), normalizes (`AcsEventNormalizer`), runs `MessagingIngestor.IngestAsync` (persist; thread via `ThreadResolutionRequest.AcsThreadId`,
`MessagingIngestor.cs:119-126`), then marks (:156). The echo only ever deduplicates a message Spaarke already has, or backfills it when step 5 failed.

### 2.3 What ACS does for a user (escalation trigger 1)

Nothing a user can see. Evidence:

- No client file references an ACS SDK, token or endpoint (S3', comments only).
- Reads go through Dataverse (`CommunicationEndpoints.cs:228`, `CommunicationThreadReadService.cs:18`: "NO ACS call").
- New-message awareness comes from the spine (`communication-arrived`, `CommunicationService.cs:1108`).
- External contacts' posts never call ACS (`PostToRecordThreadAsync`, :2316-2445).
- Each ACS thread holds one member, so nobody reads ACS.
- The form's "ACS Thread Id" field and the timeline's binding are not ACS features (§1.5).

**Trigger 1 does not fire.** The only consequence users see is a negative one: the send fails where ACS is absent (§4).

---

## 3. Thread targeting without an ACS thread id (escalation trigger 2)

`ResolveSentMessageThreadAsync` (`CommunicationService.cs:1984-2015`) first tries the Direct pair. If that does not apply, it falls to
`ResolveOutboundMessageThreadAsync` (:2194-2246). That method honours an explicit `ThreadId` first and otherwise calls
`IThreadResolver` with the ACS thread id.

### 3.1 Case 1: `request.ThreadId` is supplied (all current UI sends)

`IsOutboundDirectSend` is false when `ThreadId` is set (:1846). So `ResolveOutboundMessageThreadAsync` → `AssignExplicitThreadAsync`
(:2199-2201 → :2262-2307) runs `ThreadResolver.JoinThreadAsync`: it stamps the lookup, re-derives the owner, writes the Direct filing
stamp and grants. **The ACS id is never read.** Callers that always send a `threadId`:

- `ConversationView.tsx:523`
- `NewThreadModal.tsx:330` (creates the thread first)
- `NewDirectMessageModal.tsx:224,252,280` (`startDirectThread` first)
- `CommunicationMessageActionsApp.tsx:211` (thread form: the host id; respond: the message's thread lookup, `hostContext.ts:34-43`)

The native sender changes nothing here.

### 3.2 Case 2: the record's default thread

- **Today, only the external post lands here.** `PostToRecordThreadAsync` calls `ResolveOutboundMessageThreadAsync(acsThreadId: null, requireOpenDefaultThread: true)`
  (:2430-2431). `MessagingThreadKeyStrategy` returns `Skip` (:28-30), and `ThreadResolver` falls to the FR-09 ladder (`ThreadResolver.cs:179-187`):
  Tier 2 is the record's Open default thread, then Tier 3. **Already ACS-free.**
- An **internal** send with no `ThreadId` that is filed under a record does **not** reach the default thread today. It carries a fresh ACS id,
  so the strategy returns `CreateNew` (`MessagingThreadKeyStrategy.cs:53-54`), and `ThreadResolver.CreateThreadAsync` creates a **new
  record-anchored thread per send** (`ThreadResolver.cs:190-203`). This is confirmed by `CommunicationService.cs:1215-1217` and
  `projects/spaarke-SPA-external-access-platform-r3/notes/task-065-notes.md:89`. In the UI this happens only when "respond" runs on a
  message whose thread lookup is empty (`hostContext.ts:41`).

### 3.3 Case 3: the Direct pair thread

`IsOutboundDirectSend` (no `ThreadId`, no typed regarding; :1844-1847) → `FindDirectPairThreadAsync` (:2028-2129) →
`IDirectThreadAccessService.FindOrCreateDirectThreadAsync(sender, recipient)` (:2069) → strict-pair shape check (:2092) →
`AssignExplicitThreadAsync(…, expected: ExpectedDirectPair)` (:1994-1996). **The key is the participant pair, not ACS.** When pair
routing declines (the recipient does not map, or the shape check refuses), the send takes the Case 2 internal path. Today that
path creates a new Direct thread (anchor null → `ThreadTypeDirect`, `ThreadResolver.cs:227`).
`DirectMessageRecipientStampTests.PairRouting.cs:31,400` pins that `CreateNew`.

### 3.4 Verdict on trigger 2

**It does not fire.** The ACS-key JOIN (`MessagingThreadKeyStrategy.cs:46-51`) is unreachable from every outbound path, because
`AcsThreadId` is always null at `CommunicationService.cs:1021`, so every send's ACS thread is new. It is reachable only from the inbound
ACS ingest: an echo after a failed persist, or a message from a non-Spaarke ACS client, of which there is none. That path retires.
Existing `sprk_communicationchannelref` rows on dev are never needed to find a thread, because every UI send names its `threadId`.

### 3.5 What replaces `MessagingThreadKeyStrategy`

Rewrite **`MessagingThreadKeyStrategy` in place** as an ACS-free key strategy. It keeps the same class, the same `IThreadKeyStrategy`
registration (`CommunicationModule.cs:628`) and the same `SupportedType = Message`. It needs no new seam.

| Input | Native strategy answers | Reproduces today's |
|---|---|---|
| `RequireOpenDefaultThread == true` (the external post) | `Skip` → ladder Tier 2/3 (Open-only) | `PostToRecordThreadAsync` behaviour (§3.2) |
| otherwise (an internal send with no `ThreadId`, Direct routing declined) | `CreateNew` | "fresh ACS id → new thread" (§3.2, §3.3), pinned by `PairRouting` tests |
| `OnThreadCreatedAsync` | no-op (writes no `sprk_communicationchannelref` row) | — |

**Owner option (021/022):** answer `Skip` in every case, so an internal send with no `ThreadId` joins the record's default thread instead
of creating a new one. That is simpler, but it is a behaviour change (and an unrouted Direct send would land in the per-user Tier-3 thread).
Recommendation: **exact parity** (the table above). It loses no capability, and the ladder stays where it applies today.
Doc drift to fix with it: `IThreadResolver.cs:366-368` and `IThreadKeyStrategy.cs:34-35,45` still say "no ACS id = no-op, nothing created",
but `ThreadResolver.cs:179-187` falls to the ladder. `MessagingThreadKeyStrategy.cs:30` says "outbound R1 → the inbound echo assigns it",
but outbound always carries an id (`MessagingChannelSender.cs:72-84`).

---

## 4. ACME: do Message sends fail where ACS is not deployed?

**Verdict: yes, confirmed from the code and the repo configuration.** An internal user's Message send on ACME, and on any stamp the
provisioning control plane builds, returns **500 `CHANNEL_SEND_FAILED`** and persists nothing. External contacts' thread posts are unaffected.
I ran no live query (NFR-08). The repo evidence below is conclusive for "the endpoint is not set". A read-only check the owner may run for
certainty is `az webapp config appsettings list -g rg-spaarke-acme-{env} -n <bff app> --query "[?starts_with(name,'Communication__Acs')]"`.
I did **not** run it.

### 4.1 Code path when `Communication:Acs:Endpoint` is empty

1. The BFF boots. The clients are `Lazy<>`, and `AcsBootSafetyTests` pins that construction does not throw (`AcsServiceCollectionExtensions.cs:48-53, 96-98`).
2. `SendMessageAsync` prepares the row, then dispatches (`CommunicationService.cs:1010`).
3. `MessagingChannelSender.SendAsync:66` → `EnsureIdentityAsync`. On ACME no user has `sprk_communicationuserid`, so it reaches
   `_identityClient.Value.CreateUserAsync` (`AcsIdentityService.cs:80`) → the factory throws `InvalidOperationException("Communication:Acs:Endpoint must be configured…")`
   (`AcsServiceCollectionExtensions.cs:36-42`). A mapped user would fail the same way one line later in `MintChatTokenAsync` (`AcsIdentityService.cs:111`).
4. The throw happens **before** the sender's own try/catch (:89-126), so it propagates raw to `SendMessageAsync`'s catch (`CommunicationService.cs:1124-1136`)
   → `SdapProblemException("CHANNEL_SEND_FAILED", 500, detail "Unexpected error: Communication:Acs:Endpoint must be configured to use the ACS identity plane (no live ACS resource is provisioned yet — see task 012).")`.
   `persist-on-send` never ran (:1036), so nothing is written. `AcsBootSafetyTests.AcsIdentityOperation_WithNoEndpointConfigured_ThrowsClearConfigError` pins this throw as expected behaviour.

### 4.2 Configuration evidence that ACME has no endpoint

| Evidence | Source |
|---|---|
| The ACS module deploys only when `deployAcsMessaging` is true; the default is false | `customer.bicep:120, 658` |
| Nothing sets `deployAcsMessaging` (no intake key, handler, script or `.bicepparam`) | S5; `parameters/customer-template.bicepparam` has no ACS entry |
| The BFF app settings that `customer.bicep` writes contain **no** `Communication__Acs__*`, even with the module on | `customer.bicep:769-818` |
| No control-plane handler writes `Communication__Acs__*` (H4b's catalog writes `Communication__ArchiveContainerId` only) | `src/server/services/**` grep; `BulkAppSettings/PerEnvSourceCatalog.cs:123` |
| The template's `Communication` section has no `Acs` key | `src/server/api/Sprk.Bff.Api/appsettings.template.json:471-506` |
| The resource registry has no ACS entry; the demo is now the ACME stamp built by the control plane | `config/environments.json:3`; `config/spaarke-resources.yaml:595-596` |
| ACME run log: "On the DEMO sub, EventGrid and Communication are not registered" (resource providers) | `projects/customer-provisioning-orchestration-r1/notes/t186-acme-run-log.md:78` (L13) |
| Even with the module on, the stamp grants the BFF identity no ACS role | `docs/architecture/SPAARKE-AUTH-ARCHITECTURE.md:873` (Gap M-6); `acs-communication.bicep` has only the dead-letter role (:119) |
| The only place the endpoint was ever set is the dev App Service, by hand. That produced 401 "Denied by the resource provider" until the dev identity got an ACS role | `projects/messaging-communication-app-r3/notes/task-060-notes.md:9-35`; `projects/spaarke-SPA-external-access-platform-r3/notes/task-065-notes.md:91-103` |

So `deployAcsMessaging=true` alone would not fix ACME either: it would also need the endpoint setting, an ACS role for the UAMI, and the
Event Grid `AllowedTopics`. The native sender (022) removes all four needs.

---

## 5. Test classification (ADR-038 §2 KEEP paths, §7 bans, Amendment A3 orphan rule)

"Delete" = orphaned scaffolding whose subject 022/023 deletes (A3 conditions a–f recorded in the PR; KEEP-path files need the evidence plus
code-review). "Move" = guards behaviour that continues without ACS and is re-targeted to the native code (edit or relocate). Counts are
`[Fact]`/`[Theory]` methods.

### 5.1 Per file

| File | Path class | Tests | Classification | Notes |
|---|---|---|---|---|
| `unit/.../Communication/AcsBootSafetyTests.cs` | unit | 3 | **Delete** 3 | Subject `AcsServiceCollectionExtensions` deleted |
| `unit/.../Communication/AcsEventGridIngressServiceTests.cs` | unit | 7 | **Delete** 7 | Route removed → A3(c) requires a `*RouteRetirementTests` regression (`POST /api/communications/acs/eventgrid` → 404) |
| `unit/.../Communication/AcsEventNormalizerTests.cs` | unit | 3 | **Delete** 3 | |
| `unit/.../Communication/AcsIdentityServiceTests.cs` | unit | 5 | **Delete** 5 | |
| `unit/.../Communication/AcsThreadServiceTests.cs` | unit | 11 | **Delete** 11 | |
| `unit/.../Registration/AcsBoundaryProvisioningTests.cs` | unit | 8 | **Delete** 8 | Subject already has no production caller |
| `unit/.../Communication/MessagingIngestorTests.cs` | unit | 4 | **Delete** 4 | Inbound only |
| `unit/.../Communication/IncomingMessagingJobHandlerTests.cs` | unit | 8 | **Delete** 8 | The echo dedupe retires with the echo |
| `unit/.../Membership/MembershipReconcileJobTests.cs` | unit | 7 | **Delete** 7 | |
| `unit/.../Membership/MembershipReconcilerTests.cs` | unit | 7 | **Delete** 7 | The "ACS ⊆ Dataverse" invariant retires with ACS membership |
| `integration/seam/Communication/MessagingSpineSeamTests.cs` | **KEEP (seam)** | 2 | **Delete** 2 (A3 evidence) | The behaviour "a message persists thread-stamped" continues on the send path. 022 adds a native-send seam test as its replacement |
| `unit/.../Communication/MessagingChannelSenderTests.cs` | unit | 4 | **Delete** 3, **Move** 1 | `SendAsync_WithoutSenderParticipant_ThrowsChannelSendFailed` → native sender (if it keeps that guard) |
| `unit/.../Communication/CommunicationServiceMessageSendTests.cs` | unit | 28 | **Delete** 4, **Move** 24 | Delete: `MarksInboundEchoDedupKey`, `SendThenAcsEcho_…`, `SendThenDuplicateAcsEcho_…`, `DoesNotReturnAnyAcsTokenToTheCaller`. Rewrite `DispatchesToMessagingSenderAndPersistsOneRecordWithAcsIds` as "persists one record, no transport ids". The other 23 (thread target, internal-only floor, regarding inheritance, 502 ancestor, `sprk_sentby`, `sprk_inreplyto`, non-fatal resolver/enrichment) guard live behaviour. Candidate relocation: `tests/integration/data-mutation/Communication/` |
| `unit/.../Communication/MessagingChannelRoutingTests.cs` | unit | 3 | **Move** 3 | Dispatcher routing of Message stays; only the constructor changes |
| `unit/.../Communication/CommunicationParticipantIndexerTests.cs` | unit | 10 | **Delete** 2, keep 8 | `MessagingIngestor_*` (2) |
| `unit/domain/Communication/DirectMessageRecipientStampTests.cs` | **KEEP (domain)** | 19 | **Delete** 3 (A3), **Move** 16 | Delete the inbound joins: `InboundJoin_IntoAThreadCreatedByThreadsDirect_…` (:214), `AnUnmappableInboundSender_…` (:402), `AnInboundMessage_IntoARecordThread_…` (:422). A3(d): the Direct-stamp invariant stays tested on the outbound paths. The others swap the ACS transmit double for the native sender |
| `unit/domain/Communication/DirectMessageRecipientStampTests.PairRouting.cs` | **KEEP (domain)** | 22 | **Move** 22 | Pins `CreateNew` for an unrouted Direct send; re-target the comments and composition to the native strategy (§3.5) |
| `integration/data-mutation/Communication/InboundInternalOnlyFlagTests.cs` | **KEEP (data-mutation)** | 34 | **Delete** 7 `MessagingIngestor_*` (A3; d: the floor invariant stays tested on the other two writers), keep 27 | |
| `integration/seam/Communication/ThreadResolverSeamTests.cs` | **KEEP (seam)** | 9 | **Delete** 2 (`…WithExistingAcsThread_JoinsThreadViaChannelRef` :216, the ACS create + channel-ref case :253), keep 7; **add** the native-strategy cases (Skip for an external post, CreateNew otherwise, no channel-ref row) | |
| `integration/seam/Communication/CommunicationWorkspaceReadSeamTests.cs` | **KEEP (seam)** | 7 | **Move** 7 | Its ladder composition uses the real `MessagingThreadKeyStrategy` (:334-393); it continues with the rewritten one |
| `unit/.../Communication/ThreadResolverTests.cs` | unit | 112 | Keep; helper edit | `Request(…, acsThreadId)` helper (:92-99) changes with the property; it uses a stub strategy |
| `integration/contract/Api/ExternalAccess/ExternalMessageSendTests.cs` | **KEEP (contract)** | 57 | Keep; one assertion edit | `:426` asserts `r.AcsThreadId == null` → re-target to the renamed or removed property; `:286` "no chat/ACS send" stays true |
| `unit/.../Membership/ThreadMembershipDerivationServiceTests.cs` | unit | 14 | **Conditional**: 10 `DeriveAuthorizedSet*` tests are orphans **only if** 023 deletes `DeriveAuthorizedSetAsync` (§1.2 E); doubt = keep | |
| `unit/.../Communication/MessagingArchiverTests.cs`, `MessageAttachmentMaterializerTests.cs`; `integration/data-mutation/Communication/SendTimeFieldMappingTests.cs:735`, `PrivateMessageSendTests.cs:246`; `integration/contract/Api/Communication/CommunicationRecordAuthorizationHost.cs:562` | mixed | — | Keep; comment or column-list wording only | The subjects are not ACS |
| `integration/data-mutation/ChildAccessPermission/AccessTableAppOnlyWriterTests.cs:489` | **KEEP (data-mutation)** | — | Keep; re-target the constant | It must still assert that `sprk_communicationchannelref` is refused |
| `src/server/services/Sprk.Provisioning.ControlPlane.Tests/Handlers/H1SubscriptionReadinessHandlerTests.cs:62-69`; `tests/scripts/Prereqs-Recipes.Tests.ps1:193` | provisioning | — | **Move** (edit the expected list) | 024 |

**Totals:** **Delete 86** tests (65 in 11 whole files, plus 21 inside kept files). **Move 73** tests re-targeted to the native code
(1 + 24 + 3 + 16 + 22 + 7), plus helper/assertion edits in `ThreadResolverTests`, `ExternalMessageSendTests` and the two provisioning suites.
**Conditional 10** (derivation). The in-flight task-001 characterization file is classified at 022.

### 5.2 ArchTests that reference ACS files (KEEP, Amendment A1: a fitness function retires only when the owner retires its invariant)

| ArchTest | file:line | What 023/024 must do |
|---|---|---|
| `InboundIngestionDedupeGuardTests` | `:15-31` (`HandlerFile`), `:215-257, :285-309, :334-336, :361` | Retire the **chat-path** dedupe rules (the subject is deleted). **The owner's confirmation of this document is the invariant retirement A1 requires.** The email and upload rules stay |
| `InboundIngestionCreatorsGuardTests` | `:14, :47, :74, :100-101, :192-269, :462, :479, :622-632, :676-683, :741-746` | Remove `MessagingIngestorFile` from the writer set and its rules (same A1 note); the other writers stay |
| `RecordOwnerAssignmentCensusTests` | `:265` (`MessagingIngestor.cs`), `:290-291` (`MessagingThreadKeyStrategy.cs` writes `sprk_communicationchannelref`), `:4419` | Remove the entries (the census ratchet shrinks). If the rewritten strategy writes no row, the `:290` waiver goes |
| `RouteAuthorizationGuardTests.Ledger` | `:219-220` (GovernedFile), `:1906` (PublicRoute), `:3517-3522` (Pending 161) | Remove the rows; add the route-retirement regression (A3 c) |
| `WorkloadPlacementGuardTests` | `:71` (`MembershipReconcileSweepService` baseline) | Remove the baseline entry |
| `CustomerStampKeylessTemplateTests` | `:29` (ACS exclusion), `:133-139` `EventGridDeadLetter_UsesResourceIdentity` (asserts that `customer.json` has ≥ 1 Event Grid subscription) | **024: this test fails once the module is removed.** Retire it with the module (owner's confirmation = A1 retirement) and drop the exclusion comment |
| `KeyCredentialCensusTests` | `:89, :182` | Keep. `:182` is a fixture string (a must-not-fire control), independent of ACS code |

---

## 6. Removal order and hand-offs

### 6.1 Order (each step leaves the system working)

| Step | Task | Content | Gate |
|---|---|---|---|
| 0 | **020** | This assessment | **Owner confirmation (confirmed 2026-12-07)** |
| 1 | **021** | ADR-046 amendment, concise + full (§7), plus `docs/adr/INDEX.md` | Merges **before or with 022** (project CLAUDE.md §2) |
| 2 | **022** native sender | Rewrite `MessagingChannelSender` (no transport; returns no provider ids; `FromAddress` = sender email) and `MessagingThreadKeyStrategy` (§3.5). `SendMessageAsync` then follows the external post's "same pipeline, no send" path: prepare → create → thread step with no channel key → enrichment → index → Direct owner → arrived. Tests: §5.1 "Move" items for the send path + a native-send seam test. The ingest and reconcile code stays registered but is dormant (nothing sends to ACS, so no echoes arrive). **After the dev deploy, Messages stop depending on ACS, and ACME starts working.** BFF hygiene: placement statement, publish-size delta, `/conflict-check` (`CommunicationService.cs` is a hot file); uac-r2 reviews (access) and deploys | 021 merged; owner confirmed |
| 3 | **023** BFF removal | Delete §1.2 A, D, E, F and the dead B/C fields; remove the packages; re-target `ParentLineage.cs:1074` (keep the table refused); route-retirement test; the ArchTest updates in §5.2 (BFF ones); delete or move tests per §5.1; comments (G), client wording, architecture docs; decide on `DeriveAuthorizedSetAsync`. Publish size should drop by about 0.22 MB | 022 deployed to dev and verified |
| 4 | **024** provisioning removal | §1.4 Bicep params/vars/module/outputs, regenerated `customer.json`, deleted `acs-communication.bicep`, `SubscriptionReadinessOptions` (EventGrid + Communication) + H1 tests + Prereqs Pester + `prereqs.yaml` PRQ-S-03, `CustomerStampKeylessTemplateTests`, inventory, naming and prerequisite docs. **customer-provisioning-orchestration-r1 reviews.** It has no code dependency on 023, so it may run in parallel after 021 if the owner prefers | 021 merged; provisioning-r1 review |
| 5 | **031** dev resource | Read-only discovery first. Then delete `spaarke-acs-dev`, its Event Grid system topic and subscription, any dead-letter container it used, the UAMI's ACS role assignment, and the `Communication__Acs__*` settings on `spaarke-bff-dev` (delete, never archive) | 023 deployed to dev; **the owner's go in this project's session** |

### 6.2 Columns retained as history (ADR-046; no migration)

`sprk_communication.sprk_acsmessageid`, `sprk_communication.sprk_acsthreadid`, `systemuser.sprk_communicationuserid`,
`contact.sprk_communicationuserid`, and the table `sprk_communicationchannelref` (`sprk_externalref`, `sprk_channeltype`, `sprk_thread`).
All are **retained as history** with no writer after 022/023. `sprk_communicationchannelref` stays in `ParentLineage.AccessTables`.
The form's binding to `sprk_acsthreadid` is a hand-off for before any future column deletion (§1.5).

### 6.3 Items for customer-provisioning-orchestration-r1 to review (task 024)

1. `infrastructure/bicep/customer.bicep`: `deployAcsMessaging` / `acsDataLocation` / `acsWebhookEndpointUrl` (:120-126), `acsResourceName` (:211),
   `acsDeadLetterContainerName` + `effectiveStorageContainers` (:252, :265), the `acsCommunication` module (:650-672), outputs (:1083-1089), comment (:395-402).
2. `infrastructure/bicep/customer.json`: regenerated (`az bicep build --file customer.bicep --outfile customer.json`); check that no H2a output consumer reads the six `acs*` outputs (none found).
3. `infrastructure/bicep/modules/acs-communication.bicep` deleted; `modules/storage-account.bicep:156` comment.
4. `SubscriptionReadinessOptions.cs:37-40, 76, 78` (remove `Microsoft.EventGrid` and `Microsoft.Communication`; Event Grid has no other user) + `H1SubscriptionReadinessHandlerTests.cs:62-69` + `tests/scripts/Prereqs-Recipes.Tests.ps1:193` + `prereqs.yaml` PRQ-S-03 + `docs/guides/PROVISIONING-PREREQUISITES.md:13-14, 216`.
5. `CustomerStampKeylessTemplateTests.cs:29, 133-139` and `ArmStampKeylessVerifier.cs:11` (the `:63` `EventGrid/topics` rule is generic; keep it or drop it).
6. `docs/architecture/SPAARKE-ENVIRONMENT-RESOURCE-INVENTORY.md:145`, `AZURE-RESOURCE-NAMING-CONVENTION.md:245`, `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md:334`, `ArmDeploymentRunner.cs:40` comment.
7. Existing stamps: none has the module (S5), so there is nothing to tear down outside dev.

### 6.4 Root CLAUDE.md §11: the native sender

The native sender sits behind the existing `ICommunicationChannelSender` seam and extends the `PostToRecordThreadAsync` "same pipeline, no send" path. It adds **no new seam**, interface, endpoint or DI registration.

1. **Existing.** `MessagingChannelSender` is the registered Message `ICommunicationChannelSender` (`CommunicationModule.cs:426`; dispatched by
   `CommunicationChannelDispatcher.ResolveSender`, `:38-41`). `PostToRecordThreadAsync` (`CommunicationService.cs:2340-2445`) already writes a
   Message through the shared filing, owner and thread steps with nothing sent. `SendMessageAsync` (`:952-1138`) already treats a missing
   `ProviderMessageId`/`ProviderThreadId` as "no `sprk_acs*` write, no echo mark" (`:1031-1034, :1053`). `MessagingThreadKeyStrategy`
   (`CommunicationModule.cs:628`) is the Message thread key.
2. **Extension.** Yes: extend in place. Rewrite `MessagingChannelSender.SendAsync` to transmit nothing and return no provider ids. Its
   constructor drops `IAcsIdentityService`, `IAcsThreadService` and `AcsOptions`. Rewrite `MessagingThreadKeyStrategy` per §3.5. No new
   type is needed, because the dispatcher, the persist step and the thread step already handle an id-less result.
3. **Cost of doing nothing.** Every internal Message send returns 500 `CHANNEL_SEND_FAILED` on any stamp without a hand-set ACS endpoint
   (ACME today, §4), and on every environment after ACS Chat retires on 2028-09-30. Removing ACS without this sender makes
   `ResolveSender(Message)` throw 400 `CHANNEL_NOT_SUPPORTED` (`CommunicationChannelDispatcher.cs:62-68`) on every send.

---

## 7. ADR-046 amendment points for task 021 (Path B)

| # | ADR-046 text (`.claude/adr/ADR-046-acs-messaging-channel.md`) | Amendment |
|---|---|---|
| A1 | Header, Context (:3-15): "ACS Chat is the transport" | Status → Amended (r4, Path B). Add the retirement facts (announced 2026-09-23, onboarding limits 2026-10-23, end 2028-09-30; Graph chat rejected: Teams licences, Entra-only, no contacts) and the owner's Q5 (2026-12-07) |
| A2 | Rule 1 (:23) "ACS-as-transport / Dataverse-as-record" | **Spaarke-native**: a Message is sent by persisting it behind the ADR-045 sender seam; there is no external transport. Dataverse is record and channel. ACS threads, reconstructible projections and the transcript-as-transport framing are gone (the `MessagingArchiver` transcript stays channel-neutral) |
| A3 | Rule 3 (:27) `ICommunicationChannelIngestor` seam + Event Grid inbound | The Message channel has no inbound transport; `MessagingIngestor`, the Event Grid ingress and the `IncomingMessaging` job retire. **Decide:** keep the `ICommunicationChannelIngestor` interface with zero implementations, as ADR-045 rule 4's inbound seam for future channels (Teams/SMS, messages-enhancements-r1), or delete it (ADR-010). Recommendation: keep, documented as dormant |
| A4 | Rule 2 (:25) and MUST (:45) server-side ACS token minting | Retired: no ACS identities and no tokens; `sprk_communicationuserid` retained as history |
| A5 | Rule 4 (:29) and MUST (:46) idempotent capture on the ACS message id / echo dedupe | Retired for Message (no echo). Persist-on-send stays (ADR-045 rule 3); `sprk_acsmessageid` retained as history |
| A6 | Rule 5 (:31) the thread↔channel table "R1 populates the ACS ChatThreadId"; "chat uses ACS ChatThreadId" | The thread model stays. Message threads resolve by explicit `ThreadId`, the Direct pair, or the native key strategy (§3.5). `sprk_communicationchannelref` gets no Message rows and is retained as history (and stays an access table) |
| A7 | Rule 6 (:33) and MUST/MUST NOT (:47, :57) "ACS membership is a reconciled projection" | Retired: Dataverse record security is the only access model; the membership reconcile job and sweep are removed. The privacy and privilege rules are unchanged |
| A8 | Rule 7 (:35) retention + per-customer ACS resource (ADR-027) | Retired: there is no per-customer ACS resource; provisioning drops the module and the `Microsoft.Communication`/`Microsoft.EventGrid` readiness entries |
| A9 | MUST NOT (:56) "live upgrade uses headless `@azure/communication-chat`" | Replace: a future live channel (typing, read receipts) uses Azure Web PubSub / SignalR or the notification spine, under its own ADR. No ACS SDK |
| A10 | Consequences / Related (:63-90) | Update the cost/risk (ACS identity plane, Event Grid ingress → removed), ADR-028 (no ACS credential surface), ADR-004/036/052 (`IncomingMessaging` and `MembershipReconcile` jobs and the sweep baseline retired), ADR-027, ADR-029 (publish size −0.22 MB) |
| A11 | Kept unchanged | "MUST persist every message as `sprk_communication`"; "MUST NOT capture native Teams chat"; MUST NOT use Activities; the regarding family; enrichment best-effort; the ADR-026 Path-A tension |
| A12 | Cross-docs | `docs/adr/ADR-046-…md` (full: revision log), `docs/adr/INDEX.md:56,135`, and `communication-intelligence-architecture.md` §9 (rewritten in 023) |

ADR-045 needs no amendment: the native sender is a sender behind its seam (rule 4).

---

## 8. Defects and doc errors found (for the main session to file)

| # | Defect | Failure scenario | Fix owner |
|---|---|---|---|
| **D1** | **Message send fails on every stamp without a hand-set ACS endpoint (ACME).** `MessagingChannelSender.cs:66` → `AcsServiceCollectionExtensions.cs:37-42` throws → `CommunicationService.cs:1124-1136` returns 500 | An ACME user opens a conversation in the Console, types a reply and clicks Send. The BFF answers 500 `CHANNEL_SEND_FAILED`, nothing is saved, and the composer shows an error. Every internal Message send on ACME fails the same way | Fixed by 022; file a bug linked to #3885 so ACME users have a record of it |
| **D2** | **Raw exception text in ProblemDetails.** `CommunicationService.cs:1134` (`$"Unexpected error: {ex.Message}"`) and `MessagingChannelSender.cs:105, 123` put exception messages in `detail`, which the BFF rules forbid (`src/server/api/Sprk.Bff.Api/CLAUDE.md` "never raw exception text") | On ACME the response reveals the config key name and "no live ACS resource is provisioned yet — see task 012". On dev in July it revealed "Denied by the resource provider. Status: 401" (`messaging-communication-app-r3/notes/task-060-notes.md:9`). The `CommunicationService.cs:1124-1136` catch **survives** ACS removal, so any other unexpected fault in a Message send will leak its text too | File; can ride 022 (the same method) |
| D3 | Doc drift: `IThreadResolver.cs:366-368`, `IThreadKeyStrategy.cs:34-35, 45` say a Message with no ACS id "is a no-op / creates nothing", but `ThreadResolver.cs:179-187` falls to the ladder. `MessagingThreadKeyStrategy.cs:30` says outbound has no ACS id, but it always has one (`MessagingChannelSender.cs:72-84`). `CommunicationService.cs:924` makes the same claim on the email path | A reader concludes an external post would be left unthreaded, or that outbound relies on the echo | 022/023 (the files are rewritten) |
| D4 | `docs/guides/COMMUNICATION-DEPLOYMENT-GUIDE.md` never mentions `Communication:Acs:Endpoint`, the ACS role or `EventGridIngress:AllowedTopics`, and neither does `appsettings.template.json:471-506`. That is how D1 went unnoticed | — | Moot after 023; note it in the 023 PR |
| D5 | The CommunicationTimeline manifest says to bind `sprk_name` (`ControlManifest.Input.xml:17`), but the Message form binds `sprk_acsthreadid` (form `:450-476`), next to a visible "ACS Thread Id" field | After 022 the field is always blank on new messages (cosmetic). Deleting the column later would break the form | Hand-off §1.5 (solution change, owner import) |
| D6 | `docs`/reuse-scan figure "55 test files" counts 19 HMAC false positives (§1.3); design.md §12.2's "38" undercounts by the 8 files of §1.2 | Planning only | This document supersedes both |

Minor, not filed (retires with 023): `Lazy<T>` in its default mode caches the factory's exception (`AcsServiceCollectionExtensions.cs:52-53, 98`),
so a process whose first ACS call failed keeps failing until it restarts, even after the endpoint is set.
