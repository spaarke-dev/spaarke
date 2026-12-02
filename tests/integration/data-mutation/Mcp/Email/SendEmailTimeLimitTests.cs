// DATA-MUTATION: spaarke_send_email bounds its run, and its in-flight lock outlives that bound (spaarkeai-mcp-bff-api-r2 task 040; #3231;
// spec NFR-06). KEEP path: data-mutation (a retry must never send a second email).
//
// THE RISK: CommunicationService.SendAsync has no overall time limit (its steps after a Graph send run on CancellationToken.None), and the
// default retry-key lock lasts two minutes. A send still in flight when the lock lapsed let a retry with the same key pass it and send a
// second email. Now the tool bounds the run (SendTimeLimit) and holds its lock longer (SendLockDuration).
//
// WHAT RUNS: SendEmailTool.RunAsync over the REAL send authorization and the REAL McpIdempotency and TenantCache (EmailToolsWorld), with
// the send seam replaced by one that waits on its token and then fails as the real service does at that point. The tool's clock AND the
// cache's clock are one FakeTimeProvider, so the limit and the lock's expiry are reached by advancing time. A send stopped during the Graph
// send is "outcome unknown" (the email sender reports sendOutcome "Unknown": Graph may already have accepted it), never a refusal, and a
// replay of that key returns the same outcome without a second send. A send stopped BEFORE the Graph send sent nothing: nothing is kept,
// and the same key sends later (the review fix: a raw cancellation used to be kept as "may have been sent" for 24 hours).

using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Api.Communication;
using Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Email;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Communication.CommunicationRecordAuthorizationHost;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Email;

public sealed class SendEmailTimeLimitTests : IClassFixture<CommunicationRecordAuthorizationHost>
{
    private static readonly Guid Matter = Guid.Parse("04004004-0400-4400-8400-0000000000e1");

