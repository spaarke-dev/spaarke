using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Stages.Extract;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>volume</c>: the control totals. Per mapping entity the rows read are those filtered out and those mapped, and they are the
/// rows of its source set as the extract and the profile count them; per table the staged rows are those its entities mapped. Any
/// difference blocks, and so does a source row the extract reports as lost with others. The section also counts the unreadable rows by code
/// and warns per entity of source columns no row shows.
/// </summary>
/// <remarks>
/// It reads the summaries and the extract's error rows; that the staged rows are as many as stated is <see cref="MappedRowReader"/>'s.
/// Component justification (CLAUDE.md section 11): Existing: none compares the stages' counts. Extension: each stage knows its own. Cost of
/// doing nothing: rows can be lost between two stages unseen.
/// </remarks>
internal sealed class VolumeCheck(ExtractReader extracts) : IValidationCheck
{
    /// <summary>The errors that stand for more source rows than one: rows are missing from the set.</summary>
    private static readonly HashSet<string> RowsMissing = [SourceErrorCodes.JsonRestUnread, SourceErrorCodes.RowCountDiffers];

    public string SectionName => "volume";

    /// <exception cref="StageRefusedException">Staging holds another number of error rows than the extract summary states.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var differences = new ReportList();
        long found = 0;
        void Compare(string what, string name, long? expected, long? actual)
        {
            if (expected != actual || expected is null)
            {
                found++;
                differences.Add(new JsonObject { ["what"] = what, ["name"] = name, ["expected"] = expected, ["actual"] = actual });
            }
        }

        var sets = context.Extract.Sets.ToDictionary(set => set.Key, StringComparer.Ordinal);
        var entities = new ReportList();
        var warnings = new ReportList();
        foreach (var table in context.Mapping.Tables!)
        {
            Compare("rows of the table", table.Table, table.Entities.Sum(entity => entity.Mapped), table.Rows);
            foreach (var entity in table.Entities)
            {
                var set = sets.GetValueOrDefault(entity.Set);
                Compare("rows filtered and mapped", entity.Entity, entity.In, entity.Filtered + entity.Mapped);
                Compare("rows of the source set", entity.Entity, set?.Rows, entity.In);
                entities.Add(new JsonObject
                {
                    ["entity"] = entity.Entity,
                    ["table"] = table.Table,
                    ["set"] = set?.Name,
                    ["in"] = entity.In,
                    ["filtered"] = entity.Filtered,
                    ["mapped"] = entity.Mapped,
                    ["withFieldError"] = entity.WithFieldError,
                });
                if (entity.AbsentColumns.Count > 0)
                {
                    warnings.Add(new JsonObject
                    {
                        ["entity"] = entity.Entity,
                        ["absentColumns"] = new JsonArray([.. entity.AbsentColumns.Select(column => (JsonNode)column)]),
                    });
                }
            }
        }

        var mapped = context.Mapping.Tables!.SelectMany(table => table.Entities).Select(entity => entity.Entity).ToHashSet(StringComparer.Ordinal);
        foreach (var entity in context.Definition.Entities.Where(entity => !mapped.Contains(entity.Name)))
        {
            Compare("entity of the mapping", entity.Name, 1, 0);
        }

        var profiled = Profiled(context.Profile);
        foreach (var set in context.Extract.Sets)
        {
            Compare("rows in the profile", set.Name, set.Rows, profiled.GetValueOrDefault(set.Key)?["rows"]?.GetValue<long>());
            Compare("unreadable rows in the profile", set.Name, set.Errors, profiled.GetValueOrDefault(set.Key)?["errors"]?.GetValue<long>());
        }

        var unreadable = new SortedDictionary<(string Set, string Code), long>();
        await foreach (var error in extracts.ReadErrorsAsync(context.BatchId, context.Extract, ct).ConfigureAwait(false))
        {
            unreadable[(error.SetKey, error.Code)] = unreadable.GetValueOrDefault((error.SetKey, error.Code)) + 1;
        }

        var content = new JsonObject
        {
            ["entities"] = entities.ToJson(),
            ["differences"] = differences.ToJson(),
            ["warnings"] = warnings.ToJson(),
            ["unreadable"] = new JsonArray([.. unreadable.Select(count => (JsonNode)new JsonObject
            {
                ["set"] = sets.GetValueOrDefault(count.Key.Set)?.Name,
                ["code"] = count.Key.Code,
                ["count"] = count.Value,
                ["rowsMissing"] = RowsMissing.Contains(count.Key.Code),
            })]),
        };
        return new ValidationCheckResult(content, found > 0 || unreadable.Keys.Any(error => RowsMissing.Contains(error.Code)));
    }

    /// <summary>The source sets of the section <c>generic</c> of the profile, by key.</summary>
    private static Dictionary<string, JsonObject> Profiled(JsonObject profile) =>
        (profile["generic"]?["sets"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(set => set["key"]!.GetValue<string>(), StringComparer.Ordinal);
}
