# Task 407a: the Notify outcome

Part A of task 407 (`tasks/407-notify-email-draft-outcomes.poml`). Part B, the email draft, is task 407b and is not started. Branch: `work/spaarke-rules-engine-r1-t407a`, which is the rules branch with origin/master merged in (b13c53ac0d). Binding design: `notes/task-407-design-escalation.md`, with the 2026-12-13 rulings (A to H) from the launching session.

## What changed

| Area | File | Change |
|---|---|---|
| Handler | `Services/Rules/Execution/Outcomes/Notify/NotifyHandler.cs` (new) | The `IOutcomeHandler` for `IntentKind.Notify`. `CanDraft` is false, so only an Auto gate applies it. Per recipient, in a fixed order: resolve, then the external skip, then the access check, then the outbox write, then the ping. The handler holds the deterministic row id (`OutboxRowIdFor`) and the `rules.notify.*` codes. |
| Recipient | `Services/Rules/Execution/Outcomes/Notify/NotifyRecipients.cs` (new, static) | Resolves only role codes in the closed map (`TaskAssigneeRoles.ColumnByRole`). `assignedToExternal` is skipped. The role record comes from `EngineEventCreator.ReadRoleRecordAsync`. Contact to user goes through `ContactUserRepresentation` only. The users are deduplicated by systemuserid, and exactly one enabled person must remain. |
| DI | `Infrastructure/DI/RulesModule.NotifyOutcomes.cs` | `TryAddEnumerable(Scoped<IOutcomeHandler, NotifyHandler>)`. |
| Role read | `Services/Rules/Execution/EngineEventCreator.cs` | `ReadRoleRecordAsync` changes from private to internal static. It now also returns the record it read: the core record, otherwise the source Action. Behaviour is otherwise unchanged. |
| Spine kind | `Services/Notifications/Envelopes/NotificationKind.cs` | Adds `RulesNotice`, with the wire value `rules-notice` in the fail-closed converter. The enum and the converter change in the same edit (P4). |
| Envelope | `Services/Notifications/Envelopes/RulesNoticeEnvelope.cs` (new) | Ids only: `kind`, `regardingRecordId`, `regardingRecordType`, `ruleKey`, `outcomeKind`. |
| Outbox | `Services/Notifications/OutboxService.cs` | `WriteAsync` gains an optional `Guid? rowId`, and an empty value is refused. Adds `IsDuplicateRow` (0x80040237 anywhere in the exception chain) (P3). |
| Helpers | `Services/Notifications/NotificationOwnerRefusal.cs` | Adds the `ProducerRulesNotice` constant only. |
| Client mirror | `src/client/shared/Spaarke.Notifications/src/types.ts`, `src/index.ts` | `'rules-notice'` is now in `ACTIVE_NOTIFICATION_KINDS`. Adds the `RulesNoticeEnvelope` interface and its union member, and exports the type. The client has no `switch` over the kind union. A grep for `document-index-failed` finds only `types.ts`, and `kindRouter` uses a Map, so no switch needed a new case. |

## Decisions

- **The record a notice names.** It is the record the role was read from: the source Action's core record (matter, then project, then work assignment), otherwise the source Action (`sprk_event`) itself. `NotificationRecipientAccess.CheckAsync` is asked about that record at delivery time.
- **Drops are refusals.** Every reason for no notice ends in `OutcomeApplyResult.Refused(code)`, so the executor records the code, releases the claim and goes on with the plan. This covers an unmapped role, the external role, an unresolved contact, a failed read, an external recipient, refused or unverified access, an owner-Read refusal and an outbox fault. Each Notify intent has one recipient (one role), so a recipient's failure is one intent's failure and the other intents still run. Only the caller's cancellation propagates.
- **A duplicate row means already delivered.** A second create under the deterministic id returns Done and sends no second ping. The claim admits only this run, so the earlier row is this run's own.
- **Compensation is a no-op.** Every refusal is decided before the row is written.
- **The code is reused, not rewritten.**
  - Telemetry: `NotificationOwnerRefusal.IsExternalOrUnresolvableAsync`, `CheckRecipientAccessAsync`, `ReportAccessWithheld`, `ReportRecipientSkipped`, `ReportOwnerReadMissing`, `ReportOutboxWriteFailed` and `NotificationOwnerTelemetry.RecordRecipientSkipped`.
  - Access: `NotificationRecipientAccessLease`.
  - Ping: `SignalRDeliveryService.PingUserAsync`.
