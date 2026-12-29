using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Staging;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The mapped rows of one table as the map stage stages them, and the summary that states them. All data is synthetic.</summary>
internal sealed class MappedRowsFixture
{
    public const string Table = "sprk_matter";
    public static readonly Guid Batch = Guid.Parse("03400000-0000-4000-8000-0000000000b1");
    public static readonly Guid MapRun = Guid.Parse("03400000-0000-4000-8000-0000000000c1");
    public static readonly Guid ExtractRun = Guid.Parse("03400000-0000-4000-8000-0000000000c2");
    public static readonly string Hash = string.Concat(Enumerable.Repeat("0123456789abcdef", 4));

    public InMemoryStagingStore Staging { get; } = new();

    public MappingSummary Summary { get; private set; } = null!;

    public MappedRowReader Reader => new(Staging);

    public DecisionLists Lists => new(Staging);

    public AcceptedRows Accepted => new(Reader, Lists);

    public static async Task<MappedRowsFixture> WithAsync(int rowsPerPart, params IReadOnlyDictionary<string, object?>[] rows)
    {
        var fixture = new MappedRowsFixture();
        var (parts, count) = await new MappedRowWriter(fixture.Staging, Batch, MapRun, rowsPerPart).WriteAsync(Table, rows.ToAsyncEnumerable(), CancellationToken.None);
        fixture.State(parts, count);
        return fixture;
    }

    /// <summary>Makes the summary state these parts and rows.</summary>
    public void State(int parts, long rows) => Summary = new MappingSummary
    {
        MapRunId = MapRun,
        ExtractRunId = ExtractRun,
        MappingVersion = 3,
        MappingHash = Hash,
        Tables = [new MappedTableCounts(Table, parts, rows, [])],
    };

    public static Dictionary<string, object?> Row(string? id, params (string Name, object? Value)[] members)
    {
        var row = new Dictionary<string, object?> { ["$entity"] = "matters", ["$row"] = 1L, ["sprk_sourceid"] = id };
        foreach (var (name, value) in members)
        {
            row[name] = value;
        }

        return row;
    }

    public static StagedRowPosition At(int part, long row) => new(part, row);

    public Task<StagedDecisionList> DecideAsync(params RowDecision[] decisions) => Lists.WriteAsync(Batch, Table, decisions, CancellationToken.None);

    public async Task<List<AcceptedRow>> AcceptedAsync(params RowDecision[] decisions) =>
        await Accepted.ReadAsync(Batch, Summary, await DecideAsync(decisions), CancellationToken.None).ToListAsync();

    public async Task<AcceptedRowsContent> HashAsync(params RowDecision[] decisions) =>
        await Accepted.HashAsync(Batch, Summary, await DecideAsync(decisions), null, CancellationToken.None);
}
