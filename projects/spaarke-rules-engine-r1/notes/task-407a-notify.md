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

## Not done in 407a (hand-off)

- **The seam slice.** ADR-047 asks for a `tests/integration/seam/**` vertical-slice test of a spine change. `NotifyHandlerTests` already runs the real `OutboxService`, `ContactUserRepresentation`, role-record read and #4177 helpers over an in-memory Dataverse, but it does not go through `PlanExecutor`. A seam test from executor to handler to outbox to ping is left for 407a-2 or 407b.
- **Quality gates.** The code-review and adr-check skills (Step 9.5) and `/conflict-check` were not run in this agent, because the tool budget ran out. The main session should run them, or one adversarial-reviewer pass over `b13c53ac0d..HEAD`.

## Open questions for uac-r2

1. **Create Record node.** Ruling A asks for a must-fire on a node that does not exist. Is the Update Record node upsert must-fire, together with #4168's generic create must-fires, acceptable as the outbox-specific node coverage?
2. **Envelope contents.** Should the envelope carry the intent's `Template` code or its `Channel` (InApp or Digest)? Both are content codes, not text. R1 leaves both out, so a Digest channel is not distinguished yet.
3. **Which record a notice names.** It is the core record, otherwise the source Action. Confirm that the access check on that record (and not on the created Task) is the right gate.
4. **The count rule against #4240.** Ruling C counts all represented users, so internal plus external counts as several. #4240 counts only Eligible users. Which rule wins when the two helpers are merged?

rework: fix-round-1 task 407a
