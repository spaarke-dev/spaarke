# Project Plan: Admin Monitoring List (admin-monitoring-list-r1)

> **Last Updated**: 2026-12-26
> **Status**: Ready for Tasks
> **Spec**: `spec.md` · **Design**: `design.md`

## 1. Executive Summary

**Purpose**: give administrators one shared list, "System alerts", of the problems in Spaarke's own operation.

**Scope**:
- Step 1: table, view, form, menu entry, role; `SystemAlertService`; all scheduled jobs as producers; bell messages
- Step 2: failed messages per queue, held inbound e-mail, rules engine producers, e-mail for Critical
- Step 3: Azure alerts in the same list

**Estimated effort**: 30 tasks of 2 to 4 hours each (task sizing, not a schedule). Step 1 is 14 of them. Several step 2 and 3 tasks wait for other work.

## 2. Architecture Context

### Design constraints
- **ADR-002**: no plugins. **ADR-010**: concrete classes, one feature module. **ADR-015**: ids, counts and codes only
- **ADR-027**: table and role reach customers through SpaarkeMaster only. **ADR-032**: service always registered, the setting is read inside it
- **ADR-036 / ADR-052**: scheduled work through `IScheduledJob` in the BFF. **ADR-038**: tests under the KEEP folders. **ADR-047**: no second delivery route

### Key technical decisions

| Decision | Rationale | Impact |
|---|---|---|
| Row id from the key `area:kind:subject` | Two servers cannot create the same problem twice | FR-02; `IntakeRunStore.NameGuid` |
| The bell rings on the write that brings the counter to its threshold | The write is version-checked, so exactly one server sees that value. No extra column | FR-11 |
| Subjects are a closed type, made from a job definition, a queue on the allowed list or a reason code | No free text. The wrapper passes the job's name and schedule | FR-06, FR-11 |
| `SystemAlertService` does not depend on the job registrations, the registry or the store | The sweep depends on the service, and the registrations create the sweep: that would be a cycle at start | Tasks 012, 014, 020 |
| Two scripts for the table (schema, then view/form/menu), dry run by default | Same shape as the existing scripts; the live run is a separate step with the owner's yes | Tasks 001, 003, 004 |

### Discovered Resources

**Skills**: `task-execute`, `dataverse-create-schema` and `dataverse-deploy` (001 to 005), `bff-deploy` (018, 028, 032; run by the release coordinator), `code-review`, `adr-check`, `conflict-check`, `test-diet` (090).

**Knowledge**: `.claude/constraints/bff-extensions.md`, `jobs.md`, `testing.md`, `provisioning.md` (Dataverse package); `.claude/patterns/api/scheduled-jobs.md`, `service-registration.md`, `send-email-integration.md`; `docs/guides/MONITORING-AND-ALERTING-GUIDE.md`, `docs/guides/BACKGROUND-JOBS-ADMIN-GUIDE.md`; `docs/standards/DATA-ACCESS-DECISION-CRITERIA.md`.

**Reusable code** (`notes/reuse-scan.md` holds the reuse verdict per capability):
- `Infrastructure/DI/SchedulingModule.cs`, `Spaarke.Scheduling/InMemoryBackgroundJobStore.cs`, `ScheduledJobHost.cs`
- `Services/NotificationService.cs`, `Api/ExternalAccess/GrantAccessNotifier.cs` (bell with a record link)
- `Services/Rules/Execution/Outcomes/Notify/NoticeGroups.cs`, `Infrastructure/ExternalAccess/CallerRecordAccessProbe.cs`, `Services/Identity/SystemUserIdentityResolver.cs`
- `Services/Ai/DurableWorkflows/Runner/DurableRunRowStore.cs` (row-version updates)
- `scripts/Set-IpWizardRunSchema.ps1` (schema script), `scripts/Deploy-IpMatterManagementUi.ps1` and `scripts/Deploy-IpAdministration.ps1` (view, form and menu)

**Dataverse check**: `sprk_systemalert` is in no source file, so task 001 creates it. Live Dataverse was not read during planning.

**Hot-path overlap**: BFF only. Many active projects touch the BFF; the ones that touch the same files are `scheduled-jobs-migration` (`SchedulingModule.cs`, `Spaarke.Scheduling`) and `spaarke-rules-engine-r1` (`Services/Rules/**`, `NoticeGroups`). Run `/conflict-check` before each BFF pull request. No open pull request touched the files of step 1 at planning time, judged by title and branch.

## 3. Implementation Approach

```
Phase 1: Table, screen and role   (001-005)
Phase 2: Service, jobs and bell   (010-018)   -> step 1 is live on dev
Phase 3: More producers, e-mail   (020-028)   -> step 2
Phase 4: Azure alerts             (030-032)   -> step 3
Wrap-up                           (090)
```

