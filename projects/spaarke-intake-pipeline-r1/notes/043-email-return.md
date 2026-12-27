# Task 043: email Return (FR-20), design notes

Worktree `C:\code_files\wt-intake-043`, branch `work/intake-043-email-return`, from master 91e4733d8b.

1. New `EmailReturn : IntakeDoorReturnBase`, channel Email, one `AddScoped<IIntakeDoorReturn, EmailReturn>` line in `JobProcessingModule`. Copy the marker rules of `FrontDoorReturn.PostMessageOnceAsync`: marker before the send, taken back only when the email provably did not go out, kept and held when the outcome is unknown.
2. Order: marker present -> its state decides (below). Door switch off -> held, nothing released or sent. Resolve requester, attorney, parent message, mailbox, the approved files, total size (35 MB), the outputs' levels and the filing BEFORE the release, so a hold releases nothing. Then `ReleaseOutputsAsync`. Then marker, send.
3. The switch is `IntakePipeline:Doors:Email` (as built in 040), not the POML's `Intake:Doors:Email:Enabled`.
4. Attachments are the approved versions. `SendAsync` attaches the newest version today; the pinned read exists for the post-send job (`DownloadAndBuildAttachmentsAsync(pinned:)`, version id and drive item id per document). Add one server-only, `JsonIgnore` option on `SendCommunicationRequest` that passes pins; the 35 MB cap must still apply to it.
5. Reply: `InReplyToMessageId` with `ReplyParentSetByServer = true`, `SendMode.SharedMailbox`, `httpContext: null`. Take recipient, mailbox and thread parent by the rules of `IntakeStatusNotifier`; share, do not copy. The return's parent is also a received email (below).
6. Outputs: only `NdaIntakeHarness.ReturnRoles`, every subject, through the base class. Never the internal redline.
7. The change to `CommunicationService` goes to uac-r2 with the diff.

## What was built

