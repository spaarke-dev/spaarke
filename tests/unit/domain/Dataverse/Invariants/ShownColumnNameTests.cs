using FluentAssertions;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The column a refusal names is shown escaped, whichever result carries it (spaarke-data-onboarding-r1 task 015, condition K3 of
/// the bulk writer): a key of a source row can hold a line break and must not reach a log or a report as one.
/// </summary>
public sealed class ShownColumnNameTests
{
    private const string Forged = "sprk_name\r\nINFO loaded";
    private const string Shown = @"sprk_name\u000D\u000AINFO loaded";

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("sprk_matter@odata.bind", "sprk_matter@odata.bind")]
    [InlineData(" sprk_name ", " sprk_name ")]
    [InlineData(Forged, Shown)]
    [InlineData("sprk_name\u00A0", @"sprk_name\u00A0")]
    [InlineData("sprk_x\uFF20odata.bind", @"sprk_x\uFF20odata.bind")]
    public void AName_IsShownEscaped_AndAWellFormedOneAsItIs(string? column, string? expected) =>
        ShownColumnName.Of(column).Should().Be(expected);

    [Theory]
    [InlineData('a')]
    [InlineData('\n')]
    public void ALongName_IsCut_NeverInsideAnEscape_AndShowingItAgainChangesNothing(char c)
    {
        var shown = ShownColumnName.Of(new string(c, 500))!;

        shown.Length.Should().BeLessThanOrEqualTo(ShownColumnName.MaxLength);
        shown.Should().EndWith(c == 'a' ? "a..." : @"\u000A...");
        ShownColumnName.Of(shown).Should().Be(shown);
        ShownColumnName.Of(new string('a', ShownColumnName.MaxLength)).Should().NotContain(".");
    }

    [Fact]
    public void EveryResultThatNamesAColumn_ShowsIt()
    {
        var reason = $"Column '{Forged}' is refused.";
        var check = CheckResult.Reject("x.refused", Forged, reason);
        var decision = InvariantRowDecision.Reject("x.refused", Forged, reason);
        var row = new BulkWriteRowResult(0, "1", BulkWriteRowStatus.Rejected, Column: Forged);

        check.Column.Should().Be(Shown);
        check.Reason.Should().Be($"Column '{Shown}' is refused.");
        decision.Column.Should().Be(Shown);
        decision.Reason.Should().Be($"Column '{Shown}' is refused.");
        row.Column.Should().Be(Shown);
        (row with { Column = "other\n" }).Column.Should().Be(@"other\u000A");
    }
}
