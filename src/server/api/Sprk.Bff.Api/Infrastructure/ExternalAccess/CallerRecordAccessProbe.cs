using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Identity.Client;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Dataverse;

namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>
/// The answer of <see cref="CallerRecordAccessProbe.CallerPrivilegeAnswerAsync"/>: whether the caller holds a Dataverse table
/// privilege, with "Dataverse gave no complete answer" kept apart from "the caller does not hold it" (ebilling-r1 task 095a review F1).
/// </summary>
/// <remarks>Faulted is the zero value, so <c>default</c> (an unset mock, an uninitialised field) is never <see cref="Held"/>.</remarks>
public enum CallerPrivilegeAnswer
{
    /// <summary>
    /// No complete answer (no token, OBO unavailable, a failed exchange or identity lookup, a non-success response, an exception).
    /// A route that must never turn "could not decide" into a denial renders this as its own fault.
    /// </summary>
    Faulted = 0,

    /// <summary>Dataverse answered and the privilege is not among the caller's.</summary>
    NotHeld = 1,

    /// <summary>Dataverse answered and the privilege is among the caller's.</summary>
    Held = 2,
}

/// <summary>How <see cref="CallerRecordAccessProbe.GetCallerIdentityAsync"/> was answered. The default is the one that decides nothing.</summary>
public enum CallerIdentityState
{
    /// <summary>No answer: a throttle, a 5xx, a failed token exchange, a 401 (the token, not the person), an unreadable body, any fault. Refuse, and say "try again".</summary>
    NotAnswered = 0,

    /// <summary>Answered: the request carries no caller token, or Dataverse says its person is no user there (403, 404, or an empty id).</summary>
    Nobody = 1,

    /// <summary>Answered: the caller is <see cref="CallerIdentityAnswer.SystemUserId"/>.</summary>
    Known = 2,
}

/// <summary>Who the caller is in Dataverse, with "not answered" kept apart from "nobody" (#5028). An id is present only when known.</summary>
public readonly record struct CallerIdentityAnswer
{
    private CallerIdentityAnswer(CallerIdentityState state, Guid? systemUserId) => (State, SystemUserId) = (state, systemUserId);

    /// <summary>How the question was answered.</summary>
    public CallerIdentityState State { get; }

    /// <summary>The caller's <c>systemuserid</c>: never empty, and null unless <see cref="State"/> is <see cref="CallerIdentityState.Known"/>.</summary>
    public Guid? SystemUserId { get; }

    /// <summary>No answer.</summary>
    public static CallerIdentityAnswer NotAnswered => default;

    /// <summary>Answered: nobody.</summary>
    public static CallerIdentityAnswer Nobody => new(CallerIdentityState.Nobody, null);

    /// <summary>Answered with an id. An empty id is <see cref="Nobody"/>.</summary>
    public static CallerIdentityAnswer Known(Guid systemUserId) =>
        systemUserId == Guid.Empty ? Nobody : new(CallerIdentityState.Known, systemUserId);
}

/// <summary>
/// Answers ONE question, for ONE record, AS THE CALLER: <i>what rights does the human who made this
/// request hold on this Dataverse record?</i>
/// </summary>
/// <remarks>
/// <para><b>Two planes, two mechanisms.</b> The token-taking (OBO) questions — <see cref="GetCallerRightsAsync"/>,
/// <see cref="GetCallerRightsForRecordsAsync"/>, <see cref="GetCallerSystemUserIdAsync"/>, <see cref="GetCallerIdentityAsync"/>,
/// <see cref="CallerHoldsPrivilegeAsync"/> — serve the INTERNAL routes only (the model-driven app, the Console, Office,
/// the <c>/api/v1/external-access</c> management group; ADR-028 A4). They are never reached from <c>/api/v1/external</c>,
/// where ADR-028 A1–A3 forbid OBO: that plane's write confirmation asks the app-only, named-principal questions
/// (<see cref="GetPrincipalRightsAppOnlyOrUnknownAsync"/>, <see cref="PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync"/>;
/// ADR-028 A5's mechanism) for every systemuser (task 036 option C, owner 2026-10-20). Enforced by
/// <c>tests/Spaarke.ArchTests/ExternalPlaneNoOboGuardTests.cs</c>.</para>
/// <para><b>Why this exists</b> (unified-access-control-r2 task 008, spec FR-07, finding A-6). The
/// delegation rule — "you may grant access to a record if you have Write on that record" (owner
/// decision B-14) — needs the caller's rights on a <c>sprk_project</c> / <c>sprk_matter</c> /
/// <c>sprk_workassignment</c>. Nothing in the codebase could answer that:</para>
///
/// <list type="bullet">
///   <item><description><see cref="Spaarke.Core.Auth.AuthorizationService"/> routes to
///   <see cref="DataverseAccessDataSource"/>, which hard-codes <c>sprk_documents({id})</c> in both its
///   <c>RetrievePrincipalAccess</c> target and its fallback read probe. Asked about a project it
///   answers <see cref="AccessRights.None"/> for every caller, however privileged — so the filter
///   would deny universally. Generalizing that seam changes <c>IAccessDataSource</c> for every
///   consumer and is task 032's scope (Phase 1 evaluator), not this task's.</description></item>
///   <item><description><c>IDataverseUserClient</c> is the right shape — entity-generic, OBO-only,
///   fail-closed — but it is registered inside a compound AI gate AND behind
///   <c>ToolFramework:Enabled</c>. Six unconditionally-mapped routes depending on a twice-gated
///   service is the asymmetric-registration anti-pattern (CLAUDE.md §10 F.1 / ADR-032), and it would
///   be a CRUD→AI dependency besides (§10 bullet 3). <b>Both objections were removed on 2026-09-29</b>
///   by unified-access-control-r2 task 126: the client moved to <c>Infrastructure/Dataverse/</c> (no
///   longer AI-internal) and is now registered unconditionally in <c>AddSpaarkeCore</c>. This probe was
///   not migrated — it predates that and works — but the reasons recorded here for avoiding the client no
///   longer hold.</description></item>
///   <item><description><see cref="DataverseWebApiClient"/> — already injected into every one of
///   these handlers — is app-only. An app-only Write probe answers "can the APPLICATION write",
///   which is finding A-2 rebuilt.</description></item>
/// </list>
///
/// <para><b>Caller-scoped by construction, not by parameter.</b> Both calls run on an OBO token
/// exchanged from the caller's own bearer token, and the principal is resolved with
/// <c>WhoAmI()</c> — which, under an OBO token, <i>cannot</i> name anyone but the caller. That
/// matters more than it looks: <c>RetrievePrincipalAccess</c> takes the principal as an argument, so
/// an app-only implementation would carry the caller's identity as DATA. A wrong or defaulted id
/// would then silently answer about the wrong person, which is the exact shape that let A-2 survive.
/// Here the identity is the CREDENTIAL, so there is no id to get wrong.</para>
///
/// <para><b>Fail closed, with no Read-shaped consolation prize.</b> Every failure — no token, OBO
/// exchange rejected, <c>WhoAmI</c> unavailable, <c>RetrievePrincipalAccess</c> unavailable,
/// unparseable body, transport error — yields <see cref="AccessRights.None"/>. Deliberately there is
/// NO fallback to a record read: a read proves Read, and treating Read as licence to grant is
/// precisely the privilege escalation FR-07 exists to close. <see cref="DataverseAccessDataSource"/>
/// may degrade to a read probe because it is answering "can you see this document"; this type may
/// not, because it is answering "may you hand this record to someone else".</para>
///
/// <para><b>Operational note.</b> A systematic <c>RetrievePrincipalAccess</c> outage therefore denies
/// all six external-access mutations rather than silently widening them. Failures log the
/// <see cref="FallbackMarker"/> marker so that state is diagnosable rather than mysterious. Live
/// verification of the function under a delegated token is owned by task 034, which already carries
/// the same obligation for task 005's document-path use of it.</para>
///
/// <para><b>ADR-010.</b> Concrete class, registered as a concrete (no interface). The substitution
/// seam for tests is <c>virtual</c> on <see cref="GetCallerRightsAsync"/> and
/// <see cref="GetCallerRightsForRecordsAsync"/>, following the <see cref="DataverseWebApiClient"/>
/// precedent that ADR-038 §4 designates as the module boundary. The three steps underneath (the OBO
/// exchange, <c>WhoAmI</c>, <c>RetrievePrincipalAccess</c>) are <c>protected virtual</c> (task 084) so a
/// test can count them and prove the multi-record path asks for the caller's identity once.</para>
/// </remarks>
public class CallerRecordAccessProbe
{
    /// <summary>Log marker for "Dataverse could not answer" — grep this to detect an outage.</summary>
    internal const string FallbackMarker = "DELEGATION-RPA-UNAVAILABLE";

