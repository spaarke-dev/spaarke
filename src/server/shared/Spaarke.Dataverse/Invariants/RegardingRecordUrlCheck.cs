using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row NEW-8 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4d-1): a supplied regarding record URL
/// (<see cref="RecordColumnSets.RegardingRecordUrlColumn"/>) must be, character for character, the relative URL Spaarke itself
/// writes for the record the row's regarding pair names (<see cref="RegardingRecordType.BuildRecordUrl"/>, the id lower-case "D"),
/// on the tables of <see cref="RecordColumnSets.R1RegardingRecordUrlTables"/>.
/// </summary>
/// <remarks>
/// <para><b>Refuse, where the single path rewrites (stated difference).</b> The BFF
/// (<c>RegardingPairWrite.TryAdmitRecordUrl</c>) accepts a non-canonical URL that names the right record (a host, braces, upper
/// case) and stores the canonical form. A check never changes a row, so the bulk path refuses it; the refusal states the expected
/// form. A URL naming another record is refused on both paths.</para>
/// <para><b>When it judges.</b> When the merged row (<see cref="InvariantRow.GetMergedValue"/>) supplies the URL. A blank or
/// whitespace URL counts as absent, and an absent one stays absent. An Update whose payload supplies neither the URL nor either
/// half of the pair is not judged, so a stored row is never refused for its stored URL; one that supplies either is judged on the
/// merged row, so a pair that moves away from the stored URL is refused.</para>
/// <para><b>What it decides.</b> The pair id must be an id (<see cref="Guid.TryParse(string?, out Guid)"/> after trimming: any case,
/// braces allowed, as the BFF reads it). The URL must be the canonical form for that id and some well-formed lower-case table name.
/// Then:
/// <list type="bullet">
/// <item>the pair has a type: the URL's table must be the one the type names, read from the <see cref="RecordTypeTable"/> fact;</item>
/// <item>the pair has no type: nothing names the table, so only the id is compared and the URL's own table stands, as on the single
/// path. No fact is asked for.</item>
/// </list>
/// An absent or malformed id, a type that is not a reference to a catalog row, and a type the catalog does not have (the fact
/// is <see cref="FactState.Absent"/>) name no record, so any URL is refused (<see cref="RecordUrlMismatchCode"/>). A fact that was
/// not loaded refuses the row as undecided (<see cref="UndecidedCode"/>), never accepts it.</para>
/// <para><b>One judgment.</b> <see cref="FactsNeeded"/> and <see cref="Check"/> share <c>Judge</c>, so the key asked for is the key
/// read. A pair a derivation completes after the facts were asked reads as not loaded, so it is undecided (fail closed).</para>
/// <para><b>Tables.</b> <c>sprk_event</c>, <c>sprk_communication</c> and <c>sprk_project</c>: those the BFF's
/// <c>OwnedChildWrite.RegardingRecordUrlRuleApplies</c> answers for, restricted to the R1 tables.</para>
/// <para><b>Order.</b> <see cref="Order"/> 250, after the pair (240): a type-only pair keeps that row's code.</para>
/// <para><b>No value leaves the check.</b> The reasons name the column and the expected form with placeholders, never the row's
/// URL, id or table.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>OwnedChildWrite.DecideRegardingRecordUrlAsync</c>, and
/// the shared URL builder, which this calls. Extension: the BFF's decision reads the catalog itself and rewrites the URL, and the job
/// cannot reference the BFF; the builder formats a URL and judges none. Cost of doing nothing: a bulk load could store a link that
/// opens another record, or another organisation's host, which the single path never stores.</para>
/// </remarks>
public sealed class RegardingRecordUrlCheck : IRowCheck
{
    /// <summary>The invariant's name (contract row NEW-8, "the regarding record URL names the regarding record").</summary>
    public const string InvariantName = "RegardingRecordUrlCanonical";

    /// <summary>Its position among a table's checks: after row NEW-7 (<see cref="TypeOnlyRegardingPairCheck.Order"/>).</summary>
    public const int Order = 250;

    /// <summary>A URL that is not the canonical URL of the record the pair names, or a URL beside a pair that names none.</summary>
    public const string RecordUrlMismatchCode = "invariant.NEW-8.record_url_mismatch";

    /// <summary>The check cannot decide (the type's table was not loaded): refused.</summary>
    public const string UndecidedCode = "invariant.NEW-8.undecided";

    /// <summary>
    /// The fact "which table does this record type name", keyed by the <c>sprk_recordtype_ref</c> row's id; the value is its
    /// <c>sprk_recordlogicalname</c>. The onboarding job's loader fills it.
    /// </summary>
    public static readonly ReferenceFactKind<Guid, string> RecordTypeTable = new("RecordTypeTable");

    /// <summary>The catalog table a regarding type refers to.</summary>
    private const string RecordTypeCatalog = "sprk_recordtype_ref";

    /// <summary>The longest table name read out of a URL (the BFF's <c>TryAdmitRecordUrl</c> bound).</summary>
    private const int MaxTableNameLength = 64;

    /// <summary>The expected form, with placeholders, from the one builder: safe to show, because it holds no row value.</summary>
    private static readonly string ExpectedForm = RegardingRecordType.BuildRecordUrl("{table}", "{lower-case id}");

    private readonly string _table;

    /// <summary>The check for <paramref name="table"/>.</summary>
    /// <param name="table">The table the check is registered for: one of <see cref="RecordColumnSets.R1RegardingRecordUrlTables"/>.</param>
    /// <exception cref="ArgumentException">The record URL rule does not apply to the table.</exception>
    public RegardingRecordUrlCheck(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        if (!RecordColumnSets.R1RegardingRecordUrlTables.Contains(table))
        {
            throw new ArgumentException($"'{table}' is not an R1 table the regarding record URL rule applies to.", nameof(table));
        }

        _table = table;
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Judge(row) is { TypeId: { } typeId } ? [RecordTypeTable.For(typeId)] : [];
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);

