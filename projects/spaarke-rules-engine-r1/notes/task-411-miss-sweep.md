# Task 411: the miss sweep (411a, 411b, 411d; 411e follow-up)

> 2026-12-14. Branch `work/spaarke-rules-engine-r1-t411b` (worktree `spaarke-wt-rre-t411b`), cut from master 84cef7bb92. Nothing was pushed. Nothing touched a live environment. Decisions: `task-411-design-decisions.md`, the main session's split of 2026-12-14 (411a, 411b, 411d now; 411c waits), and uac-r2's 411d ruling (path b). The office zone comes from task 411-pre (`task-411p-office-timezone.md`).

## Status

| Part | What | Commit |
|---|---|---|
| 411a | The engine writer's Miss route (`EngineEventWriter.MarkMissedAsync`) | see the report |
| 411b | The sweep: `MissSweepJob` (IScheduledJob, every 15 min UTC), `MissSweepService`, `MissQuery`/`MissDecision`, `MissSweepOptions`/`MissSweepSwitch`, `RulesModule.MissSweep.cs` | see the report |
| 411d | The miss notice: `RulesNoticeDelivery` extracted from `NotifyHandler`, `MissNotifier`, `RulesNoticeEnvelope.TaskMissedOutcomeKind`, `RulesNoticeOutboxWriterGuardTests` | see the report |
| 411c | `TaskMissed` emission | **stopped again (411e, 2026-12-14)**: the owner settled the watch rule, but the evaluation job neither carries the regarding member nor lists open blocks, so a TaskMissed Action would evaluate to nothing; see "411c: why it stopped, and the options" |
| 411c (R3) | 2026-12-15: S1 (the `sprk_engineright` schema) done; S2, S3 and 411c-2 stopped on four points | branch `work/spaarke-rules-engine-r1-t411c`; see "411c R3" |
| 411e | Owner decisions of 2026-12-14: the paralegal fallback (1), the retry window confirmed (2), "Date passed" wording (3) | branch `work/spaarke-rules-engine-r1-t411e`, from master 05ca0e6d3c; see "411e" |

## Placement (`.claude/constraints/bff-extensions.md`)

- **The BFF.** The write is the engine writer's (its Miss route lives beside its close), the schedule is the BFF's ADR-036 in-process scheduler under the host's Redis lease, and the notice uses the BFF's outbox, access check and SignalR ping. A separate worker would need all of these, so ADR-052's "decided per workload" lands on the BFF: a schedule → ADR-036 `IScheduledJob`, no hand-rolled timer.
- **Nothing pure moves to `Spaarke.Rules`.** The per-row decision reads a Dataverse row and the K3 trust rule (`EngineTaskRow.IsAppCreated`), so it stays beside its caller (`MissDecision`).
- **No new endpoint, no new package.** One DI registration area (`RulesModule.MissSweep.cs`, the task 210 skeleton's empty partial).

## §11 component justifications

| Component | (1) Existing | (2) Extension | (3) Cost of doing nothing |
|---|---|---|---|
| `EngineEventWriter.MarkMissedAsync` + `EngineRunKind.Miss` | 409a's `CloseAsync` (a person's close) | Same file, same write (`CloseFields`, `WriteClosesAsync` shared); a separate method so the Close route's allowance cannot cover it and the writer reads the closer itself | A missed Task cannot be closed by the system without impersonating a person |
| `MissSweepJob` | ADR-036 scheduler | An `IScheduledJob` is the extension point | No miss is ever marked (FR-21) |
| `MissSweepService`, `MissQuery`, `MissDecision`, `MissRunId` | No component finds missed Tasks | — | FR-21 fails |
| `MissSweepOptions`, `MissSweepSwitch` | The tenant kill switches exist in the settings schema; nothing reads `missSweep` | Reads the existing switch; adds only the deployment flag ADR-018 requires | The sweep cannot be held off per deployment or per tenant |
| `RulesNoticeDelivery`, `RulesNoticeCounts` | `NotifyHandler.DeliverAsync` and its `PendingCounts` | Moved, not copied (uac-r2 path b): a copy would be a second notification path (ADR-047) | The miss notice has no access gate, or duplicates one |
| `MissNotifier` | `NotifyHandler` (needs an executor intent and a planned role, which a sweep has neither of) | Calls the shared delivery; adds only "the Task's slot assignees" | A missed Task is marked but nobody is told |
| `RulesNoticeEnvelope.TaskMissedOutcomeKind` | `NotifyOutcomeKind` | A constant on the existing envelope (still 5 properties; the client type is `outcomeKind: string`) | The client cannot tell a miss from a Notify outcome |

## 411a: the Miss route

- `MarkMissedAsync(route, EngineEventMiss(EventId, Stamp, DueDate, MissedOn))` takes only `EngineRunKind.Miss`; `UpdateAsync` refuses Miss (close route code), `CloseAsync` and `ConfirmAsync` already refuse every kind but their own.
- **Writes**: statuscode Closed (659490003, through the same `EventStateColumns.AddStatus` translation as the close), outcome Missed (100000004), the run id (`MissRunId.For(Task, due date)`), and an outcome provenance entry with source **Engine**, `closedBy` = the application's own systemuser (the writer reads it, `GetCurrentIdentityIdAsync`; never passed in, never a person) and `closedOn` = the office-local date.
- **Refuses** (re-read of the row, in order): not engine-stamped; not app-created for nobody (K3, `EngineTaskRow.IsAppCreated`); rule key mismatch; not open work (incl. held Pending); a watch item (member key `watch`); a due date different from the one the miss was decided on; no row version. Plus: no application identity, an incomplete stamp, an empty id.
- **ArchTests**: `EngineEventWriterCallerGuardTests` has the sweep's own allowance row and a guard that the sweep is the ONLY caller of `MarkMissedAsync` anywhere in the BFF, the engine's own namespace included (controls inside and outside the engine namespace). `EventStateWriteOwnerGuardTests`: the EngineEventWriter baseline row's reason now records that the Miss route reuses the same 3 sites; the count is unchanged (no new site).
- `EngineEventWriter.WatchMemberKey` is pinned to the core's `WatchEvaluator.MemberKey` by a reflection test (the core's constant is internal).

## 411b: the sweep

- **Switches (ADR-018).** `Rules:MissSweep:Enabled` (default **false**) AND the tenant's `killSwitches.engine` and `killSwitches.missSweep` (both must be JSON `true`). Settings not seeded, unreadable, without `killSwitches` or with a non-boolean value: off. Off reads and writes nothing (and sends nothing).
- **Query (M6 shape).** `sprk_source` = Engine, statecode Active, statuscode in the open-work set (Draft, Open, OnHold, Reassigned), `sprk_duedate` on or before today's UTC date (no zone is a calendar day ahead of UTC), rule key not null; ordered by id, keyset-paged (`sprk_eventid > last`), page 250 (1–1000), at most 40 pages a run, so the next run continues. **Task 016 must measure this query (M6: ≤ 5 min over 220,000+ open Tasks, the due date + status index) before production.**
- **Permanent skips filtered out (uac-r2 pass 1 F1a).** The query also asks for `createdby` = the application, `createdonbehalfby` and `sprk_createdbyperson` empty, `sprk_officetimezone` set, member key empty or not `watch`, confirmation state empty or not Pending. These only narrow the read; `MissDecision` and the writer re-check every row. **016: measure M6 WITH these filters** (two OR groups and three creator conditions besides due date + status; the due date + status index should still lead, the rest are residual predicates).
- **Cursor across runs (uac-r2 pass 1 F1b).** A run starts after the id the last run stopped at (`IDistributedCache`, Redis in the BFF, key `rules:miss-sweep:cursor`, 7-day sliding expiry; only the run holding the job's lease writes it). A short page wraps it to the start. An unreadable cursor starts from the beginning (always safe). So rows the query still returns but the sweep cannot mark (an invalid zone, a writer refusal) can no longer starve the rows after them.
- **Per row** (`MissDecision`): `ReadOfficeTimeZone(row, app)` gives the zone only for an engine-stamped row the application created for nobody; any other row is skipped and counted by its reason code (`office_zone.not_engine_task`, `.missing`, `.invalid`, `.unknown`), never UTC or the server zone. Then: no longer open work → `miss.not_open_work`; member key `watch` → `miss.watch_pending` (not marked, nothing emitted; owner decision 2026-12-14); no due date → `miss.no_due_date`; due on or after the office-local today → `miss.not_yet_due`; else missed.
- **Idempotent, retry-safe.** A marked Task is Closed and leaves the query; the write is bound to the row version and the decided due date; a conflict is counted (`miss.write.conflict`), the run reports `Success = false` and the next run retries. **One row's fault** (its read, its notice, its mark; uac-r2 pass 1 F2) is caught per row: counted `miss.row.fault` (id and exception type logged), the run goes on, the next run retries it. Only the settings read, the identity read and a page read fail the run.
- **Lease.** The job takes none itself; the host's lease gives one dispatch per occurrence across instances (acceptance 5 test: two hosts, one lease).
- **Logs** carry ids and codes only.

## 411d: the miss notice

- **One delivery path (uac-r2 path b).** `NotifyHandler`'s per-recipient pipeline moved unchanged to `RulesNoticeDelivery` (same gates, same order, same log lines, its logger is the caller's): the already-delivered lookup (skip only) → the external skip (`sprk_isexternal`; a read that throws counts as external) → `NotificationRecipientAccess.CheckAsync` on the record the notice names (only Allowed; unverified before the final delivery throws for a retry) → the outbox row under its deterministic id (duplicate = delivered; owner-read refusal coded; any other fault retried unless final) → the ping. `NotifyHandler` calls it; its tests pass unedited. The "one enabled systemuser" gate is the caller's resolve step (`NotifyRecipients.SingleEnabledUserAsync`), as before. **Order note:** the coordinator's list put "already delivered" after the outbox row; the code keeps NotifyHandler's real order (lookup first, skip only; then a duplicate create also reads as delivered), which is what "exact order" requires.
- **Guard** (`RulesNoticeOutboxWriterGuardTests`): only `RulesNoticeDelivery` builds a `RulesNoticeEnvelope` (anywhere in the BFF); inside `Sprk.Bff.Api.Services.Rules` only it calls `OutboxService.WriteAsync`; no rules type loads `sprk_notificationoutbox`. Must-fire and must-not-fire controls.
- **Eligibility.** The notice is sent only for a row the sweep decides to mark, so only for K3-trusted rows; a person-made stamped row gets no miss and no notice (counted `office_zone.not_engine_task`).
- **Recipients.** Exactly the Task's slot contacts (`sprk_assignedto`, `sprk_assignedto1`, `sprk_assignedto2`), de-duplicated, each to its one enabled person, the persons de-duplicated, each through the full gate set. A contact with no single enabled person: `miss.notice.assignee_unresolved`; no contact resolves to a person: `miss.notice.no_assignee`. **Fallback** (411e, owner decision 2026-12-14): see "411e".
- **Envelope.** Kind `rules-notice`, `regardingRecordType` `sprk_event`, `regardingRecordId` the Task, `ruleKey` the Task's stamp, `outcomeKind` `task-missed`. Nothing else (no matter or right name or number).
- **Row id.** `NotifyHandler.OutboxRowIdFor("{taskId}|{due yyyy-MM-dd}|miss", recipient)`: a re-run never sends twice; a due date that moved and was missed again is a new notice.
- **Notice before mark.** A notice fault (contact read, access check not made, outbox write) leaves the Task open (`miss.notice.retry`) and the next run retries both; a mark that fails after a delivered notice is retried and the notice is found delivered. **Final delivery** from 2 office-local days after the due date (`NoticeRetryDays`, about 96 runs of retries): a fault is then a counted drop and the Task is marked anyway. **Owner confirmed this window, unchanged, on 2026-12-14** (decision 2 of the 411e follow-up). Known limit: a due date moved by a person in the seconds between the notice and the mark gives a notice for a miss the writer then refuses (`miss.write.engine_write.miss_due_date_changed`).
- **Switches** stop the notice as well as the mark (nothing runs).

