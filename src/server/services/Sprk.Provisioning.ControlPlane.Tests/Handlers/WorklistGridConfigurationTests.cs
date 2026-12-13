// -----------------------------------------------------------------------------
// WorklistGridConfigurationTests.cs
//
// ISS-050 (#3379): the ontology worklist row (sprk_gridconfiguration ...5010) from config/worklist.gridconfiguration.json.
//
//   - WorklistGridConfiguration: the embedded file lints clean (must-not-fire) and every lint rule fires on a definition
//     that breaks it (must-fire); the compare ignores formatting and escaping but not content; Classify.
//   - DataverseWebApiFixedGridConfigSeeder (H12b scope "worklist"): absent -> POST with the fixed id + read-back; equal ->
//     no write; drift -> PATCH; lint failure -> no Dataverse call at all; inactive -> Failed, no write; read-back
//     mismatch, GET or PATCH error, token failure -> Failed.
//   - GridConfigurationRowVerifier (H13 step 7d, worklist definition): in sync -> Passed; absent / inactive / drift -> Failed; read, token
//     or input failure -> Inconclusive. Never writes.
//   - DI: the worklist seeder is registered in H12b right after data-grid (the policies seeder, #2300, follows it).
//
// ADR-038: a real HttpClient over a hand-rolled HttpMessageHandler (no Mock<HttpMessageHandler>), a fake TokenCredential.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class WorklistGridConfigurationTests
{
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";
    private static readonly string RowIdText = WorklistGridConfiguration.FixedRowId.ToString("D");

    // ======================= definition: lint =======================

    [Fact]
    public void EmbeddedDefinition_LintsClean_AndFitsTheColumn()
    {
        var definition = WorklistGridConfiguration.Embedded;

        definition.Problems.Should().BeEmpty("config/worklist.gridconfiguration.json is what H12b writes to every stamp");
        definition.CompactJson.Length.Should().BeInRange(1, FixedGridConfigurationDefinition.MaxConfigJson);
        definition.CompactJson.Should().NotContain("\n");
    }

    [Fact]
    public void EmbeddedResource_IsTheRepoFile()
    {
        var repoFile = Path.Combine(RepoRoot(), "config", "worklist.gridconfiguration.json");

        WorklistGridConfiguration.FromJson(File.ReadAllText(repoFile)).CompactJson
            .Should().Be(WorklistGridConfiguration.Embedded.CompactJson, "the csproj embeds the repo file, not a copy");
    }

    public static TheoryData<string, string> MustFireCases() => new()
    {
        { "version", "definition must have _version 1.0 and kind worklist" },
        { "kind", "definition must have _version 1.0 and kind worklist" },
        { "entity", "entity must be sprk_signal" },
        { "size", "sprk_configjson holds 20000" },
        { "missingQuery", "secondary:suppressed: fetchXml is missing" },
        { "malformedXml", "secondary:closedToday: fetchXml is not well-formed XML" },
        { "wrongQueryEntity", "lane:do: the query must be on sprk_signal" },
        { "orderRank", "lane:decide: order names sprk_rankscore" },
        { "orderSeverity", "lane:decide: order names sprk_severity" },
        { "orderHighPriority", "lane:decide: order names sprk_highpriority" },
        { "actions", "the row carries no actions" },
        { "secondaryActions", "the row carries no actions" },
    };

    [Theory]
    [MemberData(nameof(MustFireCases))]
    public void Lint_FiresOnEachBrokenRule(string mutation, string expectedProblem)
    {
        var root = EmbeddedNode();
        switch (mutation)
        {
            case "version": root["_version"] = "2.0"; break;
            case "kind": root["kind"] = "grid"; break;
            case "entity": root["entity"] = "sprk_event"; break;
            case "size": root["description"] = new string('x', FixedGridConfigurationDefinition.MaxConfigJson + 1); break;
            case "missingQuery": root["secondary"]!.AsObject().Remove("suppressed"); break;
            case "malformedXml": root["secondary"]!["closedToday"]!["fetchXml"] = "<fetch><entity name='sprk_signal'>"; break;
            case "wrongQueryEntity": SetFetch(root, "do", f => f.Replace("<entity name='sprk_signal'>", "<entity name='sprk_event'>", StringComparison.Ordinal)); break;
            case "orderRank": SetFetch(root, "decide", f => AddOrder(f, "sprk_rankscore")); break;
            case "orderSeverity": SetFetch(root, "decide", f => AddOrder(f, "sprk_severity")); break;
            case "orderHighPriority": SetFetch(root, "decide", f => AddOrder(f, "sprk_highpriority")); break;
            case "actions": root["actions"] = new JsonArray(); break;
            case "secondaryActions": root["secondaryActions"] = new JsonArray(); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation), mutation, null);
        }

        WorklistGridConfiguration.FromJson(root.ToJsonString()).Problems.Should().Contain(p => p.Contains(expectedProblem));
    }

    [Fact]
    public void Lint_DoesNotFireOnAnOrdinaryOrderColumn()
    {
        var root = EmbeddedNode();
        SetFetch(root, "decide", f => AddOrder(f, "sprk_firstdetected"));

        WorklistGridConfiguration.FromJson(root.ToJsonString()).Problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    public void FromJson_NeverThrows_AnUnreadableDefinitionIsALintProblem(string json)
    {
        var definition = WorklistGridConfiguration.FromJson(json);

        definition.Problems.Should().ContainSingle();
        definition.CompactJson.Should().BeEmpty();
    }

    // ======================= definition: compare =======================

    [Fact]
    public void Matches_IgnoresFormattingAndEscaping()
    {
        var definition = WorklistGridConfiguration.Embedded;
        var pretty = EmbeddedNode().ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var escaped = definition.CompactJson.Replace("<", "\\u003c", StringComparison.Ordinal).Replace("'", "\\u0027", StringComparison.Ordinal);

        definition.Matches(Row(configJson: pretty)).Should().BeTrue();
        definition.Matches(Row(configJson: escaped)).Should().BeTrue("Windows PowerShell's ConvertTo-Json writes these escapes");
        definition.Classify(Row()).Should().Be(GridConfigurationRowState.InSync);
    }

    [Fact]
    public void Matches_FailsOnNameEntityOrContentDrift()
    {
        var definition = WorklistGridConfiguration.Embedded;
        var changed = EmbeddedNode();
        SetFetch(changed, "do", f => f.Replace("value='0'", "value='1'", StringComparison.Ordinal));

        definition.Matches(Row(name: "Ontology Worklist")).Should().BeFalse();
        definition.Matches(Row(entity: "sprk_event")).Should().BeFalse();
        definition.Matches(Row(configJson: changed.ToJsonString())).Should().BeFalse();
        definition.Matches(Row(configJson: "{not json")).Should().BeFalse();
        definition.Matches(Row(configJson: null)).Should().BeFalse();
        definition.Classify(Row(name: "x")).Should().Be(GridConfigurationRowState.Drift);
    }

    [Fact]
    public void Classify_ReportsInactiveEvenWhenTheContentMatches()
        => WorklistGridConfiguration.Embedded.Classify(Row(stateCode: 1)).Should().Be(GridConfigurationRowState.Inactive);

    // ======================= H12b seeder =======================

    [Fact]
    public async Task Seeder_RowAbsent_PostsWithTheFixedId_ThenReadsBack()
    {
        var fake = new FakeDataverse();
        fake.Gets.Enqueue(Ok(Empty));
        fake.Gets.Enqueue(Ok(RowJson()));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("created");
        fake.Requests.Select(r => r.Method).Should().Equal(HttpMethod.Get, HttpMethod.Post, HttpMethod.Get);
        var post = fake.Requests[1];
        post.Uri.AbsolutePath.Should().Be("/api/data/v9.2/sprk_gridconfigurations");
        using var body = JsonDocument.Parse(post.Body!);
        body.RootElement.GetProperty("sprk_gridconfigurationid").GetString().Should().Be(RowIdText);
        body.RootElement.GetProperty("sprk_name").GetString().Should().Be(WorklistGridConfiguration.FixedRowName);
        body.RootElement.GetProperty("sprk_entitylogicalname").GetString().Should().Be("sprk_signal");
        body.RootElement.GetProperty("sprk_configjson").GetString().Should().Be(WorklistGridConfiguration.Embedded.CompactJson);
        fake.Requests[0].Uri.Query.Should().Contain(RowIdText);
        fake.Requests.Should().OnlyContain(r => r.Authorization == "Bearer fake-token");
    }

    [Fact]
    public async Task Seeder_RowInSync_WritesNothing()
    {
        var fake = new FakeDataverse();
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
        var fake = new FakeDataverse();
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
        body.RootElement.GetProperty("sprk_configjson").GetString().Should().Be(WorklistGridConfiguration.Embedded.CompactJson);
    }

    [Fact]
    public async Task Seeder_DefinitionFailsLint_CallsNeitherTheCredentialNorDataverse()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out var credential, definition: () => WorklistGridConfiguration.FromJson("{\"_version\":\"1.0\"}"));

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("failed its lint").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
        credential.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Seeder_RowInactive_FailsWithoutWriting()
    {
        var fake = new FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson(stateCode: 1)));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("INACTIVE").And.Contain("Nothing was written");
        fake.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Seeder_ReadBackDoesNotMatch_Fails()
    {
        var fake = new FakeDataverse();
        fake.Gets.Enqueue(Ok(Empty));
        fake.Gets.Enqueue(Ok(Empty));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("read-back does not match").And.Contain("absent");
    }

    [Fact]
    public async Task Seeder_GetFails_FailsWithoutWriting()
    {
        var fake = new FakeDataverse();
        fake.Gets.Enqueue(new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{\"error\":\"denied\"}") });
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("403");
        fake.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Seeder_PatchFails_Fails()
    {
        var fake = new FakeDataverse { WriteStatus = HttpStatusCode.BadRequest };
        fake.Gets.Enqueue(Ok(RowJson(name: "old name")));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("PATCH").And.Contain("400");
        fake.Requests.Should().HaveCount(2, "no read-back after a failed write");
    }

    [Fact]
    public async Task Seeder_TokenFails_FailsWithoutCallingDataverse()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _, throwingCredential: true);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("token acquisition");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public void Seeder_IsRegisteredInH12b_BetweenDataGridAndWorkspaceLayout()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddH12bAppConfigSeedHandler(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var order = scope.ServiceProvider.GetServices<IAppConfigSeeder>().Select(s => s.ScopeName).ToList();

        order.Should().ContainSingle(s => s == AppConfigSeedScopes.Worklist);
        order.IndexOf(AppConfigSeedScopes.Worklist).Should().Be(order.IndexOf(AppConfigSeedScopes.DataGrid) + 1);
        // #2300: the policies seeder (1c) follows the worklist (1b); the workspace layouts follow the policies.
        order.IndexOf(AppConfigSeedScopes.Policies).Should().Be(order.IndexOf(AppConfigSeedScopes.Worklist) + 1);
        // #3426: the external record Documents row (1d) follows the policies; the workspace layouts follow it.
        order.Should().ContainSingle(s => s == AppConfigSeedScopes.ExternalRecordDocuments);
        order.IndexOf(AppConfigSeedScopes.ExternalRecordDocuments).Should().Be(order.IndexOf(AppConfigSeedScopes.Policies) + 1);
        // #2960: the external record Invoices row (1e) follows the Documents row; the workspace layouts follow it.
        order.Should().ContainSingle(s => s == AppConfigSeedScopes.ExternalRecordInvoices);
        order.IndexOf(AppConfigSeedScopes.ExternalRecordInvoices).Should().Be(order.IndexOf(AppConfigSeedScopes.ExternalRecordDocuments) + 1);
        // #2960: the external record Events row (1f) and the invoice Files row (1g) follow the Invoices row; the workspace layouts follow them.
        order.Should().ContainSingle(s => s == AppConfigSeedScopes.ExternalRecordEvents);
        order.IndexOf(AppConfigSeedScopes.ExternalRecordEvents).Should().Be(order.IndexOf(AppConfigSeedScopes.ExternalRecordInvoices) + 1);
        order.Should().ContainSingle(s => s == AppConfigSeedScopes.ExternalInvoiceFiles);
        order.IndexOf(AppConfigSeedScopes.ExternalInvoiceFiles).Should().Be(order.IndexOf(AppConfigSeedScopes.ExternalRecordEvents) + 1);
        order.IndexOf(AppConfigSeedScopes.WorkspaceLayout).Should().Be(order.IndexOf(AppConfigSeedScopes.ExternalInvoiceFiles) + 1);

        // Each registration seeds its own row: a scope wired to the other row's definition would write one row twice.
        var rowByScope = scope.ServiceProvider.GetServices<IAppConfigSeeder>()
            .OfType<DataverseWebApiFixedGridConfigSeeder>()
            .ToDictionary(s => s.ScopeName, s => s.Definition.RowId);
        rowByScope.Should().BeEquivalentTo(new Dictionary<string, Guid>
        {
            [AppConfigSeedScopes.Worklist] = WorklistGridConfiguration.FixedRowId,
            [AppConfigSeedScopes.ExternalRecordDocuments] = ExternalRecordDocumentsGridConfiguration.FixedRowId,
            [AppConfigSeedScopes.ExternalRecordInvoices] = ExternalRecordInvoicesGridConfiguration.FixedRowId,
            [AppConfigSeedScopes.ExternalRecordEvents] = ExternalRecordEventsGridConfiguration.FixedRowId,
            [AppConfigSeedScopes.ExternalInvoiceFiles] = ExternalInvoiceFilesGridConfiguration.FixedRowId,
        });
    }

    // #3426 moved these messages behind FixedGridConfigurationDefinition (Label, SourceFile, InactiveImpact, AbsentImpact):
    // the worklist's own text must not change by a byte (operators grep it, and the resume/remedy text quotes it).
    [Fact]
    public async Task WorklistDiagnostics_AreUnchangedByTheGenericSeederAndVerifier()
    {
        var inactive = new FakeDataverse();
        inactive.Gets.Enqueue(Ok(RowJson(stateCode: 1)));
        (await BuildSeeder(inactive, out _).SeedAsync(Input(), CancellationToken.None)).Diagnostic.Should().Be(
            $"worklist seed FAILED: row {RowIdText} exists but is INACTIVE (statecode 1); the Signal read route reads active rows only. " +
            "Nothing was written: activate the row (or delete it so H12b creates it), then resume.");

        var lint = new FakeDataverse();
        (await BuildSeeder(lint, out _, definition: () => WorklistGridConfiguration.FromJson("[]")).SeedAsync(Input(), CancellationToken.None))
            .Diagnostic.Should().Be(
                "worklist seed FAILED: config/worklist.gridconfiguration.json failed its lint (1 problem(s)): the definition must be a JSON object. " +
                "Nothing was read or written.");

        var unchanged = new FakeDataverse();
        unchanged.Gets.Enqueue(Ok(RowJson()));
        (await BuildSeeder(unchanged, out _).SeedAsync(Input(), CancellationToken.None)).Diagnostic.Should().Be(
            $"worklist seed OK: row {RowIdText} unchanged (already equals the definition).");

        var absent = new FakeDataverse();
        absent.Gets.Enqueue(Ok(Empty));
        ((GridConfigurationRowOutcome.Failed)await BuildVerifier(absent).VerifyAsync(Request(), WorklistDefinition, CancellationToken.None)).Problem
            .Should().Be($"the worklist row {RowIdText} is ABSENT, so GET /api/v1/signals/worklist answers 503 for every user");

        var off = new FakeDataverse();
        off.Gets.Enqueue(Ok(RowJson(stateCode: 1)));
        ((GridConfigurationRowOutcome.Failed)await BuildVerifier(off).VerifyAsync(Request(), WorklistDefinition, CancellationToken.None)).Problem
            .Should().Be($"the worklist row {RowIdText} is INACTIVE (statecode 1); the Signal read route reads active rows only");

        var drift = new FakeDataverse();
        drift.Gets.Enqueue(Ok(RowJson(configJson: "{}")));
        ((GridConfigurationRowOutcome.Failed)await BuildVerifier(drift).VerifyAsync(Request(), WorklistDefinition, CancellationToken.None)).Problem
            .Should().Be($"the worklist row {RowIdText} DRIFTS from config/worklist.gridconfiguration.json (name, entity or configjson differ)");

        var passed = new FakeDataverse();
        passed.Gets.Enqueue(Ok(RowJson()));
        ((GridConfigurationRowOutcome.Passed)await BuildVerifier(passed).VerifyAsync(Request(), WorklistDefinition, CancellationToken.None)).Summary
            .Should().Be($"worklist row {RowIdText} IN SYNC");
    }

    // ======================= H13 verifier =======================

    [Fact]
    public async Task Verifier_RowInSync_Passes_AndNeverWrites()
    {
        var fake = new FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson()));

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), WorklistDefinition, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Passed>();
        fake.Requests.Should().ContainSingle().Which.Method.Should().Be(HttpMethod.Get);
    }

    public static TheoryData<string, string> VerifierFailedCases() => new()
    {
        { Empty, "ABSENT" },
        { RowJson(stateCode: 1), "INACTIVE" },
        { RowJson(configJson: "{}"), "DRIFTS" },
        { RowJson(entity: "sprk_event"), "DRIFTS" },
    };

    [Theory]
    [MemberData(nameof(VerifierFailedCases))]
    public async Task Verifier_RowAbsentInactiveOrDrifting_Fails(string response, string expected)
    {
        var fake = new FakeDataverse();
        fake.Gets.Enqueue(Ok(response));

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), WorklistDefinition, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Failed>().Which.Problem.Should().Contain(expected);
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task Verifier_ReadFails_IsInconclusive()
    {
        var fake = new FakeDataverse();
        fake.Gets.Enqueue(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("busy") });

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), WorklistDefinition, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("503");
    }

    [Fact]
    public async Task Verifier_RowWithoutStatecode_IsInconclusive_NotInactive()
    {
        var fake = new FakeDataverse();
        var noState = JsonNode.Parse(RowJson())!;
        noState["value"]![0]!.AsObject().Remove("statecode");
        fake.Gets.Enqueue(Ok(noState.ToJsonString()));

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), WorklistDefinition, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("statecode");
    }

    [Fact]
    public async Task Verifier_TokenFails_IsInconclusive_WithoutCallingDataverse()
    {
        var fake = new FakeDataverse();

        var outcome = await BuildVerifier(fake, throwingCredential: true).VerifyAsync(Request(), WorklistDefinition, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>();
        fake.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("", EnvUrl)]
    [InlineData(TenantId, "")]
    [InlineData(TenantId, "not a url")]
    public async Task Verifier_MissingInput_IsInconclusive_WithoutCallingDataverse(string tenantId, string dataverseUrl)
    {
        var fake = new FakeDataverse();

        var outcome = await BuildVerifier(fake).VerifyAsync(
            new GridConfigurationRowRequest("acme", "run-1", tenantId, dataverseUrl), WorklistDefinition, CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>();
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Verifier_DefinitionFailsLint_IsInconclusive_NotAFalsePass()
    {
        var fake = new FakeDataverse();
        fake.Gets.Enqueue(Ok(RowJson()));

        var outcome = await BuildVerifier(fake)
            .VerifyAsync(Request(), () => WorklistGridConfiguration.FromJson("[]"), CancellationToken.None);

        outcome.Should().BeOfType<GridConfigurationRowOutcome.Inconclusive>();
        fake.Requests.Should().BeEmpty();
    }

    // ======================= helpers =======================

    private const string Empty = "{\"value\":[]}";

    private static JsonObject EmbeddedNode() => JsonNode.Parse(WorklistGridConfiguration.Embedded.CompactJson)!.AsObject();

    private static void SetFetch(JsonObject root, string lane, Func<string, string> change)
    {
        var node = root["lanes"]![lane]!;
        node["fetchXml"] = change(node["fetchXml"]!.GetValue<string>());
    }

    private static string AddOrder(string fetchXml, string attribute)
        => fetchXml.Replace("<entity name='sprk_signal'>", $"<entity name='sprk_signal'><order attribute='{attribute}' descending='true' />", StringComparison.Ordinal);

    private static GridConfigurationRow Row(
        string? name = WorklistGridConfiguration.FixedRowName, string? entity = WorklistGridConfiguration.FixedRowEntity, string? configJson = "", int stateCode = 0)
        => new(name, entity, configJson == string.Empty ? WorklistGridConfiguration.Embedded.CompactJson : configJson, stateCode);

    private static string RowJson(
        string name = WorklistGridConfiguration.FixedRowName, string entity = WorklistGridConfiguration.FixedRowEntity, string? configJson = null, int stateCode = 0)
        => JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["value"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["sprk_gridconfigurationid"] = WorklistGridConfiguration.FixedRowId.ToString("D"),
                    ["sprk_name"] = name,
                    ["sprk_entitylogicalname"] = entity,
                    ["sprk_configjson"] = configJson ?? WorklistGridConfiguration.Embedded.CompactJson,
                    ["statecode"] = stateCode,
                },
            },
        });

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static AppConfigSeedInput Input() => new("acme", TenantId, EnvUrl);

    private static GridConfigurationRowRequest Request() => new("acme", "run-1", TenantId, EnvUrl);

    private static FixedGridConfigurationDefinition WorklistDefinition() => WorklistGridConfiguration.Embedded;

    private static DataverseWebApiFixedGridConfigSeeder BuildSeeder(
        FakeDataverse fake, out FakeCredential credential, bool throwingCredential = false, Func<FixedGridConfigurationDefinition>? definition = null)
    {
        var created = new FakeCredential(throwingCredential);
        credential = created;
        return new DataverseWebApiFixedGridConfigSeeder(
            AppConfigSeedScopes.Worklist, definition ?? WorklistDefinition,
            new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), NullLogger<DataverseWebApiFixedGridConfigSeeder>.Instance,
            _ => created);
    }

    private static GridConfigurationRowVerifier BuildVerifier(FakeDataverse fake, bool throwingCredential = false)
        => new(new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), _ => new FakeCredential(throwingCredential));

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "config", "worklist.gridconfiguration.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found above " + AppContext.BaseDirectory);
    }

    internal sealed class FakeCredential(bool throws) : TokenCredential
    {
        public int Calls { get; private set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Calls++;
            return throws ? throw new InvalidOperationException("no identity") : new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    internal sealed class FakeDataverse : HttpMessageHandler
    {
        public Queue<HttpResponseMessage> Gets { get; } = new();
        public HttpStatusCode WriteStatus { get; set; } = HttpStatusCode.NoContent;
        public List<(HttpMethod Method, Uri Uri, string? Body, string? Authorization)> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add((request.Method, request.RequestUri!, body, request.Headers.Authorization?.ToString()));
            if (request.Method == HttpMethod.Get)
            {
                return Gets.Count > 0 ? Gets.Dequeue() : throw new InvalidOperationException("unexpected GET");
            }

            if (request.Method == HttpMethod.Post || request.Method == HttpMethod.Patch)
            {
                return new HttpResponseMessage(WriteStatus) { Content = new StringContent(WriteStatus == HttpStatusCode.NoContent ? string.Empty : "{\"error\":\"bad\"}") };
            }

            throw new InvalidOperationException($"unexpected {request.Method}");
        }
    }
}
