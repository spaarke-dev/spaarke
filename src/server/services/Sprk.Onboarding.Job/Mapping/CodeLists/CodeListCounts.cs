using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.CodeLists;

/// <summary>
/// The values the lists lacked while the rows were mapped: how often each was unmapped or took the default, and, per list, how often the
/// value was blank. Values are compared as the list compares them, and the first spelling met is kept, within the bounds of
/// <see cref="ValueCounts"/> per list and outcome. The map and validation stages are two runs of the job, so the map stage writes the counts
/// to staging under its run id and <see cref="UnmappedCodeValuesCheck"/> reads them there.
/// </summary>
/// <remarks>They are customer values: staging only, never a log line (NFR-07).</remarks>
public sealed class CodeListCounts
{
    /// <summary>The name under which the counts of a map run stand (<see cref="StagingPaths.MappedTable"/>). It is no table of Dataverse.</summary>
    internal const string StagedTable = "code_list_values";

    internal const string ListColumn = "list";
    internal const string OutcomeColumn = "outcome";
    internal const string ValueColumn = "value";
    internal const string CountColumn = ValueCounts.CountColumn;

    /// <summary>The column of the last row, which states how many rows stand before it.</summary>
    internal const string RowsColumn = "rows";

    internal const string Unmapped = "unmapped";
    internal const string Defaulted = "defaulted";

    /// <summary>The outcome of a list's blank values: one row with their count and no value.</summary>
    internal const string Blank = "blank";

    private readonly Lock _gate = new();
    private readonly Dictionary<(string List, string Outcome), ValueCounts> _counts = [];
    private readonly Dictionary<string, long> _blank = new(StringComparer.Ordinal);

    internal void Add(CodeList list, string value, bool defaulted)
    {
        lock (_gate)
        {
            var key = (list.Name, defaulted ? Defaulted : Unmapped);
            if (!_counts.TryGetValue(key, out var values))
            {
                _counts[key] = values = new ValueCounts(CodeList.KeyComparer(list.IgnoreCase));
            }

            values.Add(value);
        }
    }

    internal void AddBlank(CodeList list)
    {
        lock (_gate)
        {
            _blank[list.Name] = _blank.GetValueOrDefault(list.Name) + 1;
        }
    }

    /// <summary>Writes the counts of the map run <paramref name="mapRunId"/> of the batch.</summary>
    public async Task WriteAsync(IStagingStore staging, Guid batchId, Guid mapRunId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(staging);

        List<Dictionary<string, object?>> rows;
        lock (_gate)
        {
            rows = [.. _counts.SelectMany(group => group.Value.Rows(ValueColumn).Select(row => new Dictionary<string, object?>(row)
            {
                [ListColumn] = group.Key.List,
                [OutcomeColumn] = group.Key.Outcome,
            }))];
            rows.AddRange(_blank.Select(list => new Dictionary<string, object?>
            {
                [ListColumn] = list.Key,
                [OutcomeColumn] = Blank,
                [CountColumn] = list.Value,
            }));
        }

        rows.Add(new Dictionary<string, object?> { [RowsColumn] = (long)rows.Count });
        await staging.WriteRowsAsync(
                batchId, StagingArea.Mapped, StagingPaths.MappedTable(mapRunId, StagedTable), 0, rows.ToAsyncEnumerable(), overwrite: true, ct)
            .ConfigureAwait(false);
    }
}