- **Two reasons are defined in the handler for now.** The unresolved-contact count reasons (`assignee-unresolved` and `assignee-unreadable`) are constants in `NotifyHandler`. They are not in `NotificationOwnerTelemetry`, because #4240 edits that file. The values are the same as #4240's.
- **Synthetic facts (ruling F).** No new reach. The handler reads no facts. A DEV run on synthetic facts is marked by its Review diagnostic, and a commit or confirm refuses synthetic facts before any handler runs.

## Ruling A: the outbox stays writer-only

- **Not re-registered.** #4168's `CreatedOnlyByItsWriter` entry stands, and its tests already cover the chat create tool, the generic create pipeline, update and delete.
- **New must-fires** are in `tests/integration/data-mutation/Notifications/RulesNoticeOutboxWriterOnlyTests.cs`. Each one aims at the deterministic id of a notice that has not been written yet: an upsert that would create the row the engine later reads as "already delivered".
  - The Update Record node: refused as a validation failure, with nothing read or written.
  - The Update Record core: refused for every payload source and identity.
  - The playbook output mapping: refused with no concurrency and with optimistic concurrency, app-only and as the run's user.
  - The field-mapping push: the child is failed and nothing is written.
- **The "Create Record node" does not exist.** No executor type creates a row of a chosen table. `ExecutorType` has CreateTask, UpdateRecord, CreateNotification and so on; only UpdateRecord and QueryDataverse take an `entityLogicalName`. The Update Record node, the only node that takes a table, carries the outbox-specific node must-fire. The generic create pipeline already refuses the outbox in three ways (#4168).
- **Bulk-writer check (one line).** `RecordTableRule` has no list of writer kinds (bulk, ExecuteMultiple, import) and no per-writer exemption. The bulk writer's admission (`IRecordInvariantRegistry.GetTableAdmission`) answers `GenericCreateRefused` for any `CreatedOnlyByItsWriter` table. So the outbox is not exempted from any writer kind. (The registry's implementation and the bulk writer are not on master yet; only the interface is.)

## Ruling C: contact to user, and the shared helper with #4240

- `NotifyRecipients.SingleEnabledUserAsync` is the contact-to-user rule.
  - It calls `ContactUserRepresentation.ResolveAsync(contact, rootIsRestricted: false, FailClosed)`.
  - A removed contact gives `contact-removed`; so does a removal marker that cannot be proven empty.
  - Not found, or inactive, gives `contact-inactive`.
  - Unreadable, or a missing column, gives `unreadable`.
  - Users are deduplicated by systemuserid before the count. Zero gives `no-user`, more than one gives `several-users`, and exactly one that is not Eligible gives `ineligible-user`.
- **It is stricter than #4240** (`origin/fix/comms-ri-notice-team-recipients`, read for shape and not merged). #4240 counts only Eligible users. This rule counts ALL users, as ruling C requires, so a contact representing an internal and an external user counts as several, not as its one internal user.
- **Follow-up: merge the two helpers once #4240 lands.** The method has the same signature shape and the same outcome words. When both are on master:
  - Move `SingleEnabledUserAsync` and `Outcomes` next to #4240's resolver as one helper.
  - Agree which count rule wins. This needs a uac-r2 ruling.
  - Move the two reason constants into `NotificationOwnerTelemetry`.

## Ruling H: announcement of the change to the notification spine

This task changes the notification spine (ADR-047), which belongs to another project and has no live owner session.

- **New kind and envelope.** `NotificationKind.RulesNotice` (`rules-notice`) is ACTIVE, and `RulesNoticeEnvelope` is ids only.
- **Optional row id.** `OutboxService.WriteAsync(..., Guid? rowId = null, CancellationToken)` is added. The existing callers pass `cancellationToken:` by name, so they are unaffected.
- **Duplicate classifier.** `OutboxService.IsDuplicateRow` is added.
- **Client mirror.** The `Spaarke.Notifications` mirror is updated in the same change.
- **No consumer handler yet.** No host registers a `rules-notice` handler. Until one does, the bell or poll shows the row like any active kind without a renderer. This is the forward-compatible path `kindRouter` documents.

## Section 11 answers

