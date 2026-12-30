// REGRESSION - issue #4894: spaarke_get_playbook_run told the model only "The run completed." and node counts, so Copilot said the run's
// results were missing while the run card above its text showed them (the card reads them through the app-only results tool, NFR-07).
// The first fix named only "the run card"; on dev build 112 the model took that for something stored in Spaarke and sent the user to the
// Console, so the text must say that the card is already on screen and that no results are missing.

using FluentAssertions;
using ModelContextProtocol.Protocol;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue4894_CompletedRunResultsInCardTests
{
    private const string CardSentence = "it is already on screen directly above your reply and shows any results the run saved.";

    private static readonly DateTimeOffset Start = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);

    [Theory(DisplayName = "4894: only a completed run's text and summary say that the run card shows its results")]
    [InlineData(PlaybookRunPhase.Completed, true)]
    [InlineData(PlaybookRunPhase.Running, false)]
    [InlineData(PlaybookRunPhase.Failed, false)]
    [InlineData(PlaybookRunPhase.Cancelled, false)]
    public void StatusResult_ByPhase_PointsToTheRunCardOnlyWhenCompleted(PlaybookRunPhase phase, bool pointsToCard)
    {
        var run = new PlaybookRunView(Guid.NewGuid(), Guid.NewGuid(), phase, null, 2, 0, 0, null, Start, null, FromDurableRecord: false);

        var result = GetPlaybookRunTool.StatusResult(run, Start.AddMinutes(1));

        var text = ((TextContentBlock)result.Content.Single()).Text;
        var summary = result.StructuredContent!.Value.GetProperty("result").GetProperty("summary").GetString()!;
        text.Contains(CardSentence, StringComparison.Ordinal).Should().Be(pointsToCard);
        summary.Contains(CardSentence, StringComparison.Ordinal).Should().Be(pointsToCard);
        text.Contains("Do not say that results are missing", StringComparison.Ordinal).Should().Be(pointsToCard);
    }
}
