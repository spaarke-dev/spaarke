using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-data-onboarding-r1 task 036a (uac-r2 second pass, finding D): an import batch is an ownership parent only for the three
/// lookups that file a row under it (<c>sprk_decisionrecord.sprk_regardingimportbatch</c>, <c>sprk_processingjob.sprk_importbatch</c>,
/// <c>sprk_storedfile.sprk_importbatch</c>). A landed row's <c>sprk_importbatch</c> stamp cites the batch: a write that echoes it is no
/// re-file and costs no AppendTo on the batch, and the repair pass does not read it as filing. Each place that judges a row's lookups as
/// filing asks <see cref="RecordOwnershipResolver.IsCitation(string?, string?, string?)"/> with the lookup's target.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid StampBatch = Guid.Parse("a2460000-0000-4000-8000-0000000036d1");
    private static readonly Guid StampRow = Guid.Parse("a2460000-0000-4000-8000-0000000036d2");

    /// <summary>An update item that sets only <paramref name="column"/> to the batch.</summary>
    private static DataverseWriteItemMapper.MappedItem BatchLookupItem(string column) =>
        new(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            [$"{column}@odata.bind"] = $"/sprk_importbatches({StampBatch:D})",
        }),
            [column])
        {
            Lookups = [new DataverseWriteItemMapper.MappedLookup(column, "sprk_importbatch", "sprk_importbatches", StampBatch)],
        };

    [Fact(DisplayName = "036a finding D (must fire): a landed document's update echoing its batch stamp is no re-file and asks no AppendTo on the batch")]
    public async Task RefileCore_ALandedDocumentEchoingItsBatchStamp_IsNoRefile_AndAsksNoAppendToOnTheBatch()
    {
        _user.NoAppendTo.Add(StampBatch);
        var asked = new List<string>();
        _user.GetOverride = path =>
        {
            if (path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)) asked.Add(path);
            return null;
        };

        var outcome = await OwnedChildWrite.RefileAsync(
            _user, _world.Resolver(), "sprk_document", OrdinaryDocument, "sprk_documents", "sprk_documentid",
            BatchLookupItem("sprk_importbatch"), callerObjectId: null, CancellationToken.None);

        outcome.Denied.Should().BeNull("the stamp cites the batch; it files the document under nothing");
        outcome.NotARefile.Should().BeTrue();
        asked.Should().NotContain(p => p.Contains(StampBatch.ToString("D"), StringComparison.OrdinalIgnoreCase));
    }

    [Theory(DisplayName = "036a finding D (must not fire): a row filed under the batch still needs AppendTo on it to be moved there")]
    [InlineData("sprk_storedfile", "sprk_storedfiles")]
    public async Task RefileCore_ARowFiledUnderTheBatch_StillNeedsAppendToOnIt(string table, string entitySet)
    {
        _user.NoAppendTo.Add(StampBatch);

        var outcome = await OwnedChildWrite.RefileAsync(
            _user, _world.Resolver(), table, StampRow, entitySet, table + "id",
            BatchLookupItem("sprk_importbatch"), callerObjectId: null, CancellationToken.None);

        outcome.Denied.Should().NotBeNull($"{table}.sprk_importbatch files the row under the batch");
        _user.Patches.Should().BeEmpty();
    }

    // Since the 2026-12-13 master merge, sprk_processingjob is changed only by its writers (RecordTableRule.CreatedOnlyByItsWriter),
    // so the re-file core refuses it on the table alone, before the AppendTo check is asked. That refusal is stronger than the
    // AppendTo denial this case used to assert: the row is still never re-filed under the batch by a caller.
    [Fact(DisplayName = "036a finding D (must not fire): a processing job is never re-filed under the batch by a caller (writer-only table)")]
    public async Task RefileCore_AProcessingJob_IsRefusedAsWriterOnly_BeforeAnyAppendToCheck()
    {
        _user.NoAppendTo.Add(StampBatch);

        var outcome = await OwnedChildWrite.RefileAsync(
            _user, _world.Resolver(), "sprk_processingjob", StampRow, "sprk_processingjobs", "sprk_processingjobid",
            BatchLookupItem("sprk_importbatch"), callerObjectId: null, CancellationToken.None);

        outcome.Invalid.Should().NotBeNull("sprk_processingjob is changed only by its writers");
        _user.Patches.Should().BeEmpty();
    }

    [Fact(DisplayName = "036a finding D (must fire): the repair pass does not read a landed row's batch stamp as filing")]
    public void RepairPass_ALandedRowsBatchStamp_DoesNotFileTheRow()
    {
        var batch = new EntityReference("sprk_importbatch", StampBatch);

        RecordCreationService.WouldFileTheRow("sprk_document", "sprk_importbatch", batch).Should().BeFalse();
        RecordCreationService.WouldFileTheRow("sprk_event", "sprk_importbatch", batch).Should().BeFalse();
    }

    [Theory(DisplayName = "036a finding D (must not fire): the three lookups that file a row under the batch are still filing")]
    [InlineData("sprk_decisionrecord", "sprk_regardingimportbatch")]
    [InlineData("sprk_processingjob", "sprk_importbatch")]
    [InlineData("sprk_storedfile", "sprk_importbatch")]
    public void RepairPass_TheBatchFilingLookups_StillFileTheRow(string table, string column) =>
        RecordCreationService.WouldFileTheRow(table, column, new EntityReference("sprk_importbatch", StampBatch)).Should().BeTrue();

    [Fact(DisplayName = "036a finding D: a push from a batch never takes a landed row's stamp as the parent lookup; a filing lookup is")]
    public void PushParentLookup_ALandedRowsBatchStamp_IsNotTheParent_AFilingLookupIs()
    {
        static Dictionary<string, JsonElement> Relationship(string referencing) => new()
        {
            ["ReferencedEntity"] = JsonSerializer.SerializeToElement("sprk_importbatch"),
            ["ReferencingAttribute"] = JsonSerializer.SerializeToElement(referencing),
        };

        Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints
            .ResolveParentLookup([Relationship("sprk_importbatch")], "sprk_importbatch", "sprk_document")
            .Should().Be(((string?)null, 0));
        Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints
            .ResolveParentLookup([Relationship("sprk_importbatch")], "sprk_importbatch", "sprk_processingjob")
            .Should().Be(("sprk_importbatch", 1));
    }
}
