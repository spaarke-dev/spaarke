using System.Text.RegularExpressions;
using Sprk.Bff.Api.Infrastructure.Exceptions;

namespace Sprk.Bff.Api.Infrastructure.Errors;

/// <summary>
/// Helper for creating RFC 7807 Problem Details responses with Graph error differentiation.
/// Updated for Microsoft.Graph SDK v5.x (Phase 7).
/// </summary>
/// <remarks>
/// <see cref="FromGraphException"/> takes extracted primitives (status code, error code, message,
/// request id) rather than the raw Graph SDK <c>ODataError</c> so this type stays Graph-free per
/// ADR-007 §1 (only <c>Infrastructure.Graph</c>/<c>SpeFileStore</c> may reference Microsoft.Graph
/// types on their member/signature surface). Callers holding an <c>ODataError</c> (typically in a
/// <c>catch</c> block — a local variable, so the catch site itself stays ADR-007-clean) extract the
/// fields before calling. Renamed extraction responsibility, zero behavior change.
/// </remarks>
public static partial class ProblemDetailsHelper
{
    #region Truthful upstream-error surface (sdap-SPE-admin-app-r2 task 001 / spec FR-A01)

    // Secret-shaped substrings that must never reach a response payload. Secret NAMES are fine and
    // diagnostically useful; VALUES are not. Applied to every upstream message this class surfaces.
    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerTokenPattern();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]*")]
    private static partial Regex JwtPattern();

    // The optional quote in <sep> matters: Graph and MSAL report these both as query-string style
    // (client_secret=…) and as JSON ("access_token":"…"), and only the latter closes the key with a quote.
    [GeneratedRegex(@"(?<key>client_secret|password|access_token|id_token|refresh_token|assertion|api[_-]?key)(?<sep>""?\s*[=:]\s*""?)(?<val>[^""&,\s}]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SecretAssignmentPattern();

    /// <summary>
    /// Strips secret-shaped values (bearer tokens, JWTs, <c>client_secret=…</c>-style assignments) from a
    /// message before it is placed in a response payload.
    /// </summary>
    /// <remarks>
    /// Surfacing the real upstream error (spec FR-A01) means putting third-party message text in front of
    /// an admin. This is the guard that keeps that safe: secret NAMES survive (an admin needs to know
    /// <i>which</i> secret is wrong), secret VALUES do not. Task 001 acceptance criterion:
    /// "an error payload contains no secret VALUE".
    /// </remarks>
    public static string? Redact(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        var redacted = BearerTokenPattern().Replace(message, "Bearer [redacted]");
        redacted = JwtPattern().Replace(redacted, "[redacted-token]");
        redacted = SecretAssignmentPattern().Replace(redacted, "${key}${sep}[redacted]");
        return redacted;
    }

    /// <summary>
    /// Appends what actually failed to a summary that does not assert a cause, producing the <c>detail</c>
    /// of a ProblemDetails response. Use in a <c>catch</c> whose exception type does NOT establish why the
    /// operation failed.
    /// </summary>
    /// <param name="summary">
    /// What the caller was doing, stated WITHOUT asserting why it failed (e.g. "An unexpected error
    /// occurred while listing containers."). Never name a cause here — that is the defect this exists to
    /// remove.
    /// </param>
    /// <param name="ex">The caught exception. Its type name and redacted message are appended.</param>
    /// <returns>The summary followed by the real exception type and message, secrets redacted.</returns>
    /// <remarks>
    /// <para>
    /// Added 2026-08-21 by <c>sdap-SPE-admin-app-r2</c> task 001 (spec FR-A01). Deliberately shaped as a
    /// <b>string</b> helper rather than an <c>IResult</c> factory: the 33 SpeAdmin generic-catch sites this
    /// replaces use three different argument orderings for <c>Results.Problem</c> plus a mix of inline and
    /// block <c>extensions</c> dictionaries. Rebuilding those calls would churn every line and risk
    /// silently altering a status code or dropping an extension key; wrapping only the <c>detail</c>
    /// argument is order-independent, formatting-independent, and reviewable at a glance.
    /// </para>
    /// <para>
    /// Graph failures do NOT come through here — they arrive as <c>SpaarkeStorageException</c> and route
    /// through <c>GraphErrorTranslator.ToProblemDetails</c>, which additionally carries the Graph error
    /// code, upstream status, and request id.
    /// </para>
    /// </remarks>
    public static string Explain(string summary, Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        var cause = Redact(ex.Message);
        return string.IsNullOrWhiteSpace(cause)
            ? $"{summary} ({ex.GetType().Name})"
            : $"{summary} {ex.GetType().Name}: {cause}";
    }

    #endregion

    /// <summary>
    /// Builds a ProblemDetails response for a Graph API failure from its extracted fields.
    /// </summary>
    /// <param name="responseStatusCode">The Graph SDK <c>ODataError.ResponseStatusCode</c> (0/negative treated as unknown → 500).</param>
    /// <param name="errorCode">The Graph SDK <c>ODataError.Error?.Code</c>.</param>
    /// <param name="errorMessage">The Graph SDK <c>ODataError.Error?.Message</c>.</param>
    /// <param name="graphRequestId">Optional Graph <c>request-id</c>/<c>client-request-id</c> response header value, if the caller extracted one.</param>
    public static IResult FromGraphException(int responseStatusCode, string? errorCode, string? errorMessage, string? graphRequestId = null)
    {
        var status = responseStatusCode > 0 ? responseStatusCode : 500;
        var title = status == 403 ? "forbidden" : status == 401 ? "unauthorized" : "error";
        var code = GetErrorCode(errorCode, status);
        var detail = (status == 403 && code.Contains("Authorization_RequestDenied", StringComparison.OrdinalIgnoreCase))
            ? "missing graph app role (filestoragecontainer.selected) for the api identity."
            : status == 403 ? SpeAccessDeniedDetail(errorMessage)
            : Redact(errorMessage) ?? "Graph API error";

        return Results.Problem(
            title: title,
            detail: detail,
            statusCode: status,
            extensions: new Dictionary<string, object?>
            {
                ["graphErrorCode"] = code,
                ["graphRequestId"] = graphRequestId
            });
    }

    /// <summary>
    /// The detail for a Graph 403 that is NOT <c>Authorization_RequestDenied</c> (uac-r2 task 171, step 6): SharePoint
    /// Embedded refused the caller on this container or item, and Graph's own message (redacted) is passed through.
    /// </summary>
    /// <remarks>
    /// It used to say "api identity lacks required container-type permission for this operation." That named the app's
    /// container-type registration for what is almost always a MEMBERSHIP denial (a delegated caller with no role on the
    /// container — Graph says just "Access denied"), and it sent the 2026-10-06 upload403 investigation to the wrong
    /// place. The missing-app-role case keeps its own text above, because there the cause IS the app's grant.
    /// </remarks>
    public static string SpeAccessDeniedDetail(string? graphMessage)
    {
        var said = Redact(graphMessage);
        return string.IsNullOrWhiteSpace(said)
            ? "SharePoint Embedded denied access to this container or item."
            : $"SharePoint Embedded denied access to this container or item: {said}";
    }

    public static IResult ValidationProblem(Dictionary<string, string[]> errors)
    {
        return Results.ValidationProblem(errors);
    }

    public static IResult ValidationError(string detail)
    {
        return Results.Problem(
            title: "Validation Error",
            statusCode: 400,
            detail: detail
        );
    }

    /// <summary>
    /// A ProblemDetails response (<c>application/problem+json</c>, default title for
    /// <paramref name="statusCode"/>) for a route that used to answer <c>{ "error": "…" }</c> as plain
    /// <c>application/json</c>. <paramref name="message"/> becomes <c>detail</c> — the field
    /// <c>@spaarke/auth</c>'s <c>authenticatedFetch</c> reads into <c>ApiError.message</c>; a body with
    /// neither <c>title</c> nor <c>status</c> is not parsed at all and the user saw "HTTP 400". The old
    /// <c>error</c> member is kept as an extension with the same text so any reader of it still works.
    /// </summary>
    /// <remarks>
    /// Only for plain HTTP responses (for a streaming route, ones written BEFORE the SSE stream starts).
    /// An error inside a started stream is an SSE event, a different contract.
    /// </remarks>
    /// <param name="statusCode">The HTTP status the route already returned.</param>
    /// <param name="message">The old <c>error</c> text; becomes <c>detail</c>.</param>
    /// <param name="correlationId">Kept as a <c>correlationId</c> extension where the old body carried one.</param>
    public static IResult FromLegacyError(int statusCode, string message, string? correlationId = null)
    {
        var extensions = new Dictionary<string, object?> { ["error"] = message };
        if (correlationId is not null)
        {
            extensions["correlationId"] = correlationId;
        }

        return Results.Problem(detail: message, statusCode: statusCode, extensions: extensions);
    }

    /// <summary>
    /// Build a 403 ProblemDetails carrying a deny code and, optionally, an explanation the caller can
    /// act on.
    /// </summary>
    /// <param name="reasonCode">Stable machine-readable deny code, <c>{domain}.{area}.{action}.{reason}</c>.</param>
    /// <param name="detail">
    /// Optional. What was actually checked and what would grant it. Defaults to "Access denied", which
    /// tells the user nothing — supply a real explanation wherever the denying code knows one. A system failure
    /// (<see cref="Spaarke.Core.Auth.AuthorizationResult.SystemFailureReasonCode"/>) defaults to <see cref="SystemFailureDetail"/>:
    /// nobody was denied, the check could not be made (#4489).
    /// <b>It MUST NOT name a cause the denying code did not establish</b>; an authorization layer that
    /// cannot observe a permission must not claim the caller lacks it (spec FR-B03).
    /// </param>
    /// <param name="traceId">Optional correlation id for support.</param>
    /// <remarks>
    /// The optional parameters were added by sdap-SPE-admin-app-r2 task 012 (spec FR-B03). Existing
    /// call sites keep the previous behaviour unchanged.
    /// </remarks>
    public static IResult Forbidden(string reasonCode, string? detail = null, string? traceId = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["reasonCode"] = reasonCode
        };

        if (!string.IsNullOrWhiteSpace(traceId))
        {
            extensions["traceId"] = traceId;
        }

        return Results.Problem(
            title: "Forbidden",
            statusCode: 403,
            detail: !string.IsNullOrWhiteSpace(detail) ? detail
                : reasonCode == Spaarke.Core.Auth.AuthorizationResult.SystemFailureReasonCode ? SystemFailureDetail : "Access denied",
            extensions: extensions
        );
    }

    /// <summary>What a 403 system failure tells the person: one text for every record and every fault, on a read and on a write.</summary>
    internal const string SystemFailureDetail = "Your permission to do this could not be checked. Try again.";

    /// <summary>
    /// The ONE 409 for a record-owner refusal (unified-access-control-r2 task 146): the write was not made because no
    /// owner resolves for the row — a named parent unreadable, a root flagged secure but not isolated, the Secure team
    /// missing. Carries the stable <see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal"/> code as
    /// <c>reasonCode</c>, so every HTTP writer reports the same condition the same way (ADR-019). One code is not a conflict:
    /// <see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.DirectTeamUnavailable"/> (the Direct message owner team
    /// could not be read; retry) is answered 503 (fm task 054 piece 3b).
    /// </summary>
    /// <param name="refusalCode">The resolution's refusal code.</param>
    /// <param name="reason">The resolution's reason (names what is wrong; never a secure record's content).</param>
    /// <param name="noun">What was not saved ("event", "document", …), for the detail.</param>
    /// <param name="traceId">Optional correlation id for support.</param>
    public static IResult RecordOwnerRefused(string? refusalCode, string? reason, string noun, string? traceId = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["reasonCode"] = refusalCode ?? Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.NoOwnerSource,
        };
        if (!string.IsNullOrWhiteSpace(traceId))
        {
            extensions["traceId"] = traceId;
        }

        return Results.Problem(
            title: RecordOwnerRefusedTitle(refusalCode, reason),
            // fm task 056: the private-message write guard's read fault is retryable too.
            statusCode: string.Equals(refusalCode, Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.DirectTeamUnavailable,
                StringComparison.Ordinal)
                || string.Equals(refusalCode, Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.CheckUnavailable,
                    StringComparison.Ordinal)
                // rules-engine task 408b: the engine-event lock's read fault is retryable too.
                || string.Equals(refusalCode, Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.CheckUnavailable,
                    StringComparison.Ordinal)
                // rules-engine task 405b: and the renewal-task check's.
                || string.Equals(refusalCode, Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.CheckUnavailableCode,
                    StringComparison.Ordinal)
                ? StatusCodes.Status503ServiceUnavailable
                : StatusCodes.Status409Conflict,
            // rules-engine task 405ag: an Action with deadlines is answered in the lock's own words, whole sentences for the person who reads them.
            detail: string.Equals(refusalCode, Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.HasDeadlinesReasonCode, StringComparison.Ordinal)
                ? $"{reason}."
                : $"The {noun} was not saved: {reason ?? "no owner could be resolved"}.",
            extensions: extensions);
    }

    /// <summary>
    /// The title of a <see cref="RecordOwnerRefused(string?, string?, string, string?)"/> answer. The two private-message
    /// codes (fm task 056) are not about an owner, so they carry their own titles; every other code keeps
    /// "Record owner unresolved" (DI-038, #3023). Clients branch on <c>reasonCode</c>, never on the title.
    /// </summary>
    /// <param name="refusalCode">The refusal's code.</param>
    /// <param name="reason">The refusal's own words: #4428, one code of the rules engine has one title for a renewal Task and another for any other Task.</param>
    internal static string RecordOwnerRefusedTitle(string? refusalCode, string? reason = null) => refusalCode switch
    {
        _ when Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.IsAnotherTask(refusalCode, reason) =>
            Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UseClosureRouteTaskTitle,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.PrivateMessageNotFileable => "Private message cannot be filed",
        Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.CheckUnavailable => "Private message check unavailable",
        // rules-engine task 408b: the engine-event lock is not about an owner either.
        Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.LockedReasonCode => "Event right and type are fixed",
        Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.CheckUnavailable => "Event lock check unavailable",
        Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.BaseDateReasonCode => "Event base date is fixed",
        Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.HasDeadlinesReasonCode => "Action right and type are fixed",
        // rules-engine task 405b: nor is the renewal-task check.
        Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UseClosureRouteCode =>
            Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UseClosureRouteTitle,
        Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UseClosureRouteNoticeCode =>
            Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UseClosureRouteNoticeTitle,
        Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.CheckUnavailableCode =>
            Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.CheckUnavailableTitle,
        _ => "Record owner unresolved",
    };

    /// <summary>
    /// The ONE 409 for a document delete refused because other documents still name the document as their
    /// <c>sprk_parentdocument</c> (an .eml and its attachments; unified-access-control-r2 task 188 slice D, owner round 111
    /// item 3: the relationship is Delete = Restrict). Nothing was deleted. <c>reasonCode</c> =
    /// <see cref="Sprk.Bff.Api.Services.DocumentCheckoutService.HasChildDocumentsCode"/>.
    /// </summary>
    /// <param name="childCount">How many child documents, or <see langword="null"/> to name none (the external plane,
    /// where a child the caller cannot see must not be counted to them). Never their ids.</param>
    /// <param name="traceId">Optional correlation id for support.</param>
    /// <param name="fileGone"><see langword="true"/> when Dataverse refused the ROW after the file was deleted (a child
    /// created after the pre-check): the detail then says the file is gone and the record was kept, not "nothing was
    /// deleted".</param>
    public static IResult DocumentHasChildDocuments(int? childCount, string? traceId = null, bool fileGone = false)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["reasonCode"] = Sprk.Bff.Api.Services.DocumentCheckoutService.HasChildDocumentsCode,
        };
        if (childCount is { } count)
        {
            extensions["childCount"] = count;
        }
        if (!string.IsNullOrWhiteSpace(traceId))
        {
            extensions["traceId"] = traceId;
        }

        return Results.Problem(
            title: "Document has child documents",
            statusCode: StatusCodes.Status409Conflict,
            detail: fileGone
                ? "The document's file was deleted, but its record was kept: other documents, such as an email's " +
                  "attachments, now name it as their parent. Delete those documents first, then remove this record."
                : childCount is { } n
                ? $"The document was not deleted: {n} other document(s), such as an email's attachments, name it as their " +
                  "parent. Delete those documents first. Nothing was deleted."
                : "The document was not deleted: other documents, such as an email's attachments, name it as their parent. " +
                  "Nothing was deleted.",
            extensions: extensions);
    }

    /// <summary>
    /// ebilling-r1 task 094 fix round (F1-c; owner EB-D-166): the internal planes' 409 for a document delete refused because an invoice
    /// was submitted from the document (a Stored File copy names it as its source; Delete = Restrict). Nothing was deleted. No count and
    /// no invoice id. <c>reasonCode</c> = <see cref="Sprk.Bff.Api.Services.DocumentCheckoutService.InvoiceSourceCode"/>.
    /// </summary>
    public static IResult DocumentIsInvoiceSource(string? traceId = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["reasonCode"] = Sprk.Bff.Api.Services.DocumentCheckoutService.InvoiceSourceCode,
        };
        if (!string.IsNullOrWhiteSpace(traceId))
        {
            extensions["traceId"] = traceId;
        }

        return Results.Problem(
            title: "Document is an invoice's source",
            statusCode: StatusCodes.Status409Conflict,
            detail: "An invoice was submitted from this document, so it can't be deleted. Nothing was deleted.",
            extensions: extensions);
    }

    /// <summary>
    /// ebilling-r1 task 094 fix round (F1-c): the external plane's generic 409 for a document delete refused because the document is in
    /// use (an invoice's source). It names no count, no invoice and no reason beyond "in use". Nothing was deleted. <c>reasonCode</c> =
    /// <see cref="Sprk.Bff.Api.Services.DocumentCheckoutService.DocumentInUseCode"/>.
    /// </summary>
    public static IResult DocumentInUse() =>
        Results.Problem(
            title: "Document in use",
            statusCode: StatusCodes.Status409Conflict,
            detail: "This document is in use, so it can't be deleted. Nothing was deleted.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = Sprk.Bff.Api.Services.DocumentCheckoutService.DocumentInUseCode });

    /// <summary>
    /// The 409 for a re-file whose owner could not be settled against concurrent writers (#2143,
    /// <see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnsettledException"/>): <c>reasonCode</c>
    /// <see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnsettledException.ReasonCode"/>, and a detail telling the client to
    /// reload the record and retry. Not <see cref="RecordOwnerRefused(string?, string?, string, string?)"/>: that answers "nothing
    /// was written"; here the change was written and its filing put back or superseded (the exception's remarks), so the
    /// client's copy is stale either way.
    /// </summary>
    /// <remarks>
    /// CLAUDE.md §11. <i>Existing</i> — <see cref="RecordOwnerRefused(string?, string?, string, string?)"/> is the other owner
    /// 409; it is not reused because its detail says "was not saved" and its reason code is a refusal code, both false here
    /// (the change was written). <i>Extension</i> — it is that method's shape (title, 409, <c>reasonCode</c>, optional
    /// <c>traceId</c>) with its own reason code, shared by every HTTP re-file writer instead of one copy per route.
    /// <i>Cost of doing nothing</i> — each route would render its own 409 for one condition, or let it reach the global
    /// handler as a 500.
    /// </remarks>
    /// <param name="noun">What was being re-filed ("document", "event", …), for the detail.</param>
    /// <param name="traceId">Optional correlation id for support.</param>
    /// <param name="traceIdExtension">The extension the id is carried under: <c>traceId</c> by default; a route whose other
    /// problems carry <c>correlationId</c> (Finance) passes that, so its 409 matches them (#2143 round 3).</param>
    /// <param name="detail">The words of a route that wrote more than the filing, in place of the ones about the re-file; <c>null</c>: those.</param>
    public static IResult RecordOwnerUnsettled(string noun, string? traceId = null, string traceIdExtension = "traceId", string? detail = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["reasonCode"] = Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnsettledException.ReasonCode,
        };
        if (!string.IsNullOrWhiteSpace(traceId))
        {
            extensions[traceIdExtension] = traceId;
        }

        return Results.Problem(
            title: "Record changed concurrently",
            statusCode: StatusCodes.Status409Conflict,
            detail: detail ?? $"The {noun} was changed by someone else while it was being re-filed, so where it is filed and who owns it "
                + "could not be settled. Reload it and try again.",
            extensions: extensions);
    }

    /// <inheritdoc cref="RecordOwnerRefused(string?, string?, string, string?)"/>
    /// <remarks>
    /// A refusal the F3 check made (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.IsForbidden"/>:
    /// the caller may not move a child out of a secure root, owner round 10 item 7) is NOT an owner refusal: it is
    /// answered with the unsecure endpoint's ProblemDetails shape — its status (403, or 500 when the permission could
    /// not be read), title, the F3 message as the detail, <c>reasonCode</c> and <c>traceId</c>.
    /// </remarks>
    public static IResult RecordOwnerRefused(
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution refusal, string noun, string? traceId = null) =>
        refusal is { IsForbidden: true, SecureRemovalRefusal: { } decision }
            ? decision.ToProblem(refusal.Reason ?? decision.MoveOutDetail(noun), traceId)
            : RecordOwnerRefused(refusal.RefusalCode, refusal.Reason, noun, traceId);

    /// <summary>
    /// The ONE reasonCode of <see cref="UniformRecordNotFound"/>. Deliberately the same for an absent record and
    /// for one the caller may not read; distinguishing them in any channel would confirm the existence of records
    /// the caller cannot see.
    /// </summary>
    public const string RecordUnavailableReasonCode = "sdap.access.deny.record_unavailable";

    /// <summary>
    /// The uniform "not found" response: byte-identical, apart from the correlation id, for a record that does not
    /// exist, a record the caller may not read, and a record that disappears between the authorization check and
    /// the handler. It never contains the requested id.
    /// </summary>
    /// <remarks>
    /// Moved here from <c>FinanceAuthorizationFilter</c> by unified-access-control-r2 task 159 with its bytes
    /// unchanged, so the events filter and handlers share it rather than copy it. <c>FinanceAuthorizationFilter</c>
    /// keeps same-named members that forward here (task 130's contract tests pin them).
    /// </remarks>
    public static IResult UniformRecordNotFound(HttpContext httpContext) =>
        Results.Problem(
            title: "Not Found",
            detail: "The requested record was not found.",
            statusCode: StatusCodes.Status404NotFound,
            type: "https://tools.ietf.org/html/rfc7231#section-6.5.4",
            extensions: new Dictionary<string, object?>
            {
                ["reasonCode"] = RecordUnavailableReasonCode,
                ["correlationId"] = httpContext.TraceIdentifier,
            });

    private static string GetErrorCode(string? errorCode, int status)
    {
        // Graph SDK v5.x: Error codes are in ex.Error.Code property
        var code = errorCode ?? "";

        return code == "Authorization_RequestDenied" ? "Authorization_RequestDenied" :
               code == "activityLimitReached" ? "TooManyRequests" :
               code == "accessDenied" ? "Forbidden" :
               !string.IsNullOrEmpty(code) ? code :
               status.ToString();
    }

    /// <summary>
    /// Create a Problem Details response from a SummarizationException.
    /// </summary>
    public static IResult FromSummarizationException(SummarizationException ex)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["errorCode"] = ex.Code
        };

        if (ex.CorrelationId != null)
        {
            extensions["correlationId"] = ex.CorrelationId;
        }

        if (ex.Extensions != null)
        {
            foreach (var kvp in ex.Extensions)
            {
                extensions[kvp.Key] = kvp.Value;
            }
        }

        return Results.Problem(
            title: ex.Title,
            detail: ex.Detail,
            statusCode: ex.StatusCode,
            extensions: extensions);
    }

    /// <summary>
    /// Create an AI service unavailable response.
    /// </summary>
    public static IResult AiUnavailable(string reason, string? correlationId = null)
    {
        return Results.Problem(
            title: "AI Service Unavailable",
            detail: reason,
            statusCode: 503,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = "ai_unavailable",
                ["correlationId"] = correlationId
            });
    }

    /// <summary>
    /// Create an AI rate limit exceeded response with optional retry-after.
    /// </summary>
    public static IResult AiRateLimited(int? retryAfterSeconds = null, string? correlationId = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["errorCode"] = "ai_rate_limited",
            ["correlationId"] = correlationId
        };

        if (retryAfterSeconds.HasValue)
        {
            extensions["retryAfterSeconds"] = retryAfterSeconds.Value;
        }

        return Results.Problem(
            title: "Rate Limit Exceeded",
            detail: "Too many requests to the AI service. Please wait before retrying.",
            statusCode: 429,
            extensions: extensions);
    }

    #region Office Integration Error Helpers

    /// <summary>
    /// Creates an Office integration validation error response.
    /// Per ADR-019, all errors return RFC 7807 ProblemDetails with stable error codes.
    /// </summary>
    /// <param name="errorCode">The OFFICE_XXX error code.</param>
    /// <param name="title">Short error title.</param>
    /// <param name="detail">Detailed error message.</param>
    /// <param name="correlationId">Correlation ID for tracing.</param>
    /// <returns>A ProblemDetails result.</returns>
    public static IResult OfficeValidationError(
        string errorCode,
        string title,
        string detail,
        string? correlationId = null)
    {
        return Results.Problem(
            type: $"https://spaarke.com/errors/office/{errorCode.ToLowerInvariant()}",
            title: title,
            detail: detail,
            statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = errorCode,
                ["correlationId"] = correlationId
            });
    }

    /// <summary>
    /// Creates an Office integration not found error response.
    /// </summary>
    public static IResult OfficeNotFound(
        string errorCode,
        string title,
        string detail,
        string? correlationId = null)
    {
        return Results.Problem(
            type: $"https://spaarke.com/errors/office/{errorCode.ToLowerInvariant()}",
            title: title,
            detail: detail,
            statusCode: StatusCodes.Status404NotFound,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = errorCode,
                ["correlationId"] = correlationId
            });
    }

    /// <summary>
    /// Creates an Office integration forbidden error response.
    /// </summary>
    public static IResult OfficeForbidden(
        string errorCode,
        string title,
        string detail,
        string? correlationId = null)
    {
        return Results.Problem(
            type: $"https://spaarke.com/errors/office/{errorCode.ToLowerInvariant()}",
            title: title,
            detail: detail,
            statusCode: StatusCodes.Status403Forbidden,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = errorCode,
                ["correlationId"] = correlationId
            });
    }

    /// <summary>
    /// Creates an Office integration service error response.
    /// </summary>
    public static IResult OfficeServiceError(
        string errorCode,
        string title,
        string detail,
        string? correlationId = null)
    {
        return Results.Problem(
            type: $"https://spaarke.com/errors/office/{errorCode.ToLowerInvariant()}",
            title: title,
            detail: detail,
            statusCode: StatusCodes.Status502BadGateway,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = errorCode,
                ["correlationId"] = correlationId
            });
    }

    /// <summary>
    /// OFFICE_003: Association required - User must select an association target.
    /// </summary>
    public static IResult OfficeAssociationRequired(string? correlationId = null)
    {
        return OfficeValidationError(
            "OFFICE_003",
            "Association Required",
            "A document must be associated with a Matter, Project, Invoice, Account, or Contact. Please select an association target.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_006: Invalid association target - The specified entity does not exist or is invalid.
    /// </summary>
    public static IResult OfficeInvalidAssociationTarget(string entityType, string? correlationId = null)
    {
        return OfficeValidationError(
            "OFFICE_006",
            "Invalid Association Target",
            $"The specified {entityType} does not exist or is not a valid association target.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_001: Invalid source type.
    /// </summary>
    public static IResult OfficeInvalidSourceType(string? correlationId = null)
    {
        return OfficeValidationError(
            "OFFICE_001",
            "Invalid Source Type",
            "The specified source type is not recognized. Valid values are: Email, Attachment, Document.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_002: Invalid association type.
    /// </summary>
    public static IResult OfficeInvalidAssociationType(IReadOnlyCollection<string> validTypes, string? correlationId = null)
    {
        return OfficeValidationError(
            "OFFICE_002",
            "Invalid Association Type",
            $"The specified association type is not recognized. Valid values are: {string.Join(", ", validTypes)}.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_023: an Office save or quick-create that names an invoice (ebilling-r1 task 096). Invoices are created and filed
    /// onto only by Submit Invoice; the answer carries no entity data and no input echo.
    /// </summary>
    public static IResult OfficeInvoiceTargetRetired(string? correlationId = null)
    {
        return OfficeValidationError(
            "OFFICE_023",
            "Invoice Target Not Supported",
            "A document or record cannot be saved or created onto an invoice from Office. Use Submit Invoice to submit an invoice, "
            + "and save the email or document to its matter, project or work assignment.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_004: Attachment too large.
    /// </summary>
    public static IResult OfficeAttachmentTooLarge(long maxSizeBytes, string? correlationId = null)
    {
        var maxSizeMb = maxSizeBytes / (1024 * 1024);
        return OfficeValidationError(
            "OFFICE_004",
            "Attachment Too Large",
            $"The attachment exceeds the maximum allowed size of {maxSizeMb}MB.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_005: Total size exceeded.
    /// </summary>
    public static IResult OfficeTotalSizeExceeded(long maxSizeBytes, string? correlationId = null)
    {
        var maxSizeMb = maxSizeBytes / (1024 * 1024);
        return OfficeValidationError(
            "OFFICE_005",
            "Total Size Exceeded",
            $"The total size of all attachments exceeds the maximum allowed size of {maxSizeMb}MB.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_007: Association target not found.
    /// </summary>
    public static IResult OfficeAssociationTargetNotFound(string entityType, Guid entityId, string? correlationId = null)
    {
        return OfficeNotFound(
            "OFFICE_007",
            "Association Target Not Found",
            $"The specified {entityType} with ID {entityId} was not found.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_008: Job not found.
    /// </summary>
    public static IResult OfficeJobNotFound(Guid jobId, string? correlationId = null)
    {
        return OfficeNotFound(
            "OFFICE_008",
            "Job Not Found",
            $"The processing job with ID {jobId} was not found or has expired.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_009: Access denied.
    /// </summary>
    public static IResult OfficeAccessDenied(string? correlationId = null)
    {
        return OfficeForbidden(
            "OFFICE_009",
            "Access Denied",
            "You do not have permission to perform this operation.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_012: SPE upload failed.
    /// </summary>
    public static IResult OfficeSpeUploadFailed(string? detail = null, string? correlationId = null)
    {
        return OfficeServiceError(
            "OFFICE_012",
            "SPE Upload Failed",
            detail ?? "Failed to upload file to SharePoint Embedded storage.",
            correlationId);
    }

    /// <summary>
    /// OFFICE_015: Rate limit exceeded.
    /// Returns 429 Too Many Requests with Retry-After information.
    /// </summary>
    /// <param name="limit">The rate limit that was exceeded.</param>
    /// <param name="retryAfterSeconds">Seconds until the client can retry.</param>
    /// <param name="correlationId">Correlation ID for tracing.</param>
    /// <returns>A ProblemDetails result with 429 status.</returns>
    public static IResult OfficeRateLimitExceeded(
        int limit,
        int retryAfterSeconds,
        string? correlationId = null)
    {
        return Results.Problem(
            type: "https://spaarke.com/errors/office/rate-limited",
            title: "Too Many Requests",
            detail: $"Rate limit exceeded. Maximum {limit} requests per minute allowed. Please retry after {retryAfterSeconds} seconds.",
            statusCode: StatusCodes.Status429TooManyRequests,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = "OFFICE_015",
                ["correlationId"] = correlationId,
                ["limit"] = limit,
                ["retryAfterSeconds"] = retryAfterSeconds
            });
    }

    #endregion
}
