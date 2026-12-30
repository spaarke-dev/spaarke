using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;

namespace Spaarke.Core.Auth;

/// <summary>
/// Evaluates authorization requests against an ordered chain of IAuthorizationRule policies.
/// Queries user access data from Dataverse via IAccessDataSource.
/// Implements comprehensive audit logging for security compliance.
/// </summary>
public class AuthorizationService : IAuthorizationService
{
    private readonly IAccessDataSource _accessDataSource;
    private readonly IEnumerable<IAuthorizationRule> _rules;
    private readonly ILogger<AuthorizationService> _logger;

    public AuthorizationService(
        IAccessDataSource accessDataSource,
        IEnumerable<IAuthorizationRule> rules,
        ILogger<AuthorizationService> logger)
    {
        _accessDataSource = accessDataSource ?? throw new ArgumentNullException(nameof(accessDataSource));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<AuthorizationResult> AuthorizeAsync(AuthorizationContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        using var activity = StartCheckActivity(context);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            _logger.LogDebug("Evaluating authorization for user {UserId} on resource {ResourceId} operation {Operation}",
                context.UserId, context.ResourceId, context.Operation);

            // FAIL CLOSED (task 004 / FR-02, finding A-2): a caller-scoped evaluation with no caller
            // token must DENY. It must never degrade to app-only evaluation, because app-only always
            // answers "yes" on the SPA/Teams surface (reads are app-only there, so Dataverse row-level
            // security is inert) — which is precisely the disclosure A-2 describes.
            //
            // Every consumer of this service runs inside an HTTP request (all six call-sites verified
            // 2026-08-21: notes/task-004-callsite-classification.md — there are ZERO app-only
            // consumers), so an absent token here means the credential could not be read, not that
            // app-only was intended. Denying is correct in both readings.
            if (string.IsNullOrWhiteSpace(context.UserAccessToken))
            {
                return DenyNoCallerToken(context, activity, stopwatch);
            }

            // Evaluate AS THE CALLER. Routed through GetCallerAccessAsync so that this service reads the access data
            // source only through its snapshot members — see that method's remarks.
            var accessSnapshot = await GetCallerAccessAsync(
                context.UserId,
                context.ResourceId,
                context.UserAccessToken,
                ct);

            return await DecideAsync(context, accessSnapshot, activity, stopwatch, ct);
        }
        catch (Exception ex)
        {
            return DenySystemError(context, activity, stopwatch, ex);
        }
    }

