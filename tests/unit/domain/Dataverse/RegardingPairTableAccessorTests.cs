using System.Collections.Immutable;
using System.Reflection;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// #3396 (task 069; UAC-r2 conditions 1-3): <see cref="RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables"/> is the
/// read-only view the report job scans with. It must name exactly the tables the walk reads with the pair, carry exactly the typed
/// columns <c>ResolvePolymorphicRegardingAsync</c> compares the pair with, and expose data only.
/// </summary>
public sealed class RegardingPairTableAccessorTests
{
    private static readonly ImmutableArray<RecordContainerResolver.RegardingPairTable> Accessor =
        RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables;

    [Fact]
    public void ItsTables_AreExactlyTheResolverEntriesThatCarryThePair()
    {
        var walked = RecordContainerResolver.ChildAncestorLinks.KnownChildEntities
            .Where(e => RecordContainerResolver.ChildAncestorLinks.For(e)!.HasPolymorphicRegarding);

        Accessor.Select(t => t.Table).Should().BeEquivalentTo(walked).And.OnlyHaveUniqueItems();

        // Pinned today. sprk_billingevent joined with ebilling-r1 task 026; a change to this list is a change to what the walk
        // reads, and reaches the report job with no edit to it.
        Accessor.Select(t => t.Table).Should().Equal(
            "sprk_analysis", "sprk_billingevent", "sprk_communication", "sprk_document", "sprk_event", "sprk_invoice", "sprk_memo",
            "sprk_project", "sprk_reportcard", "sprk_servicerequest", "sprk_todo", "sprk_workassignment");
    }

    [Fact]
    public void PerTable_ItsColumnsAreThoseTheWalkComparesThePairWith()
    {
        foreach (var table in Accessor)
        {
            var links = RecordContainerResolver.ChildAncestorLinks.For(table.Table)!;

            // NextHopsAsync hands ResolvePolymorphicRegardingAsync the set followed links ("own"), every set intermediate and every
            // set carrier: exactly LinkColumns, in its order. The party columns are its rule-3 identity witnesses.
            table.ComparedLinks.Select(l => l.Column).Should().Equal(links.LinkColumns, table.Table);
            table.ComparedLinks.Select(l => l.Target).Should().Equal(
                links.FollowedLinks.Select(l => l.Target)
                    .Concat(links.IntermediateColumns.Select(i => i.Target))
                    .Concat(links.CarrierColumns.Select(c => c.Target)),
                table.Table);
            table.PartyColumns.Should().Equal(links.PartyRegardingColumns, table.Table);
            table.HasPairTypeColumn.Should().Be(links.HasPairTypeColumn, table.Table);
        }

        Accessor.Where(t => !t.HasPairTypeColumn).Select(t => t.Table).Should().Equal("sprk_document");
        Accessor.Single(t => t.Table == "sprk_communication").ComparedLinks.Should().Contain(("sprk_regardingproject", "sprk_project"));
        Accessor.Single(t => t.Table == "sprk_project").ComparedLinks.Should().BeEmpty();
    }

    [Fact]
    public void ItsClassifiedTypes_AreTheResolversOwnKindTable_TheSameOnEveryTable()
    {
        var first = Accessor[0].ClassifiedTypes;

        // Each entry is what KindOf answers for it (one map, projected), in ordinal order, with no duplicate.
        first.Should().OnlyContain(t => RecordContainerResolver.ChildAncestorLinks.KindOf(t.Type) == t.Kind);
        first.Select(t => t.Type).Should().BeInAscendingOrder(StringComparer.Ordinal).And.OnlyHaveUniqueItems();
        Accessor.Should().OnlyContain(t => t.ClassifiedTypes.SequenceEqual(first));

        // Every type a walked link names is in it (the constructor refuses an unclassified link target).
        Accessor.SelectMany(t => t.ComparedLinks.Select(l => l.Target)).Distinct()
            .Should().BeSubsetOf(first.Select(t => t.Type));
        first.Should().Contain(("sprk_matter", RecordContainerResolver.ChildAncestorLinks.RecordKind.Root))
            .And.Contain(("email", RecordContainerResolver.ChildAncestorLinks.RecordKind.Intermediate))
            .And.Contain(("contact", RecordContainerResolver.ChildAncestorLinks.RecordKind.Party));
    }

    [Fact]
    public void TheAccessor_ExposesDataReadsOnly()
    {
        var type = typeof(RecordContainerResolver.RegardingPairTable);
        type.IsSealed.Should().BeTrue();
        type.IsNestedAssembly.Should().BeTrue("internal");

        const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;

        // Every method is a property getter: nothing resolves, decides or bypasses.
        type.GetMethods(Declared).Should().OnlyContain(m => m.IsSpecialName && m.Name.StartsWith("get_", StringComparison.Ordinal));
        type.GetProperties(Declared).Should().OnlyContain(p => p.CanRead && !p.CanWrite);
        type.GetProperties(Declared).Select(p => p.PropertyType).Should().OnlyContain(t =>
            t == typeof(string) || t == typeof(bool)
            || (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(ImmutableArray<>)));

        var accessor = typeof(RecordContainerResolver.ChildAncestorLinks)
            .GetProperty("WalkedRegardingPairTables", BindingFlags.Static | BindingFlags.NonPublic)!;
        accessor.CanWrite.Should().BeFalse();
        accessor.GetMethod!.IsAssembly.Should().BeTrue("internal");
        accessor.PropertyType.Should().Be(typeof(ImmutableArray<RecordContainerResolver.RegardingPairTable>));
    }
}
