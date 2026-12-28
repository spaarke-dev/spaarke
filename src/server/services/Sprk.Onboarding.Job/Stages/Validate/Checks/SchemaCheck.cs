using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>schema</c>: every field of every mapped row fits its column (type, length, range, choice), the map stage could map it, and
/// the row passes the quality rules of its mapping entity. A row that does not is rejected. The section counts per table and field; a finding
/// names columns, rules and codes, never a value.
/// </summary>
/// <remarks>
/// <para>One read of the column metadata per table and one pass over its rows. Whether a parent key names a row is another check's question.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="MappedValueFit"/> judges one value, and this asks it. Extension:
/// it knows no staged row. Cost of doing nothing: a value Dataverse refuses is found out while the load writes.</para>
/// </remarks>
internal sealed class SchemaCheck(
    IGenericEntityService dataverse, MappedRowReader rows, TableDescriptorRegistry descriptors, QualityRuleRegistry rules) : IValidationCheck
{
    private const string StagedDateFormat = "yyyy-MM-ddTHH:mm:sszzz"; // what parse_date gives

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
        long checkedRows = 0;
        long rejected = 0;
        var counts = new Dictionary<(string Field, string Code), long>();
        await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
        {
            checkedRows++;
            var isRejected = false;
            var sourceId = TransformValues.Text(row.Values.GetValueOrDefault(LandingColumns.SourceId));
            foreach (var (field, code, reason) in Defects(row.Values, columns, lookups, context.Definition))
            {
                isRejected = true;
                counts[(field, code)] = counts.GetValueOrDefault((field, code)) + 1;
                await report(new RowFinding(table, row.Position, sourceId, RowFindingSeverity.Rejected, code, reason)).ConfigureAwait(false);
            }

            rejected += isRejected ? 1 : 0;
        }

        return new JsonObject
        {
            ["rows"] = checkedRows,
            ["rejected"] = rejected,
            ["findings"] = new JsonArray([.. counts
                .OrderBy(count => count.Key.Field, StringComparer.Ordinal).ThenBy(count => count.Key.Code, StringComparer.Ordinal)
                .Select(count => (JsonNode)new JsonObject { ["field"] = count.Key.Field, ["code"] = count.Key.Code, ["count"] = count.Value })]),
        };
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
            else if (member[0] != '$' && value is not null && Refusal(member, value, columns, lookups.GetValueOrDefault(member), IsContact(row, member)) is { } code)
            {
                yield return (member, code, $"{member}: {Words(code)}");
            }
        }

        var entity = (string)row[MappedRowMembers.Entity]!;
        foreach (var check in definition.QualityRules.GetValueOrDefault(entity)?.Checks ?? [])
        {
            if (rules.Find(check.Rule)!.Judge(row, check.Arguments) is { } wrong) // the loader found each
            {
                yield return (check.Name, check.Rule, $"Rule {check.Name}: {wrong}");
            }
        }
    }

    /// <summary>Whether a person column holds the id of a contact and not the key of a row.</summary>
    private static bool IsContact(IReadOnlyDictionary<string, object?> row, string column) =>
        row.GetValueOrDefault(MappedRowMembers.UserKind(column)) is string kind && kind == MappedRowMembers.ContactKind;

    /// <summary>Why the column does not take the staged value, or null when it does.</summary>
    private static string? Refusal(string column, object value, IReadOnlyDictionary<string, ColumnMetadata> columns, ParentLookup? lookup, bool isContact)
    {
        // A value that has no form for the column's type stays as it is, and is then of the wrong type.
        var type = columns.GetValueOrDefault(column)?.AttributeType;
        var date = type is "DateTime" ? Moment(value) : null;
        var bound = lookup is not null ? Reference(value, lookup.TargetTable, isId: lookup.Reference || isContact)
            : type is "Picklist" or "State" or "Status" ? value is long and >= int.MinValue and <= int.MaxValue ? new OptionSetValue((int)(long)value) : value
            : date?.DateTime ?? value;
        if (date is { } moment && !IsInDateRange(moment))
        {
            return FieldMappingReason.ValueOutOfRange;
        }

        // A parent key is a text that names the row; its lookup is judged by the table it points at.
        return MappedValueFit.Check(columns, column, bound, MappedValueOperation.Create).Refusal;
    }

    private static object Reference(object value, string table, bool isId) =>
        value is string { Length: > 0 } text && (!isId || Guid.TryParseExact(text, "D", out _)) ? new EntityReference(table) : value;

    /// <summary>The day, time and offset the text states, or null when it states none.</summary>
    private static DateTimeOffset? Moment(object value) =>
        value is string text && DateTimeOffset.TryParseExact(text, StagedDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment)
            ? moment
            : null;

    /// <summary>
    /// Whether the date is in the range of Dataverse. A date-only column takes the day shown, any other column the moment, and the metadata
    /// read here does not say which the column is: both have to be in the range.
    /// </summary>
    private static bool IsInDateRange(DateTimeOffset date) =>
        IsInRange(DateOnly.FromDateTime(date.DateTime)) && IsInRange(DateOnly.FromDateTime(date.UtcDateTime));

    private static bool IsInRange(DateOnly day) => day >= TriggerPolicyRequest.MinDate && day <= TriggerPolicyRequest.MaxDate;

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