- **Existing:** the outbox, the delivery service, the #4177 per-recipient helpers, `NotificationRecipientAccess`, `ContactUserRepresentation` and task 421's role map. All are called unchanged.
- **Extension:** the handler is the per-kind slot that the closed registry (task 402) leaves to this task. The kind and envelope extend ADR-047's closed taxonomy, which is the only way to put a new kind on the spine. The row id is an optional parameter, not a new service.
- **Cost of doing nothing:** a notice rule does nothing (FR-18). Its intent stays HeldNoHandler.

## Placement (CLAUDE.md section 10, `.claude/constraints/bff-extensions.md`)

The BFF (design 16.3), beside the executor whose registry resolves handlers, the outbox it writes and the contact resolution it reads through.
- No new endpoint, package or background work.
- One new DI registration, in the rules module's own partial.

### Publish size (fresh master compared with this branch)

Measured on 2026-12-13.
- **Method.** Each side was extracted with `git archive` (`src/server`, `config`, `content/docketing`, `Directory.Build.props`, `global.json`) into `C:\tmp`; neither is a worktree, and both were deleted afterwards. Each was published with `dotnet publish -c Release`, then zipped with `Compress-Archive -CompressionLevel Optimal`.

| Side | Commit | Files | Zip |
|---|---|---|---|
| `origin/master` | `88709d0599` | 185 | 44,959,946 bytes = 42.88 MB |
| this branch | `da4e669fe5` | 185 | 45,287,081 bytes = 43.19 MB |
| delta | | equal | +327,135 bytes = +0.31 MB |

- **What the delta covers.** It is the whole rules-engine branch that is not yet on master. 407a adds no package.
- **Thresholds.** It is far under +5 MB, 55 MB and 60 MB.
- **Packages and CVEs.** `git diff b13c53ac0d HEAD -- '*.csproj' '*.props'` and the client `package*.json` diff are both empty, so there is no new package and no new CVE surface.

## Tests and gates

- **New tests.**

| Test | Location | Count |
|---|---|---|
| `NotifyHandlerTests` | `tests/unit/.../Rules/Execution/Outcomes/Notify/` | 41 |
| `OutboxServiceRowIdTests` | `tests/unit/.../Services/Notifications/` | 4 |
| `RulesNoticeOutboxWriterOnlyTests` | `tests/integration/data-mutation/Notifications/` | 10 |
| `EnvelopeSerializationTests` | existing class | +1 kind row, +2 RulesNotice facts, RulesNotice added to the forbidden-field theory |
| `kindRouter.test.ts` | client | +1 |

- **Seeding proofs.** Each mutation was made in a copy of the file and the file was restored afterwards; `cmp` confirmed the restored file was identical.

| Mutation | Result |
|---|---|
| M1: several users pick the first | 2 must-fires fail ("several", "internal-and-external") |
| M3: the external role is not skipped | the external-role must-fire fails |
| M4: a duplicate is not treated as delivered | the retry test fails |
| M5: the old `OutboxService` is put back | the build fails: no `rowId` and no `IsDuplicateRow` |
| M6: the kind is left without its wire value | 12 tests fail |
| M2: no dedupe before the count | survives (see below) |

  M2 survives because `ContactUserRepresentation` already groups users by systemuserid. The handler's own dedupe is a deliberate restatement of ruling C, and the test pins the outcome. Known limit K3.
- **Format.** `dotnet format whitespace --verify-no-changes` is clean on every changed C# file.
- **Build.** `dotnet build src/server/api/Sprk.Bff.Api/` succeeds, with warnings as errors.
- **ArchTests.** 3446 of 3446 pass.
- **Full unit suite (first run).** 65159 pass, 3 fail, 47 skipped, out of 65209.
  - Two were real: `UpdateFieldHandlerTests.TheRulesModule_*` and `CreateTaskHandlerTests.TheRulesModule_*`. Each builds a bare `AddRulesModule()` container, and the registry now also builds the Notify handler. Fixed in `da4e669fe5` with strict stand-ins (`NotifyHandlerStandIns`). Re-run alone: Rules.Execution plus Notify, 342 of 342 pass.
  - One was contention: `ProvisionProjectIdempotencyTests`, a timeout test that took 1 m 16 s on the shared machine. Re-run alone: 55 of 55 pass.
  - The host registers every Notify dependency unconditionally: OutboxService in AnalysisServicesModule, the identity resolver and SignalRDeliveryService (or its Null Object) in NotificationsModule, and ContactUserRepresentation in ExternalAccessModule.
