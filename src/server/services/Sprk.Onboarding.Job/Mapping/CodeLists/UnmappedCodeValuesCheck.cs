using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.CodeLists;

/// <summary>
/// The report section of the values the code lists lacked, per list, each with its count (spec FR-07), and the number of blank values of
/// the list. An unmapped value keeps the batch from being Validated; a value that took a default and a blank one do not. Where a list had
/// more values than are kept (<see cref="ValueCounts"/>), <c>leftOut</c> states per outcome how many rows held one of the others. The rows
/// themselves are the map stage's findings.
/// </summary>
internal sealed class UnmappedCodeValuesCheck(IStagingStore staging) : IValidationCheck
{
    public string SectionName => "unmappedCodeValues";

    /// <exception cref="StageRefusedException">The counts are not whole: a map stage that broke off must not read as "nothing unmapped".</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var staged = StagingPaths.MappedTable(context.MapRunId, CodeListCounts.StagedTable);
        var counts = new List<(string List, string Outcome, string? Value, bool Shortened, long Count)>();
        long? stated = null;
        await foreach (var row in staging.ReadRowsAsync(context.BatchId, StagingArea.Mapped, staged, ct: ct).ConfigureAwait(false))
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

            var outcome = (string)row[CodeListCounts.OutcomeColumn]!;
            var isLeftOut = row.TryGetValue(ValueCounts.LeftOutColumn, out var leftOut);
            counts.Add((
                (string)row[CodeListCounts.ListColumn]!, outcome,
                isLeftOut || outcome == CodeListCounts.Blank ? null : (string)row[CodeListCounts.ValueColumn]!, // these two rows hold none
                row.ContainsKey(ValueCounts.ShortenedColumn),
                (long)(isLeftOut ? leftOut : row[CodeListCounts.CountColumn])!));
        }

        if (stated != counts.Count)
        {
            throw new StageRefusedException(StageCodes.StagedRowsDiffer);
        }

        var content = new JsonObject();
        foreach (var list in counts.GroupBy(count => count.List).OrderBy(list => list.Key, StringComparer.Ordinal))
        {
            var section = new JsonObject
            {
                [CodeListCounts.Unmapped] = Values(list, CodeListCounts.Unmapped),
                [CodeListCounts.Defaulted] = Values(list, CodeListCounts.Defaulted),
                [CodeListCounts.Blank] = list.Where(count => count.Outcome == CodeListCounts.Blank).Sum(count => count.Count),
            };
            if (list.Where(count => count.Value is null && count.Outcome != CodeListCounts.Blank).ToList() is { Count: > 0 } others)
            {
                section[ValueCounts.LeftOutColumn] = new JsonObject(others.OrderBy(count => count.Outcome, StringComparer.Ordinal)
                    .Select(count => KeyValuePair.Create(count.Outcome, (JsonNode?)count.Count)));
            }

            content[list.Key] = section;
        }

        return new ValidationCheckResult(content, counts.Any(count => count.Outcome == CodeListCounts.Unmapped));

        static JsonArray Values(IEnumerable<(string List, string Outcome, string? Value, bool Shortened, long Count)> list, string outcome) =>
            new([.. list.Where(count => count.Outcome == outcome && count.Value is not null)
                .OrderBy(count => count.Value, StringComparer.Ordinal).ThenBy(count => count.Shortened)
                .Select(count => (JsonNode)Value(count.Value!, count.Shortened, count.Count))]);

        static JsonObject Value(string value, bool shortened, long count)
        {
            var entry = new JsonObject { [CodeListCounts.ValueColumn] = value, [CodeListCounts.CountColumn] = count };
            if (shortened)
            {
                entry[ValueCounts.ShortenedColumn] = true;
            }

            return entry;
        }
    }
}
