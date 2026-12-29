using Spaarke.Core.Auth;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// unified-access-control-r2 task 188 round 3 slice B (security pass 1): THE external document narrowing on the
/// internal plane's document routes — every route behind <see cref="DocumentAuthorizationFilter"/>, the bulk download
/// (<see cref="BulkDownloadAuthorizationFilter"/>) and the two container list routes
/// (<c>DataverseDocumentsEndpoints.ListDocumentsAsync</c> / <c>ListContainerDocumentsAsync</c>). It runs AFTER the root
/// grants allowed (the routes' own authorization is unchanged) and can only remove documents.
/// </summary>
/// <remarks>
/// <para><b>Who is narrowed.</b> Every caller who is not a resolved INTERNAL systemuser
/// (the rule of <c>ExternalCallerCommunicationGuard.IsExternalCallerAsync</c>: flagged <c>sprk_isexternal</c>, unresolved,
/// or no principal). A lookup that FAILS counts as external, so the narrowing applies: a transient fault costs an internal user
/// only the documents it hides, never every request (the slice A rule). Internal systemusers are not narrowed and nothing is
/// read for them.</para>
/// <para><b>What decides.</b> The injected <see cref="InternalRouteDocumentNarrowing"/> (registered by
/// <c>AddExternalAccess</c>; the same app-only read and decision as <see cref="AppOnlyDocumentNarrowing"/>, logged as
/// <c>plane=internal-routes</c>): the documents are re-read BY ID under the BFF's app-only identity and decided by
/// <see cref="ExternalDocumentNarrowing"/>; nothing of the rule is copied here. ONE call per request, over every id the
/// request names. A document the narrowing does not return as visible is hidden (a fault hides every one).</para>
/// <para><b>Component Justification (CLAUDE.md §11).</b> (1) Existing — the externality rule
/// (<c>ExternalCallerCommunicationGuard.IsExternalCallerAsync</c>, applied over its own two resolvers, see
/// <see cref="IsExternalOrUnknownCallerAsync"/>) and the narrowing seam
/// (<see cref="ExternalDataService.ReadAndNarrowDocumentsAsync"/>, through <see cref="InternalRouteDocumentNarrowing"/>) are
/// reused as they are; <c>RetrievalAccessTrim</c> (slice A) applies the same two
/// privately to AI retrieval keys. (2) Extension — the three surfaces here are an endpoint filter, a bulk filter and two
/// route handlers with no common service to extend, so one static helper carries the fault policy once instead of four
/// times; no DI registration, no interface. (3) Cost of doing nothing — a systemuser flagged external with a share on a
/// matter downloads, previews, edits or lists the .eml of an internal-only email, its attachments, or a Restricted
/// document through the internal plane's document routes (security pass 1, slice B).</para>
/// <para>ADR-015: logs counts and reason codes only, never ids.</para>
/// </remarks>
internal static class InternalPlaneDocumentNarrowing
{
    /// <summary>
    /// The reason code a hidden document is refused with on a single-document route: the one
    /// <c>OperationAccessRule</c> gives a caller who lacks the operation's right, so a hidden document is indistinguishable
    /// from one the caller may not touch (no new status code, policy or reason).
    /// </summary>
    internal const string HiddenReasonCode = "sdap.access.deny.insufficient_rights";

