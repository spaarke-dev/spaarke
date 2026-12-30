using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Registry.QualityRules;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Registry;

/// <summary>Task 034: the quality rules <c>range</c>, <c>oneOf</c> and <c>dateOrder</c>, over values as staging gives them back.</summary>
public class QualityRulesTests
{
    private const string Midnight = "2026-03-10T00:00:00+00:00";

    private static readonly TableDescriptor Matters = new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries).Find("sprk_matter")!;
    private static readonly RangeRule Range = new();
    private static readonly OneOfRule OneOf = new();
    private static readonly DateOrderRule DateOrder = new();

    private static Dictionary<string, object?> Row(params (string Column, object? Value)[] values) => values.ToDictionary(value => value.Column, value => value.Value);

    // ---- range ----

    public static TheoryData<object?, string, string, string?> Numbers => new()
    {
        { 1L, "1", "10", null },
        { 10L, "1", "10", null },
        { 0L, "1", "10", "below" },
        { 11L, "1", "10", "above" },
        { 0.99m, "1", "10", "below" },
        { 10.01m, "1", "10", "above" },
        { 1L, "1.0", "", null }, // staging gives 1.0 back as a whole number
        { 1L, "1.5", "", "below" },
        { -3L, "", "-2.5", null },
        { -2L, "", "-2.5", "above" },
        { long.MaxValue, "", "10", "above" },
        { 1e300, "", "10", "above" }, // a number no decimal holds
        { -1e300, "1", "", "below" },
        { null, "1", "10", null },
        { "", "1", "10", null },
        { " \t", "1", "10", null },
    };

    [Theory]
    [MemberData(nameof(Numbers))]
    public void Range_ANumber_IsHeldToBothEnds_AndEachEndIsIn(object? value, string lowest, string highest, string? side) => Holds(value, lowest, highest, side);

    [Theory]
    [InlineData("2026-03-10T00:00:00+00:00", null)]
    [InlineData("2026-03-09T23:59:59+00:00", "below")]
    [InlineData("2026-03-12T00:00:00+00:00", null)]
    [InlineData("2026-03-12T23:59:59+00:00", null)] // the whole last day
    [InlineData("2026-03-13T00:00:00+00:00", "above")]
    [InlineData("2026-03-10T00:30:00+14:00", null)] // the day the source shows, which is the day before in UTC
    [InlineData("2026-03-12T23:30:00-05:00", null)] // and the day after
    [InlineData("2026-03-09T23:30:00-05:00", "below")]
    [InlineData("2026-03-13T00:30:00+14:00", "above")]
    [InlineData(null, null)]
    public void Range_ADate_IsHeldToTheDayTheSourceShows(string? value, string? side) => Holds(value, "2026-03-10", "2026-03-12", side);

    [Fact]
    public void Range_WithoutTheHighest_HasNone() =>
        (Range.Judge(Row(("a", 99L)), ["a", "1"]), Range.Judge(Row(("a", 0L)), ["a", "1"])).Should().Be((null, "a is below the lowest value."));

    /// <summary>The type is a finding of the schema: the rule passes the value and says that it did not compare it.</summary>
    [Theory]
    [InlineData("12", "1", "10")]
    [InlineData(true, "1", "10")]
    [InlineData("2026-03-09T00:00:00+00:00", "1", "10")]
    [InlineData(5L, "2026-03-10", "2026-03-12")]
    [InlineData("2026-03-09", "2026-03-10", "2026-03-12")]
    [InlineData("not a date", "2026-03-10", "")]
    public void Range_AValueOfAnotherType_PassesAndIsNotCompared(object value, string lowest, string highest) =>
        (Range.Judge(Row(("a", value)), ["a", lowest, highest]), Range.Compares(Row(("a", value)), ["a", lowest, highest])).Should().Be((null, false));

    private static void Holds(object? value, string lowest, string highest, string? side)
    {
        string[] arguments = ["a", lowest, highest];
        Range.Judge(Row(("a", value)), arguments).Should().Be(side is null ? null : $"a is {side} the {(side == "below" ? "lowest" : "highest")} value.");
        Range.Compares(Row(("a", value)), arguments).Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_openeddate|2026-01-01|2026-01-01", "")]
    [InlineData("sprk_openeddate|2026-01-01", "")]
    [InlineData("sprk_openeddate||-1.5", "")]
    [InlineData("sprk_openeddate", "it takes a column, the lowest value and the highest value; one of the two may be an empty text")]
    [InlineData("sprk_openeddate|1|2|3", "it takes a column, the lowest value and the highest value; one of the two may be an empty text")]
    [InlineData("sprk_nosuchcolumn|1|2", "the table has no column 'sprk_nosuchcolumn'")]
    [InlineData("sprk_openeddate||", "it has neither a lowest nor a highest value")]
    [InlineData("sprk_openeddate|2|1", "the lowest value is above the highest")]
    [InlineData("sprk_openeddate|2026-01-02|2026-01-01", "the lowest value is above the highest")]
    [InlineData("sprk_openeddate|1|2026-01-01", "one of the two values is a number and the other a date")]
    [InlineData("sprk_openeddate|a|2026-02-30", "argument 2 is neither a number nor a date such as 2026-01-31|argument 3 is neither a number nor a date such as 2026-01-31")]
    [InlineData("sprk_openeddate|1,5", "argument 2 is neither a number nor a date such as 2026-01-31")]
    public void Range_ChecksItsArguments(string arguments, string problems) => Checks(Range, arguments, problems);

    // ---- oneOf ----

    public static TheoryData<object?, bool> Listed => new()
    {
        { "US", true },
        { " US ", true },
        { "us", false },
        { "USA", false },
        { "1", false }, // a text is compared as text, and the list has 1.0
        { 1L, true }, // 1.0 in the list, and staging gives 1.0 back as a whole number
        { 2.5m, true },
        { 2L, false },
        { 2.5000001m, false },
        { 1e300, false },
        { true, true },
        { false, false },
        { null, true },
        { "", true },
        { " ", true },
    };

    [Theory]
    [MemberData(nameof(Listed))]
    public void OneOf_AValue_IsOneOfTheList(object? value, bool passes) =>
        OneOf.Judge(Row(("a", value)), ["a", "EP", "US", "1.0", "2.50", "true"]).Should().Be(passes ? null : "a is none of the listed values.");

    [Theory]
    [InlineData("sprk_mattername|US", "")]
    [InlineData("sprk_mattername", "it takes a column and at least one value")]
    [InlineData("", "it takes a column and at least one value")]
    [InlineData("sprk_nosuchcolumn|US", "the table has no column 'sprk_nosuchcolumn'")]
    [InlineData("sprk_mattername|US||EP ", "argument 3 is blank or has white space around it, so it would never match|argument 4 is blank or has white space around it, so it would never match")]
    public void OneOf_ChecksItsArguments(string arguments, string problems) => Checks(OneOf, arguments, problems);

    // ---- dateOrder ----

    [Theory]
    [InlineData(Midnight, "2026-03-11T00:00:00+00:00", true)]
    [InlineData(Midnight, Midnight, true)]
    [InlineData("2026-03-11T00:00:00+00:00", Midnight, false)]
    // Two dates without a time: the days, whatever their offsets.
    [InlineData("2026-03-10T00:00:00-05:00", "2026-03-10T00:00:00+01:00", true)]
    [InlineData("2026-03-11T00:00:00+14:00", "2026-03-10T00:00:00-05:00", false)]
    // One date without a time: a day is not before or after a time within it.
    [InlineData("2026-03-10T09:30:00+00:00", Midnight, true)]
    [InlineData(Midnight, "2026-03-10T09:30:00+00:00", true)]
    [InlineData("2026-03-11T00:30:00+00:00", Midnight, false)]
    [InlineData("2026-03-10T23:30:00-05:00", Midnight, true)]
    // Two times: the moments.
    [InlineData("2026-03-10T09:30:00+00:00", "2026-03-10T09:30:00+00:00", true)]
    [InlineData("2026-03-10T09:30:01+00:00", "2026-03-10T09:30:00+00:00", false)]
    [InlineData("2026-03-10T09:30:00+01:00", "2026-03-10T08:30:00+00:00", true)]
    [InlineData("2026-03-11T01:00:00+14:00", "2026-03-10T12:00:00+00:00", true)]
    [InlineData("2026-03-10T23:00:00-05:00", "2026-03-11T01:00:00+00:00", false)]
    // One day, one of the two at exactly one o'clock: that is the first moment of a day whose midnight the clock skips.
    [InlineData("2026-03-10T09:30:00+00:00", "2026-03-10T01:00:00+00:00", true)]
    [InlineData("2026-03-10T01:00:00+00:00", "2026-03-10T00:30:00+00:00", true)]
    [InlineData("2026-03-10T09:30:00+00:00", "2026-03-10T01:00:01+00:00", false)]
    [InlineData("2026-03-10T09:30:00+00:00", "2026-03-10T08:00:00+00:00", false)]
    [InlineData("2026-03-11T00:30:00+00:00", "2026-03-10T01:00:00+00:00", false)] // another day
    public void DateOrder_TheFirst_IsNotAfterTheSecond(string first, string second, bool passes)
    {
        var row = Row(("a", first), ("b", second));

        DateOrder.Judge(row, ["a", "b"]).Should().Be(passes ? null : "a is after b.");
        DateOrder.Compares(row, ["a", "b"]).Should().BeTrue();
    }

    /// <summary>Sao Paulo began 4 November 2018 at one o'clock, so the date alone is staged at that time.</summary>
    [Theory]
    [InlineData("2018-11-04 09:30", "yyyy-MM-dd HH:mm", "2018-11-04", "yyyy-MM-dd", true)]
    [InlineData("2018-11-05 09:30", "yyyy-MM-dd HH:mm", "2018-11-04", "yyyy-MM-dd", false)]
    [InlineData("2018-11-04 09:30", "yyyy-MM-dd HH:mm", "2018-11-04 08:00", "yyyy-MM-dd HH:mm", false)]
    public void DateOrder_ADateWithoutATime_OnADayWhoseMidnightIsSkipped_StandsForTheDay(
        string first, string firstFormat, string second, string secondFormat, bool passes)
    {
        object? Staged(string value, string format) => new ParseDateFunction().Apply([value, format, "America/Sao_Paulo"]).Value;

        DateOrder.Judge(Row(("a", Staged(first, firstFormat)), ("b", Staged(second, secondFormat))), ["a", "b"])
            .Should().Be(passes ? null : "a is after b.");
    }

    [Theory]
    [InlineData(null, Midnight, true)]
    [InlineData(Midnight, null, true)]
    [InlineData(" ", "not a date", true)]
    [InlineData("2026-03-10", "2026-03-09", false)]
    [InlineData(Midnight, "not a date", false)]
    [InlineData(5L, 4L, false)]
    [InlineData(true, Midnight, false)]
    public void DateOrder_ABlank_Passes_AndAValueThatIsNoDatePassesAndIsNotCompared(object? first, object? second, bool isCompared) =>
        (DateOrder.Judge(Row(("a", first), ("b", second)), ["a", "b"]), DateOrder.Compares(Row(("a", first), ("b", second)), ["a", "b"])).Should().Be((null, isCompared));

    [Theory]
    [InlineData("sprk_openeddate|sprk_closeddate", "")]
    [InlineData("sprk_openeddate", "it takes two columns, the earlier date first")]
    [InlineData("sprk_openeddate|sprk_closeddate|sprk_nextreviewdate", "it takes two columns, the earlier date first")]
    [InlineData("sprk_openeddate|sprk_openeddate", "it names one column twice")]
    [InlineData("sprk_openeddate|sprk_nosuchcolumn", "the table has no column 'sprk_nosuchcolumn'")]
    public void DateOrder_ChecksItsArguments(string arguments, string problems) => Checks(DateOrder, arguments, problems);

    // ---- all ----

    [Fact]
    public void AColumnTheRowDoesNotHave_IsABlank()
    {
        var row = Row();

        new[] { Range.Judge(row, ["a", "1"]), OneOf.Judge(row, ["a", "1"]), DateOrder.Judge(row, ["a", "b"]) }.Should().OnlyContain(wrong => wrong == null);
        new[] { Range.Compares(row, ["a", "1"]), ((IQualityRule)OneOf).Compares(row, ["a", "1"]), DateOrder.Compares(row, ["a", "b"]) }.Should().OnlyContain(compared => compared);
    }

    /// <summary>The arguments are written with a bar between them, and so are the expected problems.</summary>
    private static void Checks(IQualityRule rule, string arguments, string problems) =>
        rule.CheckArguments(Matters, arguments.Length == 0 ? [] : arguments.Split('|')).Should().Equal(problems.Length == 0 ? [] : problems.Split('|'));
}