    /// <summary>
    /// <see cref="AuthorizeAsync"/> for SEVERAL documents of ONE caller and ONE operation (#3730): one result per id, IN
    /// INPUT ORDER, each the result <see cref="AuthorizeAsync"/> gives for a context with that id.
    /// </summary>
    /// <param name="userId">The caller's Entra object id (<c>oid</c>).</param>
    /// <param name="resourceIds">The document ids, in the order the caller will read the results.</param>
    /// <param name="operation">The operation each id is decided for.</param>
    /// <param name="userAccessToken">The caller's bearer token; absent denies every id, as for <see cref="AuthorizeAsync"/>.</param>
    /// <param name="correlationId">The correlation id each context carries.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// <para><b>Same rules, same answers.</b> The snapshots come from ONE batch read of the data source (one token
    /// exchange and one user lookup, the documents read at bounded concurrency in the data source); each id is then decided
    /// by <see cref="DecideAsync"/>, the step <see cref="AuthorizeAsync"/> uses, one id at a time. Nothing here runs a rule
    /// concurrently.</para>
    /// <para><b>Fail closed, per id and for the set.</b> No caller token: every id is denied with
    /// <c>sdap.access.deny.no_caller_token</c>. A blank id is denied with
    /// <see cref="AuthorizationResult.SystemFailureReasonCode"/>, as <see cref="AuthorizeAsync"/> denies it; so is a rule
    /// that throws, for its own id. A faulted snapshot carries <see cref="AccessRights.None"/>, which the rules deny. If
    /// the batch read itself throws, every id is decided by <see cref="AuthorizeAsync"/> on its own read (the pre-#3730
    /// path), so only the ids whose own read fails become system-failure denies; if the caller cancelled, every id is a
    /// system-failure deny (<see cref="AuthorizeAsync"/> also turns cancellation into a deny). A source with no batch read
    /// (it answers <see langword="null"/>) is asked per id through <see cref="AuthorizeAsync"/>: one read per id, as before
    /// #3730, and an exception that escapes <see cref="AuthorizeAsync"/> escapes here without a second read. No partial
    /// answer is ever an allow: the result has exactly one entry per id.</para>
    /// <para><b>Every id is read, decided and audit-logged, even after a deny (#3730 review pass 2, K2).</b> Unlike a
    /// per-id loop that stops at the first deny, this method reads the whole set in one batch and runs the rule chain for
    /// every id, so each id gets its own GRANTED / DENIED / ERROR audit line (and its own activity), including the ids after
    /// the first deny. Callers that need one answer for the set keep the aggregate unchanged: the first deny in input
    /// order, else the first allow (<c>InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync</c>). Only the audit
    /// volume differs from the loop, never a decision.</para>
    /// <para>Not on <see cref="IAuthorizationService"/>: a test double of that interface would not run a default member,
    /// and the one BFF consumer (<c>InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync</c>) keeps the per-id loop for
    /// any other implementation.</para>
    /// </remarks>
    public async Task<IReadOnlyList<AuthorizationResult>> AuthorizeManyAsync(
        string userId,
        IReadOnlyList<string> resourceIds,
        string operation,
        string? userAccessToken,
        string? correlationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(resourceIds);

        var contexts = resourceIds.Select(resourceId => new AuthorizationContext
        {
            UserId = userId,
            ResourceId = resourceId,
            Operation = operation,
            CorrelationId = correlationId,
            UserAccessToken = userAccessToken,
        }).ToList();

        var results = new AuthorizationResult[contexts.Count];
        if (results.Length == 0)
        {
            return results;
        }

        // One stopwatch per id, all started now: each measures the time until ITS decision (the helpers stop it).
        var stopwatches = contexts.Select(_ => Stopwatch.StartNew()).ToArray();

        if (string.IsNullOrWhiteSpace(userAccessToken))
        {
            for (var i = 0; i < results.Length; i++)
            {
                using var activity = StartCheckActivity(contexts[i]);
                results[i] = DenyNoCallerToken(contexts[i], activity, stopwatches[i]);
            }

            return results;
        }

        // A blank id is what makes GetCallerAccessAsync throw for that one context; deny it the way AuthorizeAsync does
        // and read the rest.
        var readable = Enumerable.Range(0, contexts.Count)
            .Where(i => !string.IsNullOrWhiteSpace(resourceIds[i]))
            .ToList();
        foreach (var blank in Enumerable.Range(0, contexts.Count).Except(readable))
        {
            using var activity = StartCheckActivity(contexts[blank]);
            results[blank] = DenySystemError(
                contexts[blank], activity, stopwatches[blank], new ArgumentException("The resource id is blank.", nameof(resourceIds)));
        }

        IReadOnlyList<AccessSnapshot>? snapshots = null;
        Exception? readFault = null;
        var noBatch = false;
        try
        {
            snapshots = await AccessDataSourceBatch.ReadBatchAsync(
                _accessDataSource, userId, readable.Select(i => resourceIds[i]).ToList(), userAccessToken, ct);
            noBatch = snapshots is null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // A read fault the batch cannot pin to one id (a source that throws instead of answering faulted): decide every
            // id exactly as AuthorizeAsync does, one at a time — the pre-#3730 path — so only the ids whose OWN read fails
            // are denied as a system failure and the first deny in input order is the one the per-id loop gave.
            _logger.LogWarning(ex,
                "AUTHORIZATION batch read failed for user {UserId} on {Count} document(s); deciding each document on its own " +
                "read (fail closed per document)", userId, readable.Count);
            foreach (var index in readable)
            {
                results[index] = await AuthorizeAsync(contexts[index], ct);
            }

            return results;
        }
        catch (Exception ex)
        {
            // The caller cancelled: AuthorizeAsync turns that into a system-failure deny, so every id gets one.
            readFault = ex;
        }

        if (noBatch)
        {
            // The source has no batch read: decide each id exactly as AuthorizeAsync does — one read per id, an exception
            // from that read a system-failure deny for that id only (the pre-#3730 path). Outside the try above, so an
            // exception escaping AuthorizeAsync escapes here too and is never answered by a second read.
            foreach (var index in readable)
            {
                results[index] = await AuthorizeAsync(contexts[index], ct);
            }

            return results;
        }

        for (var j = 0; j < readable.Count; j++)
        {
            var index = readable[j];
            using var activity = StartCheckActivity(contexts[index]);
            try
            {
                results[index] = snapshots is not null && j < snapshots.Count && snapshots[j] is { } snapshot
                    ? await DecideAsync(contexts[index], snapshot, activity, stopwatches[index], ct)
                    : DenySystemError(contexts[index], activity, stopwatches[index],
                        readFault ?? new InvalidOperationException("The access data source returned no snapshot for this id."));
            }
            catch (Exception ex)
            {
                results[index] = DenySystemError(contexts[index], activity, stopwatches[index], ex);
            }
        }

        return results;
    }

