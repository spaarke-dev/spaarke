using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Map;

/// <summary>
/// Writes one map run's rows into its own tables, one per target table (<see cref="StagingPaths.MappedTable"/>). A row's position is its
/// part and its place there, so the same rows in the same order have the same positions.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="Extract.ExtractWriter"/>. Extension: it writes source sets
/// and unreadable rows to the raw area; the parts are shared (<see cref="RowPartWriter"/>). Cost of doing nothing: no mapped row is
/// staged.</remarks>
internal sealed class MappedRowWriter(IStagingStore staging, Guid batchId, Guid runId, int rowsPerPart)
{
    /// <summary>Stages every row of the target table <paramref name="table"/>, in the order given.</summary>
    /// <returns>How many parts and rows were written.</returns>
    public Task<(int Parts, long Rows)> WriteAsync(string table, IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct) =>
        RowPartWriter.WriteAsync(staging, batchId, StagingArea.Mapped, StagingPaths.MappedTable(runId, table), rowsPerPart, rows, ct);
}
