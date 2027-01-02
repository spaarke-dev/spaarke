using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Tests.Api.Ai;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>
/// <c>tests/integration/auth/**</c> — authorization KEEP category (ADR-038 §2 path #1).
/// Pins issue #863: a chat session belongs to ONE user, and nobody else can reach it.
/// </summary>
/// <remarks>
/// <para>
/// <b>What was actually wrong.</b> A session carried a tenant and no owner. Task 059 closed the
/// cross-TENANT half. Within a tenant, every session-scoped route was open to every authenticated
/// user — and <c>GET /api/ai/chat/sessions</c> published the ids, titles and content previews needed
/// to use them. The mitigation recorded in <c>notes/059-tenant-header-decisions.md</c> §6a ("ids are
/// 128-bit random, so exploitation requires a leaked id") never held: the ids were listed.
/// </para>
/// <para>
/// <b>Why these tests assert on the DENIAL and not on a resolver.</b> Asserting that some helper
/// returns the right owner string stays green through the exact refactor that stops calling it.
/// Every test below states its assertion about the OTHER user's data — a session that must still
/// exist, a list that must not contain it — for the same reason the sibling tenant suite does
/// (see that directory's README).
/// </para>
/// <para>
/// <b>The positive control is not decoration.</b> A guard that denies everyone passes every negative
/// test in this file and is still broken; <see cref="Evaluate_ForTheOwner_Allows"/> is what stops
/// that shipping. Two things during #863 would have made these pass for the wrong reason: the
/// filter's first draft echoed the session id in its detail string (caught by an existing ADR-019
/// assertion on the dispatch route), and six fixtures minted a fresh oid per request.
/// </para>
/// <para>
/// <b>What is NOT covered here, and where it is.</b> The History-list owner predicate
/// (<c>c.ownerOid = @ownerOid</c>) is a Cosmos query, so behaviour-testing it needs an emulator this
/// suite does not have; it is covered structurally by
/// <c>SessionOwnershipGuardTests.Rule2</c>, which also asserts the <c>NOT IS_DEFINED</c> escape
/// hatch has not been added back. Only the service's own fail-closed guard is exercised below.
/// </para>
/// <para>
/// <b>Pre-fix behaviour.</b> There is nothing to run these against pre-fix: before #863
/// <c>ChatSession</c> had no owner field, so the denial tests do not compile against that tree
/// rather than failing against it. Stated plainly instead of implying a red-then-green run that did
/// not happen. What WAS observed red-then-green is
/// <c>SessionOwnershipGuardTests.Rule1</c>: removing one <c>.AddSessionOwnershipFilter()</c> line
/// turns it red, restoring it turns it green.
/// </para>
/// </remarks>
[Trait("category", "security-auth")]
public sealed class SessionOwnershipTests
{
    private const string Tenant = "aaaaaaaa-1111-2222-3333-444444444444";
    private const string OtherTenant = "bbbbbbbb-5555-6666-7777-888888888888";

    private static ChatSessionManager BuildManager()
        => new(
            cache: new InMemoryTenantCache(),
            dataverseRepository: new CapturingChatDataverseRepository(),
            logger: NullLogger<ChatSessionManager>.Instance,
            persistence: null,
            cleanupSignal: null);

