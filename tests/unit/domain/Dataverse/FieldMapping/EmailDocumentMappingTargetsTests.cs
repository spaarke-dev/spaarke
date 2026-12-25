using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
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
    [InlineData("sprk_sourcetype")] // uac-r2 review A2 (2026-12-15)
    [InlineData(" SPRK_SourceType ")]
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

    /// <summary>The source type is refused on every document, so its warning does not talk about email links; a link column's does.</summary>
    [Theory]
    [InlineData("sprk_sourcetype")]
    [InlineData(" SPRK_SourceType ")]
    public void TheSourceTypeWarning_SaysAMappingCannotSetIt_NotAnEmailLink(string column)
    {
        var warning = EmailDocumentMappingTargets.SkipWarning(column);
        warning.Should().Contain("can't set a document's source type").And.Contain(EmailDocumentMappingTargets.ReasonCode);
        warning.Should().NotContain("email document", "an ordinary document's skip must not read as an email-document skip");
        EmailDocumentMappingTargets.SkipWarning("sprk_parentdocument").Should().Contain("record links follow its email", "must not fire: a link column keeps its wording");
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
            entities.Object, Document, [Plain, Archive, Missing], ["sprk_clientreference", "sprk_matter"], AllWritable, CancellationToken.None);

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
                entities.Object, Document, [Plain], ["sprk_clientreference", "sprk_parentdocument"], AllWritable, CancellationToken.None))
            .Should().BeEmpty();
        (await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
                entities.Object, "sprk_event", [Plain], ["sprk_matter"], AllWritable, CancellationToken.None))
            .Should().BeEmpty("another table is never read (must not fire)");
    }

    [Fact]
    public async Task WithNoReader_EveryChildIsAnEmailDocument_FailClosed() =>
        (await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
            null, Document, [Plain, Archive], ["sprk_relatedproject"], AllWritable, CancellationToken.None))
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
            entities.Object, Document, ids, ["sprk_matter"], AllWritable, CancellationToken.None);

        email.Should().BeEmpty();
        entities.Verify(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    private static Task<IReadOnlyCollection<Guid>> AllWritable(IReadOnlyList<Guid> ids, CancellationToken _) =>
        Task.FromResult<IReadOnlyCollection<Guid>>(ids);

    /// <summary>UAC-r2 condition 4: each query selects exactly the three marker columns and names at most 50 ids.</summary>
    [Fact]
    public async Task EachQuery_SelectsExactlyTheThreeMarkers_AndNamesAtMostFiftyIds()
    {
        var ids = Enumerable.Range(1, 2 * EmailDocumentMappingTargets.IdsPerQuery + 3).Select(_ => Guid.NewGuid()).ToList();
        var reads = new List<QueryExpression>();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => reads.Add(q))
            .ReturnsAsync(new EntityCollection());

        await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
            entities.Object, Document, ids, ["sprk_matter"], AllWritable, CancellationToken.None);

        EmailDocumentMappingTargets.IdsPerQuery.Should().Be(50);
        reads.Should().HaveCount(3);
        foreach (var q in reads)
        {
            q.EntityName.Should().Be(Document);
            q.ColumnSet.AllColumns.Should().BeFalse();
            q.ColumnSet.Columns.Should().BeEquivalentTo(["sprk_isemailarchive", "sprk_relatedcommunication", "sprk_parentdocument"]);
            q.Criteria.Conditions.Should().ContainSingle().Which.Values.Should().HaveCountLessThanOrEqualTo(50);
        }

        reads.SelectMany(q => q.Criteria.Conditions.Single().Values.Cast<Guid>()).Should().BeEquivalentTo(ids);
    }

    /// <summary>UAC-r2 condition 1: a child the caller may not write is never read, and counts as an email document whatever its
    /// markers (so the answer about it never depends on them).</summary>
    [Fact]
    public async Task AChildTheCallerMayNotWrite_IsNeverRead_AndCountsAsAnEmailDocument()
    {
        var reads = new List<QueryExpression>();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => reads.Add(q))
            .ReturnsAsync(new EntityCollection([new Entity(Document, Plain) { ["sprk_isemailarchive"] = false }]));

        var email = await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
            entities.Object, Document, [Plain, Missing], ["sprk_matter"],
            (_, _) => Task.FromResult<IReadOnlyCollection<Guid>>([Plain]), CancellationToken.None);

        email.Should().BeEquivalentTo([Missing]);
        reads.SelectMany(q => q.Criteria.Conditions.Single().Values.Cast<Guid>()).Should().BeEquivalentTo([Plain]);
    }

    /// <summary>When the caller may write none of the children, nothing is read and every child counts as an email document.</summary>
    [Fact]
    public async Task WhenTheCallerMayWriteNoChild_NothingIsRead()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);

        var email = await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
            entities.Object, Document, [Plain, Archive], ["sprk_matter"],
            (_, _) => Task.FromResult<IReadOnlyCollection<Guid>>([]), CancellationToken.None);

        email.Should().BeEquivalentTo([Plain, Archive]);
    }

    /// <summary>UAC-r2 condition 5: the app-only marker read stays a refusal input of the push. Its only callers are the push
    /// apply and the push preview; a new caller must be reviewed for access (and added here) first.</summary>
    [Fact]
    public void TheMarkerRead_HasOnlyThePushCallers()
    {
        var root = RepoRoot();
        var src = Path.Combine(root, "src");
        var callers = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            // Any reference: a call (with or without a space before the parenthesis), a method group, a nameof.
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"\bEmailDocumentsAmongAsync\b"))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        callers.Should().Equal(
            "src/server/api/Sprk.Bff.Api/Api/FieldMappings/FieldMappingEndpoints.cs",
            "src/server/api/Sprk.Bff.Api/Api/FieldMappings/FieldMappingPushFamily.cs",
            "src/server/api/Sprk.Bff.Api/Services/Dataverse/FieldMapping/EmailDocumentMappingTargets.cs");
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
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

        var selected = PushRuleSelection.Select([rule, plain], "sprk_matter", Document, includeAssignedTo: false, (_, _) => false);

        selected.Rules.Should().Equal([plain]);
        selected.Warnings.Should().ContainSingle().Which.Should().Contain($"\"{column}\"");
    }
}
