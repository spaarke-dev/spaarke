// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 156d item 3 (owner decision D5: the field-mapping push keeps task 080's
//     refusal instead of delegating). The push never writes a document's identity links (sprk_relatedcommunication,
//     sprk_parentdocument) on ANY document: a rule onto either is skipped with its reason and the rest of the push applies, so a
//     push can never make a document an email document or detach one from its communication. The record lookups of an email
//     document are held by FieldMappingPushFamilyContractTests.Apply_AnEmailDocumentChild_GetsNoRecordLookupFromARule_TheOtherDocumentDoes.
//
// The REAL push loop (FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync) runs; the field-mapping write is the only double.

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// Task 156d (D5): a field-mapping push onto <c>sprk_document</c> never writes an identity link, on any document. Must fire: each
/// link column, in any letter case. Must not fire: the document's plain column in the same push.
/// </summary>
public class EmailDocumentRefileDelegationPushTests
{
    private static readonly Guid Child = Guid.Parse("15600000-0000-4000-8000-0000000000c1");
    private static readonly Guid Caller = Guid.Parse("15600000-0000-4000-8000-0000000000ca");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    [Theory]
    [InlineData("sprk_relatedcommunication")]
    [InlineData("sprk_parentdocument")]
    [InlineData(" SPRK_ParentDocument ")]
    public async Task APushRule_OntoADocumentsIdentityLink_IsSkipped_AndThePlainColumnIsPushed(string target)
    {
        var (updated, failed, skipped, errors, results) = await Push(
            Rule("sprk_name", "sprk_documentdescription", "Text"),
            Rule("sprk_matterid", target, "Lookup"));

        (updated, failed, skipped).Should().Be((1, 0, 0));
        errors.Should().BeEmpty();
        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            "sprk_document", Child,
            It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_documentdescription")),
            Caller, It.IsAny<CancellationToken>()), Times.Once);
        results.Should().ContainSingle(r => r.TargetField == target).Which.Status.Should().Be(FieldMappingStatus.Skipped);
        results.Should().ContainSingle(r => r.TargetField == "sprk_documentdescription")
            .Which.Status.Should().Be(FieldMappingStatus.Mapped);
    }

    [Fact]
    public async Task APushOfOnlyTheIdentityLinks_WritesNothing_AndCountsTheChildSkipped()
    {
        var (updated, failed, skipped, _, results) = await Push(
            Rule("sprk_communicationid", "sprk_relatedcommunication", "Lookup"),
            Rule("sprk_documentid", "sprk_parentdocument", "Lookup"));

        (updated, failed, skipped).Should().Be((0, 0, 1));
        _writes.Invocations.Should().BeEmpty("a document's identity links are set only by the server");
        results.Should().HaveCount(2).And.OnlyContain(r => r.Status == FieldMappingStatus.Skipped);
    }

    [Theory]
    [InlineData("sprk_sourcetype")]
    // Mixed case only: a stored target is trimmed once at load (MapToFieldMappingRuleEntity, slice 4b), so a padded name never
    // reaches the push loop; padding is covered by MalformedMappingTargetTests.
    [InlineData("SPRK_SourceType")]
    public async Task A2_APushRule_OntoADocumentsSourceType_IsSkipped_AndThePlainColumnIsPushed(string target)
    {
        // Uac-r2 review (2026-12-15): the source type decides whether a document linked to a communication is one of its email
        // attachments. A push writing it (here: Email Attachment onto an ordinary document) would reclassify the document.
        var (updated, failed, skipped, errors, results) = await Push(
            Rule("sprk_name", "sprk_documentdescription", "Text"),
            Rule("sprk_sourcetypevalue", target, "OptionSet"));

        (updated, failed, skipped).Should().Be((1, 0, 0));
        errors.Should().BeEmpty();
        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            "sprk_document", Child,
            It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_documentdescription")),
            Caller, It.IsAny<CancellationToken>()), Times.Once);
        var skip = results.Should().ContainSingle(r => r.TargetField == target).Which;
        skip.Status.Should().Be(FieldMappingStatus.Skipped);
        // The skip reads right for an ordinary document: the column is not settable by a mapping, nothing about email links.
        skip.ErrorMessage.Should().Contain("can't set a document's source type").And.NotContain("email document");
    }

    private static FieldMappingRuleDto Rule(string source, string target, string type) =>
        new() { SourceField = source, TargetField = target, SourceFieldType = type, TargetFieldType = type };

    private Task<(int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] FieldResults)> Push(
        params FieldMappingRuleDto[] rules) =>
        FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            _writes.Object,
            new StampWorld().Restamper,
            rules,
            new Dictionary<string, object?>
            {
                ["sprk_name"] = "Matter 156",
                ["sprk_matterid"] = Guid.Parse("15600000-0000-4000-8000-0000000000a1"),
                ["sprk_communicationid"] = Guid.Parse("15600000-0000-4000-8000-0000000000a2"),
                ["sprk_documentid"] = Guid.Parse("15600000-0000-4000-8000-0000000000a3"),
                ["sprk_sourcetypevalue"] = 659490004, // Email Attachment
            },
            "sprk_document",
            new[] { Child },
            Caller,
            NullLogger.Instance,
            CancellationToken.None);
}
