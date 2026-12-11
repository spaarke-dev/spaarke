using System.Text.Json;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021 (owner 2026-12-08, notes/decisions.md "IP rules and system principals"): the row an IP check
/// decides on, as plain data: the table and each column the row writes, by logical name. A text column is a
/// <see cref="string"/>, a choice or whole number a <see cref="long"/>, a yes/no a <see cref="bool"/>, a lookup the
/// <see cref="Guid"/> it names, and a cleared column <c>null</c>. It carries no caller and no client, so every IP check is a
/// caller-independent core: the create path registers it as a <see cref="PreWriteRule"/> (<see cref="Rule"/>), the key-field
/// change runs it on the stored row merged with the change, and onboarding's bulk path can call the same code.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="PreWriteRow"/> carries the caller's client and the
/// mapped Web API body, and <c>InvoiceFamilyCoreRecordGuard</c> decides on that body directly. Extension: a pre-write rule
/// needs a caller, which onboarding's system path does not have (owner 2026-12-08), so the IP cores take this caller-free
/// row and <see cref="Rule"/> adapts them to the existing <see cref="PreWriteRule"/> seam instead of a second rule type.
/// Cost of doing nothing: the key-field change and onboarding would each re-implement the IP checks on their own row shape,
/// which the invariant-registry contract (one implementation per invariant) forbids.
/// </remarks>
internal sealed record IpRuleRow(string Table, IReadOnlyDictionary<string, object?> Values)
{
    /// <summary>A caller-independent IP check: the row, a reader for any record the row names, and the answer.</summary>
    /// <param name="row">The row as it will be written.</param>
    /// <param name="read">Reads a record the row names; <c>null</c> means no reader, so a check that needs one fails closed.
    /// A row it returns may lack a column the reader could not see (a caller's read): a check treats a missing column as
    /// undecided, never as empty.</param>
    internal delegate Task<PreWriteResult> Check(IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct);