    /// <summary>
    /// Backoff before re-asking Dataverse when it reports the target record as not found, or
    /// <c>null</c> once the attempts are exhausted.
    /// </summary>
    /// <param name="attemptsMade">How many attempts have already returned "not found" (1-based).</param>
    /// <remarks>
    /// <para><b>Why a retry exists on an authorization path at all.</b> The Create Project wizard calls
    /// <c>/provision-project</c> within seconds of creating the project row, so the delegation check
    /// asks Dataverse about a record that may not have replicated yet. Without this, secure-project
    /// creation fails intermittently with a 403 that looks like a permissions problem and is not one.
    /// The same window exists whenever a caller grants access on a record they just created. This
    /// codebase already carries an <c>IStorageRetryPolicy</c> for exactly this class of lag; its
    /// 2s/4s/8s schedule is far too slow to sit in front of an authorization decision, hence a separate,
    /// much shorter one here.</para>
    ///
    /// <para><b>What Dataverse actually answers</b> (corrected by task 064, measured live on spaarkedev1
    /// 2026-10-07/08). <c>RetrievePrincipalAccess</c> answers 404 <c>0x80040217</c> ONLY for a record that does
    /// not exist (or has not replicated yet). A record that exists but that the caller cannot see answers 403
    /// <c>0x80048306</c>, and a record the caller can see answers 200 with a rights string. An earlier version of
    /// this remark said Dataverse answers "not found" for a record the caller cannot see; it does not. So this
    /// backoff lands on unknown ids only, costing them ~1.6s, which on its own would make a uniform "not found"
    /// answer a TIMING oracle: an unknown id would come back ~1.6s after a denied one.</para>
    ///
    /// <para><b>Equalised on the authorization gates</b> (task 064). A gate that promises "an unknown id and a
    /// denied one cannot be told apart" asks through <see cref="GetCallerRightsForAuthorizationGateAsync"/>,
    /// which gives a 403 (<c>0x80048306</c> or any other) the SAME schedule (same re-asks, same delays) as a 404, so both
    /// reach the gate's uniform denial after the same work. Every other use of the probe is unchanged: the
    /// not-found retry stays (it exists for replication lag right after a create) and a no-access answer is
    /// returned at once.</para>
    ///
    /// <para>Pure and <c>internal</c> so the schedule is assertable without a transport mock (ADR-038
    /// ban B1) — the alternative was leaving the one piece of timing logic here untested.</para>
    /// </remarks>
    internal static TimeSpan? NotFoundRetryDelay(int attemptsMade) => attemptsMade switch
    {
        1 => TimeSpan.FromMilliseconds(400),
        2 => TimeSpan.FromMilliseconds(1200),
        _ => null
    };

    /// <summary>
    /// The BFF's confidential-client provider — the ONE binding point for the BFF identity's
    /// credential (ADR-028 Amendment <b>A4</b>).
    /// </summary>
    /// <remarks>
    /// <para><b>This replaced a self-built client secret (task 045, 2026-08-25).</b> The original
    /// version of this class built its own MSAL client with <c>.WithClientSecret(...)</c>, cached
    /// process-wide by (authority, clientId). That was accepted at the time as an ADR-028 A4
    /// <i>path-A exception</i> (item D1) on the explicit understanding that it would be "handled in
    /// the broader MI migration" — and `spaarke-auth-v4-dataverse-MI` WAS that migration. It completed
    /// 2026-08-24, closed exception <b>E-3</b>, and deleted the secret from app settings AND Key Vault.
    /// It could not have handled this site, because this site lived on an unmerged branch. So the
    /// exception's stated home ceased to exist, and the credential it depended on no longer resolves in
    /// any deployed environment: this class would have denied every mutation in production, silently.</para>
    ///
    /// <para><b>The concrete type, not the interface</b> — deliberately. <c>AuthorizationModule</c>
    /// registers the provider against both, resolving to the same singleton, and documents that only
    /// <c>DataverseAccessDataSource</c> needs the interface (it lives in the base layer and can receive
    /// the provider only by dependency inversion). BFF-side consumers inject the concrete per ADR-010;
    /// this is the fourth.</para>
    ///
    /// <para><b>Its cache replaces the one deleted here.</b> This type is a typed
    /// <see cref="HttpClient"/> and therefore transient, so a per-instance MSAL client would discard
    /// the OBO user-token cache and force a network exchange on every mutation. The provider owns a
    /// single shared cache serving every consumer — the same purpose, one layer up.</para>
    ///
    /// <para><b>Optional, and unconditionally registered.</b> The parameter is optional so the type
    /// stays constructible in tests, but the registration in <c>AuthorizationModule</c> is NOT behind
    /// a feature flag. That matters: six unconditionally-mapped routes depend on this probe, and a
    /// conditionally-registered dependency would be the §10 F.1 asymmetric-registration anti-pattern
    /// this class's own remarks warn about.</para>
    /// </remarks>
    private readonly OrderedCredentialClientProvider? _confidentialClients;

    /// <summary>
    /// The BFF's existing app-only Dataverse client, used ONLY by the named-principal questions
    /// (<see cref="GetPrincipalRightsAppOnlyOrUnknownAsync"/>, <see cref="PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync"/>)
    /// — task 036 owner decision (a), 2026-10-18. Optional like <see cref="_confidentialClients"/>: absent, those questions
    /// are unanswered (<see langword="null"/>, fix round 4 F1), which grants nothing. The OBO questions never touch it.
    /// </summary>
    private readonly DataverseWebApiService? _appOnlyDataverse;

    private readonly HttpClient _httpClient;
    private readonly ILogger<CallerRecordAccessProbe> _logger;
    private readonly string? _environmentUrl;
    private readonly string? _tenantId;
    private readonly string? _clientId;

    public CallerRecordAccessProbe(
        HttpClient httpClient,
        IConfiguration configuration,
        ILogger<CallerRecordAccessProbe> logger,
        OrderedCredentialClientProvider? confidentialClients = null,
        DataverseWebApiService? appOnlyDataverse = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _confidentialClients = confidentialClients;
        _appOnlyDataverse = appOnlyDataverse;

        _environmentUrl = configuration["Dataverse:ServiceUrl"]?.TrimEnd('/');

        // AzureAd:* is the canonical OBO configuration (module CLAUDE.md); TENANT_ID / API_APP_ID are
        // the legacy keys DataverseAccessDataSource uses. The audience of the inbound token is the
        // BFF's own registration, so it must be the BFF's client id.
        //
        // The client SECRET is deliberately not read here at all any more. Whether the BFF identity is
        // proven by an MI-issued federated assertion, a Key Vault certificate, or anything else is the
        // provider's ordered decision — not this class's business, and not something to re-derive at a
        // fourth call site.
        _tenantId = FirstNonEmpty(configuration["AzureAd:TenantId"], configuration["TENANT_ID"]);
        _clientId = FirstNonEmpty(configuration["AzureAd:ClientId"], configuration["API_APP_ID"]);

        if (!OboAvailable)
        {
            // No app-only fallback by design — see the class remarks. Without OBO configuration every
            // internal delegation and write check that asks as the caller denies, which is the correct direction
            // for a missing credential. The /api/v1/external write confirmation never uses OBO (task 036 option C):
            // it asks the app-only, named-principal questions, which this does not affect.
            _logger.LogWarning(
                "[{Marker}] CallerRecordAccessProbe cannot perform OBO (hasProvider={HasProvider}, " +
                "hasTenantId={HasTenantId}, hasClientId={HasClientId}). Every internal check that asks as the " +
                "caller (the /api/v1/external-access mutations and the internal write gates) will be denied. There " +
                "is deliberately no app-only fallback: an app-only Write probe would answer for the application, " +
                "not the caller.",
                FallbackMarker,
                _confidentialClients is not null,
                !string.IsNullOrEmpty(_tenantId),
                !string.IsNullOrEmpty(_clientId));
        }
    }

