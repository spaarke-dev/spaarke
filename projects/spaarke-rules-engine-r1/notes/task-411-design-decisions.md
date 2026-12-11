# Task 411 (miss sweep): design decisions

> 2026-12-11. The 411 agent stopped before writing code, at four open points. These are the main session's decisions; 411 re-runs once its dependencies land.

1. **The office zone is stamped on the Task (option A).**
   - A new writer-only `sprk_event` column `sprk_officetimezone` (text, IANA zone), set by `CreateTaskHandler` at create from the office calendar the plan was evaluated under.
   - It is added to `EngineEventColumns.WriterOnly`. A schema task adds it to `Deploy-RulesEventSchema.ps1` and applies it on DEV.
   - The sweep reads the zone only from engine-stamped rows (`IsEngineStamped`), so a user-writable field cannot steer it.
   - Waiting for the IP right link (option B) was rejected: it would hold FR-21 on IP's merge, and a right can move office.
   - Tasks created before the column exist have no zone. The sweep skips them with a counted diagnostic; there are none in production.
2. **Mark-missed reuses 409a's close writer.** After 409a merges, a narrow `EngineRunKind.Miss` route reuses `CloseAsync`: Closed (659490003) plus outcome Missed (100000004), with a system actor in the provenance. It gets its own writer-caller allowance row and a justified row in `EventStateWriteOwnerGuardTests`.
3. **The sweep emits `TaskMissed`.**
   - Spec FR-21 and design §8.3 govern over the brief.
   - It emits for deadlines, never for watch items.
   - The claim and enqueue follow `CompletionActionEnqueuer`, with the idempotency key (task id, due date).
4. **Recipients.**
   - The Task's assignees, through 421's closed map. Each is checked with `NotificationRecipientAccess.CheckAsync` at delivery (the uac-r2 P2 ruling for 407), and only Allowed delivers.
   - "Docketing owner" and "supervising attorney" are not resolved in R1: there is no stored source.
   - The notice is 407a's `RulesNotice` with the deterministic outbox id.
- **Scheduling.** A single `IScheduledJob` runs every 15 minutes in UTC. It works out each zone's local date from `TimeProvider` and NodaTime, and its config flag defaults OFF.
- **Dependencies:** 409a merged; 407a (Notify); 421's map; the `sprk_officetimezone` column. 411 is blocked until then. Re-run at sonnet/high with this note in the brief.
- **uac-r2 condition (2026-12-11):** an invalid or unknown `sprk_officetimezone` fails closed for that row: a diagnostic, and no miss. It never falls back to UTC or the server zone. Must-fire test.
