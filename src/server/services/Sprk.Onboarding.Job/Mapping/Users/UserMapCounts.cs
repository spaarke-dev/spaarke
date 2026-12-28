using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// The source users a run could not take while the rows were mapped: how often each failed a row, by code. A name is compared without
/// regard to case, and the first spelling met is kept. The map stage writes the counts to staging under its run id and
/// <see cref="UnresolvedUsersCheck"/> reads them there, as the code lists' counts go. A run that stopped because the BFF could not tell who
/// an entry is has mapped no row: it writes the entries with their cause in the same place, without a count.
/// </summary>
/// <remarks>They are customer values: staging only, never a log line (NFR-07).</remarks>
public sealed class UserMapCounts
{
    /// <summary>The name under which the counts of a map run stand (<see cref="StagingPaths.MappedTable"/>). It is no table of Dataverse.</summary>
    internal const string StagedTable = "user_ref_values";

    internal const string UserColumn = "user";
    internal const string CodeColumn = "code";
    internal const string CountColumn = "count";

    /// <summary>The column of the last row, which states how many rows stand before it.</summary>
    internal const string RowsColumn = "rows";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Dictionary<string, long>> _counts = new(StringComparer.Ordinal);

    internal void Add(string user, string code)
    {
        lock (_gate)
        {
            if (!_counts.TryGetValue(code, out var users))
            {
                _counts[code] = users = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            }

            users[user] = users.GetValueOrDefault(user) + 1;
        }
    }

    /// <summary>Writes the counts of the map run <paramref name="mapRunId"/> of the batch.</summary>
    public async Task WriteAsync(IStagingStore staging, Guid batchId, Guid mapRunId, CancellationToken ct)
    {
        List<Dictionary<string, object?>> rows;
        lock (_gate)
        {
            rows = [.. _counts.SelectMany(code => code.Value.Select(user => new Dictionary<string, object?>
            {
                [UserColumn] = user.Key,
                [CodeColumn] = code.Key,
                [CountColumn] = user.Value,
            }))];
        }

        await WriteAsync(staging, batchId, mapRunId, rows, ct).ConfigureAwait(false);
    }

    /// <summary>Writes the entries of the map that were not told, each with its cause, under the run <paramref name="runId"/> that asked.</summary>
    internal static Task WriteUndecidedAsync(
        IStagingStore staging, Guid batchId, Guid runId, IEnumerable<(string User, string Cause)> entries, CancellationToken ct) =>
        WriteAsync(staging, batchId, runId, [.. entries.Select(entry => new Dictionary<string, object?>
        {
            [UserColumn] = entry.User,
            [CodeColumn] = entry.Cause,
        })], ct);

    /// <summary>The causes that stand under the run <paramref name="runId"/>, each with the number of its entries. No name is given.</summary>
    internal static async Task<IReadOnlyDictionary<string, long>> CausesAsync(IStagingStore staging, Guid batchId, Guid runId, CancellationToken ct)
    {
        var causes = new SortedDictionary<string, long>(StringComparer.Ordinal);
        await foreach (var row in staging.ReadRowsAsync(batchId, StagingArea.Mapped, StagingPaths.MappedTable(runId, StagedTable), ct: ct).ConfigureAwait(false))
        {
            if (row.GetValueOrDefault(CodeColumn) is string cause)
            {
                causes[cause] = causes.GetValueOrDefault(cause) + 1;
            }
        }

        return causes;
    }

    private static async Task WriteAsync(
        IStagingStore staging, Guid batchId, Guid runId, List<Dictionary<string, object?>> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(staging);

        rows.Add(new Dictionary<string, object?> { [RowsColumn] = (long)rows.Count });
        await staging.WriteRowsAsync(
                batchId, StagingArea.Mapped, StagingPaths.MappedTable(runId, StagedTable), 0, rows.ToAsyncEnumerable(), overwrite: true, ct)
            .ConfigureAwait(false);
    }
}
