# Task 020 notes: request status and requester status emails (FR-12)

> 2026-12-01. Rigor FULL, sonnet @ high. Branch `agent/020-status-emails` (from the project branch tip).

## What changed

- `Services/Intake/IntakeStatusNotifier.cs` (new): `OnStageChangedAsync(IntakeStageChange, ct)` sends ONE status email per stage transition. `IntakeStatusCycles` names the entries into a stage; `DefaultSendEmailUpdates(channel)` is the channel default (Email on; Front Door, Console, Copilot off).
- `Services/Intake/IntakeRunStore.cs`: the ONE private helper `NotifyStageChangedAsync` is called after each successful request-stage write, in `WriteRequestStageAsync`, `CompleteTriageAsync` and `RecordRejectionAsync` (never inside a transaction). `WriteRequestStageAsync` takes a `cycleKey`. `RecordStatusEmailAttentionAsync` writes the run's admin-attention text when the email failed.
- `Configuration/IntakePipelineOptions.cs`: `StatusEmails` (`Enabled`, default false; the two link templates).
- `JobProcessingModule`: one `AddScoped<IntakeStatusNotifier>()` line. `IntakeRunJobHandler`: the three existing calls pass their cycle name.
- ArchTests allow-list gets one entry for the new run-attention write.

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
- **Threading source.** The reply parent is the earliest `sprk_communication` regarding the request (`sprk_regardingservicerequest`), by `createdon`: the originating inbound mail for the email door, otherwise the first status email (the send associates each status email with the request, so the next one finds it). Its Internet-Message-Id, else its Graph id. Tasks 040/043 may define a more specific link; this read is the only place to change.
- **Requester address.** `sprk_requestedby` contact (`emailaddress1`), else the creating user (`sprk_createdbyperson`, `internalemailaddress`). The email door's "sender address" requester (task 040) is not built; when 040 stores a raw requester address, `ResolveRecipientAsync` is the one place to extend.
- **Links** come from two configured templates (`FrontDoorRequestUrlTemplate`, `ConsoleRequestUrlTemplate`, https only, `{requestId}`); with none configured the email has no link line. The route shapes are not defined in the repo yet, so they are configuration, not code.
- **Publish-size measurement skipped** (main session measures at PR time).

## Known limits (K-class)

- K1. The Returned transition's attention text can be cleared: `CompleteAsync` clears `sprk_errorcode` in the terminal write that follows the Returned stage write. A failed Returned email is still logged (Warning, ids and code) and never re-sent; only the admin-attention text is lost for that one transition.
- K2. A crash after the stage transaction of complete-triage or reject and before the email loses that one email (at-most-once; never a duplicate). The retried request finds the write landed and does not notify again.
- K3. The marker store is process-local when Redis is off: a restart forgets markers (the production lease is Redis).
- K4. A transient failure reading the request or recipient before the marker is claimed does not retry (no email, attention text `intake.status_email_unavailable`); the orchestrator's own redelivery re-notifies, the two transactional paths do not.
- K5. Copilot default: OFF (POML, task 010 notes). **Open owner question**: the spec states no Copilot default.

## Tests

`tests/integration/data-mutation/Intake/IntakeStatusNotifierTests.cs` (26 cases, real orchestrator, store, approval service, notifier and `CommunicationService`; doubles only for the mail channel, the marker store and Dataverse) and `tests/Spaarke.ArchTests/IntakeStatusNotifierSingleOwnerGuardTests.cs` (guard plus must-fire and must-not-fire controls). Mutations that fail tests: marker key without the cycle (2), marker never held (4), `SendMode.User` (many), kill switch ignored (1), no notify on an already-written stage (2), reject not notifying (1).
