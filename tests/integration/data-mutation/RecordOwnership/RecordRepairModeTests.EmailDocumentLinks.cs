using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// field-mapping-server-write-path-r1 task 080 — Repair's mapping never fills a record lookup of an EMAIL document
/// (<see cref="EmailDocumentMappingTargets"/>, decided from the row as read), reports the column with
/// <see cref="RecordRepairReason.MappedValueEmailDocumentLink"/> (or Present when it already holds a value), still fills a
/// plain-data column of it, and still fills the same lookup on a document that is not an email document. The lookup is one
/// Repair otherwise fills: a related organization is a relationship, not a filing (so <c>MappedValueWouldRefile</c> does not
/// decide it).
/// </summary>
/// <remarks>The archive flag is the marker used here. A row whose communication or parent-document link is set is also filed under
/// a second record, so Repair's source is already undetermined (FR-03) and nothing is mapped whatever this rule says; the
/// predicate's answer for those two markers is pinned by <c>EmailDocumentMappingTargetsTests</c>.</remarks>
public sealed partial class RecordRepairModeTests
{
    private const string MatterClientOrganization = "sprk_clientorganization";
    private static readonly Guid ClientOrganization = Guid.Parse("a0800000-0000-4000-8000-0000000000c1");
    private static readonly Guid OtherOrganization = Guid.Parse("a0800000-0000-4000-8000-0000000000c2");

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

    /// <summary>A link the email document already holds is reported Present (as a never-mapped column is) and left as it is.</summary>
    [Fact]
    public async Task AnEmailArchive_ALinkItAlreadyHolds_IsReportedPresent_AndKept()
    {
        var id = DocumentWithAnOrganizationRule("sprk_isemailarchive", true);
        _world.Directory.Row("sprk_document", id)["sprk_relatedorganization"] =
            new EntityReference("sprk_organization", OtherOrganization);

        var outcome = await _world.RepairAsync("sprk_document", id);

        _world.Writes.SelectMany(w => w.Fields.Keys).Should().NotContain("sprk_relatedorganization");
        Field(outcome, RecordRepairPart.Mapping, "sprk_relatedorganization").State.Should().Be(RecordRepairFieldState.Present);
        ((EntityReference)_world.Directory.Row("sprk_document", id)["sprk_relatedorganization"]).Id.Should().Be(OtherOrganization);
    }

    /// <summary>Uac-r2 review A2 (2026-12-15): Repair never fills an email document's source type (it would reclassify it).</summary>
    [Fact]
    public async Task A2_AnEmailArchive_ASourceTypeRuleFillsNothing_IsReported()
    {
        var id = DocumentWithAnOrganizationRule("sprk_isemailarchive", true);
        _world.Map("sprk_matter", "sprk_document", RepairWorld.DefaultText("sprk_sourcetype", "659490004", 3));
        _world.Directory.Row("sprk_document", id).Attributes.Remove("sprk_sourcetype");

        var outcome = await _world.RepairAsync("sprk_document", id);

        _world.Writes.SelectMany(w => w.Fields.Keys).Should().NotContain("sprk_sourcetype", "must fire");
        Field(outcome, RecordRepairPart.Mapping, "sprk_sourcetype").ReasonCode
            .Should().Be(RecordRepairReason.MappedValueEmailDocumentLink);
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
