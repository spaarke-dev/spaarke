using FluentAssertions;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// #4478: the record's name (<c>sprk_name</c>, the summary every reader of the record is given) is built from the record class and the
/// catalog labels of the actions taken. What a person typed (the reason, a step's values) never reaches it.
/// </summary>
public sealed partial class DecisionRecordWriterTests
{
    private const string Typed = "ZQX4478 typed text";

    [Fact]
    public async Task Summary_OfADismissalWithATypedReason_IsTheClassOnly()
    {
        var h = new Harness();

        await h.Writer.WriteAsync(Request(steps: [Skipped("mark-complete")], reason: Typed) with { GateTier = null });

        h.Row.GetAttributeValue<string>("sprk_reason").Should().Be(Typed, "the reason is stored in its own column");
        h.Row.GetAttributeValue<string>("sprk_name").Should().Be("Dismissal");
    }

    [Fact]
    public async Task Summary_OfAReviewedAction_NamesTheActionsTaken_NeverTheirValuesOrTheReason()
    {
        var h = new Harness();
        var step = new DecisionRecordStep("revise-budget", true, new Dictionary<string, object?> { ["amount"] = 125000.5m, ["reason"] = Typed }, "Done");

        await h.Writer.WriteAsync(Request(steps: [step, Skipped("send-budget-inquiry")], reason: Typed));

        h.Row.GetAttributeValue<string>("sprk_steps").Should().Contain(Typed, "the values are stored with the step");
        h.Row.GetAttributeValue<string>("sprk_name").Should().Be("Judgement: Revise budget");
    }

    [Theory] // The gate's reason is not typed by anyone: these are CommunicationRuleGate's constant deny codes.
    [InlineData("rule-matched-confidence-below-threshold")]
    [InlineData("no-matching-rule")]
    [InlineData("rule-store-read-failed")]
    public async Task Summary_OfAGateDeny_CarriesTheGatesConstantCode_AndNothingElseOfTheRequest(string code)
    {
        var h = FiledCommunication(("sprk_regardingmatter", "sprk_matter", MatterId));

        await h.Writer.WriteGateDecisionAsync(Gate(authorize: false, reason: code));

        h.Row.GetAttributeValue<string>("sprk_name").Should().Be($"Judgement: denied ({code})");
    }
}
