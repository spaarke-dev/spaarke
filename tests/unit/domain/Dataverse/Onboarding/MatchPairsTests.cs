using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Onboarding;

/// <summary>spaarke-data-onboarding-r1 task 034, slice 10: the pair a person confirms, its hash, and the one text form of a value.</summary>
public class MatchPairsTests
{
    private static readonly Guid Batch = Guid.Parse("00000034-0000-4000-8000-0000000000b1");
    private static readonly Guid Run = Guid.Parse("00000034-0000-4000-8000-0000000000a1");
    private static readonly Guid Record = Guid.Parse("00000034-0000-4000-8000-0000000000c1");

    private static MatchSide Side(string id, bool? secure = false, int? rank = 0) => new() { SourceId = id, IsSecure = secure, AccessRank = rank };

    private static MatchPair RecordPair(MatchSide? row = null) => new()
    {
        Kinds = [MatchPairs.KindRecord],
        Table = "contact",
        Rule = "email",
        Row = row ?? Side("A-1"),
        RecordId = Record,
        Columns =
        [
            new() { Column = "emailaddress1", Type = "String", Row = "a@example.com" },
            new() { Column = "lastname", Type = "String", Row = "Ames" },
        ],
    };

    private static MatchPair RowPair(MatchSide? row = null, MatchSide? standing = null) => new()
    {
        Kinds = [MatchPairs.KindDiffers, MatchPairs.KindMoved],
        Table = "sprk_matter",
        Rule = "number",
        Row = row ?? Side("M-2"),
        StandingRow = standing ?? Side("M-1"),
        Columns = [new() { Column = "sprk_accesspermission", Type = "Picklist", Row = null, Standing = "100000001" }],
    };

    private static MatchPairsFile File(MatchPair pair) =>
        new() { BatchId = Batch, MapRunId = Run, MappingVersion = 3, MappingHash = new string('a', 64), Pairs = [pair] };

    private static Dictionary<string, string?> Values(string? email = "a@example.com", string? name = "Ames") =>
        new() { ["emailaddress1"] = email, ["lastname"] = name };

    private static string Hash(MatchPair pair, Dictionary<string, string?>? values = null, Func<MatchPairsFile, MatchPairsFile>? change = null) =>
        MatchPairs.HashOf(change?.Invoke(File(pair)) ?? File(pair), pair, pair.RecordId is null ? null : values ?? Values());

    [Fact]
    public void AHash_IsStable_AndLowerCaseHex()
    {
        Hash(RecordPair()).Should().MatchRegex("^[0-9a-f]{64}$").And.Be(Hash(RecordPair()));
        Hash(RowPair()).Should().Be(Hash(RowPair()));
    }

