using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Graph;
using Moq;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Ontology task 243 (DI-184, #3414): a sent message's Internet-Message-Id is stored, not lost to a Sent Items lookup that runs
/// before the message lands. Graph answers <c>sendMail</c> (and a draft's <c>send</c>) with 202 once the message is a draft in the
/// sender's mailbox; the move to Sent Items happens after transport takes it (Microsoft Learn, "Overview of the Microsoft Graph
/// send mail process", steps 1 and 4), so the one lookup that ran 0.2 s after the 202 found nothing. The sender now repeats the
/// SAME lookup when it misses, a bounded number of times, and gives up with ONE warning.
/// Each test drives the REAL sender over a recording Graph transport and a fake clock that advances only when the sender waits, so
/// the waits are asserted exactly and no test sleeps.
/// MUTATION: removing the retry loop (one lookup only) fails every "LandsAfter" test on both paths; raising a delay or the budget
/// past <see cref="EmailChannelSender.SentItemsCaptureBudget"/> fails the cap tests.
/// </summary>
public class EmailChannelSenderInternetMessageIdCaptureTests
{
    private const string FoundId = "<found-id@example.test>";
    private const string Subject = "Budget inquiry";

    // ── The normal case: the message lands in Sent Items a moment after the 202 ──────────────────────────────

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task SendMail_WhenTheMessageLandsInSentItemsAfterSomeMisses_ReturnsTheInternetMessageId(bool userMode, int misses)
    {
        var clock = new PacedClock();
        var logger = new CapturingLogger();
        var transport = new Transport(clock) { MissesBeforeFound = misses };

        var result = await clock.RunAsync(Sender(transport, clock, userMode, logger).SendAsync(Request(userMode, reply: false)));

        result.ProviderMessageId.Should().Be(FoundId);
        transport.Lookups.Should().HaveCount(misses + 1, "the lookup repeats only while it misses");
        clock.Waits.Should().Equal(EmailChannelSender.SentItemsRetryDelays.Take(misses), "one wait before each repeat, none after a hit");
        transport.SendRequests.Should().Be(1, "the capture never sends again");
        logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning, "a capture that lands, even late, warns about nothing");
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task Reply_WhenTheMessageLandsInSentItemsAfterSomeMisses_ReturnsTheInternetMessageId(bool userMode, int misses)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { MissesBeforeFound = misses };

        var result = await clock.RunAsync(Sender(transport, clock, userMode).SendAsync(Request(userMode, reply: true)));

        result.ProviderMessageId.Should().Be(FoundId);
        transport.Lookups.Should().HaveCount(misses + 1);
        clock.Waits.Should().Equal(EmailChannelSender.SentItemsRetryDelays.Take(misses));
        transport.SendRequests.Should().Be(1, "the draft is sent once; the capture never sends again");
    }

    // ── Bounded: a lookup that stays empty gives up, with one warning ─────────────────────────────────────────

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task WhenSentItemsStaysEmpty_ReturnsNull_WithOneWarning_AndTheWaitNeverExceedsTheCap(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var logger = new CapturingLogger();
        var transport = new Transport(clock) { MissesBeforeFound = int.MaxValue };

        var result = await clock.RunAsync(Sender(transport, clock, userMode, logger).SendAsync(Request(userMode, reply)));

        result.ProviderMessageId.Should().BeNull();
        result.FromAddress.Should().Be(Mailbox, "the send result is unchanged by a capture that finds nothing");
        transport.Lookups.Should().HaveCount(EmailChannelSender.SentItemsRetryDelays.Length + 1, "a few attempts, no more");
        clock.Waits.Should().Equal(EmailChannelSender.SentItemsRetryDelays);
        clock.Waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait).Should().BeLessThanOrEqualTo(EmailChannelSender.SentItemsCaptureBudget);
        logger.Entries.Count(e => e.Level == LogLevel.Warning).Should().Be(1, "one warning for the whole capture, not one per attempt");
        logger.Entries.Single(e => e.Level == LogLevel.Warning).Message.Should().Contain("not found in Sent Items");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenEachLookupIsSlow_TheRetriesStopBeforeTheBudgetIsPassed(bool userMode)
    {
        var clock = new PacedClock();
        // Each lookup takes 1.2 s: 1.2 + wait 1 = 2.2, second lookup ends at 3.4, and a further 1.5 s wait would pass the budget.
        var transport = new Transport(clock) { MissesBeforeFound = int.MaxValue, LookupLatency = TimeSpan.FromSeconds(1.2) };

        var result = await clock.RunAsync(Sender(transport, clock, userMode).SendAsync(Request(userMode, reply: false)));

        result.ProviderMessageId.Should().BeNull();
        transport.Lookups.Should().HaveCount(2, "a third attempt would start after the budget");
        clock.Waits.Should().Equal(EmailChannelSender.SentItemsRetryDelays.Take(1));
    }

    // ── Must-not-fire controls ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AGraphErrorOnTheLookup_IsNotRetried_AndTheSendResultIsReturned(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var logger = new CapturingLogger();
        var transport = new Transport(clock) { LookupFailure = HttpStatusCode.InternalServerError };

        var result = await clock.RunAsync(Sender(transport, clock, userMode, logger).SendAsync(Request(userMode, reply)));

        result.ProviderMessageId.Should().BeNull();
        result.FromAddress.Should().Be(Mailbox);
        transport.Lookups.Should().ContainSingle("an error is not a miss: it is not retried");
        clock.Waits.Should().BeEmpty();
        logger.Entries.Count(e => e.Level == LogLevel.Warning).Should().Be(1);
        logger.Entries.Single(e => e.Level == LogLevel.Warning).Message.Should().Contain("capture failed");
    }

    // Fix round 1 (F1): the caller can give up (a request abort, a linked timeout) while the sender waits for Sent Items. The email
    // has gone out, so the send result is still returned: the capture ends with no id and does not throw.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task WhenTheCallerCancelsDuringTheWait_TheSendResultIsReturned_WithNoId_AndNothingThrows(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var logger = new CapturingLogger();
        var transport = new Transport(clock) { MissesBeforeFound = int.MaxValue };
        using var caller = new CancellationTokenSource();

        var send = Sender(transport, clock, userMode, logger).SendAsync(Request(userMode, reply), caller.Token);
        for (var spins = 0; clock.Waits.Count == 0; spins++)
        {
            spins.Should().BeLessThan(5_000_000, "the sender reaches its first wait");
            await Task.Yield();
        }

        caller.Cancel(); // the sender is waiting for the message to land
        var result = await send;

        result.ProviderMessageId.Should().BeNull();
        result.FromAddress.Should().Be(Mailbox);
        transport.Lookups.Should().ContainSingle("the cancelled wait ends the capture: no further lookup");
        transport.SendRequests.Should().Be(1, "the cancellation never sends again");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASystemMailSend_DoesNoLookup_AndWaitsForNothing(bool userMode)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { MissesBeforeFound = int.MaxValue };
        var request = new ChannelSendRequest
        {
            Communication = new SendCommunicationRequest
            {
                To = ["invitee@example.com"],
                Subject = "Your invitation",
                Body = "<p>body</p>",
                SystemMail = new SystemMailOptions { StoredBody = "<p>stored</p>" },
            },
            FromAddress = Mailbox,
            UserMode = userMode,
            HttpContext = userMode ? new DefaultHttpContext() : null,
            CorrelationId = "task-243",
        };

        var result = await clock.RunAsync(Sender(transport, clock, userMode).SendAsync(request));

        result.ProviderMessageId.Should().BeNull();
        transport.Lookups.Should().BeEmpty();
        clock.Waits.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task EveryAttempt_UsesTheSameFilterAndOrder_AsTask214(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { MissesBeforeFound = 2 };

        await clock.RunAsync(Sender(transport, clock, userMode).SendAsync(Request(userMode, reply, subject: "O'Brien's budget")));

        transport.Lookups.Should().HaveCount(3);
        transport.Lookups.Select(l => l.Filter).Distinct().Should().ContainSingle("a repeat is the same query, not a wider one");
        foreach (var lookup in transport.Lookups)
        {
            lookup.Path.Should().Contain(userMode ? "/me/" : "/users/").And.EndWith("/mailFolders/sentitems/messages");
            lookup.Orderby.Should().Be("sentDateTime desc");
            lookup.Filter.Should().MatchRegex(@"^sentDateTime ge \S+ and subject eq 'O''Brien''s budget'$");
        }
    }

    // ── Harness ───────────────────────────────────────────────────────────────────────────────────────────────

    private const string Mailbox = "mailbox@contoso.example";
    private static EmailChannelSender Sender(Transport transport, TimeProvider clock, bool userMode, CapturingLogger? logger = null)
    {
        var client = new GraphServiceClient(new HttpClient(transport));
        var factory = new Mock<IGraphClientFactory>();
        if (userMode)
            factory.Setup(f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(client);
        else
            factory.Setup(f => f.ForApp()).Returns(client);
        return new EmailChannelSender(factory.Object, logger ?? new CapturingLogger(), clock);
    }

    private static ChannelSendRequest Request(bool userMode, bool reply, string subject = Subject) => new()
    {
        Communication = new SendCommunicationRequest
        {
            To = ["firm@example.com"],
            Subject = subject,
            Body = "Please explain.",
            InReplyToMessageId = reply ? "<parent-1@mail.contoso.example>" : null,
        },
        FromAddress = Mailbox,
        UserMode = userMode,
        HttpContext = userMode ? new DefaultHttpContext() : null,
        CorrelationId = "task-243",
        ReplyParentAuthorized = true,
    };

    /// <summary>
    /// A fake clock that moves only when the sender waits: each wait it is asked for is recorded and the clock is advanced by exactly
    /// that wait, so the retry schedule is asserted as data and no test sleeps (testing.md: a clock, never Task.Delay).
    /// </summary>
    internal sealed class PacedClock : FakeTimeProvider
    {
        private readonly ConcurrentQueue<TimeSpan> _pending = new();
        private readonly List<TimeSpan> _waits = new();

        public IReadOnlyList<TimeSpan> Waits
        {
            get { lock (_waits) return _waits.ToList(); }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            lock (_waits) _waits.Add(dueTime);
            _pending.Enqueue(dueTime);
            return timer;
        }

        public async Task<T> RunAsync<T>(Task<T> task)
        {
            for (var spins = 0; !task.IsCompleted; spins++)
            {
                spins.Should().BeLessThan(5_000_000, "the send must settle");
                if (_pending.TryDequeue(out var due))
                    Advance(due);
                else
                    await Task.Yield();
            }

            return await task;
        }
    }

    private sealed record Lookup(string Path, string? Filter, string? Orderby);

    /// <summary>
    /// sendMail answers 202; a reply's createReply, update and draft send answer as Graph does; a Sent Items read misses
    /// <see cref="MissesBeforeFound"/> times and then returns the message (or fails, or takes <see cref="LookupLatency"/> of the clock).
    /// </summary>
    private sealed class Transport(PacedClock clock) : HttpMessageHandler
    {
        public List<Lookup> Lookups { get; } = new();
        public int SendRequests { get; private set; }
        public int MissesBeforeFound { get; init; }
        public HttpStatusCode? LookupFailure { get; init; }
        public TimeSpan LookupLatency { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            var versionEnd = path.IndexOf('/', 1);
            path = path[versionEnd..]; // drop "/v1.0"

            if (path.Contains("/mailFolders/sentitems/messages", StringComparison.OrdinalIgnoreCase))
            {
                var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
                Lookups.Add(new Lookup(path, query["$filter"], query["$orderby"]));
                clock.Advance(LookupLatency);
                if (LookupFailure is { } failure)
                    return Task.FromResult(Json(failure, "{}"));
                return Task.FromResult(Lookups.Count <= MissesBeforeFound
                    ? Json(HttpStatusCode.OK, "{\"value\":[]}")
                    : Json(HttpStatusCode.OK, "{\"value\":[{\"internetMessageId\":\"" + FoundId + "\"}]}"));
            }

            if (path.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase))
            {
                SendRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
            }

            if (path.EndsWith("/createReply", StringComparison.Ordinal))
                return Task.FromResult(Json(HttpStatusCode.Created, "{\"id\":\"DRAFT-ID\"}"));
            if (path.EndsWith("/send", StringComparison.Ordinal))
            {
                SendRequests++;
                return Task.FromResult(Json(HttpStatusCode.Accepted, "{}"));
            }

            if (request.Method == HttpMethod.Patch)
                return Task.FromResult(Json(HttpStatusCode.OK, "{}"));

            // The reply's parent lookup (by Internet-Message-Id).
            if (path.EndsWith("/messages", StringComparison.Ordinal))
                return Task.FromResult(Json(HttpStatusCode.OK, "{\"value\":[{\"id\":\"PARENT-GRAPH-ID\"}]}"));

            return Task.FromResult(Json(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"ErrorItemNotFound\",\"message\":\"not found\"}}"));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private sealed record LogEntry(LogLevel Level, string Message);

    private sealed class CapturingLogger : ILogger<EmailChannelSender>
    {
        private readonly List<LogEntry> _entries = new();

        public IReadOnlyList<LogEntry> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_entries) _entries.Add(new LogEntry(logLevel, formatter(state, exception)));
        }
    }
}
