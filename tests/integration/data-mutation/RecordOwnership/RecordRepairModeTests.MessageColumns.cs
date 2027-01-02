using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// Repair's mapping fills no message column of a communication (<see cref="RecordTableRules.RefuseMessageColumns"/>), empty or not,
/// and reports it with the code. The rest of the repair of the same row is still written (must not fire).
/// </summary>
public sealed partial class RecordRepairModeTests
{
    public static TheoryData<string> TextMessageColumns => new() { "sprk_subject", "sprk_body", "sprk_from", "sprk_to", "sprk_internetmessageid" };

    [Theory]
    [MemberData(nameof(TextMessageColumns))]
    public async Task ACommunicationsEmptyMessageColumn_IsNotFilled_AndAnotherMappedColumnIs(string column)
    {
        RecordColumnSets.MessageColumns.Should().Contain(column);
        var row = _world.Directory.Row("sprk_communication", RepairWorld.Communication);
        row.Attributes.Remove(column);
        _world.Map("sprk_matter", "sprk_communication",
            RepairWorld.DefaultText(column, "mapped", 1),
            RepairWorld.DefaultText(RepairWorld.CommunicationMappedTarget, "described", 2));

        var outcome = await _world.RepairAsync("sprk_communication", RepairWorld.Communication);

        outcome.Status.Should().Be(RecordRepairStatus.Repaired);
        _world.Writes.SelectMany(w => w.Fields.Keys).Should().NotContain(column, "must fire");
        row.Attributes.Should().NotContainKey(column);
        Field(outcome, RecordRepairPart.Mapping, column).ReasonCode.Should().Be(RecordTableRules.MessageServicesOnlyReasonCode);
        Field(outcome, RecordRepairPart.Mapping, RepairWorld.CommunicationMappedTarget).State
            .Should().Be(RecordRepairFieldState.Repaired, "must not fire");
    }

    [Fact]
    public async Task ACommunicationsStoredSubject_IsKept_AndReportedWithTheCode()
    {
        _world.Map("sprk_matter", "sprk_communication", RepairWorld.DefaultText("sprk_subject", "mapped", 1));

        var outcome = await _world.RepairAsync("sprk_communication", RepairWorld.Communication);

        Field(outcome, RecordRepairPart.Mapping, "sprk_subject").ReasonCode.Should().Be(RecordTableRules.MessageServicesOnlyReasonCode);
        _world.Writes.SelectMany(w => w.Fields.Keys).Should().NotContain("sprk_subject");
        _world.Directory.Row("sprk_communication", RepairWorld.Communication).GetAttributeValue<string>("sprk_subject")
            .Should().Be(RepairWorld.CommunicationSubject);
    }
}
