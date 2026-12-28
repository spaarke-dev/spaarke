using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.CodeLists;

/// <summary>
/// The values the lists lacked while the rows were mapped: how often each was unmapped or took the default. Values are compared as the
/// list compares them, and the first spelling met is kept. The map and validation stages are two runs of the job, so the map stage
/// writes the counts to staging and <see cref="UnmappedCodeValuesCheck"/> reads them there.
/// </summary>
/// <remarks>They are customer values: staging only, never a log line (NFR-07).</remarks>
public sealed class CodeListCounts
{
    /// <summary>The name in the mapped area under which the counts stand. It is no table of Dataverse.</summary>
    internal const string StagedTable = "code_list_values";

    internal const string ListColumn = "list";
    internal const string OutcomeColumn = "outcome";
    internal const string ValueColumn = "value";
    internal const string CountColumn = "count";

    /// <summary>The column of the last row, which states how many rows stand before it.</summary>
    internal const string RowsColumn = "rows";

    internal const string Unmapped = "unmapped";
    internal const string Defaulted = "defaulted";

    private readonly Lock _gate = new();
    private readonly Dictionary<(string List, string Outcome), Dictionary<string, long>> _counts = [];

    internal void Add(CodeList list, string value, bool defaulted)
    {
        lock (_gate)
        {
            var key = (list.Name, defaulted ? Defaulted : Unmapped);
            if (!_counts.TryGetValue(key, out var values))
            {
                _counts[key] = values = new Dictionary<string, long>(CodeList.KeyComparer(list.IgnoreCase));
            }

            values[value] = values.GetValueOrDefault(value) + 1;
        }
    }

    /// <summary>Writes the counts of the batch, replacing those of an earlier run of the stage.</summary>
    public async Task WriteAsync(IStagingStore staging, Guid batchId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(staging);

        List<Dictionary<string, object?>> rows;
        lock (_gate)
        {
            rows = [.. _counts.SelectMany(group => group.Value.Select(value => new Dictionary<string, object?>
            {
                [ListColumn] = group.Key.List,
                [OutcomeColumn] = group.Key.Outcome,
                [ValueColumn] = value.Key,
                [CountColumn] = value.Value,
            }))];
        }

        rows.Add(new Dictionary<string, object?> { [RowsColumn] = (long)rows.Count });
        await staging.WriteRowsAsync(batchId, StagingArea.Mapped, StagedTable, 0, rows.ToAsyncEnumerable(), overwrite: true, ct)
            .ConfigureAwait(false);
    }
}
