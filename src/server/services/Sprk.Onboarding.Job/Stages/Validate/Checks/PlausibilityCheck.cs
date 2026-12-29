using System.Text.Json.Nodes;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Registry.QualityRules;
using Sprk.Onboarding.Job.Stages.Map;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>plausibility</c>: every row passes the quality rules of its mapping entity. A row that does not stays in the
/// load and is listed as a warning, under the rule's name as the code. The section also counts the rows that the load leaves to a later pass (<see cref="LaterPassRows"/>).
/// </summary>
/// <remarks>
/// <para><b>Each rule runs once.</b> <see cref="RequiredRule"/> is run by <see cref="SchemaCheck"/> and every other rule here; both tell them
/// apart by <see cref="RequiredRule.RuleName"/>.</para>
/// <para><b>A value a rule cannot compare</b> passes, because a value of the wrong type is a finding of the schema. The member
/// <c>notCompared</c> counts these rows by rule, so a rule that does not fit its column is seen.</para>
/// <para>One pass over a table with such a rule or with rows that may wait, and none over any other. Nothing is read from Dataverse.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="SchemaCheck"/>. Extension: it holds a value against its
/// column, and its section says so. Cost of doing nothing: no rule of a mapping but <c>required</c> is applied.</para>
/// </remarks>
internal sealed class PlausibilityCheck(MappedRowReader rows, QualityRuleRegistry rules) : IValidationCheck
{
    public string SectionName => RequiredChecks.Plausibility;

    /// <exception cref="StageRefusedException">The mapped rows are not those of the summary.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var byEntity = context.Definition.QualityRules.ToDictionary(
            quality => quality.Key,
            quality => quality.Value.Checks.Where(check => check.Rule != RequiredRule.RuleName).Select(check => (Check: check, Rule: rules.Find(check.Rule)!)).ToList(), // the loader found each
            StringComparer.Ordinal);
        var tables = new JsonObject();
        var later = new List<JsonNode>();
        foreach (var table in context.Tables)
        {
            var hasRules = context.Definition.Entities.Any(entity => entity.Table == table && byEntity.GetValueOrDefault(entity.Name) is { Count: > 0 });
            var mapped = context.Mapping.Tables!.Single(summary => summary.Table == table);
            var waiting = LaterPassRows.Of(table, context.Definition, mapped.Entities);
            if (hasRules || waiting is { CanTell: true })
            {
                var counts = await JudgeAsync(context, table, byEntity, waiting, report, ct).ConfigureAwait(false);
                if (hasRules)
                {
                    tables[table] = counts;
                }
            }

            later.AddRange(waiting?.ToJson() ?? []);
        }

        return new ValidationCheckResult(new JsonObject { ["tables"] = tables, ["laterPasses"] = new JsonArray([.. later]) }, Blocks: false);
    }

    private async Task<JsonObject> JudgeAsync(
        ValidationContext context, string table, Dictionary<string, List<(QualityCheck Check, IQualityRule Rule)>> byEntity, LaterPassRows? waiting,
        Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var size = context.Mapping.Tables!.Single(summary => summary.Table == table).Rows; // the reader holds them to it
        var counts = new FindingCounts(size);
        var notCompared = new FindingCounts(size);
        await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
        {
            counts.NextRow();
            waiting?.Add(row.Values);
            foreach (var (check, rule) in byEntity.GetValueOrDefault((string)row.Values[MappedRowMembers.Entity]!) ?? [])
            {
                if (rule.Judge(row.Values, check.Arguments) is { } wrong)
                {
                    counts.Warn(check.Name, check.Rule);
                    await report(new RowFinding(
                        table, row.Position, TransformValues.Text(row.Values.GetValueOrDefault(LandingColumns.SourceId)), RowFindingSeverity.Warned,
                        check.Rule, $"Rule {check.Name}: {wrong}")).ConfigureAwait(false);
                }
                else if (!rule.Compares(row.Values, check.Arguments))
                {
                    notCompared.Warn(check.Name, check.Rule);
                }
            }
        }

        var content = counts.ToJson();
        content["notCompared"] = notCompared.ToJson()["findings"]!.DeepClone();
        return content;
    }
}
