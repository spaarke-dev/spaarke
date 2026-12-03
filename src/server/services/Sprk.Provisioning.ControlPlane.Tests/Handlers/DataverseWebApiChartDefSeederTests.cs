// -----------------------------------------------------------------------------
// DataverseWebApiChartDefSeederTests.cs
//
// L2 CONTROL-PLANE unit tests for DataverseWebApiChartDefSeeder (task 152,
// Wave G-5 Batch G-5B — H12b GREENFIELD seeder, ChartDefinition scope).
//
// ADR-038 alignment: pure C# unit tests over a real HttpClient wrapping a
// hand-rolled fake HttpMessageHandler (NOT Mock&lt;HttpMessageHandler&gt;,
// banned per testing.md) — parity with the sibling task 151
// DataverseWebApiDataGridSeederTests (same always-refresh-on-match idiom).
//
// COVERAGE (maps to POML acceptance criteria):
//   T1  All 4 rows not-yet-existing -> POST fired per row with the correct
//       5-field contract body shape.
//   T2  All 4 rows already-existing -> PATCH fired per row with the same
//       5-field contract body (always-refresh, NOT skip) — no POST calls.
//       Re-running twice is idempotent (2nd run also PATCHes, never
//       duplicate-inserts).
//   T3  Name-based lookup filter shape (sprk_name eq '...').
//   T4  Fail-fast on first GET failure — only 1 HTTP call made.
//   T5  Token acquisition failure -> Failed, zero HTTP calls made.
//   T6  ReadEmbeddedChartDef resolves all 4 embedded resources with the
//       expected sprk_visualtype (100000009 = DueDateCardList) + non-null
//       fetchxmlquery/drillthroughtarget.
//   T7  Source grep defense-in-depth — the production file contains no
//       "ProcessStartInfo".
//   T8  ISS-057: the six fixed-id rows are upserted by key (PATCH
//       sprk_chartdefinitions({id}), no name lookup, no POST) with the
//       file's full record as the body; a failing upsert fails fast.
//   T9  ISS-057: each fixed-id file resolves to the id the main forms
//       reference, and is well-formed.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class DataverseWebApiChartDefSeederTests
{
    private const string CustomerId = "acme";
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";

    // ---------- T1 all rows not-yet-existing -> POST with correct shape ----------

    [Fact]
    public async Task SeedAsync_AllRowsNotYetExisting_PostsEachWithCorrectBodyShape()
    {
        var fake = new FakeDataverseHandler
        {
            OnGet = _ => JsonResponse(HttpStatusCode.OK, EmptyValueJson()),
            OnPost = _ => JsonResponse(HttpStatusCode.Created, "{\"sprk_chartdefinitionid\":\"11111111-1111-1111-1111-111111111111\"}"),
            OnPatch = _ => new HttpResponseMessage(HttpStatusCode.NoContent),
        };
        var seeder = BuildSeeder(fake);
        var expectedCount = DataverseWebApiChartDefSeeder.EmbeddedResourceLogicalNames.Count;

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok);
        var posts = fake.Requests.Where(r => r.Method == HttpMethod.Post).ToList();
        posts.Should().HaveCount(NameKeyedRowCount);
        expectedCount.Should().Be(NameKeyedRowCount + FixedIdRows.Length);
        fake.Requests.Where(r => r.Method == HttpMethod.Patch).Select(r => KeyFromUri(r.Uri))
            .Should().BeEquivalentTo(FixedIdRows.Select(r => r.Id), "fixed-id rows are upserted by key");

        using var firstBody = JsonDocument.Parse(posts[0].Body!);
        firstBody.RootElement.GetProperty("sprk_name").GetString().Should().NotBeNullOrEmpty();
        firstBody.RootElement.GetProperty("sprk_entitylogicalname").GetString().Should().Be("sprk_todo");
        firstBody.RootElement.GetProperty("sprk_visualtype").GetInt32().Should().Be(100000009);
        firstBody.RootElement.GetProperty("sprk_drillthroughtarget").GetString().Should().Be("sprk_smarttodo.html");
        firstBody.RootElement.GetProperty("sprk_fetchxmlquery").GetString().Should().NotBeNullOrEmpty();
        firstBody.RootElement.GetProperty("sprk_contextfieldname").GetString().Should().NotBeNullOrEmpty();
    }

    // ---------- T2 all rows already-existing -> PATCH (always refresh), idempotent on re-run ----------

    [Fact]
    public async Task SeedAsync_AllRowsAlreadyExisting_PatchesEachRow_NoPostCalls_IdempotentOnRerun()
    {
        var fake = new FakeDataverseHandler
        {
            OnGet = _ => JsonResponse(HttpStatusCode.OK,
                ValueJson(("22222222-2222-2222-2222-222222222222", "whatever"))),
            OnPatch = _ => JsonResponse(HttpStatusCode.OK, "{}"),
        };
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok);
        var patches = fake.Requests.Where(r => r.Method == HttpMethod.Patch).ToList();
        patches.Should().HaveCount(NameKeyedRowCount + FixedIdRows.Length);
        patches.Count(p => KeyFromUri(p.Uri) == "22222222-2222-2222-2222-222222222222").Should().Be(NameKeyedRowCount);
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);

        foreach (var patch in patches)
        {
            using var body = JsonDocument.Parse(patch.Body!);
            body.RootElement.TryGetProperty("sprk_name", out _).Should().BeTrue();
            body.RootElement.TryGetProperty("sprk_visualtype", out _).Should().BeTrue();
        }

        // Idempotency retry — a 2nd invocation against the same already-seeded
        // state still refreshes via PATCH, never duplicate-inserts via POST.
        var secondResult = await seeder.SeedAsync(BuildInput(), CancellationToken.None);
        secondResult.Status.Should().Be(AppConfigSeederStatus.Ok);
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    // ---------- T3 lookup filter shape ----------

    [Fact]
    public async Task SeedAsync_LookupFilter_IsNameBased()
    {
        var fake = new FakeDataverseHandler
        {
            OnGet = _ => JsonResponse(HttpStatusCode.OK, EmptyValueJson()),
            OnPost = _ => JsonResponse(HttpStatusCode.Created, "{}"),
            OnPatch = _ => new HttpResponseMessage(HttpStatusCode.NoContent),
        };
        var seeder = BuildSeeder(fake);

        await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        var firstGet = fake.Requests.First(r => r.Method == HttpMethod.Get);
        var decodedQuery = Uri.UnescapeDataString(firstGet.Uri.Query);
        decodedQuery.Should().Contain("sprk_name eq '");
    }

    // ---------- T4 fail-fast on first GET failure ----------

    [Fact]
    public async Task SeedAsync_FirstLookupFails_ReturnsFailed_OnlyOneHttpCallMade()
    {
        var fake = new FakeDataverseHandler
        {
            OnGet = _ => JsonResponse(HttpStatusCode.InternalServerError, "{\"error\":{\"message\":\"boom\"}}"),
        };
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        fake.Requests.Should().HaveCount(1, "fail-fast parity with the sibling task 151 seeders");
    }

    // ---------- T5 token acquisition failure ----------

    [Fact]
    public async Task SeedAsync_TokenAcquisitionFails_ReturnsFailed_NoHttpCallsMade()
    {
        var fake = new FakeDataverseHandler();
        var seeder = BuildSeeder(fake, throwingCredential: true);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("token acquisition");
        fake.Requests.Should().BeEmpty();
    }

    // ---------- T6 embedded resource resolution ----------

    [Theory]
    [InlineData("Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed.ChartDefs.upcoming-todos-matter.json", "sprk_regardingmatter")]
    [InlineData("Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed.ChartDefs.upcoming-todos-project.json", "sprk_regardingproject")]
    [InlineData("Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed.ChartDefs.upcoming-todos-invoice.json", "sprk_regardinginvoice")]
    [InlineData("Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed.ChartDefs.upcoming-todos-workassignment.json", "sprk_regardingworkassignment")]
    public void ReadEmbeddedChartDef_ResolvesEachEmbeddedResource_ReturnsExpectedShape(string logicalName, string expectedContextField)
    {
        var item = DataverseWebApiChartDefSeeder.ReadEmbeddedChartDef(logicalName);

        item.Name.Should().NotBeNullOrWhiteSpace();
        item.EntityLogicalName.Should().Be("sprk_todo");
        item.ContextFieldName.Should().Be(expectedContextField);
        item.DrillThroughTarget.Should().Be("sprk_smarttodo.html");
        item.VisualType.Should().Be(100000009, "DueDateCardList");
        item.FetchXmlQuery.Should().NotBeNullOrWhiteSpace();
        var act = () => System.Xml.Linq.XDocument.Parse(item.FetchXmlQuery!);
        act.Should().NotThrow("the embedded FetchXML must be well-formed");
    }

    // ---------- T7 grep-collision defense ----------

    [Fact]
    public void ProductionFile_DoesNotContainProcessStartInfo()
    {
        var path = LocateSourceFile("DataverseWebApiChartDefSeeder.cs");
        var content = File.ReadAllText(path);
        content.Should().NotContain("ProcessStartInfo");
    }

    // ---------- T8 ISS-057 fixed-id rows: upsert by key, full record body ----------

    [Fact]
    public async Task SeedAsync_FixedIdRows_UpsertByKey_WithFullRecord_NoNameLookup()
    {
        var fake = new FakeDataverseHandler
        {
            OnGet = _ => JsonResponse(HttpStatusCode.OK, EmptyValueJson()),
            OnPost = _ => JsonResponse(HttpStatusCode.Created, "{}"),
            OnPatch = _ => new HttpResponseMessage(HttpStatusCode.NoContent),
        };
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok);
        fake.Requests.Count(r => r.Method == HttpMethod.Get).Should().Be(NameKeyedRowCount, "fixed-id rows need no name lookup");
        var filesById = DataverseWebApiChartDefSeeder.EmbeddedResourceLogicalNames
            .Select(DataverseWebApiChartDefSeeder.ReadEmbeddedChartDef)
            .Where(i => i.RecordId is not null)
            .ToDictionary(i => i.RecordId!.Value.ToString("D"));
        foreach (var (id, name) in FixedIdRows)
        {
            var index = fake.Requests.FindIndex(r => r.Method == HttpMethod.Patch && KeyFromUri(r.Uri) == id);
            index.Should().BeGreaterThanOrEqualTo(0, $"'{name}' must be upserted by key");
            var patch = fake.Requests[index];
            patch.Uri.AbsolutePath.Should().Be($"/api/data/v9.2/sprk_chartdefinitions({id})");

            // An If-Match header would make the PATCH update-only (404 on a new stamp, row never
            // created); If-None-Match would make it create-only (412 on re-runs). Neither may be sent.
            fake.RequestHeaderNames[index].Should().NotContain("If-Match").And.NotContain("If-None-Match");

            using var body = JsonDocument.Parse(patch.Body!);
            using var fileRecord = JsonDocument.Parse(filesById[id].RecordJson);
            JsonElement.DeepEquals(body.RootElement, fileRecord.RootElement)
                .Should().BeTrue($"'{name}' body must be the file's record exactly");
            body.RootElement.GetProperty("sprk_name").GetString().Should().Be(name);
            body.RootElement.TryGetProperty("recordId", out _).Should().BeFalse("only the record object is sent");
            body.RootElement.TryGetProperty("metadata", out _).Should().BeFalse("only the record object is sent");
            body.RootElement.EnumerateObject().Should().OnlyContain(p => p.Name.StartsWith("sprk_"));
        }
        result.Diagnostic.Should().Contain("upserted a8b8df8b-f359-f111-a825-3833c5d9bcab");
    }

    [Fact]
    public async Task SeedAsync_FixedIdUpsertFails_ReturnsFailed_StopsAtThatRow()
    {
        var fake = new FakeDataverseHandler
        {
            OnGet = _ => JsonResponse(HttpStatusCode.OK, EmptyValueJson()),
            OnPost = _ => JsonResponse(HttpStatusCode.Created, "{}"),
            OnPatch = _ => JsonResponse(HttpStatusCode.Forbidden, "{\"error\":{\"message\":\"denied\"}}"),
        };
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("upsert PATCH sprk_chartdefinitions(").And.Contain("403");
        fake.Requests.Count(r => r.Method == HttpMethod.Patch).Should().Be(1, "fail-fast on the first failing row");
    }

    // ---------- T9 ISS-057 fixed-id files resolve to the ids the forms reference ----------

    [Fact]
    public void ReadEmbeddedChartDef_FixedIdFiles_CarryTheFormReferencedIds()
    {
        var items = DataverseWebApiChartDefSeeder.EmbeddedResourceLogicalNames
            .Select(DataverseWebApiChartDefSeeder.ReadEmbeddedChartDef)
            .ToList();

        items.Where(i => i.RecordId is null).Should().HaveCount(NameKeyedRowCount);
        items.Where(i => i.RecordId is not null)
            .Select(i => (i.RecordId!.Value.ToString("D"), i.Name))
            .Should().BeEquivalentTo(FixedIdRows);
        foreach (var item in items)
        {
            using var record = JsonDocument.Parse(item.RecordJson);
            record.RootElement.GetProperty("sprk_name").GetString().Should().Be(item.Name);
            record.RootElement.EnumerateObject().Should().NotContain(p => p.Name.StartsWith("_") || p.Name.Contains('@'),
                "lookups and annotations are not seeded");
            if (item.FetchXmlQuery is not null)
            {
                var act = () => System.Xml.Linq.XDocument.Parse(item.FetchXmlQuery);
                act.Should().NotThrow($"'{item.Name}' FetchXML must be well-formed");
            }
        }
    }

    // ---------- helpers ----------

    private const int NameKeyedRowCount = 4;

    /// <summary>The six rows the Matter/Project/Work Assignment main forms bind by static chartDefinitionId (ISS-057).</summary>
    private static readonly (string Id, string Name)[] FixedIdRows =
    {
        ("a8b8df8b-f359-f111-a825-3833c5d9bcab", "MATTER HEALTH"),
        ("7bf5b79e-f359-f111-a825-3833c5d9bcab", "MATTER BUDGET"),
        ("154bd4a4-f359-f111-a825-3833c5d9bcab", "TASKS & EVENTS"),
        ("0e26da24-f094-f111-b8dc-7ced8ddc4a05", "PROJECT HEALTH"),
        ("09a588b8-9f1c-f111-88b3-7ced8d1dc988", "PROJECT BUDGET"),
        ("54ccfb01-3805-f111-8406-7c1e525abd8b", "Due Date Card List"),
    };

    private static string KeyFromUri(Uri uri)
    {
        var path = uri.AbsolutePath;
        var open = path.LastIndexOf('(');
        return open < 0 ? string.Empty : path[(open + 1)..path.LastIndexOf(')')];
    }

    private static AppConfigSeedInput BuildInput() => new(CustomerId, TenantId, EnvUrl);

    private static DataverseWebApiChartDefSeeder BuildSeeder(
        FakeDataverseHandler handler, bool throwingCredential = false)
    {
        TokenCredential Factory(string tenantId) => throwingCredential ? new ThrowingCredential() : new FakeCredential();

        return new DataverseWebApiChartDefSeeder(
            new HttpClient(handler),
            Options.Create(new AppConfigSeedOptions { DataverseRequestTimeout = TimeSpan.FromSeconds(5) }),
            NullLogger<DataverseWebApiChartDefSeeder>.Instance,
            Factory);
    }

    private static string EmptyValueJson() => """{"value":[]}""";

    private static string ValueJson(params (string Id, string Name)[] rows)
    {
        var items = rows.Select(r => $$"""{"sprk_chartdefinitionid":"{{r.Id}}","sprk_name":"{{r.Name}}"}""");
        return $$"""{"value":[{{string.Join(",", items)}}]}""";
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json)
        => new(statusCode) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string LocateSourceFile(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName,
                "src", "server", "services", "Sprk.Provisioning.ControlPlane.Core",
                "Handlers", "AppConfigSeed", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"Could not locate {fileName} by walking up from {AppContext.BaseDirectory}.");
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("fake-dataverse-test-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }

    private sealed class ThrowingCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("simulated credential chain failure");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("simulated credential chain failure");
    }

    /// <summary>
    /// Hand-rolled fake <see cref="HttpMessageHandler"/> (NOT
    /// Mock&lt;HttpMessageHandler&gt; — banned per testing.md) that routes
    /// GET/PATCH/POST requests to per-verb delegates.
    /// </summary>
    private sealed class FakeDataverseHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri, string? Body)> Requests { get; } = new();

        /// <summary>Header names sent on each request, in the same order as <see cref="Requests"/>.</summary>
        public List<HashSet<string>> RequestHeaderNames { get; } = new();
        public Func<HttpRequestMessage, HttpResponseMessage>? OnGet { get; set; }
        public Func<HttpRequestMessage, HttpResponseMessage>? OnPatch { get; set; }
        public Func<HttpRequestMessage, HttpResponseMessage>? OnPost { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add((request.Method, request.RequestUri!, body));
            RequestHeaderNames.Add(new HashSet<string>(
                request.Headers.Select(h => h.Key).Concat(request.Content?.Headers.Select(h => h.Key) ?? []),
                StringComparer.OrdinalIgnoreCase));

            if (request.Method == HttpMethod.Get)
            {
                return (OnGet ?? throw new InvalidOperationException("unexpected GET — no OnGet wired"))(request);
            }
            if (request.Method == HttpMethod.Patch)
            {
                return (OnPatch ?? throw new InvalidOperationException("unexpected PATCH — no OnPatch wired"))(request);
            }
            if (request.Method == HttpMethod.Post)
            {
                return (OnPost ?? throw new InvalidOperationException("unexpected POST — no OnPost wired"))(request);
            }
            throw new InvalidOperationException($"unexpected request: {request.Method} {request.RequestUri}");
        }
    }
}