    /// <summary>
    /// Whether an OBO exchange can be attempted at all.
    /// </summary>
    /// <remarks>
    /// Requires an identity and a credential <i>provider</i> — deliberately NOT a client secret, which
    /// was the precondition before task 045. Note what this does and does not promise: it says a
    /// credential can be <i>asked for</i>, not that one will be <i>produced</i>. Exhaustion of every
    /// configured credential surfaces at exchange time, and is handled there.
    /// </remarks>
    private bool OboAvailable =>
        _confidentialClients is not null
        && !string.IsNullOrEmpty(_tenantId)
        && !string.IsNullOrEmpty(_clientId);

    /// <summary>
    /// The caller's rights on one record, as Dataverse itself reports them.
    /// </summary>
    /// <param name="callerBearerToken">The caller's bearer token from the inbound request.</param>
    /// <param name="entitySet">Dataverse entity SET name (plural), e.g. <c>sprk_projects</c>.</param>
    /// <param name="recordId">The record being asked about.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// The caller's rights, or <see cref="AccessRights.None"/> when the question could not be
    /// answered. The two are deliberately indistinguishable to callers: both mean "not authorized".
    /// </returns>
    public virtual async Task<AccessRights> GetCallerRightsAsync(
        string? callerBearerToken,
        string entitySet,
        Guid recordId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(callerBearerToken) || !OboAvailable || string.IsNullOrEmpty(_environmentUrl))
        {
            _logger.LogWarning(
                "[{Marker}] Delegation check cannot run for {EntitySet}({RecordId}): " +
                "hasToken={HasToken}, canDoObo={CanDoObo}, hasEnvironmentUrl={HasEnvironmentUrl}. " +
                "Denying (fail closed).",
                FallbackMarker, entitySet, recordId,
                !string.IsNullOrWhiteSpace(callerBearerToken), OboAvailable, !string.IsNullOrEmpty(_environmentUrl));

            return AccessRights.None;
        }

        var dataverseToken = await ExchangeForDataverseTokenAsync(
            callerBearerToken, $"{entitySet}({recordId})", ct).ConfigureAwait(false);

        if (dataverseToken is null)
            return AccessRights.None;

        var callerSystemUserId = await ResolveCallerSystemUserIdAsync(dataverseToken, ct).ConfigureAwait(false);
        if (callerSystemUserId is null)
        {
            return AccessRights.None;
        }

        return await RetrievePrincipalAccessAsync(
            dataverseToken, callerSystemUserId.Value, entitySet, recordId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Set while an authorization gate is asking (<see cref="GetCallerRightsForAuthorizationGateAsync"/>): a
    /// no-access answer then follows the not-found schedule. Flows with the async call, so it applies to THIS
    /// question only, even when the probe instance is shared.
    /// </summary>
    private static readonly AsyncLocal<bool> EqualizeNoAccessWithNotFound = new();

    /// <summary>
    /// <see cref="GetCallerRightsAsync"/>, for an authorization gate whose denial must not tell an unknown record
    /// from one the caller cannot see (task 064 · NFR-01 "not distinguishable in any channel"): a 403 (no access is
    /// <c>0x80048306</c>) from Dataverse is re-asked on the SAME schedule as a 404 (<see cref="NotFoundRetryDelay"/>),
    /// so both denials take the same time. The answer itself is unchanged: still <see cref="AccessRights.None"/>
    /// for both, and a record the caller CAN see is answered at once, as before.
    /// </summary>
    /// <remarks>Deliberately NOT virtual: it only scopes the schedule and calls the virtual <see cref="GetCallerRightsAsync"/>,
    /// so every test double that substitutes that method (subclass or Moq) is still the one asked.</remarks>
    public async Task<AccessRights> GetCallerRightsForAuthorizationGateAsync(
        string? callerBearerToken,
        string entitySet,
        Guid recordId,
        CancellationToken ct = default)
    {
        EqualizeNoAccessWithNotFound.Value = true;
        try
        {
            return await GetCallerRightsAsync(callerBearerToken, entitySet, recordId, ct).ConfigureAwait(false);
        }
        finally
        {
            EqualizeNoAccessWithNotFound.Value = false;
        }
    }

    /// <summary>
    /// <see cref="GetCallerRightsForAuthorizationGateAsync"/>, keeping "Dataverse said no" apart from "Dataverse said nothing": the caller's
    /// rights; <see cref="AccessRights.None"/> for a 403 AND for a 404 once the re-asks are spent (an unknown record and a denied one stay one
    /// answer, on the same schedule); <see langword="null"/> when the question was not answered (a 429, a 5xx, a 401, a transport fault, an
    /// unreadable body, no caller token, no OBO configuration, a failed exchange or a failed <c>WhoAmI</c>). Null never allows anything: the
    /// gate answers it as a system failure instead of a missing right.
    /// </summary>
    /// <remarks>CLAUDE.md §11 (ebilling-r1 ISS-082, uac-r2 review of PR #4460): <i>Existing</i> — <see cref="GetCallerRightsForRecordsOrUnknownAsync"/>.
    /// <i>Extension</i> — it reads a 404 as unknown and does not equalise a 403 with it, so on a gate it would tell an unknown id from a denied
    /// one; its counters rely on both. The exchange itself is the shared one. <i>Cost of doing nothing</i> — a throttled Dataverse tells an
    /// administrator that a version does not exist, or that they may not change it.</remarks>
    public virtual async Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
        string? callerBearerToken,
        string entitySet,
        Guid recordId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(callerBearerToken) || !OboAvailable || string.IsNullOrEmpty(_environmentUrl))
        {
            _logger.LogWarning(
                "[{Marker}] Rights check cannot run for {EntitySet}({RecordId}): hasToken={HasToken}, " +
                "canDoObo={CanDoObo}, hasEnvironmentUrl={HasEnvironmentUrl}. The answer is unknown.",
                FallbackMarker, entitySet, recordId,
                !string.IsNullOrWhiteSpace(callerBearerToken), OboAvailable, !string.IsNullOrEmpty(_environmentUrl));
            return null;
        }

        var dataverseToken = await ExchangeForDataverseTokenAsync(
            callerBearerToken, $"{entitySet}({recordId})", ct).ConfigureAwait(false);
        if (dataverseToken is null)
            return null;

        var callerSystemUserId = await ResolveCallerSystemUserIdAsync(dataverseToken, ct).ConfigureAwait(false);
        if (callerSystemUserId is null)
            return null;