    private static Activity StartCheckActivity(AuthorizationContext context)
    {
        var activity = new Activity("AuthorizationCheck").Start();
        activity.SetTag("userId", context.UserId);
        activity.SetTag("resourceId", context.ResourceId);
        activity.SetTag("operation", context.Operation);
        activity.SetTag("correlationId", context.CorrelationId);
        return activity;
    }

    private AuthorizationResult DenyNoCallerToken(AuthorizationContext context, Activity activity, Stopwatch stopwatch)
    {
        stopwatch.Stop();
        activity.SetTag("result", "Deny");
        activity.SetTag("reason", "no_caller_token");

        _logger.LogWarning(
            "AUTHORIZATION DENIED (no caller token): User {UserId} on {ResourceId} operation " +
            "{Operation} — a caller-scoped evaluation requires the caller's bearer token; " +
            "refusing to fall back to app-only evaluation (fail closed). Duration: {DurationMs}ms",
            context.UserId, context.ResourceId, context.Operation, stopwatch.ElapsedMilliseconds);

        return new AuthorizationResult
        {
            IsAllowed = false,
            ReasonCode = "sdap.access.deny.no_caller_token",
            RuleName = nameof(AuthorizationService)
        };
    }

    /// <summary>
    /// The rule chain over one context and its snapshot: the first rule that decides wins; none deciding denies. The ONE
    /// decision step of <see cref="AuthorizeAsync"/> and <see cref="AuthorizeManyAsync"/>.
    /// </summary>
    private async Task<AuthorizationResult> DecideAsync(
        AuthorizationContext context, AccessSnapshot accessSnapshot, Activity activity, Stopwatch stopwatch, CancellationToken ct)
    {
        activity.SetTag("accessRights", accessSnapshot.AccessRights.ToString());

        // Evaluate rules in order
        foreach (var rule in _rules)
        {
            var result = await rule.EvaluateAsync(context, accessSnapshot, ct);
            if (result.Decision != AuthorizationDecision.Continue)
            {
                stopwatch.Stop();
                activity.SetTag("result", result.Decision.ToString());
                activity.SetTag("ruleName", rule.GetType().Name);
                activity.SetTag("durationMs", stopwatch.ElapsedMilliseconds);

                var authResult = new AuthorizationResult
                {
                    IsAllowed = result.Decision == AuthorizationDecision.Allow,
                    ReasonCode = result.ReasonCode,
                    RuleName = rule.GetType().Name,
                    AnswerIncomplete = accessSnapshot.Faulted
                };

                // Audit log
                if (authResult.IsAllowed)
                {
                    _logger.LogInformation(
                        "AUTHORIZATION GRANTED: User {UserId} granted {Operation} on {ResourceId} by {RuleName} - Reason: {Reason} (AccessRights: {AccessRights}, Duration: {DurationMs}ms)",
                        context.UserId, context.Operation, context.ResourceId, authResult.RuleName, authResult.ReasonCode, accessSnapshot.AccessRights, stopwatch.ElapsedMilliseconds);
                }
                else
                {
                    _logger.LogWarning(
                        "AUTHORIZATION DENIED: User {UserId} denied {Operation} on {ResourceId} by {RuleName} - Reason: {Reason} (AccessRights: {AccessRights}, Duration: {DurationMs}ms)",
                        context.UserId, context.Operation, context.ResourceId, authResult.RuleName, authResult.ReasonCode, accessSnapshot.AccessRights, stopwatch.ElapsedMilliseconds);
                }

                return authResult;
            }
        }

        // No rule made a decision - default deny (fail-closed)
        stopwatch.Stop();
        activity.SetTag("result", "DefaultDeny");
        activity.SetTag("durationMs", stopwatch.ElapsedMilliseconds);

        _logger.LogWarning(
            "AUTHORIZATION DENIED: No rule made a decision for user {UserId} on resource {ResourceId} operation {Operation} - Defaulting to DENY (Duration: {DurationMs}ms)",
            context.UserId, context.ResourceId, context.Operation, stopwatch.ElapsedMilliseconds);

        return new AuthorizationResult
        {
            IsAllowed = false,
            ReasonCode = "sdap.access.deny.no_rule",
            RuleName = "DefaultDeny",
            AnswerIncomplete = accessSnapshot.Faulted
        };
    }