    /// <summary>
    /// Which of <paramref name="documentIds"/> the request's caller may see. For an internal systemuser nothing is
    /// narrowed (<see cref="CallerDocumentVisibility.Narrowed"/> false, no read). For any other caller, one
    /// <see cref="InternalRouteDocumentNarrowing"/> call over the distinct GUID ids decides; an id that is not a GUID is not shown;
    /// a narrowing that faults shows none. An empty set makes no lookup and no read.
    /// </summary>
    /// <param name="httpContext">The request (its caller and its services).</param>
    /// <param name="documentIds">The document ids the request names (sprk_documentid values).</param>
    /// <param name="surface">A fixed label for the log line (no ids).</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="cancellationToken">
    /// What stops the lookup and the narrowing (GitHub #3699): a caller that bounds the call in time (the document search's
    /// request phase) passes its limit-linked token, so work abandoned at the limit stops; a caller that passes none gets the
    /// request's <see cref="HttpContext.RequestAborted"/>. Nullable, so an explicit <see cref="CancellationToken.None"/> is kept: a
    /// save past its point of no return must not end because the client went away.
    /// </param>
    /// <remarks>
    /// A caller whose externality could not be read (a failed lookup) is narrowed as external, exactly as before; the answer says
    /// so (<see cref="CallerDocumentVisibility.ExternalityUnknown"/>), so a caller that tells "hidden" from "could not check" can.
    /// Every other caller reads the same shown set.
    /// </remarks>
    internal static async Task<CallerDocumentVisibility> ForCallerAsync(
        HttpContext httpContext, IEnumerable<string?> documentIds, string surface, ILogger? logger,
        CancellationToken? cancellationToken = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(documentIds);
        var ct = cancellationToken ?? httpContext.RequestAborted;

        var asked = documentIds.ToList();
        if (asked.Count == 0)
        {
            return CallerDocumentVisibility.NotNarrowed;
        }

        // The classifier resolves the request's services before its first await (see there), so this call is the one place the
        // request scope is touched ahead of the limit.
        var externality = await ClassifyCallerAsync(httpContext, surface, logger, ct).ConfigureAwait(false);
        if (externality == CallerExternalityState.Internal)
        {
            return CallerDocumentVisibility.NotNarrowed;
        }

        var visibility = await NarrowForExternalCallerAsync(httpContext, asked, surface, logger, ct).ConfigureAwait(false);
        return externality == CallerExternalityState.Unknown ? visibility.WithExternalityUnknown() : visibility;
    }

    /// <summary>The rule name a document the narrowing hides is denied under (logs only; the reason code is
    /// <see cref="HiddenReasonCode"/>).</summary>
    internal const string HiddenRuleName = "ExternalDocumentNarrowing";

    /// <summary>
    /// Task 188 round 4b (F1-2): THE document-resource decision for every site outside
    /// <see cref="DocumentAuthorizationFilter"/>. The root-grant decision (<see cref="IAuthorizationService.AuthorizeAsync"/>,
    /// the caller's own rights for every id) and then ONE <see cref="ForCallerAsync"/> call over every id it
    /// allowed. The first id the root grants deny is returned as-is (the site's deny shape is unchanged); a document the
    /// narrowing hides (or a narrowing fault) answers a denial with <see cref="HiddenReasonCode"/> — the reason
    /// <c>OperationAccessRule</c> gives a caller without the operation's right — so a hidden document cannot be told from an
    /// unreadable one. Internal systemusers: no narrowing call and no app-only read. An empty list is allowed with no call.
    /// </summary>
    /// <remarks>Enforced by the ArchTest <c>EveryDocumentResourceGrant_GoesThroughTheNarrowingHelper</c>: a direct
    /// document-resource <c>AuthorizeAsync</c> or <c>AuthorizeManyAsync</c> anywhere else in the BFF fails it. #3730: with
    /// the production <see cref="AuthorizationService"/> the root grants are read as ONE batch
    /// (<see cref="AuthorizationService.AuthorizeManyAsync"/>); the answer is unchanged. On that path every id is read,
    /// decided and audit-logged, including the ids after the first deny (the per-id loop below stops at the first deny);
    /// the aggregate is the same either way: the first deny in input order, else the first allow.</remarks>
    internal static async Task<AuthorizationResult> AuthorizeDocumentsAsync(
        HttpContext httpContext,
        IAuthorizationService authorizationService,
        string userId,
        IReadOnlyCollection<Guid> documentIds,
        string operation,
        string? userAccessToken,
        string surface,
        ILogger? logger,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(authorizationService);
        ArgumentNullException.ThrowIfNull(documentIds);

        AuthorizationResult? allowed = null;
        if (authorizationService is AuthorizationService batch)
        {
            // #3730: ONE batch (one token exchange, one user lookup, the documents read at bounded concurrency), decided per
            // id by the same rules, in input order. The answer is the loop's below: the first deny in input order, else the
            // first allow. Every other IAuthorizationService (test doubles) keeps the loop.
            var results = await batch.AuthorizeManyAsync(
                userId, documentIds.Select(id => id.ToString()).ToList(), operation, userAccessToken,
                httpContext.TraceIdentifier, ct).ConfigureAwait(false);
            var decision = FirstDenyElseFirstAllow(results, documentIds.Count);
            if (decision is { IsAllowed: false })
            {
                return decision;
            }

            allowed = decision;
        }
        else
        {
            foreach (var documentId in documentIds)
            {
                var result = await authorizationService.AuthorizeAsync(new AuthorizationContext
                {
                    UserId = userId,
                    ResourceId = documentId.ToString(),
                    Operation = operation,
                    CorrelationId = httpContext.TraceIdentifier,
                    UserAccessToken = userAccessToken,
                }, ct).ConfigureAwait(false);
                if (!result.IsAllowed)
                {
                    return result;
                }

                allowed ??= result;
            }
        }

        if (allowed is null)
        {
            return new AuthorizationResult { IsAllowed = true, ReasonCode = "sdap.access.allow.no_documents", RuleName = HiddenRuleName };
        }

        var visibility = await ForCallerAsync(
            httpContext, documentIds.Select(id => (string?)id.ToString()), surface, logger, ct).ConfigureAwait(false);
        if (documentIds.All(id => visibility.IsShown(id.ToString())))
        {
            return allowed;
        }

        // The reason stays the hidden one for every reader; AnswerIncomplete says the narrowing or the caller lookup did not answer (#4489).
        return new AuthorizationResult
        {
            IsAllowed = false,
            ReasonCode = HiddenReasonCode,
            RuleName = HiddenRuleName,
            AnswerIncomplete = visibility.Faulted || visibility.ExternalityUnknown,
        };
    }

