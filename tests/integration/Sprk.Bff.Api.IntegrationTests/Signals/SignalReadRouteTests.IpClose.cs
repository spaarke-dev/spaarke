// spaarke-ip-module-r1 task 023 criterion 4, slice C (uac-r2's readers audit): a Decision Record of a non-routine IP close is filed under
// the right, stamped with its family (sprk_regardingipfamily) and owned like the family (DecisionRecordWriter.BuildIpCloseDecisionAsync).
// The Console's Decision Records reader (GET /api/v1/signals/worklist?set=decided, SignalReadService) reads every Decision Record AS THE
// CALLER, so Dataverse would trim an IP close record to the family's members. Pin: no Decided read selects an IP close code today (not
// Signal-backed, not a gate record, no SignalLessKind holds its code, and the IP family is no typed lineage core); a change that lists
// them must add the family core join, and this pin says so.
//
// What the first test proves, and what it cannot (uac-r2 round 3, K3): that Alice, who is outside the family, is shown no IP close record.
// It does NOT show per-caller trimming, because no Decided read selects an ip-close-* code for ANYONE: Bob, who is inside the family, is
// shown none either, so the test would pass whether or not trimming works. Follow-up (recorded in notes/task-023-notes.md, "uac-r2 round 3"):
// when IP close records become listable, add the must-fire case here, that Bob (a member) IS shown DR-00740 and Alice is not.
using FluentAssertions;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.IntegrationTests.Signals;

public sealed partial class SignalReadRouteTests
{
    private const string IpCloseEnvelope = "{\"reviewId\":\"0b7a9b5e-5555-4c2e-9a54-000000000023\",\"resolvedSignalIds\":[],\"steps\":[]}";

    [Fact]
    public async Task DecidedSet_NoDecidedReadSelectsAnIpCloseRecord_SoOneOutsideTheFamilyIsShownNone_ThroughTheCallersOwnClient()
    {
        var world = new World();
        var ipFamilyType = Guid.NewGuid();
        var family = Guid.NewGuid();
        // Bob is a member of the family (the record would reach him through its owner, the family's team); Alice is not. Nothing lists the
        // record for either of them today (see the header), so this does not exercise trimming.
        world.Decision([Bob], number: "DR-00740", name: "Judgement: Abandon IP right", core: (ipFamilyType, family),
            actionCode: "ip-close-abandoned", steps: IpCloseEnvelope);
        var mine = world.Matter(readers: [Alice]);
        world.Decision([Alice], number: "DR-00741", name: "Judgement: Assign Procedure", core: (MatterType, mine),
            actionCode: "assign-procedure", steps: IpCloseEnvelope);

        var alice = await OkAsync(world, Alice, "?set=decided");

        alice.ToString().Should().NotContain("DR-00740").And.NotContain("Abandon IP right");
        // The reader ran and listed what the caller can see.
        RecordNumbers(alice).Should().Equal("DR-00741");
        world.Requests.Where(r => r.StartsWith("sprk_decisionrecords?", StringComparison.Ordinal)).Should().NotBeEmpty(
            "every Decision Record read went through the caller's own Dataverse client (World is the caller's Dataverse)");
    }

    [Fact]
    public void Pin_NoDecidedRead_SelectsAnIpCloseRecord_AndTheIpFamilyIsNoTypedLineageCore()
    {
        var ipCloseCodes = DecisionActionCatalog.IpCloseActionCodeByClosedReason.Values.ToHashSet(StringComparer.Ordinal);
        ipCloseCodes.Should().NotBeEmpty();

        SignalReadService.SignalLessKinds.SelectMany(k => k.Codes).Should().NotIntersectWith(ipCloseCodes,
            "listing IP close records on the Decision Records tab needs a SignalLessKind read with an INNER join to sprk_ipfamily, so Dataverse "
            + "trims it by the caller's read of the family (uac-r2 readers audit, task 023 slice C)");
        DecisionRecordWriter.LineageColumnByCoreEntity.Should().NotContainKey("sprk_ipfamily",
            "the family is stamped on sprk_regardingipfamily; a typed lineage core would add a Decided read per kind on the family");
    }
}
