using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>What one type value and one id value of the ADR-024 regarding pair amount to (<see cref="RegardingPair.Of"/>).</summary>
internal enum RegardingPairShape
{
    /// <summary>Neither half is supplied.</summary>
    None,

    /// <summary>A type and no id.</summary>
    TypeOnly,

    /// <summary>An id and no type.</summary>
    IdOnly,

    /// <summary>Both supplied, and the type carries an alternate key, so which record type it is cannot be told here.</summary>
    Undecided,

    /// <summary>Both supplied, and one of them names nothing (<see cref="RegardingPair.FaultColumn"/>).</summary>
    Unusable,

    /// <summary>Both supplied and readable: <see cref="RegardingPair.TypeId"/> and <see cref="RegardingPair.RecordId"/>.</summary>
    Whole,
}

/// <summary>
/// The one reading of the ADR-024 regarding pair (<see cref="RecordColumnSets.RegardingPairTypeColumn"/> and
/// <see cref="RecordColumnSets.RegardingPairIdColumn"/>) that contract rows NEW-7 (<see cref="TypeOnlyRegardingPairCheck"/>) and
/// NEW-8 (<see cref="RegardingRecordUrlCheck"/>) both judge, so they cannot disagree on what a pair is.
/// </summary>
/// <param name="Shape">Exactly one shape.</param>
/// <param name="TypeId">For <see cref="RegardingPairShape.Whole"/>, the <c>sprk_recordtype_ref</c> row's id; otherwise empty.</param>
/// <param name="RecordId">For <see cref="RegardingPairShape.Whole"/>, the regarding record's id; otherwise empty.</param>
/// <param name="FaultColumn">For <see cref="RegardingPairShape.Unusable"/>, the column at fault; otherwise null.</param>
internal readonly record struct RegardingPair(RegardingPairShape Shape, Guid TypeId, Guid RecordId, string? FaultColumn)
{
    /// <summary>The catalog table a regarding type refers to.</summary>
    private const string RecordTypeCatalog = "sprk_recordtype_ref";

    /// <summary>
    /// Reads <paramref name="type"/> and <paramref name="id"/>. "Supplied" is <see cref="RowSupply.IsSupplied"/>, and which halves
    /// are supplied is answered first. Then the type: an <see cref="EntityReference"/> to the record type catalog (any case) with an
    /// id; one with key attributes is undecided, an id beside them included, because which of the two the platform follows is not
    /// proven. Then the id: a <see cref="Guid"/>, or text that parses as one after
    /// trimming (any case, braces allowed, as the BFF reads it), and not all zeros.
    /// </summary>
    public static RegardingPair Of(object? type, object? id)
    {
        var hasType = RowSupply.IsSupplied(type);
        var hasId = RowSupply.IsSupplied(id);
        if (!hasType || !hasId)
        {
            return Only(hasType ? RegardingPairShape.TypeOnly : hasId ? RegardingPairShape.IdOnly : RegardingPairShape.None);
        }

        if (type is not EntityReference reference
            || !string.Equals(reference.LogicalName, RecordTypeCatalog, StringComparison.OrdinalIgnoreCase))
        {
            return Unusable(RecordColumnSets.RegardingPairTypeColumn);
        }

        if (reference.KeyAttributes.Count > 0)
        {
            return Only(RegardingPairShape.Undecided);
        }

        if (reference.Id == Guid.Empty)
        {
            return Unusable(RecordColumnSets.RegardingPairTypeColumn);
        }

        return TryReadId(id, out var recordId)
            ? new RegardingPair(RegardingPairShape.Whole, reference.Id, recordId, null)
            : Unusable(RecordColumnSets.RegardingPairIdColumn);
    }

    private static RegardingPair Only(RegardingPairShape shape) => new(shape, Guid.Empty, Guid.Empty, null);

    private static RegardingPair Unusable(string column) => new(RegardingPairShape.Unusable, Guid.Empty, Guid.Empty, column);

    /// <summary>Whether <paramref name="reference"/> names a record by its id alone. One that also carries key attributes does not:
    /// which of the two the platform follows is not proven.</summary>
    internal static bool NamesById(EntityReference reference) => reference.Id != Guid.Empty && reference.KeyAttributes.Count == 0;

    /// <summary>The id half as the text its column holds: text as it is, a <see cref="Guid"/> written out, none for none. False for a
    /// value of any other kind.</summary>
    internal static bool TryIdText(object? value, out string? text)
    {
        text = value is Guid id ? id.ToString("D") : value as string;
        return text is not null || value is null;
    }

    /// <summary>The record id in <paramref name="value"/>, read as <see cref="Of"/> reads the id half; false when it names no
    /// record.</summary>
    internal static bool TryReadId(object? value, out Guid id)
    {
        id = value is Guid given ? given : Guid.Empty;
        if (value is string text && !Guid.TryParse(text.Trim(), out id))
        {
            return false;
        }

        return id != Guid.Empty;
    }
}
