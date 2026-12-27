# Task 043: email Return (FR-20), design notes

Worktree `C:\code_files\wt-intake-043`, branch `work/intake-043-email-return`, from master 91e4733d8b.

1. New `EmailReturn : IntakeDoorReturnBase`, channel Email, one `AddScoped<IIntakeDoorReturn, EmailReturn>` line in `JobProcessingModule`. Copy the marker rules of `FrontDoorReturn.PostMessageOnceAsync`: marker before the send, taken back only when the email provably did not go out, kept and held when the outcome is unknown.
2. Order: marker present -> Returned. Door switch off -> held, nothing released or sent. Resolve requester, attorney, parent message, mailbox and total size (35 MB) BEFORE the release, so a hold releases nothing. Then `ReleaseOutputsAsync`. Then marker, send.
3. The switch is `IntakePipeline:Doors:Email` (as built in 040), not the POML's `Intake:Doors:Email:Enabled`.
4. Attachments are the approved versions. `SendAsync` attaches the newest version today; the pinned read exists for the post-send job (`DownloadAndBuildAttachmentsAsync(pinned:)`, version id and drive item id per document). Add one server-only, `JsonIgnore` option on `SendCommunicationRequest` that passes pins; the 35 MB cap must still apply to it.
5. Reply: `InReplyToMessageId` with `ReplyParentSetByServer = true`, `SendMode.SharedMailbox`, `httpContext: null`. Take recipient, mailbox and thread parent as `IntakeStatusNotifier` does; share, do not copy.
6. Outputs: only `NdaIntakeHarness.ReturnRoles`, every subject, through the base class. Never the internal redline.
7. The change to `CommunicationService` goes to uac-r2 with the diff.
