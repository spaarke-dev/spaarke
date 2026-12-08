using System.Globalization;
using System.Text.Json;
using Azure.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Delivery;
using Sprk.Bff.Api.Services.Communication;

namespace Sprk.Bff.Api.Api;

/// <summary>
/// One thin endpoint backing the Spaarke email composer's "insert template" feature:
/// <c>POST /api/communications/template/render</c> renders a Dataverse <c>template</c> record
/// (subject + body) with its <c>{!entity:attribute;fallback}</c> merge fields filled from an optional regarding record.
/// </summary>
/// <remarks>
/// <para>
/// Reuses the existing <see cref="IEmailTemplateService"/> (Services/Ai/Delivery) as the fetch + render
/// facade — this endpoint does NOT re-implement template retrieval or slug substitution. The endpoint's
/// only added responsibility is resolving the merge variables from a regarding record and the
/// Dataverse URL + access token the service requires.
/// </para>
/// <para>
/// <b>Authorization (unified-access-control-r2 task 161, route-sweep finding S-08).</b> The route used to check only
/// sign-in, then read ANY record of ANY table the caller named — every column, app-only — into the merge variables
/// it returned. Now <see cref="CommunicationRecordAuthorizationFilter"/> requires, as the caller, Read on the regarding
/// record (whose type must be in the live-verified <see cref="RegardingNameFields"/> catalogue) and a readable
/// template; and the merge read itself runs AS THE CALLER through <see cref="IImpersonatedCommunicationQuery"/>, so
/// Dataverse applies row AND field-level security to what can be rendered. The template body is still fetched
/// app-only inside <see cref="IEmailTemplateService"/> (owner G5: checked as the user, then read as the app), with the
/// Dataverse token from the central <see cref="TokenCredential"/> for <c>{EnvironmentUrl}/.default</c>.
/// </para>
/// </remarks>
public static class CommunicationTemplateEndpoints
{
    private const string FormattedValueSuffix = "@OData.Community.Display.V1.FormattedValue";

