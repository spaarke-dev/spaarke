# Reuse scan — messaging-communication-app-r4 (design-to-spec Step 3, 2026-12-07)

Searches run on origin/master `7639101098`; results feed the spec's §11 table.

| Capability needed | Searches | Existing component (reused) |
|---|---|---|
| Local file gate (size, MIME) | `validateLocalAttachmentFile`, `ALLOWED_ATTACHMENT_MIME_TYPES`, `ATTACHMENT_MAX_FILE_BYTES` | `Spaarke.UI.Components/.../EmailComposer/EmailComposer.reducer.ts:58,80` |
| Attachment picker (local + documents) | `AttachmentList`, `onUploadLocalAttachment`, `IUploadedLocalAttachment` | `EmailComposer/AttachmentList.tsx`, `EmailComposer.types.ts:576`; host factory `services/createXrmEmailComposeHandlers.ts:342` (`PUT /api/obo/me/files/{path}` → `sprk_document` → `attachDocumentFile`) |
| Discard a temporary upload | `uploadDiscard`, `discardUpload` | `EmailComposer/uploadDiscard.ts`, used at `EmailComposer.tsx:850` |
| Authorize named attachment documents | `AuthorizeSendBodyAsync`, `CanReadDocumentsAsync` | `Api/Filters/CommunicationRecordAuthorizationFilter.cs:775-803` (already runs on Message sends) |
| Read source bytes with pointer + container check | `DownloadAndBuildAttachmentsAsync`, `IsDocumentPointerContainerAllowedAsync` | `Services/Communication/CommunicationService.cs:5095` (email); extracted and shared |
| Write message attachment rows into SPE | `MessageAttachmentMaterializer`, `sprk_communicationattachment` | `Services/Communication/MessageAttachmentMaterializer.cs:142` (no production caller yet); email twin `CreateAttachmentRecordsAsync` :4410 |
| Grant Direct participants on attachment rows | `ReadDirectContentRowsAsync`, `sprk_relatedcommunication` | `Services/Communication/Access/DirectThreadAccessService.cs:340-343, 618` |
| Return attachments on thread read | `LoadAttachmentsAsync`, `ThreadAttachmentRef` | `Services/Communication/CommunicationThreadReadService.cs:1938` (no type filter) |
| Attachment chips + open callback | `MessageAttachments`, `onOpenAttachment` | `CommunicationTimeline/subcomponents/MessageAttachments.tsx`; threaded through `ConversationView` → `MessageBubble` |
| Open/preview/download | `useAttachmentPreview`, `RichFilePreviewDialog`, `preview-url` | `Spaarke.Communication.Components/.../AttachmentPreview/useAttachmentPreview.ts`; used by `CommunicationAttachmentsApp.tsx`, `EmailReadingAttachments.tsx` |
| A message write with no external transport | `PostToRecordThreadAsync`, "no ACS" | `CommunicationService.cs:2340` (external posts: "same pipeline, no send") |
| Host wiring of open in conversation hosts | `onOpenAttachment` in hosts | **none found** in `CommunicationsWorkspaceWidget`, PCF `CommunicationConversationPanel`, `sprk_communicationconversationpage` (gap this project closes) |
| ACS footprint (for removal) | `Azure.Communication`, `\bAcs[A-Z]` in `src/server`; `acs` in `tests` | 38 BFF source files, 55 test files, 2 packages (`Sprk.Bff.Api.csproj:101-113`), `infrastructure/bicep/modules/acs-communication.bicep` (behind `deployAcsMessaging`, default false) |
