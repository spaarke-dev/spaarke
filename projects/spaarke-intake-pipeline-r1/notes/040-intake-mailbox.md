# Task 040: intake mailbox (email door), working notes

Status 2026-12-26: reading done, no code yet. Worktree `C:\code_files\wt-intake-040`, branch `work/intake-040-mailbox` (from master a3c96ea498).

## Settled

1. **Own copies.** The request gets its own copy of each stored attachment, filed on the request only. The filed email and its documents are not changed. Reason: `NdaIntakeHarness` accepts a draft linked to this request and to nothing else.
2. **Secure filing.** If the email's files are in any container but the ordinary fallback one, nothing is copied out: no request, administrators are alerted.
3. **Ids.** Deterministic: request id from the message, run pass key per communication, document ids from (request, attachment). The create is the claim.
4. **Type.** The mailbox's default type. No subjects are seeded for a type with a classifier (NDA); Classify picks them. A type without a classifier (docketing) gets its readable attachments named as subjects by the door.
5. **Switch.** `IntakePipeline:Doors:Email`, default OFF. `Email` must be ADDED to `IntakePipelineOptions.DoorsOffUnlessEnabled`; today it is missing, so the door would default to on. This replaces the POML's `Intake:Doors:Email:Enabled`.
6. **Place in the processor.** Inside `IncomingCommunicationProcessor.CompleteAsync`, before `run.MarkAsync(InboundRun.Finished)`, which stays the last write.
7. **Link.** `sprk_regardingcommunication` on the request is a FOLLOWED link in `RecordContainerResolver` (the `sprk_servicerequest` entry, about line 2495): the email's own filing then decides the request's container. Still to prove with a test: an unfiled email gives `ResolvedFallback`.

8. **Owner of the request.** Ask `IRecordOwnershipResolver` with the mailbox as the only parent (`TargetEntityLogicalName = "sprk_communicationaccount"`, `TargetRecordId = account.Id`). `ReadParentAsync` is generic: it reads the mailbox's owning business unit, and the default team of that unit owns the request. An unreadable mailbox is refused. uac-r2 reviews. The owner of the mailbox record therefore decides who sees its requests: say so in the admin guide.
9. **Link and replies.** Set `sprk_regardingcommunication` on the request; do NOT stamp `sprk_regardingservicerequest` on the filed email (it would hold the email's own files, see Open). `RecordContainerResolver` already drops an exact back-reference. A reply finds its request through the communications on its thread: the request whose `sprk_regardingcommunication` is one of them, or a communication on the thread already filed to an Email-channel request.
10. **Status email threading.** `IntakeStatusNotifier` finds its thread parent by `sprk_regardingservicerequest`; add a fallback to the request's `sprk_regardingcommunication`.

## Deploy order risk

`CommunicationAccountService` passes `ReceiveEnabledSelect` straight into a Dataverse column set. A column that does not exist makes that read fail, and that read is what all inbound mail uses. So the two new columns must not go into `ReceiveEnabledSelect` unless they are on the environment first. Preferred: read them in a separate query, only when the door is on, and treat a failure as "not an intake mailbox" plus a Warning. Test it.

## Open

- **Replies, second run.** `MakeCurrentRunAsync` and `WriteRequestStageAsync(makeCurrentRun)` only let a run become current when the current one is gone or terminal; `OpenRequestAsync` answers `Elsewhere` for a request past Submitted. So a reply while a run waits for approval needs its own rule (start and stay not current, or wait).
- **Replies to our status emails: their files.** `ThreadContinuityRung` copies the parent's filing, so a reply to a status email (filed to the request) gets `sprk_regardingservicerequest`. `RecordContainerResolver` HOLDS a row filed under a service request (released only for a matching sole matter), so that reply's own attachments may be refused storage. PROVE WITH A TEST FIRST. If so, copy the reply's attachments to the request from the message bytes, not from stored documents.
- **No thread.** Step 4.6 returns null on failure. A reply must then not become a new request silently.
- **Loops.** Mail this server sent (`verifiedServerSend`) never creates a request. A case-insensitive search of `Services/Communication` finds NO handling of automatic replies (`Auto-Submitted`, out of office). Risk: our status email -> the requester's automatic reply on the thread -> a new run -> another status email. The step must read the message headers and start nothing for an automatic reply or a bounce (still filed), and the cap must count reply runs too. Needs a test.
- **Cap.** `Intake:Email:PerSenderDailyCap` (20, from 00:00 UTC). No sender column was found on the request; candidate: count Email-channel requests through their communication's sender.
- **Requester.** `ICommunicationDataverseService.QueryContactByEmailAsync` exists. Unknown senders have no contact, so the status email has no recipient.
- **Missing or refused files.** Proposed: start only when storage is complete or on the last delivery, and send an incomplete email to manual triage. Needs a triage code or seed field, and the processor does not know the last delivery (`IncomingCommunicationJobHandler` does). Owner confirms; report it.
- **Known rows without a marker.** `RunAsync` returns early for them, so intake accounts need their own request/run check there.
- **Second mailbox.** An email first captured by an ordinary mailbox is only merged when it reaches the intake mailbox. Decide what happens.

## Reuse of the Console submit

`IntakeRequestSubmitService.SubmitAsync` is bound to one caller and one file (`ActingUserQuestion`, `HasOtherDocumentAsync`, `IsRunOf` with one subject, a typed NDA seeds the file as the asserted subject). Its order is the model: read or create the request, container must be `ResolvedFallback`, copy each document (`EnsureDocumentAsync`), `OpenRequestAsync`, `CreateAndSendAsync`. `UnfiledOwnership` has no value for a mailbox: `ActingUserTeam` needs a user, `KeepCreator` is for communications only.

## Guards and tests to touch

`RecordOwnerAssignmentCensusTests` (entries for `IntakeRequestSubmitService.cs` are the model), `SpeWriteSinkContainerProvenanceGuardTests`, `ADR013_PostUploadIndexingEnqueuerGuardTests`, `OfficeDocumentSaveGuardTests`, and the Allowed list of `NoThirdDurableHostGuardTests` (consolidation-r1 reviews that diff). Test beds: `Communication/InboundMailWorld.cs`, `Intake/IntakeSubmitTestWorld.cs`. Schema script model: `scripts/Add-BindingContextTypeTagsColumn.ps1`.
