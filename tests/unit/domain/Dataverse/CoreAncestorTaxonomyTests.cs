using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// The pure half of the core-ancestor derivation, as it moved to <c>Spaarke.Dataverse</c> (data-onboarding task 015 slice
/// 4d-2): each outcome of <c>DeriveStampsFromRow</c> and the order it decides in. <c>CoreAncestorResolverTests</c> covers the
/// lists, <c>ClassifyStampSource</c> (every <c>StampSourceKind</c>) and the BFF's mapping of these outcomes.
/// </summary>
/// <remarks>Pure, no I/O: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class CoreAncestorTaxonomyTests
{
    private static readonly Guid Matter = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Project = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Other = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static Entity Row(string table, params (string Column, string Target, Guid Id)[] lookups)
    {
        var row = new Entity(table);
        foreach (var (column, target, id) in lookups)
        {
            row[column] = new EntityReference(target, id);
        }

        return row;
    }

    private static CoreAncestorRowDerivation Derive(Entity row) =>
        CoreAncestorTaxonomy.DeriveStampsFromRow(
            row.LogicalName, CoreAncestorTaxonomy.IntermediateRootColumns[row.LogicalName], row);

    [Fact(DisplayName = "Task 015 4d-2: a row naming its roots derives one stamp per root type, in root-column order")]
    public void DeriveStampsFromRow_Derived()
    {
        // A document's typed column and its related twin naming the SAME record are one stamp, not a conflict.
        var derivation = Derive(Row("sprk_document",
            ("sprk_matter", "sprk_matter", Matter), ("sprk_relatedmatter", "sprk_matter", Matter),
            ("sprk_project", "sprk_project", Project)));

        derivation.Kind.Should().Be(CoreAncestorRowKind.Derived);
        derivation.Stamps.Should().BeEquivalentTo(new[]
        {
            new CoreAncestorStamp("sprk_matter", "sprk_regardingmatter", Matter),
            new CoreAncestorStamp("sprk_project", "sprk_regardingproject", Project),
        });
        derivation.Stamps.Select(s => s.EntityType).Should().Equal(
            CoreAncestorTaxonomy.IntermediateRootColumns["sprk_document"]
                .Select(c => c.RootEntity)
                .Where(t => t is "sprk_matter" or "sprk_project")
                .Distinct());
        derivation.Conflict.Should().BeNull();
    }

    [Fact(DisplayName = "Task 015 4d-2: empty and Guid.Empty root columns give no stamp")]
    public void DeriveStampsFromRow_NoStamp()
    {
        var derivation = Derive(Row("sprk_event", ("sprk_regardingmatter", "sprk_matter", Guid.Empty)));

        derivation.Kind.Should().Be(CoreAncestorRowKind.NoStamp);
        derivation.Stamps.Should().BeEmpty();
    }

    [Fact(DisplayName = "Task 015 4d-2: a private message has no ancestor, whatever its root columns hold")]
    public void DeriveStampsFromRow_PrivateMessage_IsDecidedFirst()
    {
        var row = Row("sprk_communication",
            ("sprk_regardingmatter", "sprk_matter", Matter),
            (PrivateContextReference.Matter, "sprk_matter", Other));

        var derivation = Derive(row);

        derivation.Kind.Should().Be(CoreAncestorRowKind.PrivateMessage);
        derivation.Stamps.Should().BeEmpty();
    }

    [Fact(DisplayName = "Task 015 4d-2: two different records of one root type name the root and both ids, and no stamp")]
    public void DeriveStampsFromRow_ConflictingRoot()
    {
        var derivation = Derive(Row("sprk_document",
            ("sprk_matter", "sprk_matter", Matter), ("sprk_relatedmatter", "sprk_matter", Other)));

        derivation.Kind.Should().Be(CoreAncestorRowKind.ConflictingRoot);
        derivation.Conflict.Should().Be(new CoreAncestorRootConflict("sprk_matter", Matter, Other));
        derivation.Stamps.Should().BeEmpty();
    }

    [Fact(DisplayName = "Task 015 4d-2: an invoice line naming two roots is refused with both; the same pair on another table derives")]
    public void DeriveStampsFromRow_MoreThanOneRoot_OnlyOnASingleRootTable()
    {
        (string, string, Guid)[] matterAndProject =
            [("sprk_matter", "sprk_matter", Matter), ("sprk_project", "sprk_project", Project)];

        var line = Derive(Row("sprk_billingevent", matterAndProject));
        var invoice = Derive(Row("sprk_invoice", matterAndProject));

        line.Kind.Should().Be(CoreAncestorRowKind.MoreThanOneRoot);
        line.Stamps.Select(s => s.EntityType).Should().BeEquivalentTo(["sprk_matter", "sprk_project"]);
        invoice.Kind.Should().Be(CoreAncestorRowKind.Derived);
    }

    [Fact(DisplayName = "Task 015 4d-2: the BFF's members are the shared instances, not copies")]
    public void ResolverMembers_AreTheSharedInstances()
    {
        CoreAncestorResolver.CoreRecordEntities.Should().BeSameAs(CoreAncestorTaxonomy.CoreRecordEntities);
        CoreAncestorResolver.ChildRecordEntities.Should().BeSameAs(CoreAncestorTaxonomy.ChildRecordEntities);
        CoreAncestorResolver.CoreAncestorLookups.Should().BeSameAs(CoreAncestorTaxonomy.CoreAncestorLookups);
        CoreAncestorResolver.IntermediateRootColumns.Should().BeSameAs(CoreAncestorTaxonomy.IntermediateRootColumns);
        CoreAncestorResolver.StampSourceColumns.Should().BeSameAs(CoreAncestorTaxonomy.StampSourceColumns);
        CoreAncestorResolver.SingleRootIntermediates.Should().BeSameAs(CoreAncestorTaxonomy.SingleRootIntermediates);
        CoreAncestorResolver.PartyRegardingColumns.Should().BeSameAs(CoreAncestorTaxonomy.PartyRegardingColumns);
        CoreAncestorResolver.StampedOutsideAccessTaxonomy.Should().BeSameAs(CoreAncestorTaxonomy.StampedOutsideAccessTaxonomy);
    }
}
