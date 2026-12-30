// specialist-legal-agents-contracts-r2 task 012 (FR-05, FR-06, FR-13; assumption Q12).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: PlaybookRunRecordStore (the one writer of sprk_playbookrun, reuse-scan plan check) and TrackingTokenSigner (a signed
//     token). Nothing issues an id a reply can be checked against, and nothing ties a gated side effect to a written run row.
//   Extension: the row is written and read only through PlaybookRunRecordStore (three read methods and seven optional columns were added
//     there); this type only derives the ids from the run id, checks presented ids by lookup, and orders "write the row, then run the
//     side effect". No signer: the spec asks for a lookup check, and a lookup is possible (spec section 11 table).
//   Cost of doing nothing: a reply could not be proven to be a Spaarke review (FR-06, FR-13), and a gated side effect could run with
//     no run row (Q12).
//
// Placement Justification (.claude/constraints/bff-extensions.md): in the BFF; it applies caller identity and the gate order on the
// review request's own path (D-A7). No background work, no package.

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.PlaybookRuns;

/// <summary>What a review run starts with. The service makes the run id; nothing here comes from the client.</summary>
public sealed record ReviewRunStart
{
    /// <summary>The caller's Dataverse <c>systemuserid</c>, resolved from the token (never an argument or header).</summary>
    public required Guid TriggeredBy { get; init; }

    public PlaybookRunKind Kind { get; init; } = PlaybookRunKind.Prompted;

    public Guid? PlaybookId { get; init; }

    public Guid? ActionId { get; init; }

    public Guid? BindingId { get; init; }

    public string? CorrelationId { get; init; }

    public PlaybookRunRegarding? Regarding { get; init; }

    public IReadOnlyList<Guid> DocumentIds { get; init; } = [];

    /// <summary>The most specific <c>sprk_agentprofileversion</c> the review compiled (set by <see cref="WithProfile"/>).</summary>
    public Guid? ProfileVersionId { get; init; }

    /// <summary>The compiled profile's version hash, naming every layer version used (FR-15; set by <see cref="WithProfile"/>).</summary>
    public string? ProfileHash { get; init; }

    /// <summary>
    /// Task 020: the agreement type (a <c>sprk_agreementtype</c> key) a general contract review is for. Kept in the run's input context
    /// (no new column) so the completion can build the position plan for the same type and side. Null for any other review run.
    /// </summary>
    public string? ReviewType { get; init; }

    /// <summary>Task 020: the side (<c>customer</c>, <c>mutual</c>, ...) a general contract review is for; set together with <see cref="ReviewType"/>.</summary>
    public string? ReviewSide { get; init; }

    /// <summary>
    /// Task 021: the engine operation a review run continues from, when it is not the general review's <c>review-segment</c>: <c>markup</c> for a redline
    /// summary. Kept in the run's input context (no new column) next to the type and side; null for a general contract review, whose stored input context is
    /// then unchanged.
    /// </summary>
    public string? ReviewOperation { get; init; }

    /// <summary>The request's hashed Microsoft AI headers (<see cref="HeaderHasher.HashRequest"/>).</summary>
    public AiRunHeaderHashes Headers { get; init; } = AiRunHeaderHashes.None;

    /// <summary>
    /// This start with the resolved profile recorded (FR-15): the compiled profile's version hash, and the most specific layer
    /// version compiled (the last in compile order firm, role, person, matter). A refused resolution records nothing.
    /// </summary>
    public ReviewRunStart WithProfile(AgentProfileResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (!resolution.IsResolved)
        {
            return this with { ProfileVersionId = null, ProfileHash = null };
        }

        return this with
        {
            ProfileVersionId = resolution.Versions.Count > 0 ? resolution.Versions[^1].VersionId : null,
            ProfileHash = resolution.Profile.VersionHash,
        };
    }
}

/// <summary>
/// A review's server-issued identity. Only <see cref="ReviewIdentityService.IssueAsync"/> makes one, and only after the run row was
/// written, so holding one proves the row exists (Q12). A gated side effect takes one (<see cref="ReviewIdentityService.RunGatedAsync{T}"/>).
/// </summary>
public sealed class ReviewIdentity
{
    internal ReviewIdentity(PlaybookRunRecord record)
    {
        Record = record;
    }

    /// <summary>The <c>sprk_playbookrun</c> id.</summary>
    public Guid RunId => Record.RunId;

