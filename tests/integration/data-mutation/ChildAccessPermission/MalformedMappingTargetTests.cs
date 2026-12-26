using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission;

/// <summary>
/// Data-onboarding task 015 slice 4b commit 3 (field-mapping-r1 conditions): a field-mapping rule whose target is not a column
/// name is refused as malformed (<see cref="InheritedAccessPermission.ColumnKeyMalformedReasonCode"/>). Only that rule is
/// skipped, with its own words (<see cref="InheritedAccessPermission.MalformedMappingTargetSkipped"/>); the child's other rules
/// are still written. A rule's target is configuration and is trimmed once, when the rule is loaded
/// (<see cref="DataverseWebApiService.MapToFieldMappingRuleEntity"/>), so the push checks and writes the same name.
/// The create-time counterpart is RecordCreationServiceMappingSeamTests.CreateAsync_ADateRuleWhoseTargetIsNoLogicalName_….
/// </summary>
public class MalformedMappingTargetTests
{
    private const string Table = "sprk_event";
    private static readonly Guid Child = Guid.Parse("015b0000-0000-4000-8000-0000000000c1");
    private static readonly Guid Caller = Guid.Parse("015b0000-0000-4000-8000-0000000000ca");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    // Must fire: each is no column name, and none trims or normalises to one.
    [Theory]
    [InlineData("sprk_due'date")]
    [InlineData("sprk_due date")]
    [InlineData("sprk_duedate\uFF20odata.bind")]
    [InlineData("sprk_dué")]
    public async Task APushRule_WithAMalformedTarget_SkipsOnlyThatRule_AndTheGoodRuleIsWritten(string target)
    {
        var (updated, failed, skipped, errors, results) = await Push(
            Rule("sprk_name", "sprk_description", "Text"),
            Rule("sprk_name", target, "Text"));

        (updated, failed, skipped).Should().Be((1, 0, 0), "a malformed target skips its rule, never the child's write");
        errors.Should().BeEmpty();
        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Table, Child,
            It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_description")),
            Caller, It.IsAny<CancellationToken>()), Times.Once);
        results.Should().ContainSingle(r => r.TargetField == "sprk_description")
            .Which.Status.Should().Be(FieldMappingStatus.Mapped);
        var skip = results.Should().ContainSingle(r => r.TargetField == target).Which;
        skip.Status.Should().Be(FieldMappingStatus.Skipped);
        skip.ErrorMessage.Should().Be(InheritedAccessPermission.MalformedMappingTargetSkipped(target));
        skip.ErrorMessage.Should().Contain("is not a valid column name, so the rule was skipped")
            .And.Contain("(" + InheritedAccessPermission.ColumnKeyMalformedReasonCode + ")")
            .And.NotContain("managed by the server");
    }

    [Fact]
    public void PushSelection_SkipsOnlyTheMalformedRule_WithItsOwnWarning()
    {
        var good = Entity("sprk_description");
        var malformed = Entity("sprk_due'date");

        var selected = PushRuleSelection.Select([good, malformed], "sprk_matter", Table, includeAssignedTo: false, (_, _) => false);

        selected.Rules.Should().Equal(good);
        selected.SkippedCount.Should().Be(1);
        selected.Warnings.Should().ContainSingle().Which.Should()
            .Be(InheritedAccessPermission.MalformedMappingTargetSkipped("sprk_due'date"))
            .And.Contain("(" + InheritedAccessPermission.ColumnKeyMalformedReasonCode + ")");
    }

    [Fact]
    public void TheShownTarget_IsEscaped_AndCapped()
    {
        var message = InheritedAccessPermission.MalformedMappingTargetSkipped("sprk_x\u00A0" + new string('y', 200));

        message.Should().Contain("\\u00A0").And.Contain("...").And.NotContain("\u00A0");
    }

    // Must not fire: a padded target is trimmed at load, so it is no malformed key by the time any reader sees it.
    [Theory]
    [InlineData(" sprk_description ")]
    [InlineData("sprk_description\t")]
    public async Task APaddedTarget_IsTrimmedAtLoad_AndEveryReaderSeesAndWritesTheTrimmedName(string stored)
    {
        var loaded = Load(stored);

        loaded.TargetField.Should().Be("sprk_description");
        var selected = PushRuleSelection.Select([loaded], "sprk_matter", Table, includeAssignedTo: false, (_, _) => false);
        selected.Rules.Should().Equal(loaded);
        selected.Warnings.Should().BeEmpty();
        var dto = FieldMappingEndpoints.MapRuleEntityToDto(loaded);
        dto.TargetField.Should().Be("sprk_description");
        FieldMappingEndpoints.PushMayWrite(Table, dto.TargetField).Should().BeTrue();

        var (updated, _, _, _, results) = await Push(dto with { SourceField = "sprk_name", SourceFieldType = "Text", TargetFieldType = "Text" });

        updated.Should().Be(1);
        results.Should().ContainSingle().Which.Should().Match<FieldMappingResultDto>(r =>
            r.TargetField == "sprk_description" && r.Status == FieldMappingStatus.Mapped);
        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Table, Child,
            It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_description")),
            Caller, It.IsAny<CancellationToken>()), Times.Once);
    }

    // Must fire: a padded protected target is trimmed at load and refused by its arm (not as malformed), by the selection and
    // the preview alike, so nothing checks one name and writes another.
    [Fact]
    public void APaddedProtectedTarget_IsTrimmedAtLoad_AndRefusedByItsArm_InSelectionAndPreview()
    {
        var loaded = Load(" sprk_accesspermission ");

        loaded.TargetField.Should().Be("sprk_accesspermission");
        var selected = PushRuleSelection.Select([loaded], "sprk_matter", "sprk_document", includeAssignedTo: false, (_, _) => false);
        selected.Rules.Should().BeEmpty();
        selected.Warnings.Should().ContainSingle().Which.Should()
            .Be(PushRuleSelection.TypedWriterTargetWarning("sprk_accesspermission", InheritedAccessPermission.AppOnlyDocumentWriteReasonCode))
            .And.NotContain(InheritedAccessPermission.ColumnKeyMalformedReasonCode);
        FieldMappingEndpoints.PushMayWrite("sprk_document", FieldMappingEndpoints.MapRuleEntityToDto(loaded).TargetField)
            .Should().BeFalse();
    }

    private static FieldMappingRuleEntity Load(string target) =>
        DataverseWebApiService.MapToFieldMappingRuleEntity(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["sprk_fieldmappingruleid"] = Guid.NewGuid(),
                ["sprk_name"] = "r",
                ["sprk_sourcefield"] = "sprk_name",
                ["sprk_targetfield"] = target,
                ["sprk_mapping_type"] = CreateTimeFieldMapping.MappingTypeCopy,
                ["sprk_syncmode"] = SyncMode.ManualRefresh,
                ["sprk_isactive"] = true,
            }))!);

    private static FieldMappingRuleEntity Entity(string target) => new()
    {
        Id = Guid.NewGuid(),
        Name = target,
        SourceField = "sprk_name",
        TargetField = target,
        MappingType = CreateTimeFieldMapping.MappingTypeCopy,
        SyncMode = SyncMode.ManualRefresh,
        IsActive = true,
    };

    private static FieldMappingRuleDto Rule(string source, string target, string type) =>
        new() { SourceField = source, TargetField = target, SourceFieldType = type, TargetFieldType = type };

    private Task<(int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] FieldResults)> Push(
        params FieldMappingRuleDto[] rules) =>
        FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            _writes.Object,
            new StampWorld().Restamper,
            rules,
            new Dictionary<string, object?> { ["sprk_name"] = "Matter 015" },
            Table,
            new[] { Child },
            Caller,
            NullLogger.Instance,
            CancellationToken.None);
}
