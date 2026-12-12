# Async family push — design note (follow-up to DI-045)

> **Status**: Draft for a follow-up project, 2026-12-12. Not started.
> **Owner decisions (2026-12-12)**: run large pushes as a **background job inside the BFF** (ADR-004). An Azure Function may be evaluated **later**, not now. **No Dataverse plugins** (ADR-002).
> **Origin**: DI-045 (#2098, PR #4127) made a large push stop before the request limit and the Record Family panel continue it in rounds. This note covers what that fix leaves open for very large families.

## 1. Problem

A field-mapping push (`POST /api/v1/field-mappings/push`, `src/server/api/Sprk.Bff.Api/Api/FieldMappings/FieldMappingEndpoints.cs`) writes the children of one target table one at a time. Each child takes about 17 Dataverse calls: the write itself, the re-file owner step, the core-ancestor restamp and the mirror sessions. Since DI-045:

- one request stops starting children after 150 s (`FieldMappingPush:ChildWriteBudgetSeconds`, max 180) and returns `notAttemptedChildIds`;
- the Record Family panel resends those ids, up to 10 rounds per table.

That covers roughly 1,500 children of one table per click. Its product limits:

| Limit | Effect |
|---|---|
| The dialog must stay open | Closing it, or the browser, stops the push partway. Nothing is corrupted, but the user has to push again. |
| Ten rounds per click | A family with more than about 1,500 children of one table needs another click. |
| Synchronous rounds | The user watches progress for many minutes, and nothing tells them it finished if they look away. |

## 2. Goal

For a push over a threshold (decided in the project, for example more than 200 children of one table), the panel queues the push, closes or moves on, and the user is told when it finishes. The result is the same counts and per-child outcomes the synchronous push gives today. Small pushes stay synchronous, as they are now.

## 3. Shape (owner direction: a background job inside the BFF)

1. **Request (synchronous, as the caller).** The push endpoint, or a sibling endpoint, does everything the push does before its child loop:
   - validate the request;
   - check Read on the source with the caller's own rights;
   - read the family as the caller and confirm the `childIds`;
   - check Write per child.

   If the confirmed set is over the threshold, it creates a job record and enqueues an ADR-004 job, then answers `202 Accepted` with the job id. Authorization is decided inside the request (ADR-052: "authorized first").
2. **Job (ADR-004).** An `IJobHandler` on the existing Service Bus processor (`Services/Jobs/ServiceBusJobProcessor.cs`, `JobContract.cs`) processes the confirmed children in batches. It runs the same per-child path the endpoint uses today, through `ApplyMappingsToChildRecordsAsync`, extracted so the endpoint and the handler share it. No second copy of the push logic.
3. **Status.** The job writes progress and the final counts (attempted, written, refused, skipped, not attempted). The panel and the Console poll a caller-scoped status endpoint; only the user who started the job can read it.
4. **Notification.** On completion the user gets an in-app notification through the existing notification path, with the counts and a link to the family.

## 4. The design question to settle first: identity

Today the push reads and writes **as the caller**, through Dataverse impersonation (`MSCRMCallerID`, `IImpersonatedCommunicationQuery`, around `FieldMappingEndpoints.cs:466`). The caller's own rights decide every child.

A queued job does not have the caller's token, and ADR-052 forbids carrying it there: the token must not leave the request. The only exception, the detached caller run, covers playbook runs only. So the job runs as the BFF's managed identity and **impersonates the caller** (`MSCRMCallerID` = the caller's systemuser id, recorded at enqueue). Dataverse then applies the caller's privileges and sharing to every read and write, as it does today.

This needs sign-off from the owner and uac-r2 before the project starts:

- **Is app-only plus `MSCRMCallerID` impersonation from a job acceptable under ADR-028?** A5 covers impersonated answers for root sets. Check whether a job may act for a user this way, or whether an ADR-028 amendment is needed (CLAUDE.md §6.5). Precedents to read: `SecureDesignationRemoval` ("the user a writer ACTS AS by impersonation") and `ExternalTeamShareSynchronizer` (`CallerSystemUserId`).
- **Rights are re-checked per child at write time**, not only at enqueue. A caller who loses access mid-job stops being written for. This is the same rule uac-r2 asked for on the DI-010 resume (#4152).
- **A disabled or deleted user stops the job** at the next batch, fail closed.
- **The job's record is caller-scoped:** status and results are readable only by the caller, with no oracle on records they can't see.

## 5. Constraints (binding)

- **No Dataverse plugins** (ADR-002). Every invariant stays in the BFF write path.
- **ADR-004:** the handler is idempotent per child, so a redelivered message never pushes a child twice with different results. A child already written in this job is skipped on retry. `MaxAttempts` and dead-lettering follow `JobContract`.
- **ADR-052:** placement is in the BFF (B1, the caller's identity; B2, a large share of domain code). Azure Function evaluation is deferred by owner decision. Record that in the project's Placement Justification.
- **One code path:** the synchronous push and the job call the same per-child code; DI-045's budget stays for the synchronous path.
- **Dataverse service-protection limits:** batch size and concurrency are set so one large job doesn't throttle the tenant. Start sequential, as today.
- **BFF hygiene (`.claude/constraints/bff-extensions.md`):** placement decision, publish-size delta, no new package expected, and tests.

## 6. Open questions for the project

1. **Threshold:** a fixed number of children, or "anything over one synchronous round"?
2. **One job per table or one per push:** the panel pushes table by table today.
3. **Cancellation:** can the user cancel a running job? Children already written stay.
4. **Concurrency:** what happens to a second push on the same family while a job runs? Refuse, or queue behind it.
5. **Where the status lives:** reuse the background job store (`Spaarke.Scheduling/IBackgroundJobStore.cs`) or a Dataverse row the user can see in the family.
6. **Legacy clients:** none live (DI-067, #4147); only the Record Family panel needs the queued flow.

## 7. Out of scope

- Azure Functions (deferred).
- Dataverse plugins (never).
- Bulk `UpdateMultiple`: the per-child follow-up steps (re-file owner, restamp, mirror sessions) keep the path per child. It may be revisited for the plain field write only.
