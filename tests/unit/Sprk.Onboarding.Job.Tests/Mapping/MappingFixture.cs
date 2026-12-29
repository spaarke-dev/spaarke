using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.CodeLists;
using Sprk.Onboarding.Job.Mapping.SourceTemplates;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Mapping.Versioning;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Registry.QualityRules;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;
using Sprk.Onboarding.Job.Tests.Sources;
using Sprk.Onboarding.Job.Tests.Staging;

namespace Sprk.Onboarding.Job.Tests.Mapping;

/// <summary>
/// The mapping services as the job registers them, over the in-memory staging store. The job's quality rules are registered with the
/// validation stage and not with the mapping, so they are added here, and with them one of the tests' own: it takes one column of the table.
/// </summary>
internal sealed class MappingFixture : IDisposable
{
    private readonly ServiceProvider _services;

    public MappingFixture()
    {
        _services = new ServiceCollection()
            .AddOnboardingRegistries()
            .AddOnboardingMapping()
            .AddOnboardingCodeListsAndLoadOrder()
            .AddOnboardingUsers(new ConfigurationBuilder().Build())
            .AddSingleton<IGenericEntityService>(Dataverse)
            .AddSingleton<TokenCredential>(new FakeCredential())
            .AddSingleton<IQualityRule, RequiredRule>()
            .AddSingleton<IQualityRule, RangeRule>()
            .AddSingleton<IQualityRule, OneOfRule>()
            .AddSingleton<IQualityRule, DateOrderRule>()
            .AddSingleton<IQualityRule, SampleRequiredRule>()
            .AddSingleton<IStagingStore>(Staging)
            .AddLogging(logging => logging.AddProvider(Logs))
            .BuildServiceProvider();
    }

    public static string FixtureFolder { get; } = Path.Combine(AppContext.BaseDirectory, "Mapping", "Fixtures");

    /// <summary>The synthetic definition that uses every part of the format, with LF line ends.</summary>
    public static string Definition { get; } =
        File.ReadAllText(Path.Combine(FixtureFolder, "definition.yaml")).Replace("\r\n", "\n", StringComparison.Ordinal);

    public InMemoryStagingStore Staging { get; } = new();

    public TestLogs Logs { get; } = new();

    public ReadOnlyDataverse Dataverse { get; } = new();

    public T Get<T>()
        where T : notnull => _services.GetRequiredService<T>();

    public MappingDefinitionLoader Loader => _services.GetRequiredService<MappingDefinitionLoader>();

    public TransformFunctionRegistry Functions => _services.GetRequiredService<TransformFunctionRegistry>();

    public MappingVersionStore Versions => _services.GetRequiredService<MappingVersionStore>();

    public SourceTemplateLoader Templates => new(Loader, Path.Combine(FixtureFolder, "SourceTemplates"));

    /// <summary>The definition with the one place that reads <paramref name="text"/> changed.</summary>
    public static string With(string text, string replacement)
    {
        var parts = Definition.Split(text);
        return parts.Length == 2
            ? string.Join(replacement, parts)
            : throw new ArgumentException($"The definition holds the text {parts.Length - 1} times: {text}", nameof(text));
    }

    /// <summary>The 1-based line of <paramref name="yaml"/> on which <paramref name="text"/> first stands.</summary>
    public static int LineOf(string yaml, string text) =>
        1 + yaml[..yaml.IndexOf(text, StringComparison.Ordinal)].Count(c => c == '\n');

    public void Dispose() => _services.Dispose();

    private sealed class SampleRequiredRule : IQualityRule
    {
        public string Name => "sample_required";

        public IReadOnlyList<string> CheckArguments(TableDescriptor table, IReadOnlyList<string> arguments) =>
            arguments.Count == 1 && table.Holds(arguments[0]) ? [] : ["it takes one column of the table"];

        public IReadOnlyList<string> ColumnsOf(IReadOnlyList<string> arguments) => arguments;

        public string? Judge(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments) =>
            row.GetValueOrDefault(arguments[0]) is null ? "missing" : null;
    }
}
