// -----------------------------------------------------------------------------
// ExternalRecordDocumentsGridConfigurationTests.cs
//
// #3426 (D-51): the external record Documents row (sprk_gridconfiguration 286be8b4-f96f-4d5a-b1d5-82fd83ca9693) from
// config/external-record-documents.gridconfiguration.json, seeded by H12b (scope "external-record-documents") and checked by
// H13 step 7g. The worklist row's tests (WorklistGridConfigurationTests) cover the shared machinery; this file covers what is
// specific to this row:
//
//   - ExternalRecordDocumentsGridConfiguration: the embedded file lints clean (must-not-fire) and EVERY rule of the script's
//     Test-Definition fires on a definition that breaks it (must-fire); CompactJson is the compact configJson member ONLY (not
//     the wrapper); the compare ignores formatting but not content.
//   - DataverseWebApiFixedGridConfigSeeder with this definition: absent -> POST with the fixed id and only configJson in
//     sprk_configjson; drift -> PATCH; equal -> no write; inactive -> Failed, no write; read-back mismatch -> Failed; lint
//     failure -> Failed with no HTTP call.
//   - GridConfigurationRowVerifier with this definition: Passed / Failed (absent, inactive, drift) / Inconclusive.
//
// ADR-038: a real HttpClient over a hand-rolled HttpMessageHandler (WorklistGridConfigurationTests.FakeDataverse), a fake TokenCredential.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class ExternalRecordDocumentsGridConfigurationTests
{
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";
    private const string Empty = "{\"value\":[]}";
    private static readonly string RowIdText = ExternalRecordDocumentsGridConfiguration.FixedRowId.ToString("D");

    // ======================= definition: identity and content =======================

    [Fact]
    public void Identity_IsTheFixedRowTheBffAndTheScriptName()
    {
        var definition = ExternalRecordDocumentsGridConfiguration.Embedded;

        definition.RowId.Should().Be(Guid.Parse("286be8b4-f96f-4d5a-b1d5-82fd83ca9693"));
        definition.RowName.Should().Be("External record documents");
        definition.RowEntity.Should().Be("sprk_document");
        definition.Label.Should().Be("external record documents");
        definition.SourceFile.Should().Be("config/external-record-documents.gridconfiguration.json");
        definition.ApplyScript.Should().Be("scripts/Apply-ExternalRecordDocumentsGridConfiguration.ps1");
        AppConfigSeedScopes.ExternalRecordDocuments.Should().Be("external-record-documents");
    }

    [Fact]
    public void EmbeddedDefinition_LintsClean_AndFitsTheColumn()
    {
        var definition = ExternalRecordDocumentsGridConfiguration.Embedded;

        definition.Problems.Should().BeEmpty("config/external-record-documents.gridconfiguration.json is what H12b writes to every stamp");
        definition.CompactJson.Length.Should().BeInRange(1, FixedGridConfigurationDefinition.MaxConfigJson);
        definition.CompactJson.Should().NotContain("\n");
    }

    [Fact]
    public void CompactJson_IsTheConfigJsonMemberOnly_NotTheWrapper()
    {
        var wrapper = Wrapper();
        var compact = JsonNode.Parse(ExternalRecordDocumentsGridConfiguration.Embedded.CompactJson)!.AsObject();

        compact.Select(p => p.Key).Should().Equal(wrapper["configJson"]!.AsObject().Select(p => p.Key), "the row holds configJson, member for member");
        foreach (var wrapperOnly in new[] { "_definition", "kind", "id", "name", "entity", "description", "configJson" })
        {
            compact.ContainsKey(wrapperOnly).Should().BeFalse($"'{wrapperOnly}' belongs to the wrapper and must never reach sprk_configjson");
        }

        compact["_version"]!.GetValue<string>().Should().Be("1.0");
        compact["source"]!["type"]!.GetValue<string>().Should().Be("inline");
    }

    [Fact]
    public void EmbeddedResource_IsTheRepoFile()
    {
        var repoFile = Path.Combine(RepoRoot(), "config", "external-record-documents.gridconfiguration.json");

        ExternalRecordDocumentsGridConfiguration.FromJson(File.ReadAllText(repoFile)).CompactJson
            .Should().Be(ExternalRecordDocumentsGridConfiguration.Embedded.CompactJson, "the csproj embeds the repo file, not a copy");
    }

    // ======================= definition: lint (one case per rule of the script's Test-Definition) =======================

    public static TheoryData<string, string> MustFireCases() => new()
    {
        { "definition", "definition must have _definition 1.0 and kind datagrid" },
        { "kind", "definition must have _definition 1.0 and kind datagrid" },
        { "id", "id must be 286be8b4-f96f-4d5a-b1d5-82fd83ca9693" },
        { "name", "name must be 'External record documents'" },
        { "entity", "entity must be sprk_document" },
        { "missingConfig", "configJson is missing" },
        { "configNotAnObject", "configJson must be a JSON object" },
        { "version", "configJson._version must be 1.0" },
        { "size", "sprk_configjson holds 20000" },
        { "sourceTypeWrong", "source.type must be inline" },
        { "sourceTypeMissing", "source.type must be inline" },
        { "missingFetch", "source.fetchXml is missing" },
        { "blankFetch", "source.fetchXml is missing" },
        { "malformedFetch", "source.fetchXml is not well-formed XML" },
        { "fetchWrongEntity", "the FetchXML must be on sprk_document" },
        { "selectsGraphDriveId", "the FetchXML selects sprk_graphdriveid, which the external documents read refuses" },
        { "selectsGraphDriveIdUpperCase", "the FetchXML selects SPRK_GRAPHDRIVEID, which the external documents read refuses" },
        { "orderForbiddenUpperCase", "the FetchXML uses SPRK_FILEPATH in a condition or order" },
        { "selectsGraphItemId", "the FetchXML selects sprk_graphitemid, which the external documents read refuses" },
        { "selectsFilePath", "the FetchXML selects sprk_filepath, which the external documents read refuses" },
        { "selectsSummary", "the FetchXML selects sprk_summary, which the external documents read refuses" },
        { "orderForbidden", "the FetchXML uses sprk_filepath in a condition or order" },
        { "conditionForbidden", "the FetchXML uses sprk_graphitemid in a condition or order" },
        { "nestedConditionForbidden", "the FetchXML uses sprk_summary in a condition or order" },
        { "missingLayout", "source.layoutXml is missing" },
        { "malformedLayout", "source.layoutXml is not well-formed XML" },
        { "cellOrder", "layout cells must be exactly: sprk_documentname, sprk_documenttype, createdon, sprk_summary (in that order)" },
        { "extraCell", "layout cells must be exactly" },
        { "missingCell", "layout cells must be exactly" },
        { "labelWrong", "columns.sprk_documentname.label must be 'Name'" },
        { "labelMissing", "columns.sprk_summary.label must be 'AI Summary'" },
        { "labelDateWrong", "columns.createdon.label must be 'Date Added'" },
        { "labelTypeWrong", "columns.sprk_documenttype.label must be 'Type'" },
        { "cellNotSelected", "layout column createdon is not selected in the FetchXML" },
        { "truncateFalse", "display.truncateWithTooltip must be true" },
        { "truncateString", "display.truncateWithTooltip must be true" },
        { "truncateMissing", "display.truncateWithTooltip must be true" },
    };

    [Theory]
    [MemberData(nameof(MustFireCases))]
    public void Lint_FiresOnEachBrokenRule(string mutation, string expectedProblem)
    {
        var root = Wrapper();
        var config = root["configJson"]!.AsObject();
        var source = config["source"]!.AsObject();
        switch (mutation)
        {
            case "definition": root["_definition"] = "2.0"; break;
            case "kind": root["kind"] = "worklist"; break;
            case "id": root["id"] = "00000000-0000-4000-8000-000000000001"; break;
            case "name": root["name"] = "Documents"; break;
            case "entity": root["entity"] = "sprk_event"; break;
            case "missingConfig": root.Remove("configJson"); break;
            case "configNotAnObject": root["configJson"] = "not an object"; break;
            case "version": config["_version"] = "2.0"; break;
            case "size": config["display"]!["emptyStateMessage"] = new string('x', FixedGridConfigurationDefinition.MaxConfigJson + 1); break;
            case "sourceTypeWrong": source["type"] = "fetchxml"; break;
            case "sourceTypeMissing": source.Remove("type"); break;
            case "missingFetch": source.Remove("fetchXml"); break;
            case "blankFetch": source["fetchXml"] = "   "; break;
            case "malformedFetch": source["fetchXml"] = "<fetch><entity name='sprk_document'>"; break;
            case "fetchWrongEntity": EditFetch(source, f => f.Replace("<entity name='sprk_document'>", "<entity name='sprk_event'>", StringComparison.Ordinal)); break;
            case "selectsGraphDriveId": EditFetch(source, f => AddAttribute(f, "sprk_graphdriveid")); break;
            // The script's -contains ignores case, so the port must too.
            case "selectsGraphDriveIdUpperCase": EditFetch(source, f => AddAttribute(f, "SPRK_GRAPHDRIVEID")); break;
            case "orderForbiddenUpperCase": EditFetch(source, f => f.Replace("</entity>", "<order attribute='SPRK_FILEPATH' /></entity>", StringComparison.Ordinal)); break;
            case "selectsGraphItemId": EditFetch(source, f => AddAttribute(f, "sprk_graphitemid")); break;
            case "selectsFilePath": EditFetch(source, f => AddAttribute(f, "sprk_filepath")); break;
            case "selectsSummary": EditFetch(source, f => AddAttribute(f, "sprk_summary")); break;
            case "orderForbidden": EditFetch(source, f => f.Replace("</entity>", "<order attribute='sprk_filepath' /></entity>", StringComparison.Ordinal)); break;
            case "conditionForbidden":
                EditFetch(source, f => f.Replace("</entity>", "<filter><condition attribute='sprk_graphitemid' operator='not-null' /></filter></entity>", StringComparison.Ordinal));
                break;
            case "nestedConditionForbidden":
                EditFetch(source, f => f.Replace("</entity>", "<link-entity name='sprk_matter' from='sprk_matterid' to='sprk_matter'><filter><condition attribute='sprk_summary' operator='not-null' /></filter></link-entity></entity>", StringComparison.Ordinal));
                break;
            case "missingLayout": source.Remove("layoutXml"); break;
            case "malformedLayout": source["layoutXml"] = "<grid><row>"; break;
            case "cellOrder": EditLayout(source, l => l.Replace("sprk_documenttype", "TMP", StringComparison.Ordinal).Replace("createdon", "sprk_documenttype", StringComparison.Ordinal).Replace("TMP", "createdon", StringComparison.Ordinal)); break;
            case "extraCell": EditLayout(source, l => l.Replace("</row>", "<cell name=\"sprk_matter\" width=\"100\" /></row>", StringComparison.Ordinal)); break;
            case "missingCell": EditLayout(source, l => l.Replace("<cell name=\"createdon\" width=\"140\" />", string.Empty, StringComparison.Ordinal)); break;
            case "labelWrong": config["columns"]!["sprk_documentname"]!["label"] = "Title"; break;
            case "labelMissing": config["columns"]!["sprk_summary"]!.AsObject().Remove("label"); break;
            case "labelDateWrong": config["columns"]!["createdon"]!["label"] = "Created"; break;
            case "labelTypeWrong": config["columns"]!["sprk_documenttype"]!["label"] = "Kind"; break;
            case "cellNotSelected": EditFetch(source, f => f.Replace("<attribute name='createdon' />", string.Empty, StringComparison.Ordinal)); break;
            case "truncateFalse": config["display"]!["truncateWithTooltip"] = false; break;
            case "truncateString": config["display"]!["truncateWithTooltip"] = "true"; break;
            case "truncateMissing": config["display"]!.AsObject().Remove("truncateWithTooltip"); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation), mutation, null);
        }

        ExternalRecordDocumentsGridConfiguration.FromJson(root.ToJsonString()).Problems.Should().Contain(p => p.Contains(expectedProblem));
    }

    [Fact]
    public void Lint_DoesNotFireOnAnAllowedOrderOrCondition()
    {
        var root = Wrapper();
        EditFetch(root["configJson"]!["source"]!.AsObject(), f => f.Replace(
            "</entity>", "<filter><condition attribute='statecode' operator='eq' value='0' /></filter></entity>", StringComparison.Ordinal));

        ExternalRecordDocumentsGridConfiguration.FromJson(root.ToJsonString()).Problems.Should().BeEmpty();
    }

    [Fact]
    public void Lint_TheLengthRuleCountsConfigJsonOnly_NotTheWrapperDescription()
    {
        var root = Wrapper();
        root["description"] = new string('x', FixedGridConfigurationDefinition.MaxConfigJson + 1);

        ExternalRecordDocumentsGridConfiguration.FromJson(root.ToJsonString()).Problems.Should().BeEmpty("only configJson is written to sprk_configjson");
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    public void FromJson_NeverThrows_AnUnreadableDefinitionIsALintProblem(string json)
    {
        var definition = ExternalRecordDocumentsGridConfiguration.FromJson(json);

        definition.Problems.Should().ContainSingle();
        definition.CompactJson.Should().BeEmpty();
    }

    // ======================= definition: compare =======================

    [Fact]
    public void Matches_IgnoresFormattingAndEscaping()
    {
        var definition = ExternalRecordDocumentsGridConfiguration.Embedded;
        var pretty = Wrapper()["configJson"]!.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var escaped = definition.CompactJson.Replace("<", "\\u003c", StringComparison.Ordinal).Replace("'", "\\u0027", StringComparison.Ordinal);

        definition.Matches(Row(configJson: pretty)).Should().BeTrue();
        definition.Matches(Row(configJson: escaped)).Should().BeTrue("Windows PowerShell's ConvertTo-Json writes these escapes");
        definition.Classify(Row()).Should().Be(GridConfigurationRowState.InSync);
    }

    [Fact]
    public void Matches_FailsOnNameEntityOrContentDrift_AndOnTheWholeWrapper()
    {
        var definition = ExternalRecordDocumentsGridConfiguration.Embedded;
        var changed = Wrapper()["configJson"]!.AsObject();
        changed["behavior"]!["pageSize"] = 10;

        definition.Matches(Row(name: "Documents")).Should().BeFalse();
        definition.Matches(Row(entity: "sprk_event")).Should().BeFalse();
        definition.Matches(Row(configJson: changed.ToJsonString())).Should().BeFalse();
        definition.Matches(Row(configJson: Wrapper().ToJsonString())).Should().BeFalse("the row holds configJson, never the wrapper");
        definition.Matches(Row(configJson: "{not json")).Should().BeFalse();
        definition.Matches(Row(configJson: null)).Should().BeFalse();
        definition.Classify(Row(name: "x")).Should().Be(GridConfigurationRowState.Drift);
    }

    [Fact]
    public void Classify_ReportsInactiveEvenWhenTheContentMatches()
        => ExternalRecordDocumentsGridConfiguration.Embedded.Classify(Row(stateCode: 1)).Should().Be(GridConfigurationRowState.Inactive);

    // ======================= H12b seeder (scope external-record-documents) =======================

    [Fact]
    public async Task Seeder_RowAbsent_PostsTheFixedId_WithOnlyConfigJsonInSprkConfigJson_ThenReadsBack()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(Empty));
        fake.Gets.Enqueue(Ok(RowJson()));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Be($"external record documents seed OK: row {RowIdText} created; read-back equals the definition.");
        fake.Requests.Select(r => r.Method).Should().Equal(HttpMethod.Get, HttpMethod.Post, HttpMethod.Get);
        var post = fake.Requests[1];
        post.Uri.AbsolutePath.Should().Be("/api/data/v9.2/sprk_gridconfigurations");
        using var body = JsonDocument.Parse(post.Body!);
        body.RootElement.GetProperty("sprk_gridconfigurationid").GetString().Should().Be(RowIdText);
        body.RootElement.GetProperty("sprk_name").GetString().Should().Be("External record documents");
        body.RootElement.GetProperty("sprk_entitylogicalname").GetString().Should().Be("sprk_document");
        var stored = body.RootElement.GetProperty("sprk_configjson").GetString()!;
        stored.Should().Be(ExternalRecordDocumentsGridConfiguration.Embedded.CompactJson);
        var storedNode = JsonNode.Parse(stored)!.AsObject();
        storedNode.ContainsKey("_definition").Should().BeFalse("the wrapper is not the row's content");
        storedNode.ContainsKey("configJson").Should().BeFalse();
        storedNode["_version"]!.GetValue<string>().Should().Be("1.0");
        fake.Requests[0].Uri.Query.Should().Contain(RowIdText);
        fake.Requests.Should().OnlyContain(r => r.Authorization == "Bearer fake-token");
    }

    [Fact]
    public async Task Seeder_RowInSync_WritesNothing()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson()));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok);
        result.Diagnostic.Should().Contain("unchanged");
        fake.Requests.Should().ContainSingle().Which.Method.Should().Be(HttpMethod.Get);
    }

    [Fact]
    public async Task Seeder_RowDrifts_PatchesNameEntityAndConfig_ThenReadsBack()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson(configJson: "{\"_version\":\"0.9\"}")));
        fake.Gets.Enqueue(Ok(RowJson()));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("updated");
        fake.Requests.Select(r => r.Method).Should().Equal(HttpMethod.Get, HttpMethod.Patch, HttpMethod.Get);
        var patch = fake.Requests[1];
        patch.Uri.AbsolutePath.Should().Be($"/api/data/v9.2/sprk_gridconfigurations({RowIdText})");
        using var body = JsonDocument.Parse(patch.Body!);
        body.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("sprk_name", "sprk_entitylogicalname", "sprk_configjson");
        body.RootElement.GetProperty("sprk_configjson").GetString().Should().Be(ExternalRecordDocumentsGridConfiguration.Embedded.CompactJson);
    }

    [Fact]
    public async Task Seeder_RowInactive_FailsWithoutWriting()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson(stateCode: 1)));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("external record documents seed FAILED").And.Contain("INACTIVE").And.Contain("Nothing was written");
        fake.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Seeder_ReadBackDoesNotMatch_Fails()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(Empty));
        fake.Gets.Enqueue(Ok(RowJson(configJson: "{}")));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("read-back does not match").And.Contain("Drift");
    }

    [Fact]
    public async Task Seeder_DefinitionFailsLint_CallsNeitherTheCredentialNorDataverse()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        var root = Wrapper();
        root["kind"] = "worklist";
        var seeder = BuildSeeder(fake, out var credential, definition: () => ExternalRecordDocumentsGridConfiguration.FromJson(root.ToJsonString()));

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("config/external-record-documents.gridconfiguration.json failed its lint").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
        credential.Calls.Should().Be(0);
    }

    [Fact]
    public void Seeder_ScopeName_IsTheDocumentsScope()
        => BuildSeeder(new WorklistGridConfigurationTests.FakeDataverse(), out _).ScopeName.Should().Be(AppConfigSeedScopes.ExternalRecordDocuments);

    // ======================= H13 verifier (step 7g) =======================

    [Fact]
    public async Task Verifier_RowInSync_Passes_AndNeverWrites()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson()));

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), Documents, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Passed>().Which.Summary.Should().Be($"external record documents row {RowIdText} IN SYNC");
        fake.Requests.Should().ContainSingle().Which.Method.Should().Be(HttpMethod.Get);
        fake.Requests[0].Uri.Query.Should().Contain(RowIdText, "the read targets this row, not the worklist's");
    }

    public static TheoryData<string, string> VerifierFailedCases() => new()
    {
        { Empty, "ABSENT, so every external record's Documents section shows a load error" },
        { RowJson(stateCode: 1), "INACTIVE (statecode 1); the external grid read does not filter on state" },
        { RowJson(configJson: "{}"), "DRIFTS from config/external-record-documents.gridconfiguration.json" },
        { RowJson(entity: "sprk_event"), "DRIFTS" },
    };

    [Theory]
    [MemberData(nameof(VerifierFailedCases))]
    public async Task Verifier_RowAbsentInactiveOrDrifting_Fails(string response, string expected)
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(response));

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), Documents, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Failed>().Which.Problem.Should().Contain($"the external record documents row {RowIdText}").And.Contain(expected);
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task Verifier_ReadFails_IsInconclusive()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("busy") });

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), Documents, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("503");
    }

    [Fact]
    public async Task Verifier_DefinitionFailsLint_IsInconclusive_NotAFalsePass()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson()));

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), () => ExternalRecordDocumentsGridConfiguration.FromJson("[]"), CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("config/external-record-documents.gridconfiguration.json fails its lint");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Verifier_TokenFails_IsInconclusive_WithoutCallingDataverse()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();

        var outcome = await BuildVerifier(fake, throwingCredential: true).VerifyAsync(Request(), Documents, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>();
        fake.Requests.Should().BeEmpty();
    }

    // ======================= helpers =======================

    private static FixedGridConfigurationDefinition Documents() => ExternalRecordDocumentsGridConfiguration.Embedded;

    private static JsonObject Wrapper() => JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "config", "external-record-documents.gridconfiguration.json")))!.AsObject();

    private static void EditFetch(JsonObject source, Func<string, string> change) => source["fetchXml"] = change(source["fetchXml"]!.GetValue<string>());

    private static void EditLayout(JsonObject source, Func<string, string> change) => source["layoutXml"] = change(source["layoutXml"]!.GetValue<string>());

    private static string AddAttribute(string fetchXml, string attribute)
        => fetchXml.Replace("<entity name='sprk_document'>", $"<entity name='sprk_document'><attribute name='{attribute}' />", StringComparison.Ordinal);

    private static GridConfigurationRow Row(
        string? name = "External record documents", string? entity = "sprk_document", string? configJson = "", int stateCode = 0)
        => new(name, entity, configJson == string.Empty ? ExternalRecordDocumentsGridConfiguration.Embedded.CompactJson : configJson, stateCode);

    private static string RowJson(
        string name = "External record documents", string entity = "sprk_document", string? configJson = null, int stateCode = 0)
        => JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["value"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["sprk_gridconfigurationid"] = ExternalRecordDocumentsGridConfiguration.FixedRowId.ToString("D"),
                    ["sprk_name"] = name,
                    ["sprk_entitylogicalname"] = entity,
                    ["sprk_configjson"] = configJson ?? ExternalRecordDocumentsGridConfiguration.Embedded.CompactJson,
                    ["statecode"] = stateCode,
                },
            },
        });

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static AppConfigSeedInput Input() => new("acme", TenantId, EnvUrl);

    private static GridConfigurationRowRequest Request() => new("acme", "run-1", TenantId, EnvUrl);

    private static DataverseWebApiFixedGridConfigSeeder BuildSeeder(
        WorklistGridConfigurationTests.FakeDataverse fake,
        out WorklistGridConfigurationTests.FakeCredential credential,
        bool throwingCredential = false,
        Func<FixedGridConfigurationDefinition>? definition = null)
    {
        var created = new WorklistGridConfigurationTests.FakeCredential(throwingCredential);
        credential = created;
        return new DataverseWebApiFixedGridConfigSeeder(
            AppConfigSeedScopes.ExternalRecordDocuments, definition ?? Documents,
            new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), NullLogger<DataverseWebApiFixedGridConfigSeeder>.Instance,
            _ => created);
    }

    private static GridConfigurationRowVerifier BuildVerifier(WorklistGridConfigurationTests.FakeDataverse fake, bool throwingCredential = false)
        => new(new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), _ => new WorklistGridConfigurationTests.FakeCredential(throwingCredential));

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "config", "external-record-documents.gridconfiguration.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found above " + AppContext.BaseDirectory);
    }
}
