using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// spaarke-ip-module-r1 task 030, uac-r2 conditions C1 and C2 (2026-12-09): a DOCUMENT's container derivation
/// (<see cref="RecordContainerResolver.DeriveDocumentContainersAsync"/>) over its IP links, <c>sprk_relatedipfamily</c> and
/// <c>sprk_relatedipright</c> (the document link vocabulary, <c>DocumentLinkFields</c>). Where IP content is stored is task 032's
/// decision, so a document that reaches a family, directly or through a right, is <c>Undecided</c> with the IP storage refusal
/// named (<see cref="RecordContainerResolver.IpStorageNotDecidedCode"/>), whatever else it is filed under. Before C1 the
/// derivation did not read the IP links at all: such a document got its matter's container, or, filed under the family alone,
/// its owning business unit's.
/// </summary>
public partial class ChildRecordContainerResolutionTests
{
    private static readonly Guid IpDocumentId = Guid.Parse("03000000-0000-0000-0000-0000000000d1");
    private static readonly Guid IpDocumentFamilyId = Guid.Parse("03000000-0000-0000-0000-0000000000f2");
    private static readonly Guid IpDocumentRightId = Guid.Parse("03000000-0000-0000-0000-0000000000f3");

    /// <summary>The family (not secure) and a right of it, as live: neither carries <c>sprk_containerid</c>.</summary>
    private World IpWorld(bool secureMatter) => new World()
        .WithRow("sprk_matter", MatterId, [], isSecure: secureMatter, container: secureMatter ? RootContainer : null)
        .WithRow("sprk_ipfamily", IpDocumentFamilyId, [], isSecure: false)
        .WithRow("sprk_ipright", IpDocumentRightId,
            [("sprk_familyid", "sprk_ipfamily", IpDocumentFamilyId), ("sprk_regardingipfamily", "sprk_ipfamily", IpDocumentFamilyId)],
            isSecure: false)
        .WithBusinessUnit(BusinessUnitContainer);

