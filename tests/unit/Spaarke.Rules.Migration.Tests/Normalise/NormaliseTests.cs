using FluentAssertions;
using Spaarke.Rules.Migration.Normalise;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Normalise;

public class ConditionFormatTests
{
    [Theory]
    [InlineData("1 AND (2 OR 3)", "1|2,3", ConditionFormatNote.Ok)]
    [InlineData("1 and 2", "1|2", ConditionFormatNote.Ok)]
    [InlineData("(1 OR 2) AND (3 OR 4)", "1,2|3,4", ConditionFormatNote.Ok)]
    [InlineData("1 AND 2)", "1|2", ConditionFormatNote.Ok)]
    public void Parse_ForAnAndOfOrGroups_ReturnsTheGroups(string format, string expected, ConditionFormatNote note)
    {
        var parsed = ParsedConditionFormat.Parse(format, conditionCount: expected.Replace("|", ",").Split(',').Length);

        Render(parsed).Should().Be(expected);
        parsed.Note.Should().Be(note);
    }

    [Fact]
    public void Parse_WithNoFormat_AndsEveryCondition()
    {
        var parsed = ParsedConditionFormat.Parse(null, conditionCount: 3);

        Render(parsed).Should().Be("1|2|3");
        parsed.Note.Should().Be(ConditionFormatNote.Implicit);
    }

    [Fact]
    public void Parse_WhenTheNumbersUsedDifferFromTheConditionCount_FlagsACountMismatch()
    {
        var parsed = ParsedConditionFormat.Parse("1 AND 3", conditionCount: 2);

        parsed.Note.Should().Be(ConditionFormatNote.CountMismatch);
    }

    [Fact]
    public void Parse_WhenAnOrGroupContainsAnAnd_IsNestedAndHasNoGroups()
    {
        var parsed = ParsedConditionFormat.Parse("(1 AND 2) OR 3", conditionCount: 3);

        parsed.Note.Should().Be(ConditionFormatNote.Nested);
        parsed.Groups.Should().BeNull();
    }

    [Fact]
    public void Parse_ForTextThatIsNotAFormat_IsUnparsable()
    {
        var parsed = ParsedConditionFormat.Parse("AND AND", conditionCount: 2);

        parsed.Note.Should().Be(ConditionFormatNote.Unparsable);
        parsed.Groups.Should().BeNull();
    }

    private static string Render(ParsedConditionFormat parsed) =>
        string.Join("|", parsed.Groups!.Select(g => string.Join(",", g)));
}

public class OffsetTests
{
    private static LegacyLookups Lookups() => new()
    {
        Fields = new Dictionary<long, (string Object, string Name)> { [1] = ("IPRight", "Filing Date") },
        Operators = new Dictionary<long, string>(),
        ValueTypes = new Dictionary<long, string>(),
        OutcomeTypes = new Dictionary<long, string>(),
        MatterTypes = new Dictionary<long, string>(),
        SubTypes = new Dictionary<long, string>(),
        Stages = new Dictionary<long, string>(),
        Treaties = new Dictionary<long, string>(),
        Triggers = new Dictionary<long, string>(),
        Countries = new Dictionary<long, LegacyCountry>(),
        TreatyGroupLinks = [],
        DocCodeMaster = [],
    };

    private static LegacyOutcome Outcome(string? value, long? valueType, long? baseFieldValueType, long? baseField = 1) =>
        new(1, 1, 2, "Label", 3, value, valueType, baseField, baseFieldValueType);

    [Theory]
    [InlineData("3", 8L, 'M', 3L)]
    [InlineData("14", 6L, 'D', 14L)]
    [InlineData("6", 7L, 'M', -6L)]
    [InlineData("30", 5L, 'D', -30L)]
    [InlineData("0", 8L, 'M', 0L)]
    public void OffsetOf_ForAnExactFieldRow_ReadsTheUnitAndDirectionFromTheBaseFieldValueType(string value, long baseFieldValueType, char unit, long amount)
    {
        var offset = RuleNormaliser.OffsetOf(Outcome(value, valueType: 1, baseFieldValueType), Lookups());

        offset.Should().Be(new Offset("IPRight.Filing Date", unit, amount));
    }

    [Theory]
    [InlineData("3", 2L, 8L)]
    [InlineData("soon", 1L, 8L)]
    [InlineData("3", 1L, 99L)]
    [InlineData(null, 1L, 8L)]
    public void OffsetOf_ForARowThatCarriesNoUsableOffset_ReturnsNull(string? value, long valueType, long baseFieldValueType)
    {
        RuleNormaliser.OffsetOf(Outcome(value, valueType, baseFieldValueType), Lookups()).Should().BeNull();
    }

    [Fact]
    public void OffsetOf_WhenThereIsNoBaseField_KeepsTheOffsetWithoutABase()
    {
        var offset = RuleNormaliser.OffsetOf(Outcome("3", 1, 8, baseField: 0), Lookups());

        offset.Should().Be(new Offset(null, 'M', 3));
    }
}

public class CalcCodeCrossCheckTests
{
    [Theory]
    [InlineData(null, CalcCodeCrossCheck.SyntaxEmpty)]
    [InlineData("  ", CalcCodeCrossCheck.SyntaxEmpty)]
    [InlineData("0^6^0", CalcCodeCrossCheck.SyntaxCaret)]
    [InlineData("30/D", CalcCodeCrossCheck.SyntaxSlash)]
    [InlineData("see notes", CalcCodeCrossCheck.SyntaxUnparsed)]
    public void Syntax_ForTheLegacySpellings_NamesTheSyntax(string? calcCode, string expected)
    {
        CalcCodeCrossCheck.Syntax(calcCode).Should().Be(expected);
    }

    [Fact]
    public void Run_WhenCalcCodeDisagreesWithTheOutcomeRows_ReportsTheRuleButTrustsTheOutcomes()
    {
        var agrees = Rule(1, "0^6^0", new Offset("IPRight.Filing Date", 'M', 6));
        var wrongNumber = Rule(2, "0^6^0", new Offset("IPRight.Filing Date", 'M', 3));
        var wrongUnit = Rule(3, "30/D", new Offset("IPRight.Filing Date", 'M', 30));

        var result = CalcCodeCrossCheck.Run([agrees, wrongNumber, wrongUnit]);

        result.Compared.Should().Be(3);
        result.NumericConflicts.Should().Equal(2L);
        result.UnitConflicts.Should().Equal(3L);
    }

    private static NormalisedRule Rule(long id, string calcCode, Offset due) => new()
    {
        Rule = new LegacyRule(id, "Activity", 2, 1, [], [], [], [], null, 2, calcCode, true, null, null, null, null),
        Triggers = new HashSet<long>(),
        Conditions = [],
        Format = ParsedConditionFormat.Parse(null, 0),
        Outcomes = [],
        NewTasks = [],
        NewActions = [],
        Updates = [],
        IpUpdates = [],
        OtherUpdates = [],
        CreatedLabels = new HashSet<string>(),
        Due = due,
        IpUpdateOffsets = [],
        FreeText = string.Empty,
    };
}