    /// <summary>
    /// The one answer for a batch of root-grant results (<see cref="AuthorizationService.AuthorizeManyAsync"/>), the same
    /// the per-id loop of <see cref="AuthorizeDocumentsAsync"/> gives: the first deny in input order, else the first allow;
    /// <see langword="null"/> when there are no results and none were expected. A batch that does not answer for every id
    /// (<paramref name="results"/> not <paramref name="expectedCount"/> long) is denied as a system failure: a partial answer
    /// is never an allow. The production batch answers once per id by construction, so that branch is reachable only from a
    /// test (mutation alert #1821).
    /// </summary>
    internal static AuthorizationResult? FirstDenyElseFirstAllow(IReadOnlyList<AuthorizationResult> results, int expectedCount)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (results.Count != expectedCount)
        {
            return new AuthorizationResult
            {
                IsAllowed = false,
                ReasonCode = AuthorizationResult.SystemFailureReasonCode,
                RuleName = "SystemError",
            };
        }

        AuthorizationResult? allowed = null;
        foreach (var result in results)
        {
            if (!result.IsAllowed)
            {
                return result;
            }

            allowed ??= result;
        }

        return allowed;
    }

    /// <summary>
    /// The narrowing step of <see cref="ForCallerAsync"/> for a caller ALREADY known not to be an internal systemuser
    /// (<see cref="IsExternalOrUnknownCallerAsync"/> answered true): one <see cref="InternalRouteDocumentNarrowing"/> call
    /// over the distinct GUID ids; a non-GUID id is not shown; a fault shows none. Task 188 round 4a: for a surface that
    /// must read the document ids app-only only after it knows the caller is narrowed (the analysis routes).
    /// </summary>
    internal static async Task<CallerDocumentVisibility> NarrowForExternalCallerAsync(
        HttpContext httpContext, IEnumerable<string?> documentIds, string surface, ILogger? logger,
        CancellationToken? cancellationToken = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(documentIds);
        var ct = cancellationToken ?? httpContext.RequestAborted;
        var asked = documentIds.ToList();

        var ids = new HashSet<Guid>();
        foreach (var raw in asked)
        {
            if (Guid.TryParse(raw, out var id) && id != Guid.Empty)
                ids.Add(id);
        }

        if (ids.Count == 0)
        {
            return CallerDocumentVisibility.Shows(new HashSet<Guid>());
        }

        DocumentNarrowingResult narrowing;
        try
        {
            // GitHub #3699: a narrowing whose token is already cancelled (the limit passed while the caller was classified) never
            // starts: no request service is touched and no app-only read is made after the limit.
            ct.ThrowIfCancellationRequested();
            var narrow = httpContext.RequestServices.GetRequiredService<InternalRouteDocumentNarrowing>();
            narrowing = await narrow(ids, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex,
                "[DOC-NARROWING] {Surface}: the external document narrowing failed for {Count} document(s); hiding all of "
                + "them (fail closed)",
                surface, ids.Count);
            return CallerDocumentVisibility.Unanswered;
        }

        if (narrowing.Faulted)
        {
            // The decision could not be made (its read failed): nothing is visible because nothing was answered (GitHub #3699).
            logger?.LogWarning(
                "[DOC-NARROWING] {Surface}: the external document narrowing could not read {Count} document(s); hiding all of "
                + "them (fail closed)",
                surface, ids.Count);
            return CallerDocumentVisibility.Unanswered;
        }

        var visible = ids.Where(narrowing.IsVisible).ToHashSet();
        if (visible.Count != ids.Count)
        {
            logger?.LogInformation(
                "[DOC-NARROWING] {Surface}: {Hidden} of {Count} document(s) hidden from a caller who is not an internal "
                + "systemuser ({Reasons})",
                surface, ids.Count - visible.Count, ids.Count, narrowing.HiddenSummary(ids));
        }

        return CallerDocumentVisibility.Shows(visible);
    }

    /// <summary>
    /// True unless the request's caller is a resolved INTERNAL systemuser: the externality rule of
    /// <c>ExternalCallerCommunicationGuard.IsExternalCallerAsync</c> (flagged <c>sprk_isexternal</c>, unresolved, or no
    /// principal is external), taken from <see cref="CallerExternality.ClassifyCallerAsync"/>, the one definition of it. Under
    /// this helper's fault policy that definition's "lookup-failed throws" and "unresolved is external" give the same
    /// answer, so a lookup that fails (an unresolved <c>lookup-failed</c>, a throw, or a resolver that cannot be resolved)
    /// counts as external and the narrowing applies.
    /// </summary>
    /// <param name="httpContext">The request (its caller and its services).</param>
    /// <param name="surface">A fixed label for the log line (no ids).</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="ct">The caller's cancellation, which propagates.</param>
    /// <param name="withheld">What a fault withholds, for the log line: the default is the documents the narrowing hides; a surface
    /// that asks for another reason (the creator names of a search, GitHub #3677) names what it withholds instead.</param>
    internal static async Task<bool> IsExternalOrUnknownCallerAsync(
        HttpContext httpContext, string surface, ILogger? logger, CancellationToken ct, string withheld = DefaultWithheld) =>
        await ClassifyCallerAsync(httpContext, surface, logger, ct, withheld).ConfigureAwait(false) != CallerExternalityState.Internal;

    /// <summary>
    /// <see cref="IsExternalOrUnknownCallerAsync"/>'s answer with the third case kept apart (GitHub #3699): the caller is
    /// <see cref="CallerExternalityState.Internal"/>, <see cref="CallerExternalityState.External"/> (flagged, or no active
    /// systemuser: a real answer), or <see cref="CallerExternalityState.Unknown"/> because the lookup could not run (a throw, an
    /// unresolved <see cref="CallerExternality.LookupFailedReason"/>, or a resolver the request cannot provide). The narrowing
    /// applies to both of the last two, so nothing a failed lookup could have shown is served; only a caller that reports
    /// "could not check" separately from "hidden" reads the difference.
    /// </summary>
    /// <remarks>Both resolvers and the principal are taken from the request before the first await, so a lookup abandoned at a
    /// time limit never reaches back into a request scope that may have ended. The rule itself is
    /// <see cref="CallerExternality.ClassifyCallerAsync"/>; a throw from it (a failed lookup, a resolver fault) is
    /// <see cref="CallerExternalityState.Unknown"/> here. The narrowing sits outside the AI namespace but may use
    /// <c>Services.Ai.Context</c>: ArchTest D-66 forbids only <c>Services.Ai.Handlers.Dataverse</c> from non-AI code.</remarks>
    internal static async Task<CallerExternalityState> ClassifyCallerAsync(
        HttpContext httpContext, string surface, ILogger? logger, CancellationToken ct, string withheld = DefaultWithheld)
    {
        Task<CallerExternalityVerdict> classifying;
        try
        {
            var services = httpContext.RequestServices;
            var callers = services.GetRequiredService<ICallerSystemUserResolver>();
            var identities = services.GetRequiredService<ISystemUserIdentityResolver>();
            classifying = CallerExternality.ClassifyCallerAsync(httpContext.User, callers, identities, ct);
        }
        catch (Exception ex)
        {
            LogExternalityUnknown(logger, ex, surface, withheld);
            return CallerExternalityState.Unknown;
        }

        try
        {
            var verdict = await classifying.ConfigureAwait(false);
            return verdict.IsExternal ? CallerExternalityState.External : CallerExternalityState.Internal;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogExternalityUnknown(logger, ex, surface, withheld);
            return CallerExternalityState.Unknown;
        }
    }

    /// <summary>What a fault of <see cref="IsExternalOrUnknownCallerAsync"/> withholds when the surface does not say.</summary>
    private const string DefaultWithheld = "documents the external narrowing hides";

    private static void LogExternalityUnknown(ILogger? logger, Exception? ex, string surface, string withheld) =>
        logger?.LogWarning(ex,
            "[DOC-NARROWING] {Surface}: the caller's external flag could not be read; treating the caller as external "
            + "(fail closed: only {Withheld} are withheld)",
            surface, withheld);
}

