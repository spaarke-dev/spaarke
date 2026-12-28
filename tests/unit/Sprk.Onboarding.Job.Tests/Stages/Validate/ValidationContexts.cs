using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Stages.Map;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>What a check is given, for a test of one check.</summary>
internal static class ValidationContexts
{
    /// <summary>The context of a map run without tables, for a check that reads counts only.</summary>
    public static ValidationContext Of(Guid batch, Guid mapRun, MappingDefinition? definition = null, MappingStop? stop = null)
    {
        var extract = Guid.NewGuid();
        return new ValidationContext(
            batch,
            definition ?? Definition(),
            new MappingSummary
            {
                MapRunId = mapRun,
                ExtractRunId = extract,
                MappingVersion = 1,
                MappingHash = MappedRowsFixture.Hash,
                Tables = stop is null ? [] : null,
                Stop = stop,
            },
            new ExtractSummary { RunId = extract, MappingVersion = 1, Sets = [] },
            []);
    }

    public static MappingDefinition Definition(params MappingEntity[] entities) => new()
    {
        Name = "Sample",
        Source = new MappingSource("legacy-ipms", "csv", new Dictionary<string, string>()),
        Entities = entities,
    };

    public static MappingEntity Entity(string name, string table, string source = "CASES") => new() { Name = name, Table = table, Source = source, Fields = [] };
}
