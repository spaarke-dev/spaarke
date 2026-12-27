# Task 043: email Return (FR-20), design notes

Worktree `C:\code_files\wt-intake-043`, branch `work/intake-043-email-return`, from master 91e4733d8b.

1. New `EmailReturn : IntakeDoorReturnBase`, channel Email, one `AddScoped<IIntakeDoorReturn, EmailReturn>` line in `JobProcessingModule`. Copy the marker rules of `FrontDoorReturn.PostMessageOnceAsync`: marker before the send, taken back only when the email provably did not go out, kept and held when the outcome is unknown.
2. Order: marker present -> Returned. Door switch off -> held, nothing released or sent. Resolve requester, attorney, parent message, mailbox and total size (35 MB) BEFORE the release, so a hold releases nothing. Then `ReleaseOutputsAsync`. Then marker, send.
3. The switch is `IntakePipeline:Doors:Email` (as built in 040), not the POML's `Intake:Doors:Email:Enabled`.
4. Attachments are the approved versions. `SendAsync` attaches the newest version today; the pinned read exists for the post-send job (`DownloadAndBuildAttachmentsAsync(pinned:)`, version id and drive item id per document). Add one server-only, `JsonIgnore` option on `SendCommunicationRequest` that passes pins; the 35 MB cap must still apply to it.
5. Reply: `InReplyToMessageId` with `ReplyParentSetByServer = true`, `SendMode.SharedMailbox`, `httpContext: null`. Take recipient, mailbox and thread parent as `IntakeStatusNotifier` does; share, do not copy.
6. Outputs: only `NdaIntakeHarness.ReturnRoles`, every subject, through the base class. Never the internal redline.
7. The change to `CommunicationService` goes to uac-r2 with the diff.

## What was built

- `EmailReturn` (channel Email): marker, door switch, addressing, release, then one app-only threaded reply to the requester, Cc the approving attorney (the request's claimer), with the approved versions.
- `SendCommunicationRequest.PinnedAttachments` (server-only): the send reads exactly those versions and holds the 35 MB total on the bytes read.
- `IntakeRequesterThread`: the recipient, mailbox and thread-parent rules, shared with the status emails.
- The marker's value is the state of the send: `intake-return-email:{runId}` (started), `...:sent`, `...:unknown:{re-drive count}`. Started on entry: the run is marked unknown and held. Sent on entry: Returned. Unknown on entry: Returned only when the run's re-drive count is higher than the one recorded (an administrator re-drove it since); a retry or a redelivery holds it again. Nothing is sent in any of these.
- On the Email channel the Returned stage change sends no status email; the return email says it.

## Refusals raised before the send

"Before the send" means before the channel's send request. A code takes the marker back and holds with `message_not_sent` when every throw of it on this send (shared mailbox, threaded reply, pinned attachments, filed on the request) is before that request. `CS` = `CommunicationService.cs`, `ECS` = `EmailChannelSender.cs`; lines as of this task.

Shared rule (`EbillingNotificationJobHandler.SendProvablyDidNotGoOut`):

| Code | Thrown at |
|---|---|
| `VALIDATION_ERROR` | CS:4039, 4052, 4065 |
| `INVALID_SENDER`, `NO_DEFAULT_SENDER` | CS:2995 |
| `DAILY_SEND_LIMIT_REACHED` | CS:3026 |
| `CORE_ANCESTOR_DERIVATION_FAILED` | CS:4323 |
| `GRAPH_SEND_FAILED` with `sendOutcome` = `NotSent` only | ECS:464, 475 |

`EmailReturn.PreSendRefusalCodes`:

| Code | Thrown at |
|---|---|
| `ATTACHMENT_LIMIT_EXCEEDED` | CS:5975, 6066, 6306 |
| `ATTACHMENT_LOOKUP_FAILED` | CS:6113 |
| `ATTACHMENT_NOT_FOUND` | CS:6129, 6224 |
| `ATTACHMENT_MISSING_SPE_REF` | CS:6146 |
| `ATTACHMENT_DOWNLOAD_FAILED` | CS:6208, 7133 |
| `ATTACHMENT_VERSION_UNAVAILABLE` | CS:7065 (from CS:6190, 7110, 7123) |
| `document_storage_unverified` | CS:6167 |
| `spe_container_not_owned` | `SpeContainerOwnershipGuard.cs:150` (pinned read) |
| `record_owner_parent_unresolved`, `_parent_undetermined`, `_secure_parent_not_isolated`, `_secure_team_unresolved`, `_secure_bu_ambiguous`, `_no_default_team`, `_acting_user_unresolved`, `_no_source`, `_restricted_content_team_unresolved`, `_ip_owner_team_unresolved` | CS:3987 |
| `sdap.communication.reply_parent_not_found` | ECS:421 (from ECS:296, 325) |
| `sdap.communication.reply_attachment_too_large` | ECS:282 |

Also on `SendAsync`, and not reachable for this request: the server-send codes (CS:2943, 3958, 5822, 5838), the Message and send-as-user codes (including CS:3978), `ATTACHMENT_TOO_LARGE` and `ATTACHMENT_TYPE_NOT_ALLOWED` (CS:6248-6288, caps the email send does not set), the unpinned download (CS:6358, 6374), the reply-parent access check (CS:1756), `reply_system_mail_unsupported` (ECS:271) and `CHANNEL_NOT_SUPPORTED`. `GRAPH_SEND_FAILED` with no outcome (CS:3377) is never a proof.

The post-send steps of this send catch their own failures, so none of these codes reaches the caller after the send.

## Deviations from the POML

- The door switch is `IntakePipeline:Doors:Email`.
- `InReplyToMessageId` is the Internet-Message-Id chosen by the status emails' parent rules, not a Graph message id.
- To is the `sprk_requestedby` contact; Cc is the request's claimer contact.
- The marker is the run's own state (fenced write), with the send's state as its value.
- Added a server-only send option, so the attachments are the approved versions.
- Extra holds before the release: an output over 3 MB, and an output a person kept restricted.
- An administrator's re-drive after an unknown outcome returns the run without sending.
- No Returned status email on the Email channel.

## Before the door is switched on

- The intake mailbox must be the default approved sender; otherwise the return holds with `thread_parent_unavailable`.
- A file over 3 MB holds the run, because a threaded reply attaches only smaller files. FR-20 names 35 MB in total; a larger file needs a Graph upload session (owner decides).
