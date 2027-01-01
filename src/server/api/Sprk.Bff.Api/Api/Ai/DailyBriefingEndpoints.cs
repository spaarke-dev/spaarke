using Sprk.Bff.Api.Infrastructure.Authentication;
using System.Text;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Api.Ai;

/// <summary>
/// Daily briefing AI endpoints following ADR-001 (Minimal API) and ADR-008 (endpoint filters).
/// Provides AI-generated prioritized briefing summaries from structured notification data.
/// Extends BFF per ADR-013 — no separate AI microservice.
/// </summary>
public static class DailyBriefingEndpoints
{
    public static IEndpointRouteBuilder MapDailyBriefingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai/daily-briefing")
            .RequireAuthorization()
            .WithTags("AI Daily Briefing");

        // POST /api/ai/daily-briefing/summarize — Generate prioritized briefing from notification data
        group.MapPost("/summarize", Summarize)
            .RequireRateLimiting("ai-batch")
            .WithName("SummarizeDailyBriefing")
            .WithSummary("Generate AI-powered daily briefing summary")
            .WithDescription(
                "Accepts structured notification data (counts per category, top priority items) " +
                "and returns a 3-4 sentence prioritized briefing via Azure OpenAI.")
            .Produces<DailyBriefingSummaryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(429)
            .ProducesProblem(503);

        // POST /api/ai/daily-briefing/narrate — Generate narrative briefing with per-channel bullets
        group.MapPost("/narrate", HandleNarrate)
            .RequireRateLimiting("ai-batch")
            .WithName("NarrateDailyBriefing")
            .WithSummary("Generate AI-powered narrative briefing with per-channel detail")
            .WithDescription(
                "Accepts structured notification data plus per-channel items, " +
                "and returns a TL;DR briefing with narrative bullets per channel via Azure OpenAI.")
            .Produces<DailyBriefingNarrateResponse>(StatusCodes.Status200OK)
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(429)
            .ProducesProblem(503);

        // POST /api/ai/daily-briefing/render — Single-call live briefing render.
        // FR-P3-04 (spaarke-ai-architecture-redesign-r1 task 043): dispatches as the FIRST
        // full `coded` composite Action — DailyBriefingCompositeService resolves the Binding
        // (daily-briefing-narrate/default), executes the Binding's coded workflow via the
        // ICodedWorkflow registry, writes the session-ledger entries BEFORE rendering
        // (ADR-040), then returns the renderable response. No request body — discovers the
        // user from the OBO token and resolves their systemuserid to drive collector queries.
        group.MapPost("/render", HandleRender)
            .RequireRateLimiting("ai-batch")
            .WithName("RenderDailyBriefing")
            .WithSummary("Render full Daily Briefing via the coded composite Action (live Dataverse queries)")
            .WithDescription(
                "Runs live FetchXML queries against Dataverse for the calling user's events, " +
                "then executes the catalog-resolved coded briefing workflow (Binding decides — ADR-039). " +
                "Returns the same DailyBriefingNarrateResponse shape as /narrate.")
            .Produces<DailyBriefingNarrateResponse>(StatusCodes.Status200OK)
            .ProducesProblem(401)
            .ProducesProblem(429)
            .ProducesProblem(500)
            .ProducesProblem(503);

        // POST /api/ai/daily-briefing/email — Email delivery leg (FR-P3-04 / UC-D-1).
        // Executes the SAME coded composite via the `email` Binding (consumerCode=email,
        // disposition=email): collect → narrate → ledger write → Communication-service
        // delivery. The scheduled trigger is declared on the Binding row's
        // sprk_oneventbindings (briefing_scheduled); the scheduler invokes THIS route per
        // user at the per-user time with NO body → recipient defaults to the calling user.
        //
        // r5 email-share (2026-07-09): the body is OPTIONAL. When a caller supplies
        // { "recipientEmail": "colleague@…" }, the caller's OWN briefing is rendered and
        // delivered to that colleague ("share my briefing"). systemuserid stays the caller —
        // only the delivery address changes. Empty/absent body preserves the scheduled
        // behavior (deliver to self). Nullable body param ⇒ empty body allowed (.NET 7+).
        group.MapPost("/email", HandleEmail)
            .RequireRateLimiting("ai-batch")
            .WithName("EmailDailyBriefing")
            .WithSummary("Render and email the Daily Briefing (to the caller, or to an optional colleague recipient) via the coded composite Action")
            .Produces<DailyBriefingNarrateResponse>(StatusCodes.Status200OK)
            .ProducesProblem(401)
            .ProducesProblem(429)
            .ProducesProblem(500)
            .ProducesProblem(503);

