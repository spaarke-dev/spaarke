using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029c (DEF-24, #4043): the link and party cores in <c>Spaarke.Dataverse</c> as onboarding's registry runs
/// them: pure over a fixed snapshot, staged rows supplied as facts, never accepting an undecidable row. The BFF's use of the same
/// cores is covered by the unchanged <see cref="IpLinkRulesTests"/>, <see cref="IpPartyRulesTests"/> and the seam tests.
/// </summary>
public class IpLinkPartyCoreTests
{
    private const long Patent = 659490000;
    private const long Trademark = 659490001;

    private static readonly Guid FromRight = Guid.Parse("a0290000-0000-4000-8000-0000000000d1");
    private static readonly Guid ToRight = Guid.Parse("a0290000-0000-4000-8000-0000000000d2");
    private static readonly Guid LinkTypeId = Guid.Parse("a0290000-0000-4000-8000-0000000000d3");
    private static readonly Guid Family = Guid.Parse("a0290000-0000-4000-8000-0000000000d4");
    private static readonly Guid Organization = Guid.Parse("a0290000-0000-4000-8000-0000000000d5");
    private static readonly Guid ThisLink = Guid.Parse("a0290000-0000-4000-8000-0000000000d6");
    private static readonly Guid OtherLink = Guid.Parse("a0290000-0000-4000-8000-0000000000d7");

    private static readonly InvariantWriteContext Migration = new(
        new InvariantPrincipal.Migration("ip-import", Guid.Parse("a0290000-0000-4000-8000-0000000000b1"),
            Guid.Parse("a0290000-0000-4000-8000-0000000000a1"), "v1"), "corr-029c");

    private static InvariantRow Row(string table, Guid id, params (string Column, object? Value)[] values)
    {
        var entity = new Entity(table, id);
        foreach (var (column, value) in values)
            entity[column] = value;
        return new InvariantRow(entity, InvariantOperation.Create);
    }

    private static InvariantRow LinkRow(params (string Column, object? Value)[] extra) =>
        Row(IpLinks.LinkTable, ThisLink,
        [
            (IpLinks.FromRightColumn, new EntityReference(IpNumbering.RightTable, FromRight)),
            (IpLinks.LinkTypeColumn, new EntityReference(IpLinks.LinkTypeTable, LinkTypeId)),
            (IpLinks.ToRightColumn, new EntityReference(IpNumbering.RightTable, ToRight)),
            .. extra,
        ]);

    private static ReferenceSnapshot LinkFacts(IpCallerRead<IpRightIpType>? right, IpCallerRead<IpLinkTypeFacts>? type)
    {
        var builder = new ReferenceSnapshot.Builder();
        builder.AddLoaded(IpRuleFacts.RightIpType, [FromRight], right is null
            ? new Dictionary<Guid, IpCallerRead<IpRightIpType>>()
            : new Dictionary<Guid, IpCallerRead<IpRightIpType>> { [FromRight] = right });
        builder.AddLoaded(IpRuleFacts.LinkType, [LinkTypeId], type is null
            ? new Dictionary<Guid, IpCallerRead<IpLinkTypeFacts>>()
            : new Dictionary<Guid, IpCallerRead<IpLinkTypeFacts>> { [LinkTypeId] = type });
        return builder.Build();
    }

    private static IpCallerRead<IpRightIpType> PatentRight => IpCallerRead<IpRightIpType>.Of(new IpRightIpType(Patent));

    private static IpCallerRead<IpLinkTypeFacts> PriorityType(params long[] applicable) =>
        IpCallerRead<IpLinkTypeFacts>.Of(new IpLinkTypeFacts("PRIORITY", applicable));

    // ── Links ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void LinkCheck_AdmitsAnApplicableType_RefusesAnother_AndKeepsTodaysCodesForUnreadableRecords()
    {
        IpLinkCheck.Instance.FactsNeeded(LinkRow(), Migration).Should()
            .Equal(IpRuleFacts.RightIpType.For(FromRight), IpRuleFacts.LinkType.For(LinkTypeId));

        IpLinkCheck.Instance.Check(LinkRow(), Migration, LinkFacts(PatentRight, PriorityType(Patent))).IsAccepted.Should().BeTrue();
        IpLinkCheck.Instance.Check(LinkRow(), Migration, LinkFacts(PatentRight, PriorityType(Trademark)))
            .Code.Should().Be(IpRefusalCodes.LinkTypeNotApplicable);

        var unreadable = IpLinkCheck.Instance.Check(LinkRow(), Migration, LinkFacts(IpCallerRead<IpRightIpType>.Unreadable, PriorityType(Patent)));
        unreadable.Code.Should().Be(IpRefusalCodes.CheckFailed);
        unreadable.Reason.Should().Be("the link's from-right could not be read, so the link could not be decided");

        IpLinkCheck.Instance.Check(LinkRow(), Migration, LinkFacts(PatentRight, IpCallerRead<IpLinkTypeFacts>.Of(new IpLinkTypeFacts("X", null))))
            .Reason.Should().Be("the link's type has no readable applicable right types, so the link could not be decided");
        IpLinkCheck.Instance.Check(LinkRow(), Migration, LinkFacts(null, PriorityType(Patent)))
            .Code.Should().Be(IpRefusalCodes.RecordNotFound, "a from-right that does not exist is the uniform not-found");
        IpLinkCheck.Instance.Check(LinkRow(), Migration, ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.LinkUndecided, "a fact that was not loaded never admits a link");
    }

    [Fact]
    public void LinkCheck_RefusesASelfLinkOrAnIncompleteOutsideFiling_WithoutReading()
    {
        IpLinkCheck.Instance.Check(LinkRow((IpLinks.ToRightColumn, new EntityReference(IpNumbering.RightTable, FromRight))),
                Migration, ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.SelfLink);

        var outside = Row(IpLinks.LinkTable, ThisLink,
            (IpLinks.FromRightColumn, new EntityReference(IpNumbering.RightTable, FromRight)),
            (IpLinks.LinkTypeColumn, new EntityReference(IpLinks.LinkTypeTable, LinkTypeId)),
            (IpLinks.OutsideOfficeColumn, new EntityReference(IpNumbering.OfficeTable, Organization)),
            (IpLinks.OutsideNumberColumn, "EP 1 234 567"));
        IpLinkCheck.Instance.Check(outside, Migration, ReferenceSnapshot.Empty).Code.Should().Be(IpRefusalCodes.LinkTargetIncomplete);
    }

    [Fact]
    public void LinkDerivation_FillsTheOutsideNumberKeyCopy_AndRefusesADifferentSuppliedOne()
    {
        var number = (IpLinks.OutsideNumberColumn, (object?)"EP 1 234 567");
        IpLinkDerivation.Instance.Derive(LinkRow(number), Migration, ReferenceSnapshot.Empty)
            .Proposed.Should().Contain(IpLinks.OutsideNumberNormColumn, IpNumberNormalizer.Normalise("EP 1 234 567"));
        IpLinkDerivation.Instance.Derive(LinkRow(number, (IpLinks.OutsideNumberNormColumn, "OTHER")), Migration, ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.OutsideNumberInvalid);
    }

    // ── Parties ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void PartyRowCheck_RefusesABadTargetOwnerShareOrDateRange()
    {
        var family = (IpParties.FamilyColumn, (object?)new EntityReference(IpNumbering.FamilyTable, Family));
        var right = (IpParties.RightColumn, (object?)new EntityReference(IpNumbering.RightTable, FromRight));
        var org = (IpParties.OrganizationColumn, (object?)new EntityReference("sprk_organization", Organization));

        IpPartyRowCheck.Instance.Check(Row(IpParties.InventorLinkTable, ThisLink, family, right), Migration, ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.PartyRowTargetInvalid);
        IpPartyRowCheck.Instance.Check(Row(IpParties.OwnershipTable, ThisLink, family), Migration, ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.PartyRowTargetInvalid, "an ownership row names exactly one owner");
        IpPartyRowCheck.Instance.Check(Row(IpParties.OwnershipTable, ThisLink, family, org, (IpParties.ShareColumn, 120m)), Migration,
                ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.ShareOutOfRange);
        IpPartyRowCheck.Instance.Check(Row(IpParties.OwnershipTable, ThisLink, family, org,
                    (IpParties.FromDateColumn, "2026-05-01"), (IpParties.ToDateColumn, "2026-04-01")), Migration, ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.DateRangeInvalid);
        IpPartyRowCheck.Instance.Check(Row(IpParties.OwnershipTable, ThisLink, family, org, (IpParties.ShareColumn, 50m)), Migration,
                ReferenceSnapshot.Empty)
            .IsAccepted.Should().BeTrue();
    }

    [Fact]
    public void InventorOrderCheck_ComparesStoredPlusStagedLinks_WithoutTheLinkItself_AndNeverAcceptsUndecided()
    {
        var target = new IpPartyTarget(Family, null);
        var row = Row(IpParties.InventorLinkTable, ThisLink,
            (IpParties.FamilyColumn, new EntityReference(IpNumbering.FamilyTable, Family)), (IpParties.OrderColumn, 2));

        ReferenceSnapshot Orders(IpCallerRead<IpInventorOrders>? stored, params IpInventorOrder[] staged) =>
            new ReferenceSnapshot.Builder()
                .AddLoaded(IpRuleFacts.InventorOrders, [target], stored is null
                    ? new Dictionary<IpPartyTarget, IpCallerRead<IpInventorOrders>>()
                    : new Dictionary<IpPartyTarget, IpCallerRead<IpInventorOrders>> { [target] = stored })
                .AddLoaded(IpRuleFacts.StagedInventorOrders, [target],
                    new Dictionary<IpPartyTarget, IpInventorOrders> { [target] = new IpInventorOrders(staged) })
                .Build();

        IpInventorOrderCheck.Instance.FactsNeeded(row, Migration).Should().Equal(IpParties.OrderFactsFor(target));

        var none = IpCallerRead<IpInventorOrders>.Of(new IpInventorOrders([]));
        IpInventorOrderCheck.Instance.Check(row, Migration, Orders(none, new IpInventorOrder(OtherLink, Family, null, 2)))
            .Code.Should().Be(IpRefusalCodes.InventorOrderDuplicate, "a link staged in the same batch holds the order");
        IpInventorOrderCheck.Instance.Check(row, Migration,
                Orders(IpCallerRead<IpInventorOrders>.Of(new IpInventorOrders([new IpInventorOrder(OtherLink, Family, null, 2)]))))
            .Code.Should().Be(IpRefusalCodes.InventorOrderDuplicate, "a stored link holds the order");
        IpInventorOrderCheck.Instance.Check(row, Migration, Orders(none, new IpInventorOrder(ThisLink, Family, null, 2)))
            .IsAccepted.Should().BeTrue("the link is not compared with itself");
        IpInventorOrderCheck.Instance.Check(row, Migration, Orders(IpCallerRead<IpInventorOrders>.Unreadable))
            .Code.Should().Be(IpRefusalCodes.CheckFailed, "stored links that cannot be read are never read as none");
        IpInventorOrderCheck.Instance.Check(row, Migration, ReferenceSnapshot.Empty).Code.Should().Be(IpRefusalCodes.PartyUndecided);
    }
}
