using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Xunit;
using Kind = Sprk.Bff.Api.Services.Ip.IpFamilyValues.Kind;
using State = Sprk.Bff.Api.Services.Ip.IpFamilyValues.State;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// The value record of a right (DEF-31): one canonical form for a value in every shape, a fingerprint per column with the right's id in it,
/// a stored text with a format version, and the one decision a family push makes. Pure: no reader and no mock.
/// </summary>
public class IpFamilyValuesTests
{
    private static readonly Guid Right = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Other = Guid.Parse("99999999-2222-3333-4444-555555555555");
    private static readonly Guid Contact = Guid.Parse("abcdefab-0000-4000-8000-00000000000a");

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static string Print(string column, object? value) => IpFamilyValues.Fingerprint(Right, column, IpFamilyValues.Canonical(value)!);

    private static IReadOnlyDictionary<string, string> Entry(string column, string entry) => new Dictionary<string, string> { [column] = entry };

    // ───────────── the canonical form ─────────────

    /// <summary>The value the SDK returns, the JSON the Web API returns for the same stored value, and what a push or a create sends for it.</summary>
    public static TheoryData<string, object, string, object> OneValueInEveryShape() => new()
    {
        { "text", "Line one\r\nLine two  ", "\"Line one\\nLine two\"", " Line one\rLine two" },
        { "text copied from a choice label", "Utility patent", "\"Utility patent\"", "Utility patent" },
        { "whole number", 12, "12", 12L },
        { "decimal, another scale", 12.50m, "12.5", 12.5000m },
        { "decimal, no fraction", 100.00m, "100.0", 100 },
        { "money, another scale", new Money(1500.0000m), "1500.0", 1500m },
        { "floating point", 0.1d, "0.1", 0.1m },
        { "choice", new OptionSetValue(100000003), "100000003", 100000003 },
        { "yes", true, "true", true },
        { "no", false, "false", false },
        { "date alone", new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), "\"2026-03-01\"", "2026-03-01" },
        { "date alone, sent with a time", new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Unspecified), "\"2026-03-01\"", "2026-03-01T00:00:00Z" },
        { "date and time in another zone", new DateTime(2026, 3, 1, 22, 30, 0, DateTimeKind.Utc), "\"2026-03-01T22:30:00Z\"", "2026-03-02T00:30:00+02:00" },
        { "choices, another order", new OptionSetValueCollection([new OptionSetValue(3), new OptionSetValue(1)]), "\"1,3\"", "3,1" },
        { "lookup, another case", new EntityReference("contact", Contact), "\"ABCDEFAB-0000-4000-8000-00000000000A\"", $"/contacts({Contact:D})" },
    };

    [Theory]
    [MemberData(nameof(OneValueInEveryShape))]
    public void Canonical_OneStoredValue_IsTheSameInEveryShape(string what, object sdk, string json, object sent)
    {
        var kind = IpFamilyValues.KindOf(sdk)!.Value;
        var canonical = IpFamilyValues.Canonical(sdk);

        canonical.Should().NotBeNull(what).And.NotBe(IpFamilyValues.Empty);
        IpFamilyValues.Canonical(Json(json), kind).Should().Be(canonical, "the Web API returns the same value ({0})", what);
        IpFamilyValues.Canonical(sent, kind).Should().Be(canonical, "the same value is sent ({0})", what);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n ")]
    public void Canonical_NothingAndBlankText_AreEmpty(string? text) =>
        IpFamilyValues.Canonical(text, Kind.Text).Should().Be(IpFamilyValues.Empty);

    [Fact]
    public void Canonical_DifferentValues_Differ_AndAnUnreadableOneEqualsNothing()
    {
        IpFamilyValues.Canonical("a").Should().NotBe(IpFamilyValues.Canonical("A"));
        IpFamilyValues.Canonical(new DateTime(2026, 3, 1, 1, 0, 0, DateTimeKind.Utc)).Should().NotBe(IpFamilyValues.Canonical("2026-03-01", Kind.Date));
        IpFamilyValues.Canonical(0).Should().NotBe(IpFamilyValues.Empty);
        IpFamilyValues.Canonical(false).Should().NotBe(IpFamilyValues.Empty);
        IpFamilyValues.Canonical("not a date", Kind.Date).Should().BeNull();
        IpFamilyValues.Canonical(new object()).Should().BeNull();
        IpFamilyValues.Decide(Right, "sprk_a", IpFamilyValues.Parse(null), held: null, next: null).Should().Be(State.Unknown);
    }

    // ───────────── the fingerprint and the stored text ─────────────

    [Fact]
    public void Fingerprint_Holds64Bits_AndTheRightTheColumnAndTheValue()
    {
        var canonical = IpFamilyValues.Canonical("X")!;
        var print = IpFamilyValues.Fingerprint(Right, "sprk_a", canonical);

        Convert.FromHexString(print).Should().HaveCountGreaterThanOrEqualTo(8);
        IpFamilyValues.Fingerprint(Right, " SPRK_A", canonical).Should().Be(print);
        new[]
        {
            print,
            IpFamilyValues.Fingerprint(Other, "sprk_a", canonical),
            IpFamilyValues.Fingerprint(Right, "sprk_b", canonical),
            IpFamilyValues.Fingerprint(Right, "sprk_a", IpFamilyValues.Empty),
        }.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Merge_KeepsEveryOtherColumnsEntry_AndRoundTrips()
    {
        var (first, _) = IpFamilyValues.Merge(null, Entry("sprk_b", Print("sprk_b", "1")));
        var (both, leftOut) = IpFamilyValues.Merge(first, Entry("SPRK_A", Print("sprk_a", "2")));

        both.Should().StartWith("1;sprk_a:");
        leftOut.Should().BeEmpty();
        IpFamilyValues.Parse(both).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["sprk_a"] = Print("sprk_a", "2"),
            ["sprk_b"] = Print("sprk_b", "1"),
        });
        IpFamilyValues.Merge(both, Entry("sprk_a", Print("sprk_a", "3"))).Text.Should().NotBe(both);
        IpFamilyValues.Merge(null, new Dictionary<string, string>()).Text.Should().BeNull();
    }

    [Fact]
    public void Merge_AListThatWouldNotFit_IsNeverCut_TheColumnsLeftOutHaveNoEntryAndAreNamed()
    {
        var many = Enumerable.Range(0, 200).ToDictionary(i => $"sprk_a_long_enough_column_{i:D3}", i => Print("x", i));

        var (text, leftOut) = IpFamilyValues.Merge(null, many);

        text!.Length.Should().BeLessThanOrEqualTo(IpFamilyValues.MaxLength);
        leftOut.Should().NotBeEmpty();
        IpFamilyValues.Parse(text).Keys.Should().BeEquivalentTo(many.Keys.Except(leftOut), "every column that is not named has its whole entry");
        // About sixty columns fit, which is what a right has.
        IpFamilyValues.Merge(null, many.Take(60).ToDictionary()).LeftOut.Should().BeEmpty();
    }

    [Fact]
    public void Parse_AnUnknownVersionOrDamagedText_HoldsNoEntryForAnyColumn()
    {
        var a = $"sprk_a:{Print("sprk_a", "1")}";
        IpFamilyValues.Parse($"1;{a}").Should().ContainKey("sprk_a", "the control");

        foreach (var stored in new[]
                 {
                     null, "", $"2;{a}", $"{a}", $";{a}", $"1;{a};", $"1;{a};sprk_b:12", $"1;{a};{a}", $"1;{a};sprk_b", $"1;{a};:0123456789abcdef",
                     $"1;{a};sprk_b:0123456789abcdeZ", $"1;{a}"[..^1], "sprk_a,sprk_b",
                 })
        {
            IpFamilyValues.Parse(stored).Should().BeEmpty("\"{0}\" is not a record this version can read", stored);
        }
    }

    // ───────────── the decision ─────────────

    [Theory]
    [InlineData("NEW", "OLD", nameof(State.AlreadyTheSame))] // already the family's new value, whatever its fingerprint
    [InlineData("NEW", null, nameof(State.AlreadyTheSame))]
    [InlineData("OLD", "OLD", nameof(State.Inherited))]
    [InlineData("", "", nameof(State.Inherited))] // the family had nothing, and it is empty still
    [InlineData("MINE", "OLD", nameof(State.ChangedHere))]
    [InlineData("", "OLD", nameof(State.ChangedHere))] // emptied here
    [InlineData("MINE", "", nameof(State.ChangedHere))] // the family had nothing, filled in here
    [InlineData("", null, nameof(State.EmptyAndUnknown))]
    [InlineData("MINE", null, nameof(State.Unknown))]
    public void Decide_EachRowOfTheTable(string held, string? recorded, string expected)
    {
        var entries = recorded is null ? IpFamilyValues.Parse(null) : Entry("sprk_a", Print("sprk_a", recorded));

        var state = IpFamilyValues.Decide(
            Right, "SPRK_A", entries, IpFamilyValues.Canonical(held), IpFamilyValues.Canonical("NEW"));

        state.ToString().Should().Be(expected);
        IpFamilyValues.FollowsTheFamily(state).Should().Be(expected is nameof(State.Inherited) or nameof(State.EmptyAndUnknown));
    }

    [Fact]
    public void Decide_AFingerprintOfAnotherRightOrColumn_IsNotThisOnes()
    {
        var held = IpFamilyValues.Canonical("OLD")!;
        IpFamilyValues.Decide(Right, "sprk_a", Entry("sprk_a", IpFamilyValues.Fingerprint(Other, "sprk_a", held)), held, "t:NEW")
            .Should().Be(State.ChangedHere);
        IpFamilyValues.Decide(Right, "sprk_a", Entry("sprk_b", IpFamilyValues.Fingerprint(Right, "sprk_b", held)), held, "t:NEW")
            .Should().Be(State.Unknown);
    }

    [Fact]
    public void WasGivenAValue_OnlyWhenTheEntrySaysAValue()
    {
        IpFamilyValues.WasGivenAValue(Right, "SPRK_A", Entry("sprk_a", Print("sprk_a", "X"))).Should().BeTrue();
        IpFamilyValues.WasGivenAValue(Right, "sprk_a", Entry("sprk_a", IpFamilyValues.ChangedSince)).Should().BeTrue();
        IpFamilyValues.WasGivenAValue(Right, "sprk_a", Entry("sprk_a", Print("sprk_a", null))).Should().BeFalse("the family had nothing");
        IpFamilyValues.WasGivenAValue(Right, "sprk_a", Entry("sprk_b", Print("sprk_b", "X"))).Should().BeFalse();
    }

    // ───────────── what is recorded after a write ─────────────

    private static IReadOnlyDictionary<string, string> After(
        object? holds, IReadOnlyDictionary<string, string>? now, IReadOnlyDictionary<string, string>? before) =>
        IpFamilyValues.EntriesFor(
            Right, [new IpFamilyValues.Candidate("sprk_a", "NEW")], new Dictionary<string, object?> { ["sprk_a"] = holds },
            now ?? IpFamilyValues.Parse(null), before);

    [Fact]
    public void EntriesFor_OnlyAColumnThatHoldsWhatWasSent_GetsTheFingerprintOfTheFamilysValue()
    {
        var old = Entry("sprk_a", Print("sprk_a", "OLD"));

        After("NEW ", old, old).Should().Equal(Entry("sprk_a", Print("sprk_a", "NEW")));
        After("EDITED", old, old).Should().BeEmpty("an edit made since keeps the entry it is compared with");
    }

    [Theory]
    [InlineData("OLD", "OLD")] // the old value put back
    [InlineData(null, "")] // emptied, and the family had nothing before
    [InlineData(null, null)] // emptied, and nothing was recorded
    public void EntriesFor_AnEditThatTheOldEntryWouldTakeForTheFamilysValue_IsRecordedAsChanged(string? holds, string? recorded)
    {
        var before = recorded is null ? IpFamilyValues.Parse(null) : Entry("sprk_a", Print("sprk_a", recorded));

        var entries = After(holds, before, before);

        entries.Should().Equal(Entry("sprk_a", IpFamilyValues.ChangedSince));
        IpFamilyValues.Decide(Right, "sprk_a", entries, IpFamilyValues.Canonical(holds), "t:NEXT").Should().Be(State.ChangedHere);
        After(holds, before, before: null).Should().BeEmpty("a create marks nothing: what it did not fill can still be filled");
    }

    [Fact]
    public void EntriesFor_AnEntryAnotherPushWroteSince_Stays()
    {
        var others = Entry("sprk_a", Print("sprk_a", "THEIRS"));

        After("THEIRS", others, Entry("sprk_a", Print("sprk_a", "OLD"))).Should().BeEmpty();
    }

    [Fact]
    public void EntriesFor_ACreate_NeverReplacesAnEntryThatIsThereAlready()
    {
        var given = new[] { new IpFamilyValues.Candidate("sprk_a", "one"), new IpFamilyValues.Candidate("sprk_b", "two") };
        var held = new Dictionary<string, object?> { ["sprk_a"] = "one", ["sprk_b"] = "two" };

        IpFamilyValues.EntriesFor(Right, given, held, Entry("sprk_a", IpFamilyValues.ChangedSince), null)
            .Should().Equal(new Dictionary<string, string> { ["sprk_b"] = Print("sprk_b", "two") });
    }

    [Fact]
    public void EntriesFor_AValueEmptiedInTheCreate_RecordsTheFamilysValue_WhileItIsEmpty()
    {
        IpFamilyValues.Candidate[] emptied = [new("sprk_a", new OptionSetValue(7), null)];
        var none = IpFamilyValues.Parse(null);

        var entries = IpFamilyValues.EntriesFor(Right, emptied, new Dictionary<string, object?>(), none, null);

        entries.Should().Equal(Entry("sprk_a", Print("sprk_a", 7)));
        IpFamilyValues.WasGivenAValue(Right, "sprk_a", entries).Should().BeTrue();
        IpFamilyValues.EntriesFor(Right, emptied, new Dictionary<string, object?> { ["sprk_a"] = new OptionSetValue(8) }, none, null).Should().BeEmpty();
    }
}
