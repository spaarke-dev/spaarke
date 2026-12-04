using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;

/// <summary>
/// field-mapping-server-write-path-r1 task 080 — <see cref="EmailDocumentMappingTargets"/>, the one predicate the create, the push
/// and Repair ask: on every document its parent-document and communication links are never a mapping target; on an email
/// document (<c>sprk_isemailarchive</c> true, or either link set) no record lookup of <see cref="DocumentLinkFields.All"/> is
/// either; plain-data columns and other tables are never refused.
/// </summary>
public class EmailDocumentMappingTargetsTests
{
    private const string Document = "sprk_document";

    public static TheoryData<string> DocumentLinkColumns()
    {
        var data = new TheoryData<string>();
        foreach (var column in DocumentLinkFields.LogicalNames)
            data.Add(column);
        return data;
    }

    public static TheoryData<string, object> EmailDocumentMarkers() => new()
    {
        { "sprk_isemailarchive", true },
        { "sprk_relatedcommunication", new EntityReference("sprk_communication", Guid.NewGuid()) },
        { "sprk_parentdocument", new EntityReference("sprk_document", Guid.NewGuid()) },
    };

    [Theory]
    [InlineData("sprk_relatedcommunication")]
    [InlineData("sprk_parentdocument")]
    [InlineData(" SPRK_ParentDocument ")]
    [InlineData("sprk_ParentDocument@odata.bind")]
    [InlineData("_sprk_relatedcommunication_value")]
    public void TheTwoLinkColumns_AreRefusedOnEveryDocument_InAnyForm(string column)
    {
        EmailDocumentMappingTargets.Refuses(Document, column, isEmailDocument: false).Should().BeTrue("must fire on any document");
        EmailDocumentMappingTargets.Refuses(" SPRK_DOCUMENT ", column, isEmailDocument: true).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(DocumentLinkColumns))]
    public void EveryRecordLookup_IsRefusedOnAnEmailDocument(string column)
    {
        EmailDocumentMappingTargets.Refuses(Document, column, isEmailDocument: true).Should().BeTrue("must fire");
        EmailDocumentMappingTargets.Refuses(Document, column.ToUpperInvariant(), isEmailDocument: true).Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_invoice")]
    [InlineData("sprk_workassignment")]
    [InlineData("sprk_relatedproject")]
    [InlineData("sprk_relatedcontact")]
    [InlineData("sprk_email")]
    public void ARecordLookup_IsNotRefusedOnADocumentThatIsNotAnEmailDocument(string column) =>
        EmailDocumentMappingTargets.Refuses(Document, column, isEmailDocument: false).Should().BeFalse("must not fire");

    [Theory]
    [InlineData("sprk_documentdescription")]
    [InlineData("sprk_clientreference")]
    [InlineData("sprk_isemailarchive")]
    [InlineData("")]
    [InlineData(null)]
    public void APlainDataColumn_IsNeverRefused_EvenOnAnEmailDocument(string? column) =>
        EmailDocumentMappingTargets.Refuses(Document, column, isEmailDocument: true).Should().BeFalse("must not fire");

    [Theory]
    [InlineData("sprk_event", "sprk_matter")]
    [InlineData("sprk_communication", "sprk_relatedcommunication")]
    [InlineData("sprk_todo", "sprk_parentdocument")]
    [InlineData(null, "sprk_parentdocument")]
    public void AnotherTable_IsNeverRefused(string? table, string column) =>
        EmailDocumentMappingTargets.Refuses(table, column, isEmailDocument: true).Should().BeFalse("must not fire");

    [Theory]
    [MemberData(nameof(EmailDocumentMarkers))]
    public void EachMarker_MakesTheRowAnEmailDocument(string column, object value) =>
        EmailDocumentMappingTargets.IsEmailDocument(new Entity(Document) { [column] = value }).Should().BeTrue("must fire");

    [Fact]
    public void ARowWithNoMarkerSet_IsNotAnEmailDocument()
    {
        EmailDocumentMappingTargets.IsEmailDocument(new Entity(Document) { ["sprk_documentname"] = "Brief.docx" }).Should().BeFalse();
        EmailDocumentMappingTargets.IsEmailDocument(new Entity(Document)
        {
            ["sprk_isemailarchive"] = false,
            ["sprk_relatedcommunication"] = null,
            ["sprk_parentdocument"] = new EntityReference("sprk_document", Guid.Empty),
        }).Should().BeFalse("a false flag and unset links are not markers (must not fire)");
    }

    [Fact]
    public void AMarkerOfAnUnexpectedKind_CountsAsSet_FailClosed() =>
        EmailDocumentMappingTargets.IsEmailDocument(new Entity(Document) { ["sprk_isemailarchive"] = 1 }).Should().BeTrue();

    [Fact]
    public void TheWarning_NamesTheColumnAndTheCode_AndNoValue()
    {
        var warning = EmailDocumentMappingTargets.SkipWarning("sprk_matter");
        warning.Should().Contain("\"sprk_matter\"").And.Contain(EmailDocumentMappingTargets.ReasonCode);
    }

    // ── the batched app-only read the push asks ──────────────────────────────────────────────────────────────

    private static readonly Guid Plain = Guid.Parse("a0800000-0000-4000-8000-000000000001");
    private static readonly Guid Archive = Guid.Parse("a0800000-0000-4000-8000-000000000002");
    private static readonly Guid Missing = Guid.Parse("a0800000-0000-4000-8000-000000000003");

    [Fact]
    public async Task TheRead_ReturnsTheEmailDocuments_AndAnIdItDoesNotReturn_FailClosed()
    {
        var reads = new List<QueryExpression>();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => reads.Add(q))
            .ReturnsAsync(new EntityCollection([
                new Entity(Document, Plain) { ["sprk_isemailarchive"] = false },
                new Entity(Document, Archive) { ["sprk_isemailarchive"] = true },
            ]));

        var email = await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
            entities.Object, Document, [Plain, Archive, Missing], ["sprk_clientreference", "sprk_matter"], CancellationToken.None);

        email.Should().BeEquivalentTo([Archive, Missing]);
        var query = reads.Should().ContainSingle().Subject;
        query.EntityName.Should().Be(Document);
        query.ColumnSet.Columns.Should().BeEquivalentTo(EmailDocumentMappingTargets.MarkerColumns);
    }

    [Fact]
    public async Task TheRead_IsNotMade_WhenNoRuleTargetsAColumnRefusedOnAnEmailDocumentOnly()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);

        (await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
                entities.Object, Document, [Plain], ["sprk_clientreference", "sprk_parentdocument"], CancellationToken.None))
            .Should().BeEmpty();
        (await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
                entities.Object, "sprk_event", [Plain], ["sprk_matter"], CancellationToken.None))
            .Should().BeEmpty("another table is never read (must not fire)");
    }

    [Fact]
    public async Task WithNoReader_EveryChildIsAnEmailDocument_FailClosed() =>
        (await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
            null, Document, [Plain, Archive], ["sprk_relatedproject"], CancellationToken.None))
        .Should().BeEquivalentTo([Plain, Archive]);

    [Fact]
    public async Task ManyChildren_AreReadInChunks()
    {
        var ids = Enumerable.Range(1, EmailDocumentMappingTargets.IdsPerQuery + 1).Select(_ => Guid.NewGuid()).ToList();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection(
                q.Criteria.Conditions.Single().Values.Cast<Guid>().Select(id => new Entity(Document, id)).ToList()));

        var email = await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
            entities.Object, Document, ids, ["sprk_matter"], CancellationToken.None);

        email.Should().BeEmpty();
        entities.Verify(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // ── push selection: the two link columns are never selected (DI-053 refuses them first, by the app-only predicate) ─

    [Theory]
    [InlineData("sprk_relatedcommunication")]
    [InlineData("sprk_parentdocument")]
    public void PushSelection_NeverSelectsARuleOntoEitherLinkColumn_AndNamesIt(string column)
    {
        var rule = new FieldMappingRuleEntity
        {
            Id = Guid.NewGuid(),
            Name = column,
            SourceField = "sprk_source",
            TargetField = column,
            MappingType = CreateTimeFieldMapping.MappingTypeCopy,
            SyncMode = SyncMode.ManualRefresh,
        };
        var plain = new FieldMappingRuleEntity
        {
            Id = Guid.NewGuid(),
            Name = "plain",
            SourceField = "sprk_source",
            TargetField = "sprk_documentdescription",
            MappingType = CreateTimeFieldMapping.MappingTypeCopy,
            SyncMode = SyncMode.ManualRefresh,
        };

        var selected = PushRuleSelection.Select([rule, plain], Document, includeAssignedTo: false, (_, _) => false);

        selected.Rules.Should().Equal([plain]);
        selected.Warnings.Should().ContainSingle().Which.Should().Contain($"\"{column}\"");
    }
}
