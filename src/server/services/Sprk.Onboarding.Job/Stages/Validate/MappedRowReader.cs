using System.Runtime.CompilerServices;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>One mapped row as it is staged: where it stands, and its members (the target columns and those that start with <c>$</c>).</summary>
public sealed record MappedRow(StagedRowPosition Position, IReadOnlyDictionary<string, object?> Values);

/// <summary>Reads the rows a finished map run staged, each with its position. It holds one row at a time.</summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="Extract.ExtractReader"/>. Extension: it is bound to the
/// raw rows and the extract summary, and gives no position. Cost of doing nothing: a missing part goes unnoticed, and a finding or a
/// decision cannot name its row.</remarks>
public sealed class MappedRowReader(IStagingStore staging)
{
    /// <summary>
    /// Streams the rows of the target table <paramref name="table"/>, part by part from 0, in the order they were staged. The rows are to be
    /// relied on only when the stream ends without an exception.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="summary">The summary of the map run, which must be <see cref="MappingSummary.IsFinished"/>.</param>
    /// <param name="table">A table of the summary.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="ArgumentException">The run is not finished, or the summary has no such table.</exception>
    /// <exception cref="StageRefusedException">Staging holds other parts or another number of rows than the summary states.</exception>
    public IAsyncEnumerable<MappedRow> ReadAsync(Guid batchId, MappingSummary summary, string table, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var counts = summary.Tables?.SingleOrDefault(counts => counts.Table == table)
            ?? throw new ArgumentException("The summary states no rows of this table.", nameof(table));
        return RowsAsync(batchId, StagingPaths.MappedTable(summary.MapRunId, table), counts, ct);
    }

    private async IAsyncEnumerable<MappedRow> RowsAsync(
        Guid batchId, string staged, MappedTableCounts counts, [EnumeratorCancellation] CancellationToken ct)
    {
        long rows = 0;
        for (var part = 0; part <= counts.Parts; part++) // the part after the last one is asked for too: it must not be there
        {
            long inPart = 0;
            await foreach (var row in staging.ReadRowsAsync(batchId, StagingArea.Mapped, staged, part, ct).ConfigureAwait(false))
            {
                if (part == counts.Parts || ++rows > counts.Rows)
                {
                    throw new StageRefusedException(StageCodes.StagedRowsDiffer);
                }

                yield return new MappedRow(new StagedRowPosition(part, ++inPart), row);
            }

            if (part < counts.Parts && inPart == 0)
            {
                throw new StageRefusedException(StageCodes.StagedRowsDiffer);
            }
        }

        if (rows != counts.Rows)
        {
            throw new StageRefusedException(StageCodes.StagedRowsDiffer);
        }
    }
}
