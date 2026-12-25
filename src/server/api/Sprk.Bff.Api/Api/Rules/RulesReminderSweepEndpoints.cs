using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

namespace Sprk.Bff.Api.Api.Rules;

// The ReminderSweep area of the docketing rules engine (spaarke-rules-engine-r1 #4473, FR-22): what a person asks of one Task's reminders.
//   PUT /api/rules/tasks/{taskId}/reminders/{offset}/snooze     defer it for the CALLER only, until a time
//   PUT /api/rules/tasks/{taskId}/reminders/{offset}/suppress   stop it for everyone (never a Mandatory rule's own reminder)
//   PUT /api/rules/tasks/{taskId}/reminders/{offset}/override   add it, name another recipient role, or take back a suppression
// {offset} is the reminder's period before the due date (P7D). PUT: the same request twice leaves one row.
// Authorization (ADR-008, ADR-003), all AS THE CALLER and failing closed, after the group's sign-in (401):
//   1. internal callers only: the closure and interactive routes' filter (RequireInternalCallerAsync). It publishes the caller's systemuserid, which
//      is the ONLY source of the person a snooze belongs to and of who asked; no body or URL names a person.
//   2. the shared record-route filter on the Task. Snooze: Read (owner ruling 2026-12-23, "Snooze by any user who can read"), because it affects the
//      caller only. Suppress and override: Write, because they change what everyone is told. No Read, an absent Task and a probe fault are one
//      uniform 404; Read without Write is a 403.
// While the sweep is off (the default) a well-formed request is 503 rules.reminder.off, after the access checks and before anything is read or
// written. A malformed offset or time is a 400 either way.
public static partial class RulesEndpoints
{
    /// <summary><c>sprk_event</c>'s entity SET, and the operations asked of the caller on the Task.</summary>
    internal const string ReminderTaskSet = "sprk_events";

    internal const string ReminderSnoozeOperation = "read";
    internal const string ReminderTaskOperation = "write";

    static partial void RegisterReminderSweepRoutes(RouteGroupBuilder group)
    {
        group.MapPut("/tasks/{taskId:guid}/reminders/{offset}/snooze", SnoozeReminder)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter(ReminderSnoozeOperation, ReminderTaskSet, "taskId")
            .WithName("SnoozeRulesTaskReminder")
            .WithSummary("Defer one reminder of a Task for yourself")
            .WithDescription("Internal users only; the caller needs Read on the Task. Only the caller's own reminder moves; everyone else is told at the normal time. until is an ISO 8601 time with its offset, in the future, not before the reminder's own day, and at least two hours before the due date ends. If the caller is not a recipient of the reminder at that time, nothing is sent to them.")
            .Produces<ReminderRequestResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPut("/tasks/{taskId:guid}/reminders/{offset}/suppress", SuppressReminder)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter(ReminderTaskOperation, ReminderTaskSet, "taskId")
            .WithName("SuppressRulesTaskReminder")
            .WithSummary("Stop one reminder of a Task for everyone")
            .WithDescription("Internal users only; the caller needs Write on the Task. A mandatory rule's own reminder is a 422. It holds when the due date moves. An override with no role takes it back.")
            .Produces<ReminderRequestResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPut("/tasks/{taskId:guid}/reminders/{offset}/override", OverrideReminder)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter(ReminderTaskOperation, ReminderTaskSet, "taskId")
            .WithName("OverrideRulesTaskReminder")
            .WithSummary("Add a reminder to a Task, or name another recipient for one")
            .WithDescription("Internal users only; the caller needs Write on the Task. recipientRole is a role code this environment can notify, never a person; empty means the rule's own recipient. A reminder further ahead than reminders are sent is a 422; one already sent for the current due date is a 409. A mandatory rule's own recipient is always told as well.")
            .Produces<ReminderRequestResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static Task<IResult> SnoozeReminder(
        Guid taskId, string offset, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReminderSnoozeRequest? body, HttpContext http, CancellationToken ct) =>
        ReminderRequestAsync(http, (service, person) => service.SnoozeAsync(taskId, offset, body, person, ct));

    internal static Task<IResult> SuppressReminder(Guid taskId, string offset, HttpContext http, CancellationToken ct) =>
        ReminderRequestAsync(http, (service, person) => service.SuppressAsync(taskId, offset, person, ct));

    internal static Task<IResult> OverrideReminder(
        Guid taskId, string offset, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReminderOverrideRequest? body, HttpContext http, CancellationToken ct) =>
        ReminderRequestAsync(http, (service, person) => service.OverrideAsync(taskId, offset, body, person, ct));

    /// <summary>The caller is who the internal-caller filter resolved; without it (the route lost the filter) nothing is done as nobody.</summary>
    private static async Task<IResult> ReminderRequestAsync(
        HttpContext http, Func<ReminderRequestService, Guid, Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)>> run)
    {
        if (!http.Items.TryGetValue(InternalCallerItemKey, out var value) || value is not Guid person || person == Guid.Empty)
        {
            return ProblemDetailsHelper.Forbidden(AuthorizationResult.SystemFailureReasonCode,
                "Whether you may change reminders could not be verified, so this operation is refused.", http.TraceIdentifier);
        }

        var (answer, refusal) = await run(http.RequestServices.GetRequiredService<ReminderRequestService>(), person);
        return answer is not null
            ? Results.Ok(answer)
            : Results.Problem(statusCode: refusal!.Status, detail: refusal.Detail,
                extensions: new Dictionary<string, object?> { ["errorCode"] = refusal.ErrorCode, ["traceId"] = http.TraceIdentifier });
    }
}
