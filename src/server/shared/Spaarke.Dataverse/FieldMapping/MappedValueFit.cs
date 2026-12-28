using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>The operation a mapped value is written with; it decides which of a column's validity flags is asked.</summary>
public enum MappedValueOperation
{
    /// <summary>The row is created with the value (<see cref="ColumnMetadata.IsValidForCreate"/>).</summary>
    Create,

    /// <summary>An existing row is updated with the value (<see cref="ColumnMetadata.IsValidForUpdate"/>).</summary>
    Update,
}

/// <summary>
/// Whether a mapped value fits its target column, from the column's metadata. Moved from the BFF's <c>MappedTargetFit</c>
/// (field-mapping-server-write-path-r1 tasks 052a and 032b-1), which keeps its name and calls this for an update.
/// The refusals are <see cref="FieldMappingReason"/> codes. Pure.
/// </summary>
public static class MappedValueFit
{
    /// <summary>
    /// The mapped <paramref name="value"/> as the SDK writes it to <paramref name="column"/> of the row's table, or why it is not
    /// written, each a refusal the SDK would otherwise give for the WHOLE write:
    /// <list type="bullet">
    /// <item>the table has no such column, or <paramref name="operation"/> may not set it (unknown counts as not):
    /// <see cref="FieldMappingReason.ColumnNotWritable"/>;</item>
    /// <item>the value is not of a kind the column takes (<see cref="Fits"/>), and for a number column a number that does not
    /// convert to the column's exact CLR type (<see cref="AsNumber"/>): <see cref="FieldMappingReason.ValueTypeMismatch"/>;</item>
    /// <item>text longer than the column: <see cref="FieldMappingReason.ValueTooLong"/>;</item>
    /// <item>a number outside the column's stated range, or a range not stated: <see cref="FieldMappingReason.ValueOutOfRange"/>;</item>
    /// <item>a lookup to a table the column does not take, or targets not stated: <see cref="FieldMappingReason.LookupTableNotAccepted"/>;</item>
    /// <item>an option (or any option of a multi-select) the column does not have, or choices not stated:
    /// <see cref="FieldMappingReason.OptionNotAccepted"/>.</item>
    /// </list>
    /// </summary>
    public static (string? Refusal, object? Value) Check(
        IReadOnlyDictionary<string, ColumnMetadata> columns, string column, object value, MappedValueOperation operation)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (!columns.TryGetValue(column, out var metadata) || !MaySet(metadata, operation))
            return (FieldMappingReason.ColumnNotWritable, null);
        if (metadata.AttributeType is not { } type)
            return (FieldMappingReason.ValueTypeMismatch, null);

        if (IsNumberType(type))
        {
            if (AsNumber(type, value) is not { } number)
                return (FieldMappingReason.ValueTypeMismatch, null);
            return InRange(metadata, number) ? (null, number) : (FieldMappingReason.ValueOutOfRange, null);
        }

        if (!Fits(type, value))
            return (FieldMappingReason.ValueTypeMismatch, null);

        return value switch
        {
            string text when metadata.MaxLength is { } max && text.Length > max => (FieldMappingReason.ValueTooLong, null),
            EntityReference reference when metadata.Targets is not { Count: > 0 } targets
                                           || !targets.Contains(reference.LogicalName, StringComparer.OrdinalIgnoreCase) =>
                (FieldMappingReason.LookupTableNotAccepted, null),
            OptionSetValue option when metadata.OptionValues is not { } choices || !choices.Contains(option.Value) =>
                (FieldMappingReason.OptionNotAccepted, null),
            OptionSetValueCollection options when metadata.OptionValues is not { } choices
                                                  || options.Count == 0 || options.Any(o => o is null || !choices.Contains(o.Value)) =>
                (FieldMappingReason.OptionNotAccepted, null),
            _ => (null, value),
        };
    }

    /// <summary>Whether a mapped SDK value fits a column of <paramref name="attributeType"/> (the Web API's <c>AttributeType</c>).</summary>
    public static bool Fits(string attributeType, object? value) => attributeType switch
    {
        "String" or "Memo" => value is string,
        "Integer" => value is int,
        "BigInt" => value is int or long,
        "Decimal" or "Double" or "Money" => value is int or long or decimal or double or Money,
        "Boolean" => value is bool,
        "Picklist" or "State" or "Status" => value is OptionSetValue,
        "Virtual" => value is OptionSetValueCollection, // a multi-select choice
        "DateTime" => value is DateTime,
        "Lookup" or "Customer" => value is EntityReference,
        _ => false,
    };

    /// <summary>Whether <paramref name="operation"/> may set the column; a flag the metadata does not state is not (fail closed).</summary>
    private static bool MaySet(ColumnMetadata metadata, MappedValueOperation operation) => operation switch
    {
        MappedValueOperation.Create => metadata.IsValidForCreate == true,
        MappedValueOperation.Update => metadata.IsValidForUpdate == true,
        _ => false,
    };

    private static bool IsNumberType(string type) => type is "Integer" or "BigInt" or "Decimal" or "Double" or "Money";

    /// <summary>
    /// A mapped number as the exact CLR type the SDK takes for a column of <paramref name="type"/> — Integer: <see cref="int"/>
    /// (a whole number that fits), BigInt: <see cref="long"/> (likewise), Decimal: <see cref="decimal"/>, Double:
    /// <see cref="double"/>, Money: <see cref="Money"/> (#2124: a Copy keeps the source's value, so a decimal or a Money's
    /// amount must be converted here) — or <c>null</c> when the value is not a number or does not convert. Review K4: a conversion
    /// that overflows is <c>null</c> too, so one extreme number skips one column, never the whole mapping.
    /// </summary>
    private static object? AsNumber(string type, object value)
    {
        decimal? exact;
        try
        {
            exact = value switch
            {
                int whole => whole,
                long big => big,
                decimal number => number,
                Money money => money.Value,
                double real when double.IsFinite(real) => (decimal)real,
                _ => null,
            };
        }
        catch (OverflowException)
        {
            return null; // a double no decimal holds
        }

        if (exact is not { } amount)
            return null;

        try
        {
            return type switch
            {
                "Integer" when decimal.Truncate(amount) == amount && amount is >= int.MinValue and <= int.MaxValue => (int)amount,
                "BigInt" when decimal.Truncate(amount) == amount && amount is >= long.MinValue and <= long.MaxValue => (long)amount,
                "Decimal" => amount,
                "Double" => value is double real ? real : (double)amount,
                "Money" => new Money(amount),
                _ => null,
            };
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Whether a converted number lies within its column's stated range; a range not stated is not (fail closed).</summary>
    private static bool InRange(ColumnMetadata metadata, object number)
    {
        if (metadata.MinValue is not { } min || metadata.MaxValue is not { } max)
            return false;

        return number switch
        {
            int whole => whole >= min && whole <= max,
            long big => big >= min && big <= max,
            decimal amount => amount >= min && amount <= max,
            Money money => money.Value >= min && money.Value <= max,
            double real => real >= (double)min && real <= (double)max,
            _ => false,
        };
    }
}