    private AuthorizationResult DenySystemError(AuthorizationContext context, Activity activity, Stopwatch stopwatch, Exception ex)
    {
        stopwatch.Stop();
        activity.SetTag("result", "Error");
        activity.SetTag("durationMs", stopwatch.ElapsedMilliseconds);

        _logger.LogError(
            exception: ex,
            message: "AUTHORIZATION ERROR: Failed to evaluate authorization for user {UserId} on resource {ResourceId} operation {Operation} - Fail-closed: DENY (Duration: {DurationMs}ms)",
            context.UserId, context.ResourceId, context.Operation, stopwatch.ElapsedMilliseconds);

        // Fail-closed: Deny on errors
        return new AuthorizationResult
        {
            IsAllowed = false,
            ReasonCode = AuthorizationResult.SystemFailureReasonCode,
            RuleName = "SystemError"
        };
    }

    /// <summary>
    /// Resolves the CALLER-scoped access snapshot for one resource — "what rights does THIS CALLER
    /// hold on this record?" — without deciding any single operation.
    /// </summary>
    /// <param name="userId">The caller's Entra object id (<c>oid</c>).</param>
    /// <param name="resourceId">The record being asked about.</param>
    /// <param name="userAccessToken">
    /// The caller's bearer token. Deliberately has <b>no default value</b> — see the remarks.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// The caller's snapshot, or a snapshot carrying <see cref="AccessRights.None"/> when no caller
    /// token is available. Never an app-only snapshot.
    /// </returns>
    /// <remarks>
    /// <para><b>Why this exists.</b> <see cref="AuthorizeAsync"/> answers "may this caller do X?" and
    /// returns a boolean. Capability/affordance consumers need the other question — the rights
    /// themselves — so they can project many operations from ONE snapshot. Before
    /// unified-access-control-r2 task 006, the only way to ask that was to call
    /// <see cref="IAccessDataSource.GetUserAccessAsync"/> directly, and
    /// <c>Api/PermissionsEndpoints.cs</c> did exactly that with <c>userAccessToken: null</c> — reporting
    /// what the APPLICATION could do to any authenticated caller (finding A-4, spec FR-05).</para>
    ///
    /// <para><b>Why the token parameter has no default.</b> The A-4 defect was not a missing null check;
    /// it was the <c>= null</c> <i>default</i> on <see cref="IAccessDataSource.GetUserAccessAsync"/>,
    /// which let a new direct caller inherit app-only evaluation by simply not thinking about it. A
    /// mandatory positional parameter cannot be called without stating intent — the same forcing
    /// function task 004 applied to <see cref="AuthorizationContext.UserAccessToken"/> via
    /// <c>required</c>, in the shape available to a method signature.</para>
    ///
    /// <para><b>Single source of truth.</b> The document snapshot is read from <see cref="IAccessDataSource"/> in
    /// exactly THREE places, each of which repeats the no-token deny before it reads: here (one id), its batch sibling
    /// <see cref="GetCallerAccessManyAsync"/> (#3730, through <see cref="AccessDataSourceBatch.ReadAsync"/>), and
    /// <see cref="AuthorizeManyAsync"/>, which reads <c>_accessDataSource</c> DIRECTLY through
    /// <see cref="AccessDataSourceBatch.ReadBatchAsync"/> (it needs the "no batch read" answer, which
    /// <see cref="GetCallerAccessManyAsync"/> hides by falling back per id) and denies every id with
    /// <c>sdap.access.deny.no_caller_token</c> before reading. <see cref="AuthorizeAsync"/> routes through this method,
    /// as do <see cref="AuthorizeManyAsync"/>'s per-id fallbacks. All three hand the data source the same caller token
    /// and receive the same snapshot type, so "capabilities derive from the same snapshot as enforcement" (FR-05
    /// acceptance) stays verifiable by grepping for <c>_accessDataSource</c> (the fourth hit,
    /// <see cref="GetCallerRecordAccessAsync"/>, is the record-scoped read, which has its own no-token deny) rather than
    /// something a reviewer has to take on trust.</para>
    ///
    /// <para><b>Fail closed.</b> An absent token yields <see cref="AccessRights.None"/> and the data
    /// source is not consulted at all. Passing the null through would be strictly worse than denying:
    /// on the SPA/Teams surface reads are app-only, so Dataverse row-level security is inert and
    /// app-only answers "yes" — which is precisely the disclosure this method exists to prevent.</para>
    /// </remarks>
    public async Task<AccessSnapshot> GetCallerAccessAsync(
        string userId,
        string resourceId,
        string? userAccessToken,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId, nameof(resourceId));