        EqualizeNoAccessWithNotFound.Value = true;
        try
        {
            return await RetrievePrincipalAccessOrUnknownAsync(
                dataverseToken, callerSystemUserId.Value, entitySet, recordId, ct, notFoundIsNoAccess: true).ConfigureAwait(false);
        }
        finally
        {
            EqualizeNoAccessWithNotFound.Value = false;
        }
    }

    /// <summary>
    /// Whether one non-success <c>RetrievePrincipalAccess</c> answer is re-asked after <see cref="NotFoundRetryDelay"/>:
    /// always for 404 (replication lag); for ANY 403 only when <paramref name="equalizeNoAccess"/> (an authorization
    /// gate). The no-access 403 is <c>0x80048306</c>; every 403 is equalised, not only that code, because a 403 for
    /// any other reason (a missing table privilege, say) arrives as fast and would reopen the same oracle. Pure, so the
    /// rule is asserted without a transport double.
    /// </summary>
    internal static bool FollowsNotFoundSchedule(System.Net.HttpStatusCode status, bool equalizeNoAccess)
        => status == System.Net.HttpStatusCode.NotFound
           || (equalizeNoAccess && status == System.Net.HttpStatusCode.Forbidden);

    /// <summary>
    /// Most <see cref="RetrievePrincipalAccessAsync"/> calls <see cref="GetCallerRightsForRecordsAsync"/> runs at once.
    /// </summary>
    internal const int MaxConcurrentRecordLookups = 4;

    /// <summary>
    /// The caller's rights on SEVERAL records, as Dataverse itself reports them: one entry per target, in
    /// target order.
    /// </summary>
    /// <param name="callerBearerToken">The caller's bearer token from the inbound request.</param>
    /// <param name="targets">Each record as (entity SET name, id).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// <see cref="AccessRights.None"/> for any record whose question could not be answered, exactly as
    /// <see cref="GetCallerRightsAsync"/> does for one record.
    /// </returns>
    /// <remarks>
    /// <para>Added by spaarkeai-word-add-in-r1 task 084, so the Office picker can mark each row it offers
    /// with whether the save would accept it ("pickable equals savable", #1037). The per-record answer comes
    /// from the SAME private steps as <see cref="GetCallerRightsAsync"/>: the OBO exchange, <c>WhoAmI</c>,
    /// then <c>RetrievePrincipalAccess</c>. The one difference is that the exchange and <c>WhoAmI</c> run once
    /// for the whole set rather than once per record, because they depend only on the caller.</para>
    ///
    /// <para><b>Fail closed, per record and for the set.</b> If the caller cannot be established, every entry
    /// is <see cref="AccessRights.None"/>. A record whose lookup fails gets <see cref="AccessRights.None"/>
    /// without affecting the others. At most <see cref="MaxConcurrentRecordLookups"/> lookups run at once, so
    /// a page of results cannot fan out unboundedly against Dataverse.</para>
    /// </remarks>
    public virtual async Task<IReadOnlyList<AccessRights>> GetCallerRightsForRecordsAsync(
        string? callerBearerToken,
        IReadOnlyList<(string EntitySet, Guid RecordId)> targets,
        CancellationToken ct = default)
    {
        var results = new AccessRights[targets.Count];
        if (targets.Count == 0)
            return results;

        if (string.IsNullOrWhiteSpace(callerBearerToken) || !OboAvailable || string.IsNullOrEmpty(_environmentUrl))
        {
            _logger.LogWarning(
                "[{Marker}] Rights check cannot run for {Count} record(s): hasToken={HasToken}, " +
                "canDoObo={CanDoObo}, hasEnvironmentUrl={HasEnvironmentUrl}. Denying all (fail closed).",
                FallbackMarker, targets.Count,
                !string.IsNullOrWhiteSpace(callerBearerToken), OboAvailable, !string.IsNullOrEmpty(_environmentUrl));

            return results;
        }

        var dataverseToken = await ExchangeForDataverseTokenAsync(
            callerBearerToken, $"{targets.Count} record(s)", ct).ConfigureAwait(false);
        if (dataverseToken is null)
            return results;

        var callerSystemUserId = await ResolveCallerSystemUserIdAsync(dataverseToken, ct).ConfigureAwait(false);
        if (callerSystemUserId is null)
            return results;

        using var gate = new SemaphoreSlim(MaxConcurrentRecordLookups);
        var lookups = targets.Select(async (target, index) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                results[index] = await RetrievePrincipalAccessAsync(
                    dataverseToken, callerSystemUserId.Value, target.EntitySet, target.RecordId, ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(lookups).ConfigureAwait(false);
        return results;
    }

    /// <summary>
    /// <see cref="GetCallerRightsForRecordsAsync"/>, keeping "Dataverse said no" apart from "Dataverse said nothing": one entry per
    /// target, in target order, each the caller's rights, <see cref="AccessRights.None"/> for an access answer (a 403), or
    /// <see langword="null"/> (UNKNOWN) when the question was not answered.
    /// </summary>
    /// <remarks>
    /// <para>Added by ebilling-r1 task 081 (uac-r2 review F1, 2026-10-22; uac-r2 approved the addition). A COUNT of what the caller can
    /// see must not come out lower under throttling: <see cref="GetCallerRightsForRecordsAsync"/> answers <see cref="AccessRights.None"/>
    /// for a 429 or a 5xx, which a count would read as "cannot see". That method's behaviour is unchanged (an authorization decision
    /// treats both as a denial); a counter asks this one and shows no number when any entry is unknown.</para>
    /// <para><b>Unknown</b>, per record: any <c>RetrievePrincipalAccess</c> answer other than 200 or 403 (a 404 after the re-asks
    /// <see cref="NotFoundRetryDelay"/> schedules, a 429, a 5xx, a 401), a transport fault or an unreadable body. For EVERY record:
    /// no caller token, no OBO configuration, a failed exchange or a failed <c>WhoAmI</c>. The caller's own cancellation is
    /// rethrown PER RECORD only (during a <c>RetrievePrincipalAccess</c> ask). A cancellation during the OBO exchange or <c>WhoAmI</c> is caught
    /// by those steps like any other failure and becomes "every entry unknown", not an exception. The same per-set and per-record steps, bound
    /// and order as <see cref="GetCallerRightsForRecordsAsync"/>.</para>
    /// </remarks>
    public virtual async Task<IReadOnlyList<AccessRights?>> GetCallerRightsForRecordsOrUnknownAsync(
        string? callerBearerToken,
        IReadOnlyList<(string EntitySet, Guid RecordId)> targets,
        CancellationToken ct = default)
    {
        var results = new AccessRights?[targets.Count];
        if (targets.Count == 0)
            return results;

        if (string.IsNullOrWhiteSpace(callerBearerToken) || !OboAvailable || string.IsNullOrEmpty(_environmentUrl))
        {
            _logger.LogWarning(
                "[{Marker}] Rights check cannot run for {Count} record(s): hasToken={HasToken}, " +
                "canDoObo={CanDoObo}, hasEnvironmentUrl={HasEnvironmentUrl}. Every answer is unknown.",
                FallbackMarker, targets.Count,
                !string.IsNullOrWhiteSpace(callerBearerToken), OboAvailable, !string.IsNullOrEmpty(_environmentUrl));

            return results;
        }

        var dataverseToken = await ExchangeForDataverseTokenAsync(
            callerBearerToken, $"{targets.Count} record(s)", ct).ConfigureAwait(false);
        if (dataverseToken is null)
            return results;

        var callerSystemUserId = await ResolveCallerSystemUserIdAsync(dataverseToken, ct).ConfigureAwait(false);
        if (callerSystemUserId is null)
            return results;

        using var gate = new SemaphoreSlim(MaxConcurrentRecordLookups);
        var lookups = targets.Select(async (target, index) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                results[index] = await RetrievePrincipalAccessOrUnknownAsync(
                    dataverseToken, callerSystemUserId.Value, target.EntitySet, target.RecordId, ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(lookups).ConfigureAwait(false);
        return results;
    }

    /// <summary>
    /// The calling user's Dataverse <c>systemuserid</c>, or <c>null</c> when it cannot be established.
    /// </summary>
    /// <remarks>
    /// <para>Added by unified-access-control-r2 task 061. Secure-project provisioning has to share the
    /// record back to its creator (design §5.1: <i>"All human access is by explicit Dataverse share,
    /// including the creating attorney's"</i>), so it needs to know who the creator IS as a Dataverse
    /// principal.</para>
    ///
    /// <para><b>Why here rather than a new helper</b> (CLAUDE.md §11): this class already resolves
    /// exactly this value on every delegation check, by the one method that cannot be fooled —
    /// <c>WhoAmI()</c> on the caller's OBO token answers for the token's subject and nothing else. A
    /// second identity path (an <c>azureactivedirectoryobjectid</c> lookup, say) could silently map to
    /// the wrong user or miss, and a share aimed at the wrong principal is a disclosure, not an
    /// inconvenience.</para>
    ///
    /// <para><b>Null means "do not proceed."</b> It is deliberately indistinguishable between "no
    /// caller token", "the OBO exchange failed" and "WhoAmI answered nothing" — every one of them
    /// means the caller's identity is unproven, and the caller of this method fails closed.</para>
    /// </remarks>
    public virtual async Task<Guid?> GetCallerSystemUserIdAsync(
        string? callerBearerToken,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(callerBearerToken) || !OboAvailable || string.IsNullOrEmpty(_environmentUrl))
        {
            _logger.LogWarning(
                "[{Marker}] Cannot resolve the caller's systemuserid: hasToken={HasToken}, " +
                "canDoObo={CanDoObo}, hasEnvironmentUrl={HasEnvironmentUrl}.",
                FallbackMarker,
                !string.IsNullOrWhiteSpace(callerBearerToken), OboAvailable, !string.IsNullOrEmpty(_environmentUrl));

            return null;
        }

        var dataverseToken = await ExchangeForDataverseTokenAsync(
            callerBearerToken, "caller identity", ct).ConfigureAwait(false);

        return dataverseToken is null
            ? null
            : await ResolveCallerSystemUserIdAsync(dataverseToken, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The question of <see cref="GetCallerSystemUserIdAsync"/> with a three-state answer, for a route that must tell "you are nobody here"
    /// (a lasting refusal) from "Dataverse did not say" (try again). Neither may go on: only <see cref="CallerIdentityState.Known"/> has an id.
    /// </summary>
    /// <remarks>
    /// <para>CLAUDE.md §11 (#5028): <i>Existing</i>: <see cref="GetCallerSystemUserIdAsync"/>. <i>Extension</i>: its null is deliberately one
    /// answer for every failure and its other callers rely on that. <i>Cost of doing nothing</i>: a throttle tells a person they have no user.</para>
    /// <para>The same token exchange and the same <c>WhoAmI</c> as the plain question, remembered for the request in the same way. The caller's
    /// own cancellation is thrown.</para>
    /// </remarks>
    public virtual async Task<CallerIdentityAnswer> GetCallerIdentityAsync(string? callerBearerToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(callerBearerToken))
        {
            _logger.LogWarning("[{Marker}] Cannot ask who the caller is: the request carries no token.", FallbackMarker);
            return CallerIdentityAnswer.Nobody;
        }

        if (!OboAvailable || string.IsNullOrEmpty(_environmentUrl))
        {
            _logger.LogWarning("[{Marker}] Cannot ask who the caller is: canDoObo={CanDoObo}, hasEnvironmentUrl={HasEnvironmentUrl}.",
                FallbackMarker, OboAvailable, !string.IsNullOrEmpty(_environmentUrl));
            return CallerIdentityAnswer.NotAnswered;
        }

        var dataverseToken = await ExchangeForDataverseTokenAsync(callerBearerToken, "caller identity", ct).ConfigureAwait(false);
        var answer = dataverseToken is null
            ? CallerIdentityAnswer.NotAnswered
            : await AskWhoAmIAsync(dataverseToken, ct).ConfigureAwait(false);

        // Both steps turn a cancellation into "no answer"; the caller's own is not one.
        if (answer.State == CallerIdentityState.NotAnswered)
            ct.ThrowIfCancellationRequested();

        return answer;
    }

    /// <summary>
    /// Whether the CALLER holds the named Dataverse table privilege (e.g. <c>prvCreatesprk_Invoice</c>) at
    /// any depth, as Dataverse itself reports it.
    /// </summary>
    /// <remarks>
    /// <para>Added by unified-access-control-r2 task 130 (owner decision G5, 2026-10-01): confirming an
    /// AI-classified document as an invoice creates the <c>sprk_invoice</c> APP-ONLY (owned by the matter's
    /// team, never the user), but only for a caller who could create an invoice themselves. A record right
    /// cannot answer that — there is no record yet — so this asks the table privilege.</para>
    ///
    /// <para><b>Why here, and why OBO rather than <c>UserPrivilegeChecker</c></b> (CLAUDE.md §11). That checker
    /// answers only <i>Read</i> privileges, impersonates with the app identity (the caller's id is DATA, the
    /// A-2 shape this class's remarks reject), and caches the set for up to 24 h — an owner who removes
    /// Create from a role would see it honoured a day later, against the round-3 "minutes, not hours" rule.
    /// This class already owns the one caller-scoped credential path: <c>WhoAmI()</c> on the caller's OBO
    /// token, then <c>systemusers({me})/RetrieveUserSetOfPrivilegesByNames</c> — the caller asking about
    /// themselves, uncached.</para>
    ///
    /// <para><b>Fail closed.</b> No token, a failed exchange, an unresolved caller, a non-success response, an
    /// unparseable body, or any exception answers <c>false</c>. A route that must tell "the caller does not hold it" from
    /// "Dataverse gave no answer" asks <see cref="CallerPrivilegeAnswerAsync"/> instead (ebilling-r1 task 095a review F1).</para>
    /// </remarks>
    public virtual async Task<bool> CallerHoldsPrivilegeAsync(
        string? callerBearerToken,
        string privilegeName,
        CancellationToken ct = default) =>
        await CallerPrivilegeAnswerAsync(callerBearerToken, privilegeName, ct).ConfigureAwait(false) == CallerPrivilegeAnswer.Held;

    /// <summary>
    /// The question of <see cref="CallerHoldsPrivilegeAsync"/> with a three-state answer: held, not held (Dataverse answered and the
    /// privilege is not among the caller's), or <see cref="CallerPrivilegeAnswer.Faulted"/> (no complete answer).
    /// </summary>
    /// <remarks>
    /// <para>Added by ebilling-r1 task 095a review F1 (uac-r2 binding: a route must never answer the no-match 404 when it could not
    /// decide). <c>GET /api/finance/invoice-submissions?internetMessageId=</c> asks its table-level Read through this method, so an
    /// OBO, WhoAmI or privilege-read fault is a 503 there and only a real "not held" is the uniform 404. Since #4351 every route of
    /// <c>FinanceAuthorizationFilter</c> asks it. <see cref="CallerHoldsPrivilegeAsync"/> maps a fault to <c>false</c>: the logic below is
    /// the one body of both.</para>
    /// <para><b>Faulted</b>: no usable privilege name, no caller token, OBO or the environment URL not configured, a failed OBO
    /// exchange, an unresolved caller systemuser, a non-success response, a success response that cannot be read, or an exception. <b>NotHeld</b>: a success response that
    /// does not list the privilege (<see cref="ResponseGrantsPrivilege"/>: an empty array or another privilege).
    /// A request cancelled during the privilege read throws; one cancelled during the OBO exchange or WhoAmI is Faulted.</para>
    /// </remarks>
    public virtual async Task<CallerPrivilegeAnswer> CallerPrivilegeAnswerAsync(
        string? callerBearerToken,
        string privilegeName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(privilegeName)
            || string.IsNullOrWhiteSpace(callerBearerToken) || !OboAvailable || string.IsNullOrEmpty(_environmentUrl))
        {
            _logger.LogWarning(
                "[{Marker}] Privilege check {Privilege} cannot run: hasToken={HasToken}, canDoObo={CanDoObo}, " +
                "hasEnvironmentUrl={HasEnvironmentUrl}. Denying (fail closed).",
                FallbackMarker, privilegeName, !string.IsNullOrWhiteSpace(callerBearerToken), OboAvailable,
                !string.IsNullOrEmpty(_environmentUrl));

            return CallerPrivilegeAnswer.Faulted;
        }

        var dataverseToken = await ExchangeForDataverseTokenAsync(
            callerBearerToken, $"privilege {privilegeName}", ct).ConfigureAwait(false);
        if (dataverseToken is null)
        {
            return CallerPrivilegeAnswer.Faulted;
        }

        var callerSystemUserId = await ResolveCallerSystemUserIdAsync(dataverseToken, ct).ConfigureAwait(false);
        if (callerSystemUserId is null)
        {
            return CallerPrivilegeAnswer.Faulted;
        }

        var names = JsonSerializer.Serialize(new[] { privilegeName });
        var url = $"{_environmentUrl}/api/data/v9.2/systemusers({callerSystemUserId.Value})"
                  + "/Microsoft.Dynamics.CRM.RetrieveUserSetOfPrivilegesByNames(PrivilegeNames=@p1)"
                  + $"?@p1={Uri.EscapeDataString(names)}";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", dataverseToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "[{Marker}] RetrieveUserSetOfPrivilegesByNames returned {StatusCode} for {Privilege}. Denying.",
                    FallbackMarker, (int)response.StatusCode, privilegeName);
                return CallerPrivilegeAnswer.Faulted;
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (ReadPrivilegeResponse(body, privilegeName) is not { } holds)
            {
                // 095a review K2: a 2xx whose body is no privilege answer decided nothing, so it is a fault, not a NotHeld.
                _logger.LogWarning(
                    "[{Marker}] RetrieveUserSetOfPrivilegesByNames answered with an unreadable body for {Privilege}. Denying.",
                    FallbackMarker, privilegeName);
                return CallerPrivilegeAnswer.Faulted;
            }

            _logger.LogInformation("[DELEGATION] Caller holds {Privilege}: {Holds}", privilegeName, holds);
            return holds ? CallerPrivilegeAnswer.Held : CallerPrivilegeAnswer.NotHeld;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[{Marker}] RetrieveUserSetOfPrivilegesByNames threw for {Privilege}. Denying.", FallbackMarker, privilegeName);
            return CallerPrivilegeAnswer.Faulted;
        }
    }

    /// <summary>
    /// Reads a <c>RetrieveUserSetOfPrivilegesByNames</c> response: <c>true</c> only when its
    /// <c>RolePrivileges</c> array names <paramref name="privilegeName"/> (any depth). Anything else —
    /// an empty array, a different privilege, a missing array, malformed JSON — is <c>false</c>.
    /// </summary>
    /// <remarks>Pure and <c>internal</c> so the wire-format reading is assertable without a transport mock
    /// (ADR-038 ban B1) — the same reason as <see cref="NotFoundRetryDelay"/>. Response shape verified against
    /// spaarkedev1 2026-10-01 (read-only): <c>{"RolePrivileges":[{"Depth":"Deep","PrivilegeName":"prvCreatesprk_Invoice",…}]}</c>.</remarks>
    internal static bool ResponseGrantsPrivilege(string? responseBody, string privilegeName) =>
        ReadPrivilegeResponse(responseBody, privilegeName) ?? false;

    /// <summary>
    /// <see cref="ResponseGrantsPrivilege"/> that tells an unreadable body apart: <c>true</c> or <c>false</c> when the body
    /// carries a <c>RolePrivileges</c> array, <c>null</c> when it is empty, not JSON or has no such array (095a review K2), or when the
    /// privilege is not listed and an entry cannot be read (#4351).
    /// </summary>
    internal static bool? ReadPrivilegeResponse(string? responseBody, string privilegeName)
    {
        if (string.IsNullOrWhiteSpace(responseBody) || string.IsNullOrWhiteSpace(privilegeName))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            if (!document.RootElement.TryGetProperty("RolePrivileges", out var privileges)
                || privileges.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var everyEntryRead = true;
            foreach (var privilege in privileges.EnumerateArray())
            {
                if (privilege.ValueKind != JsonValueKind.Object
                    || !privilege.TryGetProperty("PrivilegeName", out var name)
                    || name.ValueKind != JsonValueKind.String)
                {
                    everyEntryRead = false;
                    continue;
                }

                if (string.Equals(name.GetString(), privilegeName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            // An entry that cannot be read could be the privilege asked for, so "not held" was not established (#4351).
            return everyEntryRead ? false : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Log value naming which path answered a write confirmation: app-only, naming the resolved systemuser.</summary>
    internal const string AppOnlyNamedPrincipalPath = "app-only-named-principal";

    /// <summary>
    /// The most an app-only, named-principal question may take, 404 re-asks included (task 036): past it the question is
    /// unanswered (<see langword="null"/>; the write gate's retry-able 503, fix round 4 F1) instead of holding the write
    /// request open on a slow Dataverse. The re-asks wait on the linked token, so the bound cuts a re-ask short. Linked to
    /// the caller's token, so the caller's own cancellation still wins and is rethrown.
    /// </summary>
    internal static readonly TimeSpan AppOnlyQuestionTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The timeout the app-only questions apply (<see cref="AppOnlyQuestionTimeout"/>); a test seam.</summary>
    protected virtual TimeSpan AppOnlyTimeout => AppOnlyQuestionTimeout;

    /// <summary>
    /// <see cref="GetCallerRightsAsync"/>'s question — what rights does this person hold on this record — asked APP-ONLY,
    /// as the BFF application user, naming the person: <c>RetrievePrincipalAccess</c> with <c>Principal =
    /// systemusers(<paramref name="principalSystemUserId"/>)</c> (the existing
    /// <see cref="DataverseWebApiService.RetrievePrincipalRightsOrUnknownAsync"/>, which also impersonates that user like the
    /// A5 read). <see langword="null"/> when Dataverse gave no answer about the user (task 036 fix round 4, F1).
    /// </summary>
    /// <remarks>
    /// <para><b>The <c>/api/v1/external</c> write confirmation, for every systemuser</b> (task 036 option C, owner
    /// 2026-10-20, widening decision (a) of 2026-10-18 from WorkforceHome-linked users): ADR-028 forbids OBO on that plane,
    /// so the question is never asked with the caller's token there. Same trust basis as the A5 impersonated read:
    /// <paramref name="principalSystemUserId"/> is the id the authenticated identity was resolved to, never client-supplied,
    /// and Dataverse answers from that user's own roles, teams and shares.</para>
    /// <para>The class remarks' warning still holds — here the identity IS data, so the caller must pass the RESOLVED
    /// principal's id and nothing else.</para>
    /// <para><b>A 404 is re-asked</b> on <see cref="NotFoundRetryDelay"/>'s schedule, as the OBO question does: a write
    /// confirmed seconds after the record was created may ask before it has replicated. A 403 is answered at once. The
    /// re-asks run inside <see cref="AppOnlyQuestionTimeout"/>.</para>
    /// <para><b>An answer, or <see langword="null"/>; never throws</b>. An ANSWER is Dataverse's word about the user: the
    /// rights it returned, or <see cref="AccessRights.None"/> for its "no access" (a 404 after the re-asks, or a 403
    /// access-check code). <see cref="Guid.Empty"/> or a blank entity set is <see cref="AccessRights.None"/> too: there is
    /// no systemuser or record to ask about. Everything else is <see langword="null"/>, because Dataverse said nothing about
    /// the user: no app-only client, a 403 that is NOT an access answer (an impersonation fault such as <c>0x8004A110</c>,
    /// an unrecognised code), a throttle or 5xx, a transport fault, an unreadable answer, or
    /// <see cref="AppOnlyQuestionTimeout"/>. A write gate answers <see langword="null"/> with a retry-able 503, never a
    /// "no access" 403, and never grants on it (fix round 4, F1). Each is logged as a Warning naming the fault, never as
    /// the user's rights. Uncached, like the OBO question. Only the caller's own cancellation is rethrown.</para>
    /// </remarks>
    public virtual async Task<AccessRights?> GetPrincipalRightsAppOnlyOrUnknownAsync(
        Guid principalSystemUserId,
        string entitySet,
        Guid recordId,
        CancellationToken ct = default)
    {
        if (principalSystemUserId == Guid.Empty || string.IsNullOrWhiteSpace(entitySet))
        {
            _logger.LogWarning(
                "[{Marker}] App-only rights check has nothing to ask for {EntitySet}({RecordId}): hasPrincipal={HasPrincipal}. " +
                "No rights (fail closed, task 036 decision a).",
                FallbackMarker, entitySet, recordId, principalSystemUserId != Guid.Empty);
            return AccessRights.None;
        }

        if (_appOnlyDataverse is null)
        {
            _logger.LogWarning(
                "[{Marker}] App-only rights check cannot run for {EntitySet}({RecordId}): no app-only Dataverse client is " +
                "configured. Unanswered (task 036 fix round 4, F1); nothing is granted on it.",
                FallbackMarker, entitySet, recordId);
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AppOnlyTimeout);
        try
        {
            var answer = await _appOnlyDataverse
                .RetrievePrincipalRightsOrUnknownAsync(
                    principalSystemUserId, entitySet, recordId, timeout.Token,
                    reaskOnNotFound: (attemptsMade, token) => ReaskAfterNotFoundAsync(entitySet, recordId, attemptsMade, token))
                .ConfigureAwait(false);

            if (answer is not { } rights)
            {
                _logger.LogWarning(
                    "[{Marker}] App-only RetrievePrincipalAccess for systemuser {SystemUserId} on {EntitySet}({RecordId}) " +
                    "answered a fault, not an access answer (UNKNOWN, e.g. the application user lacks " +
                    "prvActOnBehalfOfAnotherUser, 0x8004A110). Unanswered (task 036 fix round 4, F1); this is not a " +
                    "refusal by the user's roles.",
                    FallbackMarker, principalSystemUserId, entitySet, recordId);
                return null;
            }

            _logger.LogInformation(
                "[DELEGATION] Rights of systemuser {SystemUserId} on {EntitySet}({RecordId}) via {Path}: {AccessRights}",
                principalSystemUserId, entitySet, recordId, AppOnlyNamedPrincipalPath, rights);
            return rights;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[{Marker}] App-only RetrievePrincipalAccess for systemuser {SystemUserId} on {EntitySet}({RecordId}) did not " +
                "answer within {TimeoutSeconds}s. Unanswered (task 036 fix round 4, F1).",
                FallbackMarker, principalSystemUserId, entitySet, recordId, AppOnlyTimeout.TotalSeconds);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[{Marker}] App-only RetrievePrincipalAccess for systemuser {SystemUserId} on {EntitySet}({RecordId}) failed. " +
                "Unanswered (task 036 fix round 4, F1).",
                FallbackMarker, principalSystemUserId, entitySet, recordId);
            return null;
        }
    }

    /// <summary>
    /// <see cref="GetPrincipalRightsAppOnlyOrUnknownAsync"/> in the old shape: an unanswered question is
    /// <see cref="AccessRights.None"/> (fail closed). For a caller with no "try again" to offer; a write gate asks
    /// <see cref="GetPrincipalRightsAppOnlyOrUnknownAsync"/>, so a Dataverse fault is not shown as a denial.
    /// </summary>
    public async Task<AccessRights> GetPrincipalRightsAppOnlyAsync(
        Guid principalSystemUserId,
        string entitySet,
        Guid recordId,
        CancellationToken ct = default) =>
        await GetPrincipalRightsAppOnlyOrUnknownAsync(principalSystemUserId, entitySet, recordId, ct).ConfigureAwait(false)
        ?? AccessRights.None;

    /// <summary>
    /// <see cref="CallerHoldsPrivilegeAsync"/>'s question — does this person hold the named table privilege — asked
    /// APP-ONLY, naming the person: <c>systemusers(<paramref name="principalSystemUserId"/>)/RetrieveUserSetOfPrivilegesByNames</c>
    /// (<see cref="DataverseWebApiService.PrincipalHoldsPrivilegeAsync"/>). <paramref name="privilegeName"/> is sent exactly
    /// as given (Dataverse privilege names are case-sensitive): the same live names the OBO path asks.
    /// <see langword="null"/> when Dataverse gave no answer (task 036 fix round 4, F1).
    /// </summary>
    /// <remarks>Same scope, trust basis and contract as <see cref="GetPrincipalRightsAppOnlyOrUnknownAsync"/>: every
    /// systemuser's <c>/api/v1/external</c> child-create confirmation (task 036 option C); uncached. <see cref="Guid.Empty"/>
    /// or a blank name is <c>false</c> (nothing to ask). No app-only client, a fault (any non-success, an impersonation
    /// fault included), an unreadable answer or <see cref="AppOnlyQuestionTimeout"/> is <see langword="null"/>, logged as a
    /// Warning and never read as "not held"; only the caller's own cancellation is rethrown.</remarks>
    public virtual async Task<bool?> PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync(
        Guid principalSystemUserId,
        string privilegeName,
        CancellationToken ct = default)
    {
        if (principalSystemUserId == Guid.Empty || string.IsNullOrWhiteSpace(privilegeName))
        {
            _logger.LogWarning(
                "[{Marker}] App-only privilege check {Privilege} has nothing to ask: hasPrincipal={HasPrincipal}. Not held " +
                "(fail closed, task 036 decision a).",
                FallbackMarker, privilegeName, principalSystemUserId != Guid.Empty);
            return false;
        }

        if (_appOnlyDataverse is null)
        {
            _logger.LogWarning(
                "[{Marker}] App-only privilege check {Privilege} cannot run: no app-only Dataverse client is configured. " +
                "Unanswered (task 036 fix round 4, F1); nothing is granted on it.",
                FallbackMarker, privilegeName);
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AppOnlyTimeout);
        try
        {
            var holds = await _appOnlyDataverse
                .PrincipalHoldsPrivilegeAsync(principalSystemUserId, privilegeName, timeout.Token).ConfigureAwait(false);

            _logger.LogInformation(
                "[DELEGATION] Systemuser {SystemUserId} holds {Privilege} via {Path}: {Holds}",
                principalSystemUserId, privilegeName, AppOnlyNamedPrincipalPath, holds);
            return holds;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[{Marker}] App-only RetrieveUserSetOfPrivilegesByNames for systemuser {SystemUserId} ({Privilege}) did not " +
                "answer within {TimeoutSeconds}s. Unanswered (task 036 fix round 4, F1).",
                FallbackMarker, principalSystemUserId, privilegeName, AppOnlyTimeout.TotalSeconds);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[{Marker}] App-only RetrieveUserSetOfPrivilegesByNames for systemuser {SystemUserId} ({Privilege}) failed. " +
                "Unanswered (task 036 fix round 4, F1).",
                FallbackMarker, principalSystemUserId, privilegeName);
            return null;
        }
    }

    /// <summary>
    /// <see cref="PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync"/> in the old shape: an unanswered question is <c>false</c>
    /// (fail closed). A write gate asks <see cref="PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync"/> instead.
    /// </summary>
    public async Task<bool> PrincipalHoldsPrivilegeAppOnlyAsync(
        Guid principalSystemUserId,
        string privilegeName,
        CancellationToken ct = default) =>
        await PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync(principalSystemUserId, privilegeName, ct).ConfigureAwait(false)
        ?? false;

    /// <summary>
    /// <see cref="GetPrincipalRightsAppOnlyOrUnknownAsync"/>'s re-ask of a 404: waits <see cref="NotFoundRetryDelay"/> and
    /// answers <c>true</c> (ask again), or <c>false</c> once the schedule is exhausted — the OBO question's replication-lag
    /// schedule, shared rather than copied. <paramref name="ct"/> must be the question's LINKED token, so
    /// <see cref="AppOnlyQuestionTimeout"/> cuts the wait short (fix round 4, K6).
    /// </summary>
    private async Task<bool> ReaskAfterNotFoundAsync(string entitySet, Guid recordId, int attemptsMade, CancellationToken ct)
    {
        if (NotFoundRetryDelay(attemptsMade) is not { } delay)
            return false;

        _logger.LogInformation(
            "[DELEGATION] App-only {EntitySet}({RecordId}) answered 404 on attempt {Attempt} — asking again in {DelayMs}ms.",
            entitySet, recordId, attemptsMade, delay.TotalMilliseconds);
        await DelayAsync(delay, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Exchanges the caller's bearer token for a Dataverse token on their behalf, or <c>null</c> on
    /// any failure (already logged).
    /// </summary>
    /// <param name="callerBearerToken">The caller's bearer token.</param>
    /// <param name="context">What the exchange is for — log context only, never a decision input.</param>
    /// <param name="ct">Cancellation token.</param>
    protected virtual async Task<string?> ExchangeForDataverseTokenAsync(
        string callerBearerToken,
        string context,
        CancellationToken ct)
    {
        try
        {
            // Asked PER EXCHANGE rather than held in a field. The provider owns the one client cache
            // and re-evaluates the credential order when a suppressed higher-priority credential
            // recovers; caching the client here would pin this path to a fallback after a single blip.
            var cca = await _confidentialClients!
                .GetClientAsync(_tenantId!, _clientId!, ct)
                .ConfigureAwait(false);

            var result = await cca.AcquireTokenOnBehalfOf(
                    new[] { $"{_environmentUrl}/.default" },
                    new UserAssertion(callerBearerToken))
                .ExecuteAsync(ct)
                .ConfigureAwait(false);

            return result.AccessToken;
        }
        catch (MsalException ex)
        {
            // ADR-015: MSAL error CODE only — never the assertion or token material.
            _logger.LogWarning(
                "[{Marker}] OBO exchange failed ({ErrorCode}) for {Context}. Denying.",
                FallbackMarker, ex.ErrorCode, context);

            return null;
        }
        catch (InvalidOperationException ex)
        {
            // IConfidentialClientProvider's contract: every configured credential was exhausted. That
            // is a CONFIGURATION fault, not an exchange fault, and it is caught separately so the log
            // distinguishes "the credential order produced nothing" from "Entra rejected the
            // assertion" — the two need different operator responses, and the generic catch below
            // would flatten them into one message.
            _logger.LogWarning(
                "[{Marker}] No usable confidential credential for {Context}: {Message}. Denying.",
                FallbackMarker, context, ex.Message);

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[{Marker}] OBO exchange threw for {Context}. Denying.", FallbackMarker, context);

            return null;
        }
    }

    /// <summary>
    /// The caller's Dataverse <c>systemuserid</c>, via <c>WhoAmI()</c> on the OBO token.
    /// </summary>
    /// <remarks>
    /// <c>WhoAmI</c> rather than an <c>azureactivedirectoryobjectid</c> lookup on purpose: under an OBO
    /// token it answers for the token's subject and nothing else, so the caller's identity cannot be
    /// mis-supplied. It also needs no privilege beyond being a user, and no oid→systemuser mapping
    /// that could silently miss (<see cref="DataverseAccessDataSource"/> returns
    /// <see cref="AccessRights.None"/> exactly there, which reads as "denied" rather than "unmapped").
    /// <para><b>Asked once per request</b> (ontology task 170, D-196). A successful answer is remembered for the rest of the
    /// request under exactly this token (<see cref="CallerWhoAmIMemo"/>), so the next question in the same request does not ask
    /// again; a failure is never remembered. Rights are not remembered: <c>RetrievePrincipalAccess</c> is asked every time.</para>
    /// </remarks>
    protected virtual async Task<Guid?> ResolveCallerSystemUserIdAsync(string dataverseToken, CancellationToken ct) =>
        (await AskWhoAmIAsync(dataverseToken, ct).ConfigureAwait(false)).SystemUserId;

    /// <summary>The one body of <see cref="ResolveCallerSystemUserIdAsync"/> and <see cref="GetCallerIdentityAsync"/>. A 403, a 404 or
    /// an empty id is Dataverse's answer that the token's person is no user there; every other failure is no answer (uac-r2, #5028).</summary>
    private async Task<CallerIdentityAnswer> AskWhoAmIAsync(string dataverseToken, CancellationToken ct)
    {
        if (CallerWhoAmIMemo.TryGetUserId(CallerWhoAmIMemo.CurrentRequest, _environmentUrl, dataverseToken, out var knownCaller))
            return CallerIdentityAnswer.Known(knownCaller);

        try
        {
            var (status, body) = await SendWhoAmIRequestAsync(dataverseToken, ct).ConfigureAwait(false);

            if (((int)status) < 200 || ((int)status) > 299)
            {
                _logger.LogWarning(
                    "[{Marker}] WhoAmI returned {StatusCode} for the delegation check. Denying.",
                    FallbackMarker, (int)status);

                return status is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound
                    ? CallerIdentityAnswer.Nobody
                    : CallerIdentityAnswer.NotAnswered;
            }

            using var document = JsonDocument.Parse(body);

            if (document.RootElement.TryGetProperty("UserId", out var userId) &&
                userId.ValueKind == JsonValueKind.String &&
                Guid.TryParse(userId.GetString(), out var systemUserId))
            {
                if (systemUserId == Guid.Empty)
                {
                    _logger.LogWarning("[{Marker}] WhoAmI succeeded but carried an empty UserId. Denying.", FallbackMarker);
                    return CallerIdentityAnswer.Nobody;
                }

                // Re-read at the point of use: the request may have ended during the await (the memo then no-ops).
                CallerWhoAmIMemo.Remember(CallerWhoAmIMemo.CurrentRequest, _environmentUrl, dataverseToken, document.RootElement);
                return CallerIdentityAnswer.Known(systemUserId);
            }

            _logger.LogWarning(
                "[{Marker}] WhoAmI succeeded but carried no usable UserId. Denying.", FallbackMarker);

            return CallerIdentityAnswer.NotAnswered;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{Marker}] WhoAmI threw during the delegation check. Denying.", FallbackMarker);
            return CallerIdentityAnswer.NotAnswered;
        }
    }

    /// <summary>
    /// One <c>WhoAmI()</c> GET under <paramref name="dataverseToken"/>: its status and, on success, its body (the wire seam,
    /// ontology task 170 — as <see cref="SendPrincipalAccessRequestAsync"/> is for task 064, so a test answers it from memory
    /// instead of a transport double, ADR-038, and counts it).
    /// </summary>
    protected virtual async Task<(System.Net.HttpStatusCode Status, string Body)> SendWhoAmIRequestAsync(
        string dataverseToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_environmentUrl}/api/data/v9.2/WhoAmI()");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", dataverseToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        var body = response.IsSuccessStatusCode
            ? await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)
            : string.Empty;
        return (response.StatusCode, body);
    }

    /// <summary>
    /// <c>GET systemusers({principal})/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(Target=@p1)</c>
    /// — the Dataverse function that answers "what rights does this principal hold on this record".
    /// </summary>
    /// <remarks>
    /// Same call shape task 005 introduced for documents, with the target entity set supplied rather
    /// than hard-coded — the one difference that makes it usable for a project / matter / work
    /// assignment. The response is a comma-separated rights string
    /// (<c>"ReadAccess,WriteAccess,..."</c>) parsed by <see cref="DataverseAccessRightsMapper"/>, the
    /// single place in the codebase that reads that wire format.
    /// </remarks>
    protected virtual async Task<AccessRights> RetrievePrincipalAccessAsync(
        string dataverseToken,
        Guid principalSystemUserId,
        string entitySet,
        Guid recordId,
        CancellationToken ct)
        // Unknown denies here: there is no read-probe fallback, because a read proves Read and Read is not licence to grant.
        => await RetrievePrincipalAccessOrUnknownAsync(dataverseToken, principalSystemUserId, entitySet, recordId, ct).ConfigureAwait(false)
           ?? AccessRights.None;

    /// <summary>
    /// The one <c>RetrievePrincipalAccess</c> exchange behind <see cref="RetrievePrincipalAccessAsync"/> (which reads an unknown as
    /// <see cref="AccessRights.None"/>) and <see cref="GetCallerRightsForRecordsOrUnknownAsync"/> (which keeps it): the rights for a 2xx,
    /// <see cref="AccessRights.None"/> for a 403 (Dataverse's access answer), <see langword="null"/> for any other status once the
    /// re-ask schedule is spent, a transport fault or an unreadable body. Only the caller's own cancellation is rethrown.
    /// With <paramref name="notFoundIsNoAccess"/> (<see cref="GetCallerRightsForAuthorizationGateOrUnknownAsync"/>) a 404 once the re-asks are
    /// spent is <see cref="AccessRights.None"/> too.
    /// </summary>
    private async Task<AccessRights?> RetrievePrincipalAccessOrUnknownAsync(
        string dataverseToken,
        Guid principalSystemUserId,
        string entitySet,
        Guid recordId,
        CancellationToken ct,
        bool notFoundIsNoAccess = false)
    {
        var target = $"{{\"@odata.id\":\"{entitySet}({recordId})\"}}";
        var url = $"{_environmentUrl}/api/data/v9.2/systemusers({principalSystemUserId})"
                  + $"/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(Target=@p1)"
                  + $"?@p1={Uri.EscapeDataString(target)}";

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (status, body) = await SendPrincipalAccessRequestAsync(url, dataverseToken, ct).ConfigureAwait(false);

                if (((int)status) < 200 || ((int)status) > 299)
                {
                    // "Not found" is the replication-lag signature: the wizard provisions seconds after
                    // creating the project, and a caller may grant on a record they just created. On an
                    // authorization gate a no-access 403 follows the same schedule, so an unknown id and a
                    // denied one take the same time (task 064; see NotFoundRetryDelay).
                    if (FollowsNotFoundSchedule(status, EqualizeNoAccessWithNotFound.Value) &&
                        NotFoundRetryDelay(attempt) is { } delay)
                    {
                        _logger.LogInformation(
                            "[DELEGATION] {EntitySet}({RecordId}) answered {StatusCode} on attempt {Attempt} — asking " +
                            "again in {DelayMs}ms.",
                            entitySet, recordId, (int)status, attempt, delay.TotalMilliseconds);

                        await DelayAsync(delay, ct).ConfigureAwait(false);
                        continue;
                    }

                    var accessAnswer = status == System.Net.HttpStatusCode.Forbidden
                        || (notFoundIsNoAccess && status == System.Net.HttpStatusCode.NotFound);
                    _logger.LogWarning(
                        "[{Marker}] RetrievePrincipalAccess returned {StatusCode} for {EntitySet}({RecordId}) " +
                        "after {Attempts} attempt(s): {Answer}.",
                        FallbackMarker, (int)status, entitySet, recordId, attempt,
                        accessAnswer ? "no access" : "unanswered (unknown; a rights decision denies)");

                    return accessAnswer ? AccessRights.None : null;
                }

                using var document = JsonDocument.Parse(body);

                var rightsString = document.RootElement.TryGetProperty("AccessRights", out var rights)
                    ? rights.GetString()
                    : null;

                // An absent or empty rights string is an authoritative "no rights", not a parse failure:
                // Dataverse answered, and the answer was nothing.
                var mapped = DataverseAccessRightsMapper.FromAccessRightsString(rightsString);

                _logger.LogInformation(
                    "[DELEGATION] Caller rights on {EntitySet}({RecordId}): {AccessRights}",
                    entitySet, recordId, mapped);

                return mapped;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "[{Marker}] RetrievePrincipalAccess threw for {EntitySet}({RecordId}): unanswered (unknown; a rights decision denies).",
                    FallbackMarker, entitySet, recordId);

                return null;
            }
        }
    }

    /// <summary>
    /// One <c>RetrievePrincipalAccess</c> GET: its status and body (the wire seam, task 064 — a test answers it from
    /// memory instead of a transport double, ADR-038).
    /// </summary>
    protected virtual async Task<(System.Net.HttpStatusCode Status, string Body)> SendPrincipalAccessRequestAsync(
        string url, string dataverseToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", dataverseToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (response.StatusCode, body);
    }

    /// <summary>The wait between re-asks (the seam a test replaces so it never really sleeps).</summary>
    protected virtual Task DelayAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, ct);

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
