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
    public void AddOnboardingRegistries_OnePlugInOfEachKind_IsFoundByName()
    {
        var plugIn = new EverySeam("sample");
        using var services = Services(s => s
            .AddSingleton<ISourceAdapter>(plugIn).AddSingleton<ITransformFunction>(plugIn).AddSingleton<IQualityRule>(plugIn)
            .AddSingleton<IValidationCheck>(plugIn).AddSingleton<IProfileContributor>(plugIn));

        services.GetRequiredService<SourceAdapterRegistry>().Find("sample").Should().BeSameAs(plugIn);
        services.GetRequiredService<TransformFunctionRegistry>().Find("sample").Should().BeSameAs(plugIn);
        services.GetRequiredService<QualityRuleRegistry>().Find("sample").Should().BeSameAs(plugIn);
        services.GetRequiredService<ValidationCheckRegistry>().Find("sample").Should().BeSameAs(plugIn);
        services.GetRequiredService<ProfileContributorRegistry>().Find("sample").Should().BeSameAs(plugIn);
    }

    [Fact]
    public void TransformResult_OfAnEntryOfAList_KeepsWhichEntryForTheProvenance()
    {
        var result = TransformResult.Of("DDLN", "docket_crosswalk:ab12");

        result.Value.Should().Be("DDLN");
        result.RuleDetail.Should().Be("docket_crosswalk:ab12");
        result.ErrorCode.Should().BeNull();
        result.Reason.Should().BeNull();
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

    /// <summary>A plug-in of every kind. The registries read its names only.</summary>
    private sealed class EverySeam(string name) : ISourceAdapter, ITransformFunction, IQualityRule, IValidationCheck, IProfileContributor
    {
        public string Name { get; } = name;

        public string SectionName => Name;

        public int MinArguments => 0;

        public int? MaxArguments => null;

        public Task<SourceSchema> ReadSchemaAsync(SourceReference source, CancellationToken ct) => throw new NotSupportedException();

        public IAsyncEnumerable<SourceRow> StreamRowsAsync(SourceReference source, string sourceSet, CancellationToken ct) => throw new NotSupportedException();

        public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments) => throw new NotSupportedException();

        public TransformResult Apply(IReadOnlyList<object?> arguments) => throw new NotSupportedException();

        public IReadOnlyList<string> CheckArguments(TableDescriptor table, IReadOnlyList<string> arguments) => throw new NotSupportedException();

        public IReadOnlyList<string> ColumnsOf(IReadOnlyList<string> arguments) => throw new NotSupportedException();

        public string? Judge(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments) => throw new NotSupportedException();

        public Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<JsonObject> ProfileAsync(Guid batchId, CancellationToken ct) => throw new NotSupportedException();
    }
}
