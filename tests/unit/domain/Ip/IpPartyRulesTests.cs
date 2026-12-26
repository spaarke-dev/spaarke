using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 026 (FR-13): the party-row rules and the effective inventors and current owners. Domain-logic tests
/// (ADR-038): the cores take no caller and no reader, so nothing is mocked and nothing does I/O. The refusal cases also run from
/// <c>tests/fixtures/ip-module/negative-cases.json</c>, so the fixture and the code cannot drift apart.
/// </summary>
public class IpPartyRulesTests
{
    private static readonly Guid Family = Guid.Parse("a0260000-0000-4000-8000-00000000000f");
    private static readonly Guid Right = Guid.Parse("a0260000-0000-4000-8000-0000000000a1");
    private static readonly Guid OtherRight = Guid.Parse("a0260000-0000-4000-8000-0000000000a2");
    private static readonly Guid Organization = Guid.Parse("a0260000-0000-4000-8000-0000000000b1");
    private static readonly Guid Contact = Guid.Parse("a0260000-0000-4000-8000-0000000000b2");
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static IpRuleRow Row(string table, params (string Column, object? Value)[] values) =>
        new(table, values.ToDictionary(v => v.Column, v => v.Value, StringComparer.OrdinalIgnoreCase));

    private static Task<Sprk.Bff.Api.Services.RecordCreation.PreWriteResult> Check(IpRuleRow row) =>
        IpPartyRules.CheckAsync(row, read: null, CancellationToken.None);

    // =====================================================================================
    // Target: exactly one of right and family (all party tables)
    // =====================================================================================

