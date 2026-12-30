// -----------------------------------------------------------------------------
// ExternalInvoiceFilesGridConfigurationTests.cs
//
// #2960 (D-25): the external record Files row (sprk_gridconfiguration 885658af-2ab9-4bd2-be7b-df002ca214b8) from
// config/external-invoice-files.gridconfiguration.json, seeded by H12b (scope "external-invoice-files") and checked by
// H13 step 7j. The worklist row's tests (WorklistGridConfigurationTests) and the Documents row's tests
// (ExternalRecordDocumentsGridConfigurationTests) cover the shared machinery; this file covers what is specific to this row:
//
//   - ExternalInvoiceFilesGridConfiguration: the embedded file lints clean (must-not-fire) and EVERY rule of the script's
//     Test-Definition fires on a definition that breaks it (must-fire); CompactJson is the compact configJson member ONLY (not
//     the wrapper); the compare ignores formatting but not content.
//   - DataverseWebApiFixedGridConfigSeeder with this definition: absent -> POST with the fixed id and only configJson in
//     sprk_configjson; drift -> PATCH; equal -> no write; inactive -> Failed, no write; read-back mismatch -> Failed; lint
//     failure -> Failed with no HTTP call.
//   - GridConfigurationRowVerifier with this definition: Passed / Failed (absent, inactive, drift) / Inconclusive.
//   - The registration: H12b runs the scope, and H13's gate and rejection codes are the Files ones.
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

public sealed class ExternalInvoiceFilesGridConfigurationTests
{
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";
    private const string Empty = "{\"value\":[]}";
    private static readonly string RowIdText = ExternalInvoiceFilesGridConfiguration.FixedRowId.ToString("D");

    // ======================= definition: identity and content =======================

    [Fact]
    public void Identity_IsTheFixedRowTheBffAndTheScriptName()
    {
        var definition = ExternalInvoiceFilesGridConfiguration.Embedded;

        definition.RowId.Should().Be(Guid.Parse("885658af-2ab9-4bd2-be7b-df002ca214b8"));
        definition.RowName.Should().Be("External invoice files");
        definition.RowEntity.Should().Be("sprk_storedfile");
        definition.Label.Should().Be("external invoice files");
        definition.SourceFile.Should().Be("config/external-invoice-files.gridconfiguration.json");
        definition.ApplyScript.Should().Be("scripts/Apply-ExternalInvoiceFilesGridConfiguration.ps1");
        AppConfigSeedScopes.ExternalInvoiceFiles.Should().Be("external-invoice-files");
    }

    [Fact]
    public void Identity_IsDistinctFromTheOtherFixedRows()
    {
        var ids = new[]
        {
            ExternalInvoiceFilesGridConfiguration.FixedRowId,
            ExternalRecordEventsGridConfiguration.FixedRowId,
            ExternalRecordInvoicesGridConfiguration.FixedRowId,
            ExternalRecordDocumentsGridConfiguration.FixedRowId,
            WorklistGridConfiguration.FixedRowId,
        };

        ids.Should().OnlyHaveUniqueItems();
        new[] { AppConfigSeedScopes.ExternalInvoiceFiles, AppConfigSeedScopes.ExternalRecordEvents, AppConfigSeedScopes.ExternalRecordInvoices, AppConfigSeedScopes.ExternalRecordDocuments, AppConfigSeedScopes.Worklist }
            .Should().OnlyHaveUniqueItems();
        H13Gates.ExternalInvoiceFilesConfigurationVerified.Should().Be("h13-external-invoice-files-configuration")
            .And.NotBe(H13Gates.ExternalRecordDocumentsConfigurationVerified).And.NotBe(H13Gates.ExternalRecordInvoicesConfigurationVerified);
        H13Rejections.ExternalInvoiceFilesConfigurationFailed.Should().Be("h13-external-invoice-files-configuration-failed");
        H13Rejections.ExternalInvoiceFilesConfigurationInconclusive.Should().Be("h13-external-invoice-files-configuration-inconclusive");
    }

    [Fact]
    public void EmbeddedDefinition_LintsClean_AndFitsTheColumn()
    {
        var definition = ExternalInvoiceFilesGridConfiguration.Embedded;

        definition.Problems.Should().BeEmpty("config/external-invoice-files.gridconfiguration.json is what H12b writes to every stamp");
        definition.CompactJson.Length.Should().BeInRange(1, FixedGridConfigurationDefinition.MaxConfigJson);
        definition.CompactJson.Should().NotContain("\n");
    }

