using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.CodeLists;

/// <summary>
/// The report section of the values the code lists lacked, per list, each with its count (spec FR-07). An unmapped value keeps the batch
/// from being Validated; a value that took a default does not. The rows themselves are the map stage's findings.
/// </summary>
internal sealed class UnmappedCodeValuesCheck(IStagingStore staging) : IValidationCheck
{
    public string SectionName => "unmappedCodeValues";

    /// <exception cref="StageRefusedException">The counts are not whole: a map stage that broke off must not read as "nothing unmapped".</exception>
    public async Task<ValidationCheckResult> CheckAsync(Guid batchId, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var counts = new List<(string List, string Outcome, string Value, long Count)>();
        long? stated = null;
        await foreach (var row in staging.ReadRowsAsync(batchId, StagingArea.Mapped, CodeListCounts.StagedTable, ct: ct).ConfigureAwait(false))
        {
            if (stated is not null)
            {
                throw new StageRefusedException(StageCodes.StagedRowsDiffer);
            }

            if (row.TryGetValue(CodeListCounts.RowsColumn, out var rows))
            {
                stated = (long)rows!;
                continue;
            }

            counts.Add((
                (string)row[CodeListCounts.ListColumn]!, (string)row[CodeListCounts.OutcomeColumn]!,
                (string)row[CodeListCounts.ValueColumn]!, (long)row[CodeListCounts.CountColumn]!));
        }

        if (stated != counts.Count)
        {
            throw new StageRefusedException(StageCodes.StagedRowsDiffer);
        }

        var content = new JsonObject();
        foreach (var list in counts.GroupBy(count => count.List).OrderBy(list => list.Key, StringComparer.Ordinal))
        {
            content[list.Key] = new JsonObject
            {
                [CodeListCounts.Unmapped] = Values(list, CodeListCounts.Unmapped),
                [CodeListCounts.Defaulted] = Values(list, CodeListCounts.Defaulted),
            };
        }

        return new ValidationCheckResult(content, counts.Any(count => count.Outcome == CodeListCounts.Unmapped));

        static JsonArray Values(IEnumerable<(string List, string Outcome, string Value, long Count)> list, string outcome) =>
            new([.. list.Where(count => count.Outcome == outcome).OrderBy(count => count.Value, StringComparer.Ordinal)
                .Select(count => (JsonNode)new JsonObject { [CodeListCounts.ValueColumn] = count.Value, [CodeListCounts.CountColumn] = count.Count })]);
    }
}
