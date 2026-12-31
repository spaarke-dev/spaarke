# Design: one monitoring list for administrators (admin-monitoring-list-r1)

> **Created**: 2026-12-25 · **Status**: Design agreed; the owner accepted all six recommendations in §10 on 2026-12-25. No code, no spec, nothing changed on any environment.
> **Request (owner, 2026-12-25)**: "for alerts we need to have a admin monitoring list or dashboard or some way that all monitoring type messages and notifications are surfaced".
> **Next step**: `/design-to-spec`, then `/project-pipeline`.

<hot-path-declaration>
  <bff>Y</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>N</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>

## 1. Summary

Spaarke reports its own problems in several places, and no screen shows them together. We propose **one new table, "System alerts"**, with one row per problem, shown as an ordinary list in the model-driven app's ADMIN area.

- The BFF writes the rows. Two existing central points (the job scheduler and the failed-message queues) cover most producers without any change to them.
- A problem that repeats stays one row with a counter. It closes itself when the cause is gone.
- An administrator gets the existing bell notification, with a link to the row, when a problem opens.
- No new page, endpoint or package in the first step. One table, one service, one scheduled job.

## 2. What exists today

| Part | What it does | Can it be the list? |
|---|---|---|
| **Azure alerts** (`infrastructure/bicep/modules/alerts.bicep`, `infrastructure/bicep/alerts.bicep`, `infrastructure/bicep/notification-playbook-alerts.bicep`; `docs/guides/MONITORING-AND-ALERTING-GUIDE.md`) | Rules on telemetry; an action group sends e-mail | No: it needs Azure access. It must stay, because it still works when the application is down |
| **Azure dashboard** (`infrastructure/bicep/modules/dashboard.bicep`, `docs/guides/AI-MONITORING-DASHBOARD.md`) | Charts of volume, latency and errors | No: metrics, not messages. The guide says where it is deployed |
| **Bell notifications** (`Services/NotificationService.cs`, native `appnotification`) | One message per person, kept 7 days | Only for telling someone. No shared status, no grouping |
| **Notification outbox** (`Services/Notifications/OutboxService.cs`, `docs/data-model/sprk_notificationoutbox.md`, ADR-047) | One row per person and message, pushed to the Console. The kind `system-alert` is reserved and unused (`Envelopes/NotificationKind.cs`) | No: every administrator has a separate copy, so one person's action does not show to the others |
| **An alert to administrators** (`Services/Jobs/Handlers/IncomingCommunicationJobHandler.cs`, `AlertAdministratorsAsync`) | A bell to each user id in one setting when an inbound e-mail is held | The right idea for one case. It moves to the list in step 2, under the conditions in §6 |
| **Scheduled jobs** (`src/server/shared/Spaarke.Scheduling/`, ADR-036) | Every run ends in `IBackgroundJobStore.RecordRunCompleteAsync` with success or an error | The best hook. Run history is in memory and is lost on restart |
| **Job routes** (`Api/Admin/JobsEndpoints.cs`, `/api/admin/jobs`; `docs/guides/BACKGROUND-JOBS-ADMIN-GUIDE.md`) | List, history, run now | A route without a screen, and only for jobs |
| **Run tables** `sprk_backgroundjob`, `sprk_backgroundjobrun` (`docs/data-model/`) | Deployed, not used yet (#983) | One row per run, not per problem. See option C |
| **Processing runs** `sprk_processingjob` (`docs/data-model/sprk_processingjob.md`) | One row per Office, intake or rules run, with status Failed | One row per run. The detail behind an alert, not the alert |
| **Failed messages** (`Services/Jobs/DeadLetterQueueService.cs`; `Api/Admin/IntakeRunsAdminEndpoints.cs`) | Reads and re-sends dead-lettered messages on a fixed list of queues; the routes are for intake | A source. Growth is not reported (#2848) |
| **SPE admin app** (`src/solutions/SpeAdminApp`, `Services/SpeAdmin/SpeDashboardSyncService.cs`, `Api/SpeAdmin/DashboardEndpoints.cs`) | Storage figures and an audit log | No: figures about one subject. Its sync is a scheduled job, so its failures are covered |
| **Rules engine** (`Services/Rules/Sweeps/Miss/MissSweepJob.cs`, `Sweeps/Reminder/ReminderSweepJob.cs`, `Evaluation/EvaluateActionJobHandler.cs`) | Sweeps report a failed run to the scheduler. A rules run that cannot be retried ends as Failed and is logged | A source. The daily check is planned |
| **Rules notices** (#4477) | A deadline reminder to the person responsible, not yet shown in the Console | **Another subject.** It is a notice to a user about their work. This project does not solve #4477 and does not replace it |

**Overlapping work checked** (`projects/INDEX.md`, open issues): `scheduled-jobs-migration` (#1176) brings more jobs under the scheduler, and each one is then covered here without extra work. `spaarke-notification-spine-r2` (#1226) is about suggestions to users. #1820 and the `quality-alert` issues are about the development process. None of them builds this list.

**What experience shows:** some jobs fail on every run for one known reason (#1352, #3390, #4183). A list with one row per failure would be unreadable within days, so grouping is a requirement and not a refinement.

## 3. Which messages belong in the list

**Rule:** a message belongs here when *the system* could not do its work, or when it found something that *no user has been given*. Everything else stays where it is.

| In the list | Not in the list |
|---|---|
| A scheduled job that keeps failing | A job that succeeded; ordinary logs |
| Messages that failed for good, per queue | Every separate retry |
| A daily check that failed or did not finish | Findings that already became a Task for a person |
| "12 rights have findings and no paralegal" | A Task or reminder for a known person (#4477) |
| A rules, intake or Office run that failed for good | The figures in the SPE dashboard |
| An inbound e-mail that was held | Build and test alerts on GitHub |
| Azure alerts that fired (step 3) | Usage and performance charts |

## 4. Options

| | A. Bell only | **B. One alerts table, native list (recommended)** | C. Durable run history plus a dashboard | D. Azure Monitor as the list |
|---|---|---|---|---|
| **How** | Send every problem to each administrator with `NotificationService` (or the reserved outbox kind) | The BFF keeps one row per problem in `sprk_systemalert`; view and form in the model-driven app; bell when a row opens | Start using `sprk_backgroundjobrun`, and build a page over runs, queues and rules | Log everything; alert rules in Azure; administrators use the Azure portal |
| **All sources** | Yes | Yes | Only what has a run; "no paralegal" and queues need their own part | Yes, one alert rule for each |
| **Shared "someone has this"** | No | Yes | No, needs a table as well | Yes, in the portal |
| **Repeats grouped** | No | Yes | No, one row per run | Partly |
| **Works for an administrator without Azure access** | Yes | Yes | Yes | No |
| **Works when the application is down** | No | No (keep the Azure e-mail) | No | Yes |
| **New surface** | None | 1 table, 1 service, 1 job | A store, a page, several read routes | Rules, access and training for each customer |

**Recommendation: B.** It is the smallest option that gives one shared list. A cannot show that a problem is being handled. C answers "what ran", which is useful but a different question; #983 can still do it later, and B does not depend on it. D stays as the outer alarm for "the whole service is down", which no screen inside the product can show.

**Where the screen lives.** The model-driven app (Spaarke Matter Management), area ADMIN, beside the existing administrator lists (`src/dataverse/solutions/SpaarkeMaster/AppModuleSiteMaps/sprk_MatterManagement/AppModuleSiteMap.xml`). It needs only a view and a form.
- *Spaarke Console:* rejected for now. It is the daily workplace of legal users, and a widget there is new code. A widget can later read the same table.
- *A custom page or grid:* rejected. The native list already filters, sorts and exports.

## 5. The table `sprk_systemalert`

One row per **problem**, not per event. Organization-owned, like the two background-job tables.

| Column | Content |
|---|---|
| Title | From the alert code's fixed text, for example "Scheduled job keeps failing: Docketing Date-Passed Sweep" |
| Key | `area:kind:subject`, for example `jobs:failed:rules-miss-sweep`. The row id is calculated from it, so two servers cannot create the same problem twice |
| Area | Jobs, Queues, Rules, Communications, Documents, Azure |
| Severity | Critical, Warning, Information |
| Status | Open, Acknowledged, Closed |
| First seen, last seen, times seen | For this opening |
| Affected | A number, for example 12 rights |
| Reason code, correlation id | To find the log entry or run |
| What to do | One or two fixed sentences, from the alert code |
| Link | From a closed list of paths: a run, a job, a queue or a view. Never a matter, right, document, message or person |
| Handled by, note | Filled in by the administrator. The label of the note says "don't enter client or matter names" |

**Life of a row**

| Event | Effect |
|---|---|
| The problem occurs, no row or a closed row | Status Open, counter 1, new "first seen", bell (§7) |
| It occurs again, row Open or Acknowledged | Counter and "last seen" change. No bell; the status stays |
| An administrator takes it | Sets Acknowledged and, if useful, a name and a note |
| The cause is gone | The producer reports it, and the row is Closed by the system |
| An administrator closes it | Closed. If the problem still exists, the next occurrence opens it again |

**Rules**
- **No names.** The system writes fixed text, codes, technical ids and counts. Never a client, matter, person or document name, never the text of an error, never content (ADR-015).
- **Alert codes are a closed list.** Title, severity, "what to do" and link come from the code, so a producer cannot pass free text. A test runs over the whole list.
- **A count is only a total.** It is never split by matter, client or person. Its text says "may include records you can't open".
- **Keys never contain a business record's id.** The same holds for links. The number of rows is then limited by the number of jobs, queues and kinds, so no clean-up job is needed. The one exception is the list of held e-mails (step 2, FR-27): one row for each different e-mail that was ever held. Its closed rows stay, and their number is watched (NFR-04). Earlier openings are in the Dataverse audit history, so auditing is switched on for this table.
- **Nothing in the product decides anything from this table.** It is information only. A guard test in the build fails when any other code reads the table to make a decision.
- **Raising an alert never makes the work fail.** If the row cannot be written, the error is logged as today and the next occurrence tries again.
- The BFF sends only its own columns, and it changes the status only to open or close a row, on the row version it read, so it does not overwrite an administrator's note.

**Who may see it.** Administrators, through one small role for this table alone.
- The role reads and edits rows in the whole organization. It cannot create, delete, assign or share them, and it covers no other table. "Handled by" is a user lookup, so the role also needs the right to link a user.
- On the form, only status, handled by and note can be edited. The role itself covers the whole row; that is accepted because the table is information only (see the guard test above).
- No existing Spaarke role gets the table. The application creates, reads and updates rows, and does not delete them.
- The role is part of the solution and of the role expectation list.

An administrator's edit is a single-row change on a table without write rules, so it is done directly in the form (`docs/standards/DATA-ACCESS-DECISION-CRITERIA.md`). No endpoint is needed.

## 6. What each producer sends

One service in the BFF, with two calls:

```text
RaiseAsync(alertCode, subject?, affected?, reasonCode?, correlationId?)
ResolveAsync(alertCode, subject?)
```

`alertCode` and `reasonCode` come from closed lists in the code. `subject` is a registered job, a configured queue or a reason code, never a business record.

| Producer | How it is connected | Raise | Resolve |
|---|---|---|---|
| **All scheduled jobs** (rules sweeps, SPE sync, access jobs, and others) | Once: a wrapper around `IBackgroundJobStore`, registered in `Infrastructure/DI/SchedulingModule.cs`. No job changes | A run fails after its retries. Skipped runs, and runs stopped by a restart (recorded as failed today), do not count | The next successful run |
| **Failed messages** | One new scheduled job, `system-alert-sweep`, that reads the failed-message part of each queue through `DeadLetterQueueService` | A queue has failed messages; "affected" is the number | The queue has none |
| **Held inbound e-mail** (step 2) | Today's bell for each held e-mail stays until both conditions are met: an administrator can find every held e-mail from the row, and the system knows when none is held | At least one e-mail is held; "affected" is the number | None is held any more. If a person closes the row earlier, the next sweep opens it again |
| **Rules: daily check** | A failed run comes with the scheduler. "Did not finish in time" is raised by another job, because a stopped check cannot report itself | Failed, or not finished in time | A complete check |
| **Rules: no paralegal** | The daily check, at the end of a pass | One row with the number of rights. The findings themselves stay on the rights, where normal access applies | The number is 0 |
| **Rules: Tasks that nobody could be given** (planned, lapse of rights) | The run that makes the Tasks | One row with the number of Tasks | The number is 0 |
| **Rules: a run that stopped at its limit** (planned, lapse of rights) | The run itself, when it would change more rights than its limit allows | The run stopped | A later complete run |
| **Rules: runs that failed for good** | `EvaluateActionJobHandler`, where a run is written as Failed for the last time | One row per reason code, with a link to a view of failed runs | A person closes it |
| **Rules job outside the BFF** (planned, `projects/spaarke-rules-engine-r1/notes/rules-job-replan.md`) | The BFF raises it, from the completion message or its own time limit. The job gets no access to the table | Failed or timed out | A later run completes |
| **Azure alerts** (step 3) | The sweep reads fired alerts from Azure Monitor. No inbound route. Known rule names are mapped to alert codes; an unknown one gets a general text | An alert has fired | Azure reports it resolved |

A new producer adds its codes to the list and one call. It does not send its own bell or mail. The rules engine sends nothing before step 1 is on master.

**Limits we accept**
- If the whole service, its scheduler or Dataverse is down, nothing is written. The Azure e-mail covers that.
- A job that never starts reports nothing. For an important check, another job watches it, as for the daily check above.
- `DeadLetterQueueService` looks at no more than 100 messages for its summary, so a large queue shows "100 or more", and growth above that is not visible. It also reads only the queues on its fixed list; that list must grow. The spec decides whether a true count is worth the extra Azure permission it needs.

## 7. How an administrator is told

- **Bell** (existing `NotificationService`) with a link to the row, for Critical and Warning, once per opening.
- **For a job, the bell waits for the second failure in a row.** Jobs that run daily or less often ring at the first. The row itself appears at the first failure.
- **Information** never rings.
- **E-mail** for Critical only, in step 2, through the existing `CommunicationService`.
- **Recipients** are the members of one administrator group in Dataverse, read by the same rules and the same code as the rules engine's notice groups (`Services/Rules/Execution/Outcomes/Notify/NoticeGroups.cs`). The group only names people and grants nothing.
- **Being in the group and being able to read the list are two things.** Before each bell or e-mail, the service checks that the person is enabled, internal and can read the table. If not, that person gets nothing, and the log gets a warning with the id only.
- **If the group is missing, not allowed, too large or empty,** nobody gets a bell, the row stays in the list and a warning is logged. The message does not go to anyone else instead.

## 8. Steps

| Step | Delivers | Needs |
|---|---|---|
| **1** | Table, view, form, menu item, role; the service; the bell; all scheduled jobs | The owner's answers (given 2026-12-25, §10) |
| **2** | Failed messages; held e-mail; rules producers, each as its part of the engine is ready; e-mail for Critical | Step 1 |
| **3** | Azure alerts in the list | The owner's yes per environment: the application needs permission to read alerts, limited to the resource group |

These are live steps through the release coordinator, each with the owner's go per environment: creating the table and menu item, creating the role, giving the role to people, and the permission to read Azure alerts. uac-r2 reviews the exact rights of the role before it is created.

**Reviews by uac-r2:** one of the code of step 1, and one of each new producer that counts business records.

**Done, for step 1:** a job that fails twice gives one row and one bell per recipient; a third failure only changes the counter; a success closes the row; a new failure opens it again; two servers raising the same problem give one row; a failed alert write does not change the job's result; a user without the role cannot read the table; a group member who cannot read the table gets no bell; every alert code has a fixed text without names and a link from the allowed list; the guard test fires on a sample that decides from the table; the bell for a held e-mail is unchanged.

## 9. Placement, justification and ADRs

**Placement (root `CLAUDE.md` §10, `.claude/constraints/bff-extensions.md` §A, ADR-052): in the BFF.** The events happen there: the scheduler, the queue readers and the rules engine run in the BFF, and so do the notification service and the Dataverse connection. The sweep is one short scheduled read, for which a separate host would only add parts (ADR-052's tie-breaker). It is an `IScheduledJob` (ADR-036), not a new timer. No AI dependency, no package, no endpoint. Expected publish-size change: well under 0.1 MB, to be measured per task against a fresh master build.

**Component justification (root `CLAUDE.md` §11)**

| New | Existing | Why not extend it | Without it |
|---|---|---|---|
| Table `sprk_systemalert` | `sprk_notificationoutbox`, `appnotification`, `sprk_backgroundjobrun`, `sprk_processingjob` | The first two hold one copy per person; the last two one row per run, and ADR-036 forbids scheduled jobs in `sprk_processingjob`. None can hold a shared status for a queue or a finding | Administrators have no shared list, which is the owner's request |
| `SystemAlertService` (concrete class, ADR-010) | `NotificationService` | It sends one bell to one person and knows no key, counter or status. The new service calls it | Each producer builds its own grouping and recipients |
| Wrapper around `IBackgroundJobStore` | `InMemoryBackgroundJobStore` | It is in the shared library, which must not know Dataverse or notifications. The interface is unchanged | Every job must be changed, and a new one can be forgotten |
| Job `system-alert-sweep` | `DeadLetterQueueService` | It answers when asked; nothing asks on a schedule | Messages that failed for good stay unseen (#2848) |

Reused without change: `NotificationService`, `CommunicationService`, the notice-group rules, the scheduler with its lease, and the native list and form.

**ADR tensions:** none that needs an exception.
- *ADR-047 (one notification route):* the list is a record of state, not a delivery route. The bell goes through the existing service. The reserved outbox kind `system-alert` stays reserved.
- *ADR-036:* the job contract does not change. The wrapper does not replace the durable run store of #983; either can come first.
- *ADR-002:* no plugin. *ADR-032:* the service is always registered; one setting turns the writing off.

## 10. Owner decisions

The owner accepted all six recommendations on 2026-12-25. This settles the design. It is not the go for the live steps in §8; each of those still needs the owner's yes per environment.

| # | Question | Decision |
|---|---|---|
| 1 | One list in the model-driven app, or a page in the Console? | The model-driven app. A Console widget can follow and would read the same table |
| 2 | Who is told? | One administrator group that you manage. You are its first member, also as rules administrator. Each member also needs the role from §5 |
| 3 | Does the rules administrator see everything, or only rules messages? | Everything. The rows hold no client information, and "Area" filters the list |
| 4 | Is the bell enough? | Bell first; e-mail for Critical in step 2 |
| 5 | Should Azure alerts also appear in the list? | Yes, as step 3. Keep the Azure e-mail in any case |
| 6 | "No paralegal": one row with a number, or one row per right? | One row with a number. The findings stay on the rights |

**Access and roles:** uac-r2 agreed on 2026-12-25 to the role, the recipient group and the "no names" rule. The resulting requirements are in §5 to §8. No access question is open for the design.
