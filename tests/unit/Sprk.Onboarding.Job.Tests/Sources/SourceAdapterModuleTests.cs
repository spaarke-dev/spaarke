using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.CodeLists;
using Sprk.Onboarding.Job.Mapping.LoadOrder;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Canonical;
using Sprk.Onboarding.Job.Sources.Csv;
using Sprk.Onboarding.Job.Sources.Excel;
using Sprk.Onboarding.Job.Sources.Json;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>The adapters as the job registers them, where their files lie, and what they never write (task 031, ADR-015).</summary>
public class SourceAdapterModuleTests
{
    // Stands in every value of the synthetic files below.
    private const string Marker = "Zq9Marker";

    [Fact]
    public void AddOnboardingJob_RegistersTheAdaptersByName_WithoutSqlConfiguration()
    {
        using var services = new ServiceCollection()
            .AddLogging()
            .AddOnboardingJob(new ConfigurationBuilder().Build())
            .BuildServiceProvider();

        services.GetRequiredService<SourceAdapterRegistry>().Names.Should().Equal("canonical", "csv", "excel", "json", "sql");
    }

    [Fact]
    public void AddOnboardingJob_RegistersTheCodeListsAndTheLoadOrder()
    {
        var services = new ServiceCollection().AddOnboardingJob(new ConfigurationBuilder().Build());

        services.Select(service => service.ImplementationType)
            .Should().Contain([typeof(CodeListFunction), typeof(UnmappedCodeValuesCheck), typeof(LoadOrderPlanner)]);
    }