        if (string.IsNullOrWhiteSpace(userAccessToken))
        {
            _logger.LogWarning(
                "ACCESS SNAPSHOT DENIED (no caller token): User {UserId} on {ResourceId} — a " +
                "caller-scoped snapshot requires the caller's bearer token; refusing to fall back to " +
                "app-only evaluation (fail closed). Returning AccessRights.None.",
                userId, resourceId);

            return new AccessSnapshot
            {
                UserId = userId,
                ResourceId = resourceId,
                AccessRights = AccessRights.None
            };
        }

        // Forward the caller's token so DataverseAccessDataSource takes its OBO path (the token-present branch of
        // DataverseAccessDataSource.GetUserAccessAsync) and queries Dataverse AS THE USER rather than as the app.
        return await _accessDataSource.GetUserAccessAsync(userId, resourceId, userAccessToken, ct);
    }

    /// <summary>
    /// <see cref="GetCallerAccessAsync"/> for SEVERAL documents (#3730): one snapshot per id, IN INPUT ORDER, each the
    /// snapshot <see cref="GetCallerAccessAsync"/> gives for that id.
    /// </summary>
    /// <param name="userId">The caller's Entra object id (<c>oid</c>).</param>
    /// <param name="resourceIds">The documents being asked about. Each must be non-blank.</param>
    /// <param name="userAccessToken">The caller's bearer token. No default, for the reason given on <see cref="GetCallerAccessAsync"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="onAnswered">
    /// Optional (GitHub #3699): called with <c>(index, snapshot)</c> as each document's answer is known, so a caller that stops
    /// waiting (a time limit) keeps what had arrived. May be called from several threads; see
    /// <see cref="AccessDataSourceBatch.ReadAsync"/>. Not called for the no-token denial.
    /// </param>
    /// <remarks>
    /// Same rules as <see cref="GetCallerAccessAsync"/>: an absent token yields <see cref="AccessRights.None"/> for every id
    /// and the data source is not consulted. With a token, ONE <see cref="IAccessDataSource.GetUserAccessManyAsync"/>
    /// through <see cref="AccessDataSourceBatch.ReadAsync"/> (one token exchange and one user lookup; a source with no
    /// complete batch reply is asked per id). Exceptions and caller cancellation propagate, as from the single read.
    /// </remarks>
    public async Task<IReadOnlyList<AccessSnapshot>> GetCallerAccessManyAsync(
        string userId,
        IReadOnlyList<string> resourceIds,
        string? userAccessToken,
        CancellationToken ct = default,
        Action<int, AccessSnapshot>? onAnswered = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));
        ArgumentNullException.ThrowIfNull(resourceIds);
        foreach (var resourceId in resourceIds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(resourceId, nameof(resourceIds));
        }

        if (string.IsNullOrWhiteSpace(userAccessToken))
        {
            _logger.LogWarning(
                "ACCESS SNAPSHOT DENIED (no caller token): User {UserId} on {Count} document(s) — a " +
                "caller-scoped snapshot requires the caller's bearer token; refusing to fall back to " +
                "app-only evaluation (fail closed). Returning AccessRights.None.",
                userId, resourceIds.Count);

            return resourceIds
                .Select(resourceId => new AccessSnapshot
                {
                    UserId = userId,
                    ResourceId = resourceId,
                    AccessRights = AccessRights.None
                })
                .ToArray();
        }

        return await AccessDataSourceBatch.ReadAsync(_accessDataSource, userId, resourceIds, userAccessToken, ct, onAnswered);
    }

    /// <summary>
    /// Resolves the caller's rights on a record of an ARBITRARY entity type — the sibling of
    /// <see cref="GetCallerAccessAsync"/>, which is document-only.
    /// </summary>
    /// <param name="userId">The caller's Entra object id (<c>oid</c>).</param>
    /// <param name="entitySetName">
    /// The Dataverse entity SET (plural) name of the target — e.g. <c>sprk_matters</c>. Callers pass a
    /// value from an explicit allow-list; nothing here pluralizes or guesses a logical name.
    /// </param>
    /// <param name="recordId">The target record's id.</param>
    /// <param name="userAccessToken">
    /// The caller's bearer token. No default, for the same forcing-function reason as
    /// <see cref="GetCallerAccessAsync"/>: app-only evaluation must be an explicit, reviewable choice
    /// at the call site rather than something a new caller inherits by omission (finding A-4).
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// <para><b>Why (unified-access-control-r2 task 070).</b> <see cref="GetCallerAccessAsync"/> resolves
    /// through a Dataverse call whose target is hard-coded to <c>sprk_documents</c>, so it cannot answer
    /// "may this caller read this <i>matter</i>?". <c>POST /api/ai/search</c> with <c>scope=entity</c>
    /// must answer exactly that before returning a matter's documents — that check is what makes
    /// "access flows from the parent" an enforced property rather than a stated intention.</para>
    ///
    /// <para><b>Not a second policy.</b> Same authority, same evaluation-as-the-caller, wider reach.
    /// Fail-closed behaviour is identical: an absent token yields <see cref="AccessRights.None"/> and
    /// the data source is never consulted app-only.</para>
    /// </remarks>
    public async Task<AccessSnapshot> GetCallerRecordAccessAsync(
        string userId,
        string entitySetName,
        Guid recordId,
        string? userAccessToken,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(entitySetName, nameof(entitySetName));

        if (string.IsNullOrWhiteSpace(userAccessToken))
        {
            _logger.LogWarning(
                "RECORD ACCESS DENIED (no caller token): User {UserId} on {EntitySet}({RecordId}) — a " +
                "caller-scoped snapshot requires the caller's bearer token; refusing to fall back to " +
                "app-only evaluation (fail closed). Returning AccessRights.None.",
                userId, entitySetName, recordId);

            return new AccessSnapshot
            {
                UserId = userId,
                ResourceId = recordId.ToString(),
                AccessRights = AccessRights.None
            };
        }

        return await _accessDataSource.GetRecordAccessAsync(
            userId, entitySetName, recordId, userAccessToken, ct);
    }
}

