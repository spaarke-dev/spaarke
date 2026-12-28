using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// The report section of the source users the run could not take, per code, each with its count. One of them keeps the batch from being
/// Validated. Where a code had more users than are kept (<see cref="ValueCounts"/>), <c>leftOut</c> states per code how many rows named one
/// of the others. The rows themselves are the map stage's findings. After a run that stopped because entries of the map were not told, it
/// holds those entries by cause, without a count: no row was mapped.
/// </summary>
internal sealed class UnresolvedUsersCheck(IStagingStore staging) : IValidationCheck
{
    public string SectionName => "unresolvedUsers";

    /// <exception cref="StageRefusedException">The counts are not whole: a map stage that broke off must not read as "all resolved".</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var staged = StagingPaths.MappedTable(context.MapRunId, UserMapCounts.StagedTable);
        var counts = new List<(string? User, string Code, bool Shortened, long? Count)>();
        long? stated = null;
        await foreach (var row in staging.ReadRowsAsync(context.BatchId, StagingArea.Mapped, staged, ct: ct).ConfigureAwait(false))
        {
            if (stated is not null)
            {
                throw new StageRefusedException(StageCodes.StagedRowsDiffer);
            }

            if (row.TryGetValue(UserMapCounts.RowsColumn, out var rows))
            {
                stated = (long)rows!;
                continue;
            }

            var code = (string)row[UserMapCounts.CodeColumn]!;
            counts.Add(row.TryGetValue(ValueCounts.LeftOutColumn, out var leftOut)
                ? (null, code, false, (long)leftOut!)
                : ((string)row[UserMapCounts.UserColumn]!, code, row.ContainsKey(ValueCounts.ShortenedColumn), row.GetValueOrDefault(UserMapCounts.CountColumn) as long?));
        }

        if (stated != counts.Count)
        {
            throw new StageRefusedException(StageCodes.StagedRowsDiffer);
        }

        var content = new JsonObject();
        foreach (var code in counts.GroupBy(count => count.Code).OrderBy(code => code.Key, StringComparer.Ordinal))
        {
            content[code.Key] = new JsonArray([.. code.Where(count => count.User is not null)
                .OrderBy(count => count.User, StringComparer.Ordinal).ThenBy(count => count.Shortened)
                .Select(count => (JsonNode)User(count.User!, count.Shortened, count.Count))]);
        }

        if (counts.Where(count => count.User is null).ToList() is { Count: > 0 } others)
        {
            content[ValueCounts.LeftOutColumn] = new JsonObject(others.OrderBy(count => count.Code, StringComparer.Ordinal)
                .Select(count => KeyValuePair.Create(count.Code, (JsonNode?)count.Count)));
        }

        return new ValidationCheckResult(content, counts.Count > 0);

        static JsonObject User(string user, bool shortened, long? count)
        {
            var entry = new JsonObject { [UserMapCounts.UserColumn] = user };
            if (count is { } rows)
            {
                entry[UserMapCounts.CountColumn] = rows;
            }

            if (shortened)
            {
                entry[ValueCounts.ShortenedColumn] = true;
            }

            return entry;
        }
    }
}
