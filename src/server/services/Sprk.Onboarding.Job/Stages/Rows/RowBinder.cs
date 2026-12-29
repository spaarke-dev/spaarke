using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;

namespace Sprk.Onboarding.Job.Stages.Rows;

/// <summary>What a parent key names: a record of Dataverse or a row of the batch, never both. The default is neither.</summary>
internal readonly record struct ParentTarget(Guid? Record, BatchParentId? Row);

/// <summary>A lookup that is not among the bound columns: its column, the table it points at and the parent.</summary>
internal readonly record struct BoundParent(string Column, string Table, ParentTarget Parent);

/// <summary>One staged row as SDK values.</summary>
/// <param name="Columns">The columns that a create of the row sets, by name. Empty when a column was refused. While <paramref name="BatchParents"/>
/// or <paramref name="Deferred"/> holds a lookup, the row names more than these columns do.</param>
/// <param name="BatchParents">The lookups to a row of the batch that the create needs.</param>
/// <param name="Deferred">The lookups of the second pass, to a record or to a row of the batch.</param>
/// <param name="Creator">The user that the source's creator stands for, or null.</param>
/// <param name="Refusals">The columns that did not bind, each with its code. A row with one is not to be written.</param>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="Entity"/>. Extension: it holds neither a parent without an
/// id nor a refusal, and making one is for the code that writes. Cost of doing nothing: a column that did not bind is left out of a write
/// unnoticed.</remarks>
internal sealed record BoundRow(
    IReadOnlyDictionary<string, object> Columns, IReadOnlyList<BoundParent> BatchParents, IReadOnlyList<BoundParent> Deferred, Guid? Creator,
    IReadOnlyList<(string Column, string Code)> Refusals);

/// <summary>
/// Makes the SDK values of a mapped row: the one conversion of a staged value for the validation stage and the load. It reads nothing and
/// logs nothing. A blank value, a member that starts with <c>$</c> and a column the writer sets itself are not bound, and no lookup is a
/// reference by alternate key.
/// </summary>
/// <remarks>
/// <para><b>Dates.</b> A staged date is the day and time the source shows, with its offset. A date-only column gets the day as written, a
/// user-local column the moment in UTC, a time-zone-independent column the time as written. The range of Dataverse is judged on that value.
/// A column that states no behaviour takes no date.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="MappedValueFit"/> judges an SDK value, and this asks it.
/// Extension: it takes no staged text and knows no parent. Cost of doing nothing: the check and the load convert a value each in its own
/// way.</para>
/// </remarks>
internal static class RowBinder
{
    /// <summary>Makes the values of one row.</summary>
    /// <param name="row">The row as it is staged.</param>
    /// <param name="columns">The table's column metadata.</param>
    /// <param name="lookups">The lookups of the table's descriptor, by column.</param>
    /// <param name="parents">What the row's parent keys name, by lookup column. Which keys it has is <see cref="Validate.ParentKeys"/>'s to say; a
    /// key without an entry has no parent.</param>
    public static BoundRow Bind(
        IReadOnlyDictionary<string, object?> row, IReadOnlyDictionary<string, ColumnMetadata> columns,
        IReadOnlyDictionary<string, ParentLookup> lookups, IReadOnlyDictionary<string, ParentTarget> parents)
    {
        Dictionary<string, object> bound = new(StringComparer.Ordinal);
        List<BoundParent> batchParents = [];
        List<BoundParent> deferred = [];
        List<(string Column, string Code)> refusals = [];
        var errorPrefix = MappedRowMembers.Error(string.Empty);
        foreach (var (member, value) in row.OrderBy(member => member.Key, StringComparer.Ordinal))
        {
            if (member.StartsWith(errorPrefix, StringComparison.Ordinal))
            {
                refusals.Add((member[errorPrefix.Length..], (string)value!));
                continue;
            }

            if (member[0] == '$' || LandingColumns.WriterOwned.Contains(member) || TransformValues.Trimmed(value) is null)
            {
                continue;
            }

            var lookup = lookups.GetValueOrDefault(member);
            var (refusal, converted) = Convert(row, member, value!, columns, lookup);
            if (refusal is not null)
            {
                refusals.Add((member, refusal));
            }
            else if (lookup is null)
            {
                bound[member] = converted!;
            }
            else
            {
                // A lookup by id has its record; the value of any other is a text that names the parent.
                var parent = IsById(row, member, lookup)
                    ? new ParentTarget(((EntityReference)converted!).Id, null)
                    : parents.GetValueOrDefault(member);
                if ((parent.Record is null) == (parent.Row is null) || parent.Record == Guid.Empty)
                {
                    refusals.Add((member, StageCodes.ParentMissing));
                }
                else if (lookup.Deferred)
                {
                    deferred.Add(new BoundParent(member, lookup.TargetTable, parent));
                }
                else if (parent.Row is not null)
                {
                    batchParents.Add(new BoundParent(member, lookup.TargetTable, parent));
                }
                else
                {
                    bound[member] = new EntityReference(lookup.TargetTable, parent.Record!.Value);
                }
            }
        }

        var creator = row.GetValueOrDefault(MappedRowMembers.CreatorId) is string text && Guid.TryParseExact(text, "D", out var id) ? id : (Guid?)null;
        return new BoundRow(refusals.Count > 0 ? new Dictionary<string, object>() : bound, batchParents, deferred, creator, refusals);
    }

