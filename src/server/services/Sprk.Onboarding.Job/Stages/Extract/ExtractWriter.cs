using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Extract;

/// <summary>
/// Writes one extract run's rows into its own raw tables, in parts of bounded size: a table per source set, and one for the rows that
/// could not be read. Nothing but the rows of the part being written is held, by the store.
/// </summary>
internal sealed class ExtractWriter(IStagingStore staging, Guid batchId, Guid runId, int rowsPerPart)
{
    /// <summary>The unreadable rows held before they are written.</summary>
    private const int ErrorsPerPart = 10_000;

    private readonly List<IReadOnlyDictionary<string, object?>> _errors = [];
    private int _errorPart;

    /// <summary>Stages the rows of <paramref name="set"/> under <paramref name="key"/> and returns its entry for the summary.</summary>
    public async Task<ExtractedSet> CopyAsync(string key, SourceSet set, IAsyncEnumerable<SourceRow> rows, CancellationToken ct)
    {
        long failed = 0;
        var (_, staged) = await RowPartWriter.WriteAsync(
            staging, batchId, StagingArea.Raw, StagingPaths.ExtractTable(runId, key), rowsPerPart, ReadableAsync(), ct).ConfigureAwait(false);
        return new ExtractedSet(key, set.Name, set.Columns, staged, failed, set.ColumnsFromData);

        async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadableAsync()
        {
            await foreach (var row in rows.WithCancellation(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                if (row.Error is not { } error)
                {
                    yield return Numbered(row, set.Columns);
                    continue;
                }

                failed++;
                await AddErrorAsync(key, row.RowNumber, error, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Writes the unreadable rows that are still held.</summary>
    public async Task FlushErrorsAsync(CancellationToken ct)
    {
        if (_errors.Count > 0)
        {
            var table = StagingPaths.ExtractTable(runId, ExtractReader.ErrorsKey);
            await staging.WriteRowsAsync(batchId, StagingArea.Raw, table, _errorPart++, _errors.ToAsyncEnumerable(), ct: ct).ConfigureAwait(false);
            _errors.Clear();
        }
    }

    /// <summary>The row with its number. The stage has refused a source with a column of that name; Add makes sure of it.</summary>
    /// <exception cref="StageRefusedException">The row's columns are not exactly the set's: the summary would name others than it holds.</exception>
    private static Dictionary<string, object?> Numbered(SourceRow row, IReadOnlyList<string> columns)
    {
        if (row.Values.Count != columns.Count)
        {
            throw new StageRefusedException(StageCodes.SourceChanged);
        }

        var staged = new Dictionary<string, object?>(row.Values.Count + 1, StringComparer.Ordinal) { [ExtractReader.RowNumberColumn] = row.RowNumber };
        foreach (var column in columns)
        {
            staged.Add(column, row.Values.TryGetValue(column, out var value) ? value : throw new StageRefusedException(StageCodes.SourceChanged));
        }

        return staged;
    }

    private async Task AddErrorAsync(string key, long rowNumber, SourceRowError error, CancellationToken ct)
    {
        _errors.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [ExtractReader.ErrorSetColumn] = key,
            [ExtractReader.ErrorRowColumn] = rowNumber,
            [ExtractReader.ErrorCodeColumn] = error.Code,
            [ExtractReader.ErrorReasonColumn] = error.Reason,
        });
        if (_errors.Count >= ErrorsPerPart)
        {
            await FlushErrorsAsync(ct).ConfigureAwait(false);
        }
    }
}
