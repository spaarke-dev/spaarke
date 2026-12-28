using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// The report section of the source users the run could not take, per code, each with its count. One of them keeps the batch from being
/// Validated. The rows themselves are the map stage's findings. After a run that stopped because entries of the map were not told, it holds
/// those entries by cause, without a count: no row was mapped.
/// </summary>
internal sealed class UnresolvedUsersCheck(IStagingStore staging) : IValidationCheck
{
    public string SectionName => "unresolvedUsers";

    /// <exception cref="StageRefusedException">The counts are not whole: a map stage that broke off must not read as "all resolved".</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var staged = StagingPaths.MappedTable(context.MapRunId, UserMapCounts.StagedTable);
        var counts = new List<(string User, string Code, long? Count)>();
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

            counts.Add(((string)row[UserMapCounts.UserColumn]!, (string)row[UserMapCounts.CodeColumn]!, row.GetValueOrDefault(UserMapCounts.CountColumn) as long?));
        }

        if (stated != counts.Count)
        {
            throw new StageRefusedException(StageCodes.StagedRowsDiffer);
        }

        var content = new JsonObject();
        foreach (var code in counts.GroupBy(count => count.Code).OrderBy(code => code.Key, StringComparer.Ordinal))
        {
            content[code.Key] = new JsonArray([.. code.OrderBy(count => count.User, StringComparer.Ordinal)
                .Select(count => (JsonNode)(count.Count is { } rows
                    ? new JsonObject { [UserMapCounts.UserColumn] = count.User, [UserMapCounts.CountColumn] = rows }
                    : new JsonObject { [UserMapCounts.UserColumn] = count.User }))]);
        }

        return new ValidationCheckResult(content, counts.Count > 0);
    }
}
