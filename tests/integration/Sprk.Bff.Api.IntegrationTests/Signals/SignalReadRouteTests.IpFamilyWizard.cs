// spaarke-ip-module-r1 task 037a (owner 2026-12-11, decision 1): the Decision Record of a committed family wizard run is a writer kind with no
// Signal, filed under the family (sprk_regardingipfamily) and owned like it (DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync). Isolation:
// nothing that lists decided Signal records picks it up. The Console's Decision Records reader (GET /api/v1/signals/worklist?set=decided,
// SignalReadService) lists Signal-backed records (resolvedSignalIds not empty), gate records (filed under a communication) and the
// SignalLessKinds codes on a typed lineage core; a wizard record is none of these. Unlike the close's test (task 023), this one also shows the
// family MEMBER (Bob, who can read the record) is shown none, beside a record he IS shown, so it is not merely per-caller trimming. What the
// behaviour test cannot prove (review finding 7): adding the wizard code to a SignalLessKind would still not list it here, because the family is
// no typed lineage core and that read's inner join never matches; the Pin fact below is what fires on that change (checked by mutation).
// A change that lists wizard records must add a family core join, and the pin says so.
using FluentAssertions;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.IntegrationTests.Signals;

public sealed partial class SignalReadRouteTests
{
    /// <summary>A wizard record's envelope as the writer stores it: a review id, a hash, no Signal, one taken step.</summary>
    private const string IpFamilyWizardEnvelope =
        "{\"reviewId\":\"0b7a9b5e-5555-4c2e-9a54-000000000037\",\"reviewHash\":\"AB12\",\"resolvedSignalIds\":[],\"steps\":[{\"code\":\"ip-family-wizard-commit\","
        + "\"label\":\"Create family members\",\"taken\":true,\"values\":{\"basisRight\":\"0b7a9b5e-5555-4c2e-9a54-0000000000b0\",\"action\":\"paris-filing\","
        + "\"refusedMembers\":[]},\"outcome\":\"Committed\",\"written\":[{\"entity\":\"sprk_ipright\",\"id\":\"0b7a9b5e-5555-4c2e-9a54-0000000000c1\"}]}]}";

    // NoSignalEnvelope (a Signal-less record's envelope) is Issue3283_DecisionRecordsTabSignalLessRecordsTests's, in this partial class.

    [Fact]
    public async Task DecidedSet_ListsNoFamilyWizardRecord_NotEvenToAFamilyMemberWhoCanReadIt_ButStillListsTheirOtherRecords()
    {
        var world = new World();
        var ipFamilyType = Guid.NewGuid();
        var family = Guid.NewGuid();
        // Bob can read the wizard record (a member of the family); Alice cannot.
        world.Decision([Bob], number: "DR-00750", name: "Judgement: Create family members", core: (ipFamilyType, family),
            actionCode: DecisionActionCatalog.IpFamilyWizardCommitCode, steps: IpFamilyWizardEnvelope);
        // Must-fire control: a Signal-less record Bob can read, of a listed kind, IS shown to him, so the reader ran for him.
        var bobsMatter = world.Matter(readers: [Bob]);
        world.Decision([Bob], number: "DR-00751", name: "Judgement: Assign Procedure", core: (MatterType, bobsMatter),
            actionCode: "assign-procedure", steps: NoSignalEnvelope);
        var alicesMatter = world.Matter(readers: [Alice]);
        world.Decision([Alice], number: "DR-00752", name: "Judgement: Assign Procedure", core: (MatterType, alicesMatter),
            actionCode: "assign-procedure", steps: NoSignalEnvelope);

        var bob = await OkAsync(world, Bob, "?set=decided");
        var alice = await OkAsync(world, Alice, "?set=decided");

        RecordNumbers(bob).Should().Equal("DR-00751");
        bob.ToString().Should().NotContain("DR-00750").And.NotContain("Create family members");
        RecordNumbers(alice).Should().Equal("DR-00752");
        alice.ToString().Should().NotContain("DR-00750");
        world.Requests.Where(r => r.StartsWith("sprk_decisionrecords?", StringComparison.Ordinal)).Should().NotBeEmpty(
            "every Decision Record read went through the caller's own Dataverse client (World is the caller's Dataverse)");
    }

    [Fact]
    public void Pin_NoDecidedRead_SelectsAFamilyWizardRecord_AndTheIpFamilyIsNoTypedLineageCore()
    {
        var wizardCodes = DecisionActionCatalog.IpFamilyWizardActions.Select(a => a.Code).ToHashSet(StringComparer.Ordinal);
        wizardCodes.Should().Equal(DecisionActionCatalog.IpFamilyWizardCommitCode);

        SignalReadService.SignalLessKinds.SelectMany(k => k.Codes).Should().NotIntersectWith(wizardCodes,
            "listing family wizard records on the Decision Records tab needs a SignalLessKind read with an INNER join to sprk_ipfamily, so "
            + "Dataverse trims it by the caller's read of the family (task 037a isolation)");
        DecisionRecordWriter.LineageColumnByCoreEntity.Should().NotContainKey("sprk_ipfamily",
            "the family is stamped on sprk_regardingipfamily; a typed lineage core would add a Decided read per kind on the family");
        // The Signal-backed read skips a record that resolved none; the writer always stores none for this kind (DecisionRecordWriterIpFamilyWizardTests).
        SignalReadService.NoResolvedSignalsLike.Should().Be("%\"resolvedSignalIds\":_]%");
    }
}