- **Client (`Spaarke.Notifications`).**
  - Typecheck: `tsc --noEmit` shows only errors that predate this change: `@spaarke/auth` does not resolve in a standalone package install, plus one `unknown` error in `negotiate.ts`. None is in a changed file.
  - Jest: 19 of 19 tests pass in the 2 suites that load. The 3 suites that import `@spaarke/auth` fail to load, for the same pre-existing reason.
  - ESLint on the changed files is clean.

## Known limits (K-class)

- **K3:** the M2 dedupe mutation survives; see Tests above.
- **K2: ping after a duplicate.** A delivery that crashed after writing the row but before the ping sends no ping on retry. The row is there, so the next poll shows it.
- **K4: the access check runs once per attempt.** It is not repeated if a retry follows a refusal, because a refusal is final for the intent.

## Finish round (2026-12-13): seam test, code-review, adr-check, conflict-check

### Seam slice (ADR-047, ADR-038 DoD) - done

`tests/integration/seam/Rules/NotifyOutcomeSeamTests.cs` (7 tests). It builds the container with the real `AddRulesModule()` and resolves `IPlanExecutor`, so the real `PlanExecutor`, the closed `OutcomeHandlerRegistry`, the real `NotifyHandler`, `NotifyRecipients`, the role-record read, `ContactUserRepresentation` and `OutboxService` all run. Doubled at the boundary only: `IGenericEntityService` (role records, and the outbox table with its duplicate-key rule), `IEngineEventCreator` (the `sprk_event_intentkey` claim store), the recipient access decision, the identity resolver and the SignalR transport.

| Test | Proves |
|---|---|
| A plan's Notify intents | one `rules-notice` row per resolved recipient under `OutboxRowIdFor(intent, user)`; each ping names its own row and comes after that row was written |
| Re-delivery of the same run | the second delivery really tries each create again (4 attempts), the store refuses the duplicate key, and there is no second row and no second ping |
| Delivery of another run | claims held, so the handler is not called: no read, write or ping |
| Refused role (team code, external role), 2 cases | coded `Refused`, no row, no ping, the claim released, the plan goes on |
| Negative access (Refused, Unverified), 2 cases | no row, no ping for that recipient; the other recipient still gets its notice (ADR-047 "test the negative-access case") |

Seeded breaks (file copied, restored, `cmp` identical):

| Break | Result |
|---|---|
| row id is `Guid.NewGuid()` instead of `OutboxRowIdFor` | 4 of 5 (then) fail: id test, re-delivery, both refused-role cases |
| the duplicate-row catch is disabled | the re-delivery test fails |
| the external-role skip is disabled | the external-role case fails |
| the access check no longer gates delivery | both negative-access cases fail |

### code-review (b13c53ac0d..HEAD, standard)

