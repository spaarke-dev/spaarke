using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// spaarke-ip-module-r1 task 030, uac-r2 conditions C1 and C2 (2026-12-09); task 032c (owner decision 2026-12-09, option 1a): a
/// DOCUMENT's container derivation (<see cref="RecordContainerResolver.DeriveDocumentContainersAsync"/>) over its IP links,
/// <c>sprk_relatedipfamily</c> and <c>sprk_relatedipright</c> (the document link vocabulary, <c>DocumentLinkFields</c>). Each IP
/// link resolves like any other link: an ordinary family to its own business unit's container; a right, after its family is
/// read, to its OWN business unit's container (normally the family's, by the ownership rule; its own wins when they differ).
/// Beside a matter the derivation's existing multi-link rule decides, unchanged:
/// a secure matter's own container dominates; two ordinary links allow either business-unit container, the matter's first. A
/// secure family (option 2b, not built), a family with no readable business unit, or a right naming no single family is
/// <c>Undecided</c> with the refusal named (<c>RefusalCode</c>, C2), whatever else the document is filed under.
/// </summary>
public partial class ChildRecordContainerResolutionTests
{
    private static readonly Guid IpDocumentId = Guid.Parse("03000000-0000-0000-0000-0000000000d1");
    private static readonly Guid IpDocumentFamilyId = Guid.Parse("03000000-0000-0000-0000-0000000000f2");
    private static readonly Guid IpDocumentRightId = Guid.Parse("03000000-0000-0000-0000-0000000000f3");
    private static readonly Guid IpDocumentFamilyUnitId = Guid.Parse("03000000-0000-0000-0000-0000000000b2");
    private const string IpDocumentFamilyUnitContainer = "b!ip-document-family-bu-container-00";

    /// <summary>The matter (in the world's business unit) and the family and its right, owned in the family's own business unit
    /// (as the ownership rule makes them), as live: neither IP table carries <c>sprk_containerid</c>.</summary>
    private World IpWorld(bool secureMatter, bool secureFamily = false, bool familyBusinessUnit = true) => new World()
        .WithRow("sprk_matter", MatterId, [], isSecure: secureMatter, container: secureMatter ? RootContainer : null)
        .WithRow("sprk_ipfamily", IpDocumentFamilyId, [], isSecure: secureFamily,
            businessUnit: familyBusinessUnit ? IpDocumentFamilyUnitId : Guid.Empty)
        .WithRow("sprk_ipright", IpDocumentRightId,
            [("sprk_familyid", "sprk_ipfamily", IpDocumentFamilyId), ("sprk_regardingipfamily", "sprk_ipfamily", IpDocumentFamilyId)],
            isSecure: false, businessUnit: IpDocumentFamilyUnitId)
        .WithBusinessUnit(BusinessUnitContainer)
        .WithBusinessUnit(IpDocumentFamilyUnitId, IpDocumentFamilyUnitContainer);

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

    private static List<(string Column, string Target, Guid Id)> IpDocumentLinks(string ipColumn, bool alsoUnderMatter)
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