**Critical path**: 011 → 012 → 013 → 014 → 017 → 018 → step 2. The live part (001 to 004) must be done before 018.

**Owner gates**: 004 (create table, menu entry and role on dev), 018 (give the role to people, name the group), 022 (held e-mail), 030 (permission to read Azure alerts). Every other environment needs its own yes.

**High-risk items**: concurrent writes to one row (012); the recipient checks (013); the exact rights of the role (002).

## 4. Phase Breakdown (WBS)

### Phase 1: Table, screen and role
- [ ] 001 Schema script and data-model page for `sprk_systemalert`
- [ ] 002 Role for this table alone, pinned in the guard; rights of the application's own role
- [ ] 003 Script for views, form and the ADMIN menu entry
- [ ] 004 Run the scripts on dev (owner's yes, release coordinator)
- [ ] 005 Bring the created parts into the SpaarkeMaster source

**Outputs**: scripts, role file, unpacked solution source. **Requirements**: FR-01, FR-16, FR-17, FR-18, NFR-05.

### Phase 2: Service, jobs and bell
- [ ] 010 Mark cancelled runs on `JobRunResult`
- [ ] 011 Alert codes, reason codes, subjects, key and state rules
- [ ] 012 `SystemAlertService`: raise and resolve
- [ ] 013 Recipients and bell
- [ ] 014 Wrapper around `IBackgroundJobStore`
- [ ] 015 Guard: nothing decides from this table
- [ ] 016 Guides
- [ ] 017 Step 1 review and merge
- [ ] 018 Step 1 on dev

**Requirements**: FR-02 to FR-15, FR-19, FR-20, NFR-01 to NFR-04, NFR-06, NFR-07.

### Phase 3: More producers and e-mail
- [ ] 020 Sweep of failed messages per queue
- [ ] 021 E-mail for Critical
- [x] 022 Held e-mail: settle the two open questions
- [ ] 023 to 023d Held e-mail: the row, the admin commands, the list in the app, then removal of the bells the row replaces
- [ ] 024 Rules: runs that failed for good
- [ ] 025 Rules: daily check not finished, rights without a paralegal
- [ ] 026 Rules: Tasks nobody could be given, run stopped at its limit
- [ ] 027 Rules: job outside the BFF
- [ ] 028 Step 2 on dev

**Requirements**: FR-21 to FR-25.

### Phase 4: Azure alerts
- [ ] 030 Rule names, codes and permission
- [ ] 031 Read fired alerts in the sweep
- [ ] 032 Step 3 on dev

**Requirements**: FR-26.

### Wrap-up
- [ ] 090 Project wrap-up

## 5. Dependencies

| Dependency | Needed by | Status |
|---|---|---|
| Owner's yes per live step and environment | 004, 018, 028, 032 | Asked at each step |
| uac-r2 review: exact rights of the role; code of step 1; each producer that counts business records | 004, 017, 025, 026 | To request |
| Administrator group (a Dataverse team that `NoticeGroups` accepts), id in the settings | 018 | Owner |
| Rules engine daily check (its tasks 405k to 405o) | 025 | Not finished there |
| Rules engine lapse of rights; job outside the BFF | 026; 027 | Planned there |
| Permission to read Azure alerts, limited to the resource group | 032 | Owner |

## 6. Testing Strategy

- **Pure rules** (`tests/unit/domain/SystemAlerts/`): code list, subjects, key, state table, bell threshold
- **Writes** (`tests/integration/data-mutation/SystemAlerts/`): raise, resolve, version conflict, concurrent first raise, faults and time limits, recipients
- **Scheduler** (`tests/unit/Spaarke.Scheduling.Tests/`): the cancelled flag
- **Guards** (`tests/Spaarke.ArchTests/`): the role's pinned rights, the table's only writer, the notice-group readers
- One local ArchTests run at a time on this PC

## 7. Acceptance Criteria

The success criteria in `spec.md`, checked in task 018 for step 1, 028 for step 2 and 032 for step 3.

## 8. Risk Register

| Risk | Mitigation |
|---|---|
| Two servers write the same row at once | Calculated id and version-checked updates; concurrency tests in 012 |
| Alert work delays or breaks a job | Fixed time limits, all faults caught; tests in 012 and 014 |
| Alert text shows a name | Closed code list, a test over the whole list (011) |
| The role gets more rights than intended | Pinned set in the guard (002); uac-r2 review before creation |
| The table is missing on an environment | The setting is off by default (FR-20) |
| Step 2 waits long for other projects | Each producer ships on its own; 020, 021 and 024 do not wait for them |

## 9. Next Steps

1. Owner reviews `tasks/TASK-INDEX.md`.
2. Start with wave 1: tasks 001, 010 and 011.