        return app;
    }

    /// <summary>
    /// FR-P3-04 (task 043): live-query render path via the coded composite. Resolves the
    /// caller's systemuserid from the OBO token's AAD oid claim, then delegates to
    /// <see cref="Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCompositeService.RenderAsync"/>
    /// (Binding-resolved coded workflow; ledger write-before-render per ADR-040).
    /// No body required — the briefing is self-contained.
    /// </summary>
    private static async Task<IResult> HandleRender(
        RenderDailyBriefingRequest? request,
        ILoggerFactory loggerFactory,
        Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCompositeService composite,
        Spaarke.Dataverse.IGenericEntityService entityService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // The route's rules live in RenderCoreAsync, shared with the MCP tool spaarke_get_briefing (RenderForCallerAsync). This handler
        // only maps the answer: the 200 body, or the exact failure result the route has always returned.
        // No preference reader: the Console sends the user's saved windows itself and drops the disabled channels itself, so the route's
        // request and response bytes are exactly what the caller asked for.
        var result = await RenderCoreAsync(request, loggerFactory, composite, entityService, httpContext, preferences: null, cancellationToken)
            .ConfigureAwait(false);
        return result.Briefing is not null ? TypedResults.Ok(result.Briefing) : result.Failure!;
    }

    /// <summary>
    /// The rendered briefing of <c>POST /api/ai/daily-briefing/render</c> for a host that is not the route: the MCP tool
    /// <c>spaarke_get_briefing</c> (spaarkeai-mcp-bff-api-r2 task 034, spec FR-09). It runs THE route's rules
    /// (<see cref="RenderCoreAsync"/>: the caller's systemuserid from the token's oid, the same windows clamp, the same composite, so the
    /// briefing is the one the Console shows the same user) and reads the services the route's handler is given from
    /// <paramref name="httpContext"/>'s request services, so a caller outside <c>Services/Ai</c> names none of them (ADR-013).
    /// <list type="bullet">
    /// <item><b>No caller.</b> A null context, a principal with no authenticated identity, or no request services is
    /// <see cref="DailyBriefingRenderOutcome.UserContextRequired"/> (401) before anything is read. Nothing falls back to app-only.</item>
    /// <item><b>Any other failure</b> carries the outcome and the HTTP status the route answers for it; the exception text is never part
    /// of the result (the route's own 503 detail for an unconfigured Binding is the route's, not this method's).</item>
    /// <item>Only a cancellation of <paramref name="cancellationToken"/> propagates.</item>
    /// </list>
    /// <para><b>Saved preferences (issue #3232).</b> Unlike the route, this method applies the caller's saved Daily Digest preferences the way the
    /// Console does, because a tool's caller has no Console to do it: a window <paramref name="request"/> leaves null is the saved window (the
    /// Console's default when none is saved), a window it gives wins, and the channels the user disabled are dropped from
    /// <c>channelNarratives</c>. The route (<see cref="HandleRender"/>) never does this.</para>
    /// Pass the request's own context (<c>IHttpContextAccessor.HttpContext</c>) only: the principal and the services must come from the
    /// same validated request.
    /// </summary>
    public static async Task<DailyBriefingRenderResult> RenderForCallerAsync(
        HttpContext? httpContext,
        RenderDailyBriefingRequest? request,
        CancellationToken cancellationToken = default)
    {
        if (httpContext?.User is not { } user
            || !user.Identities.Any(i => i.IsAuthenticated)
            || httpContext.RequestServices is not { } services)
        {
            return DailyBriefingRenderResult.UserContextRequired;
        }

        return await RenderCoreAsync(
            request,
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCompositeService>(),
            services.GetRequiredService<Spaarke.Dataverse.IGenericEntityService>(),
            httpContext,
            services.GetRequiredService<Sprk.Bff.Api.Services.Ai.Narrators.DailyDigestPreferenceReader>(),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// THE rules of <c>POST /api/ai/daily-briefing/render</c> (the route and <see cref="RenderForCallerAsync"/> both run them): resolve the
    /// caller's systemuserid, clamp the windows, render through the composite, and classify a failure. <see cref="DailyBriefingRenderResult.Failure"/>
    /// is the exact result the route returns for it (status, title and detail unchanged). <paramref name="preferences"/> is null for the route
    /// (nothing changes) and the reader for <see cref="RenderForCallerAsync"/> (saved windows and disabled channels apply, see there).
    /// </summary>
    private static async Task<DailyBriefingRenderResult> RenderCoreAsync(
        RenderDailyBriefingRequest? request,
        ILoggerFactory loggerFactory,
        Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCompositeService composite,
        Spaarke.Dataverse.IGenericEntityService entityService,
        HttpContext httpContext,
        Sprk.Bff.Api.Services.Ai.Narrators.DailyDigestPreferenceReader? preferences,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("DailyBriefingEndpoints");

        var identity = await ResolveSystemUserIdAsync(entityService, httpContext, logger, "render", cancellationToken)
            .ConfigureAwait(false);
        if (identity.Failure is not null)
        {
            var identityOutcome = (identity.Failure as IStatusCodeHttpResult)?.StatusCode switch
            {
                StatusCodes.Status401Unauthorized => DailyBriefingRenderOutcome.UserContextRequired,
                StatusCodes.Status403Forbidden => DailyBriefingRenderOutcome.NotADataverseUser,
                _ => DailyBriefingRenderOutcome.IdentityLookupFailed,
            };
            return DailyBriefingRenderResult.Failed(
                identityOutcome, (identity.Failure as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status500InternalServerError, identity.Failure);
        }

        // r5 settings-wiring (2026-07-09): the client passes the user's Display Parameters
        // (Due-soon window in days, Recency window in hours) so the collector's per-channel
        // windows reflect the user's saved preferences. Clamp to sane bounds; an absent body
        // (scheduled callers / older clients) falls back to the fixed defaults.
        // A caller with no Console (the MCP tool) gets its saved Display Parameters here: read as the caller, never failing the briefing.
        var saved = preferences is null
            ? null
            : await preferences.ReadAsync(identity.SystemUserId, cancellationToken).ConfigureAwait(false);
        if (saved is not null)
        {
            request = new RenderDailyBriefingRequest
            {
                DueWithinDays = request?.DueWithinDays ?? saved.DueWithinDays,
                RecencyHours = request?.RecencyHours ?? saved.RecencyHours,
            };
        }

        var windows = BuildWindowOptions(request);

        try
        {
            var response = await composite.RenderAsync(
                identity.SystemUserId, GetTenantId(httpContext), windows, cancellationToken).ConfigureAwait(false);
            return DailyBriefingRenderResult.Rendered(saved is null ? response : WithoutDisabledChannels(response, saved));
        }
        catch (FeatureDisabledException ex)
        {
            logger.LogDebug(
                "Daily briefing render called while AI feature disabled. ErrorCode={ErrorCode}", ex.ErrorCode);
            return DailyBriefingRenderResult.Failed(
                DailyBriefingRenderOutcome.Unavailable, StatusCodes.Status503ServiceUnavailable, ex.AsFeatureDisabled503());
        }
        catch (Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingDispatchUnconfiguredException ex)
        {
            logger.LogWarning(ex, "Daily briefing render dispatch unconfigured.");
            return DailyBriefingRenderResult.Failed(
                DailyBriefingRenderOutcome.Unavailable,
                StatusCodes.Status503ServiceUnavailable,
                Results.Problem(statusCode: 503, title: "Service Unavailable", detail: ex.Message));
        }
        catch (OpenAiCircuitBrokenException ex)
        {
            logger.LogWarning(
                "OpenAI circuit breaker open for daily briefing render. RetryAfter={RetryAfter}s",
                ex.RetryAfter.TotalSeconds);
            return DailyBriefingRenderResult.Failed(
                DailyBriefingRenderOutcome.Unavailable,
                StatusCodes.Status503ServiceUnavailable,
                ProblemDetailsHelper.AiUnavailable("AI briefing service is temporarily unavailable.", httpContext.TraceIdentifier));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Daily briefing render failed for systemuserid {SystemUserId}", identity.SystemUserId);
            return DailyBriefingRenderResult.Failed(
                DailyBriefingRenderOutcome.Failed,
                StatusCodes.Status500InternalServerError,
                Results.Problem(
                    statusCode: 500,
                    title: "Internal Server Error",
                    detail: "Failed to render daily briefing."));
        }
    }

    /// <summary>
    /// FR-P3-04 (task 043) email leg: executes the coded composite via the <c>email</c>
    /// Binding and delivers the briefing through the Communication (Email) service
    /// (OutputRouter email disposition — store precedes send, ADR-040).
    /// </summary>
    /// <remarks>
    /// r5 email-share (2026-07-09): the optional request body may carry a
    /// <see cref="EmailDailyBriefingRequest.RecipientEmail"/>. When supplied, the caller's
    /// OWN briefing (systemuserid from the token, unchanged) is delivered to that colleague
    /// address instead of back to the caller — the "share this with a colleague" affordance.
    /// When the body is absent/empty (the scheduled trigger), the recipient defaults to the
    /// caller's own address via the claim cascade. The body param is nullable so an empty
    /// POST binds to <c>null</c> rather than 415/400.
    /// </remarks>
    private static async Task<IResult> HandleEmail(
        EmailDailyBriefingRequest? request,
        ILoggerFactory loggerFactory,
        Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCompositeService composite,
        Spaarke.Dataverse.IGenericEntityService entityService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("DailyBriefingEndpoints");

        var identity = await ResolveSystemUserIdAsync(entityService, httpContext, logger, "email", cancellationToken)
            .ConfigureAwait(false);
        if (identity.Failure is not null)
        {
            return identity.Failure;
        }

        string recipientEmail;
        var requestedRecipient = request?.RecipientEmail;
        if (!string.IsNullOrWhiteSpace(requestedRecipient))
        {
            // Colleague-share path: deliver the caller's own briefing to an explicit address.
            // The systemuserid (whose briefing) stays token-derived — never body-supplied — so
            // there is no sender/identity spoofing surface; only the delivery ADDRESS is client-
            // supplied. Two guards on that address:
            //  (1) format validation — the value flows into the Communication recipient list;
            //  (2) INTERNAL-ONLY egress guard — the briefing may carry client-confidential matter
            //      data, so the address MUST resolve to an active systemuser. This is server-side
            //      defense-in-depth mirroring the UI's systemuser-search picker, and it preserves
            //      the prior claims-only "no arbitrary recipient" posture (an authenticated caller
            //      cannot egress their briefing to an external/unknown address).
            var trimmedRecipient = requestedRecipient.Trim();
            if (!IsValidEmailAddress(trimmedRecipient))
            {
                return Results.Problem(
                    statusCode: 400,
                    title: "Bad Request",
                    detail: "recipientEmail is not a valid email address.");
            }
            if (!await IsActiveInternalUserAsync(entityService, trimmedRecipient, cancellationToken).ConfigureAwait(false))
            {
                logger.LogWarning(
                    "Daily briefing email: colleague-share by systemuserid={SystemUserId} rejected — recipient is not an active internal user",
                    identity.SystemUserId);
                return Results.Problem(
                    statusCode: 400,
                    title: "Bad Request",
                    detail: "recipientEmail must be an active internal user in this environment.");
            }
            recipientEmail = trimmedRecipient;
            logger.LogInformation(
                "Daily briefing email: colleague-share requested by systemuserid={SystemUserId}", identity.SystemUserId);
        }
        else
        {
            // Default (scheduled / self-send): recipient = the acting user (same claim cascade
            // the Communication service uses for its SendMode.User sender resolution).
            var callerEmail = httpContext.User?.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value
                ?? httpContext.User?.FindFirst("preferred_username")?.Value
                ?? httpContext.User?.FindFirst("email")?.Value
                ?? httpContext.User?.FindFirst("upn")?.Value
                ?? httpContext.User?.FindFirst(System.Security.Claims.ClaimTypes.Upn)?.Value
                ?? httpContext.User?.FindFirst("unique_name")?.Value;
            if (string.IsNullOrWhiteSpace(callerEmail))
            {
                return Results.Problem(
                    statusCode: 400,
                    title: "Bad Request",
                    detail: "Could not resolve the caller's email address from authentication claims.");
            }
            recipientEmail = callerEmail;
        }

        try
        {
            var response = await composite.EmailAsync(
                identity.SystemUserId, GetTenantId(httpContext), recipientEmail, cancellationToken).ConfigureAwait(false);
            return TypedResults.Ok(response);
        }
        catch (FeatureDisabledException ex)
        {
            logger.LogDebug(
                "Daily briefing email called while AI feature disabled. ErrorCode={ErrorCode}", ex.ErrorCode);
            return ex.AsFeatureDisabled503();
        }
        catch (Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingDispatchUnconfiguredException ex)
        {
            logger.LogWarning(ex, "Daily briefing email dispatch unconfigured.");
            return Results.Problem(statusCode: 503, title: "Service Unavailable", detail: ex.Message);
        }
        catch (OpenAiCircuitBrokenException ex)
        {
            logger.LogWarning(
                "OpenAI circuit breaker open for daily briefing email. RetryAfter={RetryAfter}s",
                ex.RetryAfter.TotalSeconds);
            return ProblemDetailsHelper.AiUnavailable(
                "AI briefing service is temporarily unavailable.", httpContext.TraceIdentifier);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Daily briefing email failed for systemuserid {SystemUserId}", identity.SystemUserId);
            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to email daily briefing.");
        }
    }

    /// <summary>
    /// Shared caller-identity resolution for the /render and /email legs: AAD oid claim →
    /// Dataverse <c>systemuser.azureactivedirectoryobjectid</c> lookup. Returns either the
    /// resolved systemuserid or a ready-to-return ProblemDetails failure.
    /// </summary>
    private static async Task<(Guid SystemUserId, IResult? Failure)> ResolveSystemUserIdAsync(
        Spaarke.Dataverse.IGenericEntityService entityService,
        HttpContext httpContext,
        ILogger logger,
        string leg,
        CancellationToken cancellationToken)
    {
        var aadOidRaw = CallerResolution.ResolveObjectId(httpContext.User);
        // Defense-in-depth (task-043 review): the oid claim is interpolated into FetchXML —
        // require a well-formed GUID even though AAD token validation guarantees it in practice.
        if (string.IsNullOrEmpty(aadOidRaw) || !Guid.TryParse(aadOidRaw, out var aadOidGuid))
        {
            logger.LogWarning("Daily briefing {Leg}: token has no valid AAD oid claim; cannot resolve systemuserid", leg);
            return (Guid.Empty, Results.Problem(
                statusCode: 401,
                title: "Unauthorized",
                detail: "Caller AAD object id (oid claim) is required."));
        }
        var aadOid = aadOidGuid.ToString("D");

        try
        {
            var lookupFxml = $@"
                <fetch top=""1"">
                  <entity name=""systemuser"">
                    <attribute name=""systemuserid""/>
                    <attribute name=""fullname""/>
                    <filter>
                      <condition attribute=""azureactivedirectoryobjectid"" operator=""eq"" value=""{aadOid}""/>
                      <condition attribute=""isdisabled"" operator=""eq"" value=""0""/>
                    </filter>
                  </entity>
                </fetch>";
            var lookup = await entityService.RetrieveMultipleAsync(
                new Microsoft.Xrm.Sdk.Query.FetchExpression(lookupFxml), cancellationToken).ConfigureAwait(false);
            if (lookup.Entities.Count == 0)
            {
                logger.LogWarning("Daily briefing {Leg}: no systemuser found for AAD oid {AadOid}", leg, aadOid);
                return (Guid.Empty, Results.Problem(
                    statusCode: 403,
                    title: "Forbidden",
                    detail: "Caller is not a Dataverse user in this environment."));
            }
            return (lookup.Entities[0].GetAttributeValue<Guid>("systemuserid"), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // An aborted request or an exhausted tool budget is not a lookup failure: let the caller see the cancellation instead of
            // logging an error and answering 500. (Every non-cancelled outcome below is unchanged.)
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Daily briefing {Leg}: systemuser lookup failed for AAD oid {AadOid}", leg, aadOid);
            return (Guid.Empty, Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to resolve caller identity."));
        }
    }

    /// <summary>
    /// Egress guard for the r5 colleague-share recipient: returns true only when
    /// <paramref name="email"/> matches an ACTIVE (not disabled) systemuser's
    /// <c>internalemailaddress</c> in this environment. The briefing may contain
    /// client-confidential matter data, so a caller may only forward it to an internal
    /// colleague — never an arbitrary/external address. The email is XML-escaped before
    /// interpolation into FetchXML (same defense as the oid guard in
    /// <see cref="ResolveSystemUserIdAsync"/>).
    /// </summary>
    private static async Task<bool> IsActiveInternalUserAsync(
        Spaarke.Dataverse.IGenericEntityService entityService,
        string email,
        CancellationToken cancellationToken)
    {
        var escaped = System.Security.SecurityElement.Escape(email) ?? email;
        var fxml = $@"
            <fetch top=""1"">
              <entity name=""systemuser"">
                <attribute name=""systemuserid""/>
                <filter>
                  <condition attribute=""internalemailaddress"" operator=""eq"" value=""{escaped}""/>
                  <condition attribute=""isdisabled"" operator=""eq"" value=""0""/>
                </filter>
              </entity>
            </fetch>";
        var lookup = await entityService.RetrieveMultipleAsync(
            new Microsoft.Xrm.Sdk.Query.FetchExpression(fxml), cancellationToken).ConfigureAwait(false);
        return lookup.Entities.Count > 0;
    }

    /// <summary>
    /// Defensive email-format validation for the r5 colleague-share recipient. Uses
    /// <see cref="System.Net.Mail.MailAddress.TryCreate(string, out System.Net.Mail.MailAddress)"/>
    /// and requires the parse to round-trip to the same address (rejects display-name forms
    /// like "Name &lt;a@b.com&gt;" — we want a bare address for the Communication recipient list).
    /// </summary>
    private static bool IsValidEmailAddress(string value) =>
        System.Net.Mail.MailAddress.TryCreate(value, out var parsed)
        && string.Equals(parsed.Address, value, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Translate the optional render request's Display Parameters into a clamped
    /// <see cref="Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCollector.BriefingWindowOptions"/>.
    /// Null/absent body OR out-of-range values fall back to the fixed 5-day defaults, so the
    /// scheduled leg and older clients are unaffected. Bounds: due 1–31 days, recency 1–744 h (31 d).
    /// </summary>
    private static Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCollector.BriefingWindowOptions BuildWindowOptions(
        RenderDailyBriefingRequest? request)
    {
        var def = Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCollector.BriefingWindowOptions.Default;
        if (request is null)
        {
            return def;
        }
        var dueWithinDays = ClampOrDefault(request.DueWithinDays, 1, 31, def.DueWithinDays);
        var recencyHours = ClampOrDefault(request.RecencyHours, 1, 744, def.RecencyHours);
        return new Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCollector.BriefingWindowOptions(
            dueWithinDays, recencyHours);
    }

    /// <summary>
    /// The briefing without the channels the user disabled, the Console's rule (<c>DailyBriefingApp</c>: a channel narrative whose category is in
    /// <c>disabledChannels</c> is not shown). Only <c>channelNarratives</c> is filtered, as there; the summary and the failed-channel list are not.
    /// </summary>
    private static DailyBriefingNarrateResponse WithoutDisabledChannels(
        DailyBriefingNarrateResponse response, Sprk.Bff.Api.Services.Ai.Narrators.DailyDigestPreferences saved)
    {
        if (saved.DisabledChannels.Count == 0)
        {
            return response;
        }

        var disabled = new HashSet<string>(saved.DisabledChannels, StringComparer.Ordinal);
        return response with { ChannelNarratives = [.. response.ChannelNarratives.Where(c => !disabled.Contains(c.Category))] };
    }

    /// <summary>Clamp a nullable/optional value into [min,max]; null or ≤0 → <paramref name="fallback"/>.</summary>
    private static int ClampOrDefault(int? value, int min, int max, int fallback)
    {
        if (value is null || value.Value <= 0)
        {
            return fallback;
        }
        return Math.Clamp(value.Value, min, max);
    }

    /// <summary>Tenant id from the caller's token (empty when absent — dev tolerance).</summary>
    private static string GetTenantId(HttpContext httpContext) =>
        httpContext.User?.FindFirst("tid")?.Value
        ?? httpContext.User?.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value
        ?? string.Empty;

    /// <summary>
    /// Generate a prioritized briefing summary from structured notification data.
    /// Uses non-streaming OpenAI completion (briefing is short, no need for SSE).
    /// </summary>
    private static async Task<IResult> Summarize(
        DailyBriefingSummaryRequest request,
        ILoggerFactory loggerFactory,
        HttpContext httpContext,
        CancellationToken cancellationToken,
        IBriefingAi? briefingAi = null)
    {
        var logger = loggerFactory.CreateLogger("DailyBriefingEndpoints");

        // Fail fast when AI is disabled — daily briefing has no non-AI fallback.
        if (briefingAi is null)
        {
            return Results.Problem(
                statusCode: 503,
                title: "Service Unavailable",
                detail: "Daily briefing requires AI features. Set 'Analysis:Enabled=true' AND 'DocumentIntelligence:Enabled=true' to enable.");
        }

        // Validate request has at least some data to summarize
        if (request.Categories.Length == 0 && request.PriorityItems.Length == 0)
        {
            return Results.Problem(
                statusCode: 400,
                title: "Bad Request",
                detail: "Request must include at least one category or priority item.");
        }

        logger.LogInformation(
            "Generating daily briefing summary: Categories={CategoryCount}, PriorityItems={PriorityCount}",
            request.Categories.Length, request.PriorityItems.Length);

        try
        {
            var prompt = BuildBriefingPrompt(request);

            var briefingText = await briefingAi.GenerateNarrativeAsync(
                prompt,
                maxOutputTokens: 300,
                cancellationToken: cancellationToken);

            logger.LogDebug(
                "Daily briefing generated: ResponseLength={Length}",
                briefingText.Length);

            return TypedResults.Ok(new DailyBriefingSummaryResponse
            {
                Briefing = briefingText.Trim(),
                GeneratedAtUtc = DateTimeOffset.UtcNow,
                CategoryCount = request.Categories.Length,
                PriorityItemCount = request.PriorityItems.Length
            });
        }
        catch (FeatureDisabledException ex)
        {
            // Task 011 Phase 1b Tier 2 (D-09 §2 L1): NullBriefingAi surfaced.
            logger.LogDebug(
                "Daily briefing summarize called while AI feature disabled. ErrorCode={ErrorCode}",
                ex.ErrorCode);
            return ex.AsFeatureDisabled503();
        }
        catch (OpenAiCircuitBrokenException ex)
        {
            logger.LogWarning(
                "OpenAI circuit breaker open for daily briefing. RetryAfter={RetryAfter}s",
                ex.RetryAfter.TotalSeconds);

            return ProblemDetailsHelper.AiUnavailable(
                "AI briefing service is temporarily unavailable.",
                httpContext.TraceIdentifier);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to generate daily briefing summary");

            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to generate daily briefing summary.");
        }
    }

    /// <summary>
    /// Build a structured prompt for the briefing summarizer.
    /// Instructs the model to produce a concise 3-4 sentence prioritized narrative.
    /// </summary>
    internal static string BuildBriefingPrompt(DailyBriefingSummaryRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are a concise executive assistant. Summarize the user's daily notifications into a prioritized briefing of 3-4 sentences.");
        sb.AppendLine("Focus on what requires immediate attention first, then provide context on volume and trends.");
        sb.AppendLine("Do NOT use bullet points. Write in natural prose. Be specific about counts and categories.");
        sb.AppendLine();
        sb.AppendLine("=== Notification Summary ===");

        if (request.Categories.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Categories:");
            foreach (var cat in request.Categories)
            {
                sb.AppendLine($"- {cat.Name}: {cat.Count} notification(s){(cat.UnreadCount > 0 ? $" ({cat.UnreadCount} unread)" : "")}");
            }
        }

        if (request.PriorityItems.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Top Priority Items:");
            foreach (var item in request.PriorityItems)
            {
                sb.AppendLine($"- [{item.Category}] {ModelFileName.IfNamed(item.Title)}{(item.DueDate.HasValue ? $" (due {item.DueDate.Value:yyyy-MM-dd})" : "")}");
            }
        }

        if (request.TotalNotificationCount > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Total notifications: {request.TotalNotificationCount}");
        }

        sb.AppendLine();
        sb.AppendLine("Write a 3-4 sentence briefing:");

        return sb.ToString();
    }

    /// <summary>
    /// Generate a narrative briefing with TL;DR and per-channel narrative bullets.
    /// FR-P3-04 (spaarke-ai-architecture-redesign-r1 task 043) HARD CUTOVER: the R4
    /// playbook-engine dispatch AND the R7 narrator parallel-run feature flag are
    /// DELETED (NFR-08). Dispatch is decided by the Binding table
    /// only (ADR-039): <see cref="Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCompositeService"/>
    /// resolves <c>daily-briefing-narrate/default</c> and executes its coded workflow,
    /// writing the ledger entries before this endpoint renders (ADR-040). All prompt
    /// content stays hot-editable in the BRIEF-NARRATE-* Action rows.
    /// </summary>
    /// <remarks>
    /// Response shape (<see cref="DailyBriefingNarrateResponse"/>) is preserved for
    /// backward compatibility — the widget parser at <c>useBriefingNarration.ts</c>
    /// consumes the exact same JSON shape (R3 contract; AC-12b binding).
    /// </remarks>
    private static async Task<IResult> HandleNarrate(
        DailyBriefingNarrateRequest request,
        ILoggerFactory loggerFactory,
        Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCompositeService composite,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("DailyBriefingEndpoints");

        // Empty-payload tolerance: the frontend `useDailyBriefing` hook may send a request
        // with all collections empty when the user has no notifications, no priority items,
        // and no channel content to narrate (e.g., fresh inbox, no overdue work).
        // Treat this as a normal "nothing to narrate" condition and return 200 with an empty
        // bullets/channels response — the client renders an empty state (per FR-16 /
        // task 035 graceful-empty UX). Returning 400 here would force the hook into its
        // 400-special-case branch and surface as a misleading "Bad Request" in App Insights.
        // This branch MUST short-circuit BEFORE playbook dispatch so we never burn an LLM
        // call when there is nothing to narrate.
        if (request.Categories.Length == 0 && request.PriorityItems.Length == 0 && request.Channels.Length == 0)
        {
            logger.LogInformation(
                "Empty narrate request — returning empty bullets (no notifications to narrate).");

            return TypedResults.Ok(new DailyBriefingNarrateResponse
            {
                Tldr = new TldrResult
                {
                    Summary = string.Empty,
                    KeyTakeaways = [],
                    CategoryCount = 0,
                    PriorityItemCount = 0
                },
                ChannelNarratives = [],
                GeneratedAtUtc = DateTimeOffset.UtcNow
            });
        }

        try
        {
            // FR-P3-04 HARD CUTOVER (NFR-08): the Binding decides — coded composite only.
            // The R4 playbook-engine dispatch (the since-deleted generic facade + result projection) and
            // the R7 narrator feature flag were DELETED by task 043; there is no fallback.
            logger.LogInformation(
                "Dispatching daily briefing narration via coded composite: Categories={CategoryCount}, PriorityItems={PriorityCount}, Channels={ChannelCount}",
                request.Categories.Length, request.PriorityItems.Length, request.Channels.Length);

            var response = await composite.NarrateAsync(
                request, GetTenantId(httpContext), cancellationToken).ConfigureAwait(false);

            return TypedResults.Ok(response);
        }
        catch (FeatureDisabledException ex)
        {
            // P3 Fail-Fast (ADR-032 Null-Object peers): AI kill-switch is OFF.
            logger.LogDebug(
                "Daily briefing narrate called while AI feature disabled. ErrorCode={ErrorCode}",
                ex.ErrorCode);
            return ex.AsFeatureDisabled503();
        }
        catch (Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingDispatchUnconfiguredException ex)
        {
            // Service-availability fail-fast: no Binding row → dispatch unconfigured.
            logger.LogWarning(
                "No sprk_playbookconsumer row matched for {ConsumerType} — daily briefing dispatch unconfigured.",
                ConsumerTypes.DailyBriefingNarrate);
            return Results.Problem(
                statusCode: 503,
                title: "Service Unavailable",
                detail: ex.Message);
        }
        catch (OpenAiCircuitBrokenException ex)
        {
            logger.LogWarning(
                "OpenAI circuit breaker open for daily briefing narration. RetryAfter={RetryAfter}s",
                ex.RetryAfter.TotalSeconds);

            return ProblemDetailsHelper.AiUnavailable(
                "AI briefing service is temporarily unavailable.",
                httpContext.TraceIdentifier);
        }
        catch (OperationCanceledException)
        {
            // Caller cancellation — propagate cleanly without logging as error.
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to dispatch daily briefing narration");

            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to generate daily briefing narration.");
        }
    }

    // ────────────────────────────────────────────────────────────────
    // FR-P3-04 (task 043): playbook-engine dispatch REMOVED.
    //
    // Prior implementations of the `/narrate` engine-default path
    // (the playbook-result → response projection helper, its serializer options, the
    // generic-facade invocation + parameter serialization) and the R7
    // R7 narrator feature-flag branch previously lived here.
    // Dispatch is now decided by the Binding table only (ADR-039); execution runs
    // through DailyBriefingCompositeService → ICodedWorkflow (task-007 convention)
    // → IOutputRouter (ledger write-before-render, ADR-040). Prompt content stays
    // hot-editable in the BRIEF-NARRATE-* Action rows read by DailyBriefingNarrator.
    // ────────────────────────────────────────────────────────────────
}

// ────────────────────────────────────────────────────────────────
// Request / Response DTOs
// ────────────────────────────────────────────────────────────────

/// <summary>
/// Optional request body for <c>POST /api/ai/daily-briefing/render</c> (r5 settings-wiring,
/// 2026-07-09). Carries the caller's briefing Display Parameters so the collector's per-channel
/// date windows reflect saved preferences. Absent body ⇒ fixed 5-day defaults (scheduled callers,
/// older clients). Nullable body param ⇒ empty POST allowed.
/// </summary>
public record RenderDailyBriefingRequest
{
    /// <summary>Due-soon look-ahead in days (upcoming tasks/events). Clamped 1–31; ≤0/null ⇒ default 5.</summary>
    [JsonPropertyName("dueWithinDays")]
    public int? DueWithinDays { get; init; }

    /// <summary>Recency look-back in hours (documents/matters/projects modified-on). Clamped 1–744; ≤0/null ⇒ default 120.</summary>
    [JsonPropertyName("recencyHours")]
    public int? RecencyHours { get; init; }
}

/// <summary>
/// Optional request body for <c>POST /api/ai/daily-briefing/email</c> (r5 email-share,
/// 2026-07-09). Absent/empty body ⇒ deliver the caller's briefing to the caller (scheduled
/// trigger + backward compatibility). When <see cref="RecipientEmail"/> is supplied, the
/// caller's OWN briefing is delivered to that colleague address instead.
/// </summary>
public record EmailDailyBriefingRequest
{
    /// <summary>
    /// Optional colleague recipient. When set to a valid email address, the caller's briefing
    /// is emailed to this address ("share with a colleague"). When null/blank, the recipient
    /// defaults to the caller's own address resolved from authentication claims.
    /// </summary>
    [JsonPropertyName("recipientEmail")]
    public string? RecipientEmail { get; init; }
}

/// <summary>
/// Request DTO for daily briefing summarization.
/// Contains structured notification data for AI summarization.
/// </summary>
public record DailyBriefingSummaryRequest
{
    /// <summary>Notification counts grouped by category (e.g., "Tasks Overdue", "New Documents").</summary>
    [JsonPropertyName("categories")]
    public NotificationCategoryDto[] Categories { get; init; } = [];

    /// <summary>Top priority items that need immediate attention.</summary>
    [JsonPropertyName("priorityItems")]
    public PriorityItemDto[] PriorityItems { get; init; } = [];

    /// <summary>Total notification count across all categories.</summary>
    [JsonPropertyName("totalNotificationCount")]
    public int TotalNotificationCount { get; init; }
}

/// <summary>
/// A notification category with count and unread count.
/// </summary>
public record NotificationCategoryDto
{
    /// <summary>Category display name (e.g., "Tasks Overdue", "New Documents").</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Total notification count in this category.</summary>
    [JsonPropertyName("count")]
    public int Count { get; init; }

    /// <summary>Number of unread notifications in this category.</summary>
    [JsonPropertyName("unreadCount")]
    public int UnreadCount { get; init; }
}

/// <summary>
/// A high-priority notification item requiring attention.
/// </summary>
public record PriorityItemDto
{
    /// <summary>Category this item belongs to (e.g., "Tasks", "Events").</summary>
    [JsonPropertyName("category")]
    public required string Category { get; init; }

    /// <summary>Brief title/description of the priority item.</summary>
    [JsonPropertyName("title")]
    public required string Title { get; init; }

    /// <summary>Optional due date for time-sensitive items.</summary>
    [JsonPropertyName("dueDate")]
    public DateTimeOffset? DueDate { get; init; }
}

/// <summary>
/// Response DTO containing the AI-generated briefing.
/// </summary>
public record DailyBriefingSummaryResponse
{
    /// <summary>AI-generated 3-4 sentence prioritized briefing narrative.</summary>
    [JsonPropertyName("briefing")]
    public required string Briefing { get; init; }

    /// <summary>UTC timestamp when the briefing was generated.</summary>
    [JsonPropertyName("generatedAtUtc")]
    public DateTimeOffset GeneratedAtUtc { get; init; }

    /// <summary>Number of categories that were summarized.</summary>
    [JsonPropertyName("categoryCount")]
    public int CategoryCount { get; init; }

    /// <summary>Number of priority items that were included.</summary>
    [JsonPropertyName("priorityItemCount")]
    public int PriorityItemCount { get; init; }
}

// ────────────────────────────────────────────────────────────────
// Narrate Request / Response DTOs
// ────────────────────────────────────────────────────────────────

/// <summary>
/// Request DTO for daily briefing narration.
/// Contains structured notification data plus per-channel items for narrative generation.
/// </summary>
public record DailyBriefingNarrateRequest
{
    /// <summary>Notification counts grouped by category.</summary>
    [JsonPropertyName("categories")]
    public NotificationCategoryDto[] Categories { get; init; } = [];

    /// <summary>Top priority items that need immediate attention.</summary>
    [JsonPropertyName("priorityItems")]
    public PriorityItemDto[] PriorityItems { get; init; } = [];

    /// <summary>Total notification count across all categories.</summary>
    [JsonPropertyName("totalNotificationCount")]
    public int TotalNotificationCount { get; init; }

    /// <summary>Per-channel notification items for narrative generation.</summary>
    [JsonPropertyName("channels")]
    public ChannelNarrationInput[] Channels { get; init; } = [];

    /// <summary>
    /// R5 task 013 (FR-A4): deterministically-computed TL;DR scaffolding — the ONLY ground-
    /// truth facts (counts, dates, record names) the TL;DR LLM call may assert. Computed by
    /// <see cref="Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCollector.BuildTldrFacts"/>
    /// from Categories/PriorityItems/Channels/TotalNotificationCount above — never by the LLM.
    /// Optional on the wire (nullable) for backward compatibility with callers that supply the
    /// legacy request shape without it (e.g. the direct <c>/narrate</c> leg); <see
    /// cref="Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingNarrator"/> computes it
    /// deterministically as a fallback when absent — still pure C#, never delegated to the LLM.
    /// </summary>
    [JsonPropertyName("tldrFacts")]
    public TldrFactsDto? TldrFacts { get; init; }

    /// <summary>
    /// unified-access-control-r2 task 152 — channel codes (e.g. <c>"matters"</c>) whose caller-context read FAILED
    /// (ADR-003 fail closed). A failed channel contributes no items and is named here, so "could not be loaded" is
    /// distinguishable from "nothing to report"; it is never answered with an app-only read. Empty when every
    /// channel read succeeded.
    /// </summary>
    [JsonPropertyName("failedChannels")]
    public string[] FailedChannels { get; init; } = [];
}

/// <summary>
/// Input for a single notification channel containing items to narrate.
/// </summary>
public record ChannelNarrationInput
{
    /// <summary>Channel category key (e.g., "tasks", "documents").</summary>
    [JsonPropertyName("category")]
    public string Category { get; init; } = "";

    /// <summary>Human-readable channel label (e.g., "Tasks Overdue").</summary>
    [JsonPropertyName("label")]
    public string Label { get; init; } = "";

    /// <summary>Individual notification items in this channel.</summary>
    [JsonPropertyName("items")]
    public ChannelItemDto[] Items { get; init; } = [];
}

/// <summary>
/// A single notification item within a channel.
/// </summary>
public record ChannelItemDto
{
    /// <summary>Unique identifier for this item.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>Item title/subject line.</summary>
    [JsonPropertyName("title")]
    public string Title { get; init; } = "";

    /// <summary>Item body/description text.</summary>
    [JsonPropertyName("body")]
    public string Body { get; init; } = "";

    /// <summary>Priority level: "normal", "high", "urgent".</summary>
    [JsonPropertyName("priority")]
    public string Priority { get; init; } = "normal";

    /// <summary>Name of the related/regarding entity.</summary>
    [JsonPropertyName("regardingName")]
    public string RegardingName { get; init; } = "";

    /// <summary>Entity type of the related record (e.g., "sprk_matter").</summary>
    [JsonPropertyName("regardingEntityType")]
    public string RegardingEntityType { get; init; } = "";

    /// <summary>Unique identifier of the related record.</summary>
    [JsonPropertyName("regardingId")]
    public string RegardingId { get; init; } = "";

    /// <summary>
    /// Source entity type for this item (e.g., "sprk_event", "sprk_document",
    /// "sprk_matter", "sprk_project", "sprk_todo"). Added by R7 Wave 12 task 135
    /// so EnrichBulletWithEntityRefs can fall back to the source entity for
    /// click-through navigation when the item has no regarding-matter populated
    /// (orphan items still need a working link to the source record).
    /// </summary>
    [JsonPropertyName("sourceEntityType")]
    public string SourceEntityType { get; init; } = "";

    /// <summary>ISO 8601 timestamp when the item was created.</summary>
    [JsonPropertyName("createdOn")]
    public string CreatedOn { get; init; } = "";
}

/// <summary>
/// Deterministically-computed ground-truth facts for the TL;DR LLM call (R5 task 013, FR-A4).
/// Every field is computed in C# from source records — the LLM composes prose
/// OVER these facts; it must never invent a count, date, or name absent from this payload. This
/// IS the input payload the TL;DR call receives (replaces the earlier raw
/// categories/priorityItems/channels dump — see <see
/// cref="Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCollector.BuildTldrFacts"/>). See
/// docs/architecture/SPAARKE-PLAYBOOK-LLM-OUTPUT-PATTERN.md for the two-layer pattern this
/// implements (Layer 1 = this scaffolding; Layer 2 = the "## Input" prompt section).
/// </summary>
public sealed record TldrFactsDto
{
    /// <summary>Total notification count across all channels — the "you have N ..." figure.</summary>
    [JsonPropertyName("totalNotificationCount")]
    public int TotalNotificationCount { get; init; }

    /// <summary>Per-category notification counts (same values as the request's top-level Categories field — aggregated, not itemized).</summary>
    [JsonPropertyName("categoryCounts")]
    public NotificationCategoryDto[] CategoryCounts { get; init; } = [];

    /// <summary>Count of priority (most-urgent) items surfaced to the briefing.</summary>
    [JsonPropertyName("priorityItemCount")]
    public int PriorityItemCount { get; init; }

    /// <summary>Bounded set of labeled dates (record name + date) the TL;DR may reference for urgency framing. Sourced from PriorityItems' due dates only — already curated to the most urgent items.</summary>
    [JsonPropertyName("keyDates")]
    public TldrKeyDateDto[] KeyDates { get; init; } = [];

    /// <summary>
    /// Bounded, deduplicated set of record names the TL;DR is permitted to reference by name.
    /// Capped (see <see cref="Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCollector.TldrFactsMaxRecordNames"/>)
    /// so a large channel does not dump every record into the TL;DR call's token budget
    /// (ADR-015 data-minimization / aggregation).
    /// </summary>
    [JsonPropertyName("recordNames")]
    public string[] RecordNames { get; init; } = [];
}

/// <summary>A single labeled due-date fact: which record, and when it's due.</summary>
public sealed record TldrKeyDateDto
{
    /// <summary>Name of the record the date belongs to (verbatim from the source record).</summary>
    [JsonPropertyName("recordName")]
    public string RecordName { get; init; } = "";

    /// <summary>The due date itself.</summary>
    [JsonPropertyName("date")]
    public DateTimeOffset Date { get; init; }
}

/// <summary>
/// Response DTO containing the AI-generated narrative briefing with per-channel detail.
/// </summary>
public record DailyBriefingNarrateResponse
{
    /// <summary>TL;DR executive summary (2-3 sentences + 3-5 key-takeaway bullets). No model-chosen top action (task 062, FR-32).</summary>
    [JsonPropertyName("tldr")]
    public TldrResult Tldr { get; init; } = new();

    /// <summary>Per-channel narrative bullet results.</summary>
    [JsonPropertyName("channelNarratives")]
    public ChannelNarrationResult[] ChannelNarratives { get; init; } = [];

    /// <summary>UTC timestamp when the narration was generated.</summary>
    [JsonPropertyName("generatedAtUtc")]
    public DateTimeOffset GeneratedAtUtc { get; init; }

    /// <summary>
    /// unified-access-control-r2 task 152 — the briefing channels whose caller-context read failed (copied from
    /// <see cref="DailyBriefingNarrateRequest.FailedChannels"/>). The widget and the email say "could not be loaded"
    /// for these instead of implying there was nothing to report.
    /// </summary>
    [JsonPropertyName("failedChannels")]
    public string[] FailedChannels { get; init; } = [];

    /// <summary>
    /// Optional sidecar with post-LLM entity-name validation metadata. Added by R7
    /// Wave 11 narrator spike (2026-06-30) to mirror the original playbook design's
    /// <c>_validationMetadata</c> responseBinding. Null when no scrubbing occurred
    /// (i.e., the LLM emitted no hallucinated entity names — the common happy path).
    /// Widget treats this as optional observability metadata, not user-visible content.
    /// </summary>
    [JsonPropertyName("_validationMetadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ValidationMetadataDto? ValidationMetadata { get; init; }
}

/// <summary>
/// A flagged record (<c>sprk_highpriority</c> or <c>sprk_monitor</c>) from one of the 7 flagged entities. Assembled directly by
/// <c>DailyBriefingCollector.CollectHighPriorityAsync</c> — no LLM narration. Task 062 (FR-32) retired the "Critical Today" LIST that
/// rendered these: it is no longer part of the briefing response. <c>sprk_highpriority</c> is a rank input of the worklist read route
/// (D-42), and <c>sprk_monitor</c> is a SUBSCRIPTION to Know — counted in the narrative (<see
/// cref="Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCollector.WithMonitoredSubscription"/>) and fed to the proactive suggestion
/// producer. This DTO stays as the collector's internal shape.
/// </summary>
public record HighPriorityItemDto
{
    /// <summary>Dataverse logical name of the source entity (sprk_matter, sprk_event, etc.).</summary>
    [JsonPropertyName("entityType")]
    public string EntityType { get; init; } = "";

    /// <summary>GUID of the source record — used by widget's Xrm.Navigation modal open.</summary>
    [JsonPropertyName("entityId")]
    public string EntityId { get; init; } = "";

    /// <summary>Display name of the source record (primary name field per entity).</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>
    /// Due date (ISO 8601) when the entity has a meaningful due-date field. Omitted (null)
    /// for entities without a due date (matter, project, document, invoice). Widget uses
    /// this to render an overdue/due-today badge next to the entry.
    /// </summary>
    [JsonPropertyName("dueDate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? DueDate { get; init; }

    /// <summary>True if <c>sprk_highpriority</c> is Yes on the source record.</summary>
    [JsonPropertyName("highPriority")]
    public bool HighPriority { get; init; }

    /// <summary>True if <c>sprk_monitor</c> is Yes on the source record.</summary>
    [JsonPropertyName("monitor")]
    public bool Monitor { get; init; }

    /// <summary>
    /// Optional short entity-label the widget can render next to the name (e.g., "Matter",
    /// "Project", "Task"). Server-side rendering — widget just prints. Empty when the
    /// entity's kind is implicit from the parent context.
    /// </summary>
    [JsonPropertyName("kindLabel")]
    public string KindLabel { get; init; } = "";

    /// <summary>
    /// R7 W12 feedback (2026-07-01) — description / subject text from the source record.
    /// Empty when the entity has no description field or the field is blank. Widget
    /// truncates for compact display.
    /// </summary>
    [JsonPropertyName("description")]
    public string Description { get; init; } = "";

    /// <summary>
    /// R7 W12 feedback (2026-07-01) — computed action classification for the "action"
    /// column: <c>"Overdue"</c> / <c>"DueToday"</c> / <c>"DueSoon"</c> / <c>"Recent"</c> /
    /// <c>"None"</c>. Derived server-side from due-date proximity or modifiedon recency.
    /// Widget renders as a badge with intent color.
    /// </summary>
    [JsonPropertyName("action")]
    public string Action { get; init; } = "None";

    /// <summary>
    /// R7 W12 feedback (2026-07-01) — reason the item appears in High Priority. One of:
    /// <c>"HighPriority"</c> / <c>"Monitor"</c> / <c>"Both"</c>. Widget renders as a
    /// short "flag" hint so operator sees WHY each record is here.
    /// </summary>
    [JsonPropertyName("reason")]
    public string Reason { get; init; } = "";

    /// <summary>
    /// R7 W12 feedback (2026-07-01) — modifiedon timestamp for the "Recent" action fallback.
    /// Kept as JSON only; widget uses to compute relative age when action is Recent.
    /// </summary>
    [JsonPropertyName("modifiedOn")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ModifiedOn { get; init; }
}

/// <summary>
/// Post-LLM entity-name validation outcome sidecar. Emitted on the narrate response only
/// when the scrubber removed one or more proper-noun spans not present in the allow-list.
/// </summary>
public record ValidationMetadataDto
{
    /// <summary>Post-scrub text (sentence-aggregate after hallucinated proper-noun sentences removed).</summary>
    [JsonPropertyName("scrubbedText")]
    public string ScrubbedText { get; init; } = string.Empty;

    /// <summary>Proper-noun spans that were not in the allow-list and were stripped.</summary>
    [JsonPropertyName("removedTerms")]
    public string[] RemovedTerms { get; init; } = [];
}

/// <summary>
/// TL;DR executive summary with key takeaways. Task 062 (FR-32) REMOVED the model-chosen "top action": the first worklist row IS the
/// top action because rank is deterministic (decision 15, row-contract requirement 2).
/// R2.2: switched from a single 5-7 sentence narrative to a structured shape —
/// a 2-3 sentence executive summary + 3-5 key-takeaway bullets — so the client
/// can render an at-a-glance scannable summary instead of a paragraph block.
/// </summary>
public record TldrResult
{
    /// <summary>AI-generated 2-3 sentence executive summary.</summary>
    [JsonPropertyName("summary")]
    public string Summary { get; init; } = "";

    /// <summary>AI-generated 3-5 short key-takeaway bullet strings (no leading "- ").</summary>
    [JsonPropertyName("keyTakeaways")]
    public string[] KeyTakeaways { get; init; } = [];

    /// <summary>Number of categories that were summarized.</summary>
    [JsonPropertyName("categoryCount")]
    public int CategoryCount { get; init; }

    /// <summary>Number of priority items that were included.</summary>
    [JsonPropertyName("priorityItemCount")]
    public int PriorityItemCount { get; init; }

    /// <summary>
    /// R5 task 014 (FR-A5): anchor-to-item grounding for the TL;DR. Every named anchor
    /// (a record/matter/party name the LLM chose to call out in <see cref="Summary"/>
    /// or <see cref="KeyTakeaways"/>) MUST carry an <see
    /// cref="TldrItemRefDto.ItemId"/> pointing at a real source item. Resolution is BINARY —
    /// the widget resolves each <c>itemId</c> against the request's <c>items[]</c>
    /// (<c>ChannelItemDto.Id</c>) and DROPS any anchor that doesn't resolve (renders the
    /// anchor text as plain, unlinked prose — no residue, no warning). There is deliberately
    /// NO groundedness-score threshold and NO warn/withhold band (FR-A6 locks this posture);
    /// existence-by-itemId is the only signal. Empty array is valid (no anchors named — the
    /// common case for terse summaries) and is NOT itself a signal of low quality.
    /// </summary>
    [JsonPropertyName("itemRefs")]
    public TldrItemRefDto[] ItemRefs { get; init; } = [];
}

/// <summary>
/// A single TL;DR anchor-to-item grounding entry (R5 task 014, FR-A5). Pairs a verbatim text
/// span the TL;DR named (<see cref="AnchorText"/>) with the source item it claims to reference
/// (<see cref="ItemId"/> — a <c>ChannelItemDto.Id</c> from the same narrate request). The widget
/// is the sole enforcement point: it looks up <see cref="ItemId"/> against the items it has
/// available and links <see cref="AnchorText"/> (when found verbatim in the TL;DR text) to that
/// item's record — or drops the anchor entirely when the lookup misses. No probabilistic score
/// is attached to this DTO; resolution is exists-or-doesn't.
/// </summary>
public sealed record TldrItemRefDto
{
    /// <summary>
    /// The exact text span (record/party/matter name) the TL;DR named in <see
    /// cref="TldrResult.Summary"/> or one of <see cref="TldrResult.KeyTakeaways"/>. Matched case-insensitively against the TL;DR text by the
    /// widget (mirrors the <c>NarrativeCitedText.buildSegments</c> matching rule).
    /// </summary>
    [JsonPropertyName("anchorText")]
    public string AnchorText { get; init; } = "";

    /// <summary>
    /// The source item id (<c>ChannelItemDto.Id</c>) this anchor claims to reference. MUST
    /// resolve against the narrate request's <c>items[]</c> or the widget drops the anchor.
    /// </summary>
    [JsonPropertyName("itemId")]
    public string ItemId { get; init; } = "";
}

/// <summary>
/// Narrative result for a single notification channel.
/// </summary>
public record ChannelNarrationResult
{
    /// <summary>Channel category key matching the input.</summary>
    [JsonPropertyName("category")]
    public string Category { get; init; } = "";

    /// <summary>Grouped narrative bullets for this channel.</summary>
    [JsonPropertyName("bullets")]
    public NarrativeBulletDto[] Bullets { get; init; } = [];
}

/// <summary>
/// A single narrative bullet grouping one or more notification items.
/// </summary>
public record NarrativeBulletDto
{
    /// <summary>Natural prose narrative describing the grouped items.</summary>
    [JsonPropertyName("narrative")]
    public string Narrative { get; init; } = "";

    /// <summary>IDs of the original items grouped into this bullet.</summary>
    [JsonPropertyName("itemIds")]
    public string[] ItemIds { get; init; } = [];

    /// <summary>Entity type of the primary related record.</summary>
    [JsonPropertyName("primaryEntityType")]
    public string PrimaryEntityType { get; init; } = "";

    /// <summary>Unique identifier of the primary related record.</summary>
    [JsonPropertyName("primaryEntityId")]
    public string PrimaryEntityId { get; init; } = "";

    /// <summary>Display name of the primary related record.</summary>
    [JsonPropertyName("primaryEntityName")]
    public string PrimaryEntityName { get; init; } = "";

    /// <summary>
    /// R5 richer-rows (2026-07-09): the source record's own description/subject text.
    /// Deterministic (source <c>Body</c>), never LLM-authored. Widget truncates for compact
    /// display beneath the title. Empty when the record has no description.
    /// </summary>
    [JsonPropertyName("description")]
    public string Description { get; init; } = "";

    /// <summary>
    /// R5 richer-rows (2026-07-09): ISO 8601 timestamp of the date that qualified this record
    /// for the briefing (the source item's ModifiedOn). Widget renders as an "Updated {date}"
    /// caption so the reader sees WHY the row is here. Empty when unknown.
    /// </summary>
    [JsonPropertyName("date")]
    public string Date { get; init; } = "";

    /// <summary>
    /// R7 W12 feedback items 2/3/4 (2026-07-01): per-bullet entity references
    /// for widget-side citation rendering. Each entry maps to a specific record
    /// referenced by this bullet. Ordered by narrative appearance when possible.
    /// The widget renders these two ways:
    /// - Entries with <c>Mentioned=true</c>: replace <c>Name</c> in narrative
    ///   text with a clickable Link that opens the record modal.
    /// - Entries with <c>Mentioned=false</c>: append trailing <c>[N]</c>
    ///   superscript citations after the narrative text.
    /// Empty array = plain-text bullet (no interactive citations).
    /// </summary>
    [JsonPropertyName("references")]
    public NarrativeBulletReferenceDto[] References { get; init; } = [];
}

/// <summary>
/// A single reference from a narrative bullet to a Dataverse record. Drives the
/// widget's inline hyperlink / trailing citation rendering. Ordered by narrative
/// appearance when possible (post-processor scans narrative text left-to-right).
/// </summary>
public record NarrativeBulletReferenceDto
{
    /// <summary>1-based citation index for trailing <c>[N]</c> refs.</summary>
    [JsonPropertyName("index")]
    public int Index { get; init; }

    /// <summary>Dataverse logical name of the target entity (e.g., "sprk_matter").</summary>
    [JsonPropertyName("entityType")]
    public string EntityType { get; init; } = "";

    /// <summary>GUID of the target record.</summary>
    [JsonPropertyName("entityId")]
    public string EntityId { get; init; } = "";

    /// <summary>Display name of the target record.</summary>
    [JsonPropertyName("entityName")]
    public string EntityName { get; init; } = "";

    /// <summary>
    /// True if <c>EntityName</c> appears in the narrative text (widget replaces
    /// the name span with a clickable Link). False if the reference is only
    /// implicit (widget renders as trailing <c>[N]</c> citation).
    /// </summary>
    [JsonPropertyName("mentioned")]
    public bool Mentioned { get; init; }
}

/// <summary>
/// How a render of the caller's daily briefing ended (spaarkeai-mcp-bff-api-r2 task 034): the classification of the failures
/// <c>POST /api/ai/daily-briefing/render</c> answers, for a host that does not return the route's HTTP result (the MCP tool).
/// </summary>
public enum DailyBriefingRenderOutcome
{
    /// <summary>The briefing was rendered.</summary>
    Rendered,

    /// <summary>There is no signed-in caller, or the token has no valid Entra object id (the route's 401).</summary>
    UserContextRequired,

    /// <summary>The token's oid is not an active Dataverse user in this environment (the route's 403).</summary>
    NotADataverseUser,

    /// <summary>The systemuser lookup faulted (the route's 500 "Failed to resolve caller identity").</summary>
    IdentityLookupFailed,

    /// <summary>The AI briefing is switched off, not configured or its provider is unavailable (the route's 503).</summary>
    Unavailable,

    /// <summary>Any other fault while rendering (the route's 500 "Failed to render daily briefing").</summary>
    Failed,
}

/// <summary>
/// The answer of the render rules of <c>POST /api/ai/daily-briefing/render</c>: the briefing, or how it failed with the exact HTTP result the
/// route returns for that failure (<see cref="Failure"/>) and its status. A host that is not the route maps <see cref="Outcome"/> and
/// <see cref="Status"/> and never reads <see cref="Failure"/>'s detail, which can carry exception text on the route's own 503.
/// </summary>
public sealed record DailyBriefingRenderResult(DailyBriefingRenderOutcome Outcome, DailyBriefingNarrateResponse? Briefing, int Status, IResult? Failure)
{
    /// <summary>No signed-in caller: nothing was read.</summary>
    public static DailyBriefingRenderResult UserContextRequired { get; } =
        new(DailyBriefingRenderOutcome.UserContextRequired, null, StatusCodes.Status401Unauthorized, null);

    internal static DailyBriefingRenderResult Rendered(DailyBriefingNarrateResponse briefing) =>
        new(DailyBriefingRenderOutcome.Rendered, briefing, StatusCodes.Status200OK, null);

    internal static DailyBriefingRenderResult Failed(DailyBriefingRenderOutcome outcome, int status, IResult failure) =>
        new(outcome, null, status, failure);
}
