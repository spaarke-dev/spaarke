using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Xunit;
using PushHost = Sprk.Bff.Api.Tests.Api.FieldMappings.FieldMappingPushAuthorizationContractTests.PushHost;

namespace Sprk.Bff.Api.Tests.Api.FieldMappings;

/// <summary>
/// field-mapping-server-write-path-r1 task 080 — a push (preview and apply, family mode) never writes a record lookup of an EMAIL
/// document child (<see cref="EmailDocumentMappingTargets"/>; each of the three markers, read app-only), skips only that child's
/// value, visibly (a skipped field result carrying the child) and names the column once in the warnings, while the same rule
/// still writes a document child that is not an email document, and the plain-data rule writes both.
/// </summary>
/// <remarks>The harness types every target column as text, so the rules here are text rules onto the lookup columns' names: the
/// refusal is decided by the target column and the row, never by the rule's type.</remarks>
public partial class FieldMappingPushFamilyContractTests
{
    private static readonly string[] EmailDocumentLinkTargets = ["sprk_matter", "sprk_relatedproject"];

    public static TheoryData<string, object> EmailDocumentMarkerValues() => new()
    {
        { "sprk_isemailarchive", true },
        { "sprk_relatedcommunication", new EntityReference("sprk_communication", Guid.Parse("08000000-0000-4000-8000-0000000000c0")) },
        { "sprk_parentdocument", new EntityReference("sprk_document", Guid.Parse("08000000-0000-4000-8000-0000000000d0")) },
    };

