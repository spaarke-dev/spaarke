using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Extract;

/// <summary>
/// Writes one extract run's rows into its own raw tables, in parts of bounded size: a table per source set, and one for the rows that
/// could not be read. Nothing but the rows of the part being written is held, by the store.
/// </summary>
internal sealed class ExtractWriter(IStagingStore staging, Guid batchId, Guid runId, int rowsPerPart)
{
    /// <summary>The text one part may hold, in characters: wide rows make a part shorter.</summary>
    private const long MaxPartCharacters = 64 * 1024 * 1024;

    /// <summary>The unreadable rows held before they are written.</summary>
    private const int ErrorsPerPart = 10_000;

    private readonly List<IReadOnlyDictionary<string, object?>> _errors = [];
    private int _errorPart;

    /// <summary>Stages the rows of <paramref name="set"/> under <paramref name="key"/> and returns its entry for the summary.</summary>
    public async Task<ExtractedSet> CopyAsync(string key, SourceSet set, IAsyncEnumerable<SourceRow> rows, CancellationToken ct)
    {
        var table = StagingPaths.ExtractTable(runId, key);
        long staged = 0, failed = 0;
        await using var source = rows.GetAsyncEnumerator(ct);
        var next = await NextReadableAsync().ConfigureAwait(false);
        for (var part = 0; next is not null; part++)
        {
            staged += await staging.WriteRowsAsync(batchId, StagingArea.Raw, table, part, PartAsync(), ct: ct).ConfigureAwait(false);
        }

        return new ExtractedSet(key, set.Name, set.Columns, staged, failed);

        async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> PartAsync()
        {
            long count = 0, characters = 0;
            while (next is { } row && count < rowsPerPart && characters < MaxPartCharacters)
            {
                count++;
                characters += row.Values.Sum(value => value.Key.Length + (value.Value is string text ? text.Length : 0L));
                yield return Numbered(row, set.Columns);
                next = await NextReadableAsync().ConfigureAwait(false);
            }
        }

        async Task<SourceRow?> NextReadableAsync()
        {
            while (await source.MoveNextAsync().ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                if (source.Current.Error is not { } error)
                {
                    return source.Current;
                }

                failed++;
                await AddErrorAsync(key, source.Current.RowNumber, error, ct).ConfigureAwait(false);
            }

            return null;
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
