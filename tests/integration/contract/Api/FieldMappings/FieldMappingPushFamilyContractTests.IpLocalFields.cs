using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.FieldMappings;

/// <summary>
/// spaarke-ip-module-r1 task 035 (FR-13, FR-20) — a family push into the rights of an IP family: a field that is inherited is updated
/// on every right; a field edited on a right (local) keeps its value and comes back as a Confirm item with the old and the new value; a
/// confirmed one is overwritten and follows the family again. Another table's push is unchanged (the existing tests in this class).
/// </summary>
/// <remarks>Direct calls of the preview and the apply over the scripted caller-scoped Dataverse, as the secure-source tests above: the
/// IP table needs no new seam, and the family walk itself is task 040's (not under test here).</remarks>
public partial class FieldMappingPushFamilyContractTests
{
    private const string LocalList = "sprk_clientreference";

    private sealed record IpPush(
        ScriptedDataverse Dataverse,
        Mock<IGenericEntityService> Entities,
        FieldMappingPushSourceGate Gate,
        FieldMappingRuleDto[] Rules,
        Dictionary<string, object?> SourceValues,
        List<RecordFamilyMember> Members);

    private static IpPush IpRights()
    {
        var dataverse = new ScriptedDataverse
        {
            Inner = Mock.Of<IImpersonatedCommunicationQuery>(), Table = "sprk_ipright", Set = "sprk_iprights", FilingColumn = "sprk_familyid",
        };
        dataverse.Children.AddRange([ChildA, ChildB, ChildC]);

        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_ipright", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_iprights");
        entities.Setup(e => e.RetrieveAsync("sprk_matter", MatterId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_matter", MatterId)
            {
                ["ownerid"] = new Microsoft.Xrm.Sdk.EntityReference("team", Guid.NewGuid()),
                ["sprk_issecure"] = false,
            });
        var gate = new FieldMappingPushSourceGate(
            entities.Object, "sprk_matter", MatterId, _ => Task.FromResult<(Guid? TeamId, string? Refusal)>((null, null)));
        var rule = new FieldMappingRuleDto
        {
            Id = Guid.NewGuid(), SourceField = Column, SourceFieldType = "Text", TargetField = Column, TargetFieldType = "Text",
            Priority = 1, MappingType = "Copy",
        };
        var members = new[] { ChildA, ChildB, ChildC }.Select((id, i) =>
            new RecordFamilyMember("sprk_ipright", id, $"Right {(char)('A' + i)}", null, null, null, RecordFamilyEdges.FamilyKind.Filing, null, null, 1)).ToList();
        return new IpPush(dataverse, entities, gate, [rule], new Dictionary<string, object?> { [Column] = "FAMILY-VALUE" }, members);
    }

    private static Task<PushFieldMappingsResponse> PreviewIp(IpPush push) =>
        FieldMappingPushFamily.PreviewAsync(
            new FieldMappingPushFamily.PreviewInput(
                "sprk_ipright", push.Members, false, push.Rules, push.SourceValues,
                new Dictionary<FieldMappingRuleDto, LookupBindPlan>(), 0, (_, _) => false, SourceGate: push.Gate),
            "token", CallerSystemUserId, new FamilyProbe(writable: [ChildA, ChildB, ChildC]), push.Dataverse, push.Entities.Object, null,
            CancellationToken.None);