    /// <summary>A caller authenticated in <paramref name="tenantId"/> as <paramref name="oid"/>.</summary>
    /// <remarks>
    /// <c>RequestServices</c> is populated deliberately. A bare <c>new DefaultHttpContext()</c>
    /// leaves it null even though the property is typed non-nullable, and no real request ever has
    /// it null — so the alternative "fix" (a <c>?.</c> in the filter) would be a defensive null
    /// check on a shape production cannot produce, added to satisfy a fixture. The fixture is the
    /// thing that was wrong (<c>bff-extensions.md</c> §F.2).
    /// </remarks>
    private static DefaultHttpContext ContextFor(string oid, string sessionId, string tenantId = Tenant)
    {
        var ctx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("oid", oid), new Claim("tid", tenantId)],
                authenticationType: "Test")),
            RequestServices = new ServiceCollection()
                .AddLogging()
                .BuildServiceProvider(),
        };
        ctx.Request.RouteValues["sessionId"] = sessionId;
        return ctx;
    }

    private static async Task<int?> StatusOf(IResult? result)
    {
        await Task.CompletedTask;
        return result is IStatusCodeHttpResult s ? s.StatusCode : null;
    }

    /// <summary>
    /// A <see cref="DefaultHttpContext"/> whose <c>RequestServices</c> routes every logger through
    /// <paramref name="logs"/>, so a test can assert what the filter SAID, not only what it answered.
    /// </summary>
    private static DefaultHttpContext ContextWithLogs(
        CollectingLoggerProvider logs, string oid, string? sessionRouteValue, string tenantId = Tenant)
    {
        var ctx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("oid", oid), new Claim("tid", tenantId)],
                authenticationType: "Test")),
            RequestServices = new ServiceCollection()
                .AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
                .BuildServiceProvider(),
        };
        if (sessionRouteValue is not null)
        {
            ctx.Request.RouteValues["sessionId"] = sessionRouteValue;
        }

        return ctx;
    }

    /// <summary>Entries the filter wrote — its logger category is <see cref="SessionOwnershipFilterMarker"/>.</summary>
    private static IReadOnlyList<CollectedLog> FilterLogs(CollectingLoggerProvider logs, LogLevel level)
        => logs.Entries
            .Where(e => e.Level == level && e.Category == typeof(SessionOwnershipFilterMarker).FullName)
            .ToList();

    // ─────────────────────────────────────────────────────────────────────────
    // The denial — the half #863 was missing
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Evaluate_ForADifferentUserInTheSameTenant_Denies404AndLeavesTheSessionIntact()
    {
        var manager = BuildManager();
        var victim = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);

        var result = await SessionOwnershipFilterExtensions.EvaluateAsync(
            ContextFor(TestSessionOwner.OtherOid, victim.SessionId), manager);

        // Reachability: stated about the VICTIM's session, so it cannot be satisfied by a check that
        // merely reports the right owner while still letting the request through.
        (await manager.GetSessionAsync(Tenant, victim.SessionId)).Should().NotBeNull(
            "a colleague in the same tenant must not be able to reach — and therefore delete, rename, " +
            "read or post into — another user's session");

        (await StatusOf(result)).Should().Be(404,
            "404, not 403: a 403 confirms the session id is real, which turns any id the caller can " +
            "guess or overhear into an existence oracle");
    }

    [Fact]
    public async Task Evaluate_ForADifferentUser_UsesTheSameAnswerAsAMissingSession()
    {
        // The two must be INDISTINGUISHABLE on the wire. If they ever diverge — different status,
        // different errorCode, different detail — the route becomes an oracle for which session ids
        // exist, and that is exactly what the 404-not-403 choice was made to prevent.
        var manager = BuildManager();
        var victim = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);

        var notYours = await SessionOwnershipFilterExtensions.EvaluateAsync(
            ContextFor(TestSessionOwner.OtherOid, victim.SessionId), manager);

        var doesNotExist = await SessionOwnershipFilterExtensions.EvaluateAsync(
            ContextFor(TestSessionOwner.OtherOid, "ffffffffffffffffffffffffffffffff"), manager);

        (await StatusOf(notYours)).Should().Be(await StatusOf(doesNotExist),
            "'not yours' and 'does not exist' must be the same answer");
    }

    [Fact]
    public async Task Evaluate_TheRefusal_CarriesItsTextCodeAndCorrelationId_AndNoSessionId()
    {
        var manager = BuildManager();
        var victim = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);
        var ctx = ContextFor(TestSessionOwner.OtherOid, victim.SessionId);
        ctx.TraceIdentifier = "trace-404";

        var result = await SessionOwnershipFilterExtensions.EvaluateAsync(ctx, manager);

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject.ProblemDetails;
        problem.Status.Should().Be(404);
        problem.Title.Should().Be("Not Found");
        problem.Detail.Should().Be("The chat session was not found.");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc7231#section-6.5.4");
        problem.Extensions["errorCode"].Should().Be(SessionOwnershipFilterExtensions.NotFoundOrNotOwnedErrorCode);
        problem.Extensions["correlationId"].Should().Be("trace-404");
    }

    [Fact]
    public async Task Evaluate_ForAPreIssue863SessionWithNoOwner_DeniesEveryone()
    {
        // The migration decision, made executable. A session written before OwnerOid existed matches
        // NOBODY. The tempting alternative — treat unowned as world-readable-within-the-tenant so
        // nobody loses their history — would preserve the disclosure on the oldest and most numerous
        // documents, which is the population most likely to still be live.
        var manager = BuildManager();
        var legacy = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);

        // Overwrite the cached copy with the pre-#863 shape: identical in every respect except that
        // it has no owner, which is exactly what a session persisted before the field looks like.
        await manager.UpdateSessionCacheAsync(legacy with { OwnerOid = null });

        foreach (var caller in new[] { TestSessionOwner.Oid, TestSessionOwner.OtherOid })
        {
            var result = await SessionOwnershipFilterExtensions.EvaluateAsync(
                ContextFor(caller, legacy.SessionId), manager);

            (await StatusOf(result)).Should().Be(404,
                $"an unowned (pre-#863) session must fail closed for {caller} as for everyone else");
        }
    }

    [Fact]
    public async Task Evaluate_ForACallerWithNoObjectIdClaim_Answers401NotAnUnfilteredPass()
    {
        // CallerResolution's contract: an unidentifiable caller is 401, never 403 — and, critically,
        // never a pass-through. An identity check that falls open when identity is absent is not a
        // check.
        var manager = BuildManager();
        var victim = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);

        var ctx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("tid", Tenant)], authenticationType: "Test")),
        };
        ctx.Request.RouteValues["sessionId"] = victim.SessionId;

        var result = await SessionOwnershipFilterExtensions.EvaluateAsync(ctx, manager);

        result.Should().NotBeNull("a caller with no oid must be refused, not allowed through");
        (await StatusOf(result)).Should().Be(401);
    }

    [Fact]
    public async Task Evaluate_ForTheRightOidInTheWrongTenant_Denies()
    {
        // Ownership does not override tenant isolation; it is layered on top of it. A shared oid
        // across tenants (a guest, or a B2B identity) must not reach into the other tenant.
        var manager = BuildManager();
        var victim = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);

        var result = await SessionOwnershipFilterExtensions.EvaluateAsync(
            ContextFor(TestSessionOwner.Oid, victim.SessionId, tenantId: OtherTenant), manager);

        (await manager.GetSessionAsync(Tenant, victim.SessionId)).Should().NotBeNull();
        (await StatusOf(result)).Should().Be(404);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Mutation-gap closers (issue #1800) — the branches no test reached
    // ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Evaluate_OnARouteWithNoSessionIdValue_Answers500AndLogsAnErrorInsteadOfPassingThrough(
        string? sessionRouteValue)
    {
        // The filter attached to a route that has no {sessionId} segment. Returning null here would
        // make the ownership guard silently inert on that route — the exact regression the branch
        // exists to prevent — so the answer must be a refusal, loudly logged.
        var manager = BuildManager();
        var logs = new CollectingLoggerProvider();
        var ctx = ContextWithLogs(logs, TestSessionOwner.Oid, sessionRouteValue);
        ctx.Request.Path = "/api/ai/chat/not-session-scoped";

        var result = await SessionOwnershipFilterExtensions.EvaluateAsync(ctx, manager);

        result.Should().NotBeNull("an unverifiable ownership check must refuse, not fall open");
        (await StatusOf(result)).Should().Be(500);
        ctx.Items.Should().NotContainKey(SessionOwnershipFilterExtensions.OwnedSessionItemKey,
            "nothing was verified, so nothing may be marked as owned");

        var errors = FilterLogs(logs, LogLevel.Error);
        errors.Should().ContainSingle("the misconfigured route must be reported at Error so it is noticed");
        errors[0].Message.Should().Contain("/api/ai/chat/not-session-scoped",
            "the log is how an operator finds WHICH route lost its {sessionId}");
    }

    [Fact]
    public async Task Evaluate_DenyLog_OwnedFieldSeparatesAnUnownedSessionFromAnotherUsersSession()
    {
        // The deny response is deliberately one 404. The warning log is the only place an operator can
        // tell "a legacy session nobody owns" (owned=false) from "someone probing a colleague's
        // session" (owned=true) during a tenant-isolation incident.
        var manager = BuildManager();
        var foreign = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);
        var legacy = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);
        await manager.UpdateSessionCacheAsync(legacy with { OwnerOid = null });

        var foreignLogs = new CollectingLoggerProvider();
        var foreignResult = await SessionOwnershipFilterExtensions.EvaluateAsync(
            ContextWithLogs(foreignLogs, TestSessionOwner.OtherOid, foreign.SessionId), manager);

        var legacyLogs = new CollectingLoggerProvider();
        var legacyResult = await SessionOwnershipFilterExtensions.EvaluateAsync(
            ContextWithLogs(legacyLogs, TestSessionOwner.OtherOid, legacy.SessionId), manager);

        (await StatusOf(foreignResult)).Should().Be(404);
        (await StatusOf(legacyResult)).Should().Be(404);

        var foreignWarning = FilterLogs(foreignLogs, LogLevel.Warning).Should().ContainSingle().Subject;
        var legacyWarning = FilterLogs(legacyLogs, LogLevel.Warning).Should().ContainSingle().Subject;

        foreignWarning.State["IsOwned"].Should().Be(true,
            "the session has an owner and it is not the caller");
        legacyWarning.State["IsOwned"].Should().Be(false,
            "a pre-#863 session has no owner at all — the one fact that separates it from a probe");
        foreignWarning.State["SessionId"].Should().Be(foreign.SessionId);
        foreignWarning.State["TenantId"].Should().Be(Tenant);
        foreignWarning.State["ErrorCode"].Should().Be(SessionOwnershipFilterExtensions.NotFoundOrNotOwnedErrorCode);
    }

    [Fact]
    public async Task Evaluate_ForTheOwner_WritesNoDenyWarning()
    {
        // Positive control for the log assertions above: a log that fires on every request would satisfy
        // them and bury the one line an operator needs.
        var manager = BuildManager();
        var mine = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);
        var logs = new CollectingLoggerProvider();

        var result = await SessionOwnershipFilterExtensions.EvaluateAsync(
            ContextWithLogs(logs, TestSessionOwner.Oid, mine.SessionId), manager);

        result.Should().BeNull();
        FilterLogs(logs, LogLevel.Warning).Should().BeEmpty();
        FilterLogs(logs, LogLevel.Error).Should().BeEmpty();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // A session store that cannot be read (issue #1821): on a route that reports faults it is a 503,
    // never "no such session", which the client would take for a deleted conversation
    // ─────────────────────────────────────────────────────────────────────────

    private const string UnreadableSessionId = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task Evaluate_OnAFaultReportingRoute_WhenTheStoreCannotBeRead_Answers503AndLogsIt()
    {
        var logs = new CollectingLoggerProvider();
        var ctx = FaultReporting(ContextWithLogs(logs, TestSessionOwner.Oid, UnreadableSessionId));
        ctx.TraceIdentifier = "trace-503";
        var fault = new TimeoutException("store down");

        var result = await SessionOwnershipFilterExtensions.EvaluateAsync(ctx, new UnreadableSessionManager(fault));

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject.ProblemDetails;
        problem.Status.Should().Be(503);
        problem.Title.Should().Be("Service Unavailable");
        problem.Detail.Should().Be("The chat session could not be read right now. Try again shortly.");
        problem.Extensions["errorCode"].Should().Be("session.store-unavailable");
        problem.Extensions["correlationId"].Should().Be("trace-503");
        ctx.Items.Should().NotContainKey(SessionOwnershipFilterExtensions.OwnedSessionItemKey,
            "ownership was not established");

        var warning = FilterLogs(logs, LogLevel.Warning).Should().ContainSingle().Subject;
        warning.Message.Should().Be(
            $"Session {UnreadableSessionId} (tenant={Tenant}) could not be read, corr=trace-503. " +
            "Answered 503 with errorCode=session.store-unavailable.");
    }

    [Fact]
    public async Task Evaluate_OnAFaultReportingRoute_AnErrorThatIsNoStoreFault_IsNotAnsweredAsOne()
    {
        // "Try again shortly" would be untrue of a defect in the code, and would hide it.
        var ctx = FaultReporting(ContextFor(TestSessionOwner.Oid, UnreadableSessionId));
        var manager = new UnreadableSessionManager(new InvalidOperationException("a defect"));

        var act = () => SessionOwnershipFilterExtensions.EvaluateAsync(ctx, manager);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("a defect");
    }

    [Fact]
    public async Task Evaluate_OnAnyOtherRoute_WhenTheStoreCannotBeRead_AnswersTheSame404AsAMissingSession()
    {
        var ctx = ContextFor(TestSessionOwner.Oid, UnreadableSessionId);

        var result = await SessionOwnershipFilterExtensions.EvaluateAsync(
            ctx, new UnreadableSessionManager(new TimeoutException("store down")));

        (await StatusOf(result)).Should().Be(404, "only a route that declares it reports store faults answers 503");
    }

    [Fact]
    public async Task FindOwnedSession_WhenTheRefusalIsExpected_SaysSoAtDebugAndRaisesNoDenyWarning()
    {
        // The lookup by Analysis goes through sessions of other people. A warning for each would bury the
        // one that means somebody named a colleague's session.
        var manager = BuildManager();
        var foreign = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);
        var logs = new CollectingLoggerProvider();
        var ctx = ContextWithLogs(logs, TestSessionOwner.OtherOid, foreign.SessionId);
        ctx.TraceIdentifier = "trace-skip";

        var found = await SessionOwnershipFilterExtensions.FindOwnedSessionAsync(
            ctx, manager, Tenant, foreign.SessionId, TestSessionOwner.OtherOid, refusalIsExpected: true);

        found.Should().BeNull("the refusal is quieter, not weaker");
        FilterLogs(logs, LogLevel.Warning).Should().BeEmpty();
        FilterLogs(logs, LogLevel.Debug).Should().ContainSingle().Which.Message.Should().Be(
            $"Session {foreign.SessionId} (tenant={Tenant}) is not the caller's own; skipped by the lookup, corr=trace-skip");
    }

    /// <summary>The same request on a route that carries <see cref="ReportsSessionStoreFaults"/>.</summary>
    private static DefaultHttpContext FaultReporting(DefaultHttpContext ctx)
    {
        ctx.SetEndpoint(new Endpoint(
            requestDelegate: null, new EndpointMetadataCollection(new ReportsSessionStoreFaults()), "fault-reporting route"));
        return ctx;
    }

    /// <summary>A store that cannot be read: the reporting read throws, the ordinary read answers "no session", as in production.</summary>
    private sealed class UnreadableSessionManager(Exception fault) : ChatSessionManager(
        new InMemoryTenantCache(),
        new CapturingChatDataverseRepository(),
        NullLogger<ChatSessionManager>.Instance,
        persistence: null,
        cleanupSignal: null)
    {
        public override Task<ChatSession?> GetSessionAsync(string tenantId, string sessionId, CancellationToken ct = default) =>
            Task.FromResult<ChatSession?>(null);

        internal override Task<ChatSession?> GetSessionReportingFaultsAsync(
            string tenantId, string sessionId, CancellationToken ct = default) =>
            Task.FromException<ChatSession?>(fault);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // The positive control — a guard that denies everyone is also broken
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Evaluate_ForTheOwner_Allows()
    {
        var manager = BuildManager();
        var mine = await manager.CreateSessionAsync(Tenant, TestSessionOwner.Oid, documentId: null);

        var ctx = ContextFor(TestSessionOwner.Oid, mine.SessionId);
        var result = await SessionOwnershipFilterExtensions.EvaluateAsync(ctx, manager);

        result.Should().BeNull(
            "null means 'allow'. Without this, a filter that denied every request would satisfy every "
            + "other test in this file and lock every user out of their own conversations");

        // The session the filter just read is handed to the filters after it, so a turn reads it once
        // (AiAuthorizationFilter.ReadRouteSessionAsync takes it from here before falling back to a re-read).
        ctx.Items.Should().ContainKey(SessionOwnershipFilterExtensions.OwnedSessionItemKey);
        var shared = ctx.Items[SessionOwnershipFilterExtensions.OwnedSessionItemKey].Should().BeOfType<ChatSession>().Subject;
        shared.SessionId.Should().Be(mine.SessionId);
        shared.OwnerOid.Should().Be(TestSessionOwner.Oid);
    }

    [Fact]
    public async Task ListRecentSessions_ForAnUnidentifiableCaller_ReturnsNothingRatherThanTheTenantList()
    {
        // The service's own fail-closed guard, behind the endpoint's 401. It matters because the
        // pre-#863 method had NO owner parameter at all: any call reaching it returned the whole
        // tenant. If a future caller forgets to resolve the oid and passes empty, the answer must be
        // "nothing", never "everything" — the failure mode that made this a disclosure rather than
        // just a missing check.
        // Cosmos deliberately null: the guard must return before anything touches the container.
        // If a future edit moves the check below GetContainer(), this NREs — which is the right
        // failure, because a guard that runs after the query is not a guard.
        var service = new Sprk.Bff.Api.Services.Ai.Sessions.SessionPersistenceService(
            new InMemoryTenantCache(),
            cosmosClient: null!,
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["CosmosPersistence:Endpoint"] = "https://unused.documents.azure.com:443/",
                    ["CosmosPersistence:DatabaseName"] = "spaarke-ai",
                })
                .Build(),
            NullLogger<Sprk.Bff.Api.Services.Ai.Sessions.SessionPersistenceService>.Instance,
            contextEventEmitter: new Moq.Mock<Sprk.Bff.Api.Services.Ai.Telemetry.IContextEventEmitter>().Object);

        var result = await service.ListRecentSessionsAsync(Tenant, ownerOid: "", limit: 10);

        result.Should().BeEmpty(
            "an unidentifiable caller gets NOTHING — the pre-#863 shape returned the tenant's entire "
            + "session list, ids and content previews included");
    }

    [Fact]
    public async Task CreateSession_WithoutAnOwner_IsRefusedRatherThanMintedUnowned()
    {
        // An unowned session fails closed for everyone — including the person who just created it.
        // So minting one is not a lax default; it is a session that is broken on arrival. The
        // required-parameter + ThrowIfNullOrWhiteSpace pairing is what makes that unrepresentable.
        var manager = BuildManager();

        var act = async () => await manager.CreateSessionAsync(Tenant, "  ", documentId: null);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Ownership must survive the warm tier
    //
    // Deliberately NOT tested here. The obvious test — reflect over the private mapper pair and
    // round-trip a session — is banned by ADR-038 B8 (internal-method access via reflection), and
    // the ban is right: it would couple this suite to two private method names. The invariant is
    // covered structurally instead by SessionOwnershipGuardTests.Rule3, which asserts BOTH
    // directions of the mapping are present and names the consequence of losing either (an evicted
    // session becomes inaccessible to its own owner). Recorded here rather than left as a silent
    // gap, because "ownership survives eviction" is a real risk and a reader deserves to know where
    // it is checked.
    // ─────────────────────────────────────────────────────────────────────────
}

/// <summary>One captured log call: category, level, rendered message and the structured key/values.</summary>
internal sealed record CollectedLog(
    string Category, LogLevel Level, string Message, IReadOnlyDictionary<string, object?> State);

/// <summary>
/// Collects every log call so a test can assert the STRUCTURED values (for example <c>IsOwned</c>) that an
/// operator's log query filters on, not just a substring of the rendered text.
/// </summary>
internal sealed class CollectingLoggerProvider : ILoggerProvider
{
    private readonly List<CollectedLog> _entries = [];

    public IReadOnlyList<CollectedLog> Entries
    {
        get
        {
            lock (_entries)
            {
                return _entries.ToList();
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Collector(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Collector(CollectingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> kvs
                ? kvs.ToDictionary(kv => kv.Key, kv => kv.Value)
                : new Dictionary<string, object?>();

            lock (owner._entries)
            {
                owner._entries.Add(new CollectedLog(category, logLevel, formatter(state, exception), values));
            }
        }
    }
}
