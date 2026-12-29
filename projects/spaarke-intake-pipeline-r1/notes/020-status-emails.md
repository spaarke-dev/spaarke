# Task 020 notes: request status and requester status emails (FR-12)

> 2026-12-01. Rigor FULL, sonnet @ high. Branch `agent/020-status-emails` (from the project branch tip).

## What changed

- `Services/Intake/IntakeStatusNotifier.cs` (new): `OnStageChangedAsync(IntakeStageChange, ct)` sends ONE status email per stage transition. `IntakeStatusCycles` names the entries into a stage; The channel default is `IntakeChannels.DefaultSendEmailUpdates(channel)` (Email on; Front Door, Console, Copilot off), outside the notifier so doors can call it.
- `Services/Intake/IntakeRunStore.cs`: the ONE private helper `NotifyStageChangedAsync` is called after each successful request-stage write, in `WriteRequestStageAsync`, `CompleteTriageAsync` and `RecordRejectionAsync` (never inside a transaction). `WriteRequestStageAsync` takes a `cycleKey`. `RecordStatusEmailFailureAsync` records a failed email as a `status-email-failed:{stage}` entry in the run state.
- `Configuration/IntakePipelineOptions.cs`: `StatusEmails` (`Enabled`, default false; the two link templates).
- `JobProcessingModule`: one `AddScoped<IntakeStatusNotifier>()` line. `IntakeRunJobHandler`: the three existing calls pass their cycle name.
- ArchTests allow-list gets one entry for the new run-state write. `IntakeRunState.StatusEmailFailures` and the admin run detail (`statusEmailFailures`) carry the entry.

## Marker and cycle key

Marker `intake-status:{runId}:{stage}:{cycleKey}`, claimed BEFORE the send with `IScheduledJobLease.TryAcquireAsync` (Redis `SET NX PX`, 30 days; process-local when Redis is off), never `IIdempotencyService`. A held marker sends nothing. An unreachable store sends nothing (fails closed). A send that fails after the marker is never sent again; the run gets `intake.status_email_send_failed` text.

Cycle key per path (no new column or counter):