- `EmailReturn` (channel Email): marker, door switch, addressing, release, then one app-only threaded reply to the requester, Cc the attorney who approved, with the approved versions.
- `SendCommunicationRequest.PinnedAttachments` (server-only): the send reads exactly those versions and holds the 35 MB total on the bytes read.
- `IntakeRequesterThread`: the recipient, mailbox and thread-parent rules, shared with the status emails.
- The marker's value is the state of the send: `intake-return-email:{runId}` (started), `...:sent`, `...:unknown:{re-drive count}`. Started on entry: the run is held as unknown for the first time. Sent on entry: Returned. Unknown on entry: Returned only when the run's re-drive count is higher than the one recorded (an administrator re-drove it since); a retry or a redelivery holds it again. Nothing is sent in any of these.
- The unknown state is stored in the same write as its hold (`IntakeDoorReturnOutcome.Held` carries the marker, `IntakeRunJobHandler.HoldAsync` applies it). When that write fails, the marker is still started, so the next delivery or re-drive holds the run with the right text first, and only a re-drive after that closes it. When the re-drive count cannot be read, the run is held and the marker stays started.
- The hold for an unknown outcome (`email_outcome_unknown`, this door's own code) tells the administrator to check the mailbox's Sent Items first, and that a re-drive closes the run without sending.
- On the Email channel the Returned stage change sends no status email; the return email says it.

## The filing is checked again before the return

The records the request is filed under are checked again before the return: on every attempt that can send, a re-drive after `message_not_sent` included, and last before the first write. An attempt that finds the marker never sends, so it does not ask. Any hold here releases nothing, sends nothing and writes no marker. All of them hold with `intake.return_message_failed` and one closed sub-code:

| Question | No | Cannot be told |
|---|---|---|
| Are the run's email, the email that started the request and the request under no secure record, and not restricted themselves or through a record above them? | `filing_not_ordinary` | `filing_unknown` |
| Does every output have the ordinary level (Standard) after the release, whether the release is planned or was done earlier? | `output_kept_restricted` | (the release plan holds) |
| Does no No Access entry keep the requester, or an organization the requester belongs to, from the request or a record above it? | `requester_no_access` | `requester_access_unknown` |

- Emails: the door's own question (`IntakeMailboxStep.AreOrdinaryAsync`), over the same emails as the waiting run's question. An email filed on exactly this request is ordinary by that link, because the request is asked itself. The run's email comes from the run's correlation id; a run whose email cannot be told is `filing_unknown`.
- Request: the container rules (`RecordContainerResolver`), then the lineage walk (`ParentLineageWalk`) over the links those rules follow for a request, the filing lookups of a work assignment and a project's regarding pair. Every record on the way is ranked (`InheritedAccessPermission.RanksAsRestricted`).
- A request that has ended (`IntakeRunStore.HasEnded`: closed, returned or inactive) holds with `request_ended`, asked first; its stage is not written. The normal path does not see it: the approval is conditional on Awaiting approval, Returned is written only after the return, a reply starts no run on an ended request, and another run becomes the request's current one only when the run before it is finished.
- No Access: `IAccessibleRecordSetService.CheckGranteeNoAccessAsync`, once for the request and once for each record above it. An entry that names a record is answered for every table. An entry that names an organization as its object is answered for matters, projects and work assignments, the tables whose organization links the check reads.

## The approval is for these files and this recipient

The approval write stores two short values on the run (`IntakeApprovalFingerprint`, the first 128 bits of a SHA-256, base64url), and the return compares them with the rows as they are then:

| State property | Over | Checked by | Different | Not stored |
|---|---|---|---|---|
| `af` (`ApprovedFiles`) | every approved document: document id, drive id, item id, in document id order | every door (`IntakeDoorReturnBase`) | `intake.return_release_failed`, `output_location_changed` | Front Door and Console: not compared. Email: held, `approved_files_unknown` |
| `ar` (`ApprovedRecipient`), Email requests only | the requester contact's id and its `emailaddress1`, trimmed, without regard to case | the email door | `requester_changed` | held, `requester_changed` |

- The locations are read in the pass that captures the versions. A document whose location cannot be read refuses the approval, as an unreadable version does.
- The comparison covers every approved document, so also the internal redline, which is not returned. An approved document that names no file any more is a different one; one whose row cannot be read holds with `output_unreadable`.
- The email's pins and sizes are of the locations that were compared; the rows are not read again for them.
- The address itself is never stored. A requester that cannot be read at the approval does not stop the approval; nothing is stored and the return holds.
- The return replies only to a received email: incoming, and not from the intake mailbox itself. The status emails keep their rule.
- An inactive requester holds with `requester_unavailable`, an inactive approver with `attorney_unavailable`.
- State size: the three-subject worst case with both values is 9 581 characters, under the pin of 9 600.

## The approver

The approval write stores the approving contact on the run (`ApprovedByContactId`), and the return names and copies that contact, whoever the request is assigned to later. A run approved before the contact was stored holds with `attorney_unavailable`; a re-drive does not change that.

## Component justification

- `IntakeMailboxStep.ReadOrdinaryFilingAsync`. Existing: `MayStillRunAsync` asks about the emails. Extension: it also stops for an ended request, folds "cannot be told" into "no" and does not ask about the request row, so the shared parts are called and the request is added beside them. Without it, the return cannot check the filing again.
- `IntakeApprovalFingerprint`, `IntakeRunState.ApprovedFiles` and `ApprovedRecipient`. Existing: `ApprovedVersions` names a version, not the file or the recipient. Extension: the locations in clear do not fit the state's size. Without them, the return cannot tell that a file or the recipient is not the approved one.
- `IntakeDoorReturnOutcome.Marker`. Existing: the door's own marker write. Extension: that write and the hold are two. Without it, a run can be marked unknown with no hold that says so.
- `IntakeRunState.ApprovedByContactId`. Existing: the request's claimer. Extension: the claimer can change after the approval. Without it, the email can name an attorney who did not approve.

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
- To is the `sprk_requestedby` contact as approved; Cc is the contact who approved.
- The marker is the run's own state (fenced write), with the send's state as its value.
- Added a server-only send option, so the attachments are the approved versions.
- Extra holds before the release: an output over 3 MB, an output that is not at the ordinary level, a file or recipient that is not the approved one, a request that has ended, the filing, and the requester's No Access entries.
- An administrator's re-drive after an unknown outcome returns the run without sending.
- No Returned status email on the Email channel.

## Before the door is switched on

- When the outcome of the send is unknown, or something fails before the send without a typed code (the marker cannot tell the two apart), a re-drive closes the run without sending. An administrator checks the mailbox's Sent Items and, when the email is not there, sends the documents by hand.
- A requester or an address changed after the approval needs a manual return. The code allows no new approval: a recorded approval is not written again and cannot be rejected, and a new run cannot become the request's current one while this run is held. Only when the approved requester and address are put back does a re-drive return the run.
- A run approved before the files, the recipient and the approver were stored is held for the same reason, and is returned by hand.
- The intake mailbox must be the default approved sender; otherwise the return holds with `thread_parent_unavailable`.
- A file over 3 MB holds the run, because a threaded reply attaches only smaller files. FR-20 names 35 MB in total; a larger file needs a Graph upload session (owner decides).
