using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 414c: <see cref="OrdinaryIpRightChain"/>, the shared rule for the chain above a right, asked directly as the rules job asks it, and
/// that it says the same as the BFF's own definitions.
/// </summary>
public sealed class OrdinaryIpRightChainTests
{
    private const string RightTable = "sprk_ipright";
    private const string FamilyTable = "sprk_ipfamily";

    private static readonly Guid SecureTeam = Id(901);
    private static readonly Guid OtherTeam = Id(902);
    private static readonly Guid Person = Id(903);

    private readonly List<Entity> _above = [];
    private readonly List<QueryExpression> _asked = [];

    // ── The rule, for every record of the chain ────────────────────────────────────────────

    public static TheoryData<string, string> EachRecordOfTheChain_NotOrdinary()
    {
        var data = new TheoryData<string, string>();
        foreach (var record in new[] { "right", "its family", "its family stamp", "parent right", "family of the parent right", "topmost family", "topmost family stamp" })
        {
            foreach (var what in new[] { "flag yes", "flag empty", "Restricted", "unknown level", "no owner", "owner without an id", "secure team" })
                data.Add(record, what);
            if (record != "right")
                data.Add(record, "does not come back");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EachRecordOfTheChain_NotOrdinary))]
    public async Task One_record_of_the_chain_that_is_not_ordinary_makes_the_right_not_ordinary(string record, string what)
    {
        var rows = Chain();
        (await IsOrdinaryAsync(rows["right"])).Should().BeTrue("the chain is ordinary before the change");

        var row = rows[record];
        switch (what)
        {
            case "flag yes": row["sprk_issecure"] = true; break;
            case "flag empty": row.Attributes.Remove("sprk_issecure"); break;
            case "Restricted": row["sprk_accesspermission"] = new OptionSetValue(AccessPermissionLevels.Restricted); break;
            case "unknown level": row["sprk_accesspermission"] = new OptionSetValue(999); break;
            case "no owner": row.Attributes.Remove("owningteam"); break;
            case "owner without an id": row["owningteam"] = new EntityReference("team", Guid.Empty); break;
            case "secure team": row["owningteam"] = new EntityReference("team", SecureTeam); break;
            case "does not come back": _above.Remove(row); break;
            default: throw new ArgumentOutOfRangeException(nameof(what), what, null);
        }

        (await IsOrdinaryAsync(rows["right"])).Should().BeFalse();
    }

    [Theory]
    [InlineData("right")]
    [InlineData("parent right")]
    [InlineData("topmost right")]
    public async Task A_right_of_the_chain_without_a_family_cannot_be_told(string record)
    {
        var rows = Chain();
        (await IsOrdinaryAsync(rows["right"])).Should().BeTrue("each right names its family before the change");

        rows[record].Attributes.Remove("sprk_familyid");

        (await IsOrdinaryAsync(rows["right"])).Should().BeFalse();
    }

    [Fact]
    public async Task An_empty_family_stamp_alone_changes_nothing()
    {
        var rows = Chain();
        foreach (var record in new[] { "right", "parent right", "topmost right" })
            rows[record].Attributes.Remove("sprk_regardingipfamily");

        (await IsOrdinaryAsync(rows["right"])).Should().BeTrue();
    }

    [Theory]
    [InlineData(AccessPermissionLevels.Standard)]
    [InlineData(AccessPermissionLevels.Limited)]
    public async Task Standard_and_Limited_and_an_owner_that_is_a_user_are_ordinary(int level)
    {
        var rows = Chain();
        foreach (var row in rows.Values)
        {
            row["sprk_accesspermission"] = new OptionSetValue(level);
            row.Attributes.Remove("owningteam");
            row["owninguser"] = new EntityReference("systemuser", Person);
        }

        (await IsOrdinaryAsync(rows["right"])).Should().BeTrue();
    }

    [Fact]
    public async Task In_an_environment_without_a_secure_team_the_owner_decides_nothing_and_the_flag_still_does()
    {
        var rows = Chain();
        rows["topmost family"]["owningteam"] = new EntityReference("team", SecureTeam);
        (await IsOrdinaryAsync(rows["right"], secureTeam: null)).Should().BeTrue();

        rows["topmost family"]["sprk_issecure"] = true;
        (await IsOrdinaryAsync(rows["right"], secureTeam: null)).Should().BeFalse();
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public async Task Twenty_parent_rights_are_followed_and_one_more_cannot_be_told(int parents, bool isOrdinary)
    {
        var right = Filed(Row(RightTable, 0));
        for (var (i, below) = (1, right); i <= parents; i++)
        {
            var parent = Filed(Above(RightTable, i));
            below["sprk_parentrightid"] = parent.ToEntityReference();
            below = parent;
        }

        (await IsOrdinaryAsync(right)).Should().Be(isOrdinary);
    }

    [Theory]
    [InlineData(0)] // the right itself
    [InlineData(1)] // its parent
    public async Task A_loop_cannot_be_told(int backTo)
    {
        var right = Filed(Row(RightTable, 0));
        _above.Add(right);
        var (first, second) = (Filed(Above(RightTable, 1)), Filed(Above(RightTable, 2)));
        right["sprk_parentrightid"] = first.ToEntityReference();
        first["sprk_parentrightid"] = second.ToEntityReference();
        second["sprk_parentrightid"] = new EntityReference(RightTable, Id(backTo));

        (await IsOrdinaryAsync(right)).Should().BeFalse();
    }

    // ── One definition each ────────────────────────────────────────────────────────────────

    [Fact]
    public void The_lineage_entry_of_the_right_is_the_shared_definition_and_no_outside_reader_sees_a_right()
    {
        var entry = SecureChildLineage.Children[RightTable];

        IpRightParents.FilingLookups.Should().Equal(
            ("sprk_familyid", FamilyTable), ("sprk_regardingipfamily", FamilyTable), ("sprk_parentrightid", RightTable));
        entry.LookupOrder.Should().Equal(IpRightParents.FilingLookups.Select(l => l.Column));
        entry.Lookups.Should().Equal(IpRightParents.FilingLookups.ToDictionary(l => l.Column, l => l.Target));
        entry.LineageColumns.Should().BeEquivalentTo(entry.LookupOrder, "a right names no core record in a pair; if it ever does, the chain has to follow it");
        entry.External.Should().Be(ExternalMarker.Never);
        RecordFilingLookups.ByTable.Should().NotContainKey(RightTable);
        IpRightParents.FilingLookups.Should().OnlyContain(l => InheritedAccessPermission.SourceCarriesColumn(l.Target));
    }

    [Fact]
    public void The_reader_is_the_only_class_beside_the_guarded_rules() =>
        typeof(IpRightParents).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(IpRightParents).Namespace && !t.IsNested)
            .Should().Equal([typeof(IpRightParents)], "a rule belongs in Spaarke.Dataverse.Ip, which may not read; unified-access-control-r2 reviews a second reader first");

    [Theory]
    [InlineData(null, false)]
    [InlineData(AccessPermissionLevels.Standard, false)]
    [InlineData(AccessPermissionLevels.Limited, false)]
    [InlineData(AccessPermissionLevels.Restricted, true)]
    [InlineData(999, true)]
    public void What_ranks_as_Restricted_is_one_rule(int? level, bool restricted)
    {
        AccessPermissionLevels.RanksAsRestricted(level).Should().Be(restricted);
        InheritedAccessPermission.RanksAsRestricted(level).Should().Be(restricted);
    }

    public static TheoryData<int?, string?, int?> RowsAndParents()
    {
        var data = new TheoryData<int?, string?, int?>();
        int?[] levels = [null, AccessPermissionLevels.Standard, AccessPermissionLevels.Limited, AccessPermissionLevels.Restricted, 999];
        foreach (var own in levels)
        {
            data.Add(own, null, null);
            foreach (var column in new[] { "sprk_familyid", "sprk_regardingipfamily", "sprk_parentrightid" })
            {
                data.Add(own, column, -1); // a parent that does not come back
                foreach (var parent in levels)
                    data.Add(own, column, parent);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RowsAndParents))]
    public async Task For_the_same_rows_it_says_what_the_write_check_of_a_restricted_record_says(int? own, string? column, int? parentLevel)
    {
        var right = Filed(Row(RightTable, 0)); // the write check does not ask whether a right names a family, so each right here does
        SetLevel(right, own);
        if (column is not null)
        {
            var table = column == "sprk_parentrightid" ? RightTable : FamilyTable;
            var parent = Row(table, 1);
            SetLevel(parent, parentLevel);
            if (table == RightTable)
                Filed(parent);
            right[column] = parent.ToEntityReference();
            if (parentLevel != -1)
                _above.Add(parent);
        }

        var reason = await UpdateFieldHandler.RestrictedReasonAsync(Dataverse(), SecureChildLineage.Children[RightTable], right, CancellationToken.None);

        (await IsOrdinaryAsync(right)).Should().Be(reason is null, "the write check says {0}", reason ?? "nothing");
    }

    [Fact]
    public async Task A_right_and_what_is_above_it_are_read_with_every_column_that_is_judged()
    {
        await IsOrdinaryAsync(Chain()["right"]);

        string[] ofTheRecord = ["sprk_issecure", "owningteam", "owninguser", "sprk_accesspermission"];
        var restricted = UpdateFieldHandler.RestrictedColumns(SecureChildLineage.Children[RightTable]);
        OrdinaryIpRightChain.Columns.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(ofTheRecord.Union(restricted));
        _asked.Should().Contain(q => q.EntityName == RightTable).And.Contain(q => q.EntityName == FamilyTable);
        _asked.Should().OnlyContain(q => !q.ColumnSet.AllColumns);
        foreach (var query in _asked)
            query.ColumnSet.Columns.Should().BeEquivalentTo(query.EntityName == RightTable ? OrdinaryIpRightChain.Columns : ofTheRecord);
    }

    // ── The world ──────────────────────────────────────────────────────────────────────────

    /// <summary>A right with a family and another family stamp, below a parent right with a family, below a right with the topmost family and another stamp. All ordinary.</summary>
    private Dictionary<string, Entity> Chain()
    {
        var rows = new Dictionary<string, Entity>
        {
            ["right"] = Row(RightTable, 0),
            ["its family"] = Above(FamilyTable, 11),
            ["its family stamp"] = Above(FamilyTable, 12),
            ["parent right"] = Above(RightTable, 1),
            ["family of the parent right"] = Above(FamilyTable, 13),
            ["topmost right"] = Above(RightTable, 2),
            ["topmost family"] = Above(FamilyTable, 14),
            ["topmost family stamp"] = Above(FamilyTable, 15),
        };
        rows["right"]["sprk_familyid"] = rows["its family"].ToEntityReference();
        rows["right"]["sprk_regardingipfamily"] = rows["its family stamp"].ToEntityReference();
        rows["right"]["sprk_parentrightid"] = rows["parent right"].ToEntityReference();
        rows["parent right"]["sprk_familyid"] = rows["family of the parent right"].ToEntityReference();
        rows["parent right"]["sprk_parentrightid"] = rows["topmost right"].ToEntityReference();
        rows["topmost right"]["sprk_familyid"] = rows["topmost family"].ToEntityReference();
        rows["topmost right"]["sprk_regardingipfamily"] = rows["topmost family stamp"].ToEntityReference();
        return rows;
    }

    private Task<bool> IsOrdinaryAsync(Entity right) => IsOrdinaryAsync(right, SecureTeam);

    private async Task<bool> IsOrdinaryAsync(Entity right, Guid? secureTeam) =>
        OrdinaryIpRightChain.Of(right, await IpRightParents.ReadAsync(Dataverse(), [right], CancellationToken.None))?.IsOrdinary(secureTeam) == true;

    private IGenericEntityService Dataverse()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                _asked.Add(query);
                var ids = query.Criteria.Conditions.Single().Values.Cast<Guid>().ToHashSet();
                return new EntityCollection(_above.Where(r => r.LogicalName == query.EntityName && ids.Contains(r.Id)).Select(r => Only(r, query.ColumnSet)).ToList());
            });
        return entities.Object;
    }

    /// <summary>The row as Dataverse gives it: with the columns that were asked for and nothing about the others.</summary>
    private static Entity Only(Entity row, ColumnSet columns)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns.Columns.Where(row.Contains))
            copy[column] = row[column];
        return copy;
    }

    private Entity Above(string table, int number)
    {
        var row = Row(table, number);
        _above.Add(row);
        return row;
    }

    private static Entity Row(string table, int number) => new(table, Id(number))
    {
        ["sprk_issecure"] = false,
        ["owningteam"] = new EntityReference("team", OtherTeam),
    };

    /// <summary>Files the right under an ordinary family of its own.</summary>
    private Entity Filed(Entity right)
    {
        right["sprk_familyid"] = Above(FamilyTable, 500 + _above.Count).ToEntityReference();
        return right;
    }

    private static void SetLevel(Entity row, int? level)
    {
        if (level is { } value && value != -1)
            row["sprk_accesspermission"] = new OptionSetValue(value);
    }

    private static Guid Id(int number) => Guid.Parse($"41400000-0000-4000-8000-{number:D12}");
}
