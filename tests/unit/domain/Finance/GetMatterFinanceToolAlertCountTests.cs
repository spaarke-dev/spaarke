using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Finance;
using Sprk.Bff.Api.Services.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Finance;

/// <summary>
/// ebilling-r1 task 201b (uac-r2): <c>spaarke_get_matter_finance</c> caps <c>activeSignals</c> at <see cref="GetMatterFinanceTool.MaxSignals"/>, so
/// a result of more alerts says how many there were (<c>activeSignalCount</c>, <c>activeSignalsTruncated</c>) and the text says how many it shows.
/// The two members are present only when the alert read succeeded. Maintain-class (ADR-038): pure logic.
/// </summary>
public class GetMatterFinanceToolAlertCountTests
{
    private static FinanceSummaryDto Summary(int alerts) => new()
    {
        MatterId = Guid.NewGuid(),
        CurrentSpend = 10m,
        Budget = 100m,
        BudgetVariance = 90m,
        ActiveSignals = [.. Enumerable.Range(0, alerts).Select(i => new SpendSignalDto
        {
            SignalType = "Spend", Severity = "Warning", Message = $"Alert {i}.", GeneratedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i),
        })],
    };

    private static string Text(ModelContextProtocol.Protocol.CallToolResult result) =>
        ((ModelContextProtocol.Protocol.TextContentBlock)result.Content.Single()).Text;

    [Fact(DisplayName = "201b: more alerts than the cap: the list is the cap, the count is the total, truncated is true, and the text says \"showing 20 of N\"")]
    public void MoreThanTheCap_CarriesTheTotalAndATruncatedFlag_AndTheText()
    {
        var result = GetMatterFinanceTool.ResultOf(Summary(GetMatterFinanceTool.MaxSignals + 5), alertsRead: true);

        var body = result.StructuredContent!.Value;
        body.GetProperty("activeSignals").GetArrayLength().Should().Be(GetMatterFinanceTool.MaxSignals);
        body.GetProperty("activeSignalCount").GetInt32().Should().Be(GetMatterFinanceTool.MaxSignals + 5);
        body.GetProperty("activeSignalsTruncated").GetBoolean().Should().BeTrue();
        var text = Text(result);
        text.Should().Contain("Spend and budget alerts: 25").And.Contain("(showing 20 of 25)");
        text.Split('\n').Count(l => l.StartsWith("- ", StringComparison.Ordinal)).Should().Be(GetMatterFinanceTool.MaxSignals);
    }

    [Theory(DisplayName = "201b: at or under the cap: the count is the total, truncated is false, and the text has no \"showing\" line")]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(20)]
    public void AtOrUnderTheCap_CarriesTheCount_NotTruncated_AndNoShowingLine(int alerts)
    {
        var result = GetMatterFinanceTool.ResultOf(Summary(alerts), alertsRead: true);

        var body = result.StructuredContent!.Value;
        body.GetProperty("activeSignals").GetArrayLength().Should().Be(alerts);
        body.GetProperty("activeSignalCount").GetInt32().Should().Be(alerts);
        body.GetProperty("activeSignalsTruncated").GetBoolean().Should().BeFalse();
        Text(result).Should().NotContain("showing");
    }

    [Fact(DisplayName = "201b: an alert read that did not succeed carries no list, no count and no flag")]
    public void AlertsNotRead_CarriesNeitherTheCountNorTheFlag()
    {
        var result = GetMatterFinanceTool.ResultOf(Summary(0), alertsRead: false);

        var body = result.StructuredContent!.Value;
        body.TryGetProperty("activeSignals", out _).Should().BeFalse();
        body.TryGetProperty("activeSignalCount", out _).Should().BeFalse();
        body.TryGetProperty("activeSignalsTruncated", out _).Should().BeFalse();
        Text(result).Should().Contain("not available here").And.NotContain("showing");
        body.ValueKind.Should().Be(JsonValueKind.Object);
    }
}