    /// <summary>A matter → document push of the ordinary column and both link columns; ChildA is the email document.</summary>
    private static async Task<World> DocumentFamilyAsync(string marker, object value, Guid[]? writable = null)
    {
        var world = await World.StartAsync(
            writable: writable ?? [ChildA, ChildB, ChildC], target: "sprk_document", targetSet: "sprk_documents",
            rules: [.. EmailDocumentLinkTargets.Select(t => PushHost.Rule(Column, 0, t, 0)), PushHost.Rule(Column, 0, Column, 0)],
            filingColumn: "sprk_matter");
        world.Dataverse.AttributeNames.UnionWith(EmailDocumentLinkTargets);
        var markers = new Dictionary<Guid, Entity>
        {
            [ChildA] = new Entity("sprk_document", ChildA) { [marker] = value },
            [ChildB] = new Entity("sprk_document", ChildB) { ["sprk_isemailarchive"] = false },
            [ChildC] = new Entity("sprk_document", ChildC) { ["sprk_isemailarchive"] = false },
        };
        world.Host.Entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_document" && q.ColumnSet.Columns.Contains("sprk_isemailarchive")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection(
                q.Criteria.Conditions.Single().Values.Cast<Guid>().Where(markers.ContainsKey).Select(id => markers[id]).ToList()));
        return world;
    }

    private static void ShouldNameEachLinkColumnOnce(JsonNode body)
    {
        var warnings = body["warnings"]!.AsArray().Select(w => w!.GetValue<string>()).ToList();
        foreach (var column in EmailDocumentLinkTargets)
        {
            warnings.Should().ContainSingle(w => w.Contains($"\"{column}\"") && w.Contains(EmailDocumentMappingTargets.ReasonCode),
                $"{column} is named once, by its column");
        }

        warnings.Should().NotContain(w => w.Contains("REF-166"), "a warning never carries a value");
    }

    /// <summary>Must fire: the email document's PATCH carries no record lookup; must not fire: the same rules write the other
    /// document, and the plain-data column is written to both. MUTATION: removing the per-child check leaves the safety net to
    /// strip the lookups from ChildA's payload, but drops its per-child skips (this test fails on them); removing both puts the
    /// lookups in ChildA's payload.</summary>
    [Theory]
    [MemberData(nameof(EmailDocumentMarkerValues))]
    public async Task Apply_AnEmailDocumentChild_GetsNoRecordLookupFromARule_TheOtherDocumentDoes(string marker, object value)
    {
        await using var world = await DocumentFamilyAsync(marker, value);

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_document",
            childIds = new[] { ChildA, ChildB },
        });

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var writes = world.Host.Writes.ToDictionary(w => w.Id, w => w.Payload);
        writes[ChildA].Should().BeEquivalentTo(new Dictionary<string, object?> { [Column] = "REF-166" },
            "an email document's record lookups follow its email (must fire); plain data is still pushed (must not fire)");
        writes[ChildB].Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            [Column] = "REF-166",
            ["sprk_matter"] = "REF-166",
            ["sprk_relatedproject"] = "REF-166",
        }, "a document that is not an email document is written as before (must not fire)");

        var body = JsonNode.Parse(text)!;
        body["updatedCount"]!.GetValue<int>().Should().Be(2);
        body["skippedRuleCount"]!.GetValue<int>().Should().Be(0, "no rule is skipped for every child");
        var skips = body["fieldResults"]!.AsArray()
            .Where(r => r!["status"]!.GetValue<string>() == "Skipped" && r["recordId"] is not null).ToList();
        skips.Select(r => (r!["recordId"]!.GetValue<string>(), r["targetField"]!.GetValue<string>()))
            .Should().BeEquivalentTo(EmailDocumentLinkTargets.Select(t => (ChildA.ToString("D"), t)), "each child's skip is visible");
        ShouldNameEachLinkColumnOnce(body);
    }

    /// <summary>A column no rule may write on any document is named by the apply too, and its reads stay out of it.</summary>
    [Fact]
    public async Task Apply_AColumnRefusedOnEveryDocument_IsNamedForAnOrdinaryDocument()
    {
        const string sourceType = "sprk_sourcetype";
        await using var world = await World.StartAsync(
            writable: [ChildA, ChildB, ChildC], target: "sprk_document", targetSet: "sprk_documents",
            rules: [PushHost.Rule(Column, 0, sourceType, 0), PushHost.Rule(Column, 0, Column, 0)], filingColumn: "sprk_matter");
        world.Dataverse.AttributeNames.Add(sourceType);

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_document",
            childIds = new[] { ChildB },
        });

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        world.Host.Writes.Single().Payload.Keys.Should().Equal(Column);
        JsonNode.Parse(text)!["warnings"]!.AsArray().Select(w => w!.GetValue<string>())
            .Should().ContainSingle(w => w == EmailDocumentMappingTargets.SkipWarning(sourceType));
    }

    /// <summary>Must fire: a preview lists no record-lookup change for the email document, and lists its skips instead; must not
    /// fire: the other document's lookup changes and both plain-data changes are listed. Nothing is written.</summary>
    [Theory]
    [MemberData(nameof(EmailDocumentMarkerValues))]
    public async Task Preview_AnEmailDocumentChild_ListsNoRecordLookupChange_TheOtherDocumentDoes(string marker, object value)
    {
        await using var world = await DocumentFamilyAsync(marker, value);
        world.Dataverse.Current[ChildA] = "OLD";
        world.Dataverse.Current[ChildB] = "OLD";

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_document",
            preview = true,
            childIds = new[] { ChildA, ChildB },
        });

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var body = JsonNode.Parse(text)!;
        var changes = body["changes"]!.AsArray()
            .Select(c => (c!["recordId"]!.GetValue<string>(), c["column"]!.GetValue<string>())).ToList();
        changes.Should().NotContain(c => c.Item1 == ChildA.ToString("D") && EmailDocumentLinkTargets.Contains(c.Item2), "must fire");
        changes.Should().Contain((ChildA.ToString("D"), Column), "plain data is still previewed (must not fire)");
        foreach (var column in EmailDocumentLinkTargets)
            changes.Should().Contain((ChildB.ToString("D"), column), "a non-email document is previewed as before (must not fire)");
        body["fieldResults"]!.AsArray()
            .Select(r => (r!["recordId"]!.GetValue<string>(), r["targetField"]!.GetValue<string>()))
            .Should().BeEquivalentTo(EmailDocumentLinkTargets.Select(t => (ChildA.ToString("D"), t)));
        ShouldNameEachLinkColumnOnce(body);
        world.Host.Writes.Should().BeEmpty("a preview writes nothing");
    }

    /// <summary>Fail closed: when the marker read faults, the push fails before any child is written.</summary>
    [Fact]
    public async Task Apply_WhenTheMarkerReadFaults_WritesNothing()
    {
        await using var world = await DocumentFamilyAsync("sprk_isemailarchive", true);
        world.Host.Entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_document" && q.ColumnSet.Columns.Contains("sprk_isemailarchive")),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("marker read failed"));

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_document",
            childIds = new[] { ChildA, ChildB },
        });

        response.IsSuccessStatusCode.Should().BeFalse(await response.Content.ReadAsStringAsync());
        world.Host.Writes.Should().BeEmpty("nothing is written when the email documents cannot be told apart");
    }

    private static IEnumerable<Guid> MarkerReadIds(World world) =>
        world.Host.Entities.Invocations
            .Where(i => i.Method.Name == "RetrieveMultipleAsync" && i.Arguments[0] is QueryExpression q
                        && q.EntityName == "sprk_document" && q.ColumnSet.Columns.Contains("sprk_isemailarchive"))
            .SelectMany(i => ((QueryExpression)i.Arguments[0]).Criteria.Conditions.Single().Values.Cast<Guid>());

    /// <summary>UAC-r2 condition 1: on the apply and the preview, a child the caller may not write is never in the app-only
    /// marker read.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AChildTheCallerMayNotWrite_IsNeverInTheMarkerRead(bool preview)
    {
        await using var world = await DocumentFamilyAsync("sprk_isemailarchive", true, writable: [ChildA, ChildC]);

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_document",
            preview,
            childIds = new[] { ChildA, ChildB },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var read = MarkerReadIds(world).ToList();
        read.Should().Contain(ChildA, "the writable child is read");
        read.Should().NotContain(ChildB, "a child the caller may not write is never read app-only");
    }

    /// <summary>UAC-r2 F1: on the apply, a child the caller may not write fails before any rule with the honest code, as the
    /// preview counts it: not skipped, no per-field result, no email-document warning; the writable child is still written.
    /// Only lookup rules, so without the check every rule would be refused for it and it would read as "skipped".</summary>
    [Fact]
    public async Task Apply_AChildTheCallerMayNotWrite_Fails_AsNotWritable_NotAsAnEmailDocumentSkip()
    {
        await using var world = await World.StartAsync(
            writable: [ChildA], target: "sprk_document", targetSet: "sprk_documents",
            rules: [.. EmailDocumentLinkTargets.Select(t => PushHost.Rule(Column, 0, t, 0))],
            filingColumn: "sprk_matter");
        world.Dataverse.AttributeNames.UnionWith(EmailDocumentLinkTargets);
        world.Host.Entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_document" && q.ColumnSet.Columns.Contains("sprk_isemailarchive")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection(
                q.Criteria.Conditions.Single().Values.Cast<Guid>()
                    .Select(id => new Entity("sprk_document", id) { ["sprk_isemailarchive"] = false }).ToList()));

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_document",
            childIds = new[] { ChildA, ChildB },
        });

        var text = await response.Content.ReadAsStringAsync();
        var body = JsonNode.Parse(text)!;
        body["failedCount"]!.GetValue<int>().Should().Be(1, text);
        body["skippedCount"]!.GetValue<int>().Should().Be(0, "a child the caller may not write is not a skip");
        body["updatedCount"]!.GetValue<int>().Should().Be(1, "the writable child is written");
        var error = body["errors"]!.AsArray().Should().ContainSingle().Subject!;
        error["recordId"]!.GetValue<string>().Should().Be(ChildB.ToString("D"));
        error["reasonCode"]!.GetValue<string>().Should().Be(Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints.ChildNotWritableCode);
        body["fieldResults"]!.AsArray().Should().NotContain(r => r!["recordId"] != null
            && r["recordId"]!.GetValue<string>() == ChildB.ToString("D"), "nothing about it is reported but the refusal");
        text.Should().NotContain(EmailDocumentMappingTargets.ReasonCode, "no email-document skip or warning (the read was not of it)");
        world.Host.Writes.Select(w => w.Id).Should().NotContain(ChildB);
    }

    /// <summary>UAC-r2 condition 2: neither response carries a marker value. Every id in the body is one the caller sent (the
    /// source and the children); the communication and parent-document ids never appear, nor does an archive flag.</summary>
    [Theory]
    [InlineData("sprk_relatedcommunication", false)]
    [InlineData("sprk_relatedcommunication", true)]
    [InlineData("sprk_parentdocument", false)]
    [InlineData("sprk_parentdocument", true)]
    public async Task TheResponse_CarriesNoMarkerValue(string marker, bool preview)
    {
        var markerId = Guid.Parse(marker == "sprk_parentdocument"
            ? "08000000-0000-4000-8000-0000000000d0"
            : "08000000-0000-4000-8000-0000000000c0");
        await using var world = await DocumentFamilyAsync(marker, new EntityReference(
            marker == "sprk_parentdocument" ? "sprk_document" : "sprk_communication", markerId));

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_document",
            preview,
            childIds = new[] { ChildA, ChildB },
        });

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        text.Should().Contain(EmailDocumentMappingTargets.ReasonCode, "the skip is reported");
        var ids = System.Text.RegularExpressions.Regex.Matches(
                text, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")
            .Select(m => Guid.Parse(m.Value))
            .ToHashSet();
        ids.Should().NotContain(markerId, "a marker value never leaves the server");
        ids.Should().BeSubsetOf(new[] { MatterId, ChildA, ChildB }, "only ids the caller sent");
        text.Should().NotContain("isemailarchive", "no marker column or value is reported");
    }

    /// <summary>Must not fire: a push onto another table never reads the document markers.</summary>
    [Fact]
    public async Task Apply_OntoAnotherTable_NeverReadsTheDocumentMarkers()
    {
        await using var world = await World.StartAsync(
            writable: [ChildA], rules: [PushHost.Rule(Column, 0, "sprk_relatedproject", 0), PushHost.Rule(Column, 0, Column, 0)]);

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_event",
            childIds = new[] { ChildA },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        world.Host.Entities.Verify(e => e.RetrieveMultipleAsync(
            It.Is<QueryExpression>(q => q.ColumnSet.Columns.Contains("sprk_isemailarchive")), It.IsAny<CancellationToken>()), Times.Never);
    }
}
