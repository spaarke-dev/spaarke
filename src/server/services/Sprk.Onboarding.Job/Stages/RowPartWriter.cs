using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages;

/// <summary>
/// Writes a stream of rows into the parts of one staged table: numbered from 0 without a gap, none empty, each of bounded size. Only the
/// rows of the part being written are held, by the store.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: the loop of <see cref="Extract.ExtractWriter"/>, moved here.
/// Extension: that class is bound to the source's rows. Cost of doing nothing: the extract and the map stage each bound their parts in a
/// copy of one loop.</remarks>
internal static class RowPartWriter
{
    /// <summary>The text one part may hold, in characters: wide rows make a part shorter.</summary>
    private const long MaxPartCharacters = 64 * 1024 * 1024;

    /// <summary>Writes <paramref name="rows"/> under <paramref name="table"/>. Without a row nothing is written.</summary>
    /// <returns>How many parts and rows were written.</returns>
    public static async Task<(int Parts, long Rows)> WriteAsync(
        IStagingStore staging, Guid batchId, StagingArea area, string table, int rowsPerPart, IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows,
        CancellationToken ct)
    {
        await using var source = rows.GetAsyncEnumerator(ct);
        var more = await source.MoveNextAsync().ConfigureAwait(false);
        var part = 0;
        long written = 0;
        for (; more; part++)
        {
            written += await staging.WriteRowsAsync(batchId, area, table, part, PartAsync(), ct: ct).ConfigureAwait(false);
        }

        return (part, written);

        async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> PartAsync()
        {
            long count = 0, characters = 0;
            while (more && count < rowsPerPart && characters < MaxPartCharacters)
            {
                ct.ThrowIfCancellationRequested();
                var row = source.Current;
                count++;
                characters += row.Sum(value => value.Key.Length + (value.Value is string text ? text.Length : 0L));
                yield return row;
                more = await source.MoveNextAsync().ConfigureAwait(false);
            }
        }
    }
}
