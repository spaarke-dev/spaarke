# Admin Monitoring List (admin-monitoring-list-r1) - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-25
> **Source**: design.md

## Executive Summary

Administrators get one shared list, "System alerts", in the ADMIN area of the model-driven app. It has one row per problem in Spaarke's own operation: repeats raise a counter, the row closes when the cause is gone, and a bell message rings when a problem opens. The BFF writes the rows to one new table; the first step covers every scheduled job without changing any job.

## Scope

### In Scope

**Step 1**
- Table `sprk_systemalert` with view, form and an entry in the ADMIN area of the model-driven app
- One security role for this table alone
- `SystemAlertService`: raise and resolve a problem, closed lists of alert codes and reason codes
- All scheduled jobs as producers, through a wrapper around `IBackgroundJobStore`
- Bell messages to one administrator group

**Step 2**
- Scheduled job `system-alert-sweep` for messages that failed for good, per queue
- Held inbound e-mail
- Rules engine producers, each when its part of the engine is ready
- E-mail for Critical alerts

**Step 3**
- Azure alerts that fired, shown in the same list

### Out of Scope
- Notices to users about their own work, including deadline reminders (#4477)
- Durable run history and a dashboard (#983), usage and performance charts
- A Console widget, custom page, custom grid or new endpoint, except the admin commands for held e-mail (FR-22)
- Replacing the Azure e-mail alarms; they stay as the alarm for "the whole service is down"
- Build and test alerts on GitHub
- Changes to any `IScheduledJob`, and to the notification outbox kind `system-alert`, which stays reserved

### Affected Areas
- `src/server/api/Sprk.Bff.Api/Services/SystemAlerts/` (new) - the service, code lists, recipients
- `src/server/api/Sprk.Bff.Api/Infrastructure/DI/SchedulingModule.cs` - registration of the wrapper
- `src/server/api/Sprk.Bff.Api/Infrastructure/DI/` - one new feature module for the service (ADR-010)
- `src/server/shared/Spaarke.Scheduling/JobRunResult.cs`, `ScheduledJobHost.cs` - mark a cancelled run (FR-08)
- `src/dataverse/solutions/SpaarkeMaster/` - table, view, form, role, `AppModuleSiteMaps/sprk_MatterManagement/AppModuleSiteMap.xml`
- `scripts/` - one schema script with a `-Verify` mode
- `tests/Spaarke.ArchTests/`, `tests/integration/data-mutation/`, `tests/unit/domain/`
- `docs/data-model/`, `docs/guides/MONITORING-AND-ALERTING-GUIDE.md`
- Step 2: `Services/Jobs/DeadLetterQueueService.cs`, `Services/Jobs/Handlers/IncomingCommunicationJobHandler.cs`, `Services/Rules/`

## Requirements

### Functional Requirements

**Step 1: the table**

1. **FR-01**: The table `sprk_systemalert` is organization-owned and holds one row per problem, with the columns listed under "Columns" below. - Acceptance: the schema script creates it, `-Verify` passes on a second run without changes, and all parts are members of SpaarkeMaster.
2. **FR-02**: The row id is calculated from the key `area:kind:subject`, so the same problem always has the same row. - Acceptance: the same key gives the same id in two processes; two concurrent first raises leave one row, with a counter of 2.
3. **FR-03**: Raising a problem follows the state table below. - Acceptance: one test per line of the state table.
4. **FR-04**: Resolving closes an Open or Acknowledged row. With no row, or a Closed one, it writes nothing. - Acceptance: tests for all four starting points.
5. **FR-05**: The BFF writes only its own columns, against the row version it read. After a version conflict it reads again and retries, at most 3 attempts in all. - Acceptance: an administrator's edit made between the read and the write is kept (status rule: a repeat never changes Acknowledged back to Open).

| Starting point | Raise | Resolve |
|---|---|---|
| No row | Create: Open, counter 1, first seen = last seen = now | Nothing |
| Closed | Open, counter 1, new first seen; "Handled by" and note are cleared | Nothing |
| Open | Counter + 1, last seen, affected, reason, correlation id | Closed |
| Acknowledged | As Open; the status stays Acknowledged | Closed |

**Columns**

| Column | Written by | Audited |
|---|---|---|
| Title, key, area, severity, what to do, link | BFF, from the alert code | Yes |
| Status | BFF and administrator | Yes |
| First seen | BFF | Yes |
| Last seen, times seen, affected, reason code, correlation id | BFF | No (they change on every repeat) |
| Handled by (user lookup), note | Administrator; the BFF only clears them on a new opening | Yes |

Areas: Jobs, Queues, Rules, Communications, Documents, Azure. Severity: Critical, Warning, Information. Status: Open, Acknowledged, Closed.

**Step 1: the service**

6. **FR-06**: `SystemAlertService` offers two calls: raise (alert code, optional subject, affected number, reason code, correlation id) and resolve (alert code, optional subject). Alert codes and reason codes are closed lists in code; title, area, severity, "what to do" and link come from the code. A subject is a registered job id, a configured queue name, a reason code or, for the one code `communications:held-email`, a held e-mail (a hash of its technical id); anything else is refused and logged. No row leads to a business record, with one exception: the correlation id of `communications:held-email` may hold the id of the communication the e-mail is filed as. It stands nowhere else. A link is written as a full address, because the form opens no path alone. - Acceptance: a test runs over the whole code list and checks that each code has all fixed texts, a link that is empty or on the allowed list, and no place for free text except the display name of a registered job or queue; an unknown subject writes no row.
7. **FR-07**: Raising or resolving never makes the calling work fail or wait long. Any fault is logged with ids and codes and goes no further. - Acceptance: with a Dataverse write that throws, and one that never answers, the job's recorded result is unchanged and the call returns within the limit of NFR-02.

**Step 1: scheduled jobs**

8. **FR-08**: Every completed run of a scheduled job goes through the wrapper: the run is recorded first, as today, then a failed run raises `jobs:failed:{jobId}` and a successful one resolves it. Skipped runs and cancelled runs do neither. A run stopped because it passed the maximum run time counts as failed. A cancelled run is marked on the run result by a flag the host sets, as Skipped is; its message text is not parsed. - Acceptance: tests for success, failure after retries, a handler that returns "not successful", skipped, host shutdown, lost lease, and a scheduled run whose lease store stayed unreachable (counts as failed).
9. **FR-09**: Manual runs count in the same way as scheduled ones. - Acceptance: a successful manual run closes the row.
10. **FR-10**: No existing job class changes, and a job added later is covered without extra work. - Acceptance: the pull request changes no `IScheduledJob`; a test registers a new job through `AddScheduledJob` and sees its failure raised.

**Step 1: the bell**

11. **FR-11**: Critical and Warning alerts ring once per opening; Information never rings. For a job that runs more often than once a day the bell comes with the second failure of the opening; for a job that runs daily or less often, with the first. Other producers ring at the first occurrence. - Acceptance: tests for each case, and no second bell on later repeats.
12. **FR-12**: The bell goes through `NotificationService`, with a link that opens the row in the model-driven app. - Acceptance: the link has the form `/main.aspx?etn=sprk_systemalert&id={id}&pagetype=entityrecord` and an action title, so the bell shows it as a link.
13. **FR-13**: Recipients are the members of one Dataverse team named by its id in the settings and read through `NoticeGroups.ResolveAsync`, with its rules and size limit. If the group cannot be used for any reason, nobody gets a bell, a warning is logged, and there is no fallback recipient. - Acceptance: tests for missing, not eligible, empty, too large, unreadable and not configured.
14. **FR-14**: Before each bell the service checks that the person is enabled, is internal, and holds Read on `sprk_systemalert`. The Read question is asked app-only and uncached. "No" and "no answer" both mean no bell for that person, with a warning that holds the user id only. - Acceptance: tests for disabled, external, no privilege and no answer; the other members still get their bell.
15. **FR-15**: One failed bell does not stop the others, and the row stays. - Acceptance: a test with three recipients where the second fails.

**Step 1: screen and role**

16. **FR-16**: The ADMIN area of the model-driven app has the entry "System alerts". The default view shows Open and Acknowledged rows, sorted by severity and then by last seen, newest first; a second view shows all rows. - Acceptance: checked on dev by a user with the role.
17. **FR-17**: On the form, only status, handled by and note can be edited. The label of the note says "don't enter client or matter names", and "what to do" can be read in full. The "affected" number carries the text "may include records you can't open". - Acceptance: checked on dev.
18. **FR-18**: One role covers this table alone: Read and Write in the whole organization, plus the rights needed to fill the user lookup "Handled by". It has no Create, Delete, Assign or Share. No existing Spaarke role for people gets the table. The application's own role gets Create, Read, Write and what the lookup needs, but not Delete. - Acceptance: the role's complete privilege set is pinned in `FeatureRolePrivilegeGuardTests`, and the guard fails when a privilege is added; a user without the role cannot read the table.
19. **FR-19**: Nothing in the product decides anything from this table. - Acceptance: a source guard fails when code outside the service names `sprk_systemalert`, with a control that must fire and one that must not.
20. **FR-20**: One setting turns the writing on per environment. It is off by default, so an environment without the table logs no errors. The service is always registered. A second setting, `SystemAlerts:AzureResourceGroupId`, turns on the read of Azure alerts (FR-26); it is empty by default, and without it nothing is read. - Acceptance: with the setting off, a failed job writes no row and sends no bell, and its run is recorded as today.

**Step 2** (each producer can ship on its own after step 1 is on master)

21. **FR-21**: The scheduled job `system-alert-sweep` reads the failed-message part of each queue in `DeadLetterQueueService.AllowedQueueNames` and raises one row per queue with the number, or resolves it at 0. From 100 messages on, the text says "100 or more". - Acceptance: tests for 0, some and 100 messages; a queue that cannot be read neither raises nor closes its own row, and does not stop the others.
22. **FR-22**: An inbound e-mail is held while its message is in the failed-message part of the communication queue. The sweep shows this as one row, code `communications:held` (Critical), with the number of different e-mails; that queue gets no `queues:failed` row. Admin commands list the held e-mails, send one again or remove one. A message that left the mailbox before its first delivery is not counted. The row is resolved only when the queue was read to its end and none is held; if a person closes it earlier, the next sweep opens it again. - Acceptance: tests for some, none, closed by a person, unreadable, limit reached, the same e-mail twice, and one row only; every held message is in the list.
23. **FR-23**: The bells for e-mails that FR-22 covers (`IncomingCommunicationJobHandler`: `HoldAsync`, and `UnfinishedAsync` except "intake refused") stay until FR-22 and FR-27 are shown to work on dev, and are removed only where system alerts are switched on. The other bells about inbound e-mail and the setting `Communication:OwnershipHoldAlertUserIds` stay. - Acceptance: until that change, the existing behaviour and its tests are untouched; after it, the tests of the bells that stay are unchanged.
24. **FR-24**: Rules engine producers use the table below. The rules engine sends nothing before step 1 is on master. - Acceptance: per producer, a test for raise and, where the BFF resolves the row, for resolve; counts are totals only.
25. **FR-25**: Critical alerts also go by e-mail, through the existing `CommunicationService`, to the recipients of FR-13 after the checks of FR-14, once per opening. - Acceptance: tests that Warning sends none and that a person who fails a check gets none.
27. **FR-27**: The alert row for held e-mail opens a list in the app with one line per held e-mail: when, why (fixed text), technical ids and, when filed, the communication id. Each line is a row of `sprk_systemalert` with its own alert code that never rings or mails, so the list has the readers of the system alerts; a view shows them. The sweep keeps it equal to the queue; the queue stays the source of truth. - Acceptance: tests for a new, a settled and an unreadable case; the link opens the view.

| Rules producer | Raise | Resolve |
|---|---|---|
| Daily check failed | From the scheduler (FR-08) | Next successful run |
| Daily check not finished in time (`rules:renewal-check-not-finished`) | Raised by another job, since a stopped check cannot report itself | A complete check |
| Daily check needs a look (`rules:renewal-check-look`) | One general row after a complete check, without a number; what was found is in the log | A person closes it |
| Findings assigned to nobody (`rules:renewal-findings-unassigned`) | One row with the number of finding tasks, after a complete check | The number is 0 |
| Tasks nobody could be given (planned) | One row with the number of Tasks | The number is 0 |
| Run stopped at its limit (planned) | The run itself | A later complete run |
| Runs that failed for good (`rules.evaluate`) | One row per reason code on the closed list of shown codes (`rules:run-failed`); every other code shares one general code (`rules:run-stopped-other`), and the exact code is in the log. A run whose Action was deleted raises none. No link until a view of failed rules runs exists | A person closes it |
| Rules job outside the BFF (planned) | The BFF, from the completion message or its own time limit | A later run completes |

**Step 3**

26. **FR-26**: The sweep reads fired alerts from Azure Monitor and shows them as rows. Known rule names map to the alert codes below; all unknown ones share `azure:other` with a general text, and the rule's own name goes to the log only. One row per code: "affected" is the number of alerts fired, the correlation id is that of the newest one. A row is resolved when Azure returns alerts of its kind and none is still fired; an answer without an alert of that kind changes nothing. A read that is refused, fails, has another form or is not complete changes no Azure row. No inbound route is added, and the Azure e-mail stays. - Acceptance: tests for known, unknown and resolved; a failed read changes no row.

| Alert rule (`*` is the prefix or environment set at deployment) | Code | Severity |
|---|---|---|
| `*-ai-failure-rate` | `azure:ai-failure-rate` | Critical |
| `*-circuit-breaker-open` | `azure:circuit-breaker-open` | Critical |
| `*-rag-high-latency` | `azure:search-slow` | Warning |
| `*-tool-failures` | `azure:tool-failures` | Warning |
| `*-cache-miss-spike` | `azure:cache-miss-spike` | Warning |
| `*-high-token-usage` | `azure:token-usage-high` | Warning |
| `*-ontology-writer-failures` | `azure:ontology-writer-failures` | Critical |
| `*-ontology-evaluator-stalled` | `azure:ontology-evaluator-stalled` | Critical |
| `redis-cache-hit-rate-low-*` | `azure:redis-hit-rate-low` | Warning |
| `redis-cache-p95-latency-high-*` | `azure:redis-slow` | Warning |
| `redis-cache-memory-high-*` | `azure:redis-memory-high` | Warning |
| `notification-playbook-total-failure-*` | `azure:notification-total-failure` | Critical |
| `notification-playbook-every-user-skipped-*` | `azure:notification-all-skipped` | Warning |
| Any other | `azure:other` | Warning |

### Non-Functional Requirements
- **NFR-01 (no names)**: rows, bells, e-mails and logs hold fixed texts, codes, technical ids and totals. Never the name of a client, matter, person or document, an exception's message, or content. A total is never split by matter, client or person. Keys and links never hold a business record's id.
- **NFR-02 (time)**: after a run is recorded, the row work ends within 10 seconds and the bells within a further 30 seconds, or they are given up and logged.
- **NFR-03 (load)**: a successful run costs at most one read by id when its row is not open. A repeat costs one read and one write. The result of an earlier run is not cached, because the next run can be on another server.
- **NFR-04 (size of the table)**: the number of rows is limited by the number of jobs, queues and kinds, except for held e-mails: one row for each different e-mail that was ever held (FR-27). Those rows are closed and stay. No clean-up job: the monitoring guide says how to watch their number. Deleting them would need a delete right, which the owner decides.
- **NFR-05 (audit)**: auditing is on for the table, for the columns marked above.
- **NFR-06 (publish size)**: measured per BFF task against a fresh build of master; expected well under 0.1 MB. No new package in steps 1 and 2.
- **NFR-07 (public repository)**: code, notes and pull requests use neutral wording, with no names of people or members of roles.

## Technical Constraints

### Applicable ADRs
- **ADR-002**: no plugins; server-side write path. An administrator's edit is a single-row change without write rules, made in the native form
- **ADR-010**: concrete class, feature module, options validated at start
- **ADR-015**: identifiers, counts and codes only
- **ADR-027**: customer environments get the table and role through the SpaarkeMaster package only
- **ADR-032**: the setting is read inside an always-registered service; no conditional registration
- **ADR-036**: scheduled work through `IScheduledJob`; the job contract stays as it is
- **ADR-038**: tests under the protected folders in `tests/CLAUDE.md`
- **ADR-047**: no second delivery route
- **ADR-052**: placement of background work

### MUST Rules (from ADRs)
- ✅ MUST register the sweep with `services.AddScheduledJob<TJob>(cron, enabled)` (ADR-036)
- ✅ MUST give the sweep one structured heartbeat per attempt, including an attempt with nothing to do (ADR-036)
- ✅ MUST keep every background handler safe to run twice (ADR-052)
- ✅ MUST register the service unconditionally (ADR-032, `bff-extensions.md` §F.1)
- ❌ MUST NOT let a job depend on `IBackgroundJobStore`, `ScheduledJobHost` or the registry; only the wrapper does (ADR-036, ADR-052)
- ❌ MUST NOT add scheduled runs to `sprk_processingjob` (ADR-036)
- ❌ MUST NOT add a timer `BackgroundService` or a third-party scheduler (ADR-036, ADR-052)
- ❌ MUST NOT add an interface without a real seam (ADR-010)
- ❌ MUST NOT log or store an exception's message in a row or bell (ADR-015)

### Existing Patterns to Follow
- `src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Notify/NoticeGroups.cs`: read the recipient group. Its fallback role is not used here
- `CallerRecordAccessProbe.PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync` (`Infrastructure/ExternalAccess/CallerRecordAccessProbe.cs`): the Read question of FR-14, uncached, with a separate "no answer". `NotificationRecipientAccess` cannot be used, because the record-level question has no answer on an organization-owned table; `UserPrivilegeChecker` keeps an answer for hours
- `ISystemUserIdentityResolver.IsExternalAsync`: internal or external person
- `IGenericEntityService.UpdateIfRowVersionMatchesAsync`: FR-05
- `Api/ExternalAccess/GrantAccessNotifier.cs`: bell with a record link
- `Services/Dataverse/DanglingRegardingPairReportJob.cs`: a scheduled report job with a heartbeat
- `Services/Intake/IntakeRunStore.cs` (`NameGuid`): a row id from a text key (FR-02)
- `scripts/common/DataverseSolutionMembership.ps1`: solution membership in the schema script (required by `SchemaScriptSolutionMembershipGuardTests`)
- `Spaarke Decision Record Reader` in `FeatureRolePrivilegeGuardTests`: a role with a pinned privilege set

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

```xml
<hot-path-declaration>
  <bff>Y</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>N</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

Placement Justification (`.claude/constraints/bff-extensions.md`; at most 60 MB publish size, checked per task):
- `SystemAlertService` and the wrapper: **in the BFF**, because the scheduler, the queue readers, the notification service and the Dataverse connection run there.
- `system-alert-sweep`: **in the BFF** as an `IScheduledJob` (ADR-052). It is one short scheduled read that uses the BFF's own queue service; a separate host would only add parts.

### New Components (§11 three-question gate)

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| Table `sprk_systemalert` | `sprk_signal`, `sprk_SpendSignal`, `sprk_backgroundjob`, `sprk_notificationoutbox` | No: the signals are user-owned and about a business record, the job table has one row per job definition, the outbox one row per person. None can hold a shared status for a queue or a count | Administrators have no shared list; two of them cannot see that one is already handling a problem |
| `SystemAlertService` (concrete class) and its options | `Services/NotificationService.cs:85` | No: it sends one bell to one person and knows no key, counter or status. The new service calls it | Each producer builds its own grouping and recipients, as `AlertAdministratorsAsync` does today |
| Wrapper around `IBackgroundJobStore` | `Spaarke.Scheduling/InMemoryBackgroundJobStore.cs:23` | No: it is in the shared library, which must not reference the BFF | Every job must be changed, and a new job can be forgotten |
| Optional flag "cancelled" on `JobRunResult` | `JobRunResult.Skipped` | This extends the existing record | A restart during a run raises a false alert, or the wrapper must parse message text |
| Role for the table | The administrator roles in `src/dataverse/solutions/SpaarkeMaster/Roles/` | No: each gives access to other data as well | Nobody can be given the list without other rights |
| Job `system-alert-sweep` (step 2) | `Services/Jobs/DeadLetterQueueService.cs:109` | No: it answers when asked, and nothing asks on a schedule. The job calls it | Messages that failed for good stay unseen (#2848) |

Reused without change: `NotificationService`, `CommunicationService`, `NoticeGroups`, the privilege and identity checks, `IntakeRunStore.NameGuid` (FR-02), the scheduler with its lease, the native list and form.

## ADR Tensions (per CLAUDE.md §6.5)

> No ADR tensions surfaced at design time. All listed ADRs (above) apply
> without exception. This section may be updated if tensions emerge during
> implementation.

Checked and compliant: ADR-047 (the list is a record of state, and the bell uses the existing service), ADR-036 (`IScheduledJob` and `IBackgroundJobStore` do not change; the run result only gains an optional flag), ADR-002 (no plugin).

## Success Criteria

Step 1 is done when:
1. [ ] A job that fails twice gives one row and one bell per recipient; a third failure changes only the counter - Verify by: integration tests, and a marked test job on dev
2. [ ] A success closes the row, and a new failure opens it again with a new "first seen" - Verify by: integration tests
3. [ ] Two servers that raise the same problem at the same time leave one row - Verify by: concurrency test
4. [ ] A failed or hanging alert write does not change the job's result - Verify by: integration tests
5. [ ] A user without the role cannot read the table, and a group member who cannot read it gets no bell - Verify by: integration tests, and a check on dev with a test user
6. [ ] Every alert code has fixed text without names and an allowed link - Verify by: test over the code list
7. [ ] The guard for "nothing decides from this table" fires on a sample and stays silent on the service - Verify by: ArchTests
8. [ ] The bell for a held e-mail works as before - Verify by: its existing tests
9. [ ] The publish-size change is reported, and there is no new HIGH vulnerability - Verify by: the procedure in `.claude/rules/bff-hygiene.md`

Step 2 is done when FR-21 to FR-25 and FR-27 pass their tests; step 3 when FR-26 does.

## Dependencies

### Prerequisites
- Before step 1 goes live on an environment: the owner's yes for each of creating the table and menu entry, creating the role, and giving the role to people. The release coordinator carries out these steps
- uac-r2 reviews the exact rights of the role before it is created, the code of step 1, and each new producer that counts business records
- The administrator group exists as a team that `NoticeGroups` accepts, its id is in the settings, and each member has the role
- Step 2: step 1 on master. Each rules producer waits for its part of the engine

### External Dependencies
- Step 3: the owner's yes per environment for the application's permission to read Azure alerts, limited to the resource group

## Owner Clarifications

Answers of 2026-12-25 to `design.md` §10 (all six recommendations accepted):

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| Screen | Model-driven app or Console? | Model-driven app | FR-16; no client code |
| Recipients | Who is told? | One administrator group that the owner manages; each member also needs the role | FR-13, FR-14 |
| Visibility | Does the rules administrator see everything? | Yes, everything; "Area" filters | FR-18: one role, no split by area |
| Channel | Is the bell enough? | Bell first; e-mail for Critical in step 2 | FR-11, FR-25 |
| Azure alerts | Also in the list? | Yes, as step 3; the Azure e-mail stays | FR-26 |
| Held e-mail | Admin commands only, or also a clickable list? (2026-12-28) | Also a clickable list | FR-22, FR-27 |
| No paralegal | One row or one per right? | One row with a number | FR-24 |

## Assumptions

Details the design leaves open. Each is a default that can still be changed cheaply.

- **Queue numbers**: Assuming "100 or more" is enough, so no extra Azure permission is needed for an exact number - affects FR-21
- **Bell at most once**: Assuming a bell that fails to send is not sent again in the same opening; the row stays visible - affects FR-11, FR-15
- **Acknowledged early**: Assuming no bell if an administrator has acknowledged a job's row before its second failure - affects FR-11
- **New opening**: Assuming "Handled by" and note are cleared when a closed problem opens again; the old values stay in the audit history - affects FR-03
- **Job link**: Assuming no link for job alerts in step 1, because jobs have no screen; "what to do" and the correlation id lead to the log - affects FR-06
- **Disabled or removed job**: Assuming its open row stays until a person closes it - affects FR-08
- **Severity**: Assuming Warning for every failed job in step 1, with Critical chosen per alert code when a producer needs it - affects FR-06, FR-11
- **Sweep interval**: Assuming every 15 minutes - affects FR-21
- **Group size**: Assuming the default limit of `NoticeGroups`, 50 members - affects FR-13

## Unresolved Questions

None blocks step 1.
- [x] Which Azure rule names map to which alert codes? - Answered: the table under FR-26 (`notes/030-azure-alerts.md`).

---

*AI-optimized specification. Original design: design.md*