    [Fact]
    public void EveryPartOfAPair_ChangesItsHash()
    {
        var pair = RecordPair();
        var rows = RowPair();
        string[] hashes =
        [
            Hash(pair),
            Hash(pair, change: file => file with { BatchId = Record }),
            Hash(pair, change: file => file with { MapRunId = Record }),
            Hash(pair, change: file => file with { MappingVersion = 4 }),
            Hash(pair, change: file => file with { MappingHash = new string('b', 64) }),
            Hash(pair with { Table = "account" }),
            Hash(pair with { Rule = "name" }),
            Hash(pair with { Row = Side("A-2") }),
            Hash(pair with { RecordId = Batch }),
            Hash(pair with { Columns = [pair.Columns[0] with { Row = "b@example.com" }, pair.Columns[1]] }),
            Hash(pair with { Columns = [pair.Columns[0]] }),
            Hash(pair, Values(email: "A@example.com")),
            Hash(pair, Values(name: "Ames ")),
            Hash(pair, Values(name: null)),
            Hash(pair, Values(email: null, name: "a@example.comAmes")),
            Hash(rows),
            Hash(rows with { Kinds = [MatchPairs.KindMoved] }),
            Hash(rows with { Kinds = [MatchPairs.KindDiffers] }),
            Hash(rows with { StandingRow = Side("M-3") }),
            Hash(rows with { Columns = [rows.Columns[0] with { Standing = null, Row = "100000001" }] }),
        ];

        hashes.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void AValueThatWasNotRead_IsNeverTakenForBlank()
    {
        var pair = RecordPair();
        var one = new Dictionary<string, string?> { ["lastname"] = "Ames" };
        FluentActions.Invoking(() => MatchPairs.HashOf(File(pair), pair, one)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => MatchPairs.HashOf(File(pair), pair, null)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => MatchPairs.HashOf(File(RowPair()), RowPair(), one)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AnId_IsThatOfTheTwoSidesInOneRun()
    {
        var pair = RowPair();
        var id = MatchPairs.IdOf(Batch, Run, pair);
        MatchPairs.IdOf(Batch, Run, pair with { Kinds = [MatchPairs.KindMoved], Rule = "other" }).Should().Be(id);
        new[]
        {
            id, MatchPairs.IdOf(Run, Batch, pair), MatchPairs.IdOf(Batch, Record, pair), MatchPairs.IdOf(Batch, Run, pair with { Table = "sprk_project" }),
            MatchPairs.IdOf(Batch, Run, pair with { Row = pair.StandingRow!, StandingRow = pair.Row }),
        }.Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(false, 0, 0, MatchPairBar.None)]
    [InlineData(false, 1, 2, MatchPairBar.None)] // what stands is the stricter one
    [InlineData(false, 1, 0, MatchPairBar.MoreRestricted)]
    [InlineData(false, 2, 1, MatchPairBar.MoreRestricted)]
    [InlineData(false, null, 2, MatchPairBar.AccessNotKnown)]
    [InlineData(false, 0, null, MatchPairBar.AccessNotKnown)]
    [InlineData(false, -1, 0, MatchPairBar.AccessNotKnown)]
    [InlineData(false, 0, -1, MatchPairBar.AccessNotKnown)]
    [InlineData(true, 0, 0, MatchPairBar.Secure)]
    [InlineData(null, 0, 0, MatchPairBar.Secure)]
    public void WhetherAPairCanBeConfirmed_IsTheSameForARowAndARecord(bool? secure, int? row, int? standing, MatchPairBar expected)
    {
        MatchPairs.BarOf(RowPair(Side("M-2", secure, row), Side("M-1", rank: standing)), null).Should().Be(expected);
        MatchPairs.BarOf(RecordPair(Side("A-1", secure, row)), new MatchRecordAccess(standing)).Should().Be(expected);
    }

    [Fact]
    public void ASecureStandingRow_OrARecordNobodyRead_BarsThePair()
    {
        MatchPairs.BarOf(RowPair(standing: Side("M-1", secure: true)), null).Should().Be(MatchPairBar.Secure);
        MatchPairs.BarOf(RowPair(standing: Side("M-1", secure: null)), null).Should().Be(MatchPairBar.Secure);
        MatchPairs.BarOf(RecordPair(), null).Should().Be(MatchPairBar.AccessNotKnown);
        default(MatchPairBar).Should().Be(MatchPairBar.NotJudged);
    }

    public static TheoryData<string, MatchPair> Invalid()
    {
        var (record, rows) = (RecordPair(), RowPair());
        return new()
        {
            { "kinds", record with { Kinds = [] } },
            { "kinds", record with { Kinds = ["other"] } },
            { "kinds", record with { Kinds = [MatchPairs.KindMoved, MatchPairs.KindRecord] } },
            { "kinds", rows with { Kinds = [MatchPairs.KindMoved, MatchPairs.KindDiffers] } },
            { "kinds", rows with { Kinds = [MatchPairs.KindMoved, MatchPairs.KindMoved] } },
            { "table", record with { Table = " " } },
            { "rule", record with { Rule = "" } },
            { "row", record with { Row = Side(" ") } },
            { "row", record with { Row = Side("A-1", rank: 3) } },
            { "standingRow", record with { StandingRow = Side("A-2") } },
            { "standingRow", rows with { StandingRow = null } },
            { "standingRow", rows with { StandingRow = Side("M-2") } },
            { "recordId", record with { RecordId = null } },
            { "recordId", record with { RecordId = Guid.Empty } },
            { "recordId", rows with { RecordId = Record } },
            { "columns", record with { Columns = [] } },
            { "columns", record with { Columns = [record.Columns[1], record.Columns[0]] } },
            { "columns", record with { Columns = [record.Columns[0], record.Columns[0]] } },
            { "columns", record with { Columns = [record.Columns[0] with { Type = "Image" }] } },
            { "values", record with { Row = Side("A-1", secure: true) } },
            { "values", record with { Row = Side("A-1", secure: null) } },
            { "values", record with { Columns = [record.Columns[0] with { Standing = "x" }] } },
            { "values", rows with { StandingRow = Side("M-1", secure: true) } },
            { "values", rows with { Row = Side("M-2", secure: true) with { Name = "x" } } },
        };
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void AnythingTheJobDoesNotWrite_IsNamed(string member, MatchPair pair) => MatchPairs.InvalidMember(pair).Should().Be(member);

    [Fact]
    public void APairAsTheJobWritesIt_IsValid_AndComesBackFromJson()
    {
        foreach (var pair in new[] { RecordPair(), RowPair(), RowPair(row: Side("M-2", secure: true)) })
        {
            MatchPairs.InvalidMember(pair).Should().BeNull();
            var back = JsonSerializer.Deserialize<MatchPairsFile>(JsonSerializer.Serialize(File(pair)))!;
            back.Should().BeEquivalentTo(File(pair));
        }

        RecordPair().ToString().Should().NotContain("A-1");
    }

    [Theory]
    [InlineData("String", null, "\"Ames \"", "Ames ")]
    [InlineData("String", null, "\"\"", null)]
    [InlineData("String", null, "null", null)]
    [InlineData("Integer", null, "12", "12")]
    [InlineData("Money", null, "12.5000", "12.5")]
    [InlineData("Decimal", null, "0.00", "0")]
    [InlineData("Double", null, "0.1", "0.1")]
    [InlineData("Picklist", null, "100000002", "100000002")]
    [InlineData("Boolean", null, "false", "false")]
    [InlineData("Lookup", null, "\"00000034-0000-4000-8000-0000000000C1\"", "00000034-0000-4000-8000-0000000000c1")]
    [InlineData("DateTime", "DateOnly", "\"2026-01-31\"", "2026-01-31")]
    [InlineData("DateTime", "UserLocal", "\"2026-01-31T23:30:00Z\"", "2026-01-31T23:30:00Z")]
    [InlineData("DateTime", "TimeZoneIndependent", "\"2026-01-31T23:30:00Z\"", "2026-01-31T23:30:00")]
    public void ThePersonsRead_AndTheApplications_GiveOneForm(string type, string? behavior, string json, string? expected)
    {
        MatchValue.Of(JsonDocument.Parse(json).RootElement, type, behavior).Should().Be(expected);
        object? stored = (type, expected) switch
        {
            (_, null) => null,
            ("String", _) => expected,
            ("Integer", _) => 12,
            ("Money", _) => new Money(12.5000m),
            ("Decimal", _) => 0.00m,
            ("Double", _) => 0.1d,
            ("Picklist", _) => new OptionSetValue(100000002),
            ("Boolean", _) => false,
            ("Lookup", _) => new EntityReference("account", Record),
            _ when behavior == "DateOnly" => new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc),
            _ => new DateTime(2026, 1, 31, 23, 30, 0, DateTimeKind.Utc),
        };
        MatchValue.Of(stored, type, behavior).Should().Be(expected);
    }

    [Theory]
    [InlineData("Integer", null, "\"12\"")]
    [InlineData("Integer", null, "1.5")]
    [InlineData("String", null, "12")]
    [InlineData("Boolean", null, "0")]
    [InlineData("Lookup", null, "\"Ames\"")]
    [InlineData("DateTime", "DateOnly", "\"2026-01-31T00:00:00Z\"")]
    [InlineData("DateTime", null, "\"2026-01-31\"")]
    [InlineData("Image", null, "\"x\"")]
    public void AValueOfAnotherType_IsNotKnown_NotBlank(string type, string? behavior, string json) =>
        FluentActions.Invoking(() => MatchValue.Of(JsonDocument.Parse(json).RootElement, type, behavior)).Should().Throw<FormatException>();
}
