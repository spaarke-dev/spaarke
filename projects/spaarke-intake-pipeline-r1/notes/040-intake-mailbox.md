# Task 040: intake mailbox (email door), working notes

Status 2026-12-26: built, tested and reviewed on `work/intake-040-mailbox` (`C:\code_files\wt-intake-040`). Review rounds: `040-review-findings.md`.

## Rules as built (these win over the older items below)

- **Reply.** A reply joins a request only through the message ids it answers (In-Reply-To, References): an email we received that started a request or a run of it, or an email we sent that names the request. Never by thread, by a quoted number or by its own filing. No known request answered: a new request. The answered email's request half made, or the answered email filed less than 14 minutes ago without one: retry (14 minutes is less than the job's 15-minute retry window, so the last delivery goes on).
- **Limits.** Received more than 3 days ago: filed only, unless the door failed on the email while it was fresh (marker, 14 days). More than 20 files: filed only, administrators told. 20 runs per sender per UTC day.
- **Container.** Under a secure record: final, nothing copied, administrators told. Any other refusal of the container rule: retry, then dead-letter with the same "create it by hand" alert. One such alert per sender per day, or always when files are missing.
- **Owed door.** A filed email of which no run state is known any more is offered to the door once more, at an intake mailbox only.
- **Known limits:** a small overshoot of the cap under concurrency; a held reply waits for a manual re-drive; the door switched on before the column script dead-letters mail (still filed); a reply processed before the email it answers is filed, or while that email keeps failing beyond the retry window, gets its own request; an email that failed before it was filed and is resubmitted after 3 days is only filed.
- **Owner to decide before the door goes on:** which senders a mailbox accepts and whether it needs a total daily cap (the sender's address is not a sign-in), and whether a reply from someone other than the original correspondents may add files.

## Design record (written before the reviews; superseded where it differs from the rules above)

1. **Own copies, from the message.** The request gets its own copy of each file attachment, read from the Graph message (`mail.Message.Attachments`), NOT from stored attachment documents. Those exist only when the mailbox has `AutoCreateRecords` on (`StoreFilesAsync`, `shouldProcessAttachments`), and a reply's own files may be held. Use the inbound filter (`IsFilteredAsync` / `IEmailAttachmentProcessor`: signature images and the like) and its naming (`OwnNameOf`, `SpeUploadPath.SanitizeFileName`: names are chosen by the sender). The filed email is not changed. Reason for own copies: `NdaIntakeHarness` accepts a draft linked to this request and to nothing else.
2. **Secure filing.** If the email's files are in any container but the ordinary fallback one, nothing is copied out: no request, administrators are alerted.
3. **Ids.** Deterministic: request id from the message, run pass key per communication, document ids from (request, attachment). The create is the claim.
4. **Type.** The mailbox's default type. No subjects are seeded for a type with a classifier (NDA); Classify picks them. A type without a classifier (docketing) gets its readable attachments named as subjects by the door.
5. **Switch.** `IntakePipeline:Doors:Email`, default OFF. `Email` must be ADDED to `IntakePipelineOptions.DoorsOffUnlessEnabled`; today it is missing, so the door would default to on. This replaces the POML's `Intake:Doors:Email:Enabled`.
6. **Place in the processor.** `CompleteAsync`, after step 9 and BEFORE the `!files.IsComplete` throw, so a file the email itself cannot store does not hold the request back. `run.MarkAsync(InboundRun.Finished)` stays the last write. An intake fault throws `InboundEmailUnfinishedException` with a new reason: the job retries, then dead-letters and alerts the administrators (existing behaviour). The step therefore need not know the last delivery.
7. **Link.** `sprk_regardingcommunication` on the request is a FOLLOWED link in `RecordContainerResolver` (the `sprk_servicerequest` entry, about line 2495): the email's own filing then decides the request's container. Still to prove with a test: an unfiled email gives `ResolvedFallback`.

8. **Owner of the request.** Ask `IRecordOwnershipResolver` with the mailbox as the only parent (`TargetEntityLogicalName = "sprk_communicationaccount"`, `TargetRecordId = account.Id`). `ReadParentAsync` is generic: it reads the mailbox's owning business unit, and the default team of that unit owns the request. An unreadable mailbox is refused. uac-r2 reviews. The owner of the mailbox record therefore decides who sees its requests: say so in the admin guide.
9. **Link and replies.** Set `sprk_regardingcommunication` on the request; do NOT stamp `sprk_regardingservicerequest` on the filed email (it would hold the email's own files, see Open). `RecordContainerResolver` already drops an exact back-reference. A reply finds its request through the communications on its thread: the request whose `sprk_regardingcommunication` is one of them, or a communication on the thread already filed to an Email-channel request.
10. **Status email threading.** `IntakeStatusNotifier` finds its thread parent by `sprk_regardingservicerequest`; add a fallback to the request's `sprk_regardingcommunication`.

11. **Second run for a reply (default, owner may change it).** `IntakeApprovalService` acts only on the request's CURRENT run, and a run becomes current only when the current one is gone or terminal. So: current run gone or terminal -> the reply's run starts normally. Current run still live -> the run row is created but HELD at Receive with its own code and attention text (the starter's hold path, re-driven by task 023 once the open review ends), plus a Warning. Never cancel the open review: the reply may only say thanks. Pass key per communication. A reply skips `OpenRequestAsync` (it answers `Elsewhere` past Submitted).

12. **Cap.** Setting `IntakePipeline:Email:PerSenderDailyCap` (20; replaces the POML's `Intake:Email:PerSenderDailyCap`). The run's correlation id is the communication's id. Count: the sender's incoming communications created since 00:00 UTC (`sprk_from`, oldest first, first 500), then the runs whose `sprk_correlationid` is one of those ids. It counts new requests and replies alike and needs no new column. A full page of 500 is treated as over the cap.
13. **Mailbox columns.** The step reads `sprk_isintakemailbox` and `sprk_intakedefaultrequesttype` itself, by mailbox id, only while the door is on. They are NOT in `ReceiveEnabledSelect` and NOT on the `CommunicationAccount` model (deviation from the POML).

## Deploy order risk

`GetCachedAccountsAsync` answers an EMPTY list when its query fails, so an unknown column in `ReceiveEnabledSelect` would stop all inbound mail on that environment. Hence item 13. With the door on, a failed read of the two columns is a fault (retry, dead-letter, alert), never "not an intake mailbox": that would lose a request silently. The script must run before the door is switched on.

## Built (branch `work/intake-040-mailbox`, not pushed)

- Part 1 (committed): column script (parses; NOT run anywhere), Entity.xml, data-model rows, `Email` in `DoorsOffUnlessEnabled`, `IntakeEmailDoorOptions`, switch test.
- Part 2 (written 2026-12-26, first build running): `IntakeMailboxStep` (switch, mailbox columns, automatic mail, thread, cap, requester), `IntakeRequestSubmitService.SubmitMailAsync` (writes request, copies, run; faults propagate), `IntakeRunStarter.CreateHeldAsync` and a nullable seed, code `intake.reply_waits_for_open_review`, DI, meter `Sprk.Bff.Api.Intake`, step 10 in `CompleteAsync` (`RunIntakeDoorAsync`, `ReadIntakeFilesAsync`).
- Rules chosen while writing: no thread and no In-Reply-To/References = new request; a reply with no thread = fault and retry (never a new request). A reply on a Front Door or Console request = filed only, Warning. Requester only when exactly ONE active contact has the address. A reply filed to a secure record copies nothing. Stored names carry the document id.

## Reuse of the Console submit

`IntakeRequestSubmitService.SubmitAsync` is bound to one caller and one file (`ActingUserQuestion`, `HasOtherDocumentAsync`, `IsRunOf` with one subject, a typed NDA seeds the file as the asserted subject). Its order is the model: read or create the request, container must be `ResolvedFallback`, copy each document (`EnsureDocumentAsync`), `OpenRequestAsync`, `CreateAndSendAsync`. `UnfiledOwnership` has no value for a mailbox: `ActingUserTeam` needs a user, `KeepCreator` is for communications only.

## Guards and tests to touch

`RecordOwnerAssignmentCensusTests` (entries for `IntakeRequestSubmitService.cs` are the model), `SpeWriteSinkContainerProvenanceGuardTests`, `ADR013_PostUploadIndexingEnqueuerGuardTests`, `OfficeDocumentSaveGuardTests`, and the Allowed list of `NoThirdDurableHostGuardTests` (consolidation-r1 reviews that diff). Test beds: `Communication/InboundMailWorld.cs`, `Intake/IntakeSubmitTestWorld.cs`. Schema script model: `scripts/Add-BindingContextTypeTagsColumn.ps1`.