    [Fact]
    public void AddOnboardingJob_RegistersTheUsersMapAndTheOwnerAnswersClient()
    {
        var services = new ServiceCollection().AddOnboardingJob(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Onboarding:Bff:BaseUrl"] = "https://bff.example.test",
            ["Onboarding:Bff:Scope"] = "api://sample/.default",
        }).Build());

        services.Select(service => service.ImplementationType).Should().Contain(
            [typeof(UserRefFunction), typeof(UnresolvedUsersCheck), typeof(UsersMapResolver), typeof(UserMapCounts), typeof(OwnerAnswersClient)]);
        services.Single(service => service.ServiceType == typeof(ICustomerUnitRule)).ImplementationType!.Name.Should().Be("MissingCustomerUnitRule");
        using var provider = services.BuildServiceProvider();
        var settings = provider.GetRequiredService<IOptions<OnboardingBffOptions>>().Value;
        (settings.BaseUrl, settings.Scope).Should().Be(("https://bff.example.test", "api://sample/.default"));
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(OwnerAnswersClient.HttpClientName);
        client.Timeout.Should().Be(TimeSpan.FromMinutes(5), "a call can wait in the route's queue before it is answered");
    }

    [Theory]
    [InlineData(null, null, "sql-server-missing")]
    [InlineData("example.database.windows.net", "soon", "sql-configuration-invalid")]
    public async Task SqlAdapter_FromAJobNotSetUpForIt_RefusesWhenItIsUsed(string? server, string? timeout, string code)
    {
        using var services = new ServiceCollection()
            .AddLogging()
            .AddOnboardingJob(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Onboarding:Sources:Sql:Server"] = server,
                ["Onboarding:Sources:Sql:ConnectTimeoutSeconds"] = timeout,
            }).Build())
            .BuildServiceProvider();
        var adapter = services.GetRequiredService<SourceAdapterRegistry>().Find("sql")!;
        var source = new SourceReference(InMemorySourceFiles.Location, new Dictionary<string, string> { ["database"] = "legacy" }, "sample");

        var act = () => adapter.ReadSchemaAsync(source, CancellationToken.None);

        var refused = (await act.Should().ThrowAsync<SourceReadException>()).Which;
        refused.Code.Should().Be(code);
        refused.ToString().Should().NotContain("soon");
    }

    [Fact]
    public void SourcePrefix_IsTheBatchsSourceFolder_AndNeedsABatch()
    {
        var batch = Guid.Parse("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9");
        var none = () => StagingPaths.SourcePrefix(Guid.Empty);

        StagingPaths.SourcePrefix(batch).Should().Be(InMemorySourceFiles.Location);
        none.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task FileAdapters_CountTheFilesTheirExtensionLeavesOut_WithoutANameOfOne()
    {
        var files = new InMemorySourceFiles()
            .Add("a.csv", "a\n1\n").Add("a.json", "[]").Add("a.xlsx", Workbooks.One([Xl.Text("a")]))
            .Add($"{Marker}.xls", "no").Add($"{Marker}/old.docx", "no");
        var logs = new TestLogs();

        await new CsvSourceAdapter(files, logs.For<CsvSourceAdapter>()).RowsAsync("a");
        await new JsonSourceAdapter(files, logs.For<JsonSourceAdapter>()).RowsAsync("a");
        await new ExcelSourceAdapter(files, logs.For<ExcelSourceAdapter>()).RowsAsync("Sheet1");

        logs.Lines.Should().HaveCount(3).And.OnlyContain(line => line.EndsWith("SkippedFiles=4") && !line.Contains(Marker));
    }

    [Fact]
    public async Task Adapters_OverFilesWithBadRows_PutNoValueInALogLineAReasonOrAnError()
    {
        var tables = new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries);
        var table = tables.All[0];
        var columns = CanonicalFormatGenerator.Columns(table);
        var files = new InMemorySourceFiles()
            .Add("a.csv", $"a,b\n{Marker},{Marker}\n{Marker}\n\"{Marker}\"{Marker},1\n\"{Marker},2\n")
            .Add("b.xlsx", Workbooks.One(
                [Xl.Text("a"), Xl.Text("b")], [Xl.Text(Marker), Xl.Error], [Xl.Text(Marker), Xl.Text(Marker), Xl.Text(Marker)]))
            .Add("c.jsonl", $"{{\"a\":\"{Marker}\"}}\n{{\"a\":{Marker}}}\n{{\"a\":{{\"b\":\"{Marker}\"}}}}\n\"{Marker}\"\n")
            .Add("d.json", $"[{{\"a\":\"{Marker}\"}},{{\"a\":\"{Marker}\" {Marker}}}]")
            .Add("canonical/t.csv", string.Join(',', columns) + $"\n{Marker}\n")
            .Add("canonical/manifest.json",
                $"{{\"formatVersion\":1,\"sourceSystem\":\"sample\",\"tables\":[{{\"table\":\"{table.Table}\",\"file\":\"t.csv\",\"rows\":5}}]}}");
        var logs = new TestLogs();
        var said = new List<string>();

        var readings = new (ISourceAdapter Adapter, string Location)[]
        {
            (new CsvSourceAdapter(files, logs.For<CsvSourceAdapter>()), InMemorySourceFiles.Location),
            (new ExcelSourceAdapter(files, logs.For<ExcelSourceAdapter>()), InMemorySourceFiles.Location),
            (new JsonSourceAdapter(files, logs.For<JsonSourceAdapter>()), InMemorySourceFiles.Location),
            (new CanonicalFormatSourceAdapter(files, tables, logs.For<CanonicalFormatSourceAdapter>()), InMemorySourceFiles.Location + "canonical/"),
        };
        foreach (var (adapter, location) in readings)
        {
            var source = new SourceReference(location, new Dictionary<string, string>(), "sample");
            foreach (var set in (await adapter.ReadSchemaAsync(source, CancellationToken.None)).Sets)
            {
                // The canonical folder lies below the location the others read.
                await foreach (var row in adapter.StreamRowsAsync(source, set.Name, CancellationToken.None))
                {
                    if (row.Error is { } error)
                    {
                        said.Add($"{error.Location} {error.Code} {error.Reason}");
                    }
                }
            }
        }

        // A value as a bad option or a bad manifest member is not said either.
        files.Add("canonical/manifest.json", $"{{\"formatVersion\":1,\"sourceSystem\":\"{Marker}\",\"tables\":[]}}");
        foreach (var act in new Func<Task>[]
        {
            () => readings[0].Adapter.SetsAsync(("encoding", Marker)),
            () => readings[0].Adapter.SetsAsync(("delimiter", Marker)),
            () => readings[3].Adapter.ReadSchemaAsync(new SourceReference(readings[3].Location, new Dictionary<string, string>(), "sample"), CancellationToken.None),
        })
        {
            said.Add((await act.Should().ThrowAsync<SourceReadException>()).Which.ToString());
        }

        said.Should().HaveCountGreaterThan(10);
        logs.Lines.Should().HaveCountGreaterThan(4);
        said.Concat(logs.Lines).Should().NotContain(line => line.Contains(Marker, StringComparison.OrdinalIgnoreCase));
    }
}