public class AuthorizationContext
{
    public required string UserId { get; init; }
    public required string ResourceId { get; init; }
    public required string Operation { get; init; }
    public string? CorrelationId { get; init; }

    /// <summary>
    /// The caller's bearer token, forwarded to <see cref="IAccessDataSource"/> so access is evaluated
    /// AS THE CALLER (OBO) rather than as the application. <c>null</c> selects app-only evaluation and
    /// is <b>denied</b> by <see cref="AuthorizationService"/> — see the remarks.
    /// </summary>
    /// <remarks>
    /// unified-access-control-r2 task 004 (FR-02, finding A-2). Before this, AuthorizationService
    /// hard-coded <c>userAccessToken: null</c>, so every "user permission check" actually answered
    /// *can the application see this record* — which on the SPA/Teams surface is always yes, because
    /// reads there are app-only and Dataverse row-level security is inert. The check was structurally
    /// incapable of isolating one caller from another.
    ///
    /// <para><b>Why this lives on the context rather than being injected.</b> The token originates in
    /// <c>HttpContext</c>, which lives in the BFF; <c>Spaarke.Core</c> has no ASP.NET Core dependency
    /// (see Spaarke.Core.csproj — Extensions.Abstractions only) and must not acquire one, both for
    /// layering and because <c>LayerDependencyTests</c> guards that boundary. Injecting
    /// <c>IHttpContextAccessor</c> here would add a web dependency to a non-web library; adding a
    /// second authorization service would violate ADR-010. Carrying the token on the existing context
    /// object extends the existing seam, which is what ADR-010 asks for.</para>
    ///
    /// <para><b>Why <c>required</c> on a nullable property.</b> It is deliberately not optional-with-
    /// a-default. <c>required</c> forces every construction site to state its intent, so app-only
    /// evaluation becomes a visible, reviewable <c>UserAccessToken = null</c> at the call-site rather
    /// than a silent omission — which is exactly how A-2 survived as long as it did. A future
    /// background caller that genuinely needs app-only evaluation writes that null explicitly and
    /// gets caught in review, instead of inheriting it by forgetting.</para>
    /// </remarks>
    public required string? UserAccessToken { get; init; }
}

public class AuthorizationResult
{
    /// <summary>
    /// The reason code of a fail-closed refusal caused by a FAULT in the access source (the evaluation threw), as opposed
    /// to a decision. Callers that must tell an outage from a refusal compare against this.
    /// </summary>
    public const string SystemFailureReasonCode = "sdap.access.error.system_failure";

    public required bool IsAllowed { get; init; }
    public required string ReasonCode { get; init; }
    public required string RuleName { get; init; }

    /// <summary>
    /// True for a deny decided on an answer Dataverse did not complete (<see cref="AccessSnapshot.Faulted"/>, or a document narrowing
    /// that could not be read; #4489): the
    /// <see cref="ReasonCode"/> is the rule's, but a missing right was not established. Default false, and false on every allow
    /// whatever was set: it only explains a deny and never decides anything.
    /// </summary>
    public bool AnswerIncomplete
    {
        get => _answerIncomplete && !IsAllowed;
        init => _answerIncomplete = value;
    }

    private readonly bool _answerIncomplete;
}