## Seeding (each must-fire broken in code, the test run red, the code restored byte-equal)

| Seed | Break | Red |
|---|---|---|
| A1 | writer ignores K3 (`IsAppCreated`) | 3 (person-made, on behalf, for a person) |
| A2 | provenance source Human | 1 (the miss write) |
| A3 | `UpdateAsync` accepts the Miss route | 1 |
| B1 | zone falls back to UTC | 6 (every zone-skip case) |
| B2 | watch key not matched | 1 |
| B3 | deployment flag ignored | 2 |
| B4 | tenant switch ignored | 6 |
| B5 | `missSweep` switch not read | 2 |
| B6 | due today counted missed | 3 (acceptance 2, 3, Tokyo) |
| B7 | keyset not advanced | 1 |
| B8 | two hosts, two leases | 1 (acceptance 5) |
| B9 | Miss-route guard looks at the wrong method | 2 (guard + controls) |
| D1 | pre-411d `NotifyHandler` put back (builds its own envelope, writes the outbox) | 2 (envelope guard, outbox guard; both name `NotifyHandler`) |
| D2 | shared delivery skips the external gate | 26 (411d external + order; 407a/407c Notify tests through the same path) |
| D3 | shared delivery skips the access check | 9 (411d refused, unverified, final; 407a/407c) |
| D4 | zone falls back to UTC (person-made row) | 3 (person-made, for a person, on behalf: no notice) |
| D5 | no-assignee drop not counted | 3 |
| D6 | outbox row id not deterministic | 3 (duplicate re-run, happy path, moved due date) |
| D7 | due date left out of the row id | 1 (moved due date) |
| D8 | every delivery treated as final | 1 (unverified check retried) |
| D9 | notice names the matter instead of the Task | 1 |
| D10 | tenant switch ignored (notice) | 2 |
| D11 | deployment flag ignored (notice) | 1 |
| P1 | pass 1: the query's permanent-skip filters removed | 11 (the six "leaves out" cases, watch/held/zone re-check tests) |
| P2 | pass 1: the cursor not read (each run from the start) | 1 (invalid-zone rows ahead of a miss) |
| P3 | pass 1: the old code (no filters, no cursor) | 13; both starvation probes red (the uac-r2 probe: page 2, 1 page, two watch rows then a due Task, still Open after 5 runs) |
| P4 | pass 1: the per-row catch removed | 1 (a row whose mark throws, then a good row) |

## uac-r2 pass 1 (2026-12-14)