/// <summary>Whether a request's caller is an internal systemuser, as far as it could be read. See <see cref="InternalPlaneDocumentNarrowing.ClassifyCallerAsync"/>.</summary>
internal enum CallerExternalityState
{
    /// <summary>A resolved systemuser, not flagged external: not narrowed.</summary>
    Internal = 0,

    /// <summary>Flagged external, or no active systemuser row (including no principal): narrowed. A real answer.</summary>
    External = 1,

    /// <summary>The lookup could not run: narrowed (fail closed), but nothing is known about the caller.</summary>
    Unknown = 2,
}

/// <summary>
/// The answer of <see cref="InternalPlaneDocumentNarrowing.ForCallerAsync"/>: either not narrowed (an internal systemuser),
/// or the set of document ids the narrowing shows.
/// </summary>
internal sealed class CallerDocumentVisibility
{
    private readonly IReadOnlySet<Guid> _visible;

    private CallerDocumentVisibility(bool narrowed, IReadOnlySet<Guid> visible)
    {
        Narrowed = narrowed;
        _visible = visible;
    }

    /// <summary>An internal systemuser: every document the root grants allow is shown.</summary>
    internal static CallerDocumentVisibility NotNarrowed { get; } = new(false, new HashSet<Guid>());

    /// <summary>A narrowed caller: only <paramref name="visible"/> is shown.</summary>
    internal static CallerDocumentVisibility Shows(IReadOnlySet<Guid> visible) => new(true, visible);

