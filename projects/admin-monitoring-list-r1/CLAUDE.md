# Admin Monitoring List — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project.

## 1. Scope and status

One shared list, "System alerts" (`sprk_systemalert`), in the ADMIN area of the model-driven app: one row per problem in Spaarke's own operation, written by the BFF, with a bell when a problem opens. Out of scope: notices to users about their own work (#4477), run history and dashboards (#983), a Console widget, new endpoints, build and test alerts.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`.

## 2. Binding rules for this project

- No names: rows, bells, e-mails and logs hold fixed texts, codes, technical ids and totals only (NFR-01).
- Alert codes, reason codes, subjects and links are closed lists in code; no producer passes free text (FR-06).
- Raising or resolving an alert never fails or delays the work that calls it (FR-07, NFR-02).
- Nothing in the product decides anything from `sprk_systemalert` (FR-19).
- No `IScheduledJob` class changes for this project (FR-10). `IBackgroundJobStore` and `IScheduledJob` do not change.
- `SystemAlertService` never depends on `IBackgroundJobStore`, `ScheduledJobRegistry` or `ScheduledJobRegistration`: the registrations create the sweep job, and the sweep depends on the service.
- One setting per environment, off by default, read inside an always-registered service (FR-20).
- No fallback recipient (FR-13). "No answer" to a recipient check means no bell (FR-14).
- Today's bell for a held e-mail stays until FR-22 and FR-23 are met.
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue.

ADR tensions approved for this project: none.

## 3. Owner directives and standing decisions

- 2026-12-25 — all six design recommendations accepted: `design.md` §10. This is not the go for the live steps.
- 2026-12-25 — each live step (create table and menu entry, create role, give the role to people, permission to read Azure alerts) needs the owner's yes per environment.
- 2026-12-25 — the repository is public: neutral wording, no names of people or members of roles, nothing about what is missing or unprotected.

## 4. Coordination

- `unified-access-control-r2` — reviews the exact rights of the role before it is created, the code of step 1, and each producer that counts business records. Access and role questions go there.
- `spaarke-rules-engine-r1` — producer in step 2; sends nothing before step 1 is on master. Owns `Services/Rules/**` and `NoticeGroups`.
- `scheduled-jobs-migration` — shares `SchedulingModule.cs` and `Spaarke.Scheduling`; every job it moves is covered without extra work.
- Release coordinator — the only session that deploys. Send it the request; never deploy from here.
- `/conflict-check` before every BFF pull request.

## 5. Environment and live actions

- Nothing is created on any environment yet. Scripts are dry run by default; `-Apply` only in tasks 004, 018, 028 and 032.
- The setting stays off on an environment until its table exists.

## 6. Gotchas — do not re-learn

- 2026-12-26 — `RecordRunCompleteAsync` gets the run id only: the wrapper keeps the job id from `RecordRunStartAsync`.
- 2026-12-26 — a cancelled run is recorded with `Success: false`; tell it apart by `JobRunResult.Cancelled`, never by its message.
- 2026-12-26 — `SystemAlertProblem.For` returns null for a refused subject: write no row and log the code only (task 012).
- 2026-12-26 — `NoticeGroupGrantsNothingGuardTests` lists the files that may name a notice-group type: add the new file with its reason (task 013).
- 2026-12-26 — `FeatureRolePrivilegeGuardTests` asserts that exactly one role has a pinned set: update that assertion with the new role (task 002).
- 2026-12-26 — `NotificationRecipientAccess` cannot answer for an organization-owned table and `UserPrivilegeChecker` caches for hours: use `CallerRecordAccessProbe.PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync`.
- 2026-12-26 — `DeadLetterQueueService.GetSummaryAsync` looks at no more than 100 messages: show "100 or more".

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/reuse-scan.md` · `notes/decisions.md`
- Applicable ADRs: 002, 010, 015, 027, 032, 036, 038, 047, 052
- Related projects: `unified-access-control-r2`, `spaarke-rules-engine-r1`, `scheduled-jobs-migration`

Tasks: 27 (Phase 1: 001-005; Phase 2: 010-018; Phase 3: 020-028; Phase 4: 030-032; wrap-up 090).
