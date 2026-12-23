using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// "A private message is never filed" on the bulk path (fm task 056, owner 2026-11-22; spaarke-data-onboarding-r1 task 015 slice
/// 4d-2), on <c>sprk_communication</c> only: a row that will hold a private reference must hold no filing.
/// </summary>
/// <remarks>
/// <para><b>Private</b> is the one shared rule (<see cref="CoreAncestorTaxonomy.IsPrivateMessage"/>) over the merged row.
/// <b>Filing</b> is any one of <see cref="RecordColumnSets.CommunicationFilingColumns"/>, a derived value included; the thread
/// lookup is not one.</para>
/// <para><b>Judged</b> on a Create, and on an Update whose payload supplies a private reference column or a filing column, over the
/// payload's value else the stored one. So a filing added to a stored private message is refused, and so is a stored filed message
/// marked private. An Update naming neither is not judged.</para>
/// <para><b>Undecided</b> (<see cref="UndecidedCode"/>) when a needed private reference or filing column was not read, or a
/// private reference is bound by alternate key (the shared rule reads that as none). A row that already shows both is refused as
/// filed; a row known to hold no filing is accepted whatever its reference says.</para>
/// <para><b>Code.</b> The BFF's own, <see cref="PrivateContextReference.NotFileableCode"/>. The reason names no value.</para>
/// <para><b>Order.</b> <see cref="Order"/> 270, after the core ancestor stamp (260). A payload that names a private reference
/// column has already been refused by contract rows 1 (200) and 2 (210), so through the registry a row reaches this rule as
/// private only by its stored reference.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>PrivateMessageWriteGuard</c> (before an update)
/// and <c>DirectMessageOwnerStep.ClearPrivateFilingAsync</c> (after the fact); row 2, which refuses the reference columns only.
/// Extension: both BFF members read Dataverse, and row 2 never judges a filing column against a stored reference. Cost of doing
/// nothing: a load could file a stored private message under a matter, showing it to that matter's team.</para>
/// </remarks>
public sealed class PrivateMessageNeverFiledCheck : IRowCheck
{
    /// <summary>The invariant's name.</summary>
    public const string InvariantName = "PrivateMessageNeverFiled";

    /// <summary>Its position among the communication's checks: after <see cref="CoreAncestorStampCheck.Order"/>.</summary>
    public const int Order = 270;

    /// <summary>The check cannot tell whether a private message would be filed: refused.</summary>
    public const string UndecidedCode = "invariant.private_message.undecided";

    /// <summary>The one table a private message lives in.</summary>
    internal const string TableName = "sprk_communication";

    /// <summary>The reference columns that make a communication private.</summary>
    internal static IReadOnlyList<string> ReferenceColumns => PrivateContextReference.All;

    private static readonly IReadOnlyList<string> FilingColumns =
        RecordColumnSets.CommunicationFilingColumns.Order(StringComparer.Ordinal).ToArray();

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (row.Operation.Kind == InvariantOperationKind.Update
            && !ReferenceColumns.Concat(FilingColumns).Any(column => Merge(row, column).Supplied))
        {
            return CheckResult.Accept;
        }

        // Holds the merged reference values for the shared rule; it names no table because it is never written.
        var marker = new Entity();
        string? unreadMarker = null;
        foreach (var column in ReferenceColumns)
        {
            var merged = Merge(row, column);
            if (merged.Unread || merged.Value is EntityReference { KeyAttributes.Count: > 0 } byKey && byKey.Id == Guid.Empty)
            {
                unreadMarker ??= column;
            }

            if (merged.Value is not null)
            {
                marker[column] = merged.Value;
            }
        }

        string? filed = null;
        string? unreadFiling = null;
        foreach (var column in FilingColumns)
        {
            var merged = Merge(row, column);
            if (merged.Value is not null)
            {
                filed ??= column;
            }
            else if (merged.Unread)
            {
                unreadFiling ??= column;
            }
        }

        var isPrivate = CoreAncestorTaxonomy.IsPrivateMessage(TableName, marker);
        if (isPrivate && filed is not null)
        {
            return CheckResult.Reject(PrivateContextReference.NotFileableCode, filed, "A private message cannot be filed.");
        }

        var notFiled = filed is null && unreadFiling is null;
        var notPrivate = !isPrivate && unreadMarker is null;
        return notFiled || notPrivate
            ? CheckResult.Accept
            : CheckResult.Reject(UndecidedCode, unreadMarker ?? unreadFiling,
                "Spaarke could not tell whether this would file a private message, so it is not written.");
    }

    /// <summary>The column as the row will hold it: whether the payload supplies it, its value (null when empty) and whether the
    /// stored value was not read.</summary>
    private static (bool Supplied, object? Value, bool Unread) Merge(InvariantRow row, string column)
    {
        if (row.Row.Attributes.TryGetValue(column, out var value) && RowSupply.IsSupplied(value))
        {
            return (true, value, false);
        }

        var stored = row.Operation.ReadStored(column);
        return (false, stored.Value, stored.State == StoredValueState.Unread);
    }
}