    private sealed record IpApplied(
        int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] Results,
        Dictionary<Guid, Dictionary<string, object?>> Writes, List<PushConfirmItem> Confirm);

    private static async Task<IpApplied> ApplyIp(
        IpPush push, PushConfirmedOverwrite[]? confirmed = null, bool withCallerQuery = true)
    {
        var writes = new Dictionary<Guid, Dictionary<string, object?>>();
        var writer = new Mock<IFieldMappingDataverseService>();
        writer.Setup(w => w.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid id, Dictionary<string, object?> payload, Guid? _, CancellationToken _) =>
                writes[id] = new Dictionary<string, object?>(payload))
            .Returns(Task.CompletedTask);

        var confirmList = new List<PushConfirmItem>();
        var (updated, failed, skipped, errors, results) = await FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            push.Gate,
            writer.Object,
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper,
            push.Rules,
            push.SourceValues,
            "sprk_ipright",
            [ChildA, ChildB, ChildC],
            CallerSystemUserId,
            NullLogger.Instance,
            CancellationToken.None,
            appOnlyEntities: push.Entities.Object,
            callerQuery: withCallerQuery ? push.Dataverse : null,
            confirmedOverwrites: confirmed,
            confirmItems: confirmList);
        return new IpApplied(updated, failed, skipped, errors, results, writes, confirmList);
    }

    // ───────────────────────── preview ─────────────────────────

    [Fact]
    public async Task IpPreview_AnInheritedFieldIsAChange_ALocalFieldIsAConfirmItemWithTheOldAndNewValue()
    {
        var push = IpRights();
        push.Dataverse.Current[ChildA] = "OLD-A";
        push.Dataverse.Current[ChildB] = "MY-OWN-VALUE";
        push.Dataverse.LocalFields[ChildB] = LocalList;
        push.Dataverse.Current[ChildC] = "OLD-C";

        var response = await PreviewIp(push);

        response.Changes!.Select(c => c.RecordId).Should().BeEquivalentTo([ChildA, ChildC], "the inherited field changes on every right it is inherited on");
        var confirm = response.ConfirmItems.Should().ContainSingle().Subject;
        confirm.RecordId.Should().Be(ChildB);
        confirm.Column.Should().Be(Column);
        confirm.Old.Should().Be("MY-OWN-VALUE");
        confirm.New.Should().Be("FAMILY-VALUE");
        confirm.Token.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task IpPreview_ALocalFieldAlreadyEqualToTheFamilys_IsNeitherAChangeNorAConfirmItem()
    {
        var push = IpRights();
        push.Dataverse.Current[ChildA] = "OLD-A";
        push.Dataverse.Current[ChildB] = "FAMILY-VALUE";
        push.Dataverse.LocalFields[ChildB] = LocalList;
        push.Dataverse.Current[ChildC] = "FAMILY-VALUE";

        var response = await PreviewIp(push);

        response.Changes!.Select(c => c.RecordId).Should().Equal([ChildA]);
        response.ConfirmItems.Should().BeEmpty();
    }

    // ───────────────────────── apply ─────────────────────────

    [Fact]
    public async Task IpApply_UpdatesEveryRightWhereTheFieldIsInherited_AndKeepsTheLocalOne_ReturningAConfirmItem()
    {
        var push = IpRights();
        push.Dataverse.Current[ChildA] = "OLD-A";
        push.Dataverse.Current[ChildB] = "MY-OWN-VALUE";
        push.Dataverse.LocalFields[ChildB] = LocalList;
        push.Dataverse.Current[ChildC] = "OLD-C";

        var applied = await ApplyIp(push);

        applied.Errors.Should().BeEmpty();
        applied.Writes.Keys.Should().BeEquivalentTo([ChildA, ChildC]);
        applied.Writes[ChildA][Column].Should().Be("FAMILY-VALUE");
        applied.Writes[ChildC][Column].Should().Be("FAMILY-VALUE");
        applied.Writes.Should().NotContainKey(ChildB, "a local value is never overwritten without a Confirm");
        (applied.Updated, applied.Skipped).Should().Be((2, 1));
        var item = applied.Confirm.Should().ContainSingle().Subject;
        (item.RecordId, item.Old, item.New).Should().Be((ChildB, "MY-OWN-VALUE", "FAMILY-VALUE"));
        applied.Results.Should().Contain(r => r.RecordId == ChildB && r.Status == FieldMappingStatus.Skipped
                                              && r.ErrorMessage == FieldMappingPushLocalFields.KeptLocalMessage);
    }

    [Fact]
    public async Task IpApply_AConfirmedLocalField_IsOverwritten_AndMarkedInheritedInTheSameWrite()
    {
        var push = IpRights();
        push.Dataverse.Current[ChildA] = "FAMILY-VALUE";
        push.Dataverse.Current[ChildB] = "MY-OWN-VALUE";
        push.Dataverse.LocalFields[ChildB] = $"sprk_other,{LocalList}";
        push.Dataverse.Current[ChildC] = "FAMILY-VALUE";
        var shown = (await PreviewIp(push)).ConfirmItems!.Single();

        var applied = await ApplyIp(push, [new PushConfirmedOverwrite { RecordId = shown.RecordId, Column = shown.Column, Token = shown.Token }]);

        applied.Confirm.Should().BeEmpty();
        var write = applied.Writes[ChildB];
        write[Column].Should().Be("FAMILY-VALUE");
        write[IpFieldOwnership.LocalFieldsColumn].Should().Be("sprk_other", "the confirmed field follows the family again; the other stays local");
        applied.Writes[ChildA].Should().NotContainKey(IpFieldOwnership.LocalFieldsColumn, "an inherited right's list is not touched");
    }

    [Fact]
    public async Task IpApply_AConfirmationForTheLastLocalField_ClearsTheList()
    {
        var push = IpRights();
        push.Dataverse.Current[ChildB] = "MY-OWN-VALUE";
        push.Dataverse.LocalFields[ChildB] = LocalList;
        var shown = (await PreviewIp(push)).ConfirmItems!.Single();

        var applied = await ApplyIp(push, [new PushConfirmedOverwrite { RecordId = shown.RecordId, Column = shown.Column, Token = shown.Token }]);

        applied.Writes[ChildB].Should().ContainKey(IpFieldOwnership.LocalFieldsColumn).WhoseValue.Should().BeNull();
    }

    [Fact]
    public async Task IpApply_AConfirmationWhoseValuesHaveSinceChanged_IsNotHonoured_AndIsAskedAgain()
    {
        var push = IpRights();
        push.Dataverse.Current[ChildB] = "MY-OWN-VALUE";
        push.Dataverse.LocalFields[ChildB] = LocalList;
        var shown = (await PreviewIp(push)).ConfirmItems!.Single();

        push.Dataverse.Current[ChildB] = "EDITED-AGAIN"; // someone edited it after the person saw the old value
        var applied = await ApplyIp(push, [new PushConfirmedOverwrite { RecordId = shown.RecordId, Column = shown.Column, Token = shown.Token }]);

        applied.Writes.Should().NotContainKey(ChildB);
        applied.Confirm.Should().ContainSingle().Which.Old.Should().Be("EDITED-AGAIN");
    }

    [Fact]
    public async Task IpApply_AConfirmationNamingAnotherRecordOrColumn_ChangesNothing()
    {
        var push = IpRights();
        push.Dataverse.Current[ChildB] = "MY-OWN-VALUE";
        push.Dataverse.LocalFields[ChildB] = LocalList;
        var shown = (await PreviewIp(push)).ConfirmItems!.Single();

        var applied = await ApplyIp(push,
        [
            new PushConfirmedOverwrite { RecordId = ChildA, Column = shown.Column, Token = shown.Token },
            new PushConfirmedOverwrite { RecordId = ChildB, Column = "sprk_other", Token = shown.Token },
            new PushConfirmedOverwrite { RecordId = ChildB, Column = shown.Column, Token = "not-the-token" },
        ]);

        applied.Writes.Should().NotContainKey(ChildB);
        applied.Confirm.Should().ContainSingle().Which.RecordId.Should().Be(ChildB);
    }

    [Fact]
    public async Task IpApply_WhenTheRightCannotBeCheckedForLocalFields_FailsClosed_AndWritesNothing()
    {
        var push = IpRights();
        push.Dataverse.Current[ChildA] = "OLD-A";

        var applied = await ApplyIp(push, withCallerQuery: false);

        applied.Writes.Should().BeEmpty("a push never overwrites what it could not check");
        applied.Failed.Should().Be(3);
        applied.Errors.Should().OnlyContain(e => e.Error == FieldMappingPushLocalFields.UnreadableMessage);
    }

    [Fact]
    public async Task IpApply_NeverWritesTheListOfLocalFieldsFromAMappingRule()
    {
        // The list is the server's: a rule aimed at it is refused like any writer-only column, so the push's payload never carries it
        // unless this decision adds it.
        FieldMappingEndpoints.PushMayWrite("sprk_ipright", IpFieldOwnership.LocalFieldsColumn).Should().BeFalse();
        FieldMappingEndpoints.PushMayWrite("sprk_ipright", Column).Should().BeTrue();

        var push = IpRights();
        push.Dataverse.Current[ChildA] = "OLD-A";
        var applied = await ApplyIp(push);
        applied.Writes[ChildA].Should().NotContainKey(IpFieldOwnership.LocalFieldsColumn, "nothing was confirmed, so the list is left as it is");
    }
}
