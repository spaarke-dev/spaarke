using System.Text.Json.Nodes;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Registry.QualityRules;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Rows;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>schema</c>: every field of every mapped row fits its column (type, length, range, choice), the map stage could map it, and
/// the row has the values its mapping entity requires (<see cref="RequiredRule"/>). A row that does not is rejected. The section counts per
/// table and field; a finding names columns, rules and codes, never a value.
/// </summary>
/// <remarks>
/// <para>One read of the column metadata per table and one pass over its rows. Whether a parent key names a row is another check's question,
/// and so is every other quality rule (<see cref="PlausibilityCheck"/>).</para>
/// <para>A value is converted and judged as the load converts it (<see cref="RowBinder"/>).</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="RowBinder"/> converts one value, and this asks it. Extension:
/// it counts nothing and makes no findings. Cost of doing nothing: a value Dataverse refuses is found out while the load writes.</para>
/// </remarks>
internal sealed class SchemaCheck(
    IGenericEntityService dataverse, MappedRowReader rows, TableDescriptorRegistry descriptors, QualityRuleRegistry rules) : IValidationCheck
{
    public string SectionName => "schema";

    /// <exception cref="StageRefusedException">The mapped rows are not those of the summary.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var tables = new JsonObject();
        foreach (var table in context.Tables)
        {
            tables[table] = await CheckAsync(context, table, report, ct).ConfigureAwait(false);
        }

        return new ValidationCheckResult(new JsonObject { ["tables"] = tables }, Blocks: false);
    }

    private async Task<JsonObject> CheckAsync(ValidationContext context, string table, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var columns = await dataverse.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
        var lookups = descriptors.Find(table)!.ParentLookups.ToDictionary(lookup => lookup.Column, StringComparer.Ordinal);
        var counts = new FindingCounts(context.Mapping.Tables!.Single(summary => summary.Table == table).Rows); // the reader holds them to it
        await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
        {
            counts.NextRow();
            var sourceId = TransformValues.Text(row.Values.GetValueOrDefault(LandingColumns.SourceId));
            foreach (var (field, code, reason) in Defects(row.Values, columns, lookups, context.Definition))
            {
                counts.Reject(field, code);
                await report(new RowFinding(table, row.Position, sourceId, RowFindingSeverity.Rejected, code, reason)).ConfigureAwait(false);
            }
        }

        return counts.ToJson();
    }

    /// <summary>What is wrong with a row: the column or the rule's name in the mapping, the code and the reason.</summary>
    private IEnumerable<(string Field, string Code, string Reason)> Defects(
        IReadOnlyDictionary<string, object?> row, IReadOnlyDictionary<string, ColumnMetadata> columns,
        Dictionary<string, ParentLookup> lookups, MappingDefinition definition)
    {
        foreach (var (member, value) in row.OrderBy(member => member.Key, StringComparer.Ordinal))
        {
            if (member.StartsWith(MappedRowMembers.Error(string.Empty), StringComparison.Ordinal))
            {
                var column = member[MappedRowMembers.Error(string.Empty).Length..];
                yield return (column, (string)value!, $"The source gives no usable value for {column}.");
            }
            else if (member[0] != '$' && value is not null && RowBinder.Refusal(row, member, value, columns, lookups.GetValueOrDefault(member)) is { } code)
            {
                yield return (member, code, $"{member}: {Words(code)}");
            }
        }

        var entity = (string)row[MappedRowMembers.Entity]!;
        foreach (var check in definition.QualityRules.GetValueOrDefault(entity)?.Checks.Where(check => check.Rule == RequiredRule.RuleName) ?? [])
        {
            if (rules.Find(check.Rule)!.Judge(row, check.Arguments) is { } wrong) // the loader found each
            {
                yield return (check.Name, check.Rule, $"Rule {check.Name}: {wrong}");
            }
        }
    }

    private static string Words(string code) => code switch
    {
        FieldMappingReason.ColumnNotWritable => "the table has no such column, or it cannot be set on a new record.",
        FieldMappingReason.ValueTooLong => "the text is longer than the column.",
        FieldMappingReason.ValueOutOfRange => "the value is outside the column's range.",
        FieldMappingReason.OptionNotAccepted => "the choice has no such value.",
        FieldMappingReason.LookupTableNotAccepted => "the lookup does not point at that table.",
        _ => "the value is not of the column's type.",
    };
}
