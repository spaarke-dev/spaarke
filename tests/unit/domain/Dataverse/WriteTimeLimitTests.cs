using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary><see cref="WriteTimeLimit"/>: a write is sent only while what it was decided on may be used, and for a limited time.</summary>
public sealed class WriteTimeLimitTests
{
    private static readonly TimeSpan ValidFor = TimeSpan.FromMinutes(5);

    private readonly FakeTimeProvider _clock = new();
    private int _sent;

    private Task<int> Sent(CancellationToken _) => Task.FromResult(++_sent);

    [Fact]
    public async Task EverySendWithinTheLimit_IsMade_AndAnswers()
    {
        var limit = WriteTimeLimit.Starting(_clock, ValidFor);

        (await limit.SendAsync(Sent, CancellationToken.None)).Should().Be(1);
        _clock.Advance(ValidFor - TimeSpan.FromTicks(1));
        limit.Left.Should().Be(TimeSpan.FromTicks(1));
        (await limit.SendAsync(Sent, CancellationToken.None)).Should().Be(2);
    }

    [Fact]
    public async Task OnceTheLimitIsReached_NothingIsSent()
    {
        var limit = WriteTimeLimit.Starting(_clock, ValidFor);
        _clock.Advance(ValidFor);

        await FluentActions.Awaiting(() => limit.SendAsync(Sent, CancellationToken.None)).Should().ThrowAsync<WriteTooLateException>();

        _sent.Should().Be(0);
    }

    /// <summary>A client that repeats by itself looks at the token between two repeats, as the Dataverse client does (<see cref="DataverseClientRepeatsTests"/>).</summary>
    [Fact]
    public async Task ASendThatMeetsItsOwnLimit_IsNotRepeatedAfterIt_AndItsOutcomeIsNotKnown()
    {
        var limit = WriteTimeLimit.Starting(_clock, ValidFor);

        var write = limit.SendAsync(async token =>
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                _sent++;
                await Task.Delay(TimeSpan.FromMinutes(1.5), _clock, token);
            }
        }, CancellationToken.None);
        _clock.Advance(TimeSpan.FromMinutes(1.5));
        await Until(() => _sent == 2);
        _clock.Advance(WriteTimeLimit.MaxCommitTime - TimeSpan.FromMinutes(1.5));

        await FluentActions.Awaiting(() => write.WaitAsync(TimeSpan.FromSeconds(30))).Should().ThrowAsync<TimeoutException>()
            .WithMessage("The write met its time limit.*");
        _clock.Advance(TimeSpan.FromHours(1));
        _sent.Should().Be(2);
    }

    [Fact]
    public async Task TheCallersCancellation_AndTheSendsOwnFaults_StayWhatTheyAre()
    {
        var limit = WriteTimeLimit.Starting(_clock, ValidFor);
        using var caller = new CancellationTokenSource();

        var cancelled = limit.SendAsync(token => Task.Delay(Timeout.Infinite, token), caller.Token);
        await caller.CancelAsync();
        await FluentActions.Awaiting(() => cancelled).Should().ThrowAsync<OperationCanceledException>();

        await FluentActions.Awaiting(() => limit.SendAsync(_ => Task.FromException(new TaskCanceledException("the call's own time limit")), CancellationToken.None))
            .Should().ThrowAsync<TaskCanceledException>();
        await FluentActions.Awaiting(() => limit.SendAsync(_ => Task.FromException(new HttpRequestException("500")), CancellationToken.None))
            .Should().ThrowAsync<HttpRequestException>();
    }

    private static async Task Until(Func<bool> reached)
    {
        for (var i = 0; i < 500 && !reached(); i++)
            await Task.Delay(10);
        reached().Should().BeTrue();
    }
}