    [Fact]
    public void CompactJson_IsTheConfigJsonMemberOnly_NotTheWrapper()
    {
        var wrapper = Wrapper();
        var compact = JsonNode.Parse(ExternalInvoiceFilesGridConfiguration.Embedded.CompactJson)!.AsObject();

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
        var repoFile = Path.Combine(RepoRoot(), "config", "external-invoice-files.gridconfiguration.json");

        ExternalInvoiceFilesGridConfiguration.FromJson(File.ReadAllText(repoFile)).CompactJson
            .Should().Be(ExternalInvoiceFilesGridConfiguration.Embedded.CompactJson, "the csproj embeds the repo file, not a copy");
    }

    // ======================= definition: lint (one case per rule of the script's Test-Definition) =======================

    public static TheoryData<string, string> MustFireCases() => new()
    {
        { "definition", "definition must have _definition 1.0 and kind datagrid" },
        { "kind", "definition must have _definition 1.0 and kind datagrid" },
        { "id", "id must be 885658af-2ab9-4bd2-be7b-df002ca214b8" },
        { "name", "name must be 'External invoice files'" },
        { "entity", "entity must be sprk_storedfile" },
        { "missingConfig", "configJson is missing" },
        { "configNotAnObject", "configJson must be a JSON object" },
        { "version", "configJson._version must be 1.0" },
        { "size", "sprk_configjson holds 20000" },
        { "sourceTypeWrong", "source.type must be inline" },
        { "sourceTypeMissing", "source.type must be inline" },
        { "missingFetch", "source.fetchXml is missing" },
        { "blankFetch", "source.fetchXml is missing" },
        { "malformedFetch", "source.fetchXml is not well-formed XML" },
        { "fetchWrongEntity", "the FetchXML must be on sprk_storedfile" },
        { "selectsUnlisted", "the FetchXML selects sprk_notonthelist, which is not a member this list reads" },
        { "selectsUnlistedUpperCase", "the FetchXML selects SPRK_NOTONTHELIST, which is not a member this list reads" },
        { "orderUnlisted", "the FetchXML uses sprk_notonthelist in a condition or order" },
        { "orderUnlistedUpperCase", "the FetchXML uses SPRK_NOTONTHELIST in a condition or order" },
        { "conditionUnlisted", "the FetchXML uses sprk_notonthelist in a condition or order" },
        { "nestedConditionUnlisted", "the FetchXML uses sprk_notonthelist in a condition or order" },
        { "missingLayout", "source.layoutXml is missing" },
        { "malformedLayout", "source.layoutXml is not well-formed XML" },
        { "cellOrder", "layout cells must be exactly: fileName, sizeBytes, createdOn, scanStatus (in that order)" },
        { "extraCell", "layout cells must be exactly" },
        { "missingCell", "layout cells must be exactly" },
        { "labelWrong", "columns.fileName.label must be 'File'" },
        { "labelSecondWrong", "columns.sizeBytes.label must be 'Size'" },
        { "labelPenultimateMissing", "columns.createdOn.label must be 'Added'" },
        { "labelLastWrong", "columns.scanStatus.label must be 'Status'" },
        { "cellNotSelected", "layout column scanStatus is not selected in the FetchXML" },
        { "cellNotSelectedPenultimate", "layout column createdOn is not selected in the FetchXML" },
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
            case "name": root["name"] = "Other name"; break;
            case "entity": root["entity"] = "sprk_document"; break;
            case "missingConfig": root.Remove("configJson"); break;
            case "configNotAnObject": root["configJson"] = "not an object"; break;
            case "version": config["_version"] = "2.0"; break;
            case "size": config["display"]!["emptyStateMessage"] = new string('x', FixedGridConfigurationDefinition.MaxConfigJson + 1); break;
            case "sourceTypeWrong": source["type"] = "fetchxml"; break;
            case "sourceTypeMissing": source.Remove("type"); break;
            case "missingFetch": source.Remove("fetchXml"); break;
            case "blankFetch": source["fetchXml"] = "   "; break;
            case "malformedFetch": source["fetchXml"] = "<fetch><entity name='sprk_storedfile'>"; break;
            case "fetchWrongEntity": EditFetch(source, f => f.Replace("<entity name='sprk_storedfile'>", "<entity name='sprk_document'>", StringComparison.Ordinal)); break;
            case "selectsUnlisted": EditFetch(source, f => AddAttribute(f, "sprk_notonthelist")); break;
            // The script's -notcontains ignores case, so the port must too.
            case "selectsUnlistedUpperCase": EditFetch(source, f => AddAttribute(f, "SPRK_NOTONTHELIST")); break;
            case "orderUnlisted": EditFetch(source, f => f.Replace("</entity>", "<order attribute='sprk_notonthelist' /></entity>", StringComparison.Ordinal)); break;
            case "orderUnlistedUpperCase": EditFetch(source, f => f.Replace("</entity>", "<order attribute='SPRK_NOTONTHELIST' /></entity>", StringComparison.Ordinal)); break;
            case "conditionUnlisted":
                EditFetch(source, f => f.Replace("</entity>", "<filter><condition attribute='sprk_notonthelist' operator='not-null' /></filter></entity>", StringComparison.Ordinal));
                break;
            case "nestedConditionUnlisted":
                EditFetch(source, f => f.Replace("</entity>", "<link-entity name='sprk_matter' from='sprk_matterid' to='sprk_matter'><filter><condition attribute='sprk_notonthelist' operator='not-null' /></filter></link-entity></entity>", StringComparison.Ordinal));
                break;
            case "missingLayout": source.Remove("layoutXml"); break;
            case "malformedLayout": source["layoutXml"] = "<grid><row>"; break;
            case "cellOrder":
                EditLayout(source, l => l
                    .Replace("<cell name=\"fileName\"", "<cell name=\"TMP\"", StringComparison.Ordinal)
                    .Replace("<cell name=\"sizeBytes\"", "<cell name=\"fileName\"", StringComparison.Ordinal)
                    .Replace("<cell name=\"TMP\"", "<cell name=\"sizeBytes\"", StringComparison.Ordinal));
                break;
            case "extraCell": EditLayout(source, l => l.Replace("</row>", "<cell name=\"sprk_name\" width=\"100\" /></row>", StringComparison.Ordinal)); break;
            case "missingCell": EditLayout(source, l => l.Replace("<cell name=\"scanStatus\" width=\"150\" />", string.Empty, StringComparison.Ordinal)); break;
            case "labelWrong": config["columns"]!["fileName"]!["label"] = "Renamed"; break;
            case "labelSecondWrong": config["columns"]!["sizeBytes"]!["label"] = "Renamed"; break;
            case "labelPenultimateMissing": config["columns"]!["createdOn"]!.AsObject().Remove("label"); break;
            case "labelLastWrong": config["columns"]!["scanStatus"]!["label"] = "Renamed"; break;
            case "cellNotSelected": EditFetch(source, f => f.Replace("<attribute name='scanStatus' />", string.Empty, StringComparison.Ordinal)); break;
            case "cellNotSelectedPenultimate": EditFetch(source, f => f.Replace("<attribute name='createdOn' />", string.Empty, StringComparison.Ordinal)); break;
            case "truncateFalse": config["display"]!["truncateWithTooltip"] = false; break;
            case "truncateString": config["display"]!["truncateWithTooltip"] = "true"; break;
            case "truncateMissing": config["display"]!.AsObject().Remove("truncateWithTooltip"); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation), mutation, null);
        }

        ExternalInvoiceFilesGridConfiguration.FromJson(root.ToJsonString()).Problems.Should().Contain(p => p.Contains(expectedProblem));
    }

    [Fact]
    public void Lint_DoesNotFireOnAnAllowedOrderConditionOrUpperCaseAttribute()
    {
        var root = Wrapper();
        EditFetch(root["configJson"]!["source"]!.AsObject(), f => f
            .Replace("</entity>", "<filter><condition attribute='CREATEDON' operator='not-null' /></filter></entity>", StringComparison.Ordinal)
            .Replace("<entity name='sprk_storedfile'>", "<entity name='sprk_storedfile'><attribute name='FILENAME' />", StringComparison.Ordinal));

        ExternalInvoiceFilesGridConfiguration.FromJson(root.ToJsonString()).Problems.Should().BeEmpty();
    }

    [Fact]
    public void Lint_TheLengthRuleCountsConfigJsonOnly_NotTheWrapperDescription()
    {
        var root = Wrapper();
        root["description"] = new string('x', FixedGridConfigurationDefinition.MaxConfigJson + 1);

        ExternalInvoiceFilesGridConfiguration.FromJson(root.ToJsonString()).Problems.Should().BeEmpty("only configJson is written to sprk_configjson");
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    public void FromJson_NeverThrows_AnUnreadableDefinitionIsALintProblem(string json)
    {
        var definition = ExternalInvoiceFilesGridConfiguration.FromJson(json);

        definition.Problems.Should().ContainSingle();
        definition.CompactJson.Should().BeEmpty();
    }

    // ======================= definition: compare =======================

    [Fact]
    public void Matches_IgnoresFormattingAndEscaping()
    {
        var definition = ExternalInvoiceFilesGridConfiguration.Embedded;
        var pretty = Wrapper()["configJson"]!.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var escaped = definition.CompactJson.Replace("<", "\\u003c", StringComparison.Ordinal).Replace("'", "\\u0027", StringComparison.Ordinal);

        definition.Matches(Row(configJson: pretty)).Should().BeTrue();
        definition.Matches(Row(configJson: escaped)).Should().BeTrue("Windows PowerShell's ConvertTo-Json writes these escapes");
        definition.Classify(Row()).Should().Be(GridConfigurationRowState.InSync);
    }

    [Fact]
    public void Matches_FailsOnNameEntityOrContentDrift_AndOnTheWholeWrapper()
    {
        var definition = ExternalInvoiceFilesGridConfiguration.Embedded;
        var changed = Wrapper()["configJson"]!.AsObject();
        changed["behavior"]!["pageSize"] = 10;

        definition.Matches(Row(name: "Other name")).Should().BeFalse();
        definition.Matches(Row(entity: "sprk_document")).Should().BeFalse();
        definition.Matches(Row(configJson: changed.ToJsonString())).Should().BeFalse();
        definition.Matches(Row(configJson: Wrapper().ToJsonString())).Should().BeFalse("the row holds configJson, never the wrapper");
        definition.Matches(Row(configJson: "{not json")).Should().BeFalse();
        definition.Matches(Row(configJson: null)).Should().BeFalse();
        definition.Classify(Row(name: "x")).Should().Be(GridConfigurationRowState.Drift);
    }

    [Fact]
    public void Classify_ReportsInactiveEvenWhenTheContentMatches()
        => ExternalInvoiceFilesGridConfiguration.Embedded.Classify(Row(stateCode: 1)).Should().Be(GridConfigurationRowState.Inactive);

    // ======================= H12b seeder (scope external-invoice-files) =======================

    [Fact]
    public async Task Seeder_RowAbsent_PostsTheFixedId_WithOnlyConfigJsonInSprkConfigJson_ThenReadsBack()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(Empty));
        fake.Gets.Enqueue(Ok(RowJson()));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Be($"external invoice files seed OK: row {RowIdText} created; read-back equals the definition.");
        fake.Requests.Select(r => r.Method).Should().Equal(HttpMethod.Get, HttpMethod.Post, HttpMethod.Get);
        var post = fake.Requests[1];
        post.Uri.AbsolutePath.Should().Be("/api/data/v9.2/sprk_gridconfigurations");
        using var body = JsonDocument.Parse(post.Body!);
        body.RootElement.GetProperty("sprk_gridconfigurationid").GetString().Should().Be(RowIdText);
        body.RootElement.GetProperty("sprk_name").GetString().Should().Be("External invoice files");
        body.RootElement.GetProperty("sprk_entitylogicalname").GetString().Should().Be("sprk_storedfile");
        var stored = body.RootElement.GetProperty("sprk_configjson").GetString()!;
        stored.Should().Be(ExternalInvoiceFilesGridConfiguration.Embedded.CompactJson);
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
        body.RootElement.GetProperty("sprk_configjson").GetString().Should().Be(ExternalInvoiceFilesGridConfiguration.Embedded.CompactJson);
    }

    [Fact]
    public async Task Seeder_RowInactive_FailsWithoutWriting()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson(stateCode: 1)));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("external invoice files seed FAILED").And.Contain("INACTIVE").And.Contain("Nothing was written");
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
        var seeder = BuildSeeder(fake, out var credential, definition: () => ExternalInvoiceFilesGridConfiguration.FromJson(root.ToJsonString()));

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("config/external-invoice-files.gridconfiguration.json failed its lint").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
        credential.Calls.Should().Be(0);
    }

    [Fact]
    public void Seeder_ScopeName_IsTheFilesScope()
        => BuildSeeder(new WorklistGridConfigurationTests.FakeDataverse(), out _).ScopeName.Should().Be(AppConfigSeedScopes.ExternalInvoiceFiles);

    // ======================= H13 verifier (step 7h) =======================

    [Fact]
    public async Task Verifier_RowInSync_Passes_AndNeverWrites()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson()));

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), Files, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Passed>().Which.Summary.Should().Be($"external invoice files row {RowIdText} IN SYNC");
        fake.Requests.Should().ContainSingle().Which.Method.Should().Be(HttpMethod.Get);
        fake.Requests[0].Uri.Query.Should().Contain(RowIdText, "the read targets this row, not the worklist's or the Documents one");
    }

    public static TheoryData<string, string> VerifierFailedCases() => new()
    {
        { Empty, "ABSENT, so the Files section of an Invoice shows a load error" },
        { RowJson(stateCode: 1), "INACTIVE (statecode 1); the external grid read does not filter on state" },
        { RowJson(configJson: "{}"), "DRIFTS from config/external-invoice-files.gridconfiguration.json" },
        { RowJson(entity: "sprk_document"), "DRIFTS" },
    };

    [Theory]
    [MemberData(nameof(VerifierFailedCases))]
    public async Task Verifier_RowAbsentInactiveOrDrifting_Fails(string response, string expected)
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(response));

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), Files, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Failed>().Which.Problem.Should().Contain($"the external invoice files row {RowIdText}").And.Contain(expected);
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task Verifier_ReadFails_IsInconclusive()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("busy") });

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), Files, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("503");
    }

    [Fact]
    public async Task Verifier_DefinitionFailsLint_IsInconclusive_NotAFalsePass()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson()));

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), () => ExternalInvoiceFilesGridConfiguration.FromJson("[]"), CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("config/external-invoice-files.gridconfiguration.json fails its lint");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Verifier_TokenFails_IsInconclusive_WithoutCallingDataverse()
    {
        var fake = new WorklistGridConfigurationTests.FakeDataverse();

        var outcome = await BuildVerifier(fake, throwingCredential: true).VerifyAsync(Request(), Files, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>();
        fake.Requests.Should().BeEmpty();
    }

    // ======================= helpers =======================

    private static FixedGridConfigurationDefinition Files() => ExternalInvoiceFilesGridConfiguration.Embedded;

    private static JsonObject Wrapper() => JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "config", "external-invoice-files.gridconfiguration.json")))!.AsObject();

    private static void EditFetch(JsonObject source, Func<string, string> change) => source["fetchXml"] = change(source["fetchXml"]!.GetValue<string>());

    private static void EditLayout(JsonObject source, Func<string, string> change) => source["layoutXml"] = change(source["layoutXml"]!.GetValue<string>());

    private static string AddAttribute(string fetchXml, string attribute)
        => fetchXml.Replace("<entity name='sprk_storedfile'>", $"<entity name='sprk_storedfile'><attribute name='{attribute}' />", StringComparison.Ordinal);

    private static GridConfigurationRow Row(
        string? name = "External invoice files", string? entity = "sprk_storedfile", string? configJson = "", int stateCode = 0)
        => new(name, entity, configJson == string.Empty ? ExternalInvoiceFilesGridConfiguration.Embedded.CompactJson : configJson, stateCode);

    private static string RowJson(
        string name = "External invoice files", string entity = "sprk_storedfile", string? configJson = null, int stateCode = 0)
        => JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["value"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["sprk_gridconfigurationid"] = ExternalInvoiceFilesGridConfiguration.FixedRowId.ToString("D"),
                    ["sprk_name"] = name,
                    ["sprk_entitylogicalname"] = entity,
                    ["sprk_configjson"] = configJson ?? ExternalInvoiceFilesGridConfiguration.Embedded.CompactJson,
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
            AppConfigSeedScopes.ExternalInvoiceFiles, definition ?? Files,
            new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), NullLogger<DataverseWebApiFixedGridConfigSeeder>.Instance,
            _ => created);
    }

    private static GridConfigurationRowVerifier BuildVerifier(WorklistGridConfigurationTests.FakeDataverse fake, bool throwingCredential = false)
        => new(new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), _ => new WorklistGridConfigurationTests.FakeCredential(throwingCredential));

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "config", "external-invoice-files.gridconfiguration.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found above " + AppContext.BaseDirectory);
    }
}