    /// <summary>
    /// The narrowing could not decide (it faulted): a narrowed caller who is shown nothing, marked <see cref="Faulted"/> so a caller
    /// that tells "hidden" from "could not check" can (GitHub #3699). Every other caller treats it as the empty set it always was.
    /// </summary>
    internal static CallerDocumentVisibility Unanswered { get; } = new(true, new HashSet<Guid>()) { Faulted = true };

    /// <summary>True when the narrowing could not decide, so nothing is shown because nothing was answered.</summary>
    internal bool Faulted { get; private init; }

    /// <summary>
    /// True when the caller's externality could not be read, so the external narrowing was applied as the fail-closed default
    /// (GitHub #3699). A document it hid might have been shown to an internal caller: the hiding is "could not check", not an
    /// answer about the caller. What is shown is unchanged by this flag.
    /// </summary>
    internal bool ExternalityUnknown { get; private init; }

    /// <summary>This answer, marked <see cref="ExternalityUnknown"/>.</summary>
    internal CallerDocumentVisibility WithExternalityUnknown() =>
        new(Narrowed, _visible) { Faulted = Faulted, ExternalityUnknown = true };

    /// <summary>True when the narrowing applied to this caller.</summary>
    internal bool Narrowed { get; }

    /// <summary>
    /// Whether the document <paramref name="documentId"/> is shown: always when not narrowed; otherwise only a GUID id the
    /// narrowing returned as visible.
    /// </summary>
    internal bool IsShown(string? documentId) =>
        !Narrowed || (Guid.TryParse(documentId, out var id) && _visible.Contains(id));
}
