using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Search;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;

// =====================================================================================================================
// spaarke-intake-pipeline-r1 task 044, status half (spec FR-21 b, c; NFR-02).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). A thin, read-only MCP adapter inside the BFF over
// IntakeRunStatusService (task 024), the one owner of the run status of a request, on the /mcp/legal-operations host: no package, no DI
// registration (found by [McpArea]; the service and the caller's Dataverse client are already registered), no background work, no
// AI-internal type, no write.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: GET /api/intake/requests/{requestId}/runs (IntakeRunStatusAuthorizationFilter, then IntakeRunStatusService.GetAsync with the
//     caller's readable outputs); spaarke_show_record resolves a number as the caller, but for matters and projects only.
//   Extension: this IS the extension: the service is reused unchanged; the only new logic is the number lookup, the slim projection and
//     the open links.
//   Cost of doing nothing: a Copilot user cannot ask where their intake request is (FR-21).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_get_request_status</c> (FR-21): where one intake request is, by its number or id, for a caller who may read it. Read-only,
/// model-visible, no widget.
/// </summary>
/// <remarks>
/// <para><b>As the caller.</b> A number is resolved to one id by a read of <c>sprk_servicerequests</c> as the caller
/// (<see cref="IDataverseUserClient"/>). For a number and for an id alike,
/// <see cref="IntakeRunStatusService.CanCallerReadAsync"/> must then allow Read on the request, and only then is
/// <see cref="IntakeRunStatusService.GetAsync"/> asked, with the caller's readable outputs. No caller is <c>UserContextRequired</c>;
/// nothing falls back to app-only.</para>
/// <para><b>One not-found.</b> No Read, an unknown number or id, a number on more than one row and a row that is not an intake request are
/// the same <c>INTAKE_REQUEST_NOT_FOUND</c>, and so is a caller check that could not be answered (it fails closed, as on the REST route). Any
/// other read that could not answer is <c>INTAKE_STATUS_UNAVAILABLE</c>.</para>
/// <para><b>Result (ADR-015).</b> Stage, the newest <see cref="MaxRuns"/> runs (status, current stage, times), links to the request and to
/// the output documents the service returned (approved only, those the caller may open; at most <see cref="MaxOutputsPerRun"/> a run). No
/// document name or text, AI output, hold or error code, admin-attention text or reject reason. Logs: ids, outcome and exception type.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class GetRequestStatusTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_get_request_status";

    internal const string RequestArgument = "request";

    /// <summary>The longest <c>request</c> value accepted, after trimming (a braced GUID is 38 characters).</summary>
    internal const int MaxRequestTextLength = 40;

    /// <summary>The prefix of a request number (the <c>RQST-{SEQNUM:4}</c> autonumber of <c>sprk_servicerequestnumber</c>).</summary>
    internal const string NumberPrefix = "RQST-";

    /// <summary>The most runs a result lists, newest first.</summary>
    internal const int MaxRuns = 5;

    /// <summary>The most output documents a result links per run.</summary>
    internal const int MaxOutputsPerRun = 10;

    private const string RequestTable = "sprk_servicerequest";
    private const string RequestIdColumn = "sprk_servicerequestid";
    private const string RequestNumberColumn = "sprk_servicerequestnumber";

    /// <summary>THE not-found: one code, message and status whatever the cause, as the REST route answers.</summary>
    private static readonly McpToolError NotFound =
        new(IntakeRunStatusService.RequestNotFoundCode, IntakeRunStatusEndpoints.NotFoundDetail, StatusCodes.Status404NotFound);

    private static readonly McpToolError Unavailable =
        new(IntakeRunStatusService.StatusUnavailableCode, "The status could not be read right now. Try again.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: telling the signed-in user where a Spaarke intake request (a service request sent to the legal team for review, for "
        + "example an NDA) is: its stage, its review runs (newest first), a link to the request and, once a run is approved, links to the "
        + "output documents the user may open. request is the request number (for example RQST-0031) or the request's id (GUID). Not for: "
        + "submitting a request or a document; claiming, approving or rejecting; listing or searching requests; what a document or a review "
        + "says; matters or projects (use spaarke_show_record); tasks (use spaarke_get_task). A request that does not exist and one the "
        + "user may not read return the same not-found answer.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [RequestArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = MaxRequestTextLength,
                ["description"] = "The request number (for example RQST-0031), or the request's id (GUID).",
            },
        },
        ["required"] = new JsonArray(RequestArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            GetAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Get a request's status",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (rows = 1 when a status was returned).</summary>
    internal static Task<CallToolResult> GetAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        IDataverseUserClient user,
        IntakeRunStatusService status,
        IOptions<DataverseOptions> dataverse,
        TimeProvider time,
        ILogger<GetRequestStatusTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, user, status, dataverse.Value.EnvironmentUrl, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        IDataverseUserClient user,
        IntakeRunStatusService status,
        string? environmentUrl,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read. Checked before anything else with the test every tool applies.
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!DocumentToolSupport.TryReadStringArguments(arguments, ToolName, [RequestArgument], http, out var values, out var argumentError))
        {
            return argumentError!;
        }

        string? number = null;
        if (Guid.TryParse(values[0], out var requestId))
        {
            if (requestId == Guid.Empty)
            {
                return InvalidRequestArgument(http);
            }
        }
        else if (IsRequestNumber(values[0]))
        {
            number = values[0].ToUpperInvariant();
        }
        else
        {
            return InvalidRequestArgument(http);
        }

        try
        {
            if (number is not null)
            {
                var (found, lookupError) = await FindByNumberAsync(user, number, cancellationToken);
                if (lookupError is not null)
                {
                    return DocumentToolSupport.Failure(lookupError, http);
                }

                (requestId, number) = found;
            }

            var token = TokenHelper.ExtractBearerTokenOrNull(http!);
            if (!await status.CanCallerReadAsync(token, requestId, cancellationToken))
            {
                return DocumentToolSupport.Failure(NotFound, http);
            }

            var runStatus = await status.GetAsync(requestId, status.CallerReadableOutputs(token), cancellationToken);
            if (runStatus is null)
            {
                return DocumentToolSupport.Failure(NotFound, http);
            }

            if (number is null)
            {
                var (read, readError) = await ReadNumberAsync(user, requestId, cancellationToken);
                if (readError is not null)
                {
                    return DocumentToolSupport.Failure(readError, http);
                }

                number = read;
            }

            return ResultOf(runStatus, number, DecisionsTextSummary.ConsoleBaseUrl(environmentUrl));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // ADR-015: the id and the exception type only. A caller who has gone away rethrows.
            logger.LogWarning(
                "MCP tool {ToolName}: the status read faulted ({ExceptionType}). RequestId={RequestId}",
                ToolName, ex.GetType().Name, requestId);
            return DocumentToolSupport.Failure(Unavailable, http);
        }
    }

    /// <summary>A request number: <see cref="NumberPrefix"/> (any case) and at least one more character, with no space or control character.</summary>
    private static bool IsRequestNumber(string value) =>
        value.Length <= MaxRequestTextLength
        && value.Length > NumberPrefix.Length
        && value.StartsWith(NumberPrefix, StringComparison.OrdinalIgnoreCase)
        && !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    private static CallToolResult InvalidRequestArgument(HttpContext? http) =>
        DocumentToolSupport.InvalidArgument(
            $"'{RequestArgument}' must be a request number (for example RQST-0031) or the request's id (a GUID).", http);

    /// <summary>
    /// The one request carrying <paramref name="number"/>, read as the caller: an exact match, two rows at most. None, or more than one, is
    /// <see cref="NotFound"/>; a read that could not answer is <see cref="Unavailable"/>.
    /// </summary>
    private static async Task<((Guid Id, string Number) Found, McpToolError? Error)> FindByNumberAsync(
        IDataverseUserClient user, string number, CancellationToken cancellationToken)
    {
        var response = await user.GetAsync(
            $"{IntakeApprovalService.RequestEntitySet}?$select={RequestIdColumn},{RequestNumberColumn}"
            + $"&$filter={RequestNumberColumn} eq '{DataverseContactIdentityStore.Literal(number)}'&$top=2",
            cancellationToken);
        if (!response.IsSuccess)
        {
            // A caller with no Read privilege on the table is refused the query: the not-found of any request they may not read.
            return (default, FailureOf(response, response.StatusCode == StatusCodes.Status403Forbidden));
        }

        if (response.Body is not { ValueKind: JsonValueKind.Object } body
            || !body.TryGetProperty("value", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            return (default, Unavailable);
        }

        if (rows.GetArrayLength() != 1)
        {
            return (default, NotFound);
        }

        var row = rows[0];
        return Guid.TryParse(TextOf(row, RequestIdColumn), out var id) && id != Guid.Empty
            ? ((id, TextOf(row, RequestNumberColumn) ?? number), null)
            : (default, Unavailable);
    }

    /// <summary>The number of a request named by id, read as the caller; null when the row has none.</summary>
    private static async Task<(string? Number, McpToolError? Error)> ReadNumberAsync(
        IDataverseUserClient user, Guid requestId, CancellationToken cancellationToken)
    {
        var response = await user.GetAsync(
            $"{IntakeApprovalService.RequestEntitySet}({requestId:D})?$select={RequestNumberColumn}", cancellationToken);
        if (!response.IsSuccess)
        {
            return (null, FailureOf(
                response, response.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound));
        }

        return response.Body is { ValueKind: JsonValueKind.Object } body
            ? (TextOf(body, RequestNumberColumn), null)
            : (null, Unavailable);
    }

    private static McpToolError FailureOf(DataverseUserResponse response, bool refused) =>
        response.ErrorCode == DataverseUserClientErrorCodes.UserContextRequired ? DocumentToolSupport.UserContextRequired
        : refused ? NotFound
        : Unavailable;

    private static string? TextOf(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    // ---- result --------------------------------------------------------------------------------------------------------

    /// <summary>The success result: the newest runs, bounded, their open links and the few text lines. Pure.</summary>
    internal static CallToolResult ResultOf(IntakeRequestRunStatusDto status, string? requestNumber, string? consoleBaseUrl)
    {
        var requestId = status.RequestId.ToString("D");
        var link = SearchToolSupport.OpenLink(consoleBaseUrl, RequestTable, requestId);
        var runs = status.Runs.Reverse().Take(MaxRuns).Select(run => RunOf(run, consoleBaseUrl)).ToList();
        var older = status.Runs.Count - runs.Count;
        var body = new StatusBody(requestId, requestNumber, status.RequestStage, link, runs, older > 0 ? older : null);

        var text = new StringBuilder("Request ")
            .Append(requestNumber is null ? requestId : McpText.SingleLine(requestNumber))
            .Append(": ").Append(StageWords(status.RequestStage, runs.Count > 0 ? runs[0].Outcome : null)).Append('.');
        foreach (var run in runs)
        {
            text.Append("\n- Run");
            if (run.CreatedOn is { } created)
            {
                text.Append(" of ").Append(Date(created));
            }

            text.Append(": ").Append(RunWords(run.Status, run.Outcome));
            if (run.CompletedOn is { } completed)
            {
                text.Append(" on ").Append(Date(completed));
            }
            else if (run is { Outcome: null, CurrentStage: { Length: > 0 } stage })
            {
                text.Append(", at the ").Append(McpText.SingleLine(stage)).Append(" step");
            }

            text.Append('.');
            if (run.Held == true)
            {
                text.Append(" It is being looked at by the team.");
            }

            var links = run.Outputs.Where(o => o.Link is not null).Select(o => o.Link!).ToList();
            if (links.Count > 0)
            {
                text.Append("\n  Output documents: ").Append(string.Join(" ", links));
            }
            else if (run.Outputs.Count > 0)
            {
                text.Append("\n  Output documents: ").Append(run.Outputs.Count).Append('.');
            }

            if (run.OutputsNotListed is { } more)
            {
                text.Append("\n  More output documents, not listed here: ").Append(more).Append('.');
            }
        }

        if (runs.Any(r => r.OutputsMayBeIncomplete == true))
        {
            text.Append("\nSome output documents may be missing.");
        }

        if (older > 0)
        {
            text.Append("\nOlder runs, not listed here: ").Append(older).Append('.');
        }

        if (link is not null)
        {
            text.Append("\nOpen in Spaarke: ").Append(link);
        }

        return DecisionToolCall.Success(text.ToString(), body);
    }

    private static RunBody RunOf(IntakeRunStatusDto run, string? consoleBaseUrl)
    {
        var outputs = run.OutputDocumentIds
            .Take(MaxOutputsPerRun)
            .Select(id => new OutputBody(
                id.ToString("D"), SearchToolSupport.OpenLink(consoleBaseUrl, SearchToolSupport.DocumentTable, id.ToString("D"))))
            .ToList();
        var notListed = run.OutputDocumentIds.Count - outputs.Count;
        return new RunBody(
            run.Status,
            OutcomeOf(run),
            run.CurrentStage,
            run.Stages.Any(s => s.Status == IntakeStageStatuses.Held) ? true : null,
            run.CreatedOn,
            run.CompletedOn,
            outputs,
            notListed > 0 ? notListed : null,
            run.OutputsMayBeIncomplete ? true : null);
    }

    private static string Date(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>What a person needs to know beyond the run status, read from the run's stages (closed set, <see cref="RunOutcomes"/>); null
    /// when the status says it all. A run that was passed to the team ends Completed, a rejected one ends Cancelled, and an approved one is
    /// still In Progress until it is returned.</summary>
    private static string? OutcomeOf(IntakeRunStatusDto run)
    {
        string? Of(IntakeRunStage stage) => run.Stages.FirstOrDefault(s => s.Name == stage.ToString())?.Status;

        return Of(IntakeRunStage.Approve) == IntakeStageStatuses.Rejected ? RunOutcomes.NotApproved
            : Of(IntakeRunStage.Return) == IntakeStageStatuses.Skipped && run.Status == nameof(ProcessingJobStatus.Completed)
                ? Of(IntakeRunStage.Persist) == IntakeStageStatuses.Completed ? RunOutcomes.PartlyPassedToTeam : RunOutcomes.PassedToTeam
            : Of(IntakeRunStage.Return) == IntakeStageStatuses.Completed ? RunOutcomes.Returned
            : Of(IntakeRunStage.Approve) == IntakeStageStatuses.Completed && run.Status == nameof(ProcessingJobStatus.InProgress) ? RunOutcomes.BeingReturned
            : null;
    }

    /// <summary>The closed values of <see cref="RunBody.Outcome"/>.</summary>
    private static class RunOutcomes
    {
        public const string NotApproved = "NotApproved";
        public const string PassedToTeam = "PassedToTeam";

        /// <summary>The run did its work and left something for a person.</summary>
        public const string PartlyPassedToTeam = "PartlyPassedToTeam";
        public const string Returned = "Returned";
        public const string BeingReturned = "BeingReturned";
    }

    /// <param name="newestOutcome">The newest run's outcome: an approved request keeps the stage AwaitingApproval until its results are returned.</param>
    private static string StageWords(string stage, string? newestOutcome) => stage switch
    {
        "AwaitingApproval" when newestOutcome == RunOutcomes.BeingReturned => "approved, the results are being returned",
        "Submitted" => "submitted",
        "InReview" => "in review",
        "NeedsTriage" => "waiting for the team to sort it",
        "AwaitingApproval" => "waiting for approval",
        "Returned" => "returned",
        "Closed" => "closed",
        _ => "stage not known",
    };

    private static string RunWords(string status, string? outcome) => (outcome ?? status) switch
    {
        RunOutcomes.NotApproved => "not approved",
        RunOutcomes.PassedToTeam => "passed to the team, not reviewed automatically,",
        RunOutcomes.PartlyPassedToTeam => "processed, with the rest passed to the team,",
        RunOutcomes.Returned => "completed",
        RunOutcomes.BeingReturned => "reviewed, the results are being returned",
        "Pending" => "not started yet",
        "InProgress" => "in progress",
        "Completed" => "completed",
        "Failed" => "not completed",
        "Cancelled" => "cancelled",
        _ => "status not known",
    };

    /// <summary><c>structuredContent</c> of <c>spaarke_get_request_status</c>.</summary>
    internal sealed record StatusBody(
        string RequestId, string? RequestNumber, string Stage, string? Link, IReadOnlyList<RunBody> Runs, int? OlderRunsNotListed);

    /// <summary>One run: names and times, and the links to its released outputs.</summary>
    internal sealed record RunBody(
        string Status, string? Outcome, string? CurrentStage, bool? Held, DateTimeOffset? CreatedOn, DateTimeOffset? CompletedOn,
        IReadOnlyList<OutputBody> Outputs, int? OutputsNotListed, bool? OutputsMayBeIncomplete);

    /// <summary>One output document: its id and, when the environment URL is https, the link that opens it.</summary>
    internal sealed record OutputBody(string DocumentId, string? Link);
}