    public static IEndpointRouteBuilder MapCommunicationTemplateEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/communications/template/render", RenderTemplateAsync)
            .RequireAuthorization()
            .AddCommunicationRecordAuthorizationFilter(CommunicationRecordRoute.TemplateRender)
            .WithName("RenderCommunicationTemplate")
            .WithTags("Communications")
            .WithDescription("Render a Dataverse email template to a finished plain-text subject and HTML body (its {!entity:attribute;fallback} merge fields filled from an optional regarding record, else the field's fallback text), for the email composer's insert-template feature. The caller must hold Read on the regarding record and be able to read the template; the merge read runs as the caller (row and field-level security apply).")
            .Produces<CommunicationTemplateRenderResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound);

        app.MapGet("/api/communications/templates", ListTemplatesAsync)
            .RequireAuthorization()
            .WithName("ListCommunicationTemplates")
            .WithTags("Communications")
            .WithDescription("List the email templates the caller can read, for the email composer's template picker (hosts without Xrm, e.g. the Office add-ins). The list is a Dataverse query run AS the caller, ordered by name and capped at 500 (truncated = true when more than 500 exist). An unresolved caller or a Dataverse refusal is a 403; Dataverse unavailable is a 503.")
            .Produces<CommunicationTemplateListResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    /// <summary>
    /// The response a template that does not exist gets — and, since task 161, one the caller cannot read. BOTH the
    /// record filter's deny and <see cref="RenderTemplateAsync"/>'s not-found branch return this, so the two bodies
    /// cannot drift apart even if <see cref="EmailTemplateService"/> rewords its error (the handler still recognises
    /// not-found by that error's "not found" text, as before). The detail is the text the service uses for a missing
    /// template.
    /// </summary>
    internal static IResult TemplateNotFound(Guid templateId) =>
        Results.Problem(
            detail: $"Email template not found: {templateId}",
            statusCode: StatusCodes.Status404NotFound,
            title: "Template Not Found");

    /// <summary>
    /// Renders the requested template. When a regarding record is supplied, its attributes — as the CALLER can read
    /// them — become the merge variables; when absent, the template is rendered with an empty variable set (a template
    /// with no field codes still renders). Delegates the fetch + render to <see cref="IEmailTemplateService"/>.
    /// </summary>
    internal static async Task<IResult> RenderTemplateAsync(
        CommunicationTemplateRenderRequest request,
        IEmailTemplateService emailTemplateService,
        IImpersonatedCommunicationQuery impersonatedQuery,
        ICallerSystemUserResolver callerResolver,
        TokenCredential credential,
        IOptions<DataverseOptions> dataverseOptions,
        ILogger<CommunicationTemplateRenderResponse> logger,
        HttpContext context,
        CancellationToken ct)
    {
        if (request is null || request.TemplateId == Guid.Empty)
        {
            throw new SdapProblemException(
                code: "VALIDATION_ERROR",
                title: "Validation Error",
                detail: "templateId is required.",
                statusCode: 400);
        }

        var dataverseUrl = dataverseOptions.Value.EnvironmentUrl;
        if (string.IsNullOrWhiteSpace(dataverseUrl))
        {
            throw new SdapProblemException(
                code: "DATAVERSE_NOT_CONFIGURED",
                title: "Dataverse not configured",
                detail: "Dataverse:EnvironmentUrl is not configured on this server.",
                statusCode: 500);
        }

        // 1. Resolve merge variables from the regarding record (optional), READ AS THE CALLER.
        var variables = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var hasRegarding = !string.IsNullOrWhiteSpace(request.RegardingEntityType)
            && request.RegardingRecordId is { } regardingId
            && regardingId != Guid.Empty;

        if (hasRegarding)
        {
            variables = await FetchRegardingVariablesAsync(
                impersonatedQuery,
                callerResolver,
                context,
                request.RegardingEntityType!,
                request.RegardingRecordId!.Value,
                logger,
                ct);
        }

        // 2. Resolve the Dataverse access token (app-only, central TokenCredential — ADR-028) for the template fetch.
        var scope = $"{dataverseUrl.TrimEnd('/')}/.default";
        var accessToken = await credential.GetTokenAsync(new TokenRequestContext(new[] { scope }), ct);

        // 3. Delegate fetch + merge-field render to the existing service. The regarding type tells it which of the
        //    template's placeholders these variables may fill.
        var result = await emailTemplateService.FetchAndRenderAsync(
            request.TemplateId,
            variables,
            hasRegarding ? request.RegardingEntityType!.Trim().ToLowerInvariant() : null,
            dataverseUrl,
            accessToken.Token,
            ct);

        if (!result.Success)
        {
            var isNotFound = result.Error is not null
                && result.Error.Contains("not found", StringComparison.OrdinalIgnoreCase);

            // A missing template answers EXACTLY what the record filter answers for an unreadable one (unknown equals
            // denied, owner round 9): one body, built in one place.
            if (isNotFound)
            {
                return TemplateNotFound(request.TemplateId);
            }

            return Results.Problem(
                detail: result.Error,
                statusCode: StatusCodes.Status400BadRequest,
                title: "Template Render Failed");
        }

        return Results.Ok(new CommunicationTemplateRenderResponse
        {
            Subject = result.Subject,
            Body = result.Body,
            IsHtml = result.IsHtml,
        });
    }

    /// <summary>
    /// Reads the regarding record AS THE CALLER (one impersonated top-1 query, every column the caller may read) and
    /// projects its attributes into a merge-variable dictionary (Dataverse logical name → value) via
    /// <see cref="ToMergeVariables"/>. A row the caller cannot see yields an empty dictionary — the filter has already
    /// required Read, so that is a record that changed between the check and the read. A read FAULT is a 502, never an
    /// empty render: rendering with blank variables would hide the failure behind a plausible result.
    /// </summary>
    private static async Task<Dictionary<string, object?>> FetchRegardingVariablesAsync(
        IImpersonatedCommunicationQuery impersonatedQuery,
        ICallerSystemUserResolver callerResolver,
        HttpContext context,
        string entityType,
        Guid recordId,
        ILogger logger,
        CancellationToken ct)
    {
        var logicalName = entityType.Trim().ToLowerInvariant();
        var entitySet = RegardingNameFields.EntitySetName(logicalName);
        if (entitySet is null)
        {
            // Unreachable behind CommunicationRecordAuthorizationFilter (it 400s first); kept so the handler never
            // guesses a set name if it is ever mapped without the filter.
            throw new SdapProblemException(
                code: "VALIDATION_ERROR",
                title: "Validation Error",
                detail: $"'{entityType}' is not a supported regarding record type.",
                statusCode: 400);
        }

        var resolution = await callerResolver.ResolveAsync(context.User, ct);
        if (!resolution.IsResolved
            || !Guid.TryParse(resolution.SystemUserId, out var callerSystemUserId)
            || callerSystemUserId == Guid.Empty)
        {
            throw new SdapProblemException(
                code: "TEMPLATE_MERGE_FORBIDDEN",
                title: "Forbidden",
                detail: "The caller could not be resolved to a Dataverse user, so the regarding record cannot be read for the merge.",
                statusCode: 403);
        }

        IReadOnlyList<Dictionary<string, JsonElement>> rows;
        try
        {
            // Primary key = "{logicalName}id" for every type in RegardingNameFields (live-verified, task-161 note §2).
            rows = await impersonatedQuery.QueryAsync(
                entitySet, $"$filter={logicalName}id eq {recordId}&$top=1", callerSystemUserId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex,
                "Regarding record {EntityType}:{RecordId} could not be read as the caller for template merge; refusing the render",
                logicalName, recordId);
            throw new SdapProblemException(
                code: "TEMPLATE_MERGE_READ_FAILED",
                title: "Template merge read failed",
                detail: "The regarding record could not be read for the template merge.",
                statusCode: 502);
        }

        if (rows.Count == 0)
        {
            logger.LogInformation(
                "Regarding record {EntityType}:{RecordId} not visible to the caller; rendering template with empty variables",
                logicalName, recordId);
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        }

        return ToMergeVariables(rows[0]);
    }

    /// <summary>
    /// Maps one impersonated OData row to the merge variables the template render reads. The text a recipient sees is
    /// the text the CALLER sees: the impersonated read returns, beside each typed value, a
    /// <c>@OData.Community.Display.V1.FormattedValue</c> annotation already formatted in the caller's own language,
    /// number/currency format and time zone. So:
    /// <list type="bullet">
    ///   <item>every attribute that carries that annotation (option set label, money with its currency symbol, date or
    ///   date-time in the caller's zone, two-option label, lookup name) becomes that formatted string, verbatim;</item>
    ///   <item>a lookup <c>_x_value</c> becomes key <c>x</c>: the annotation (the related record's name), else its id
    ///   string;</item>
    ///   <item>only an attribute with NO annotation falls back to its raw JSON value (a string, an <see cref="int"/>,
    ///   <see cref="long"/> or <see cref="decimal"/>, a <see cref="bool"/>), which
    ///   <c>EmailTemplateService</c> then formats itself; annotations are not variables.</item>
    /// </list>
    /// The earlier "same value kinds as the pre-161 SDK read" mapping is gone on purpose: it existed so the
    /// <c>{{x}}</c> (Handlebars) render path produced the same text as before, and that path no longer renders a
    /// Dataverse template. Re-deriving an option set's integer, a money column's bare number or a UTC date here would
    /// show the recipient a value different from the one on the caller's own screen.
    /// </summary>
    internal static Dictionary<string, object?> ToMergeVariables(IReadOnlyDictionary<string, JsonElement> row)
    {
        var variables = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, value) in row)
        {
            if (key.Contains('@', StringComparison.Ordinal))
            {
                continue; // an annotation (FormattedValue, lookuplogicalname, @odata.etag) — not an attribute
            }

            row.TryGetValue(key + FormattedValueSuffix, out var formatted);
            var hasFormatted = formatted.ValueKind == JsonValueKind.String;

            if (key.StartsWith('_') && key.EndsWith("_value", StringComparison.Ordinal) && key.Length > "__value".Length)
            {
                var logicalName = key[1..^"_value".Length];
                variables[logicalName] = hasFormatted
                    ? formatted.GetString()
                    : value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                continue;
            }

            variables[key] = hasFormatted
                ? formatted.GetString()
                : value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.Number => ToNumber(value),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null,
                };
        }

        return variables;
    }

    private static object ToNumber(JsonElement value)
    {
        var raw = value.GetRawText();
        if (raw.IndexOfAny(new[] { '.', 'e', 'E' }) >= 0)
        {
            return decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                ? d
                : value.GetDouble();
        }

        if (value.TryGetInt32(out var i))
            return i;
        if (value.TryGetInt64(out var l))
            return l;
        return value.GetDecimal();
    }

    /// <summary>The most templates one list returns; more than that many rows sets <see cref="CommunicationTemplateListResponse.Truncated"/>.</summary>
    internal const int TemplateListLimit = 500;

    /// <summary>The name a template with a blank title is listed under.</summary>
    internal const string UntitledTemplateName = "(untitled)";

    /// <summary>
    /// <c>GET /api/communications/templates</c> (ontology task 189, issue #3806): the templates the CALLER can read, for a
    /// composer host that has no <c>Xrm.WebApi</c> (the Office add-ins). The list is ONE Dataverse query run AS the caller
    /// through <see cref="IImpersonatedCommunicationQuery"/>: the query is the gate, so Dataverse row security decides
    /// what is listed. There is no app-only read and no post-filter on this path. Takes no id.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    ///   <item>An unresolved caller (including a WorkforceHome home-directory principal, ADR-028 A9) is a 403
    ///   <c>CALLER_NOT_RESOLVED</c> and no query runs.</item>
    ///   <item>Dataverse refusing the read (<see cref="Spaarke.Dataverse.DataverseForbiddenException"/>, e.g. a guest without
    ///   Read on <c>template</c>) is a 403 <c>TEMPLATE_LIST_FORBIDDEN</c>.</item>
    ///   <item>Dataverse unavailable (no response, timeout, throttling, a 5xx) is a 503 <c>TEMPLATE_LIST_UNAVAILABLE</c>.
    ///   Neither problem body carries Dataverse's own error text (it can name the principal).</item>
    ///   <item>The response names no Dataverse column: <c>{ templates: [ { id, name } ], truncated }</c>, so the planned
    ///   <c>sprk_template</c> source can replace <c>template</c> without a contract change.</item>
    /// </list>
    /// </remarks>
    internal static async Task<IResult> ListTemplatesAsync(
        IImpersonatedCommunicationQuery impersonatedQuery,
        ICallerSystemUserResolver callerResolver,
        ILogger<CommunicationTemplateListResponse> logger,
        HttpContext context,
        CancellationToken ct)
    {
        CallerSystemUserResolution resolution;
        try
        {
            resolution = await callerResolver.ResolveAsync(context.User, ct);
        }
        catch (Exception ex) when (IsDataverseUnavailable(ex, ct))
        {
            // The resolver rethrows a cancellation: an HttpClient timeout the request did not ask for is an outage; a real
            // client abort (ct cancelled) is not matched here and propagates.
            throw TemplateListUnavailable(logger, ex);
        }

        if (!resolution.IsResolved
            && string.Equals(resolution.UnresolvedReason, CallerExternality.LookupFailedReason, StringComparison.Ordinal))
        {
            // The resolver swallowed a failure of the systemuser lookup itself (a Dataverse or cache fault). That is an
            // outage, not "this caller has no systemuser": the client must not show it as "no templates"
            // (SignalReadService treats it the same way).
            throw TemplateListUnavailable(logger, exception: null);
        }

        if (!resolution.IsResolved
            || !Guid.TryParse(resolution.SystemUserId, out var callerSystemUserId)
            || callerSystemUserId == Guid.Empty)
        {
            throw new SdapProblemException(
                code: "CALLER_NOT_RESOLVED",
                title: "Forbidden",
                detail: "The caller could not be resolved to a Dataverse user, so no templates can be listed.",
                statusCode: 403);
        }

        IReadOnlyList<Dictionary<string, JsonElement>> rows;
        try
        {
            // One row over the limit: more than TemplateListLimit rows is the only proof the list is truncated.
            rows = await impersonatedQuery.QueryAsync(
                CommunicationRecordAuthorizationFilter.TemplateEntitySet,
                $"$select=templateid,title&$orderby=title asc&$top={TemplateListLimit + 1}",
                callerSystemUserId,
                ct);
        }
        catch (Spaarke.Dataverse.DataverseForbiddenException ex)
        {
            // The error CODE only: Dataverse's message names the principal (DataverseForbiddenException.ErrorMessage).
            if (NamesImpersonationPrivilege(ex))
            {
                // The BFF application user, not this caller, lacks the right to impersonate, so every caller gets this
                // answer. The response stays a 403 (the client lists nothing); the log is where an operator sees the fault.
                logger.LogWarning(
                    "Template list refused by Dataverse because the BFF application user lacks the impersonation privilege (ErrorCode={ErrorCode}); every caller is affected",
                    ex.ErrorCode);
            }
            else
            {
                logger.LogInformation(
                    "Template list refused by Dataverse for the caller (ErrorCode={ErrorCode})", ex.ErrorCode);
            }

            throw new SdapProblemException(
                code: "TEMPLATE_LIST_FORBIDDEN",
                title: "Forbidden",
                detail: "You do not have access to email templates.",
                statusCode: 403);
        }
        catch (Exception ex) when (IsDataverseUnavailable(ex, ct))
        {
            throw TemplateListUnavailable(logger, ex);
        }

        return Results.Ok(ToTemplateList(rows));
    }

    private static SdapProblemException TemplateListUnavailable(ILogger logger, Exception? exception)
    {
        if (exception is null)
        {
            logger.LogWarning(
                "Template list unavailable: the caller's systemuser lookup failed ({Reason})",
                CallerExternality.LookupFailedReason);
        }
        else
        {
            logger.LogWarning(exception, "Template list could not be read from Dataverse ({ExceptionType})", exception.GetType().Name);
        }

        return new SdapProblemException(
            code: "TEMPLATE_LIST_UNAVAILABLE",
            title: "Service Unavailable",
            detail: "Email templates could not be loaded right now. Try again shortly.",
            statusCode: 503);
    }

    /// <summary>The error catalog's <c>CannotActOnBehalfOfAnotherUser</c> code (not yet observed live; see <c>DataverseWebApiService.AccessCheckDeniedErrorCode</c>).</summary>
    private const string CannotActOnBehalfOfAnotherUserCode = "0x8004A110";

    /// <summary>
    /// Whether a Dataverse 403 names the application user's missing impersonation privilege (<c>prvActOnBehalfOfAnotherUser</c>,
    /// or the catalog's <c>CannotActOnBehalfOfAnotherUser</c> code): a fault of the BFF's own setup, not an answer about
    /// this caller.
    /// </summary>
    internal static bool NamesImpersonationPrivilege(Spaarke.Dataverse.DataverseForbiddenException ex) =>
        string.Equals(ex.ErrorCode, CannotActOnBehalfOfAnotherUserCode, StringComparison.OrdinalIgnoreCase)
        || (ex.ErrorMessage?.Contains(
                Spaarke.Dataverse.DataverseWebApiService.ImpersonationPrivilegeName, StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>
    /// Whether a failed template-list read means Dataverse could not be reached or could not answer: no response (an
    /// <see cref="HttpRequestException"/> without a status, an <see cref="IOException"/>), a timeout (a
    /// <see cref="TimeoutException"/>, or a cancellation the REQUEST did not ask for), throttling (429) or a 5xx. A 403 is
    /// not (it is the caller's answer), and neither is any other fault (a defect, left to the 500 handler).
    /// </summary>
    internal static bool IsDataverseUnavailable(Exception ex, CancellationToken requestAborted) => ex switch
    {
        Spaarke.Dataverse.DataverseForbiddenException => false,
        HttpRequestException http => http.StatusCode is null
            || http.StatusCode == System.Net.HttpStatusCode.TooManyRequests
            || (int)http.StatusCode >= 500,
        TimeoutException => true,
        IOException => true,
        // The Dataverse token could not be obtained (managed identity / credential chain): a service fault the caller cannot
        // fix. Without this the global handler answers a 500, and quotes nothing useful to the client.
        Azure.Identity.AuthenticationFailedException => true,
        OperationCanceledException => !requestAborted.IsCancellationRequested,
        _ => false,
    };

    /// <summary>
    /// Maps the impersonated <c>template</c> rows to the neutral list contract: <c>templateid</c> → <c>id</c>, a blank
    /// <c>title</c> → <see cref="UntitledTemplateName"/>, a row without a usable id dropped. <c>truncated</c> is true when
    /// the query returned MORE than <see cref="TemplateListLimit"/> rows (it asks for one extra), so the composer can say the list is not complete.
    /// </summary>
    internal static CommunicationTemplateListResponse ToTemplateList(IReadOnlyList<Dictionary<string, JsonElement>> rows)
    {
        var templates = new List<CommunicationTemplateListItem>(Math.Min(rows.Count, TemplateListLimit));
        foreach (var row in rows.Take(TemplateListLimit))
        {
            if (!row.TryGetValue("templateid", out var idValue)
                || idValue.ValueKind != JsonValueKind.String
                || !Guid.TryParse(idValue.GetString(), out var templateId)
                || templateId == Guid.Empty)
            {
                continue;
            }

            var title = row.TryGetValue("title", out var titleValue) && titleValue.ValueKind == JsonValueKind.String
                ? titleValue.GetString()
                : null;

            templates.Add(new CommunicationTemplateListItem
            {
                Id = templateId.ToString("D"),
                Name = string.IsNullOrWhiteSpace(title) ? UntitledTemplateName : title.Trim(),
            });
        }

        return new CommunicationTemplateListResponse
        {
            Templates = templates,
            Truncated = rows.Count > TemplateListLimit,
        };
    }
}

/// <summary>
/// Response of <c>GET /api/communications/templates</c>: the templates the caller can read, ordered by name. Neutral on
/// purpose: no Dataverse column names, so the template source can change without changing the contract.
/// </summary>
public sealed record CommunicationTemplateListResponse
{
    /// <summary>The templates, ordered by name.</summary>
    public IReadOnlyList<CommunicationTemplateListItem> Templates { get; init; } = Array.Empty<CommunicationTemplateListItem>();

    /// <summary>True when the list stopped at the server's limit (500) — more templates may exist.</summary>
    public bool Truncated { get; init; }
}

/// <summary>One listed template.</summary>
public sealed record CommunicationTemplateListItem
{
    /// <summary>The template's id (pass it to <c>POST /api/communications/template/render</c>).</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The template's display name; "(untitled)" when it has none.</summary>
    public string Name { get; init; } = string.Empty;
}

/// <summary>
/// Request body for <c>POST /api/communications/template/render</c>. Regarding is optional — omit it to
/// render a template that has no field codes.
/// </summary>
public sealed record CommunicationTemplateRenderRequest
{
    /// <summary>The Dataverse <c>template</c> record id to fetch and render.</summary>
    public Guid TemplateId { get; init; }

    /// <summary>Regarding record entity logical name (e.g. <c>sprk_matter</c>). Optional.</summary>
    public string? RegardingEntityType { get; init; }

    /// <summary>Regarding record id whose fields supply the merge variables. Optional.</summary>
    public Guid? RegardingRecordId { get; init; }
}

/// <summary>Rendered template result returned to the composer.</summary>
public sealed record CommunicationTemplateRenderResponse
{
    /// <summary>Rendered email subject.</summary>
    public string? Subject { get; init; }

    /// <summary>Rendered email body.</summary>
    public string? Body { get; init; }

    /// <summary>Whether the body is HTML.</summary>
    public bool IsHtml { get; init; }
}