    private readonly EmailToolsWorld _world;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));

    public SendEmailTimeLimitTests(CommunicationRecordAuthorizationHost host)
    {
        _world = new EmailToolsWorld(host);
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        _world.Time = _time;
        _world.Cache = new TenantCache(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions { Clock = new FakeClock(_time) })),
            NullLogger<TenantCache>.Instance);
    }

    private static (string ReasonCode, int Status, string Message) ErrorOf(CallToolResult result)
    {
        result.IsError.Should().BeTrue(JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions));
        var body = result.StructuredContent!.Value;
        return (body.GetProperty("reasonCode").GetString()!, body.GetProperty("status").GetInt32(), body.GetProperty("message").GetString()!);
    }

    [Fact]
    public void SendLockDuration_IsLongerThanTheSendTimeLimit()
    {
        SendEmailTool.SendLockDuration.Should().BeGreaterThan(
            SendEmailTool.SendTimeLimit,
            "the in-flight lock must outlast the send it protects, or a retry passes it while the first send is still running");
    }

    [Fact]
    public async Task SendEmail_TheSendRunsPastItsTimeLimit_IsStoppedAsOutcomeUnknown_AndAReplayNeverSendsAgain()
    {
        var seam = new WaitingSend();
        _world.SendThrough = seam.RunAsync;
        var arguments = EmailToolsWorld.SendArguments(Matter, key: "key-limit");

        var first = _world.SendAsync(_world.CallerContext(), arguments);
        await seam.Entered.WaitAsync(TimeSpan.FromSeconds(30));
        _time.Advance(SendEmailTool.SendTimeLimit + TimeSpan.FromSeconds(1));
        var stopped = await first.WaitAsync(TimeSpan.FromSeconds(30));

        var (code, status, message) = ErrorOf(stopped);
        code.Should().Be(SendEmailTool.OutcomeUnknownReasonCode, "Graph may already have accepted it: never a definite refusal");
        status.Should().Be(StatusCodes.Status500InternalServerError);
        message.Should().Be(SendEmailTool.OutcomeUnknownMessage);

        var replay = await _world.SendAsync(_world.CallerContext(), arguments);

        ErrorOf(replay).Should().Be((code, status, message), "the stopped attempt is kept, so the same key returns the same outcome");
        _world.SendCalls.Should().Be(1, "the replay never sends a second email");
        seam.Entries.Should().Be(1);
    }

    [Fact]
    public async Task SendEmail_ASendInFlightPastTheDefaultLockTime_StillHoldsItsKey_ASecondCallIsRefusedInProgress()
    {
        var seam = new WaitingSend();
        _world.SendThrough = seam.RunAsync;
        var arguments = EmailToolsWorld.SendArguments(Matter, key: "key-inflight");

        var first = _world.SendAsync(_world.CallerContext(), arguments);
        await seam.Entered.WaitAsync(TimeSpan.FromSeconds(30));
        // Past McpIdempotency.LockDuration (the old lock's life), before the send's own limit and lock.
        _time.Advance(McpIdempotency.LockDuration + TimeSpan.FromMinutes(1));
        var second = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, _) = ErrorOf(second);
        (code, status).Should().Be((McpIdempotency.KeyInProgressReasonCode, StatusCodes.Status409Conflict));
        _world.SendCalls.Should().Be(1, "a retry while the first send is still running must not send a second email");
        seam.Entries.Should().Be(1);

        // The first send ends at its limit; its key then answers with the same outcome-unknown error.
        _time.Advance(SendEmailTool.SendTimeLimit);
        var stopped = await first.WaitAsync(TimeSpan.FromSeconds(30));
        ErrorOf(stopped).ReasonCode.Should().Be(SendEmailTool.OutcomeUnknownReasonCode);
        ErrorOf(await _world.SendAsync(_world.CallerContext(), arguments)).ReasonCode.Should().Be(SendEmailTool.OutcomeUnknownReasonCode);
        _world.SendCalls.Should().Be(1);
    }

    [Fact]
    public async Task SendEmail_TheLimitStopsTheSendBeforeTheGraphSend_IsNotSent_StoresNothing_AndTheSameKeySendsLater()
    {
        var seam = new WaitingSend(stoppedDuringTheGraphSend: false);
        _world.SendThrough = seam.RunAsync;
        var arguments = EmailToolsWorld.SendArguments(Matter, key: "key-before-send");

        var first = _world.SendAsync(_world.CallerContext(), arguments);
        await seam.Entered.WaitAsync(TimeSpan.FromSeconds(30));
        _time.Advance(SendEmailTool.SendTimeLimit + TimeSpan.FromSeconds(1));
        var stopped = await first.WaitAsync(TimeSpan.FromSeconds(30));

        var (code, status, _) = ErrorOf(stopped);
        (code, status).Should().Be((SendEmailTool.NotSentReasonCode, SendEmailTool.NotSentStatus), "it stopped before anything went out");

        var retried = await _world.SendAsync(_world.CallerContext(), arguments);

        retried.IsError.Should().NotBe(true, "the key was not kept as 'may have been sent'");
        _world.SendCalls.Should().Be(2, "the retry with the same key sent");
        seam.Entries.Should().Be(2);
    }

    [Fact]
    public async Task SendEmail_TheCallerLeavesBeforeTheGraphSend_StoresNothing_AndTheSameKeySendsLater()
    {
        var seam = new WaitingSend(stoppedDuringTheGraphSend: false);
        _world.SendThrough = seam.RunAsync;
        var arguments = EmailToolsWorld.SendArguments(Matter, key: "key-caller-left");
        using var caller = new CancellationTokenSource();

        var first = _world.SendAsync(_world.CallerContext(), arguments, caller.Token);
        await seam.Entered.WaitAsync(TimeSpan.FromSeconds(30));
        await caller.CancelAsync();
        ErrorOf(await first.WaitAsync(TimeSpan.FromSeconds(30))).ReasonCode.Should().Be(SendEmailTool.NotSentReasonCode);

        var retried = await _world.SendAsync(_world.CallerContext(), arguments);

        retried.IsError.Should().NotBe(true, "nothing went out, so nothing was kept under the key");
        seam.Entries.Should().Be(2);
    }

    /// <summary>
    /// A send seam that waits on its token until it is cancelled (by the limit or the caller), then fails as the real service does at that
    /// point. <c>stoppedDuringTheGraphSend</c> (the default): the email sender catches the cancellation of a sendMail that has left and
    /// throws <c>GRAPH_SEND_FAILED</c> with <c>sendOutcome</c> "Unknown" (EmailChannelSender.OutcomeOf). Otherwise: a step BEFORE the send
    /// (an attachment download) honours the token and the cancellation escapes the service unwrapped. Entered a second time (a retry that
    /// got past the lock), it answers at once, so that bug is a failed assertion and not a hang.
    /// </summary>
    private sealed class WaitingSend(bool stoppedDuringTheGraphSend = true)
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _entries;

        public Task Entered => _entered.Task;

        public int Entries => Volatile.Read(ref _entries);

        public Task<SendCommunicationResponse> RunAsync(SendCommunicationRequest request, HttpContext? http, CancellationToken token)
        {
            var entry = Interlocked.Increment(ref _entries);
            _entered.TrySetResult();
            if (entry > 1)
            {
                return Task.FromResult(new SendCommunicationResponse
                {
                    CommunicationId = Guid.NewGuid(),
                    GraphMessageId = "graph-second",
                    Status = CommunicationStatus.Send,
                    SentAt = DateTimeOffset.UnixEpoch,
                    From = "shared@firm.test",
                });
            }

            var never = new TaskCompletionSource<SendCommunicationResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() =>
            {
                if (stoppedDuringTheGraphSend)
                {
                    never.TrySetException(new SdapProblemException(
                        "GRAPH_SEND_FAILED", "Email Send Failed", "Unexpected error: A task was canceled.", 500,
                        new Dictionary<string, object> { [EmailChannelSender.SendOutcomeExtension] = EmailChannelSender.SendOutcomeUnknown }));
                }
                else
                {
                    never.TrySetCanceled(token);
                }
            });
            return never.Task;
        }
    }

    /// <summary>An <see cref="Microsoft.Extensions.Internal.ISystemClock"/> over a <see cref="TimeProvider"/>, for the memory cache's expiry.</summary>
    private sealed class FakeClock(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }
}
