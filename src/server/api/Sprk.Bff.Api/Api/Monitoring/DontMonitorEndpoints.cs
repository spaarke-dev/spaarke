using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Services.Monitoring;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Api.Monitoring;

/// <summary>
/// <c>POST /api/monitoring/records/{table}/{id}/dont-monitor</c> (spaarke-data-onboarding-r1 task 046): sets or clears Don't Monitor on one
/// record. <see cref="DontMonitorAuthorizationFilter"/> judges the caller; <see cref="DontMonitorService"/> does the rest. Every non-2xx is
/// ProblemDetails with <c>errorCode</c> and <c>correlationId</c> (ADR-019).
/// </summary>
public static class DontMonitorEndpoints
{
    public const string RecordNotFoundCode = "MONITORING_RECORD_NOT_FOUND";
    public const string WriteRequiredCode = "MONITORING_RECORD_WRITE_REQUIRED";
    public const string AdminRequiredCode = "MONITORING_ADMIN_REQUIRED";
    public const string InvalidRequestCode = "MONITORING_INVALID_REQUEST";
    public const string BaselineBusyCode = "MONITORING_BASELINE_BUSY";
    public const string BaselineFailedCode = "MONITORING_BASELINE_FAILED";
    public const string ConfirmationRequiredCode = "MONITORING_CONFIRMATION_REQUIRED";
    public const string RequestIdUsedCode = "MONITORING_REQUEST_ID_USED";
    public const string RecordChangedCode = "MONITORING_RECORD_CHANGED";
    public const string DecisionRefusedCode = "MONITORING_DECISION_REFUSED";
    public const string DecisionNotRecordedCode = "MONITORING_DECISION_NOT_RECORDED";
    public const string UnavailableCode = "MONITORING_UNAVAILABLE";

