using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Xunit;

namespace Sprk.Bff.Api.Tests.Filters;

/// <summary>
/// The caller side of <see cref="InternalPlaneDocumentNarrowing"/>: which token the externality lookup runs under
/// (<see cref="InternalPlaneDocumentNarrowing.ForCallerAsync"/>, GitHub #3699), the fail-closed warning a failed lookup logs
/// (<see cref="InternalPlaneDocumentNarrowing.ClassifyCallerAsync"/>), and what
/// <see cref="CallerDocumentVisibility.Unanswered"/> answers. Mutation alert #1821: these were the surviving mutants of the
/// file; the route-level tests that reach them are contract tests, which the nightly mutation run does not select.
/// </summary>
public class InternalPlaneDocumentNarrowingCallerTests
{
    private const string Surface = "unit-1821";

    private readonly Mock<ICallerSystemUserResolver> _caller = new();
    private readonly Mock<ISystemUserIdentityResolver> _identity = new();
    private readonly CapturingLogger _log = new();

    private DefaultHttpContext Http(CancellationToken requestAborted = default)
    {
        var services = new ServiceCollection()
            .AddSingleton(_caller.Object)
            .AddSingleton(_identity.Object)
            .BuildServiceProvider();
        return new DefaultHttpContext
        {
            RequestServices = services,
            RequestAborted = requestAborted,
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("oid", Guid.NewGuid().ToString()) }, "unit-test")),
        };
    }

    /// <summary>An internal systemuser: resolved, not flagged. Records the token each lookup was given.</summary>
    private List<CancellationToken> InternalCaller()
    {
        var tokens = new List<CancellationToken>();
        var systemUserId = Guid.NewGuid();
        _caller
            .Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Callback<ClaimsPrincipal?, CancellationToken>((_, ct) => tokens.Add(ct))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(systemUserId.ToString()));
        _identity
            .Setup(i => i.IsExternalAsync(systemUserId, It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>((_, ct) => tokens.Add(ct))
            .ReturnsAsync(false);
        return tokens;
    }

    // ── the token the lookup runs under ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Without_a_token_the_lookup_runs_under_the_requests_RequestAborted()
    {
        using var aborted = new CancellationTokenSource();
        var tokens = InternalCaller();

        var visibility = await InternalPlaneDocumentNarrowing.ForCallerAsync(
            Http(aborted.Token), [Guid.NewGuid().ToString()], Surface, _log);

        visibility.Narrowed.Should().BeFalse("an internal systemuser is not narrowed");
        tokens.Should().HaveCount(2, "the systemuser lookup and the external-flag read")
            .And.OnlyContain(ct => ct == aborted.Token, "an aborted request must stop the lookup, not CancellationToken.None");
    }

    [Fact]
    public async Task With_a_token_the_lookup_runs_under_that_token_not_RequestAborted()
    {
        using var aborted = new CancellationTokenSource();
        using var limit = new CancellationTokenSource();
        var tokens = InternalCaller();

        await InternalPlaneDocumentNarrowing.ForCallerAsync(
            Http(aborted.Token), [Guid.NewGuid().ToString()], Surface, _log, limit.Token);

        tokens.Should().HaveCount(2).And.OnlyContain(ct => ct == limit.Token);
    }

    [Fact]
    public async Task Without_a_token_an_aborted_request_cancels_the_lookup_instead_of_reading_as_unknown()
    {
        using var aborted = new CancellationTokenSource();
        aborted.Cancel();
        _caller
            .Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns<ClaimsPrincipal?, CancellationToken>((_, ct) => Task.FromCanceled<CallerSystemUserResolution>(
                ct.IsCancellationRequested ? ct : new CancellationToken(canceled: true)));

        var forCaller = () => InternalPlaneDocumentNarrowing.ForCallerAsync(
            Http(aborted.Token), [Guid.NewGuid().ToString()], Surface, _log);

        await forCaller.Should().ThrowAsync<OperationCanceledException>(
            "a cancellation of the request's own token ends the request; it is not a failed lookup");
        _log.Warnings.Should().BeEmpty("nothing failed: the request was aborted");
    }

    [Fact]
    public async Task An_explicit_None_is_kept_and_not_replaced_by_RequestAborted()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var tokens = InternalCaller();

        await InternalPlaneDocumentNarrowing.ForCallerAsync(
            Http(aborted.Token), [Guid.NewGuid().ToString()], Surface, _log, CancellationToken.None);

        tokens.Should().HaveCount(2).And.OnlyContain(ct => ct == CancellationToken.None);
    }

    [Fact]
    public async Task AuthorizeDocuments_runs_the_narrowing_under_the_callers_token_after_the_client_has_gone()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var tokens = InternalCaller();
        var authorization = new Mock<IAuthorizationService>();
        authorization
            .Setup(a => a.AuthorizeAsync(It.IsAny<AuthorizationContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AuthorizationResult { IsAllowed = true, ReasonCode = "allow", RuleName = "test" });

        var decision = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
            Http(aborted.Token), authorization.Object, "user", [Guid.NewGuid()], "write", null, Surface, _log, CancellationToken.None);

        decision.IsAllowed.Should().BeTrue();
        tokens.Should().HaveCount(2).And.OnlyContain(ct => ct == CancellationToken.None);
    }

    // ── the warning a failed lookup logs ───────────────────────────────────────────────────────────

    [Fact]
    public async Task A_failed_lookup_is_Unknown_and_logs_the_fail_closed_warning_with_what_is_withheld()
    {
        var fault = new InvalidOperationException("lookup down");
        _caller
            .Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(fault);

        var state = await InternalPlaneDocumentNarrowing.ClassifyCallerAsync(
            Http(), Surface, _log, CancellationToken.None, withheld: "the hidden test rows");

        state.Should().Be(CallerExternalityState.Unknown);
        var warning = _log.Warnings.Should().ContainSingle().Subject;
        warning.Exception.Should().BeSameAs(fault);
        warning.Message.Should().Be(
            "[DOC-NARROWING] unit-1821: the caller's external flag could not be read; treating the caller as external "
            + "(fail closed: only the hidden test rows are withheld)");
    }

    [Fact]
    public async Task A_resolver_the_request_cannot_provide_is_Unknown_and_logs_the_default_withheld_text()
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };

        var external = await InternalPlaneDocumentNarrowing.IsExternalOrUnknownCallerAsync(
            http, Surface, _log, CancellationToken.None);

        external.Should().BeTrue("an unreadable caller is narrowed (fail closed)");
        _log.Warnings.Should().ContainSingle().Which.Message.Should().Be(
            "[DOC-NARROWING] unit-1821: the caller's external flag could not be read; treating the caller as external "
            + "(fail closed: only documents the external narrowing hides are withheld)");
    }

    // ── Unanswered ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Unanswered_is_a_narrowed_answer_that_shows_nothing_and_says_it_faulted()
    {
        var unanswered = CallerDocumentVisibility.Unanswered;

        unanswered.Narrowed.Should().BeTrue("a narrowing fault never lets the caller through un-narrowed");
        unanswered.Faulted.Should().BeTrue("a caller that tells \"hidden\" from \"could not check\" reads this");
        unanswered.ExternalityUnknown.Should().BeFalse();
        unanswered.IsShown(Guid.NewGuid().ToString()).Should().BeFalse();
    }

    [Fact]
    public void Unanswered_marked_externality_unknown_keeps_its_fault_and_still_shows_nothing()
    {
        var marked = CallerDocumentVisibility.Unanswered.WithExternalityUnknown();

        marked.Narrowed.Should().BeTrue();
        marked.Faulted.Should().BeTrue();
        marked.ExternalityUnknown.Should().BeTrue();
        marked.IsShown(Guid.NewGuid().ToString()).Should().BeFalse();
    }

    [Fact]
    public void NotNarrowed_and_Shows_are_not_faulted()
    {
        var shown = Guid.NewGuid();

        CallerDocumentVisibility.NotNarrowed.Faulted.Should().BeFalse();
        CallerDocumentVisibility.NotNarrowed.IsShown("not-a-guid").Should().BeTrue("an internal caller is not narrowed");

        var shows = CallerDocumentVisibility.Shows(new HashSet<Guid> { shown });
        shows.Faulted.Should().BeFalse();
        shows.Narrowed.Should().BeTrue();
        shows.IsShown(shown.ToString()).Should().BeTrue();
        shows.IsShown(Guid.NewGuid().ToString()).Should().BeFalse();
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private sealed class CapturingLogger : ILogger
    {
        private readonly List<LogEntry> _entries = new();

        public IEnumerable<LogEntry> Warnings => _entries.Where(e => e.Level == LogLevel.Warning).ToList();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
    }
}
