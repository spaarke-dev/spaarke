using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Graph;
using Moq;
using Sprk.Bff.Api.Infrastructure.Exceptions;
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
/// Round 3 (D-239): the lookup is by a one-use tag every Sent-Items-saved send carries (a single-value extended property), not by
/// subject. MUTATION: matching on the subject again fails the same-subject test; dropping the tag from a payload, adding a second
/// one, or reusing a value fails the payload tests; a subject fallback on a tag miss fails the fail-safe test.
/// Round 4: Graph may REFUSE the tag (a settled 400, nothing delivered) and that must never cost the email. MUTATION: removing the
/// untagged retry fails the "refused" tests; retrying on a 401, 403, 429, 5xx or 408 fails the "not retried" tests.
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
    public async Task EveryAttempt_UsesTheSameTagFilter_NotTheSubject(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { MissesBeforeFound = 2 };

        await clock.RunAsync(Sender(transport, clock, userMode).SendAsync(Request(userMode, reply, subject: "O'Brien's budget")));

        transport.Lookups.Should().HaveCount(3);
        transport.Lookups.Select(l => l.Filter).Distinct().Should().ContainSingle("a repeat is the same query, not a wider one");
        foreach (var lookup in transport.Lookups)
        {
            lookup.Path.Should().Contain(userMode ? "/me/" : "/users/").And.EndWith("/mailFolders/sentitems/messages");
            lookup.Orderby.Should().BeNull();
            lookup.Top.Should().Be("1");
            lookup.Select.Should().Be("internetMessageId");
            lookup.Filter.Should().StartWith("singleValueExtendedProperties/Any(ep: ep/id eq '").And.NotContain("subject").And.NotContain("O''Brien");
        }
    }

    // ── Round 3 (D-239): the per-send tag ─────────────────────────────────────────────────────────────────────

    // The failing-before test: two same-subject sends each get their OWN id. A subject match finds the earlier message (or whichever is
    // newest) for both.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TwoSameSubjectSends_EachGetTheirOwnInternetMessageId(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { PerSendIds = true, EarlierSameSubjectId = "<earlier@example.test>" };
        var sender = Sender(transport, clock, userMode);

        var first = await clock.RunAsync(sender.SendAsync(Request(userMode, reply, subject: "Budget inquiry")));
        var second = await clock.RunAsync(sender.SendAsync(Request(userMode, reply, subject: "Budget inquiry")));

        transport.Tags.Should().HaveCount(2);
        first.ProviderMessageId.Should().Be(transport.Landed[transport.Tags[0].Value], "the first send finds the message it sent");
        second.ProviderMessageId.Should().Be(transport.Landed[transport.Tags[1].Value], "the second send finds the message it sent");
        first.ProviderMessageId.Should().NotBe(second.ProviderMessageId);
        new[] { first.ProviderMessageId, second.ProviderMessageId }.Should().NotContain("<earlier@example.test>", "an earlier same-subject message is never taken");
    }

    // Every path's payload carries exactly ONE tag: one property, one request, a fresh Guid per send, and nothing else in the value.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task EveryPath_CarriesExactlyOneTag_WithAFreshGuidPerSend(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { PerSendIds = true };
        var sender = Sender(transport, clock, userMode);

        await clock.RunAsync(sender.SendAsync(Request(userMode, reply)));
        transport.Tags.Should().ContainSingle("one tag for one send, on one request");
        transport.Payloads.Where(p => p.Tags.Count > 0).Should().ContainSingle().Which.Tags.Should().ContainSingle("one property on the message");
        if (reply)
        {
            transport.Payloads.Single(p => p.Tags.Count > 0).Method.Should().Be("PATCH", "a reply's tag rides on the draft update; createReply and send carry none");
        }
        else
        {
            transport.Payloads.Single(p => p.Tags.Count > 0).Path.Should().EndWith("/sendMail");
        }

        await clock.RunAsync(sender.SendAsync(Request(userMode, reply)));

        transport.Tags.Should().HaveCount(2);
        transport.Tags.Select(t => t.Id).Should().OnlyContain(id => Regex.IsMatch(id, @"^String \{[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\} Name SpaarkeSendTag$"));
        transport.Tags.Select(t => t.Id).Distinct().Should().ContainSingle("one fixed property id");
        transport.Tags.All(t => Guid.TryParse(t.Value, out _) && t.Value.Length == 36).Should().BeTrue("the value is a Guid and nothing else");
        transport.Tags[0].Value.Should().NotBe(transport.Tags[1].Value, "a fresh value per send");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TheLookupFilter_UsesTheSentTagsIdAndValue(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { PerSendIds = true };

        await clock.RunAsync(Sender(transport, clock, userMode).SendAsync(Request(userMode, reply)));

        var tag = transport.Tags.Should().ContainSingle().Subject;
        transport.Lookups.Should().ContainSingle().Which.Filter.Should().Be(
            $"singleValueExtendedProperties/Any(ep: ep/id eq '{tag.Id}' and ep/value eq '{tag.Value}')");
    }

    // FAIL SAFE (binding): Graph or Exchange drops the tag. The lookup finds nothing and returns null with one warning; the earlier
    // same-subject message is never taken, and no query is made without the tag.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task WhenTheTagIsDropped_TheResultIsNull_WithOneWarning_AndNoSubjectFallback(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var logger = new CapturingLogger();
        var transport = new Transport(clock) { PerSendIds = true, DropTags = true, EarlierSameSubjectId = "<earlier@example.test>" };

        var result = await clock.RunAsync(Sender(transport, clock, userMode, logger).SendAsync(Request(userMode, reply)));

        result.ProviderMessageId.Should().BeNull("another message's id is never returned");
        result.FromAddress.Should().Be(Mailbox);
        transport.Lookups.Should().HaveCount(EmailChannelSender.SentItemsRetryDelays.Length + 1, "the bounded retry still runs");
        transport.Lookups.Should().OnlyContain(l => l.Filter!.StartsWith("singleValueExtendedProperties/Any(") && !l.Filter.Contains("subject"));
        logger.Entries.Count(e => e.Level == LogLevel.Warning).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASystemMailSend_CarriesNoTag(bool userMode)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { PerSendIds = true };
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

        await clock.RunAsync(Sender(transport, clock, userMode).SendAsync(request));

        transport.Tags.Should().BeEmpty("a system-mail send is not saved to Sent Items, so nothing is tagged");
        transport.Payloads.Should().ContainSingle().Which.Path.Should().EndWith("/sendMail");
    }

    // ── Round 4: Graph REFUSES the tag ────────────────────────────────────────────────────────────────────────

    // A settled 400 on the tagged sendMail (nothing delivered): sent again once without the tag. No tag to find, so no lookup and no id.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendMail_WhenGraphRefusesTheTag_IsSentOnceMoreWithoutIt_WithNoIdAndOneWarning(bool userMode)
    {
        var clock = new PacedClock();
        var logger = new CapturingLogger();
        var transport = new Transport(clock) { PerSendIds = true, TaggedStatus = HttpStatusCode.BadRequest };

        var result = await clock.RunAsync(Sender(transport, clock, userMode, logger).SendAsync(Request(userMode, reply: false)));

        result.ProviderMessageId.Should().BeNull("there is no tag to find");
        result.FromAddress.Should().Be(Mailbox);
        var sendMails = transport.Payloads.Where(pl => pl.Path.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase)).ToList();
        sendMails.Should().HaveCount(2, "exactly two sendMail calls");
        sendMails[0].Tags.Should().ContainSingle("the first attempt carried the tag");
        sendMails[1].Tags.Should().BeEmpty("the retry carries no extended property");
        transport.Lookups.Should().BeEmpty("no tag, no lookup");
        clock.Waits.Should().BeEmpty();
        var warnings = logger.Entries.Where(e => e.Level == LogLevel.Warning).ToList();
        warnings.Should().ContainSingle().Which.Message.Should().Contain("refused the send tag").And.Contain("task-243")
            .And.NotContain("firm@example.com").And.NotContain(Mailbox);
        logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Error, "the first failure was recovered from");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reply_WhenGraphRefusesTheTagOnTheDraftUpdate_TheUpdateIsMadeOnceMoreWithoutIt(bool userMode)
    {
        var clock = new PacedClock();
        var logger = new CapturingLogger();
        var transport = new Transport(clock) { PerSendIds = true, TaggedStatus = HttpStatusCode.BadRequest };

        var result = await clock.RunAsync(Sender(transport, clock, userMode, logger).SendAsync(Request(userMode, reply: true)));

        result.ProviderMessageId.Should().BeNull();
        var patches = transport.Payloads.Where(pl => pl.Method == "PATCH").ToList();
        patches.Should().HaveCount(2);
        patches[0].Tags.Should().ContainSingle();
        patches[1].Tags.Should().BeEmpty("the retry carries no extended property");
        transport.Payloads.Count(pl => pl.Path.EndsWith("/createReply", StringComparison.Ordinal)).Should().Be(1, "the draft is kept, not recreated");
        transport.SendRequests.Should().Be(1, "the draft is sent once");
        transport.Lookups.Should().BeEmpty();
        logger.Entries.Where(e => e.Level == LogLevel.Warning).Should().ContainSingle().Which.Message.Should().Contain("refused the send tag");
        logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Error);
    }

    // Both attempts refused: today's failure, unchanged (a settled 400 is NotSent).
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task WhenBothAttemptsAreRefused_TheSendFailsAsToday(bool userMode, bool reply)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { TaggedStatus = HttpStatusCode.BadRequest, UntaggedStatus = HttpStatusCode.BadRequest };

        var act = () => clock.RunAsync(Sender(transport, clock, userMode).SendAsync(Request(userMode, reply)));

        var failure = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        failure.Code.Should().Be("GRAPH_SEND_FAILED");
        failure.StatusCode.Should().Be(400);
        failure.Extensions![EmailChannelSender.SendOutcomeExtension].Should().Be(EmailChannelSender.SendOutcomeNotSent);
        transport.Payloads.Count(pl => reply ? pl.Method == "PATCH" : pl.Path.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase))
            .Should().Be(2, "one tagged attempt and one untagged retry, never a third");
        transport.SendRequests.Should().Be(0, "nothing was sent");
        transport.Lookups.Should().BeEmpty();
    }

    // Only a settled 400 is retried. A 401, 403 or 429 is a different refusal; a 5xx or a 408 leaves the outcome unknown (the email may
    // have gone): none is sent again.
    [Theory]
    [InlineData(false, false, 401, "NotSent")]
    [InlineData(false, false, 403, "NotSent")]
    [InlineData(false, false, 429, "NotSent")]
    [InlineData(false, false, 500, "Unknown")]
    [InlineData(false, false, 503, "Unknown")]
    [InlineData(false, false, 408, "Unknown")]
    [InlineData(true, false, 403, "NotSent")]
    [InlineData(true, false, 429, "NotSent")]
    [InlineData(true, false, 500, "Unknown")]
    [InlineData(false, true, 401, "NotSent")]
    [InlineData(false, true, 403, "NotSent")]
    [InlineData(false, true, 429, "NotSent")]
    [InlineData(true, true, 500, "NotSent")]
    [InlineData(false, true, 503, "NotSent")]
    public async Task OtherFailures_AreNotRetried_AndAreClassifiedAsBefore(bool userMode, bool reply, int status, string outcome)
    {
        var clock = new PacedClock();
        var transport = new Transport(clock) { TaggedStatus = (HttpStatusCode)status };

        var act = () => clock.RunAsync(Sender(transport, clock, userMode).SendAsync(Request(userMode, reply)));

        var failure = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        failure.Code.Should().Be("GRAPH_SEND_FAILED");
        failure.Extensions![EmailChannelSender.SendOutcomeExtension].Should().Be(outcome);
        transport.Payloads.Count(pl => reply ? pl.Method == "PATCH" : pl.Path.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase))
            .Should().Be(1, "a refusal that is not a settled 400 is not sent again");
        transport.Lookups.Should().BeEmpty();
    }

    // Must-not-fire: a send Graph accepts with its tag is sent once and its tag is looked up; no refusal warning.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenGraphAcceptsTheTag_NoRetryAndNoRefusalWarning(bool userMode)
    {
        var clock = new PacedClock();
        var logger = new CapturingLogger();
        var transport = new Transport(clock) { PerSendIds = true };

        var result = await clock.RunAsync(Sender(transport, clock, userMode, logger).SendAsync(Request(userMode, reply: false)));

        result.ProviderMessageId.Should().NotBeNull();
        transport.Payloads.Count(pl => pl.Path.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        logger.Entries.Should().NotContain(e => e.Message.Contains("refused the send tag"));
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

    private sealed record Lookup(string Path, string? Filter, string? Orderby, string? Top, string? Select);

    private sealed record Tag(string Id, string Value);

    private sealed record Payload(string Method, string Path, List<Tag> Tags);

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

        /// <summary>
        /// When true, Sent Items answers like Exchange: the message a send landed is found by the tag in the filter (each send landed its
        /// own id), a filter on the subject finds <see cref="EarlierSameSubjectId"/> (an earlier message of the same subject), and a
        /// filter that matches nothing finds nothing.
        /// </summary>
        public bool PerSendIds { get; init; }

        /// <summary>With <see cref="PerSendIds"/>: Graph or Exchange does not keep the tag, so a send lands untagged.</summary>
        public bool DropTags { get; init; }

        public string? EarlierSameSubjectId { get; init; }

        /// <summary>Round 4: the status a sendMail or draft update answers when it carries the tag (null: accepted).</summary>
        public HttpStatusCode? TaggedStatus { get; init; }

        /// <summary>Round 4: the status a sendMail or draft update answers when it carries no tag (null: accepted).</summary>
        public HttpStatusCode? UntaggedStatus { get; init; }

        /// <summary>Every tag a request carried, in the order sent.</summary>
        public List<Tag> Tags { get; } = new();

        /// <summary>Every write request (sendMail, createReply, update, send) with the tags it carried.</summary>
        public List<Payload> Payloads { get; } = new();

        /// <summary>The Internet-Message-Id each tagged send landed with, by tag value.</summary>
        public Dictionary<string, string> Landed { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            var versionEnd = path.IndexOf('/', 1);
            path = path[versionEnd..]; // drop "/v1.0"

            if (path.Contains("/mailFolders/sentitems/messages", StringComparison.OrdinalIgnoreCase))
            {
                var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
                var filter = query["$filter"];
                Lookups.Add(new Lookup(path, filter, query["$orderby"], query["$top"], query["$select"]));
                clock.Advance(LookupLatency);
                if (LookupFailure is { } failure)
                    return Json(failure, "{}");
                if (Lookups.Count <= MissesBeforeFound)
                    return Json(HttpStatusCode.OK, "{\"value\":[]}");
                return Json(HttpStatusCode.OK, Answer(PerSendIds ? PerSendAnswer(filter) : FoundId));
            }

            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            if (request.Method != HttpMethod.Get)
            {
                var tags = TagsIn(body);
                Payloads.Add(new Payload(request.Method.Method, path, tags));
                var writesTheMessage = path.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase) || request.Method == HttpMethod.Patch;
                if (writesTheMessage && (tags.Count > 0 ? TaggedStatus : UntaggedStatus) is { } refusal)
                    return Json(refusal, "{\"error\":{\"code\":\"ErrorInvalidProperty\",\"message\":\"refused\"}}");

                foreach (var tag in tags)
                {
                    Tags.Add(tag);
                    if (!DropTags)
                        Landed[tag.Value] = $"<sent-{Landed.Count + 1}@example.test>";
                }
            }

            if (path.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase))
            {
                SendRequests++;
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            if (path.EndsWith("/createReply", StringComparison.Ordinal))
                return Json(HttpStatusCode.Created, "{\"id\":\"DRAFT-ID\"}");
            if (path.EndsWith("/send", StringComparison.Ordinal))
            {
                SendRequests++;
                return Json(HttpStatusCode.Accepted, "{}");
            }

            if (request.Method == HttpMethod.Patch)
                return Json(HttpStatusCode.OK, "{}");

            // The reply's parent lookup (by Internet-Message-Id).
            if (path.EndsWith("/messages", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"value\":[{\"id\":\"PARENT-GRAPH-ID\"}]}");

            return Json(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"ErrorItemNotFound\",\"message\":\"not found\"}}");
        }

        private static string Answer(string internetMessageId) =>
            internetMessageId.Length == 0 ? "{\"value\":[]}" : "{\"value\":[{\"internetMessageId\":\"" + internetMessageId + "\"}]}";

        /// <summary>The id Exchange would answer for this filter: the tagged message, the earlier one for a subject filter, else none ("").</summary>
        private string PerSendAnswer(string? filter)
        {
            if (filter is not null && filter.Contains("singleValueExtendedProperties", StringComparison.Ordinal))
            {
                var match = Regex.Match(filter, @"ep/value eq '([^']*)'");
                return match.Success && Landed.TryGetValue(match.Groups[1].Value, out var id) ? id : string.Empty;
            }

            return filter is not null && filter.Contains("subject eq", StringComparison.Ordinal) ? EarlierSameSubjectId ?? string.Empty : string.Empty;
        }

        /// <summary>The single-value extended properties of the message in a request body (sendMail and createReply nest it under "message").</summary>
        private static List<Tag> TagsIn(string? body)
        {
            var tags = new List<Tag>();
            if (string.IsNullOrWhiteSpace(body))
                return tags;

            using var doc = JsonDocument.Parse(body);
            // Kiota writes a sendMail body's message as "Message" (Graph reads property names case-insensitively).
            var nestedMessage = doc.RootElement.ValueKind == JsonValueKind.Object
                ? doc.RootElement.EnumerateObject().FirstOrDefault(pr => string.Equals(pr.Name, "message", StringComparison.OrdinalIgnoreCase))
                : default;
            var message = nestedMessage.Value.ValueKind == JsonValueKind.Object ? nestedMessage.Value : doc.RootElement;
            if (message.ValueKind == JsonValueKind.Object
                && message.TryGetProperty("singleValueExtendedProperties", out var props)
                && props.ValueKind == JsonValueKind.Array)
            {
                foreach (var prop in props.EnumerateArray())
                    tags.Add(new Tag(prop.GetProperty("id").GetString()!, prop.GetProperty("value").GetString()!));
            }

            return tags;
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