    [Theory]
    [InlineData("sprk_ipinventorlink")]
    [InlineData("sprk_ipownership")]
    public async Task Row_OnARightOrOnAFamily_IsAdmitted(string table)
    {
        var owner = table == "sprk_ipownership" ? new (string, object?)[] { ("sprk_organizationid", Organization) } : [];

        (await Check(Row(table, [("sprk_rightid", Right), .. owner]))).Refusal.Should().BeNull();
        (await Check(Row(table, [("sprk_familyid", Family), .. owner]))).Refusal.Should().BeNull();
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", true, true)]
    [InlineData("sprk_ipinventorlink", false, false)]
    [InlineData("sprk_ipownership", true, true)]
    [InlineData("sprk_ipownership", false, false)]
    public async Task Row_NamingBothARightAndAFamily_OrNeither_IsRefusedPartyRowTargetInvalid(string table, bool both, bool _)
    {
        var values = new List<(string, object?)> { ("sprk_organizationid", Organization) };
        if (both)
        {
            values.Add(("sprk_rightid", Right));
            values.Add(("sprk_familyid", Family));
        }

        var result = await Check(Row(table, values.ToArray()));

        result.Refusal.Should().NotBeNull();
        result.Refusal!.Code.Should().Be(IpErrorCodes.PartyRowTargetInvalid);
        result.Refusal.IsUndecided.Should().BeFalse("what the row names wrong is a 400, not an undecided check");
    }

    [Fact]
    public async Task Row_WithAClearedOrEmptyTarget_CountsAsNotNamed()
    {
        var result = await Check(Row("sprk_ipinventorlink",
            ("sprk_rightid", null), ("sprk_familyid", Guid.Empty)));

        result.Refusal!.Code.Should().Be(IpErrorCodes.PartyRowTargetInvalid, "a cleared or empty lookup names nothing");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task OwnershipRow_NamingBothAnOrganisationAndAContact_OrNeither_IsRefused(bool both, bool _)
    {
        var values = new List<(string, object?)> { ("sprk_familyid", Family) };
        if (both)
        {
            values.Add(("sprk_organizationid", Organization));
            values.Add(("sprk_contactid", Contact));
        }

        (await Check(Row("sprk_ipownership", values.ToArray()))).Refusal!.Code
            .Should().Be(IpErrorCodes.PartyRowTargetInvalid);
    }

    [Fact]
    public async Task OwnershipRow_NamingAContact_IsAdmitted_AndAnInventorLinkNeedsNoOwner()
    {
        (await Check(Row("sprk_ipownership", ("sprk_familyid", Family), ("sprk_contactid", Contact)))).Refusal.Should().BeNull();
        (await Check(Row("sprk_ipinventorlink", ("sprk_familyid", Family)))).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task InventorPersonRow_AndAnyOtherTable_AreAdmitted()
    {
        (await Check(Row("sprk_ipinventor", ("sprk_name", "Placeholder")))).Refusal.Should().BeNull("a person has no target");
        (await Check(Row("sprk_ipright"))).Refusal.Should().BeNull("not a party table");
    }

    // =====================================================================================
    // Share: 0 to 100
    // =====================================================================================

    [Theory]
    [InlineData(0L)]
    [InlineData(100L)]
    [InlineData(33.33)]
    [InlineData(100.0)]
    public async Task Share_WithinZeroToOneHundred_IsAdmitted(object share)
    {
        (await Check(Row("sprk_ipinventorlink", ("sprk_familyid", Family), ("sprk_sharepercent", share)))).Refusal.Should().BeNull();
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(101L)]
    [InlineData(100.01)]
    [InlineData(-0.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData("50")]
    [InlineData(true)]
    public async Task Share_OutsideZeroToOneHundred_OrNotANumber_IsRefusedOnBothTables(object share)
    {
        var link = await Check(Row("sprk_ipinventorlink", ("sprk_rightid", Right), ("sprk_sharepercent", share)));
        var own = await Check(Row("sprk_ipownership", ("sprk_rightid", Right), ("sprk_organizationid", Organization), ("sprk_sharepercent", share)));

        link.Refusal!.Code.Should().Be(IpErrorCodes.ShareOutOfRange);
        own.Refusal!.Code.Should().Be(IpErrorCodes.ShareOutOfRange);
    }

    [Fact]
    public async Task Share_Cleared_IsAdmitted()
    {
        (await Check(Row("sprk_ipownership", ("sprk_rightid", Right), ("sprk_organizationid", Organization), ("sprk_sharepercent", null))))
            .Refusal.Should().BeNull("a share is optional");
    }

    // =====================================================================================
    // Dates: to-date not before from-date
    // =====================================================================================

    [Theory]
    [InlineData("2025-01-01", "2025-01-01")]
    [InlineData("2025-01-01", "2026-06-30")]
    [InlineData("2025-01-01T00:00:00Z", "2025-01-02T00:00:00Z")]
    [InlineData("2025-01-01", null)]
    [InlineData(null, "2025-01-01")]
    public async Task OwnershipDates_InOrder_OrOpen_AreAdmitted(string? from, string? to)
    {
        (await Check(Row("sprk_ipownership", ("sprk_rightid", Right), ("sprk_organizationid", Organization),
            ("sprk_fromdate", from), ("sprk_todate", to)))).Refusal.Should().BeNull();
    }

    [Theory]
    [InlineData("2025-01-01", "2024-12-31")]
    [InlineData("2025-01-01T00:00:00Z", "2024-12-31T23:59:59Z")]
    [InlineData("2025-01-01", "not a date")]
    [InlineData("31/12/2024", "2025-01-01")]
    public async Task OwnershipDates_ToBeforeFrom_OrNotADate_IsRefusedDateRangeInvalid(string from, string to)
    {
        var result = await Check(Row("sprk_ipownership", ("sprk_rightid", Right), ("sprk_organizationid", Organization),
            ("sprk_fromdate", from), ("sprk_todate", to)));

        result.Refusal!.Code.Should().Be(IpErrorCodes.DateRangeInvalid);
    }

    [Fact]
    public async Task OwnershipDates_AsTypedDates_AreComparedByDay()
    {
        (await Check(Row("sprk_ipownership", ("sprk_rightid", Right), ("sprk_organizationid", Organization),
            ("sprk_fromdate", new DateOnly(2025, 1, 1)), ("sprk_todate", new DateOnly(2024, 12, 31)))))
            .Refusal!.Code.Should().Be(IpErrorCodes.DateRangeInvalid);
    }

    [Fact]
    public async Task InventorLinkDates_AreNotOwnershipDates_AndAreNotChecked()
    {
        (await Check(Row("sprk_ipinventorlink", ("sprk_rightid", Right), ("sprk_fromdate", "2025-01-01"), ("sprk_todate", "2024-01-01"))))
            .Refusal.Should().BeNull("only an ownership row has a period");
    }

    [Fact]
    public async Task Refusals_NeverCarryAValue_OnlyColumnNames()
    {
        var result = await Check(Row("sprk_ipinventorlink", ("sprk_rightid", Right), ("sprk_sharepercent", 250L),
            ("sprk_asfiledname", "Ada Lovelace"), ("sprk_asfilednationality", "Somewhere")));

        result.Refusal!.Detail.Should().NotContain("Ada").And.NotContain("Somewhere").And.NotContain("250");
    }

    // =====================================================================================
    // Inventor order: unique per right or family (set rule)
    // =====================================================================================

    private static IpPartyRules.InventorLink Link(int id, Guid? family, Guid? right, int? order, bool inherited = false) =>
        new(Id(id), Id(1000 + id), family, right, order, inherited);

    private static Guid Id(int n) => new($"a0260000-0000-4000-8000-{n:D12}");

    [Fact]
    public void InventorOrders_DistinctPerRight_AreAdmitted_AndTheSameOrderOnAnotherRightOrTheFamilyIsNot_ADuplicate()
    {
        IpPartyRules.CheckInventorOrders(
        [
            Link(1, null, Right, 1), Link(2, null, Right, 2),
            Link(3, null, OtherRight, 1), Link(4, Family, null, 1),
        ]).Refusal.Should().BeNull();
    }

    [Fact]
    public void InventorOrders_TheSameOrderTwiceOnOneRight_IsRefusedInventorOrderDuplicate()
    {
        var result = IpPartyRules.CheckInventorOrders([Link(1, null, Right, 1), Link(2, null, Right, 2), Link(3, null, Right, 2)]);

        result.Refusal!.Code.Should().Be(IpErrorCodes.InventorOrderDuplicate);
    }

    [Fact]
    public void InventorOrders_TheSameOrderTwiceOnOneFamily_IsRefused()
    {
        IpPartyRules.CheckInventorOrders([Link(1, Family, null, 3), Link(2, Family, null, 3)]).Refusal!.Code
            .Should().Be(IpErrorCodes.InventorOrderDuplicate);
    }

    [Fact]
    public void InventorOrders_LinksWithNoOrder_NeverCollide()
    {
        IpPartyRules.CheckInventorOrders([Link(1, null, Right, null), Link(2, null, Right, null)]).Refusal.Should().BeNull();
    }

    // =====================================================================================
    // Effective inventors: the right's own list overrides the family's
    // =====================================================================================

    [Fact]
    public void EffectiveInventors_ARightWithNoOwnLinks_GetsTheFamilysInOrder()
    {
        var family = new[] { Link(3, Family, null, 3), Link(1, Family, null, 1), Link(2, Family, null, 2) };

        var result = IpPartyRules.EffectiveInventors(family, []);

        result.Select(e => e.Row.Order).Should().Equal(1, 2, 3);
        result.Should().OnlyContain(e => e.Inherited);
    }

    [Fact]
    public void EffectiveInventors_ADivisionalWithTwoOwnLinks_KeepsOnlyThose_AlsoAfterAThirdInventorJoinsTheFamily()
    {
        var own = new[] { Link(11, null, Right, 1), Link(12, null, Right, 2) };
        var familyBefore = new[] { Link(1, Family, null, 1), Link(2, Family, null, 2) };
        var familyAfter = familyBefore.Append(Link(3, Family, null, 3)).ToArray();

        var before = IpPartyRules.EffectiveInventors(familyBefore, own);
        var after = IpPartyRules.EffectiveInventors(familyAfter, own);

        after.Select(e => e.Row.Id).Should().Equal(Id(11), Id(12)).And.Equal(before.Select(e => e.Row.Id));
        after.Should().OnlyContain(e => !e.Inherited, "the right's own rows are local");
    }

    [Fact]
    public void EffectiveInventors_ACopyFlaggedInherited_IsTheRightsOwn_AndStaysMarkedInherited()
    {
        var own = new[] { Link(11, null, Right, 1, inherited: true) };
        var family = new[] { Link(1, Family, null, 1), Link(2, Family, null, 2) };

        var result = IpPartyRules.EffectiveInventors(family, own);

        result.Should().ContainSingle().Which.Should().Match<IpPartyRules.Effective<IpPartyRules.InventorLink>>(e => e.Row.Id == Id(11) && e.Inherited);
    }

    [Fact]
    public void EffectiveInventors_WithNoRowsAnywhere_IsEmpty_AndLinksWithoutAnOrderFollowByIdStably()
    {
        IpPartyRules.EffectiveInventors([], []).Should().BeEmpty();

        var result = IpPartyRules.EffectiveInventors([Link(2, Family, null, null), Link(1, Family, null, null), Link(3, Family, null, 1)], []);
        result.Select(e => e.Row.Id).Should().Equal(Id(3), Id(1), Id(2));
    }

    // =====================================================================================
    // Current owners: the to-date, and the right's rows override per role
    // =====================================================================================

    private static IpPartyRules.OwnershipRow Own(int id, long? role, DateOnly? from, DateOnly? to, Guid? family, Guid? right, bool inherited = false) =>
        new(Id(id), Organization, null, role, 100m, from, to, null, family, right, inherited);

    [Fact]
    public void CurrentOwners_ExcludeRowsWhoseToDateHasPassed_AndKeepOpenAndFutureOnes()
    {
        var rows = new[]
        {
            Own(1, 1, new(2020, 1, 1), new(2024, 12, 31), null, Right),     // ended
            Own(2, 1, new(2025, 1, 1), null, null, Right),                   // open
            Own(3, 1, new(2025, 1, 1), new(2027, 1, 1), null, Right),       // ends in the future
            Own(4, 1, new(2025, 1, 1), Today, null, Right),                 // ends today: still current on as-of
        };

        var result = IpPartyRules.CurrentOwners([], rows, Today);

        result.Select(e => e.Row.Id).Should().BeEquivalentTo([Id(2), Id(3), Id(4)]);
    }

    [Fact]
    public void CurrentOwners_ARightWithNoOwnRows_GetsTheFamilysCurrentOnes_MarkedInherited()
    {
        var family = new[] { Own(1, 1, new(2020, 1, 1), new(2021, 1, 1), Family, null), Own(2, 1, new(2022, 1, 1), null, Family, null) };

        var result = IpPartyRules.CurrentOwners(family, [], Today);

        result.Should().ContainSingle().Which.Row.Id.Should().Be(Id(2));
        result.Single().Inherited.Should().BeTrue();
    }

    [Fact]
    public void CurrentOwners_ARightsOwnRowsOfARole_ReplaceTheFamilysOfThatRoleOnly()
    {
        var family = new[]
        {
            Own(1, 1, new(2020, 1, 1), null, Family, null),   // applicant, family
            Own(2, 2, new(2020, 1, 1), null, Family, null),   // owner, family
        };
        var own = new[] { Own(11, 1, new(2025, 1, 1), null, null, Right) };   // applicant, local

        var result = IpPartyRules.CurrentOwners(family, own, Today);

        result.Select(e => (e.Row.Id, e.Inherited)).Should().Equal((Id(11), false), (Id(2), true));
    }

    [Fact]
    public void CurrentOwners_ARightsEndedOwnChainOfARole_StillReplacesTheFamilysOfThatRole()
    {
        var family = new[] { Own(1, 1, new(2020, 1, 1), null, Family, null) };
        var own = new[] { Own(11, 1, new(2020, 1, 1), new(2022, 1, 1), null, Right) };

        IpPartyRules.CurrentOwners(family, own, Today).Should().BeEmpty("the right records its own chain for that role, and it has ended");
    }

    // =====================================================================================
    // The negative-cases fixture runs through the same cores
    // =====================================================================================

    public static IEnumerable<object[]> PartyFixtureCases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindFixtureDirectory(), "negative-cases.json")));
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            if (c.GetProperty("input").TryGetProperty("via", out var via) && via.GetString()!.StartsWith("party-", StringComparison.Ordinal))
                yield return [c.GetProperty("key").GetString()!];
        }
    }

    [Theory]
    [MemberData(nameof(PartyFixtureCases))]
    public async Task FixtureCase_GivesItsExpectedOutcome(string key)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindFixtureDirectory(), "negative-cases.json")));
        var c = doc.RootElement.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("key").GetString() == key);
        var input = c.GetProperty("input");

        var refusal = input.GetProperty("via").GetString() switch
        {
            "party-core-check" => (await Check(FixtureRow(input.GetProperty("row")))).Refusal,
            "party-set-check" => IpPartyRules.CheckInventorOrders(input.GetProperty("links").EnumerateArray().Select(l =>
                new IpPartyRules.InventorLink(
                    Stable(l.GetProperty("key").GetString()!), Guid.NewGuid(),
                    l.TryGetProperty("family", out var f) ? Stable(f.GetString()!) : null,
                    l.TryGetProperty("right", out var r) ? Stable(r.GetString()!) : null,
                    l.GetProperty("order").GetInt32()))).Refusal,
            var other => throw new InvalidOperationException($"unknown party check '{other}'"),
        };

        if (c.GetProperty("expect").GetString() == "accepted")
        {
            refusal.Should().BeNull(key);
        }
        else
        {
            refusal.Should().NotBeNull(key);
            refusal!.Code.Should().Be(c.GetProperty("expectedErrorCode").GetString(), key);
        }
    }

    private static IpRuleRow FixtureRow(JsonElement row)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var lookup in row.GetProperty("lookups").EnumerateObject())
            values[lookup.Name] = Stable(lookup.Value.GetString()!);
        foreach (var value in row.GetProperty("values").EnumerateObject())
        {
            values[value.Name] = value.Value.ValueKind switch
            {
                JsonValueKind.String => value.Value.GetString(),
                JsonValueKind.Number when value.Value.TryGetInt64(out var whole) => whole,
                JsonValueKind.Number => value.Value.GetDouble(),
                _ => null,
            };
        }

        return new IpRuleRow(row.GetProperty("table").GetString()!, values);
    }

    private static Guid Stable(string key) => new(MD5.HashData(Encoding.UTF8.GetBytes(key)));

    private static string FindFixtureDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", "ip-module");
            if (Directory.Exists(candidate))
                return candidate;
        }

        throw new DirectoryNotFoundException("tests/fixtures/ip-module not found above " + AppContext.BaseDirectory);
    }
}
