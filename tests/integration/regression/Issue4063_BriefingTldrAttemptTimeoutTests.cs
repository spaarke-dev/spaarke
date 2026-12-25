// Regression for #4063: one stalled TL;DR model call used up a whole Daily Briefing render. On dev (2026-12-08 05:29Z) the
// call that normally answers in 0.8–1.9 s gave no answer for 11.5 s, and spaarke_get_briefing hit its 27 s budget
// (briefing.timeout). DailyBriefingNarrator now gives each TL;DR attempt its own limit and tries once more.
//
// The narrator is driven end to end through NarrateAsync; only its module boundaries are mocked (the Action row source,
// the model client and the scrubber), as in DailyBriefingNarratorItemRefsTests. A stalled model call is a task that ends
// only when its token is cancelled; time is a FakeTimeProvider, so nothing here waits on the wall clock.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Narrators;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue4063_BriefingTldrAttemptTimeoutTests
{
    private const string TldrActionCode = "BRIEF-NARRATE-TLDR";

    /// <summary>A safety net for a broken test, not a timing assertion: no step here should come near it.</summary>
    private static readonly TimeSpan Safety = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task NarrateAsync_WhenTheFirstTldrAttemptStalls_TriesAgainAndReturnsTheBriefing()
    {
        var harness = new Harness(stallingAttempts: [1]);

        var narrating = harness.Narrator.NarrateAsync(BuildRequest(), CancellationToken.None);
        await harness.WaitForAttemptAsync(1);
        harness.Time.Advance(DailyBriefingNarrator.TldrAttemptTimeout);

        var response = await narrating.WaitAsync(Safety);

        response.Tldr.Summary.Should().Be("One item needs attention.");
        response.ChannelNarratives.Should().ContainSingle().Which.Bullets.Should().ContainSingle();
        harness.Attempts.Should().Be(2, "the stalled attempt is abandoned at its limit and the call is made once more");
    }

    [Fact]
    public async Task NarrateAsync_WhenEveryTldrAttemptStalls_FailsWithTimeoutAfterTwoAttempts_NotACancellation()
    {
        var harness = new Harness(stallingAttempts: [1, 2]);

        var narrating = harness.Narrator.NarrateAsync(BuildRequest(), CancellationToken.None);
        await harness.WaitForAttemptAsync(1);
        harness.Time.Advance(DailyBriefingNarrator.TldrAttemptTimeout);
        await harness.WaitForAttemptAsync(2);
        harness.Time.Advance(DailyBriefingNarrator.TldrAttemptTimeout);

        // A TimeoutException, not an OperationCanceledException: the render route lets only the CALLER's cancellation
        // through, so this becomes its existing 500 (and the MCP tool's briefing.failed) instead of an aborted request.
        // The message pins it to the NARRATOR's TimeoutException: WaitAsync's own safety net also throws TimeoutException, so
        // without it a fix that left the last attempt unbounded would still pass here (after 30 s of wall clock).
        var failure = await FluentActions.Awaiting(() => narrating.WaitAsync(Safety)).Should().ThrowAsync<TimeoutException>()
            .WithMessage($"*{TldrActionCode}*{DailyBriefingNarrator.TldrMaxAttempts} attempts*");
        failure.Which.Should().NotBeAssignableTo<OperationCanceledException>();
        harness.Attempts.Should().Be(DailyBriefingNarrator.TldrMaxAttempts);
    }

    [Fact]
    public async Task NarrateAsync_WhenTheCallerCancelsDuringTheTldrCall_PropagatesTheCancellationWithoutRetrying()
    {
        var harness = new Harness(stallingAttempts: [1]);
        using var caller = new CancellationTokenSource();

        var narrating = harness.Narrator.NarrateAsync(BuildRequest(), caller.Token);
        await harness.WaitForAttemptAsync(1);
        caller.Cancel();

        await FluentActions.Awaiting(() => narrating.WaitAsync(Safety)).Should().ThrowAsync<OperationCanceledException>();
        harness.Attempts.Should().Be(1, "only the attempt's own limit is retried; the caller's cancellation ends the call");
    }

    [Fact]
    public async Task NarrateAsync_WhenTheTldrCallAnswers_MakesOneCall()
    {
        var harness = new Harness(stallingAttempts: []);

        var response = await harness.Narrator.NarrateAsync(BuildRequest(), CancellationToken.None).WaitAsync(Safety);

        response.Tldr.Summary.Should().Be("One item needs attention.");
        harness.Attempts.Should().Be(1);
    }

    // ─── Test infrastructure ──────────────────────────────────────────────────────────────

    private static DailyBriefingNarrateRequest BuildRequest()
    {
        var item = new ChannelItemDto
        {
            Id = "item-1",
            Title = "Review engagement letter",
            RegardingName = "Acme Matter",
            RegardingEntityType = "sprk_matter",
            RegardingId = "11111111-1111-1111-1111-111111111111",
            SourceEntityType = "sprk_event",
        };

        return new DailyBriefingNarrateRequest
        {
            Categories = [new NotificationCategoryDto { Name = item.SourceEntityType, Count = 1, UnreadCount = 1 }],
            PriorityItems = [],
            TotalNotificationCount = 1,
            Channels = [new ChannelNarrationInput { Category = item.SourceEntityType, Label = item.SourceEntityType, Items = [item] }],
        };
    }

    private sealed class Harness
    {
        private readonly HashSet<int> _stalling;
        private readonly SemaphoreSlim _started = new(0);
        private int _attempts;
        private int _seen;

        public Harness(int[] stallingAttempts)
        {
            _stalling = [.. stallingAttempts];
            Time = new FakeTimeProvider();

            var actions = new Mock<AnalysisActionService>(MockBehavior.Loose,
                new HttpClient { BaseAddress = new Uri("https://example.crm.dynamics.com/api/data/v9.2/") },
                new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://example.crm.dynamics.com/api/data/v9.2/" })
                    .Build(),
                new NoopTokenCredential(),
                NullLogger<AnalysisActionService>.Instance);
            actions.Setup(s => s.GetActionByCodeAsync(TldrActionCode, It.IsAny<CancellationToken>())).ReturnsAsync(TldrAction());

            var answer = JsonSerializer.Serialize(new { summary = "One item needs attention.", keyTakeaways = Array.Empty<string>() });
            var llm = new Mock<IOpenAiClient>(MockBehavior.Strict);
            llm.Setup(c => c.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), TldrActionCode.Replace('-', '_'),
                    It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns((string _, BinaryData _, string _, string? _, int? _, float? _, CancellationToken token) =>
                {
                    var attempt = Interlocked.Increment(ref _attempts);
                    _started.Release();
                    if (!_stalling.Contains(attempt))
                    {
                        return Task.FromResult(answer);
                    }

                    // A stalled model call: no answer until the token is cancelled.
                    var stalled = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    token.Register(() => stalled.TrySetCanceled(token));
                    return stalled.Task;
                });

            var scrubber = new Mock<IEntityNameScrubber>(MockBehavior.Loose);
            scrubber.Setup(s => s.Scrub(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()))
                .Returns(new EntityNameScrubResult { ScrubbedText = string.Empty, RemovedTerms = Array.Empty<string>() });

            Narrator = new DailyBriefingNarrator(actions.Object, llm.Object, scrubber.Object, NullLogger<DailyBriefingNarrator>.Instance, Time);
        }

        public FakeTimeProvider Time { get; }

        public DailyBriefingNarrator Narrator { get; }

        public int Attempts => Volatile.Read(ref _attempts);

        /// <summary>Returns once the model call for <paramref name="attempt"/> has been made (so its limit is running).</summary>
        public async Task WaitForAttemptAsync(int attempt)
        {
            while (_seen < attempt)
            {
                (await _started.WaitAsync(Safety)).Should().BeTrue($"attempt {attempt} should have been made");
                _seen++;
            }
        }

        private static AnalysisAction TldrAction() => new()
        {
            Id = Guid.NewGuid(),
            Name = TldrActionCode,
            SystemPrompt = "TLDR.",
            OutputSchemaJson = """{"type":"object","properties":{"summary":{"type":"string"},"keyTakeaways":{"type":"array","items":{"type":"string"}}},"required":["summary","keyTakeaways"],"additionalProperties":false}""",
            SortOrder = 0,
            ExecutorType = ExecutorType.AiAnalysis,
            OwnerType = ScopeOwnerType.System,
            Temperature = 0.0m,
        };
    }

    private sealed class NoopTokenCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("test-token", DateTimeOffset.MaxValue);

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(new Azure.Core.AccessToken("test-token", DateTimeOffset.MaxValue));
    }
}