        var verdict = Judge(row);
        if (verdict.TypeId is not { } typeId)
        {
            return verdict.Refused ? Mismatch() : CheckResult.Accept;
        }

        var named = refs.Lookup(RecordTypeTable, typeId);
        return named.State switch
        {
            FactState.Present when NamesTheTypesRecord(verdict, named.Value) => CheckResult.Accept,
            FactState.Present or FactState.Absent => Mismatch(),
            _ => CheckResult.Reject(UndecidedCode, RecordColumnSets.RegardingRecordUrlColumn,
                $"Spaarke could not judge this {_table}'s regarding record URL ('{RecordColumnSets.RegardingRecordUrlColumn}'): "
                + "the table its regarding type names was not loaded. It is not written."),
        };
    }

    /// <summary>Whether the URL is, ordinal, the canonical URL of the pair's record in <paramref name="catalogTable"/> (as the
    /// catalog row holds it: trimmed and lower-cased here, as the BFF's <c>CanonicalRecordUrl</c> does).</summary>
    private static bool NamesTheTypesRecord(Verdict verdict, string? catalogTable) =>
        !string.IsNullOrWhiteSpace(catalogTable)
        && string.Equals(verdict.Url, CanonicalUrl(catalogTable.Trim().ToLowerInvariant(), verdict.PairId), StringComparison.Ordinal);

    private static string CanonicalUrl(string table, Guid id) => RegardingRecordType.BuildRecordUrl(table, id.ToString("D"));

    /// <summary>
    /// Everything but the fact: not judged or accepted (the default), refused, or the type whose <see cref="RecordTypeTable"/> fact
    /// decides, with the URL and the pair id to compare.
    /// </summary>
    private static Verdict Judge(InvariantRow row)
    {
        if (!NamesTheUrlOrThePair(row) || row.GetMergedValue(RecordColumnSets.RegardingRecordUrlColumn) is not { } value)
        {
            return default;
        }

        if (value is not string url
            || !TryReadId(row.GetMergedValue(RecordColumnSets.RegardingPairIdColumn), out var pairId)
            || !IsCanonicalForItsOwnTable(url, pairId))
        {
            return Verdict.Refuse;
        }

        return row.GetMergedValue(RecordColumnSets.RegardingPairTypeColumn) switch
        {
            // No type names no table: the URL's own table stands (as the BFF's TryAdmitRecordUrl).
            null => default,
            EntityReference type when type.Id != Guid.Empty
                                      && string.Equals(type.LogicalName, RecordTypeCatalog, StringComparison.OrdinalIgnoreCase)
                => new Verdict(false, type.Id, url, pairId),
            _ => Verdict.Refuse,
        };
    }

    /// <summary>A Create always; an Update only when its payload supplies the URL or either half of the pair.</summary>
    private static bool NamesTheUrlOrThePair(InvariantRow row) =>
        row.Operation.Kind == InvariantOperationKind.Create
        || Supplies(row, RecordColumnSets.RegardingRecordUrlColumn)
        || Supplies(row, RecordColumnSets.RegardingPairIdColumn)
        || Supplies(row, RecordColumnSets.RegardingPairTypeColumn);

    private static bool Supplies(InvariantRow row, string column) =>
        row.Row.Attributes.TryGetValue(column, out var value) && RowSupply.IsSupplied(value);

    /// <summary>The pair id, from the text column's value (or a <see cref="Guid"/>, as the BFF reads one); false when it is no id.</summary>
    private static bool TryReadId(object? value, out Guid id)
    {
        id = value is Guid given ? given : Guid.Empty;
        return (value is not string text || Guid.TryParse(text.Trim(), out id)) && id != Guid.Empty;
    }

    /// <summary>
    /// Whether <paramref name="url"/> is, ordinal, the canonical URL of <paramref name="id"/> in the table it names itself: a
    /// well-formed lower-case logical name. The name is read as what stands where the builder puts the table, so the format has one
    /// owner (<see cref="RegardingRecordType.BuildRecordUrl"/>).
    /// </summary>
    private static bool IsCanonicalForItsOwnTable(string url, Guid id)
    {
        var around = CanonicalUrl("\0", id).Split('\0');
        var length = url.Length - around[0].Length - around[1].Length;
        if (length is <= 0 or > MaxTableNameLength)
        {
            return false;
        }

        var table = url.Substring(around[0].Length, length);
        return DataverseIdentifier.IsTableName(table)
               && !table.Any(char.IsAsciiLetterUpper)
               && string.Equals(url, CanonicalUrl(table, id), StringComparison.Ordinal);
    }

    private CheckResult Mismatch() =>
        CheckResult.Reject(RecordUrlMismatchCode, RecordColumnSets.RegardingRecordUrlColumn,
            $"The regarding record URL ('{RecordColumnSets.RegardingRecordUrlColumn}') of a {_table} must be exactly {ExpectedForm} "
            + "for the record its regarding pair names; send that form, or omit the URL.");

    /// <summary>A judgment before the fact: refused; or the type whose fact decides, with the URL and pair id to compare; or neither
    /// (accepted or not judged).</summary>
    private readonly record struct Verdict(bool Refused, Guid? TypeId, string? Url, Guid PairId)
    {
        public static Verdict Refuse => new(true, null, null, Guid.Empty);
    }
}