FIX on two sweep-loop items, both fixed in one commit: F1 (skipped rows starve real misses: filters + cursor) and F2 (one row's fault aborted the run: per-row catch). Seeds in the table below (P1–P4). K1 and K3 are runbook notes (above).

## Gates (2026-12-14, at b65d0454e8)

| Gate | Result |
|---|---|
| Format (`dotnet format whitespace --folder --include` on every changed file) | clean |
| Build `src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Filtered unit (`Sweeps.Miss`, `Outcomes.Notify`, `EnvelopeSerialization`, `NotificationOwnerRefusal`) | 321 / 321 |
| Engine regression filter (`Sweeps.Miss`, `EngineEvent`, `Closure`, `Rules.Execution`; at 411a) | 955 / 955 |
| Seam (`FullyQualifiedName~Seam`) | 3,756 passed, 20 skipped, 0 failed |
| ArchTests (full) | 3,481 / 3,481 |
| Unit (full) | 65,669 passed, 47 skipped, 1 failed: `ProvisionProjectIdempotencyTests` (the known load flake); its class re-run alone: 55 / 55 |
| `NotifyHandlerTests`, `NoticeGroupNotifyTests` | unedited, pass |
| Publish size (`dotnet publish -c Release`, zipped, 185 files each; `git archive` of each commit into `C:\tmp\t411-pub`, removed after) | base 84cef7bb92: 44,288,371 B. Branch b65d0454e8: 44,306,899 B (**+18,528 B** for 411a + 411b + 411d) |
| `dotnet list package --vulnerable --include-transitive` (BFF) | no vulnerable packages |
| Overlap with other branches | none of the changed files is changed on master since 84cef7bb92 or on any `origin/work/spaarke-rules-engine-r1*` branch since its merge base |

## Turn-on runbook

- **Precondition per environment:** `sprk_duedate` has DateOnly behaviour (`docs/data-model/sprk_event-date-columns.md` §4). Verify it before enabling: the sweep compares the stored date with the office-local date, so a timestamp-behaviour column shifts misses by the UTC offset.
- **First enable, or a switch off for more than 2 days (known limit K1):** the backlog's first notice attempt is already the final delivery (`NoticeRetryDays` = 2 office-local days after the due date), so one transient fault on it drops that notice (coded, counted: the Notify codes, e.g. `rules.notify.access_unverified`) and the Task is marked. Expect a burst of marks and notices on the first runs.
- **To enable:** `Rules__MissSweep__Enabled=true` (the default settings already have `killSwitches.engine` and `killSwitches.missSweep` true). To stop: either switch off; nothing runs, nothing is sent.

## Open items

- **411c (TaskMissed emission) stopped again (411e).** The watch rule is settled (owner 2026-12-14); the wiring is not. Options below ("411c: why it stopped, and the options").
- **016 must measure the M6 query** before production (above).
- **DEV relabel of 100000004 (owner's go; nothing done here).** DEV has `sprk_event.sprk_completionoutcome` with 100000004 = "Missed" (task 300 applied 2026-12-09). `Deploy-RulesEventSchema.ps1` never relabels (pinned by Pester: no `UpdateOptionValue`): against DEV, `-Verify` now reports the option gap (exit 1) and `-Apply`/`-WhatIf` stop with exit 2 before writing anything. The 411-pre DEV `-Apply` already ran (2026-12-14, before this change): `sprk_officetimezone` and `sprk_candidatepayload` exist on DEV and `-Verify` passed then. **Until DEV is relabelled, the script's `-Verify`/`-Apply` on DEV stop on the label mismatch.** The relabel, on the owner's go: Web API `UpdateOptionValue` (`EntityLogicalName` `sprk_event`, `AttributeLogicalName` `sprk_completionoutcome`, `Value` 100000004, `Label` "Date passed" (1033), `MergeLabels` true, header `MSCRM.SolutionUniqueName: SpaarkeMaster`), then publish `sprk_event` only, then `-Verify` exit 0; or a SpaarkeMaster import carrying the new `Entity.xml`. No access impact (uac-r2): a label, no value, no privilege.
- **DEV (miss sweep)**: nothing to apply. The flag defaults off; turning it on in an environment is a configuration change (`Rules__MissSweep__Enabled=true`) with the tenant switches already `true` in the default settings.
- **No client renders `rules-notice` yet** (only the type and the router know the kind, `src/client/shared/Spaarke.Notifications`). When one is built, the miss notice (`outcomeKind` `task-missed`) reads "The due date for <task> has passed." (owner 2026-12-14), the Task's name read through the BFF, never carried in the envelope.
- **Explanation text: done (coordinator, 2026-12-14: the owner's direction covers every user-visible string).** `ExplanationFormat.Outcome` renders `ContentCompletionOutcome.Missed` as "Date passed" (`OutcomeText` "Close the open Tasks of type X as Date passed", `IntentText`); `RuleText` renders a miss activation as "when member X's date has passed"; the miss sweep's admin job description says "Closes open engine Tasks as Date passed" and its display name is "Docketing Date-Passed Sweep" (was "Docketing Miss Sweep"; coordinator, 2026-12-14). Golden updated: `tests/unit/Spaarke.Rules.Tests/Explanation/Snapshots/rule.valid.deadline-family-closed-by-action.txt` (the only snapshot that pinned the old text). Kept (identifiers, not user text): `ContentCompletionOutcome.Missed`, the content-schema name `Missed`, the activation `on: missed`, `MissedActivation`, `NextStepKind.AddsMemberOnMiss`, the job id (`rules-miss-sweep`) and type name, the config key `Rules:MissSweep:Enabled`, codes and log text. A job definition row stored in an environment carries its own display name; DEV is not touched here.

## 411e (2026-12-14): the owner's decisions

Branch `work/spaarke-rules-engine-r1-t411e` (worktree `spaarke-wt-rre-t411e`), from master 05ca0e6d3c (411 a/b/d, #4302). Nothing pushed; nothing live.

### 1. Fallback: "never orphan a task" (uac-r2 conditions folded in)

- **When.** Only when no slot assignee is ELIGIBLE: none resolves to a person, or every one that does is refused FOR GOOD by the delivery (`rules.notify.recipient_external`, `access_refused`, `owner_read_missing`; `MissNotifier.IsSettledRefusal`). An assignee dropped by a FAULT (contact unreadable, whether it is external unreadable (ruling b, below), access check not made, outbox write failed) never triggers it: before the final delivery the fault throws and the Task is retried; on the final delivery it is a counted drop and still no fallback. An assignee already delivered (this run or an earlier one) means no fallback. "No fallback" holds per PERSON, not per Task (uac-r2 c): if a slot is edited between a delivered notice and a failed mark, the next run reads the new slots; when none of them is eligible, the paralegal may also be told, though the earlier assignee already was.
- **Who.** `MissNotifier.FallbackRecipientsAsync` (THE seam; was `FallbackRecipients`). The Task row is the sweep's K3-trusted read (engine-stamped, `IsAppCreated`); its `sprk_sourceaction` is used only after `EngineTaskOrigin.RefusalAsync` proves the link is the engine's (created by the app for nobody, intent key = a CreateTask intent of that Action, the Action exists). Then THE role reader, unchanged: `NotifyRecipients.ResolveAsync(sourceAction, NoticeGroups.FallbackRole)` (the Action's core record, the matter, else the Action itself; `sprk_assignedparalegal1`; one enabled person through `ContactUserRepresentation`), exactly as the Notify outcome's notice-group fallback reads it. No second reader. App-only. `MissQuery.Columns` gains `sprk_sourceaction` and `sprk_intentkey` (columns only; no filter changed); pinned `MissQuery.Columns` ⊇ `EngineTaskOrigin.TaskColumns`, and the test double now returns only the requested columns (uac-r2 F3: a dropped column would otherwise make every fallback `fallback_unresolved` with every test green).
- **Gates.** The same `RulesNoticeDelivery` (already-delivered lookup, external skip, `CheckAsync` on the TASK, outbox row, ping); the envelope names only the Task. Row id `OutboxRowIdFor("{task}|{due}|miss", recipient)`, the same key as an assignee's, so a later run that finds the same person as an eligible assignee finds the row delivered (no double-up). A paralegal who is an assignee already refused this run is not asked twice.
- **Codes.** `miss.notice.fallback` is counted when the fallback is ATTEMPTED (no eligible assignee and no fault drop), whatever its result; its result is either a delivery or one of the drops: `miss.notice.fallback_unresolved` (link not the engine's, role empty, contact not one enabled person), `miss.notice.fallback_ineligible` (a settled refusal by a gate, whose own code is counted too, or an already-refused assignee), `miss.notice.fallback_unreadable` (a fault: the role read on the final delivery, or, on the final delivery, a paralegal whose external read, access check or outbox write failed, whose own code is counted too (uac-r2 F2); before it, retried). `miss.notice.no_assignee` still counts "no contact resolves". Logs: ids and codes only.
- **Identity-read fault (uac-r2 ruling b, fixed).** Was: the external gate counted a read that throws as a settled "external", so during an identity outage the assignee and the paralegal were both dropped as external and the Task was marked with nobody told, never retried. Now: `RulesNoticeRequest.ExternalFaultIsTransient` (opt-in, default false), set only on the miss path. With it, a throwing external read throws `NotifyTransientFaultException` (`rules.notify.recipient_external_unverified`) before the final delivery (the Task stays open, retried) and is a skip with that code on it; the code is not a settled refusal, so it sets the fault drop and never triggers the fallback. The skip stays fail closed (nothing written, no access check). The Notify handler does not set the flag: its behaviour and tests are unchanged (a throwing read is still `recipient_external`).
- **Known limit (uac-r2 a).** A person with write access can re-point `sprk_sourceaction` or `sprk_intentkey` on an app-created Task to another engine Action, so another matter's paralegal is resolved. Bounded: the link check still requires a real engine Action whose CreateTask intent matches; that paralegal must pass `CheckAsync` on the TASK (only someone who can read the Task is told, and the notice names only the Task); and the same person could already set the Task's slot assignees.

### 2. Retry window

2 office-local days (`NoticeRetryDays`), unchanged: owner confirmed.

### 3. Wording: nothing a user sees says "missed"

- Option `sprk_event.sprk_completionoutcome` 100000004 is labelled **"Date passed"** (value unchanged) in `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Event/Entity.xml` (label and the option set description), `scripts/rules/Deploy-RulesEventSchema.ps1` (plan label, description, header) and `docs/data-model/sprk_event-related-tables.md`. DEV: see "Open items" (the script never relabels; owner's go).
- The miss notice has no title or body to reword: its envelope is the five identifier properties (407a, ADR-015), and no client renders `rules-notice` yet; the wording is the future renderer's ("Open items").
- Client UI: no string shows the option label or a rules "Missed" (grep of `src/client`, `src/solutions`).
- The system Action type `SYS.TASK.MISSED` is labelled **"Task date passed"** (code unchanged; uac-r2 F1: `EventTypeCatalogSync` writes the label to `sprk_eventtype.Name`) in `content/docketing/catalog/GENERIC.json`, `content/docketing/drafts/catalog/GENERIC.json` and the drafts' generator (`Spaarke.Rules.Migration/Emit/CodeRegistry.cs`). **Release bundles NOT changed (stopped, owner's call):** `releases/2027.Q1-draft/bundle.json` and `releases/2027.Q1-full-draft/bundle.json` still say "Task missed". They are `build-bundle` output with a `bundleHash` (no signing in R1), never hand-edited. A label-only re-cut is not possible from today's tree: rebuilding 2027.Q1-draft from current `content/docketing` gives 82 artifacts (bundle hash `sha256:ddb9100f…`) against the committed 62 (`sha256:de3fe6e3…`, built from `aa79bdb7ec`), so a re-cut is a new release, not a relabel; the 2027.Q1-draft hash is pinned in `RulesStoreTestSupport`, and the 2027.Q1-full-draft hash is named in `task-700-dev-apply-plan.md` (what DEV imports; not checked here, no live access). Until a new release is cut and imported, `sprk_eventtype.Name` for `SYS.TASK.MISSED` stays "Task missed" wherever a current bundle was synced. Needed: the owner's go on cutting a new release (or re-cutting these with the same ids) and importing it. The schema examples (`schema/examples/catalog.*.json`) are test fixtures, not synced, and keep the old label.
- **Re-cut, 2026-12-14 (owner: "Yes build new one"). Decision (b): new release ids; the old releases stay as they are.** Why not (a), regenerating `2027.Q1-draft` / `2027.Q1-full-draft` in place: (1) the release notes say "a new label and id for any change to the content. This id and label are fixed for this bundle" (`releases/2027.Q1-draft/RELEASE-NOTES.md`, Hand-offs); (2) task 210: "a release's content never changes; build a new release id", and the importer answers a different hash under an existing release id with 409 `content_conflict`; (3) DEV applied `docketing/full/2027.Q1-full-draft` (`sha256:ac96b139…`) on 2026-12-10 (`task-700-dev-apply-plan.md`), so an in-place rebuild could never be imported there. No note marks a `*-draft` release as mutable. Naming: the brief's `-draft2` suffix (the notes have no draft-sequence convention; `ReleaseManifest.ValidateIdentity` accepts it; the label keeps "draft" for ADR-015; the importer has no version order, so the label is free).
  - `releases/2027.Q1-draft2/` (`docketing/us/2027.Q1-draft2`, `sha256:25505910e31e993feab26361cf70c5bd85aac9e0814fb22d927654ca434dfaad`, 82 artifacts): vs 2027.Q1-draft, 20 added (task 512: 9 catalogs with 205 Action types, 11 signal maps with 271 entries; no rule), `catalog/GENERIC.json` changed (the label, plus Task types `SYS.HELD_FIELD_CHANGE` from 404 and `SYS.DOCKET_CANDIDATE` from 500b-1), every rule byte-identical.
  - `releases/2027.Q1-full-draft2/` (`docketing/full/2027.Q1-full-draft2`, `sha256:a64fd6b30513bbf596eaf523ce8003f728a7607b6a12217931034be6f48f5a5b`, 1,534 artifacts): vs 2027.Q1-full-draft, only `catalog/GENERIC.json` changed (same three changes); coverage the same but SA114 53 to 55.
  - Both built twice, byte-identical; `RELEASE-NOTES.md` in each folder. Tests: `Spaarke.Rules.Cli.Tests` `RecutReleaseTests` (identity, hash, counts, the exact diff vs the predecessor); `MissWordingGuardTests` now also reads every release folder except the two frozen ones (bundle labels: `SYS.TASK.MISSED` is "Task date passed", no catalog label says miss), with a control that the frozen ones still say "Task missed". Tests pinning the old releases (`RulesStoreTestSupport`, `FullReleaseEvaluationTests`, `ProvenanceAuthTests` and the rest) are unchanged: those files did not change.
  - **Not imported.** DEV still has `2027.Q1-full-draft`, so `sprk_eventtype.Name` for `SYS.TASK.MISSED` there stays "Task missed" until the owner's go on `Import-RulesRelease.ps1 -ReleaseFolder content/docketing/releases/2027.Q1-full-draft2 -Import` (steps and expectations: that folder's `RELEASE-NOTES.md`, "Import").
- Internal identifiers unchanged: `EngineRunKind.Miss`, `MarkMissedAsync`, `task-missed`, the `miss.*` codes, `SYS.TASK.MISSED`, class names.
- **Guards:** `MissWordingGuardTests` (the solution's labels and description, the script's plan and header, the doc row, the envelope's five properties; word match, case-insensitive, with controls: "Dismissed" does not fire) and Pester (`Deploy-RulesEventSchema.Tests.ps1`: the plan says Date passed and no label says missed; an environment still labelled Missed is reported by `-Verify` and stops `-Apply` with exit 2).

### 411e seeding (each break red, restored byte-equal)

| Seed | Break | Red |
|---|---|---|
| E1 | the fallback never runs | 14 (every fallback test, the three no-eligible-assignee cases) |
| E2 | a fault-dropped assignee falls back | 2 (final-delivery fault, 411e and 411d) |
| E3 | the Task's link to its Action not checked | 1 (re-pointed Task) |
| E4 | the paralegal not de-duplicated against refused assignees | 1 |
| E5 | refusals not treated as settled | 3 (refused, external, paralegal-is-refused-assignee) |
| E6 | a fallback read fault not retried | 1 |
| E7 | the fallback's row id not the assignee key | 2 (no double-up, happy path) |
| W1 | old `Entity.xml` | 1 |
| W2 | old schema script | 1 (C#), 2 (Pester) |
| W3 | old data-model doc | 1 |
| W4 | a `title` property on the envelope | 1 |
| W5 | old `ExplanationFormat.Outcome` ("Missed") | 1 |
| W6 | old `RuleText` miss activation ("is missed") | 1 |
| W7 | old miss sweep job description ("Marks open engine Tasks missed") | 1 |
| W8 | old job display name ("Docketing Miss Sweep") | 1 |
| W9 | old `catalog/GENERIC.json` label ("Task missed") | 1 |
| W10 | old `drafts/catalog/GENERIC.json` label | 1 |
| F2 | a paralegal fault counted `fallback_ineligible` | 3 (access unverified, outbox write failed, identity fault; final delivery) |
| F3 | `sprk_sourceaction` dropped from `MissQuery.Columns` | 13 (the column pin and every fallback that resolves a paralegal); with the old double (no projection) only the column pin: 1 |
| B1 | the miss path does not set `ExternalFaultIsTransient` | 3 (identity fault retried; final non-settled; paralegal identity fault) |
| B2 | the flag defaults on | 1 (`NotifyHandlerTests` "externality cannot be read": the Notify path unchanged) |
| B3 | the final-delivery identity fault returns the settled `recipient_external` | 2 |

### 411e gates (2026-12-14, at 98d75d6892)

| Gate | Result |
|---|---|
| Format (`dotnet format whitespace --folder --include`, every changed C# file) | clean |
| Build `src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Filtered unit (`Miss`, `Notify`, `RulesNotice`, `EngineEvent`, `Watch`, `CompletionAction`, `EvaluateAction`; at a9af63e2ec) | 8,100 passed, 4 skipped, 0 failed |
| `Sweeps.Miss` (at 98d75d6892) | 106 / 106 |
| Seam (`FullyQualifiedName~Seam`) | 3,756 passed, 20 skipped, 0 failed |
| ArchTests (full) | first run 3,480 / 3,481: `NoticeGroupGrantsNothingGuardTests` caught `MissNotifier` naming `NoticeGroups.FallbackRole` (fixed in 98d75d6892: own constant, pinned equal by a unit test); re-run 3,481 / 3,481 |
| Pester `tests/scripts/Deploy-RulesEventSchema.Tests.ps1` | 34 / 34 |
| Unit (full) | 65,703 passed, 47 skipped, 0 failed |
| `NotifyHandlerTests`, `NoticeGroupNotifyTests` | unedited, pass |
| Publish size (`dotnet publish -c Release`, zipped, 185 files each; `git archive` of each commit into `C:\tmp\t411e-pub`, removed after) | base 05ca0e6d3c: 44,308,083 B. Branch 98d75d6892: 44,309,416 B (**+1,333 B**) |
| `dotnet list package --vulnerable --include-transitive` (BFF) | no vulnerable packages; no package change |

### 411c: why it stopped, and the options

Owner decision (binding): a passed watch item emits `TaskMissed` with no notice and no mark (so `WatchEvaluator` lapses it); a passed deadline emits it too, keyed (Task, due date), following `CompletionActionEnqueuer`. uac-r2: the watch row passes the K3 rule; `ActionRegarding` comes from the run's recorded Action, never from the row; no outbox row for a watch item.

Why it is not one cohesive change (found in code, 2026-12-14):

1. **No open blocks.** `EvaluateActionJobHandler` (line 478) and `ActionPlanEvaluator` evaluate with `OpenBlocks = []`; the job's remarks say the remedy and close rules wait for task 403's open-block reader, which does not exist. `WatchEvaluator.Resolve` and `DeadlineFamilyEvaluator`'s `on: missed` remedies only act on a listed open block, so a TaskMissed Action with its regarding set would still evaluate to an empty plan. Wiring `Regarding` alone delivers nothing.
2. **Where the regarding comes from.** Nothing stores it: the evaluate payload is `(ActionEventId, RightId, FamilyId?, PassKey?, AsOfDate?)` and the job reads only `sprk_eventtypecode` and `sprk_basedate` from the Action. "From the run's recorded Action, never from the row" needs a choice: (a) derive it from the TaskMissed Action row's own stamps (`sprk_blockid`, `sprk_memberkey`, written by the engine creator at the claim, plus the K3 creator check on that Action row), (b) a payload field (ids only; ADR-004 allows it, but the job "trusts the job, not the row"), or (c) the run record (`RulesRunState`) gains it.
3. **Which right.** The evaluate job needs a `RightId`. The sweep has a Task; `CompletionActionEnqueuer` gets the right from its caller. The sweep would derive it from the source Action's trusted run (`ActionPlanEvaluator.TrustedRightAsync(sourceAction)`), a new dependency of the sweep on the evaluation area.
4. **The query.** Watch items are filtered out of the sweep's read (pass 1 F1a) and skipped by `MissDecision` (`miss.watch_pending`). Emitting for them reverses that filter and the P1 seed, and adds a per-watch-row branch (emit, no notice, no mark: a watch Task stays open until the lapse plan closes it, so it is read again every run; the claim keeps it to one Action, but it is re-read until then).
5. **The Action itself.** The type code (`SYS.TASK.MISSED`, catalog `GENERIC.json`), its base date (the due date, or the office-local miss date), and its parent (the Task's source Action, as `CompletionActionEnqueuer` files under it) are not settled in the notes.

Options for the owner / main session:

- **A (recommended): split.** 411c-1: the open-block reader for the evaluate job (task 403's hand-off) plus `Regarding` from the TaskMissed Action row's engine stamps (option 2a, K3-checked), with tests that a TaskMissed Action lapses a watch item and fires an `on: missed` remedy. 411c-2: the sweep emits (claim keyed (Task, due date), filed under the source Action, right from the source Action's trusted run), including watch rows (query filter reversed, no notice, no mark), with the ArchTest/test that a watch item never gets an outbox row.
- **B:** emission only (411c-2) now, behind its own flag default OFF, accepting that the Actions evaluate to nothing until 411c-1 lands. Not recommended: rows nobody acts on, and the watch items re-read every run.
- **C:** keep 411c waiting until 403's open-block reader exists (it is a dependency of every remedy and close rule, not only misses).

### 411c (2026-12-15): stopped before code, two settings still open

Branch `work/spaarke-rules-engine-r1-t411c`, from master 396ea25d18. Owner decisions and the 411c-1/411c-2 split were given; uac-r2's conditions were given. No code written: the brief says to stop on exactly these two points.

1. **Where the open blocks come from is not settled.** Task 403's open-block reader does not exist (`EvaluateActionJobHandler`, `ActionPlanEvaluator`, `InteractiveRulesService` all pass `OpenBlocks = []`). The 403 notes leave the source open ("a right stamp on engine rows, or IP's regarding link"), and Q-404-1 names the same gap. Engine rows are filed under their source Action (`sprk_regardingevent`, `sprk_sourceaction`) and carry no right (`EngineEventCreator.BodyOf` sets no `sprk_regardingipright`). Options:
   - **R1, narrow (the regarding's block only):** for an Action with a `Regarding`, list the one block it names: engine Tasks with `sprk_blockid` = the regarding block, each K3-checked (engine-stamped and `IsAppCreated`), rule key and version from their stamps (they must agree), open if any member is open work, base date from the block's source Action. Read app-only. A block id is a hash of its creating Action, so every member shares one source Action, and the right comes from that Action's trusted run. This covers the watch lapse and `on: missed` remedies. It does not give 403's general hand-off: closes by a later Action from outside still see `[]`.
   - **R2, general (by right, two reads):** the right's Actions (`sprk_regardingipright`), then the engine Tasks whose `sprk_sourceaction` is one of them, each K3-checked. This covers every Action. It needs uac-r2's ruling on whether a User-origin Action's right link can be trusted: the regarding lock freezes it only on origin System and Engine rows, so a person who re-files their own Action moves its blocks to another right.
   - **R3, stamp the right on engine rows at create** (from the source Action's trusted run), then read by it. This needs a creator change, a backfill of existing rows, and possibly schema. It also settles Q-404-1's target gap and the timeline's reader (below).
2. **Reversing the pass-1 watch filter is not safe today.** No CloseTask handler is registered (Q-404-1 open; `RulesModule.EventOutcomes.cs`): the executor holds every CloseTask (`HeldNoHandler`) and writes nothing. A TaskMissed about a watch item would record the lapse system Action, but the item's NotApplicable close would be held, so the watch Task stays Open with no mark (owner rule). With the filter reversed, every passed watch item is read on every run (every 15 min) indefinitely. The emission claim stops a second Action, but the reads go on. The cursor prevents starvation, but the 10,000-rows-per-run budget is shared, so real misses slow down as the stale set grows. Options:
   - **W1:** keep the filter, and the watch half of 411c-2, until Q-404-1 lands. Deadline emission can go ahead.
   - **W2:** reverse the filter now and accept the re-reads as a known limit until Q-404-1 lands. This has a cost on every run, and nothing is marked.
   - **W3:** reverse it with a cheap "already emitted" skip. That is still one read per watch row per run, or a new query join on the claim row, which is new surface needing §11 justification.
   - **Recommendation:** R1 + W1. 411c-1 would be the regarding-scoped block reader plus `Regarding` from the TaskMissed Action's own stamps, and the `on: missed` remedy test (the watch lapse test asserts the lapse Action and a held close). 411c-2 would emit for deadlines only, and watch emission follows Q-404-1.

**Seen in passing, not verified.** `ActualEventReader` (task 420) reads a right's events by `sprk_regardingipright`, which engine-created rows are not given by the creator. Unless field mapping fills it from the parent Action (data, not code; not checked here), the timeline lists no engine Tasks and `OpenBlocksOf` is always empty. This is worth one check on DEV.

### 411c R3 (2026-12-15): S1 done; S2, S3 and 411c-2 stopped on four points

Branch `work/spaarke-rules-engine-r1-t411c` (worktree `spaarke-wt-rre-t411c`), from master 396ea25d18. Owner decisions of 2026-12-15 (R3: a new engine-owned, writer-only lookup `sprk_engineright`, set once at create; no IP columns on Tasks; no family stamp; W1; freeze, flag, void and re-docket; no backfill, DEV has 0 engine rows) and uac-r2's eight conditions were given. Design memo: the Fable R1/R2/R3 review of 2026-12-15. Nothing pushed; nothing live.

**S1 (schema), done.**
- `scripts/rules/Deploy-RulesEventSchema.ps1`: `sprk_engineright` (schema `sprk_EngineRight`, display "Engine Right"), a lookup to `sprk_ipright`, relationship `sprk_ipright_event_engineright`, delete = RemoveLink (the script's pattern), not field-secured (task 700 §8), in the provenance group. Additive; the script still never deletes, retypes or relabels.
- SpaarkeMaster: the attribute in `Entities/sprk_Event/Entity.xml`, the relationship in `Other/Relationships/sprk_ipright.xml` (the referenced table's file, as `sprk_document_event_sourcedocument` sits in `sprk_Document.xml`) and in `Other/Relationships.xml`. Nav pane: DoNotDisplay.
- `docs/data-model/sprk_event-related-tables.md`: the column and its name column, planned, not applied.
- `task-700-dev-apply-plan.md` §8: added to the K3 list.
- **-Verify on DEV** reports exactly `sprk_event.sprk_engineright does not exist` (exit 1) until the owner's go; a lookup to another table is reported as `does not target sprk_ipright`; -Apply refuses to create it where `sprk_ipright` does not exist (the shared `Add-Lookup` check). Pester: 37 / 37 (34 before, 3 new).
- **Seed S1-a** (the spec without `Target`, so a self-lookup): 4 red (the -Apply target pin, the DEV-shaped verify-apply-verify case, the missing-table case, the wrong-target case); restored byte-equal.

**Stopped, with options (the brief: stop a slice when the code contradicts the memo or a choice is not settled).**

1. **Condition 5 and the engine's own Actions.** The memo and the brief say "Engine Actions keep `sprk_regardingipright` as today". In code, the engine writes it on no row: `EngineEventCreator.BodyOf` (EngineEventCreator.cs:205-250) sets only `sprk_regardingevent` and `sprk_sourceaction`, `OutcomeColumns` (:582-585) does not allow it, and the completion Action (CompletionActionEnqueuer.cs:220-228) carries only a name, a type code and a base date. Only a DEV field mapping could fill it (data; not checked, no live access). Condition 5 as written ("refuse when the Action has no right link") would refuse every completion Action (FR-07, the renewal chain) and every TaskMissed Action 411c-2 creates. Options:
   - **(a), recommended:** the job reads an ENGINE Action's right from its own `sprk_engineright` (trusted only when `IsEngineStamped` and `EngineTaskRow.IsAppCreated`), and a person's Action's right from `sprk_regardingipright`; it refuses (coded, logged, no stamp) when the Action has neither, or when the payload names another right. No IP column is written; the engine's own anchor carries its own Actions.
   - (b) the creator also writes `sprk_regardingipright` on engine Actions. New behaviour (not "as today"), on a column people can write and that follows a re-file.
   - (c) confirm on DEV whether field mapping fills `sprk_regardingipright` on a child `sprk_event` from its parent; if it does, (b) is the de-facto state today, and condition 5 still fails closed wherever the mapping is absent.
2. **Condition 6 cannot be built on master.** "The stored canonical inputs", their status, run key and hash are IP 037b's run row (ip-contract-alignment.md §16: members with a run key and a status; "the stored inputs are replayed"). No such table or seam exists in `src/server` (no `IpFamilyWizard*`, no wizard run reader). Options: (a) wait for IP 037b b1 and b3 on master and read that row through an in-process seam (app-only), refusing on a status, run-key or hash mismatch; (b) read the engine's own run record (`RulesRunState`: run id `RunIdFor(action, right, "ipmember")`, status, plan hash). Not recommended: for an `ipmember` job that record is written from the message's right, so it is not an independent source. (c) Until (a): `ipmember` runs stay untrusted for recalculation (today's `RightNoRun`), and condition 5 governs the `ipmember` job like any other pass.
3. **S2: where two of the four create sites get their right.**
   - **Recalculation apply** (RecalculationService.cs:486 `ClaimOnlyRow.Create`; and the held change reached through :440 → UpdateFieldHandler.cs:273 → HeldFieldChange.cs:137). The stored change set (`ChangeSetItem`) carries no right, and apply is a later run a person starts. Options: (a) re-derive per source Action at apply (`ActionPlanEvaluator.TrustedRightAsync`; refuse the item on RightLinkMismatch or RightNoRun, which is the R3 "flag"); (b) **recommended:** the matched Task's own `sprk_engineright` (freeze), K3-checked, the item refused when it has none; (c) store the right in `ChangeSetItem` at compute (the stored set and its hash change).
   - **CompletionActionEnqueuer** (:220): `RecordedTaskOutcome.RightId` comes from its caller. (Corrected, uac-r2 S2 pass 1 F4: `ClosureService.cs:427` (`RecordCompletionAsync`) DOES call the enqueuer, with the right from `RightSource`. It is closed today only because `RightSource` defaults to `NoActionRightSource`, which answers Unavailable, so no close reaches it in production until a right source is wired.) Options: (a) the caller's right, as the memo says; (b) **recommended:** the completed Task's `sprk_engineright` (K3-checked; the Task is already checked at :177 and :208), refused when it is absent or disagrees with the caller's.
   - The other two sites are settled: `PlanExecutor.ClaimOf` (:327) and the executor's UpdateField held change take `PlanExecutionRequest.RightId`.
4. **Size.** S2 (four sites, conditions 1, 2, 5 and 7, seeds), S3 (a reader, the grouping extracted from TimelineService.cs:328-349, condition 3 and condition 4's three must-fires) and 411c-2 (emission keyed (Task, due date), its claim, the job hand-off) each need their own agent run with seeding.

**Proposed split (after the rulings on 1 and 3):** one run for S2 (conditions 1, 2, 5 and 7); then one for S3 (411c-1; conditions 3 and 4) on S2; then one for 411c-2 on S3. Condition 6 waits for IP 037b on master. Condition 8 (the K) goes in each PR text; it is in task 700 §8 now.

**Gates (S1; no BFF code changed, so no build, format or publish delta applies):** Pester `tests/scripts/Deploy-RulesEventSchema.Tests.ps1` 37 / 37; ArchTests (full) 3,481 / 3,481; the unit tests that read the changed files (`MissWordingGuardTests`, `EventReadPathTests`, `CandidateStorageContractTests`, `RecordTableRulesTests`, `DecisionActionExecutorsTests`, `EventDateOnlyTests`, `EventStatus*`, `EngineEventColumns*`) 432 / 432; the three XML files parse.

**DEV apply (owner's go; not run here).** `pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Verify` (expect exit 1 naming only `sprk_event.sprk_engineright does not exist`; if it also names the 100000004 label, the 411e relabel comes first, see "Open items"), then `-WhatIf` (expect one WOULD CREATE: `sprk_engineright (Lookup -> sprk_ipright)`), then `-Apply` (creates the lookup and relationship `sprk_ipright_event_engineright` in SpaarkeMaster, publishes `sprk_event` only), then `-Verify` exit 0. No row is written, no backfill (DEV has 0 engine rows), and no privilege changes. uac-r2 pass 1 reviews this before the go; pass 2 reads the post-apply `-Verify` and confirms the column is not on any form or view and not field-secured yet (task 700 §8).

### 411c R3 S2 (2026-12-15): the creator stamps `sprk_engineright`; done

uac-r2's rulings of 2026-12-15 settled the S1 stop points: **(A)** option 1(a) for the evaluate job's right source; **(B)** option 2(c): `ipmember` runs stay untrusted for recalculation until IP 037b's run row is on master ([#4340](https://github.com/spaarke-dev/spaarke/issues/4340), pass key `ipmember`), and condition 6 of that issue is not built; **(C)** option 3(b) for recalculation and the completion enqueuer: the Task's own `sprk_engineright`, K3-checked, refused when absent, never a fallback. S2 built only these. Nothing pushed; nothing live; no Api/Mcp or Timeline change.

**What changed (BFF, `Services/Rules` only).**
- `EngineEventColumns`: `EngineRight` (`sprk_engineright`, to `sprk_ipright`) is in `WriterOnly` and `IdentityStamps` (condition 1), so `RecordTableRule.WriterOnlyColumns` refuses it to every caller create and PATCH, in every key form (clean 403, condition 3), field mapping skips it, and the writer never stamps it (condition 2). `ReadEngineRight(row, app)`: the right of an engine row only when `IsEngineStamped` and `EngineTaskRow.IsAppCreated` (K3).
- `EngineEventCreate` names its right; `BodyOf` binds `sprk_EngineRight@odata.bind` once and throws on an empty id (condition 2).
- Create sites (ruling C, condition 6): `PlanExecutor.ClaimOf` passes the job-verified `PlanExecutionRequest.RightId`; recalculation apply and rollback read the matched Task's own right (`TaskEngineRightAsync`) for its held change and claim row; `CompletionActionEnqueuer` uses the completed Task's own right and refuses a caller right that differs. Codes: `rules.recalc.task_engine_right_untrusted`, `rules.recalc.task_not_found` (claim-only Task deleted since compute), the writer's `engine_write.not_engine_event` / `not_engine_task` for a K3 failure, `rules.field.no_engine_right`, `rules.completion.engine_right_untrusted`, `rules.completion.right_mismatch`.
- Evaluate job (ruling A, condition 5): step 1b reads the right from the Action: an engine Action (origin Engine, or any stamp, or an engine right present) gets its own `sprk_engineright` under K3, a person's Action its `sprk_regardingipright`. `rules.evaluate.engine_action_untrusted`, `engine_right_missing`, `right_absent`, `right_mismatch` (payload names another right): logged ids only, Poisoned, before this delivery starts or resumes a run; a run an earlier delivery left open is written Failed with the code (retryable if that write fails); a completed run is left alone. The verified right seeds the run, the facts and the executor. Nothing writes `sprk_regardingipright`.
- `ActionPlanEvaluator` (ruling B): a right whose only intact run is an `ipmember` pass is `rules.recalc.right_run_ipmember` (final, counted), not `right_no_run`.
- ArchTest `EngineRightStampGuardTests` (condition 4): only `PlanExecutor`, `ClaimOnlyRow`, `CompletionActionEnqueuer` and `HeldFieldChange` build an `EngineEventCreate`, none re-points its right; a right reaches them only from the job, the interactive right source, recalculation's Task read and `UpdateFieldHandler`; the column is named in `src/server` only by nine listed Rules files, never `EngineEventWriter.cs`; the bind is no filing lookup, family edge, lineage or core-ancestor lookup, and `sprk_ipright` is no ownership parent. Each pin has must-fire and must-not-fire controls.

**Condition 7 (K, goes in the PR text).** Until task 700 §8 field-secures the column, a person with Write on an engine row can change `sprk_engineright` (and forge consistent stamps) in the model-driven app. Limited by the engine-stamped, app-created check (qualified, K-1 below: "app-created" is the BFF application identity, not the engine, and a person's native Write on another app-created row can still add the stamps), it affects engine decisions only, and it fails toward alerting: since the S2 pass-1 fix a Task whose own right differs from its Action's trusted run right is refused in recalculation compute, apply and rollback with `rules.recalc.task_engine_right_mismatch` (logged ids only, counted), the completion enqueuer refuses a caller right that differs from the Task's (`rules.completion.right_mismatch`), and the evaluate job refuses a payload right that differs from the Action's; none silently evaluates or stamps under another right.

**Known limits.** K1 deploy order: S1's `-Apply` must run on an environment before S2 ships there (every evaluate job selects the column and every engine create binds it). K2 `InteractiveRulesService` passes `request.RightId`; closed today because `NoActionRightSource` answers Unavailable; when it is wired, use `EvaluateActionJobHandler.ActionRightOfAsync`. K3 one more read per Task in apply and rollback (bounded by `MaxItems`). K4 untested branches: an Action with a lone stamp and no origin (`ClaimsEngine`), the `FailOpenRunAsync` Superseded and read-fault branches (same shape as `FailAsync`'s, which is tested). K5 a read or write fault with no open run in the gone-Action or refused path now retries to the delivery limit instead of poisoning at once.

**Out of scope, found (for S3/S6).** `ActionPlanEvaluator`'s link check compares `sprk_regardingipright` with the run's right, so engine Actions (completion now, TaskMissed in 411c-2) always come back `RightLinkMismatch` in recalculation. Pre-existing, fails closed. (Corrected, uac-r2 S2 pass 1 F4: the producer exists, `ClosureService.cs:427` calls the enqueuer; no completion Action reaches production because `RightSource` defaults to `NoActionRightSource` until one is wired.)

**Stopped and reported: binding `sprk_eventtype_ref` at create (coordinator's addition).** Confirmed: `EngineEventCreator` writes only `sprk_eventtypecode`; `ReportByVersionService` expands `sprk_EventType_Ref($select=sprk_catalogkind)` and counts Task kind only, so engine Tasks count zero today. Not built, because two design choices are open: (1) `HeldFieldChange` creates rows with type code `SYS.HELD_FIELD_CHANGE`, which has no catalog row, so fail-closed on a missing type row would refuse every held change (exempt `SYS.*`? bind only catalog codes? create without the bind?); (2) the confirm path (`EngineEventWriter.ConfirmAsync`, a held CreateTask item confirmed into a Task) writes `sprk_eventtypecode` on UPDATE, and `EngineEventRegardingLock.LockedColumns` locks the type lookup after create, so binding there is an update-path change. Resolution by alternate key (`sprk_eventtypecode`, app-only) or by the deterministic id (`ReleaseManifestRow.EventTypeIdFor(kind, code)`) is the third choice.

**§10 placement.** All in existing `Services/Rules` files of `Sprk.Bff.Api` (the engine's own write and run paths); no endpoint, DI registration, package or background work added. Publish-size delta: base 45,406,716 bytes (master BFF at merge base 396ea25d18; S1 changed no BFF code), head 45,411,867 bytes (7635502855): **+5,151 bytes** (about 45.4 MB, under the 60 MB ceiling). Command `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/ -r linux-x64 --self-contained false`, each from a fresh `git archive` tree at a short path (`C:\tmp\p411b`, `C:\tmp\p411h`); `Compress-Archive -CompressionLevel Optimal` over `deploy/api-publish/*`, PDBs included. No package change, so no new CVE.

**§11 (new surface: the column's constants and `ReadEngineRight`, the codes, `TaskEngineRightAsync`, `ActionRightOfAsync`, `FailOpenRunAsync`).** Existing: `EngineEventRegardingLock.RightColumn` (a person's filing right, which follows a re-file and people write) and `EngineTaskRow.IsAppCreated` / `IsEngineStamped` (reused, not copied). Extension: the K3 helpers are extended by one read (`ReadEngineRight`) rather than a new trust check; `FailOpenRunAsync` is `ActionGoneAsync`'s close, extracted so the refusal shares it. Cost of doing nothing: without them an engine row's right is whatever the queue message or a person's filing lookup says, which is what rulings A and C forbid.

**Seeding (each break in real code, the run red, the code restored byte-equal; md5 checked).**

| Seed | Break | Red (and only these) |
|---|---|---|
| A | `EngineRight` out of `WriterOnly`; the job takes the payload's right with no check; `ipmember` alone reads `right_no_run` | 29: condition 1 registry test; condition 2 field-mapping skip and generic updates (5 cases); condition 3 PATCH (2), POST, person create, chat tool (2), every identity and key form (5); condition 5 mismatch, missing, absent, K3 theory (6), engine mismatch; ruling B must-fire |
| B | `BodyOf` accepts an empty right; `HeldFieldChange` accepts one; the enqueuer uses the caller's right; recalculation falls back to `sprk_regardingipright` | 6: condition 2 creator test; condition 6 completion mismatch and missing, held write, apply, rollback |
| C | a 5th `EngineEventCreate` builder in `EngineEventWriter.cs`; `sprk_engineright` named in `RecordFamilyEdges.cs` | 2 ArchTests: builders pin, source pin |
| D (pass 1 fixes) | no close of an open run on a refused redelivery; Action read without the right columns; deleted claim-only Task coded untrusted | 4: redelivery must-fire and must-not-fire, column pin, `task_not_found` |
| E (pass 1 F2-a) | `ClaimOnlyRow.Create` called from `RollbackService` | 1 ArchTest: origin pin |
| F (pass 2 fixes) | an unwritable Failed mark poisons; an unstamped Task coded `not_engine_task` | 2: retry test, `not_engine_event` test |
| G (pass 2 F2) | `EngineRight` named in `Closures/ClosureService.cs` | 1 ArchTest: source pin |

Every must-not-fire stayed green in every seed. The runtime "files nothing" pins (`IsFilingLookup`, family edges, lineage, core-ancestor, ownership parents) were not seeded in BFF code (K3: the source pin fires first for any of those maps naming the column); their must-fire control is the filing check on `sprk_regardingevent`.

**uac-r2 passes.** Pass 1 (adversarial, Opus): 2 F1 (an open run left by a refused redelivery; wrong code for a deleted claim-only Task) and 3 F2 (origin pins; a test double returning whole rows; duplicate code tests), all fixed in 4d8bbb9460 and seeded (D, E). Pass 2 (adversarial, Opus): pass-1 fixes confirmed; 2 low F1 (an unwritable Failed mark poisoned the delivery; an unstamped Task coded `not_engine_task`) and 1 F2 (the source pin allowed the whole Rules folder), fixed in fd80dced7a and seeded (F, G); a scoped re-check of that diff (Sonnet) found it clean apart from a stale comment, fixed.

**Gates (S2).** Format (`dotnet format whitespace --verify-no-changes` on every changed `.cs`): clean. BFF build: 0 warnings, 0 errors. Filtered unit run (`EngineEvent|Evaluate|Recalculation|CompletionAction|HeldField|ClaimOnly|PlanExecutor|RecordCreation|WriterOnly`): 2,635 / 2,635 before the review fixes; the wider Rules, RecordCreation, WriterOnly, EngineEvent and SecureChildOwnership run 6,446 / 6,446 after them. Seam (`Seam.Rules`, `Seam.RecordCreation`, `Seam.ChildRecords`): 709 / 709. ArchTests: 3,487 / 3,487 (full, before the review fixes); the engine-right and engine-writer guards 19 / 19 after them. Full unit suite: 65,832 passed, 1 failed, 47 skipped (35 min, shared machine); the failure is `ProvisionProjectIdempotencyTests` (a known load flake), 55 / 55 when run alone.

### 411c R3 S2b eventtype_ref (2026-12-15): the creator binds `sprk_eventtype_ref` at create; done

uac-r2's ruling of 2026-12-15 on the S2 stop. Built exactly that; nothing pushed, nothing live, no package or DI change.

**What changed (`EngineEventCreator.cs` only, BFF).**
- When an engine create's ordinary columns carry `sprk_eventtypecode`, the creator reads the `sprk_eventtype_ref` row of that code and binds it (`EventTypeBind` = `sprk_EventType_Ref@odata.bind`, plus a `MappedLookup` so the one server create sees it as it sees the engine right). A claim-only row and a held item carry no code at create, so they read nothing and bind nothing.
- **Resolution: by the alternate key, not the deterministic id.** `ResolveEventTypeAsync` asks one app-only query (`sprk_eventtypecode` equal, TopCount 2) through the creator's existing `IGenericEntityService` (constructor unchanged; the S2 "takes no notifier" pin holds). Why not `ReleaseManifestRow.EventTypeIdFor`: the catalog sync adopts a hand-maintained row of the same code and keeps its id, and the Task row has a fixed one, so the id of a code is the row's only when the sync created it; a read by that id would miss adopted rows and cost the same single read. The code is the table's alternate key (one row per code, compared without case), so it is the row's real identity. Cost: one read per distinct code per creator instance (scoped: one job delivery), found or not; a fault is never kept.
- **No row:** created WITHOUT the bind, never a block. Logged with the stable code `rules.event_type.not_found`, run id and source Action id only (no code text, ADR-015). Information for the engine's own `SYS.*` codes, Warning for any other code (a catalog code with no row means the sync has not applied its release). Two rows holding one code (alternate key absent): bound to neither, `rules.event_type.ambiguous`.
- **Read fault (my call, outside the ruling's wording; say if you want it the other way):** `rules.event_type.read_failed`, nothing written, `Unavailable` (the executor retries the delivery). Reason: the lookup is locked after create, so a row created unbound because of a transient fault would stay uncounted forever; a missing row is a stable fact, a fault is not. Cancellation propagates.
- An outcome naming the type lookup in any key form is refused as the creator's own (`OwnedByTheCreator`), as the engine right and the assignee slots are; `OutcomeColumns` is unchanged.
- **Unchanged by ruling:** the confirm path (`EngineEventWriter.ConfirmAsync`) still writes `sprk_eventtypecode` as text on update and never the lookup (locked after create by `EngineEventRegardingLock`). No update path was added.

**Finding for S3/S6 (not built).** A held item is created with only a name; its type code arrives on confirm (update), so a Task a person confirms from a held item stays unbound and `ReportByVersionService` still counts it zero. Only Auto-gated rule Tasks (created with their code) are bound. Closing this needs a create-time type for held items or a repair path (an update the lock refuses today); it is a design choice for uac-r2.

**Finding (the ruling's example).** `SYS.HELD_FIELD_CHANGE` and `SYS.DOCKET_CANDIDATE` are catalog Task types from release `2027.Q1-draft2` on (`content/docketing/catalog/GENERIC.json`; the older `2027.Q1-draft` and `2027.Q1-full-draft` bundles lack them). So a held change is bound once a release at or after draft2 is applied and synced, and unbound (Information log) before that. The test pins "a row exists exactly when the applied release lists the code".

**Tests (each seeded).** Unit `EngineEventCreatorEventTypeTests` (12: resolver found / without case / not found / two rows / fault / cancelled, outcome naming the lookup refused in four key forms, body carries text and no bind, confirm never names the lookup, kind agreement over every committed release plus its must-fire control). Seam `RecordCreationServicePipelineSeamTests.EngineEventType` (8, through the real one server create: bound when the row exists, unbound plus coded log when missing, two rows, a fault is Unavailable, no code means no read, one read per code, and `ReportByVersionService` counts an engine Task created through the creator but not an unbound one or one bound to an Action type). ArchTest `EngineEventTypeBindGuardTests` (3: the bind is named in `Services/Rules` only by the creator and the lock, with must-fire and must-not-fire controls; the bind files nothing).

**Kind agreement (the ruling's data test).** For each of the four committed releases: the catalog synced (with the reference seed's hand-made rows present, so adoption is exercised), then every Task type code resolves to a row of kind Task and every Action type code to a row of kind Action. Reads the catalog from `content/docketing/releases/*/bundle.json` and the seed from `scripts/seed-data/reference/sprk_eventtype_ref.json`.

**Seeding (each break in real code, run red, restored byte-equal; md5 checked).**

| Seed | Break | Red |
|---|---|---|
| A | the bind and its lookup not written | 3: seam bound, by-version count, one-read-per-code |
| B | a missing or ambiguous row refuses the create | 3: seam unbound-and-coded, two rows, one-read-per-code |
| C | a read fault swallowed as "no row" | 2: seam fault is Unavailable, resolver fault |
| D | the type lookup not refused as the creator's | 4: outcome naming the lookup, every key form |
| E | `EngineEventWriter.ConfirmAsync` writes the bind | 2: confirm unit test, ArchTest source pin |
| F | the catalog sync gives rows the wrong kind | 1: kind agreement |

The runtime "files nothing" pin was not seeded (as in S2: the source pin fires first for a map naming the column).

**Gates (S2b).** Format (`dotnet format whitespace --verify-no-changes` on every changed `.cs`): clean. BFF build `-warnaserror`: 0 warnings, 0 errors. Filtered unit run (`EngineEvent|EventType|ReportByVersion|Recalculation|CompletionAction|HeldField`): 657 / 657. Seam (`Seam.Rules`, `Seam.RecordCreation`): 687 / 687 (`Seam.Rules` alone 62 / 62). ArchTests (full): 3,492 / 3,492. No package change, so no publish-size delta or new CVE; no DI, endpoint or background work added (section 10 placement: existing `Services/Rules` file). Section 11: existing is the creator's own read of the source Action (reused reader, no new service); the cost of doing nothing is the S2 stop (engine Tasks count zero, read as kind Event).

### 411c R3 S2 pass-1 fixes (2026-12-15): recalculation refuses a mismatched right; the evaluate producer is pinned

uac-r2's S2 pass-1 findings, built as new commits after the eventtype_ref slice (no amend, nothing pushed, nothing live).

**F2, ruling C: recalculation never refused a mismatched right.** `TaskEngineRightAsync` took the Task's own K3-checked `sprk_engineright` and stamped held changes and claim rows with it, without comparing it to the source Action's trusted run right. A person who edited the column natively from R to X got X-stamped rows under a recalculation run under R. Now:
- `ActionPlanEvaluation` carries `RightId` (the trusted run's right, from `ActionPlanEvaluator.TrustedRightOfAsync`; `Evaluated(plan, release, rightId)`), `RecalculationJobHandler` passes it to `RecalculationInput.ActionRightId`.
- **Compute:** a matched Task whose `ReadEngineRight` differs from the Action's right is in no item (not Changed, not ClaimOnly, not Superseded, and its intent is not planned Created under another Task); it is counted in the error count (a secure Task only as waiting, F4-1 as for the other per-Task errors), and logged once per Action as `rules.recalc.task_engine_right_mismatch` with run and Action ids only. A Task with no trusted right is not decided here; apply refuses it with its own code (`task_engine_right_untrusted`).
- **Carry:** `ChangeSetItem.ActionRightId` on Changed and ClaimOnly items (additive optional parameter on the two factories; an empty id is a `Problem()`); the stored report `spaarke.rules.recalculation-report/2` gains an optional `actionRight` per line (additive; `UnmappedMemberHandling.Disallow` is unchanged, an earlier /2 report still reads). Persisted-format change: flagged for the owner.
- **Apply and rollback:** `TaskEngineRightAsync(..., actionRightId, ...)` refuses (`Refused`, `rules.recalc.task_engine_right_mismatch`, ids only, nothing written, no held change, no claim row) a Task whose trusted right is not the item's `ActionRightId`, and a change set that carries none (a report stored before this fix is refused for every Task, never trusted). Both call it with the Task's first item's right. Apply and rollback still have no production caller (S6).
- Why carry rather than re-derive at apply: `ActionPlanEvaluator.TrustedRightAsync` scans runs per Action (an unindexed large-text read) and would make apply's trust depend on a later evaluation; the right the change set was computed under is the one apply must match.

**F2, ruling A: a person's Action is not user-checked.** `EvaluateActionJobHandler` reads a person's Action's `sprk_regardingipright` app-only (EvaluateActionJobHandler.cs:967-971), so the job is as trusted as its enqueuer. It is not live: the only producer is `CompletionActionEnqueuer` (a completed engine Task's own right). New ArchTest `EvaluateActionProducerGuardTests` pins `EvaluateActionJobHandler.CreateJob` and `new EvaluateActionPayload(` to `EvaluateActionJobHandler.cs` and `CompletionActionEnqueuer.cs` (must-fire and must-not-fire controls; a doc cref or comment is not a call). **Known limit K (rule for the future): any producer of an evaluate job for a person's Action (an endpoint, an intake, a tool) must check the person's right as the user (`CallerRecordAccessProbe`) before it enqueues, and is added to the pin in the same change with that check tested.**

**F4, corrections.** (1) Two lines above said no production caller of the completion enqueuer exists; wrong: `ClosureService.cs:427` (`RecordCompletionAsync`) calls it. It is closed today only because `RightSource` defaults to `NoActionRightSource` (answers Unavailable), so no close reaches it until a right source is wired. Both lines carry the correction. (2) `EngineEventColumns.EngineRight`'s comment and condition 7 above claimed a forged value "fails toward alerting"; that is now true for recalculation (fix above), and both now say what stops it where. (3) The "`createdby` cannot be forged" wording is qualified by K-1.

**Known limits (uac-r2, verbatim in substance).**
- **K-1.** "App-created" means the BFF application identity, not the engine. A person with native Write on another app-created `sprk_event` can add origin 5, the stamps and `sprk_engineright`, and pass K3 until task 700 section 8 field-secures them. The BFF routes refuse all of it.
- **K-2.** After a native edit, the right on an Action or at completion is bounded by the `right_mismatch` checks (the evaluate job's payload-vs-Action check, the enqueuer's caller-vs-Task check, and now recalculation's Task-vs-Action check); X itself is bounded only by Append To on the right.
- **K-3.** A refused redelivery leaves the earlier delivery's executed effects, with the run marked Failed, coded and counted.

**Tests (new; each seeded).** Unit `RecalculationEngineRightMismatchTests` (8): compute leaves a mismatched Task out and counts it, with the code logged and the person's right not logged; compute carries the right on every item and the stored report round-trips it (must-not-fire); apply refuses a Task whose right changed since compute (Changed and ClaimOnly, nothing written or created); apply refuses a change set carrying no Action right; apply refuses a set naming another right; rollback refuses a Task whose right changed since apply; apply and rollback of a matching Task are not refused; an empty Action right is not a valid item and the code is in `RecalculationCodes.All`. Plus: the evaluator test asserts `RightId`, the job handler test asserts the stored set carries it, and the `ChangeSetItem` property pin lists `ActionRightId`. ArchTest `EvaluateActionProducerGuardTests` (2).

**Seeding (each break in real code, the run red, the code restored byte-equal; md5 checked).**

| Seed | Break | Red |
|---|---|---|
| A | compute's mismatch test removed | 1: compute leaves out and counts |
| B | `TaskEngineRightAsync` trusts any right | 4: apply (changed and claim-only), no-right set, other right set, rollback |
| C | rollback ignores the mismatch refusal only | 1: rollback |
| D | the report drops `actionRight` | 1: carry and round-trip |
| E | a set carrying no right is trusted | 1: no-right set |
| F | a stray `EvaluateActionJobHandler.CreateJob` caller file under `Services/Rules` | 1: the producer pin |

**Gates.** `dotnet format whitespace --verify-no-changes` on the changed `.cs` files: exit 0. BFF `dotnet build -warnaserror`: 0 warnings, 0 errors. Unit, filtered `Recalculation|Rollback|Evaluate|CompletionAction|EngineEvent|WriterOnly`: 1,498 / 1,498. Seam `Seam.Rules`: 62 / 62. ArchTests full: 3,493 / 3,494, the one failure being `EngineRightStampGuardTests` condition 4 naming a comment in `ChangeSet.cs` (reworded); the pinned groups (engine right, engine type bind, writer callers, producer pin) re-run 24 / 24. No package, DI, endpoint or background change, so no publish delta.

**Found, not fixed.** (a) Apply and rollback have no production caller yet; the carry and the refusal are proven through the service tests only. (b) A change set stored by an earlier build (no `actionRight`) is refused wholesale at apply; none exists outside DEV tests.

### 411c R3 S2 pass-2 fixes (2026-12-15): IL pins, the type-kind check, the by-version SYS exclusion

uac-r2 pass 2 on S2 at `2f5e97ee1c`: CHANGES, small, no F1. New commits only.

1. **F3, the producer pin is read from IL.** `EvaluateActionProducerGuardTests` no longer scans text. Outside `EvaluateActionJobHandler`, `EvaluateActionPayload` and `CompletionActionEnqueuer`, no BFF method references `EvaluateActionJobHandler.CreateJob` (a call or a method group), the `EvaluateActionPayload` constructor (a target-typed `new(...)` too), or loads the string `"rules.evaluate"` (written out or folded from `JobTypeName`). One must-fire control per form (call, aliased method group, target-typed payload, hand-built `JobContract` with the constant, with the literal) and must-not-fire controls (a `nameof`, another handler's `CreateJob`). Not visible to it: a payload deserialized by the runtime, a job type assembled at run time.
2. **F3, the type-bind pin** now also matches `"sprk_eventtype_ref"` as a quoted lowercase literal (the SDK `fields[...] = new EntityReference(...)` form; case-sensitive, so the PascalCase `$expand` navigation of a read does not match) and `_sprk_eventtype_ref_value`; `Services/Rules/Catalog/*` is excluded (it uses the name as a table). New must-fire controls for both forms and a Catalog must-not-fire.
3. **F3, "a fault is never kept"** is tested through the real create: the first read faults (Unavailable), the retry reads again and binds, two reads in all.
4. **F4, `ChangeSet.Problem()`** requires one `ActionRightId` per source Action across its Changed and ClaimOnly items (a mix of a right and none is a problem too; all none is the earlier-report shape, valid, refused at apply); two Actions may differ. Tests: two must-fire sets and a must-not-fire.
5. **K-b, done at runtime.** The bind query selects `sprk_catalogkind` in the same one read. A Task create (`IsTask`) over an Action-kind row, and any other typed create over a Task-kind row, is created unbound with `rules.event_type.kind_mismatch` (Warning; run and source Action ids only, no code text). It never blocks docketing. The offline kind-agreement test stays as the content-side check.
6. **Product decision on F2-1 (uac-r2): held-change rows are not rule Tasks.** `SYS.HELD_FIELD_CHANGE` now binds to a Task-kind row (catalog draft2 on), so `ReportByVersionService` would have counted held changes as rule Tasks. The report now selects each row's own `sprk_eventtypecode` and skips a row whose code starts with `SYS.` (bound or not), as it counted them 0 before. Tests: a held-change row bound to a Task-kind row is not counted, a rule Task created beside it is.

**Known limits (uac-r2 pass 2).**
- **K-a.** The change set carries the Action's trusted run right (`actionRight`, accepted). **Condition for S6:** when apply gets a production caller, it re-derives `ActionPlanEvaluator.TrustedRightOfAsync` once per source Action at apply and refuses on a difference from the carried right.
- **K-b.** The type-kind check, now done at runtime (item 5), by the create's own kind: Task for a rule Task and a held change, Action for a system Action.
- **K-c.** A fault reading the type row makes the create Unavailable and is retried to `MaxDeliveryCount`, then the job dead-letters; a deterministic fault (a missing column, a permission) stops every typed engine create until it is fixed. Not silent: it is logged `rules.event_type.read_failed`.
- **K-d.** The type-row cache is scoped per delivery (the creator is scoped), never kept across deliveries, so a catalog sync is seen by the next delivery.

**Tests (new; each seeded).** Seam `RecordCreationServicePipelineSeamTests.EngineEventType` (+4 and a theory): fault not kept, kind mismatch (2 rows of the theory), the kind is selected in the one read, held-change row not counted. Unit: the resolver carries the kind and asks for the column; `ChangeSetModelTests` (+2 invalid, +1 valid). ArchTests: the producer pin (5 controls), the bind pin (+3 controls).

**Seeding (each break in real code, the run red, the code restored byte-equal; md5 checked).**

| Seed | Break | Red |
|---|---|---|
| A | the type-row fault is cached | 1: fault not kept |
| B | the kind check inverted (binds the wrong kind, drops the right one) | 6: kind mismatch (both rows of the theory), fault, missing row, two rows, fault not kept |
| C | the bind query does not select `sprk_catalogkind` | 2: resolver reads the kind; the kind is in the one read |
| D | the report counts `SYS.*` rows | 1: held-change row not counted |
| E | `Problem()` allows several rights per Action | 2: both invalid sets |
| F | a stray `EvaluateActionJobHandler.CreateJob` call / a target-typed `EvaluateActionPayload` / a hand-built `JobContract` with `JobTypeName`, each in a stray file | 1 each: the producer pin (three seeds) |
| G | a stray `fields["sprk_eventtype_ref"] = new EntityReference(...)` in a Rules file | 1: the bind pin |

**Gates.** `dotnet format whitespace --verify-no-changes` on the changed `.cs` files: exit 0. BFF `dotnet build -warnaserror`: 0 warnings, 0 errors. Unit, filtered (`Recalculation|Rollback|Evaluate|CompletionAction|EngineEvent|WriterOnly|EventType|ReportByVersion|HeldField`): 1,697 / 1,697. Seam `Seam.Rules|Seam.RecordCreation`: 692 / 692. ArchTests, full: 3,494 / 3,494. No package, DI, endpoint or background change, so no publish delta.

### 411c R3 S3/S4 (2026-12-15): the engine open-block reader, and the task 403 hand-off

**S3, `EngineOpenBlockReader`** (`Services/Rules/Evaluation/EngineOpenBlockReader.cs`, scoped in `RulesModule.Evaluation`).
- App-only. Reads `sprk_event` rows whose `sprk_engineright` is one of the asked rights (never `sprk_regardingipright`) and that carry a `sprk_blockid`, paged in id order, with the row's event-type catalog kind (left outer link). A claim row (member key, no block id) is not read. An Action-kind row whose block id is not its own (a watch's lapse Action, filed under the TaskMissed Action) is not a member and not counted; an Action-kind row whose block id IS its own (a member Task a person re-typed) stays a member, toward alerting.
- Every row is K3-checked (`EngineEventColumns.ReadEngineRight`: engine-stamped AND created by this application for nobody) and its right held to the asked set. The block id is never trusted as stored: the creating version is read from the row's intent key (`EngineTaskRow.CreatingVersionOf`, because recalculation re-stamps `sprk_ruleversion` on a moved Task but never its block id or intent key), and `BlockKeys.BlockId(source Action, rule key, creating version)` must equal the stored id. A remedy member (`{blockId}/{member}`, filed under the Action that activated it) is kept only beside a base member of its block that passed, and takes that block's creating Action. Every row left out is counted by code (`rules.open_blocks.row_untrusted|row_other_right|row_unreadable|identity_mismatch|block_id_mismatch|remedy_unanchored`) and logged with ids and counts only (Warning when any row was left out).
- Grouping: `TimelineService.OpenBlocksOf`'s body moved unchanged to `OpenBlockGrouping.Group` and called by both (TimelineService tests unchanged and green). The only Timeline edit is that extraction.
- Base date: the creating Action's, read app-only by id. A creating Action that claims to be an engine row (`EvaluateActionJobHandler.ClaimsEngine`) gives it only when K3 trusts it and its right is asked for; otherwise unknown (a remedy needing it reports the missing fact).
- Scope: what the evaluated Action filed itself (its own blocks, its remedy members in other blocks) is never among its open blocks; `createdBefore` leaves out every member created at or after the instant.
- Whole or nothing: more than `MaxRows` (5,000) rows is `TooLarge`; any fault, no result, or a page that announces more but returns none is `Unavailable`; never a partial list. The caller's cancellation propagates.

**S4, the three `OpenBlocks = []` sites.**
- `EvaluateActionJobHandler`: reads the verified right's blocks before evaluating. Unavailable fails the attempt (retried; final delivery fails the run) with `rules.open_blocks.unavailable`; TooLarge fails the run at once with `rules.open_blocks.too_large`. Never evaluated with none.
- `ActionPlanEvaluator` (recalculation): the blocks as of the trusted run (`createdBefore` = the run's `EvaluatedAt`; a trusted-pass run without a readable instant is now `RightRunUntrusted`). Unavailable is the passing code `rules.recalc.open_blocks_unavailable` (retried, nothing stored); TooLarge the final code `rules.recalc.open_blocks_too_large`.
- `InteractiveRulesService`: the preview, shown to a person, passes `[]` and never reads. Only `CommitAsync` reads, after `RightSource` confirms the right (production's source answers Unavailable today, so the read is never reached in production). A read that cannot answer is one constant 503 `rules.interactive.open_blocks_unavailable`; nothing evaluated or executed.

**uac-r2 conditions.**
- **3 (decisions only).** ArchTest `EngineOpenBlockReaderGuardTests` (IL): only the three decision sites call, build or name the reader or its result; no type outside them carries the result in a signature, and no response shape (`*Response`, `*View`, `*Dto`, any `Sprk.Bff.Api.Api*` type) carries an `OpenBlock`; in the interactive service only `CommitAsync` reads; one hop out, `ActionPlanEvaluator.EvaluateAsync` is called only by `RecalculationJobHandler`. Must-fire controls: a stray call, a type-token resolve, a response and a view carrying blocks, a preview that reads, a stray evaluator caller; must-not-fire: `nameof` and the code constants, an engine-side carrier. `EngineRightStampGuardTests.NamingFiles` lists the reader (a reviewed reader of the stamp, never a writer).
- **4 (fail toward alerting).** An excluded row never opens or closes a block (only trusted members count); a read that cannot answer takes the refusing branch at every site (tests per site).
- The stamp is a target source only: the right is always the caller's verified right; the stamp only selects rows.

**Design choices made here (for the owner / uac-r2).**
1. Base dates come from a second app-only read of creating Actions by id (person Actions carry no engine stamp). This is a read beyond "by `sprk_engineright`", bounded by the K3 check above.
2. The evaluated Action's own blocks and remedies are left out at all sites; recalculation also leaves out members created at or after its run (Dataverse `createdon` against the run's instant; clock skew is a K4).
3. Interactive commit: a block-affected plan differs from the preview's (which reads no blocks), so it is refused `StalePreview` and the next preview hashes the same. A 409 versus a 200 then depends on app-only data (no-signal rule). Latent while `RightSource` answers Unavailable; **before commit is enabled** it needs a caller-scoped open-block source in the preview, or one constant refusal. Open for uac-r2.
4. Recalculation change sets are shown to a reviewer and are now computed with app-only open blocks (a close or remedy of another block can appear in the change set). Open for uac-r2: whether the reviewer surface counts as "shown to a person" under condition 3.

**Review.** One full adversarial pass (Opus) at `25a41ae532`: F1-1 (block id recomputed from the re-stamped version: a re-dated open Task hid its block), F1-2 (the evaluated Action's own remedies in other blocks listed as present), F2-1 (claim rows counted as exclusions), F2-2 (tests only used fresh row shapes), plus K items; all F fixed in `01ee88627a` with tests (and the trusted-run instant, the K3 base-date check and the one-hop ArchTest pin). Scoped re-check of that fix diff (Sonnet): clean, one point taken as a condition-4 fix in `5f3227c2df` (the Action-kind skip ran before the block id check, so a member Task re-typed to an Action type closed its block silently).

**Known limits.**
- K4: the read now links `sprk_eventtype_ref.sprk_catalogkind` ("planned, not yet applied" in `docs/data-model/sprk_event-related-tables.md`); where the column is absent the read faults and every site refuses (`Unavailable`), toward alerting. The release import needs the column anyway.
- K4: no site sets `EvaluationAction.Regarding` yet, so `on: missed` / `on: outcome` remedies and watch lapses still cannot fire (411c-2).
- K1 (bounded by K-1 / task 700 §8 stamp field security): a native edit of `sprk_blockid` on a block's only open member hides the block (counted `block_id_mismatch`, Warning); a member key edited into the `{blockId}/m` form makes remedy m look present.
- K2: `TooLarge` fails every later evaluation on that right closed (Error log); the count includes all historical engine rows that carry a block id.
- K4: paging over a set that changes between pages.
- Pre-existing, outside this slice (reported to the caller for filing; Timeline is out of scope here): `TimelineService.OpenBlocksOf` groups by the stamped `sprk_ruleversion`, so the timeline shows a block whose open Task recalculation re-stamped as two blocks (the moved member under the new version).

**Seeding (each break in real code, the run red, the code restored byte-equal; md5 checked).**

| Seed | Break | Red |
|---|---|---|
| S1 | the K3 check skipped (the raw stamp's right used) | 4 (untrusted theory) |
| S2 | the asked-right check removed | 1 |
| S3 | the recomputed block id not compared | 1 |
| S4 | the stamped version used, not the creating one | 2 (reader re-stamp, job re-stamp) |
| S5 | a row whose intent key is not its own falls back to the stamped version | 1 |
| S6 | an unanchored remedy kept | 1 |
| S7 | the evaluated Action's own remedies kept | 1 |
| S8 | the evaluated Action's own blocks kept | 3 (reader, job, recalculation) |
| S9 | `createdBefore` ignored | 2 (reader, recalculation) |
| S10 | the `MaxRows` cap removed | 3 (reader, job, recalculation) |
| S11 | a fault answered as Ok with no blocks | 7 (reader theory, job, recalculation, interactive) |
| S12 | an untrusted creating Action's base date used | 2 |
| S13 | the Action-kind skip removed | 1 |
| S14 | the job ignores a refusal | 2 |
| S15 | the job evaluates with `[]` | 2 |
| S16 | the recalculation fault code made final | 1 |
| S17 | the recalculation evaluates with `[]` | 1 |
| S18 | a trusted run without an instant trusted | 1 |
| S19 | the interactive commit evaluates with `[]` | 1 |
| S20 | the interactive commit does not read (Ok, none) | 3 |
| S21 | the preview reads the open blocks (real `InteractiveRulesService`) | 1 ArchTest (only the commit reads) |
| S22 | the Action-kind skip before the block id check (the `01ee88627a` reader) | 1 (re-typed member Task) |

ArchTest controls seed themselves: a stray call, a type-token resolve, a response and a view carrying blocks, a reading preview, a stray evaluator caller (must fire); `nameof` and code constants, an engine-side carrier (must not).

**§10 placement.** BFF (the engine's evaluation sites live there; no new endpoint, package or background work); one scoped DI registration. **§11.** Reader: (1) overlaps `TimelineService`'s actual-event read (user-scoped, one right, for display) and `RecalculationService`'s Task read (by Action); (2) neither can be extended: the timeline reads as the user and must stay so (condition 3), recalculation reads by source Action, not by right; (3) without it every evaluation passes `OpenBlocks = []` and no close or remedy of an earlier block is planned. `OpenBlockGrouping`: the timeline's grouping moved, not copied (one rule, two hosts).

**Gates (at `5f3227c2df`).** Whitespace format, folder mode with verify-no-changes, on the changed `.cs` files: exit 0. BFF build with `-warnaserror`: 0 warnings, 0 errors. Unit, filtered (`Rules|Evaluate|ActionPlan|Interactive|OpenBlock|EngineEvent|Timeline`): 4,757 / 4,757. Seam `Seam.Rules`: 62 / 62. ArchTests, full (at `01ee88627a`; the last commit changes only the reader's classification, guard tests re-run 16 / 16): 3,499 / 3,499. Unit, full, once: 65,918 passed, 47 skipped, 1 failed (`ProvisionProjectIdempotencyTests`, the known load flake; 55 / 55 alone). Publish (Release, linux-x64, zipped Optimal with PDBs, 185 files each; `git archive` of each commit into `C:\tmp\t411c-pub`, removed after): base `7ccde1d8e3` 45,416,881 B, head `5f3227c2df` 45,427,828 B (**+10,947 B**). No package change, so no new CVE.

### 411c R3 S3/S4 uac-r2 pass 1 fixes (2026-12-15)

uac-r2 pass 1 on S3+S4 at `dbc480c13f`: CHANGES. New commits only.

1. **F2, a block held open only by the evaluated Action's own remedy.** The scope filter removed the evaluated Action X's own remedy members before openness was decided, so a block held open only by X's own `on: action` remedy read as closed and `RecalculationService` listed X's live remedy Task as Superseded. Now: members as at the run (`createdBefore` only) → openness over every trusted member → the blocks X created dropped → X's own remedy members stripped from each remaining block's members. Test: an open own remedy beside a closed base member → the block is listed without it, and the evaluator (the spike non-final rule with an `on: action` remedy) plans that remedy with the Task's own intent key and the (rule key, member key) recalculation matches on.
2. **F2 (ruling A), a person's creating Action trusted for its base date without a right check.** `ActionColumns` now reads `sprk_regardingipright`; a person's Action gives its base date only when that right is asked, an engine Action only when K3 trusts it and its `sprk_engineright` is asked. Otherwise the base date is null and counted (`rules.open_blocks.base_date_untrusted`). Tests: a person's Action on another right, or on none → null, counted.
3. **Ruling 1 revised to (c).** The interactive commit evaluates with `OpenBlocks = []` exactly as the preview does: no app-only read on the person's path; closes and remedies are left to the background evaluate job. The reader is removed from `InteractiveRulesService`, and `InteractiveCodes.OpenBlocksUnavailable` with it (both files back to their pre-S4 content, plus a remark). The condition-3 ArchTest now forbids the reader in any `*.Rules.Interactive` type (must-fire control `Controls.Rules.Interactive.OpenBlockReaderControlInteractive`, its own file because the pin reads the namespace); the decision sites are the evaluate job and `ActionPlanEvaluator`. **Any later change here comes back to uac-r2 for review.** Design question 3 above is closed by this; question 1 by ruling A (item 2).

**Known limits (uac-r2 pass 1).**
- **K-2.** The ArchTest reads IL call and type references: a generic `GetRequiredService<>` with reflection is not caught, and the callers of the job handlers' `ProcessAsync` are not pinned.
- **K-3.** "As at the run" bounds `createdon` only, so a retry or clock skew can add Created or Superseded lines to a change set; nothing is applied from them without review. Skew works both ways: an early BFF clock can include a member created just after the run; a late one can leave out a member created just before it.
- **K-4.** `TooLarge` counts closed rows too, so a right past 5,000 engine rows with a block id fails every evaluation on it (fails closed, Error log). Filed by uac-r2 as #4361.
- **Ruling 2 settled.** Recalculation change sets and run rows are decision records, not a person's view; any future route that shows one to a person comes back to uac-r2. Design question 4 above is closed by this.
- **The by-id Action read.** Its ids come only from members that passed K3 on an asked right; each Action is read by id, its right must still be an asked one (engine: K3 and `sprk_engineright`; person: `sprk_regardingipright`), and a mismatch is left out (null base date) and counted.

**Seeding (each break in real code, the run red, the code restored byte-equal; md5 checked).**

| Seed | Break | Red |
|---|---|---|
| P1 | the own remedies removed before grouping (the old order) | 1: own remedy holds the block open |
| P2 | the own remedies not stripped from the listed block | 2: own remedy test, own/later remedies test |
| P3 | the blocks the evaluated Action created kept | 3: reader scope, job own block, recalculation own block |
| P4 | a person's creating Action trusted with no right check | 2: person on another right, person with none |
| P5 | an untrusted base date not counted | 4: the base-date theory |
| P6 | the S4 interactive service and models (commit reads) | 2 unit (commit evaluates with none, both rows); 3 ArchTests (interactive ban, decision sites, carriers) |

**Gates (pass 1).** Whitespace format, folder mode with verify-no-changes, on the changed `.cs` files: exit 0. BFF build with `-warnaserror`: 0 warnings, 0 errors. Unit, filtered (`Rules|Evaluate|ActionPlan|Interactive|OpenBlock|EngineEvent|Timeline|Recalculation`): 4,932 / 4,932. Seam `Seam.Rules`: 62 / 62. ArchTests, full: 3,533 / 3,533. No package, DI or endpoint change (the reader's registration is unchanged), so no publish delta is measured for this pass.

### 411c R3 S3/S4 uac-r2 pass 2 fixes (2026-12-15)

uac-r2 pass 2 (full) on S3+S4 at `5e36c5ce90`: CHANGES, one fix-now item. New commits only.

1. **F2+F3, pass 1's fix did not take effect on the recalculation path.** The `createdBefore` cut still ran before openness. Recalculation passes the trusted run's `EvaluatedAt`, which the evaluate job sets when the run starts, before its plan creates the Action's own remedy; so that remedy always fell after the cut, the block read closed, and `RecalculationService` still listed the remedy Superseded. Now the evaluated Action's own remedy members in other blocks are exempt from the cut, kept to decide openness, and stripped as before. Tests: on the recalculation path (the rig's run at 09:00Z, the remedy at 09:00:01, the block's base member closed) the block reaches the evaluation; at reader level, with `createdBefore` before the remedy, the block is listed without it and the evaluator plans the remedy with the Task's own intent key and the (rule key, member key) recalculation matches on. `RemediesFiledByTheEvaluatedActionOrLater_AreNotMembers` now gives the own remedy a creation time after the run (it had one before the run, which cannot happen).
2. **F2 minor, a creating Action that is gone was not counted.** Now counted as `rules.open_blocks.creating_action_missing`. Base dates are read only for the blocks listed (open, not created by the evaluated Action), so a closed block's creating Action is neither read nor counted. Test: a listed block whose Action is gone has a null base date, counted once; the closed block's Action is not in the by-id read.

**Known limit (pass 2).**
- **K-5, ruling A compares against any requested right, not the block's own right.** That is the same today because both callers (the evaluate job, `ActionPlanEvaluator`) pass exactly one right; a future multi-right read must compare the creating Action's right against the block's own right (its members' `sprk_engineright`).

**Seeding (each break in real code, the run red, the code restored byte-equal; md5 checked).**

| Seed | Break | Red |
|---|---|---|
| Q1 | the `createdBefore` cut before openness, the own remedy not exempt (pass 1's order) | 2: own remedy holds the block open as at the run (reader), the recalculation path (09:00:01 remedy) |
| Q2 | a missing creating Action not counted | 1: missing creating Action counted |
| Q3 | base dates read for every member's Action, closed blocks too | 1: a closed block's Action not read or counted |

**Gates (pass 2).** At `5337a19382`. Whitespace format, folder mode with verify-no-changes, on the changed `.cs` files: exit 0. BFF build with `-warnaserror`: 0 warnings, 0 errors. Unit, filtered (`Rules|Evaluate|ActionPlan|OpenBlock|EngineEvent|Recalculation`): 4,898 / 4,898. Seam `Seam.Rules`: 62 / 62. ArchTests, full: 3,533 / 3,533. No package, DI or endpoint change.

### uac-r2 AGREE on S3+S4 (2026-12-15, c8d1e3834d)
- K-6: no full RecalculationService proof that an evaluated Action's own `on: action` remedy is not listed Superseded; the evidence is reader-level plus evaluator-level. Add that test once a released rule has an `on: action` remedy (uac-r2).
- Lands in DEV build 91 or later (build 90 was cut without it).