    /// <summary>
    /// Why the column does not take the staged value, or null when it does. A parent key is judged by the table its lookup points at, not by
    /// the parent.
    /// </summary>
    /// <param name="row">The row that holds the value.</param>
    /// <param name="column">The column.</param>
    /// <param name="value">The staged value.</param>
    /// <param name="columns">The table's column metadata.</param>
    /// <param name="lookup">The column's lookup, or null when it is none.</param>
    public static string? Refusal(
        IReadOnlyDictionary<string, object?> row, string column, object value, IReadOnlyDictionary<string, ColumnMetadata> columns,
        ParentLookup? lookup) => Convert(row, column, value, columns, lookup).Refusal;

    private static (string? Refusal, object? Value) Convert(
        IReadOnlyDictionary<string, object?> row, string column, object value, IReadOnlyDictionary<string, ColumnMetadata> columns,
        ParentLookup? lookup)
    {
        var metadata = columns.GetValueOrDefault(column);
        var type = metadata?.AttributeType;

        // A value that has no form for the column's type stays as it is, and is then of the wrong type. No staged value is a multi-select.
        var bound = value;
        if (lookup is not null)
        {
            bound = Reference(value, lookup.TargetTable, IsById(row, column, lookup));
        }
        else if (type is "Picklist" or "State" or "Status" && value is long and >= int.MinValue and <= int.MaxValue)
        {
            bound = new OptionSetValue((int)(long)value);
        }
        else if (type is "DateTime" && TransformValues.Moment(value) is { } moment)
        {
            if (DateOf(moment, metadata!.DateTimeBehavior) is not { } given)
            {
                return (FieldMappingReason.ColumnNotWritable, null);
            }

            if (!IsInRange(DateOnly.FromDateTime(given)))
            {
                return (FieldMappingReason.ValueOutOfRange, null);
            }

            bound = given;
        }

        return MappedValueFit.Check(columns, column, bound, MappedValueOperation.Create);
    }

    /// <summary>What a date column of <paramref name="behaviour"/> gets of a staged date, or null when the behaviour is none that is known.</summary>
    public static DateTime? DateOf(DateTimeOffset date, string? behaviour) => behaviour switch
    {
        "DateOnly" => date.Date,
        "UserLocal" => date.UtcDateTime,
        "TimeZoneIndependent" => date.DateTime,
        _ => null,
    };

    /// <summary>Whether a date column of <paramref name="behaviour"/> takes a date at all.</summary>
    public static bool TakesDates(string? behaviour) => DateOf(default, behaviour) is not null;

    /// <summary>Whether the value is the record's id: a reference table's row, or a person who is a contact's id.</summary>
    private static bool IsById(IReadOnlyDictionary<string, object?> row, string column, ParentLookup lookup) =>
        lookup.Reference || row.GetValueOrDefault(MappedRowMembers.UserKind(column)) is string kind && kind == MappedRowMembers.ContactKind;

    /// <summary>A reference with the id that the text states, or without an id when the text is a key.</summary>
    private static object Reference(object value, string table, bool isId) => value switch
    {
        string text when isId => Guid.TryParseExact(text, "D", out var id) ? new EntityReference(table, id) : value,
        string { Length: > 0 } => new EntityReference(table),
        _ => value,
    };

    private static bool IsInRange(DateOnly day) => day >= TriggerPolicyRequest.MinDate && day <= TriggerPolicyRequest.MaxDate;
}