    public static TheoryData<string, bool, bool> IpLinkedDocuments()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var column in new[] { "sprk_relatedipfamily", "sprk_relatedipright" })
        {
            data.Add(column, true, true); // beside a secure matter
            data.Add(column, false, true); // beside an ordinary matter
            data.Add(column, false, false); // the IP link alone
        }

        return data;
    }

    [Theory(DisplayName = "Task 030 (uac-r2 C1/C2): a document linked to an IP family or right is Undecided with container_ip_storage_not_decided, whatever matter it is also filed under")]
    [MemberData(nameof(IpLinkedDocuments))]
    public async Task ADocumentLinkedToAnIpFamilyOrRight_IsUndecided_IpStorageNotDecided(
        string ipColumn, bool secureMatter, bool alsoUnderMatter)
    {
        var links = new List<(string Column, string Target, Guid Id)>
        {
            ipColumn == "sprk_relatedipfamily"
                ? (ipColumn, "sprk_ipfamily", IpDocumentFamilyId)
                : (ipColumn, "sprk_ipright", IpDocumentRightId),
        };
        if (alsoUnderMatter)
        {
            links.Insert(0, ("sprk_relatedmatter", "sprk_matter", MatterId));
        }

        var world = IpWorld(secureMatter).WithRow("sprk_document", IpDocumentId, [.. links]);

        var derived = await world.Resolver().DeriveDocumentContainersAsync(IpDocumentId);

        derived.Decided.Should().BeFalse("no container may be derived while the IP storage is undecided");
        derived.RefusalCode.Should().Be(RecordContainerResolver.IpStorageNotDecidedCode, derived.Reason);
        derived.AllowedContainers.Should().BeEmpty();
        derived.Allows(RootContainer).Should().BeFalse();
        derived.Allows(BusinessUnitContainer).Should().BeFalse();
        world.Reads("sprk_ipfamily").Should().Be(0, "the family refuses before it is read");
    }

    [Theory(DisplayName = "Task 030 (uac-r2 C1, must-not-fire): a document under a matter only still gets the matter's container")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADocumentUnderAMatterOnly_StillGetsTheMattersContainer(bool secureMatter)
    {
        var world = IpWorld(secureMatter)
            .WithRow("sprk_document", IpDocumentId, [("sprk_relatedmatter", "sprk_matter", MatterId)]);

        var derived = await world.Resolver().DeriveDocumentContainersAsync(IpDocumentId);

        derived.Decided.Should().BeTrue(derived.Reason);
        derived.RefusalCode.Should().BeNull();
        derived.PrimaryContainer.Should().Be(secureMatter ? RootContainer : BusinessUnitContainer);
        derived.IsSecure.Should().Be(secureMatter);
    }

    /// <summary>
    /// A to-do filed under a document that is filed under a family. The resolver follows the document's family link, so the
    /// to-do's family copy (its <c>sprk_regardingipfamily</c>, a stamp) is compared with it: missing, the to-do is stale and
    /// ENQUEUED (the restamper derives the family from the document since C1, so the re-stamp can land); stamped, the
    /// family refuses with the IP code. Never a container. Before C1 the walk did not see the family at all, and the to-do
    /// resolved its business unit's container.
    /// </summary>
    [Theory(DisplayName = "Task 030 (uac-r2 C1): a to-do under a document filed under an IP family resolves no container — stale and re-stamped without the family copy, the IP refusal with it")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATodoUnderADocumentFiledUnderAnIpFamily_ResolvesNoContainer(bool stampedWithTheFamily)
    {
        (string, string, Guid)[] todo = stampedWithTheFamily
            ? [("sprk_regardingdocument", "sprk_document", IpDocumentId), ("sprk_regardingipfamily", "sprk_ipfamily", IpDocumentFamilyId)]
            : [("sprk_regardingdocument", "sprk_document", IpDocumentId)];
        var world = IpWorld(secureMatter: false)
            .WithRow("sprk_document", IpDocumentId, [("sprk_relatedipfamily", "sprk_ipfamily", IpDocumentFamilyId)])
            .WithRow("sprk_todo", ChildId, todo);

        var act = () => world.Resolver().ResolveForRecordAsync("sprk_todo", ChildId);

        var ex = (await act.Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>()).Which;
        ex.StatusCode.Should().Be(409);
        if (stampedWithTheFamily)
        {
            ex.Code.Should().Be(RecordContainerResolver.IpStorageNotDecidedCode);
            world.Queue.Children.Should().BeEmpty("the copy is current");
        }
        else
        {
            ex.Code.Should().Be(RecordContainerResolver.AncestorStaleCode);
            world.Queue.Children.Should().AllBeEquivalentTo(("sprk_todo", ChildId), "the stale to-do is the one re-stamped");
            world.Queue.Children.Should().NotBeEmpty();
        }

        world.Reads("businessunit").Should().Be(0);
        world.Reads("sprk_ipfamily").Should().Be(0, "the family refuses before it is read");
    }

    /// <summary>A to-do under a document filed under an IP RIGHT: a right is an intermediate, so the document's link to it
    /// is HELD (an intermediate under an intermediate is never compared) — refused, never placed.</summary>
    [Fact(DisplayName = "Task 030 (uac-r2 C1): a to-do under a document filed under an IP right is refused, never placed")]
    public async Task ATodoUnderADocumentFiledUnderAnIpRight_IsRefused()
    {
        var world = IpWorld(secureMatter: false)
            .WithRow("sprk_document", IpDocumentId, [("sprk_relatedipright", "sprk_ipright", IpDocumentRightId)])
            .WithRow("sprk_todo", ChildId, [("sprk_regardingdocument", "sprk_document", IpDocumentId)]);

        var act = () => world.Resolver().ResolveForRecordAsync("sprk_todo", ChildId);

        var ex = (await act.Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>()).Which;
        ex.StatusCode.Should().Be(409);
        world.Reads("businessunit").Should().Be(0);
    }

    [Fact(DisplayName = "Task 030 (uac-r2 C1, pin): the IP links are document links, the resolver follows the family and holds the right, a document's child is stamped with its family, and search authorizes no IP parent (the IP links are read only to hold the document back)")]
    public void TheIpLinks_JoinTheResolversDocumentEntry_AndTheFamilyStamp_ButNotTheSearchParentProjection()
    {
        string[] ip = ["sprk_relatedipfamily", "sprk_relatedipright"];

        Spaarke.Dataverse.DocumentLinkFields.LogicalNames.Should().Contain(ip);
        RecordContainerResolver.ChildAncestorLinks.For("sprk_document")!.AllColumns.Should().Contain(ip,
            "the storage walk of a row under a document must see the document's IP links");
        RecordContainerResolver.ChildAncestorLinks.KindOf("sprk_ipfamily").Should().Be(RecordContainerResolver.ChildAncestorLinks.RecordKind.Root);
        RecordContainerResolver.ChildAncestorLinks.KindOf("sprk_ipright").Should().Be(RecordContainerResolver.ChildAncestorLinks.RecordKind.Intermediate);

        // The resolver FOLLOWS the family link, so a child's family copy is derived from it (lockstep, task 156); the right is an
        // intermediate, never a stamp source. Search authorizes no parent by an IP record (task 031/032): the index-parent derivation
        // READS the IP links only to hold such a document back from every parent (uac-r2 search question; the behaviour is
        // IpFiledDocumentSearchAuthorizationTests).
        var stamped = Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.IntermediateRootColumns["sprk_document"];
        stamped.Should().Contain(("sprk_relatedipfamily", "sprk_ipfamily"));
        stamped.Select(c => c.Column).Should().NotContain("sprk_relatedipright");
        Sprk.Bff.Api.Services.Dataverse.DocumentIndexParentResolver.RowColumns.Should().Contain(ip);
    }
}