        return links;
    }

    [Theory(DisplayName = "Task 032c (option 1a, multi-link rule): a document linked to an ordinary IP family or right gets the family's business-unit container — beside an ordinary matter either container (the matter's first), beside a secure matter only the matter's own")]
    [MemberData(nameof(IpLinkedDocuments))]
    public async Task ADocumentLinkedToAnIpFamilyOrRight_FollowsTheMultiLinkRule(
        string ipColumn, bool secureMatter, bool alsoUnderMatter)
    {
        var world = IpWorld(secureMatter).WithRow("sprk_document", IpDocumentId, [.. IpDocumentLinks(ipColumn, alsoUnderMatter)]);

        var derived = await world.Resolver().DeriveDocumentContainersAsync(IpDocumentId);

        derived.Decided.Should().BeTrue(derived.Reason);
        derived.RefusalCode.Should().BeNull();
        if (secureMatter)
        {
            derived.IsSecure.Should().BeTrue("a secure link dominates (secure-if-any)");
            derived.AllowedContainers.Should().Equal(RootContainer);
            derived.Allows(IpDocumentFamilyUnitContainer).Should().BeFalse("never a container less restrictive than the secure matter's");
        }
        else if (alsoUnderMatter)
        {
            derived.IsSecure.Should().BeFalse();
            derived.AllowedContainers.Should().BeEquivalentTo([BusinessUnitContainer, IpDocumentFamilyUnitContainer]);
            derived.PrimaryContainer.Should().Be(BusinessUnitContainer, "the IP links are last in DocumentLinkFields order");
        }
        else
        {
            derived.IsSecure.Should().BeFalse();
            derived.AllowedContainers.Should().Equal(IpDocumentFamilyUnitContainer);
            derived.PrimaryContainer.Should().Be(IpDocumentFamilyUnitContainer, "the family's own business unit, like a matter's");
        }

        world.Reads("sprk_ipfamily").Should().Be(1, "the family is read once: asked directly, or through the right");
    }

    [Theory(DisplayName = "Task 032c (C2): a document linked to a SECURE IP family, or to a right of one, is Undecided with container_ip_secure_family_not_supported, whatever matter it is also filed under")]
    [MemberData(nameof(IpLinkedDocuments))]
    public async Task ADocumentLinkedToASecureIpFamilyOrItsRight_IsUndecided_IpSecureFamilyNotSupported(
        string ipColumn, bool secureMatter, bool alsoUnderMatter)
    {
        var world = IpWorld(secureMatter, secureFamily: true)
            .WithRow("sprk_document", IpDocumentId, [.. IpDocumentLinks(ipColumn, alsoUnderMatter)]);

        var derived = await world.Resolver().DeriveDocumentContainersAsync(IpDocumentId);

        derived.Decided.Should().BeFalse("a secure family has no container until option 2b");
        derived.RefusalCode.Should().Be(RecordContainerResolver.IpSecureFamilyNotSupportedCode, derived.Reason);
        derived.AllowedContainers.Should().BeEmpty();
        derived.Allows(RootContainer).Should().BeFalse();
        derived.Allows(IpDocumentFamilyUnitContainer).Should().BeFalse();
    }

    [Theory(DisplayName = "Task 032c (uac-r2 condition (a)): a document linked to an IP family with no readable business unit, or to its right, is Undecided with container_ancestor_unresolved")]
    [InlineData("sprk_relatedipfamily")]
    [InlineData("sprk_relatedipright")]
    public async Task ADocumentLinkedToAnIpFamilyWithNoBusinessUnit_IsUndecided(string ipColumn)
    {
        var world = IpWorld(secureMatter: false, familyBusinessUnit: false)
            .WithRow("sprk_document", IpDocumentId, [.. IpDocumentLinks(ipColumn, alsoUnderMatter: true)]);

        var derived = await world.Resolver().DeriveDocumentContainersAsync(IpDocumentId);

        derived.Decided.Should().BeFalse();
        derived.RefusalCode.Should().Be(RecordContainerResolver.AncestorUnresolvedCode, derived.Reason);
        derived.Allows(BusinessUnitContainer).Should().BeFalse("the matter beside it does not decide an undecidable family");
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
    /// ENQUEUED (the restamper derives the family from the document since C1, so the re-stamp can land); stamped, it resolves
    /// like a to-do under a matter's document (task 032c, option 1a): its own business unit's container, after the family is
    /// read.
    /// </summary>
    [Theory(DisplayName = "Task 032c (option 1a): a to-do under a document filed under an IP family — stale and re-stamped without the family copy; with it, its business unit's container")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATodoUnderADocumentFiledUnderAnIpFamily_ResolvesLikeUnderAMattersDocument(bool stampedWithTheFamily)
    {
        (string, string, Guid)[] todo = stampedWithTheFamily
            ? [("sprk_regardingdocument", "sprk_document", IpDocumentId), ("sprk_regardingipfamily", "sprk_ipfamily", IpDocumentFamilyId)]
            : [("sprk_regardingdocument", "sprk_document", IpDocumentId)];
        var world = IpWorld(secureMatter: false)
            .WithRow("sprk_document", IpDocumentId, [("sprk_relatedipfamily", "sprk_ipfamily", IpDocumentFamilyId)])
            .WithRow("sprk_todo", ChildId, todo);

        var act = () => world.Resolver().ResolveForRecordAsync("sprk_todo", ChildId);

        if (stampedWithTheFamily)
        {
            var decision = await act();
            decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
            decision.ContainerId.Should().Be(BusinessUnitContainer, "the to-do's own business unit, as under a matter's document");
            world.Queue.Children.Should().BeEmpty("the copy is current");
            world.Reads("sprk_ipfamily").Should().Be(1);
            return;
        }

        var ex = (await act.Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>()).Which;
        ex.StatusCode.Should().Be(409);
        ex.Code.Should().Be(RecordContainerResolver.AncestorStaleCode);
        world.Queue.Children.Should().AllBeEquivalentTo(("sprk_todo", ChildId), "the stale to-do is the one re-stamped");
        world.Queue.Children.Should().NotBeEmpty();
        world.Reads("businessunit").Should().Be(0);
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
