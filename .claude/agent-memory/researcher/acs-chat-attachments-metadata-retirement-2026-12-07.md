---
name: acs-chat-attachments-metadata-retirement-2026-12-07
description: ACS Chat file attachments for ACS-only threads (none native; metadata pointer pattern), message metadata limits/edit/Event Grid, UI Library fileSharingMetadata format, and ACS Chat RETIREMENT 2028-09-30 (announced Sept 2026).
metadata:
  type: project
---

# ACS Chat attachments + metadata + retirement (2026-12-07)

**Question**: How to carry SPE-stored file attachments on ACS-only chat messages (Spaarke messaging, ADR-046).

**Findings**
- **No native ACS-only attachments.** `ChatMessageContent.Attachments` (`ChatAttachment` id/name/url/previewUrl, type image|file) is RECEIVE-only and Teams-interop-only: .NET 1.2.0 (2023-12) inline images from Teams, 1.3.0 (2024-04) `file` from Teams. .NET `SendChatMessageOptions` has NO attachments property. Latest GA `Azure.Communication.Chat` = **1.4.0 (2025-06-17)**; REST api 2025-03-15.
- **Metadata**: `IDictionary<string,string>` (string values only). No documented per-key/size limit for MESSAGE metadata (participant metadata = 1 KB documented); only bound = 28 KB message size. Returned on GetMessage/ListMessages and in Event Grid `ChatMessageReceived`/`ReceivedInThread`/`Edited*` `data.metadata`. Editable via UpdateMessage (PATCH merge-patch+json, `metadata` field) — sender-only (only sender can edit/delete).
- **UI Library pattern**: key `fileSharingMetadata`, value = `JSON.stringify(AttachmentMetadata[])` with `{id, name, url}`; parsed in `messageThreadSelector.extractAttachmentMetadata`. Feature is `@beta`/`file-sharing-acs` conditional compile; Learn tutorial marked preview and puts download URL (public blob / SAS) in metadata. UI lib SendBox allows empty text when an attachment exists.
- **Event Grid**: no `attachments` field in any chat event schema; inbound only gets `messageBody` + `metadata`.
- **RETIREMENT**: ACS Chat, Chat Teams interop, Web/Mobile UI Library all RETIRED **2028-09-30** (announced Sept 2026; guide ms.date 2026-08-18, updated 2026-11-20). From **2026-10-23** onboarding limits begin; "additional measures to limit expansion ... at any time". Microsoft alternative = Graph Chat (Teams licence, Entra identities) or Infobip. Repo had no mention as of 2026-12-07.
- Removed participants can still read prior message history -> anything in metadata (URLs/SAS) stays visible to ex-members.

**Sources**
- learn.microsoft.com/azure/communication-services/acs-retirement-and-breaking-changes-guide
- learn.microsoft.com/rest/api/communication/chat/chat-thread/{send,get,update}-chat-message (2025-03-15)
- learn.microsoft.com/azure/event-grid/communication-services-chat-events (updated 2026-11-26)
- learn.microsoft.com/azure/communication-services/tutorials/file-sharing-tutorial-acs-chat
- learn.microsoft.com/azure/communication-services/concepts/chat/concepts ; concepts/service-limits
- github Azure/azure-sdk-for-net sdk/communication/Azure.Communication.Chat CHANGELOG + SendChatMessageOptions.cs
- github Azure/communication-ui-library chat-component-bindings createHandlers.ts, messageThreadSelector.ts; acs-ui-common common.ts

**Open questions**
- Empty-string `content` + metadata-only send: REST marks content required; UI lib sends "" with attachments -> likely accepted, unverified (spike).
- Whether Microsoft will block NEW ACS resources for chat (affects ADR-046 per-customer ACS resource provisioning).

Related: [[acs-chat-integration-2026-07-16]]
