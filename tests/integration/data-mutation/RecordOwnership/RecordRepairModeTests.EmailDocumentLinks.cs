using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// field-mapping-server-write-path-r1 task 080 — Repair's mapping never fills a record lookup of an EMAIL document
/// (<see cref="EmailDocumentMappingTargets"/>, decided from the row as read: each of the three markers), reports the column with
/// <see cref="RecordRepairReason.MappedValueEmailDocumentLink"/>, still fills a plain-data column of it, and still fills the same
/// lookup on a document that is not an email document. The lookup is one Repair otherwise fills: a related organization is a
/// relationship, not a filing (so <c>MappedValueWouldRefile</c> does not decide it).
/// </summary>
public sealed partial class RecordRepairModeTests
{
    private const string MatterClientOrganization = "sprk_clientorganization";
    private static readonly Guid ClientOrganization = Guid.Parse("a0800000-0000-4000-8000-0000000000c1");

    public static TheoryData<string, object> EmailDocumentMarkers() => new()
    {
        { "sprk_isemailarchive", true },
        { "sprk_relatedcommunication", new EntityReference("sprk_communication", RepairWorld.Communication) },
        { "sprk_parentdocument", new EntityReference("sprk_document", RepairWorld.SourceDocument) },
    };

    private Guid DocumentWithAnOrganizationRule(string? markerColumn = null, object? markerValue = null)
    {
        _world.Directory.Row("sprk_matter", RepairWorld.Matter)[MatterClientOrganization] =
            new EntityReference("sprk_organization", ClientOrganization);
        _world.Map("sprk_matter", "sprk_document",
            RepairWorld.CopyLookup(MatterClientOrganization, "sprk_relatedorganization", 1),
            RepairWorld.DefaultText("sprk_documentdescription", "described", 2));
        var id = _world.DocumentUnderTheMatter(indexName: "kept-index", index: RepairWorld.ChildIndex);
        if (markerColumn is not null)
            _world.Directory.Row("sprk_document", id)[markerColumn] = markerValue;
        return id;
    }

    [Fact]
    public async Task AnEmailArchive_ARecordLookupRuleFillsNothing_IsReported_AndPlainDataIsStillFilled()
    {
        var id = DocumentWithAnOrganizationRule("sprk_isemailarchive", true);

        var outcome = await _world.RepairAsync("sprk_document", id);

        _world.Writes.SelectMany(w => w.Fields.Keys).Should().NotContain("sprk_relatedorganization", "must fire");
        _world.Directory.Row("sprk_document", id).Attributes.Should().NotContainKey("sprk_relatedorganization");
        Field(outcome, RecordRepairPart.Mapping, "sprk_relatedorganization").ReasonCode
            .Should().Be(RecordRepairReason.MappedValueEmailDocumentLink);
        Field(outcome, RecordRepairPart.Mapping, "sprk_documentdescription").State
            .Should().Be(RecordRepairFieldState.Repaired, "plain data is mapped as before (must not fire)");
    }

    /// <summary>Each marker: the lookup is never written. A row whose communication or parent-document link is set is also filed
    /// under a second record, so Repair's source is already undetermined (FR-03) and nothing is mapped; the predicate's answer
    /// for those two markers is pinned by <c>EmailDocumentMappingTargetsTests</c>.</summary>
    [Theory]
    [MemberData(nameof(EmailDocumentMarkers))]
    public async Task AnEmailDocument_ByAnyMarker_NeverHasARecordLookupFilledByRepair(string marker, object value)
    {
        var id = DocumentWithAnOrganizationRule(marker, value);

        var outcome = await _world.RepairAsync("sprk_document", id);

        _world.Writes.SelectMany(w => w.Fields.Keys).Should().NotContain("sprk_relatedorganization", "must fire");
        outcome.Fields.Should().NotContain(f => f.Part == RecordRepairPart.Mapping && f.Column == "sprk_relatedorganization"
                                                && f.State == RecordRepairFieldState.Repaired);
    }

    [Fact]
    public async Task ADocumentThatIsNotAnEmailDocument_StillHasTheSameLookupFilled()
    {
        var id = DocumentWithAnOrganizationRule();

        var outcome = await _world.RepairAsync("sprk_document", id);

        Field(outcome, RecordRepairPart.Mapping, "sprk_relatedorganization").State
            .Should().Be(RecordRepairFieldState.Repaired, "must not fire");
        _world.Writes.SelectMany(w => w.Fields).Should().Contain(kv =>
            kv.Key == "sprk_relatedorganization" && kv.Value is EntityReference && ((EntityReference)kv.Value).Id == ClientOrganization);
    }
}
