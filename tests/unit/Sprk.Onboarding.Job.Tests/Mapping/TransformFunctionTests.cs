using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Sprk.Onboarding.Job.Registry;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping;

/// <summary>Task 032 (spec FR-06): the closed list of transform functions. A value a function cannot take is a row error, never an exception.</summary>
public sealed class TransformFunctionTests : IDisposable
{
    private readonly MappingFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private TransformResult Apply(string function, params object?[] arguments) => _fixture.Functions.Find(function)!.Apply(arguments);

    /// <summary>A mapped value must not differ between two machines: casing does not follow the version of their ICU.</summary>
    [Fact]
    public void UpperAndLower_OfEveryCharacter_AreThoseOfTheRuntimesOwnTables()
    {
        var upper = _fixture.Functions.Find("upper")!;
        var lower = _fixture.Functions.Find("lower")!;
        var changes = new StringBuilder();
        for (var code = 0; code <= 0x10FFFF; code++)
        {
            if (!Rune.IsValid(code))
            {
                continue;
            }

            var text = char.ConvertFromUtf32(code);
            foreach (var (mark, function) in new[] { ('U', upper), ('L', lower) })
            {
                var changed = (string)function.Apply([text]).Value!;
                if (!string.Equals(changed, text, StringComparison.Ordinal))
                {
                    changes.Append(CultureInfo.InvariantCulture, $"{mark} {code:X} {char.ConvertToUtf32(changed, 0):X}\n");
                }
            }
        }

        // The hash of the same lines from .NET 10 with DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1, which changes case by its own tables.
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(changes.ToString())))
            .Should().Be("fbc8035900a27d0795daaca1d0caf3b3a765b31db5ec046a8d299658b0d1a37e");
    }

    [Fact]
    public void Upper_HalfASurrogatePair_StaysAsItIs() =>
        Apply("upper", "\u00E9\uD800b\U00010428").Value.Should().Be("\u00C9\uD800B\U00010400");

    private IReadOnlyList<string> Check(string function, params object?[] arguments) => _fixture.Functions.Find(function)!.CheckArguments(
        [.. arguments.Select(argument => argument is Column column ? new TransformArgument(column.Name, null) : new TransformArgument(null, argument))]);

    private sealed record Column(string Name);

    private static readonly Column AColumn = new("A");

    private static List<object?> List(params object?[] values) => [.. values];

    [Fact]
    public void Names_AreTheClosedListOfR1() => _fixture.Functions.Names.Should().BeEquivalentTo(
        "copy", "constant", "concat", "split", "trim", "upper", "lower", "parse_date", "parse_number", "parse_bool",
        "normalise_identifier", "source_key", "parent_key", "code_list", "user_ref");

    [Theory]
    [InlineData("copy", " a ", " a ")]
    [InlineData("copy", 5L, 5L)]
    [InlineData("copy", null, null)]
    [InlineData("constant", "X", "X")]
    [InlineData("trim", "\u00A0 a b\t", "a b")]
    [InlineData("trim", "  ", null)]
    [InlineData("upper", "ab\u00E9i", "AB\u00C9I")]
    [InlineData("lower", "ABI", "abi")]
    [InlineData("upper", "a\u017Fb", "A\u017FB")] // the long s: ICU alone makes S of it
    [InlineData("normalise_identifier", "de \u017F1", "DE\u017F1")]
    [InlineData("lower", null, null)]
    [InlineData("normalise_identifier", "abc 123", "ABC123")]
    [InlineData("normalise_identifier", "ABC123", "ABC123")]
    [InlineData("normalise_identifier", " ep\u00A019 123.4\t", "EP19123.4")]
    public void Apply_FunctionOfOneValue_GivesTheValue(string function, object? value, object? expected) =>
        Apply(function, value).Should().Be(TransformResult.Of(expected));

    [Fact]
    public void Concat_MissingValues_LeavesThemOutWithTheirSeparator()
    {
        Apply("concat", " - ", "A", null, "  ", 7L, 1.50m).Value.Should().Be("A - 7 - 1.5");
        Apply("concat", " - ", null, "").Value.Should().BeNull();
    }

    [Theory]
    [InlineData("Smith, John", 1L, "Smith")]
    [InlineData("Smith, John", 2L, "John")]
    [InlineData("Smith, John", 3L, null)]
    [InlineData("Smith,", 2L, null)]
    [InlineData(null, 1L, null)]
    public void Split_PartOfAText_GivesItTrimmedOrNothing(string? value, long part, string? expected) =>
        Apply("split", value, ",", part).Should().Be(TransformResult.Of(expected));

    [Theory]
    [InlineData("31/01/2020", "dd/MM/yyyy", "America/New_York", "2020-01-31T00:00:00-05:00")]
    [InlineData("31/07/2020", "dd/MM/yyyy", "America/New_York", "2020-07-31T00:00:00-04:00")]
    [InlineData("2020-01-31 17:45", "yyyy-MM-dd HH:mm", "Europe/Berlin", "2020-01-31T17:45:00+01:00")]
    [InlineData("2020-01-31T23:30:00Z", "yyyy-MM-ddTHH:mm:ssK", "Europe/Berlin", "2020-02-01T00:30:00+01:00")]
    [InlineData("2020-10-25 02:30", "yyyy-MM-dd HH:mm", "Europe/Berlin", "2020-10-25T02:30:00+01:00")] // the hour the clock repeats
    [InlineData("2020-10-25T00:30:00Z", "yyyy-MM-ddTHH:mm:ssK", "Europe/Berlin", "2020-10-25T02:30:00+02:00")] // its first pass, stated by the offset
    [InlineData("2018-11-04", "yyyy-MM-dd", "America/Sao_Paulo", "2018-11-04T01:00:00-02:00")] // a day that starts at one o'clock
    public void ParseDate_DateInTheSourcesZone_KeepsTheDayAndTheMoment(string? value, string format, string zone, string? expected) =>
        Apply("parse_date", value, format, zone).Should().Be(TransformResult.Of(expected));

    [Theory]
    [InlineData("31 Jan 2020", "dd MMM yyyy", "2020-01-31T00:00:00+00:00")]
    [InlineData("2020-01-31T23:30:00Z", "yyyy-MM-ddTHH:mm:ss'Z'", "2020-01-31T23:30:00+00:00")]
    [InlineData("31/12/49", "dd/MM/yy", "2049-12-31T00:00:00+00:00")] // where a year of two digits changes its century
    [InlineData("01/01/50", "dd/MM/yy", "1950-01-01T00:00:00+00:00")]
    [InlineData("  ", "dd/MM/yyyy", null)]
    [InlineData(null, "dd/MM/yyyy", null)]
    public void ParseDate_DateInUtc_KeepsTheDayAndTheMoment(string? value, string format, string? expected) =>
        Apply("parse_date", value, format, "UTC").Should().Be(TransformResult.Of(expected));

    [Theory]
    [InlineData("31/02/2020")]
    [InlineData("01/31/2020")]
    [InlineData("Confidential")]
    public void ParseDate_NoSuchDate_FailsTheRowWithoutItsValue(string value) =>
        Apply("parse_date", value, "dd/MM/yyyy", "UTC").Should().Be(TransformResult.Failed("date-invalid", "The value is not a date in the format dd/MM/yyyy."));

    [Fact]
    public void ParseDate_HourTheClockSkips_FailsTheRowWithoutItsValue() =>
        Apply("parse_date", "2020-03-29 02:30", "yyyy-MM-dd HH:mm", "Europe/Berlin").Should().Be(
            TransformResult.Failed("date-not-in-zone", "The clock in Europe/Berlin skips the hour the value states."));

    [Theory]
    [InlineData("1,234,567.50", "en-US", "1234567.5")]
    [InlineData("1.234.567,50", "de-DE", "1234567.5")]
    [InlineData("1 234,5", "fr-FR", "1234.5")]
    [InlineData("1\u202F234,5", "fr-FR", "1234.5")]
    [InlineData("1'234.5", "de-CH", "1234.5")]
    [InlineData("-12", "en-GB", "-12")]
    [InlineData("1234.5", "en-US", "1234.5")]
    [InlineData(".5", "en-US", "0.5")]
    [InlineData("-.50", "en-US", "-0.5")]
    [InlineData(",5", "de-DE", "0.5")]
    [InlineData("+1,234.5", "en-US", "1234.5")]
    [InlineData("+,5", "fr-FR", "0.5")]
    [InlineData("\u22121\u00A0234,5", "sv-SE", "-1234.5")]
    [InlineData("-1234,5", "sv-SE", "-1234.5")]
    public void ParseNumber_AsItsCultureWritesIt_GivesTheNumber(string value, string culture, string expected) =>
        Apply("parse_number", value, culture).Value.Should().Be(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("1,5", "en-US")]
    [InlineData("1.5", "de-DE")]
    [InlineData("1,23,456", "en-US")]
    [InlineData("1.2.3", "en-US")]
    [InlineData("12.", "en-US")]
    [InlineData("-", "en-US")]
    [InlineData("+", "en-US")]
    [InlineData(".", "en-US")]
    [InlineData("-.", "en-US")]
    [InlineData("+-5", "en-US")]
    [InlineData(",5", "en-US")]
    [InlineData(",234.5", "en-US")]
    [InlineData("5-", "en-US")]
    [InlineData("(5)", "en-US")]
    [InlineData("\u22125", "en-US")]
    [InlineData("1e5", "en-US")]
    [InlineData("\u0661\u0662", "en-US")]
    [InlineData("99999999999999999999999999999999", "en-US")]
    public void ParseNumber_NotWrittenInItsCulture_FailsTheRowWithoutItsValue(string value, string culture) =>
        Apply("parse_number", value, culture).Should().Be(TransformResult.Failed("number-invalid", $"The value is not a number as {culture} writes it."));

    [Fact]
    public void ParseNumber_ValueThatIsANumberOrMissing_StaysAsItIs()
    {
        Apply("parse_number", 1.5m, "de-DE").Value.Should().Be(1.5m);
        Apply("parse_number", " ", "de-DE").Should().Be(TransformResult.Of(null));
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData(1L, true)]
    [InlineData(" N ", false)]
    [InlineData("", null)]
    public void ParseBool_ValueOfASet_GivesItsSide(object value, object? expected) =>
        Apply("parse_bool", value, List("Y", 1L), List("N", 0L)).Should().Be(TransformResult.Of(expected));

    [Fact]
    public void ParseBool_ValueOfNeitherSet_FailsTheRowWithoutItsValue()
    {
        var result = Apply("parse_bool", "Confidential", List("Y"), List("N"));

        result.ErrorCode.Should().Be("bool-unknown");
        result.Reason.Should().NotContain("Confidential");
    }

    [Theory]
    [InlineData("AB-1.2_3", "AB-1.2_3")]
    [InlineData(" 42 ", "42")]
    [InlineData(42L, "42")]
    public void SourceKey_ValueTheKeyCanHold_IsUnchanged(object value, string expected) =>
        Apply("source_key", value).Should().Be(TransformResult.Of(expected));

    [Theory]
    [InlineData("/")]
    [InlineData("#")]
    [InlineData("<")]
    [InlineData(">")]
    [InlineData("*")]
    [InlineData("%")]
    [InlineData("&")]
    [InlineData(":")]
    [InlineData("\\")]
    [InlineData("?")]
    [InlineData("+")]
    public void SourceKey_ReservedCharacter_GivesAHashInHex(string character) =>
        Apply("source_key", $"A{character}1").Value.Should().BeOfType<string>().Which.Should().MatchRegex("^[0-9a-f]{64}$");

    // Characters that Dataverse compares as equal to another one, or to none, and the job without culture data does not.
    [Theory]
    [InlineData("caf\u00E9")]
    [InlineData("cafe\u0301")]
    [InlineData("\uFF21\uFF11")]
    [InlineData("A\u00A01")]
    [InlineData("A\u200B1")]
    [InlineData("A\u00011")]
    [InlineData("A\u007F1")]
    public void SourceKey_BeyondPrintableAscii_GivesAHashInHexAndTheParentRuleTheSame(string value)
    {
        Apply("source_key", value).Value.Should().BeOfType<string>().Which.Should().MatchRegex("^[0-9a-f]{64}$");
        Apply("parent_key", value).Should().Be(Apply("source_key", value));
    }

    [Fact]
    public void SourceKey_IdsThatDifferInCaseOnly_AreTwoKeysBehindAConstant()
    {
        object?[] keys = [Apply("source_key", "ids", "001a").Value, Apply("source_key", "ids", "001A").Value];

        keys.Should().OnlyHaveUniqueItems().And.AllSatisfy(key => key.Should().BeOfType<string>().Which.Should().MatchRegex("^[0-9a-f]{64}$"));
        Apply("parent_key", "ids", "001a").Value.Should().Be(keys[0]);
    }

    [Fact]
    public void SourceKey_KnownValues_GiveTheSameKeyInEveryRelease()
    {
        // The keys of loaded rows: another derivation would load every row a second time.
        Apply("source_key", "A/1").Value.Should().Be("a5b3d27a72bcfbb32966f423463d0d09925355e7e8153363c2054dadcd9db118");
        Apply("source_key", "a", "bc").Value.Should().Be("a852168f1cf659711c23533847e8b365635d5e1f22d35452eebc7c5bee300690");
        Apply("source_key", "caf\u00E9").Value.Should().Be("850f7dc43910ff890f8879c0ed26fe697c93a067ad93a7d50f466a7028a9bf4e");
        Apply("source_key", new string('x', 101)).Value.Should().BeOfType<string>().Which.Should().HaveLength(64, "a longer value does not fit the column");
    }

    [Fact]
    public void SourceKey_SeveralValues_OnlyTheSameValuesGiveTheSameKey()
    {
        object?[][] rows = [["a", "bc"], ["ab", "c"], ["abc", ""], ["a", "b", "c"], ["abc"], ["bc", "a"], ["1:a", "bc"], ["a\n2:bc"], ["\n1:a\n2:bc"]];

        var keys = rows.Select(row => Apply("source_key", row)).Where(result => result.ErrorCode is null).Select(result => result.Value).ToList();

        keys.Should().HaveCount(rows.Length - 1).And.OnlyHaveUniqueItems("one row lacks a value and gives an error");
        Apply("source_key", "a", "bc").Should().Be(Apply("source_key", " a", "bc "));
    }

    [Fact]
    public void SourceKey_MissingValue_FailsTheRow()
    {
        Apply("source_key", (object?)null).ErrorCode.Should().Be("source-key-empty");
        Apply("source_key", " ").ErrorCode.Should().Be("source-key-empty");
        Apply("source_key", "US", null).ErrorCode.Should().Be("source-key-empty");
    }

    [Fact]
    public void ParentKey_SameValuesAsTheParentsRow_GivesTheParentsKey()
    {
        Apply("parent_key", "42").Should().Be(Apply("source_key", "42"));
        Apply("parent_key", "US", "4/2").Should().Be(Apply("source_key", "US", "4/2"));
    }

    [Fact]
    public void ParentKey_NoParentNamed_IsNoErrorAndAParentNamedByHalvesIsOne()
    {
        Apply("parent_key", " ").Should().Be(TransformResult.Of(null));
        Apply("parent_key", "US", null).Should().Be(TransformResult.Of(null));
        Apply("parent_key", null, "42").ErrorCode.Should().Be("parent-key-incomplete");
    }

    [Fact]
    public void CheckArguments_ArgumentsAFunctionTakes_GiveNoReason()
    {
        Check("copy", AColumn).Should().BeEmpty();
        Check("constant", false).Should().BeEmpty();
        Check("concat", "", AColumn, "x").Should().BeEmpty();
        Check("split", AColumn, ",", 1L).Should().BeEmpty();
        Check("trim", AColumn).Should().BeEmpty();
        Check("parse_date", AColumn, "MM/dd/yyyy hh:mm tt", "UTC").Should().BeEmpty();
        Check("parse_date", AColumn, "yyyy-MM-ddTHH:mm:sszzz", "UTC").Should().BeEmpty();
        Check("parse_date", AColumn, "yyyy-MM-dd HH:mm:ss\\Z", "UTC").Should().BeEmpty();
        Check("parse_date", AColumn, "yyyyMMddHH", "UTC").Should().BeEmpty("an hour may stand without minutes");
        Check("parse_date", AColumn, "dd MMM yyyy HH", "UTC").Should().BeEmpty();
        Check("parse_number", AColumn, "sv-SE").Should().BeEmpty();
        Check("parse_bool", AColumn, List("Y", 1L), List("N")).Should().BeEmpty();
        Check("source_key", "EP", AColumn).Should().BeEmpty();
        Check("parent_key", AColumn).Should().BeEmpty();
    }

    [Theory]
    [InlineData("MM/dd/yyyy hh:mm tt", "America/Indiana/Knox")]
    [InlineData("yyyy-MM-ddTHH:mm:ssK", "Europe/Berlin")]
    [InlineData("yyyy-MM-ddTHH:mm:ssZ", "Europe/Berlin")] // a plain Z reads an offset, as K does
    [InlineData("yyyy-MM-ddTHH:mm:ss'Z'zzz", "Europe/Berlin")]
    [InlineData("'Zeit' yyyy-MM-dd HH:mm", "Europe/Berlin")]
    public void CheckArguments_DateFormatInANamedZone_GivesNoReason(string format, string zone) =>
        Check("parse_date", AColumn, format, zone).Should().BeEmpty();

    [Theory]
    [InlineData("yyyy-MM-ddTHH:mm:ss'Z'")]
    [InlineData("yyyy-MM-ddTHH:mm:ss\"Z\"")]
    [InlineData("yyyy-MM-ddTHH:mm:ss\\Z")]
    [InlineData("yyyyMMdd'T'HHmmss' Z'")]
    [InlineData("u")]
    public void CheckArguments_ZThatIsTextInANamedZone_SaysToUseK(string format) =>
        Check("parse_date", AColumn, format, "Europe/Berlin").Should().ContainSingle().Which.Should().EndWith("write K, which reads the Z");

    public static TheoryData<string, object?[]> WrongArguments => new()
    {
        { "copy", ["x"] },
        { "trim", ["x"] },
        { "constant", [AColumn] },
        { "constant", [null] },
        { "constant", [List("a")] },
        { "concat", [AColumn, AColumn, AColumn] },
        { "concat", ["-", "a", "b"] },
        { "concat", ["-", AColumn, List("a")] },
        { "split", ["x", ",", 1L] },
        { "split", [AColumn, "", 1L] },
        { "split", [AColumn, ",", 0L] },
        { "split", [AColumn, ",", "1"] },
        { "parse_date", ["x", "dd/MM/yyyy", "UTC"] },
        { "parse_date", [AColumn, AColumn, "UTC"] },
        { "parse_date", [AColumn, "MM/yyyy", "UTC"] },
        { "parse_date", [AColumn, "dd/mm/yyyy", "UTC"] },
        { "parse_date", [AColumn, "dd/MM/yyyy hh:mm", "UTC"] },
        { "parse_date", [AColumn, "dd/MM/yyyy HH:MM", "UTC"] },
        { "parse_date", [AColumn, "dd MMM yyyy HH:MM", "UTC"] },
        { "parse_date", [AColumn, "yyyy-MM-ddTHH:MM:ssK", "UTC"] },
        { "parse_date", [AColumn, "dd/MM/yyyy mm", "UTC"] },
        { "parse_date", [AColumn, "%", "UTC"] },
        { "parse_date", [AColumn, "dd/MM/yyyy", "Europe/Atlantis"] },
        { "parse_date", [AColumn, "dd/MM/yyyy", "Eastern Standard Time"] },
        { "parse_number", ["x", "en-US"] },
        { "parse_number", [AColumn, "en"] },
        { "parse_number", [AColumn, AColumn] },
        { "parse_bool", ["x", List("Y"), List("N")] },
        { "parse_bool", [AColumn, "Y", List("N")] },
        { "parse_bool", [AColumn, List("Y"), List()] },
        { "parse_bool", [AColumn, List("Y", null), List("N")] },
        { "parse_bool", [AColumn, List("Y"), List("N", "y ")] },
        { "source_key", ["x"] },
        { "source_key", [AColumn, "x"] },
        { "source_key", [" ", AColumn] },
        { "parent_key", [List("a"), AColumn] },
    };

    [Theory]
    [MemberData(nameof(WrongArguments))]
    public void CheckArguments_ArgumentAFunctionCannotTake_GivesOneReason(string function, object?[] arguments) =>
        Check(function, arguments).Should().ContainSingle();
}