| Path | cycleKey | Why it is deterministic and separates cycles |
|---|---|---|
| Receive to In review | `receive` | written once per run (guarded by the run's completed stages) |
| Triage step / engine-fail path to Needs triage | `triage` | written once per run (the `triage-staged` marker) |
| Approve slot to Awaiting approval | `approve` | once per run; a rejected run ends, the next pass is a new run id |
| Return/Record to Returned | `return` | once per run |
| complete-triage to In review | the review key already stamped on the run (`intake-triage-review:{review}:{contact}`) | one per review; differs from the run's `receive` entry |
| reject to In review | `reject` | a run is rejected at most once (the rejection ends it, `RejectedOn` is set), so run id plus `reject` is the cycle |

For reject there is no separate "decision key" in the code: the run id is what tells rejections apart. If the main session wants an explicit key, `RejectedOn` is the stored discriminator.

## Deviations from the POML

- **The notifier does not write the stage.** The POML says `OnStageChangedAsync` writes the request stage; the store already owns the conditional/transactional stage writes (three of them), so the notifier only sends. Main-session decision 2026-12-01: `IntakeRunStore` is the one owner of every request-stage write and the only caller of the notifier, from one private helper. Pinned by `IntakeStatusNotifierSingleOwnerGuardTests`.
- **Kill switch path.** `IntakePipeline:StatusEmails:Enabled` (default false), not `Intake:StatusEmails:Enabled`: the project's other switches (`IntakePipeline:Doors`, `:Harnesses`) already live under `IntakePipeline`, and an absent value is OFF here (the opposite of the door switches) because the first status email must not reach a real requester before the owner enables it.
- **Marker key** has the cycle part (main-session decision): `intake-status:{runId}:{stage}:{cycleKey}`.
- **Threading source.** The reply parent is the earliest `sprk_communication` regarding the request (`sprk_regardingservicerequest`), by `createdon`: the originating inbound mail for the email door, otherwise the first status email (the send associates each status email with the request, so the next one finds it). Only a USABLE parent counts (review F1-2): an Email, explicitly not internal-only, sent or received by the mailbox the notifier sends from (resolved with `ApprovedSenderValidator.Resolve(null)` and passed as `FromMailbox`), with an Internet-Message-Id. The Graph id is never used (a BFF send stores its correlation id there). No usable parent: the email is sent unthreaded. Tasks 040/043 may define a more specific link; this read is the only place to change.
- **Requester address.** The `sprk_requestedby` contact (`emailaddress1`) only (review F1-1: `sprk_servicerequest` has no `sprk_createdbyperson`). No address means no send and no marker used. The email door's "sender address" requester (task 040) is not built; when 040 stores a raw requester address, `ResolveRecipientAsync` is the one place to extend.
- **Links** come from two configured templates (`FrontDoorRequestUrlTemplate`, `ConsoleRequestUrlTemplate`, https only, `{requestId}`); with none configured the email has no link line. The route shapes are not defined in the repo yet, so they are configuration, not code.
- **Publish-size measurement skipped** (main session measures at PR time).

## Known limits (K-class)

- K1 (fixed by review F4). A failed status email is now a run-state entry that the terminal write does not clear.
- K2. A crash after the stage transaction of complete-triage or reject and before the email loses that one email (at-most-once; never a duplicate). The retried request finds the write landed and does not notify again.
- K3. The marker store is process-local when Redis is off: a restart forgets markers (the production lease is Redis).
- K4. A transient failure reading the request or recipient before the marker is claimed does not retry (no email, failure entry `intake.status_email_unavailable`); the orchestrator's own redelivery re-notifies, the two transactional paths do not.
- K5. Copilot default: OFF (POML, task 010 notes). **Open owner question**: the spec states no Copilot default.
- K6. Marker expiry and eviction: the marker lives 30 days (Redis `SET NX PX`). A redelivery after it expired, or a marker evicted under memory pressure, would send that transition's email a second time. The run's own state guards the orchestrator's writes long before 30 days.
- K7. A lost email on a new message that provably never left: the marker is claimed before the send and a failed new message is not retried (at-most-once); the failure entry tells an administrator. Changed 2026-12-29: a threaded REPLY that provably never left is sent once more as a new message, in the same Spaarke thread (on dev Graph failed `createReply` and the requester was never told of the return).
- K8. Reject and complete-triage send inside the HTTP request that made the change (the store's helper runs right after the transaction): the caller waits for the mail send and a slow send slows that response. The send never changes the answer (it never throws).
- K9. The single-owner guard pins that only the store, the notifier and the DI module name `IntakeStatusNotifier`; it does not pin that the store reaches it only through its one helper `NotifyStageChangedAsync`.
- K10. The request number is not HTML-encoded in the subject (it is encoded in the body). It is a system-generated number, not requester text.
- K11. A write that leaves the stage as it was claims the marker after the write, so a crash between the two lets the redelivery send the one "In review" email the rejection already sent (one repeat, never a loss).

## Review fixes (coordinator review of a381bc394c)

- F1-1: no `sprk_createdbyperson` read; requester is the `sprk_requestedby` contact only. The in-memory table now faults on a column the table lacks (`InMemoryDataverse.ColumnAllowList`, set for `sprk_servicerequest` by the status rig from Entity.xml and the data-model doc), with must-fire and must-not-fire controls.
- F1-2: thread parent is a usable Internet-Message-Id or none; never the Graph id. Tests: a null `ProviderMessageId` leaves later emails unthreaded and still sent; each unusable-parent flaw sends unthreaded.
- F4: a failed status email is `status-email-failed:{stage}` in `IntakeRunState.StatusEmailFailures` (state column only), shown by the admin run detail. It survives `CompleteAsync` and a hold. No new column.
- F1-3: `NotifyStageChangedAsync(..., stageUnchanged)`: the request already showing the stage claims the marker through `IntakeStatusNotifier.SuppressAsync` without sending.
- F2: `DefaultSendEmailUpdates` is `IntakeChannels.DefaultSendEmailUpdates`; the single-owner guard still covers `IntakeStatusNotifier`.
- Archiving: `SendCommunicationRequest` has no switch that skips the archive of a filed send (D-217 archives the .eml of any send filed to a record; `ArchiveToSpe=false` is already the default). The only options that skip it, system mail and server send, also stop the Sent Items copy the thread continuity needs, or are defined for another path. Left as it is: each status email stays a communication regarding the request, with its archived .eml.

## Tests

`tests/integration/data-mutation/Intake/IntakeStatusNotifierTests.cs` (see the counts below; real orchestrator, store, approval service, notifier and `CommunicationService`; doubles only for the mail channel, the marker store and Dataverse) and `tests/Spaarke.ArchTests/IntakeStatusNotifierSingleOwnerGuardTests.cs` (guard plus must-fire and must-not-fire controls). Mutations that fail tests: marker key without the cycle (2), marker never held (4), `SendMode.User` (many), kill switch ignored (1), no notify on an already-written stage (2), reject not notifying (1).
