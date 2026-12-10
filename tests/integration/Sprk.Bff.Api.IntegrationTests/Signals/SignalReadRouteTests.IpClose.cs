// spaarke-ip-module-r1 task 023 criterion 4, slice C (uac-r2's readers audit): a Decision Record of a non-routine IP close is filed under
// the right, stamped with its family (sprk_regardingipfamily) and owned like the family (DecisionRecordWriter.BuildIpCloseDecisionAsync).
// The Console's Decision Records reader (GET /api/v1/signals/worklist?set=decided, SignalReadService) reads every Decision Record AS THE
// CALLER, so Dataverse trims an IP close record to the family's members. Must-not-fire: a caller who cannot see the family is never shown
// one. Pin: no Decided read selects an IP close code today (not Signal-backed, not a gate record, no SignalLessKind holds its code, and the
// IP family is no typed lineage core); a change that lists them must add the family core join, and this pin says so.
using FluentAssertions;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.IntegrationTests.Signals;

public sealed partial class SignalReadRouteTests
{
    private const string IpCloseEnvelope = "{\"reviewId\":\"0b7a9b5e-5555-4c2e-9a54-000000000023\",\"resolvedSignalIds\":[],\"steps\":[]}";

    [Fact]
    public async Task DecidedSet_MustNotFire_AnIpCloseRecordOfAFamilyTheCallerCannotSee_IsNeverListed_AndIsReadOnlyAsTheCaller()
    {
        var world = new World();
        var ipFamilyType = Guid.NewGuid();
        var family = Guid.NewGuid();
        // Bob is a member of the family (the record reaches him through its owner, the family's team); Alice is not.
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