    internal const int MinReasonLength = 10;
    internal const int MaxReasonLength = 500;
    private const int MaxBodyBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapDontMonitorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/monitoring/records/{table}/{id:guid}/dont-monitor", DontMonitorAsync)
            .RequireAuthorization()
            .AddDontMonitorAuthorizationFilter()
            .RequireRateLimiting("dataverse-query")
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .WithTags("Monitoring")
            .WithName("SetDontMonitor")
            .WithSummary("Set or clear Don't Monitor on a record")
            .WithDescription("Body { dontMonitor, reason (10 to 500 characters), requestId, confirm? }. For a member of Monitoring administrators (403 MONITORING_ADMIN_REQUIRED) who may write the record (403 MONITORING_RECORD_WRITE_REQUIRED). A record the caller cannot read, one that does not exist and a table without the flag are the same 404 MONITORING_RECORD_NOT_FOUND. The reason is stored in a Decision Record about the record: everyone who may read that Decision Record can read the reason, and for an invoice everyone who may open its review. A screen that offers this must show who can read the reason next to the field, before typing. Send the same requestId to repeat a request: once recorded, it writes nothing again; with another value, reason or person it is 409 MONITORING_REQUEST_ID_USED. A requestId that was never recorded counts as unused and is decided anew, so a screen keeps a requestId only for one open form and its retries. A new requestId always writes a Decision Record, also when the flag has the value already. changed in the answer says whether this call changed the flag; it is null when that cannot be told, because the record changed before this call could write it and the flag then had the value. A clear first takes what holds already as the starting point, so that it does not raise; baselined in the answer is how many stand as the starting point, those of an earlier clear or an import included. It is null when the flag was found off, also after the record changed while the call ran; the Decision Record has the number. What it cannot take is 409 MONITORING_CONFIRMATION_REQUIRED, with a confirm object and the number pastDue; repeat the request with that confirm object. Nothing is changed when the starting point cannot be taken (409 MONITORING_BASELINE_BUSY, 503 MONITORING_BASELINE_FAILED; a repeat goes on), or when no Decision Record can be filed about the record (409 MONITORING_DECISION_REFUSED; the detail says whether the record itself must be filed first, or the record it belongs to is not filed yet). 409 MONITORING_RECORD_CHANGED: the record changed while the request ran; check the record and send the request again. 503 MONITORING_UNAVAILABLE: a question or the change was not answered; repeat the request. 503 MONITORING_DECISION_NOT_RECORDED: the flag was changed, its Decision Record was not written; repeat the request. When the flag was changed before the repeat, the repeat writes a Decision Record of the value the flag has, and not of that change.")
            .Accepts<DontMonitorRequest>("application/json")
            .Produces<DontMonitorResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return app;
    }

    private static async Task<IResult> DontMonitorAsync(string table, Guid id, HttpContext http, DontMonitorService service, CancellationToken ct)
    {
        if (DontMonitorAuthorizationFilter.PersonOf(http) is not { } person)
            return Refusal(http, new DontMonitorResult(DontMonitorStatus.Unavailable));

        // Read here and not bound: a bound body is read before the filter has judged the caller, and a bad one has no errorCode.
        DontMonitorRequest? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<DontMonitorRequest>(http.Request.Body, Json, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            body = null;
        }

        var reason = body?.Reason?.Trim();
        if (body is not { DontMonitor: { } dontMonitor, RequestId: { } requestId } || requestId == Guid.Empty
            || reason is not { Length: >= MinReasonLength and <= MaxReasonLength })
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                $"The body needs dontMonitor, a requestId and a reason of {MinReasonLength} to {MaxReasonLength} characters.");
        }

        var request = new DontMonitorDecisionRecordRequest(new DecisionRecordRef(table, id), requestId, dontMonitor, reason, person);
        var result = await service.ApplyAsync(request, body.Confirm, TokenHelper.ExtractBearerTokenOrNull(http), ct).ConfigureAwait(false);
        return result is { Status: DontMonitorStatus.Ok, Response: { } response } ? Results.Ok(response) : Refusal(http, result);
    }

    /// <summary>The answer of every end but <see cref="DontMonitorStatus.Ok"/>.</summary>
    internal static IResult Refusal(HttpContext http, DontMonitorResult result) => result.Status switch
    {
        DontMonitorStatus.RecordNotFound => Problem(http, StatusCodes.Status404NotFound, "Not Found", RecordNotFoundCode,
            "No record with that id exists in a table that has Don't Monitor."),
        DontMonitorStatus.WriteRequired => Problem(http, StatusCodes.Status403Forbidden, "Forbidden", WriteRequiredCode,
            "You may not change this record."),
        DontMonitorStatus.AdminRequired => Problem(http, StatusCodes.Status403Forbidden, "Forbidden", AdminRequiredCode,
            "Only a monitoring administrator may set or clear Don't Monitor."),
        DontMonitorStatus.RequestIdUsed => Problem(http, StatusCodes.Status409Conflict, "Conflict", RequestIdUsedCode,
            "This requestId was used for another decision about this record. Send a new one."),
        DontMonitorStatus.DecisionRefused => Problem(http, StatusCodes.Status409Conflict, "Conflict", DecisionRefusedCode,
            "No Decision Record can be filed about this record, so nothing was changed."),
        DontMonitorStatus.RecordUnfiled => Problem(http, StatusCodes.Status409Conflict, "Conflict", DecisionRefusedCode,
            "No Decision Record can be filed about this record, so nothing was changed. File the record first, for example under its matter, and send the request again."),
        DontMonitorStatus.ParentUnfiled => Problem(http, StatusCodes.Status409Conflict, "Conflict", DecisionRefusedCode,
            "No Decision Record can be filed about this record, so nothing was changed. The record this one belongs to is not filed yet."),
        DontMonitorStatus.BaselineBusy => Problem(http, StatusCodes.Status409Conflict, "Conflict", BaselineBusyCode,
            "The monitoring rules are running. Nothing was changed; send the same request again later."),
        DontMonitorStatus.BaselineFailed => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", BaselineFailedCode,
            "What holds already could not be taken as the starting point. Nothing was changed; send the same request again to go on."),
        DontMonitorStatus.ConfirmationRequired => Problem(http, StatusCodes.Status409Conflict, "Conflict", ConfirmationRequiredCode,
            "Nothing was changed. Send the same request again with this confirm object to turn monitoring on.",
            ("confirm", result.Confirm), ("pastDue", result.PastDue)),
        DontMonitorStatus.RecordChanged => Problem(http, StatusCodes.Status409Conflict, "Conflict", RecordChangedCode,
            "The record changed while the request ran. Check the record and send the request again."),
        DontMonitorStatus.DecisionNotRecorded => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", DecisionNotRecordedCode,
            "Don't Monitor was changed, but its Decision Record could not be written. Send the same request again: it writes a Decision Record of the value that Don't Monitor has then, and not of this change."),
        _ => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", UnavailableCode,
            "The request could not be carried out now. Send the same request again."),
    };

    private static IResult Problem(HttpContext http, int status, string title, string code, string detail, params (string Name, object? Value)[] more)
    {
        var extensions = new Dictionary<string, object?> { ["errorCode"] = code, ["correlationId"] = http.TraceIdentifier };
        foreach (var (name, value) in more)
            extensions[name] = value;
        return Results.Problem(title: title, detail: detail, statusCode: status, extensions: extensions);
    }
}