No F-class finding. Steps: 6.5 (placement and publish size are above; no endpoint, package or background work), 6.6 (each new file carries its three section 11 answers in its XML docs), 6.55 (outbox writer-only, ids-only envelope and the closed role map are pinned by must-fires), 6.7 N/A (no POML in the diff), 7 (.NET and TypeScript read). AI smells: none (no single-implementation interface; no log-and-rethrow; the `ThrowIfNull` guards follow the executor's own idiom). Cohesion: `NotifyHandler` (275 lines) is "cohesive: one ordered per-recipient pipeline, each step a call"; `NotifyRecipients` (196) is "cohesive: recipient resolution". Every other kind of the spine was checked for a switch over `NotificationKind` or the client union: none exists (only `types.ts`, the converter and `RagIndexingJobHandler` name a kind).

| # | Finding | Class | Disposition |
|---|---|---|---|
| 1 | The ADR-047 seam test covered only the allowed path (the ADR requires the negative-access case) | F2 | Fixed: the two negative-access cases above |
| 2 | Transient faults end an intent as a permanent `Refused` (`recipient_unreadable`, `access_unverified`, `outbox_write_failed`), the claim is released and the run is `Executed`, so a Dataverse blip loses that notice with only a counter to show it. The executor's own rule (F1-2) treats a check that faulted as a fault that is retried, not as a refusal. The row id is deterministic, so a retry would be safe | decision needed (F2 candidate) | NOT changed: it contradicts the decision recorded under "Drops are refusals" and its unit tests. Owner or uac-r2 to rule: throw for the three transient codes (the executor then fails the run and retries it, which also stops the later intents), or keep the refusal |
| 3 | Two log lines per drop (the shared helper's, then `Refuse`'s) | K4 suggestion | Left: the second ties the drop to the intent |
| 4 | `ReasonRecipientUnresolved` / `ReasonRecipientUnreadable` live in the handler, not `NotificationOwnerTelemetry` | K | Already recorded (#4240 edits that file) |
| 5 | Found in passing: the executor's claim row for a Notify intent is a `sprk_event` row named `Notify: role (rule)`; whether such rows are hidden from user views is not shown in this diff | K4 question | Task 402 / 408 area; not touched |
| 6 | Found in passing: a Confirm-gated Notify is held by the executor (confirmation row); the 408/409 confirm path was not read for what it does with a confirmed Notify | K4 question | Part of 408/409 |

### adr-check

| ADR | Result |
|---|---|
| ADR-047 | Compliant for: ids-only envelope (pinned), outbox row before ping, ping through the ADR-032 null-object service, access checked at delivery, seam test now with the negative case. **Warning:** the ADR text lists the closed taxonomy as three active kinds; `rules-notice` extends it (as `document-index-failed` already did without an ADR edit). Announced in ruling H above. Path to choose, by the main session (a sub-agent cannot edit `.claude/`): B, add `rules-notice` to the ADR-047 active list |
| ADR-032 | Compliant: the ping leg is `SignalRDeliveryService` (Null Object when off); the write is unconditional |
| ADR-010 | Compliant: the handler is registered as a concrete under the existing `IOutcomeHandler` seam; no new interface; the area's registration stays in the rules module partial |
| ADR-013 | Compliant: no `IOpenAiClient` or `IPlaybookService`; the access type from `Services/Ai/Nodes/ActionCore` is reused as `NotificationOwnerRefusal` and the comms fan-out already reuse it; the full ArchTests agree |
| ADR-015 | Compliant: logs carry ids and codes (the role code is truncated; no name, email or text; the exception message is never logged) |
| ADR-002 | Compliant: no plugin; the outbox stays writer-only (#4168) with new must-fires; no client write |
| ADR-038 | Compliant: the seam test is in `tests/integration/seam/Rules/` (a compiled KEEP path) |
| ADR-007, 008, 009 | N/A: no Graph type, endpoint or cache |

### conflict-check

Files changed by 407a (`b13c53ac0d..HEAD`, 19 non-project files) compared with the files of all 34 open PRs (`gh api --paginate .../pulls/N/files`): **no overlap**. PRs 1507 and 1493 (ontology notification retirement) touch none of them. `origin/master` has 6 commits past the merge base and none touches these paths. #4240 is not an open PR in this list (it is a branch), so its `NotificationOwnerTelemetry` overlap stays the follow-up already noted.

### Gates after the finish round

Format on every changed C# file: clean. Build of `Sprk.Bff.Api`: 0 warnings, 0 errors. Unit, filtered `Notify|Outbox|RulesNotice|Rules`: 3739 of 3739 pass (includes the 7 seam tests). Full ArchTests: 3446 of 3446 pass.

## Not done in 407a (hand-off)

- **(Done in the finish round, see above.) The seam slice.** ADR-047 asks for a `tests/integration/seam/**` vertical-slice test of a spine change. `NotifyHandlerTests` already runs the real `OutboxService`, `ContactUserRepresentation`, role-record read and #4177 helpers over an in-memory Dataverse, but it does not go through `PlanExecutor`. A seam test from executor to handler to outbox to ping is left for 407a-2 or 407b.
- **(Done in the finish round, see above.) Quality gates.** code-review, adr-check and conflict-check were run. One top-tier adversarial pass is still the main session's call.

## Open questions for uac-r2

0. **Transient faults.** Should `recipient_unreadable`, `access_unverified` and `outbox_write_failed` stay permanent refusals, or be thrown so the executor fails and retries the run (finding 2 above)?

1. **Create Record node.** Ruling A asks for a must-fire on a node that does not exist. Is the Update Record node upsert must-fire, together with #4168's generic create must-fires, acceptable as the outbox-specific node coverage?
2. **Envelope contents.** Should the envelope carry the intent's `Template` code or its `Channel` (InApp or Digest)? Both are content codes, not text. R1 leaves both out, so a Digest channel is not distinguished yet.
3. **Which record a notice names.** It is the core record, otherwise the source Action. Confirm that the access check on that record (and not on the created Task) is the right gate.
4. **The count rule against #4240.** Ruling C counts all represented users, so internal plus external counts as several. #4240 counts only Eligible users. Which rule wins when the two helpers are merged?

## uac-r2 rulings 2026-12-13

Three review rulings applied after the finish round. The open question 0 above is answered (transient faults are retried); open question 3 is answered below.

### Ruling 1: the outbox writer-only guard names the rule for future nodes

`tests/integration/data-mutation/Notifications/RulesNoticeOutboxWriterOnlyTests.cs` now states, in its class remarks, that any FUTURE executor node that creates a row of a chosen table must get its own `sprk_notificationoutbox` must-fire in that file. The trigger is a test, not prose: `EveryExecutorType_IsAccountedFor` compares `Enum.GetNames<ExecutorType>()` with a closed list (`AccountedExecutorTypes`, 33 types) and fails when a type is added or removed, with the rule in its failure message. A new node type cannot appear without its author deciding there whether it writes a row of a chosen table. Today only `UpdateRecord` does (must-fire exists); `QueryDataverse` only reads. Seeded: removing `ReturnResponse` from the list fails the guard.

### Ruling 3 (answer): what the recipient sees

The notice names exactly ONE record, the one the recipient access check is asked about. No Task is named, titled or linked anywhere, so no second check is added.

| Where | Evidence | What it carries |
|---|---|---|
| Envelope | `RulesNoticeEnvelope.cs:23-39` (5 properties) built at `NotifyHandler.cs:202` | `kind`, `regardingRecordId`, `regardingRecordType` (the role's record: the source Action's core record, else the source Action), `ruleKey`, `outcomeKind`. No title, no snippet, no Task id. |
| Outbox row | `OutboxService.cs:145-164` | `ownerid`, `sprk_kind`, `sprk_envelope`, and the same regarding id and type. No name column. |
| Access check | `NotifyHandler.cs:182` | Asked on `record.Table` / `record.Id`, the same record the envelope names. Pinned by `TheEnvelope_IsIdsOnly` (the single access question equals the envelope's regarding id and type). |
| Ping | `SignalRDeliveryService.cs:24` (`NotificationSignal`) | Outbox row id and kind only. |
| Poll | `NotificationsEndpoints.cs:237-246` (`ToPendingItem`) | The row id, the kind and the envelope as written; no enrichment, no title lookup. |
| Client | `Spaarke.Notifications/src/kindRouter.ts:72` | A kind with no registered handler is a silent no-op. A grep for `registerHandler` finds only the SpaarkeAi bootstrap (`notificationsBootstrap.ts:71-85`: communication-arrived, communication-assessed, suggestion) and the communications widget; none registers `rules-notice`. The external SPA's `NotificationBell.tsx` is a different mechanism (its own item model, `grant` and communication items), not the spine. |

So today the recipient sees nothing rendered for a rules notice (the row is in the poll; no host draws it). When a host adds a renderer, it can show only the record id and table, the rule key and the outcome kind; any title it shows must come from reading the record as the recipient, through the BFF. The Notify handler creates no Task (the CreateTask intent is a separate intent with its own claim), so there is no Task to check. Changed: nothing for this ruling. If a future envelope adds a title or the id of any other record (a Task, a document), the handler must add a `CheckAsync` on that record, with the same lease and the same fixed order, before the outbox write, and a non-Allowed answer is a coded drop.

### Ruling 4: transient faults retry

| Before | After |
|---|---|
| `recipient_unreadable`, `access_unverified` and `outbox_write_failed` ended the intent as a permanent `Refused`: claim released, run `Executed`, the notice lost with only a counter. | The three throw `NotifyTransientFaultException` (code only, never a message). The executor treats it as a handler fault: it releases that intent's claim (`PlanExecutor.ApplyAsync` catch), stops the plan and returns `Failed`; `EvaluateActionJobHandler` fails the delivery retryably (5 deliveries, 1/2/4/8 minutes). |
| | The retry re-claims only the intent that faulted. An intent already delivered keeps this run's claim, is called again, finds its row under the deterministic id (duplicate create, `OutboxService.IsDuplicateRow`) and sends no second ping. |
| | Final delivery: `PlanExecutionRequest` gains an optional `FinalDelivery` (default false), set from `job.IsFinalDelivery` at the one construction in `EvaluateActionJobHandler.ExecuteAsync`. On it the same three cases end as the old coded, counted `Refused` drop, so the run completes with that recipient dropped and the plan goes on. |

- **Where the final attempt is known.** Only the job (`JobContract.IsFinalDelivery`). The executor and the handler cannot know it, so it is passed down in the request. The interactive commit passes nothing (false): a fault fails that call and the person tries again.
- **What stays permanent (definite answers, never thrown):** unmapped role, external role, empty role, unresolved contact, several users, disabled user, removed or inactive contact, recipient flagged external, refused access, owner-Read refusal (0x80040299), a duplicate row, and the unprovisioned binding column. The last one is now its own status and outcome word (`binding-column-missing`; code still `recipient_unreadable`) because a retry reads the same.
- **Counting.** A retried fault is logged (code and exception type only) and is NOT counted; the final delivery counts the drop once. This keeps `notification.recipient_skipped` one per lost notice, not one per attempt.
- **Tests that changed, and why.** `AContactThatIsNotExactlyOneEnabledPerson_DropsTheRecipient` lost its three read-fault rows (they now throw) and its binding-column row expects the new outcome word. `AnAccessCheckThatIsNotAllowed_WritesNothing` is split: Refused stays a permanent drop, Unverified is retried. `AnOutboxWriteFault_IsCoded_NotThrown` is now `AnOutboxWriteFault_IsRetried_NotDropped`. The seam negative-access theory keeps only Refused; Unverified moved to the retry tests.
- **Noticed, not changed:** (a) `IsExternalOrUnresolvableAsync` still turns a THROWING identity read into "external" (permanent `recipient_external` drop). It is the same class of fault as the three above, but the ruling named three cases and the helper is shared with #4177 producers. (b) On a retry, an intent already delivered runs the whole pipeline again (resolve, external check, access check) before the duplicate create, so a transient fault on that re-check fails the retry, or on the final delivery records `Refused` for a notice that was delivered. Checking the row first would avoid it; it changes the handler's order, so it is left for a ruling.

### Tests and gates (uac-r2 rulings)

New or changed tests: `NotifyHandlerTests` (read faults retried and dropped on the final delivery, unverified access, outbox fault, each with count assertions; every definite answer stays `Refused`), `NotifyOutcomeSeamTests` (5 new through the real executor: a fault after recipient 1 was written then a retry gives recipient 1 one row and one ping; unverified access; read fault; the three faults on the final delivery; definite answers never retried), `EvaluateActionJobHandlerResumeTests.The_executor_is_told_which_delivery_is_the_final_one`, `EveryExecutorType_IsAccountedFor`.

Seeded breaks (file copied, mutated, tests run, restored; hash identical):

| Break | Result |
|---|---|
| S1 the outbox fault is dropped again (old behaviour) | 2 fail: the retry seam test, the unit retry test |
| S2 the handler ignores `FinalDelivery` | 8 fail: every final-delivery test (unit and seam) |
| S3 the job does not pass `FinalDelivery` | 1 fails: the job test |
| S4 a duplicate row is not treated as delivered | 4 fail: the no-second-row tests and both retry seam tests |
| S5 a node type missing from the guard's list | the guard fails |
| S6 the binding-column answer is treated as a fault | the must-not-fire row fails |
| S7 a retried fault is counted | the unverified retry test fails |

Gates: format on every changed C# file clean; `dotnet build src/server/api/Sprk.Bff.Api/` 0 warnings, 0 errors; unit, filtered `Notify|Outbox|RulesNotice|Rules` 3752 of 3752 (includes the seam tests); full ArchTests 3446 of 3446; full unit 65180 pass, 2 fail, 47 skipped of 65229. The 2 are contention timeouts on the shared machine (`ProvisionProjectIdempotencyTests` 58 s, `ChatMessageStreamingContractTests` 2 m 34 s); re-run alone: 62 of 62 pass.

## uac-r2 pass 1 (2026-12-13)

Security review pass 1 applied. One must-fix (F1), wording fixes (K1, K4), one accepted limit (K3), one open limit, and a pre-deploy condition.

### F1 (fixed): a delivered notice is skipped before any recheck on a retry

| Before | After |
|---|---|
| On a retry an already-delivered intent ran resolve, the external check and the access check BEFORE the duplicate-key catch. A recheck that now answered external or refused counted `recipient_external` / `access_refused` for a notice that was delivered; a recheck that faulted failed the retry, or on the final delivery ended `Refused`. | After resolve (contact to user) the handler reads the outbox row at `OutboxRowIdFor(intent, user)` (`NotifyHandler.AlreadyDeliveredAsync` over the new `OutboxService.ExistsAsync`, a one-row query by id AND owner, app-only like every outbox call). Found: delivered, so `Done` with no external check, no access check, no create, no ping, no count. Not found, or the read faults: the full normal path. |

- **The lookup may only skip.** A true answer returns `Done`. A fault is caught (cancellation excepted), logged at Warning with ids and the exception type only, and answers false; it never skips and never throws. A row found never causes a delivery. The duplicate-key catch stays, for the race the lookup cannot see (two concurrent deliveries).
- **Section 11, one line each.** Existing: `OutboxService` (owns every outbox read and write). Extension: `ExistsAsync` is a read added there, beside `WriteAsync`/`GetPendingAsync`; no new service or registration. Cost of nothing: a retried delivered notice is re-judged and counted as a drop or fails the retry (F1).
- **Why a query, not a Retrieve.** An absent row on `RetrieveAsync` is a typed not-found fault that would need classifying; a query by id answers absent as an empty result and leaves every fault a fault.
- **Not done (optional in the brief):** reuse of the read in the final delivery's outbox-fault branch. That branch runs only after the lookup already said not found, so a second read adds nothing.
- **Tests.** Unit (`NotifyHandlerTests`): found skips (no external or access check, no create, no ping, no count; the log carries no drop code), not found takes the full path, a read fault takes the full path (and a refusal still refuses). `ARetry_CreatesNoSecondItem` now disables the lookup so the duplicate-key catch is still exercised. Seam (`NotifyOutcomeSeamTests`): recipient 1 delivered, recipient 2 faults on the first delivery; on the retry recipient 1's external check throws and its access check refuses, yet recipient 1 stays Applied, with one row, one ping, no count and neither check asked, while recipient 2 is delivered; a faulting lookup never skips (the refusal is honoured). The seam re-delivery test now asserts no create is attempted (2, not 4), and the earlier retry test 3 attempts (not 4); a new seam test keeps the duplicate-key path (lookup sees nothing).
- **Seeded breaks (file copied, mutated, tests run, restored; hash identical).** S1 lookup disabled (always not found): 6 fail (both new "must fire" tests, the lookup-count test, the seam retry test and the two re-delivery tests). S2 a read fault skips: 2 fail (the unit and the seam fault tests).

### K1 (wording)

A role reassigned between two deliveries gives a second row to the new person (a different recipient, so a different row id; both people are checked). The class summary's "at most one row" now says at most one row per (intent, recipient).

### K4 (comments corrected)

`NotifyHandler.Codes.RecipientUnreadable` (it is also the code of the settled unprovisioned-binding-column answer, on any delivery); the "only cancellation propagates" sentence (the transient faults propagate too); `NotifyRecipients.SingleEnabledUserAsync` (a missing binding column is `Outcomes.BindingColumnMissing`, not `Unreadable`); and a comment at the status switch in `Unresolved` saying which of the two statuses is retried.

### K3 (accepted)

The envelope's rule key plus the fact that a notice exists is one fact-derived bit about the record. Accepted: only SystemAdmin authors rules, and the one record the notice names is the one the recipient access check was asked about.

### Open limit (accepted)

A resolve fault or a definite unresolved answer on an already-delivered intent is not recognised as delivered: the delivered-row id needs the resolved user, so the lookup cannot run before resolve. A resolve fault fails the retry (and on the final delivery ends `Refused`). A definite unresolved answer (link removed, role cleared, contact removed, user disabled) records `Refused(rules.notify.recipient_unresolved)` and counts it, although the notice was delivered. No access effect; accepted (uac-r2 pass 2). Follow-up: issue #4265, persist the delivered recipient on the claim (keying the row on the intent alone would reverse P3).

### PRE-DEPLOY CONDITION

Before 407a deploys to ANY environment, run the #4168 role `-Verify` there (Spaarke Core User: `prvCreatesprk_notificationoutbox` and `prvAssignsprk_notificationoutbox` removed; `config/feature-role-privileges.json` lines ~329-334 and ~1297-1302) and send the result to the security reviewer. The outbox is writer-only and the delivered-row lookup trusts a row found at the deterministic id, so a core user who could create or assign a row there could silence a notice.

### Gates (pass 1)

Format on the five changed C# files clean (`--verify-no-changes`); `dotnet build src/server/api/Sprk.Bff.Api/` 0 warnings, 0 errors; unit, filtered `Notify|Outbox|RulesNotice|Rules` 3758 of 3758 (includes the seam tests); full ArchTests 3446 of 3446.