    /// <summary>The review id returned with a result (FR-06), for example <c>spk-rv-0f1e…</c>.</summary>
    public string ReviewRef => Record.ReviewRef!;

    /// <summary>The canonical route code as stored, for example <c>SPK-C-7F2K</c>.</summary>
    public string RouteCode => Record.RouteCode!;

    /// <summary>The route code as the reply shows it, for example <c>⟨SPK·C·7F2K⟩</c> (FR-13).</summary>
    public string RouteCodeDisplay => ReviewIdentityService.ToDisplay(Record.RouteCode!);

    /// <summary>The row as last written; every later write carries it whole (the store upserts).</summary>
    internal PlaybookRunRecord Record { get; }
}

/// <summary>The outcome of <see cref="ReviewIdentityService.IssueAsync"/>: an identity, or a failure code and no identity.</summary>
public sealed record ReviewIdentityIssue(ReviewIdentity? Identity, string? FailureCode)
{
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(Identity))]
    public bool IsIssued => Identity is not null;
}

/// <summary>The outcome of <see cref="ReviewIdentityService.RunGatedAsync{T}"/>.</summary>
public sealed record GatedSideEffectResult<T>(bool Ran, T? Value, string? NotRunCode);

/// <summary>What a presented id or code is checked against.</summary>
/// <param name="CallerOid">The signed-in caller's Entra object id: a run counts only for the caller who started it.</param>
/// <param name="Conversation">The current request's hashed conversation header.</param>
/// <param name="AsOf">When the reply was given (normally now).</param>
/// <param name="MaxAge">How old the run may be at <paramref name="AsOf"/>; null means <see cref="ReviewIdentityService.DefaultMaxAge"/>.</param>
public sealed record ReviewCheckContext(string CallerOid, HeaderHash Conversation, DateTimeOffset AsOf, TimeSpan? MaxAge = null);

/// <summary>The outcome of <see cref="ReviewIdentityService.VerifyAsync"/>. <see cref="FailureCode"/> is one of <see cref="ReviewIdentityCodes"/>.</summary>
public sealed record ReviewVerification(bool IsValid, Guid? RunId, string? FailureCode)
{
    internal static ReviewVerification Valid(Guid runId) => new(true, runId, null);

    internal static ReviewVerification Invalid(string code) => new(false, null, code);
}

/// <summary>Stable, identifier-only codes of the review identity checks.</summary>
public static class ReviewIdentityCodes
{
    /// <summary>The run row could not be written, so no identity was issued and no gated side effect ran (Q12).</summary>
    public const string RunRecordUnavailable = "RUN_RECORD_UNAVAILABLE";

    /// <summary>The gate decided something other than Execute / ExecuteWithUndo; the side effect did not run.</summary>
    public const string GateHeld = "GATE_HELD";

    public const string Malformed = "malformed";
    public const string NotFound = "not-found";
    public const string ConversationMismatch = "conversation-mismatch";
    public const string Stale = "stale";
    public const string LookupFailed = "lookup-failed";
}

/// <summary>
/// Issues and checks the server-issued review id (FR-06) and route code (FR-13) of a review run, and runs a gated side effect only after
/// its run row is written (Q12).
/// </summary>
/// <remarks>
/// <para><b>Ids.</b> Both derive from the run id the service makes. The review id is <c>spk-rv-</c> + the run id (32 hex). The route code
/// is <c>SPK-C-</c> + four Crockford base32 characters from SHA-256 of the run id (20 bits), shown as <c>⟨SPK·C·XXXX⟩</c>. Both are written
/// on the run row (<c>sprk_reviewref</c>, <c>sprk_routecode</c>).</para>
/// <para><b>Check by lookup.</b> A presented id or code is valid only when a run row carries it, the caller started that run, the row's
/// conversation hash equals the current request's (a code carried into another chat is a replay), the run started no later than
/// <see cref="ReviewCheckContext.AsOf"/> (plus <see cref="ClockSkew"/>) and finished (or started) within <see cref="ReviewCheckContext.MaxAge"/>
/// before it, and it is the caller's newest review run in that chat (an older run's code repeated after a newer review is stale). An
/// invented value finds no row. The check never throws for a data problem; a failed read is <see cref="ReviewIdentityCodes.LookupFailed"/>
/// (not valid).</para>
/// <para><b>Known limits.</b> (1) A run issued without a conversation header (a direct REST call) can be checked only by a request that also
/// has none; such a code is bound to the caller and the time window, not to a chat. (2) An answer from chat history given within
/// <see cref="ReviewCheckContext.MaxAge"/> of the run, with no newer review in the chat, cannot be told from the real reply by server data;
/// the agent's instructions cover it.</para>
/// <para><b>Fail closed (Q12).</b> <see cref="IssueAsync"/> returns an identity only after the row is written; <see cref="RunGatedAsync{T}"/>
/// writes the gate decision first and runs the side effect only when that write succeeded and the decision is Execute or
/// ExecuteWithUndo. <see cref="CompleteAsync"/> is fail-safe: the side effect has already run, so a failed final write is logged and
/// reported, never thrown.</para>
/// <para>Logs carry outcome codes, ids and exception types only: never a header value, document content or a prompt (ADR-015, NFR-02).</para>
/// </remarks>
public sealed partial class ReviewIdentityService
{
    /// <summary>The route area of the contracts agent.</summary>
    public const string RouteArea = "C";

