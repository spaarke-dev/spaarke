using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Onboarding.Job.Registry;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Registry;

/// <summary>Task 030 (spec FR-11): a plug-in of each kind is added with one registration, and its registry finds it by name.</summary>
public class PlugInRegistryTests
{
    private static ServiceProvider Services(Action<IServiceCollection> register)
    {
        var services = new ServiceCollection().AddOnboardingRegistries();
        register(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task AddOnboardingRegistries_OnePlugInOfEachKind_IsFoundByNameAndRuns()
    {
        var plugIn = new EverySeam("sample");
        using var services = Services(s => s
            .AddSingleton<ISourceAdapter>(plugIn).AddSingleton<ITransformFunction>(plugIn).AddSingleton<IQualityRule>(plugIn)
            .AddSingleton<IValidationCheck>(plugIn).AddSingleton<IProfileContributor>(plugIn));

        var adapter = services.GetRequiredService<SourceAdapterRegistry>().Find("sample")!;
        var source = new SourceReference("rows.csv", new Dictionary<string, string>());
        (await adapter.ReadSchemaAsync(source, default)).Sets.Single().Columns.Should().Equal("Id");
        var rows = new List<SourceRow>();
        await foreach (var row in adapter.StreamRowsAsync(source, "rows", default))
        {
            rows.Add(row);
        }

        rows.Should().HaveCount(2);
        rows[1].Error!.Code.Should().Be("bad");
        services.GetRequiredService<TransformFunctionRegistry>().Find("sample")!.Apply(["a"]).Value.Should().Be("a");
        services.GetRequiredService<QualityRuleRegistry>().Find("sample")!.Judge(new Dictionary<string, object?>(), []).Should().Be("empty");
        (await services.GetRequiredService<ValidationCheckRegistry>().Find("sample")!.CheckAsync(Guid.Empty, default)).Blocks.Should().BeTrue();
        (await services.GetRequiredService<ProfileContributorRegistry>().Find("sample")!.ProfileAsync(Guid.Empty, default)).Should().ContainKey("rows");
    }

    [Fact]
    public void Registry_SeveralPlugIns_ListsThemInNameOrderAndMatchesTheExactName()
    {
        var registry = new TransformFunctionRegistry([new EverySeam("upper"), new EverySeam("copy")]);

        registry.Names.Should().Equal("copy", "upper");
        registry.All.Select(f => f.Name).Should().Equal("copy", "upper");
        registry.Find("Copy").Should().BeNull();
        registry.Find("trim").Should().BeNull();
    }

    [Fact]
    public void Registry_TwoPlugInsUnderOneName_RefusesNamingIt()
    {
        var act = () => new ValidationCheckRegistry([new EverySeam("schema"), new EverySeam("schema")]);

        act.Should().Throw<InvalidOperationException>().WithMessage("Duplicate validation check 'schema'*");
    }

    [Fact]
    public void Registry_PlugInWithoutAName_Refuses()
    {
        var act = () => new QualityRuleRegistry([new EverySeam(" ")]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*quality rule EverySeam has no name*");
    }

    /// <summary>A plug-in of every kind.</summary>
    private sealed class EverySeam(string name) : ISourceAdapter, ITransformFunction, IQualityRule, IValidationCheck, IProfileContributor
    {
        public string Name { get; } = name;

        public string SectionName => Name;

        public int MinArguments => 1;

        public int? MaxArguments => 1;

        public Task<SourceSchema> ReadSchemaAsync(SourceReference source, CancellationToken ct) =>
            Task.FromResult(new SourceSchema([new SourceSet("rows", ["Id"])]));

        public async IAsyncEnumerable<SourceRow> StreamRowsAsync(SourceReference source, string sourceSet, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield return new SourceRow(1, new Dictionary<string, object?> { ["Id"] = "1" });
            yield return new SourceRow(2, new Dictionary<string, object?>(), new SourceRowError(source.Location, "bad", "The row has too few columns."));
        }

        public TransformResult Apply(IReadOnlyList<object?> arguments) => TransformResult.Of(arguments[0]);

        public string? Judge(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments) => row.Count == 0 ? "empty" : null;

        public Task<ValidationCheckResult> CheckAsync(Guid batchId, CancellationToken ct) =>
            Task.FromResult(new ValidationCheckResult([], Blocks: true, []));

        public Task<JsonObject> ProfileAsync(Guid batchId, CancellationToken ct) => Task.FromResult(new JsonObject { ["rows"] = 2 });
    }
}
