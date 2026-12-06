using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Api.Intake;

/// <summary>The body of <c>POST /api/intake/requests</c>: the chat-session file to submit and the optional request type. Nothing else is client input.</summary>
public sealed record IntakeSubmitRequest(Guid? SessionId, Guid? SessionFileId, int? RequestType);

/// <summary>
/// The submit route's gates (ADR-008), in order, before anything is created: the door switch (ADR-032), the idempotency key, the request type,
/// and that the caller owns the session named in the body (the one lookup of <see cref="SessionOwnershipFilterExtensions.FindOwnedSessionAsync"/>;
/// a missing, unowned or someone else's session is the same 404). Hands the handler the session and the validated values.
/// </summary>
public sealed class IntakeSubmitAuthorizationFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;

        // 1. The door.
        var options = http.RequestServices.GetService<IOptionsMonitor<IntakePipelineOptions>>()?.CurrentValue;
        if (options is null || !options.IsDoorEnabled(IntakeSubmitEndpoints.DoorName))
        {
            return IntakeSubmitEndpoints.Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable",
                IntakeSubmitEndpoints.DisabledCode, "Submitting a request is not available right now.");
        }

        // 2. The key: one per click.
        var key = http.Request.Headers[IntakeSubmitEndpoints.IdempotencyHeader].ToString().Trim();
        if (key.Length == 0 || key.Length > IntakeSubmitEndpoints.MaxKeyLength)
        {
            return IntakeSubmitEndpoints.Problem(http, StatusCodes.Status400BadRequest, "Bad Request", IntakeSubmitEndpoints.KeyRequiredCode,
                $"The {IntakeSubmitEndpoints.IdempotencyHeader} header is required (1 to {IntakeSubmitEndpoints.MaxKeyLength} characters).");
        }

        // 3. The type: absent (the run classifies) or NDA (the one harness).
        var body = context.Arguments.OfType<IntakeSubmitRequest>().FirstOrDefault();
        if (body?.RequestType is { } type && type != FrontDoorIntake.NdaRequestType)
        {
            return IntakeSubmitEndpoints.Problem(http, StatusCodes.Status400BadRequest, "Bad Request", IntakeSubmitEndpoints.RequestTypeUnsupportedCode,
                "Only NDA review (or no type, to classify the document) can be requested.");
        }

        // 4. The session: the caller must own it.
        var oid = CallerResolution.ResolveObjectId(http.User);
        var tenantId = TenantResolution.ResolveTenantId(http.User);
        if (string.IsNullOrEmpty(oid) || string.IsNullOrEmpty(tenantId))
        {
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: "User identity not found");
        }

        var sessions = http.RequestServices.GetService<ChatSessionManager>();
        if (sessions is null || body?.SessionId is not { } sessionId || body.SessionFileId is not { } fileId
            || sessionId == Guid.Empty || fileId == Guid.Empty)
        {
            return IntakeSubmitEndpoints.NotFound(http);
        }

        // The session's id as the chat store spells it ("N", as ChatSessionManager mints it); the "D" spelling is also accepted (the
        // Compose routes' precedent, ComposeActiveDocumentEndpoints.EnumerateSessionIdForms).
        var session = await SessionOwnershipFilterExtensions.FindOwnedSessionAsync(http, sessions, tenantId, sessionId.ToString("N"), oid).ConfigureAwait(false)
            ?? await SessionOwnershipFilterExtensions.FindOwnedSessionAsync(http, sessions, tenantId, sessionId.ToString("D"), oid).ConfigureAwait(false);
        if (session is null)
        {
            return IntakeSubmitEndpoints.NotFound(http);
        }

        http.Items[IntakeSubmitEndpoints.SubmitContextKey] =
            new IntakeSubmitEndpoints.SubmitContext(session, fileId, key, body.RequestType, tenantId, oid);
        return await next(context).ConfigureAwait(false);
    }
}