    /// <summary>
    /// How long after a run's completion (else its start) a reply may carry its code, unless the context says otherwise: the gap between
    /// a tool result and the reply that shows it, not the length of a conversation.
    /// </summary>
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromMinutes(5);

    /// <summary>Tolerance for a reply time slightly earlier than a run's start (clock skew between instances).</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    internal const string ReviewRefPrefix = "spk-rv-";
    internal const string RouteCodePrefix = "SPK-" + RouteArea + "-";
    private const string Crockford = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private readonly PlaybookRunRecordStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger<ReviewIdentityService> _logger;

    public ReviewIdentityService(PlaybookRunRecordStore store, ILogger<ReviewIdentityService> logger, TimeProvider? time = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Starts a review run: makes the run id, derives the review id and route code, and writes the run row (state Running). Returns the
    /// identity only when the row was written; otherwise <see cref="ReviewIdentityCodes.RunRecordUnavailable"/> and no identity.
    /// </summary>
    public async Task<ReviewIdentityIssue> IssueAsync(ReviewRunStart start, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (start.TriggeredBy == Guid.Empty)
        {
            throw new ArgumentException("A review run needs the caller's systemuserid.", nameof(start));
        }

        var runId = Guid.NewGuid();
        var record = new PlaybookRunRecord
        {
            RunId = runId,
            Kind = start.Kind,
            PlaybookId = start.PlaybookId,
            ActionId = start.ActionId,
            BindingId = start.BindingId,
            State = PlaybookRunState.Running,
            StartedAt = _time.GetUtcNow(),
            TriggeredBy = start.TriggeredBy,
            CorrelationId = start.CorrelationId,
            Regarding = start.Regarding,
            DocumentIds = start.DocumentIds,
            ProfileVersionId = start.ProfileVersionId,
            ProfileHash = start.ProfileHash,
            ReviewType = start.ReviewType,
            ReviewSide = start.ReviewSide,
            ReviewOperation = start.ReviewOperation,
            ReviewRef = ToReviewRef(runId),
            RouteCode = DeriveRouteCode(runId),
            ConversationHash = start.Headers.Conversation.RecordedValue,
            AgentHash = start.Headers.Agent.RecordedValue,
        };

        if (!await TryWriteAsync(record, "review_run_issue_failed", ct).ConfigureAwait(false))
        {
            return new ReviewIdentityIssue(null, ReviewIdentityCodes.RunRecordUnavailable);
        }

        return new ReviewIdentityIssue(new ReviewIdentity(record), null);
    }

    /// <summary>
    /// Records the one gate's <paramref name="decision"/> on the run row, then runs <paramref name="sideEffect"/> only when the write
    /// succeeded and the decision is <see cref="GateOutcome.Execute"/> or <see cref="GateOutcome.ExecuteWithUndo"/> (Q12). The side
    /// effect's own exceptions propagate; complete the run afterwards with <see cref="CompleteAsync"/>.
    /// </summary>
    public async Task<GatedSideEffectResult<T>> RunGatedAsync<T>(
        ReviewIdentity identity,
        GateOutcome decision,
        Func<CancellationToken, Task<T>> sideEffect,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(sideEffect);
        if (!Enum.IsDefined(decision))
        {
            // An undefined decision is never a reason to act.
            return new GatedSideEffectResult<T>(false, default, ReviewIdentityCodes.GateHeld);
        }

        var record = identity.Record with { GateDecision = decision.ToString() };
        if (!await TryWriteAsync(record, "review_run_gate_record_failed", ct).ConfigureAwait(false))
        {
            return new GatedSideEffectResult<T>(false, default, ReviewIdentityCodes.RunRecordUnavailable);
        }

        if (decision is not (GateOutcome.Execute or GateOutcome.ExecuteWithUndo))
        {
            return new GatedSideEffectResult<T>(false, default, ReviewIdentityCodes.GateHeld);
        }

        var value = await sideEffect(ct).ConfigureAwait(false);
        return new GatedSideEffectResult<T>(true, value, null);
    }

    /// <summary>
    /// Writes the run's final state. Fail-safe: returns false (and logs) when the write fails, never throws for it. The gate decision,
    /// when one was recorded, stays on the row (the store writes only the columns a record sets).
    /// </summary>
    public Task<bool> CompleteAsync(ReviewIdentity identity, PlaybookRunState finalState, string? errorCode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (finalState is not (PlaybookRunState.Completed or PlaybookRunState.Failed or PlaybookRunState.Cancelled))
        {
            throw new ArgumentOutOfRangeException(nameof(finalState), finalState, "A final state is Completed, Failed or Cancelled.");
        }

        var record = identity.Record with { State = finalState, CompletedAt = _time.GetUtcNow(), ErrorCode = errorCode };
        return TryWriteAsync(record, "review_run_complete_failed", ct);
    }

    /// <summary>
    /// Checks a presented review id or route code by lookup (see the type remarks). Never throws for a data or store problem; only the
    /// caller's own cancellation propagates.
    /// </summary>
    public async Task<ReviewVerification> VerifyAsync(string? presented, ReviewCheckContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var reviewRunId = TryParseReviewRef(presented);
        var routeCode = reviewRunId is null ? TryNormalizeRouteCode(presented) : null;
        if (reviewRunId is null && routeCode is null)
        {
            return ReviewVerification.Invalid(ReviewIdentityCodes.Malformed);
        }

        IReadOnlyList<StoredReviewRun> candidates;
        try
        {
            if (reviewRunId is { } runId)
            {
                var run = await _store.GetOwnedReviewRunAsync(runId, context.CallerOid, ct).ConfigureAwait(false);
                // The row must carry this review id: another run's id with the prefix added is not a review id.
                candidates = run is not null && string.Equals(run.ReviewRef, ToReviewRef(runId), StringComparison.Ordinal) ? [run] : [];
            }
            else
            {
                candidates = (await _store.FindOwnedReviewRunsByRouteCodeAsync(routeCode!, context.CallerOid, ct).ConfigureAwait(false))
                    // A row whose code is not derived from its own run id was not issued here.
                    .Where(r => string.Equals(r.RouteCode, routeCode, StringComparison.Ordinal)
                                && string.Equals(DeriveRouteCode(r.RunId), routeCode, StringComparison.Ordinal))
                    .ToList();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("ReviewIdentityService: {Outcome} ({ExceptionType}).", "review_check_lookup_failed", ex.GetType().Name);
            return ReviewVerification.Invalid(ReviewIdentityCodes.LookupFailed);
        }

        if (candidates.Count == 0)
        {
            return ReviewVerification.Invalid(ReviewIdentityCodes.NotFound);
        }

        var inConversation = candidates.Where(r => string.Equals(r.ConversationHash, context.Conversation.Value, StringComparison.Ordinal)).ToList();
        if (inConversation.Count == 0)
        {
            return ReviewVerification.Invalid(ReviewIdentityCodes.ConversationMismatch);
        }

        // Fresh: the run started no later than the reply (allowing ClockSkew between instances), and the reply came within MaxAge of
        // the run's last sign of life (its completion, else its start), so a start-then-status run is judged from when it finished.
        var maxAge = context.MaxAge ?? DefaultMaxAge;
        var notAfter = context.AsOf + ClockSkew;
        var fresh = inConversation.FirstOrDefault(r =>
            r.StartedAt is { } started && started <= notAfter && context.AsOf - (r.CompletedAt ?? started) <= maxAge);
        if (fresh is null)
        {
            return ReviewVerification.Invalid(ReviewIdentityCodes.Stale);
        }

        // Newest: in a chat, a reply belongs to the caller's latest review run before it. An older run's code repeated after a newer
        // review (an answer from chat history) is stale even inside MaxAge. Not checkable for a run with no conversation header.
        if (fresh.ConversationHash is { } conversationHash)
        {
            try
            {
                var newest = (await _store
                        .FindOwnedReviewRunsInConversationAsync(conversationHash, context.CallerOid, notAfter, ct)
                        .ConfigureAwait(false))
                    .FirstOrDefault();
                if (newest is null || newest.RunId != fresh.RunId)
                {
                    return ReviewVerification.Invalid(ReviewIdentityCodes.Stale);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("ReviewIdentityService: {Outcome} ({ExceptionType}).", "review_check_lookup_failed", ex.GetType().Name);
                return ReviewVerification.Invalid(ReviewIdentityCodes.LookupFailed);
            }
        }

        return ReviewVerification.Valid(fresh.RunId);
    }

    /// <summary>The review id of a run: <c>spk-rv-</c> + 32 lowercase hex.</summary>
    internal static string ToReviewRef(Guid runId) => ReviewRefPrefix + runId.ToString("N");

    /// <summary>The canonical route code of a run: <c>SPK-C-</c> + 4 Crockford base32 characters of SHA-256(run id).</summary>
    internal static string DeriveRouteCode(Guid runId)
    {
        var digest = SHA256.HashData(Encoding.ASCII.GetBytes("spk-route-v1:" + runId.ToString("N")));
        var bits = (digest[0] << 12) | (digest[1] << 4) | (digest[2] >> 4); // the first 20 bits
        var chars = new char[4];
        for (var i = 3; i >= 0; i--)
        {
            chars[i] = Crockford[bits & 0x1F];
            bits >>= 5;
        }

        return RouteCodePrefix + new string(chars);
    }

    /// <summary>The display form of a canonical code: <c>SPK-C-7F2K</c> → <c>⟨SPK·C·7F2K⟩</c>.</summary>
    internal static string ToDisplay(string canonicalRouteCode) =>
        "⟨" + canonicalRouteCode.Replace('-', '·') + "⟩";

    /// <summary>The run id in a well-formed review id, or null.</summary>
    internal static Guid? TryParseReviewRef(string? presented)
    {
        if (presented is null)
        {
            return null;
        }

        var match = ReviewRefPattern().Match(presented);
        return match.Success && Guid.TryParseExact(match.Groups[1].Value, "N", out var runId) && runId != Guid.Empty ? runId : null;
    }

    /// <summary>
    /// The canonical form of a presented route code, or null. Accepts the display form and plain separators (Copilot may drop the
    /// brackets or change the dots), any case, and Crockford's look-alikes (O → 0, I and L → 1).
    /// </summary>
    internal static string? TryNormalizeRouteCode(string? presented)
    {
        if (presented is null)
        {
            return null;
        }

        var match = RouteCodePattern().Match(presented);
        if (!match.Success)
        {
            return null;
        }

        var chars = new char[4];
        for (var i = 0; i < 4; i++)
        {
            var c = char.ToUpperInvariant(match.Groups[1].Value[i]) switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                var other => other,
            };
            if (Crockford.IndexOf(c) < 0)
            {
                return null;
            }

            chars[i] = c;
        }

        return RouteCodePrefix + new string(chars);
    }

    private async Task<bool> TryWriteAsync(PlaybookRunRecord record, string failureOutcome, CancellationToken ct)
    {
        try
        {
            await _store.WriteRunAsync(record, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "ReviewIdentityService: {Outcome} for run {RunId} ({ExceptionType}).", failureOutcome, record.RunId, ex.GetType().Name);
            return false;
        }
    }

    [GeneratedRegex(@"^\s*spk-rv-([0-9a-f]{32})\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReviewRefPattern();

    // Brackets: ⟨⟩ (the issued form), 〈〉, <>, [] or none. Separators: · • ∙ ・ . - – — or space.
    [GeneratedRegex(@"^\s*[⟨〈<\[]?\s*SPK\s*[·•∙・.\-–—\s]\s*C\s*[·•∙・.\-–—\s]\s*([0-9A-Za-z]{4})\s*[⟩〉>\]]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RouteCodePattern();
}