    /// <summary>The row of a create, from the mapped Web API body the create path writes: plain columns from the body, each
    /// bound lookup by its column, each cleared column as <c>null</c>.</summary>
    internal static IpRuleRow FromMapped(string table, DataverseWriteItemMapper.MappedItem item)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(item);

        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        using (var doc = JsonDocument.Parse(item.JsonBody))
        {
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                // A bind key is a lookup: its value comes from Lookups (or ClearedColumns) below, by its column.
                if (property.Name.Contains('@'))
                    continue;
                values[property.Name] = ValueOf(property.Value);
            }
        }

        foreach (var cleared in item.ClearedColumns)
            values[cleared] = null;
        foreach (var lookup in item.Lookups)
            values[lookup.Column] = lookup.RecordId;

        // Task 025: a lookup column the body binds to two different records keeps only the last one above, so name it: a single-valued
        // lookup (the procedural parent) bound twice is a second parent, never silently a first.
        var conflicting = item.Lookups
            .GroupBy(l => l.Column, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(l => l.RecordId).Distinct().Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new IpRuleRow(table.Trim().ToLowerInvariant(), values) { ConflictingLookups = conflicting };
    }

    /// <summary>
    /// Task 025: the lookup columns the row's body bound to more than one record (<see cref="FromMapped"/>). Empty for a row built
    /// by hand and for a body that binds each lookup once. <see cref="Values"/> holds only one record per column, so a single-valued
    /// lookup that is named twice (a second procedural parent, FR-11) is visible here only.
    /// </summary>
    internal IReadOnlySet<string> ConflictingLookups { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Task 022: the link-type codes (<c>sprk_iplinktype_ref.sprk_code</c>) of the links the right will have, for the one check that
    /// needs them (a filing type's required links, FR-08). <c>null</c> = none supplied: the create path's row carries no links
    /// (links are rows of another table), and a right that needs a link is then created Planned; the key-field change loads the
    /// stored right's links.
    /// </summary>
    internal IReadOnlyCollection<string>? LinkTypeCodes { get; init; }

    /// <summary>
    /// Task 022: a query for the filing types of one IP type, route and filing kind (<see cref="IpFilingTypeReader.CallerSiblings"/>),
    /// for the one check that lists rows instead of reading one by id (a generic filing type where the office has its own,
    /// <see cref="IpErrorCodes.FilingTypeGenericShadowed"/>). <c>null</c> = none: that check then fails closed. The create path sets it
    /// from the pre-write row's caller (<see cref="Rule"/>); the key-field change from the caller it acts for. Like <see cref="LinkTypeCodes"/>
    /// it is context the row's values cannot carry.
    /// </summary>
    internal IpFilingTypeReader.FilingTypeSiblings? FilingTypeSiblings { get; init; }

    /// <summary>
    /// Task 023 c4 slice C: the row's stage and closed reason are the STORED ones, read as context and not written (the key-field
    /// change, <see cref="IpKeyFieldChange.RuleContext"/>). The status check then still checks them but does not refuse a non-routine
    /// close: that close was already written with its Decision Record by the stage change, and this write does not touch it.
    /// <c>false</c> (the create) = the row writes its status.
    /// </summary>
    internal bool StatusIsStored { get; init; }

    /// <summary>
    /// Task 035 (DEF-6): a query for the inventor links already on the row's right or family (<see cref="IpPartyChange.CallerSiblings"/>),
    /// for the one check that decides over a set (an inventor's order is unique per right or family). <c>null</c> = none: that check is
    /// then left to the caller of the core. Like <see cref="FilingTypeSiblings"/> it is context the row's values cannot carry.
    /// </summary>
    internal IpPartyRules.PartySiblings? PartySiblings { get; init; }

    /// <summary>
    /// Task 035 (DEF-6): the id of the stored row this row is the changed form of; <c>null</c> for a create. The set rule counts a
    /// changed row once, in place of its stored form.
    /// </summary>
    internal Guid? SelfId { get; init; }

    /// <summary>
    /// Task 051: a query for the class rows (design items) already on the row's right (<see cref="IpClassDesignRules.CallerSiblings"/>), for
    /// the one check that decides over a set (a one-class or one-design office takes one row per right). <c>null</c> = none: that check
    /// then fails closed. Like <see cref="PartySiblings"/> it is context the row's values cannot carry.
    /// </summary>
    internal IpClassDesignRules.Siblings? ClassDesignSiblings { get; init; }

    /// <summary>Whether the row writes <paramref name="column"/> (a value, a bind or a clear).</summary>
    internal bool Names(string column) => Values.ContainsKey(column);

    /// <summary>The text of <paramref name="column"/>; <c>null</c> when absent, cleared or not text.</summary>
    internal string? Text(string column) => Values.TryGetValue(column, out var v) ? v as string : null;

    /// <summary>The whole-number or choice value of <paramref name="column"/>; <c>null</c> when absent, cleared or not a number.</summary>
    internal long? Number(string column) => Values.TryGetValue(column, out var v)
        ? v switch
        {
            long l => l,
            int i => i,
            _ => null,
        }
        : null;

    /// <summary>The record a lookup <paramref name="column"/> names; <c>null</c> when absent, cleared or empty.</summary>
    internal Guid? Lookup(string column) =>
        Values.TryGetValue(column, out var v) && v is Guid id && id != Guid.Empty ? id : null;

    /// <summary>
    /// <paramref name="check"/> as the create path's <see cref="PreWriteRule"/>: the row is read from the mapped body, and the
    /// reader is the pre-write row's (<see cref="PreWriteRow.Records"/>, as the caller). The core never sees the caller.
    /// </summary>
    internal static PreWriteRule Rule(NamedRule name, Check check)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(check);
        return new PreWriteRule(name, (row, ct) =>
            check(FromMapped(row.Table, row.Item) with
            {
                FilingTypeSiblings = row.Caller is null ? null : IpFilingTypeReader.CallerSiblings(row.Caller),
                PartySiblings = row.Caller is null ? null : IpPartyChange.CallerSiblings(row.Caller),
                ClassDesignSiblings = row.Caller is null ? null : IpClassDesignRules.CallerSiblings(row.Caller),
            }, row.Records, ct));
    }

    /// <summary>What a check's read of a record the row names came to.</summary>
    internal enum ReadState
    {
        /// <summary>The record does not exist.</summary>
        Missing,

        /// <summary>The record exists but its columns could not be read (or there is no reader): a check fails closed.</summary>
        Unreadable,

        /// <summary>The record was read; a column it does not carry is <c>null</c>.</summary>
        Read,
    }

    /// <summary>
    /// Reads <paramref name="columns"/> of a record the row names through <paramref name="read"/>. A caller's read of a record
    /// they may not read comes back with no columns at all (<c>OwnedChildWrite.CallerDisplayRecords</c>), so a row with no
    /// attributes is <see cref="ReadState.Unreadable"/>; an app-only read always carries the primary id column and leaves out a
    /// column whose value is null, so a column the row lacks is <c>null</c>. A reader's fault propagates (the create path
    /// refuses a faulted check; the key-field change maps it to <see cref="IpErrorCodes.CheckFailed"/>).
    /// </summary>
    internal static async Task<(ReadState State, Microsoft.Xrm.Sdk.Entity? Row)> ReadAsync(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, string table, Guid id, string[] columns, CancellationToken ct)
    {
        if (read is null)
            return (ReadState.Unreadable, null);

        var row = await read(table, id, columns, ct).ConfigureAwait(false);
        if (row is null)
            return (ReadState.Missing, null);
        return row.Attributes.Count == 0 ? (ReadState.Unreadable, null) : (ReadState.Read, row);
    }

    private static object? ValueOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number when value.TryGetInt64(out var whole) => whole,
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => value.Clone(),
    };
}
