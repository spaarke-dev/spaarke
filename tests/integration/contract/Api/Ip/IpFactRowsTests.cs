using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Data;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// The columns a fact is read with and the function that makes it (<see cref="IpFactRows"/>) name the same columns. Dataverse reports no error for a column that was
/// not asked for, so a column missing from a list would become an empty fact without a sound.
/// </summary>
/// <remarks>Scope (one justification line): the contract between a stored row's columns and the facts, for every reader that uses the pair.</remarks>
public class IpFactRowsTests
{
    private static readonly IReadOnlyDictionary<string, (IReadOnlyList<string> Columns, Func<Entity, object> Map)> Pairs =
        new Dictionary<string, (IReadOnlyList<string>, Func<Entity, object>)>
        {
            [nameof(IpFactRows.RightColumns)] = (IpFactRows.RightColumns, IpFactRows.RightOf),
            [nameof(IpFactRows.LinkColumns)] = (IpFactRows.LinkColumns, IpFactRows.LinkOf),
            [nameof(IpFactRows.OfficeColumns)] = (IpFactRows.OfficeColumns, IpFactRows.OfficeOf),
            [nameof(IpFactRows.StageColumns)] = (IpFactRows.StageColumns, IpFactRows.StageOf),
            [nameof(IpFactRows.ClosedReasonColumns)] = (IpFactRows.ClosedReasonColumns, IpFactRows.ClosedReasonOf),
            [nameof(IpFactRows.LinkTypeColumns)] = (IpFactRows.LinkTypeColumns, IpFactRows.LinkTypeOf),
            [nameof(IpFactRows.FilingTypeColumns)] = (IpFactRows.FilingTypeColumns, IpFactRows.FilingTypeOf),
            [nameof(IpFactRows.FamilyColumns)] = (IpFactRows.FamilyColumns, IpFactRows.FamilyOf),
            [nameof(IpFactRows.ClassColumns)] = (IpFactRows.ClassColumns, IpFactRows.ClassOf),
            [nameof(IpFactRows.DesignItemColumns)] = (IpFactRows.DesignItemColumns, IpFactRows.DesignItemOf),
            [nameof(IpFactRows.RenewalColumns)] = (IpFactRows.RenewalColumns, IpFactRows.RenewalOf),
            [nameof(IpFactRows.OwnershipColumns)] = (IpFactRows.OwnershipColumns, IpFactRows.OwnershipOf),
        };

    /// <summary>A list that is no pair of its own, and why.</summary>
    private static readonly IReadOnlyDictionary<string, string> NoPair = new Dictionary<string, string>
    {
        [nameof(IpFactRows.FilingDateParentColumns)] = "two of the right's columns, for a row that is only the origin of another right's filing date",
    };

    public static TheoryData<string> Names => new(Pairs.Keys);

    [Theory]
    [MemberData(nameof(Names))]
    public void ARowWithTheListedColumns_GivesEveryFact(string pair)
    {
        var (columns, map) = Pairs[pair];

        EmptyFacts(map(FullRow(columns, map))).Should().BeEmpty("a fact that stays empty is made from a column that is not in the list");
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void EveryListedColumn_IsUsed(string pair)
    {
        var (columns, map) = Pairs[pair];

        UnusedColumns(columns, map).Should().BeEmpty("a column that changes no fact is not read for one");
    }

    /// <summary>Seven columns make one fact, so <see cref="ARowWithTheListedColumns_GivesEveryFact"/> does not see one of them missing from the list.</summary>
    [Fact]
    public void ARowWithTheListedColumns_GivesEveryTreatyOfAnOffice() =>
        IpFactRows.OfficeOf(FullRow(IpFactRows.OfficeColumns, IpFactRows.OfficeOf)).Treaties
            .Should().Equal("PCT", "EPC", "UP", "MADRID", "HAGUE", "PARIS", "EU");

    [Fact]
    public void EveryListIsCompared()
    {
        var lists = typeof(IpFactRows).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(f => !f.IsLiteral && f.FieldType == typeof(IReadOnlyList<string>)).Select(f => f.Name);

        lists.Should().BeEquivalentTo(Pairs.Keys.Concat(NoPair.Keys));
        IpFactRows.FilingDateParentColumns.Should().BeSubsetOf(IpFactRows.RightColumns);
    }

    /// <summary>The two checks fire: on a column that is missing from a list, and on one that no fact is made from.</summary>
    [Fact]
    public void AMissingAndAnUnusedColumn_AreFound()
    {
        var missing = IpFactRows.StageColumns.Where(c => c != "sprk_st27state").ToList();
        EmptyFacts(IpFactRows.StageOf(FullRow(missing, IpFactRows.StageOf))).Should().Equal(nameof(IpFactStage.St27State));

        UnusedColumns([.. IpFactRows.StageColumns, "sprk_other"], IpFactRows.StageOf).Should().Equal("sprk_other");
    }

    /// <summary>One value of each kind a stored column can have; the first that the function can read is the column's.</summary>
    private static readonly IReadOnlyList<object> Kinds =
    [
        new EntityReference("sprk_other", Guid.Parse("a4140000-0000-4000-8000-000000000001")), new OptionSetValue(7), new DateTime(2026, 5, 4), "text", 3, true, 2.5m,
    ];

    private static Entity FullRow(IReadOnlyList<string> columns, Func<Entity, object> map)
    {
        var row = new Entity("sprk_any", Guid.Parse("a4140000-0000-4000-8000-000000000002"));
        foreach (var column in columns)
        {
            row[column] = Kinds.First(kind =>
            {
                try
                {
                    map(new Entity("sprk_any") { [column] = kind });
                    return true;
                }
                catch (InvalidCastException)
                {
                    return false;
                }
            });
        }

        return row;
    }

    private static List<string> UnusedColumns(IReadOnlyList<string> columns, Func<Entity, object> map)
    {
        var full = FullRow(columns, map);
        var all = Json(map(full));
        return columns.Where(column =>
        {
            var without = new Entity("sprk_any", full.Id);
            foreach (var other in columns.Where(c => c != column))
                without[other] = full[other];
            return Json(map(without)) == all;
        }).ToList();
    }

    /// <summary>The properties that hold nothing: null, No, or an empty list.</summary>
    private static List<string> EmptyFacts(object fact) =>
        fact.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.GetValue(fact) is null or false or System.Collections.ICollection { Count: 0 })
            .Select(p => p.Name).ToList();

    private static string Json(object fact) => JsonSerializer.Serialize(fact, fact.GetType());
}
