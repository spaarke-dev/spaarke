namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row NEW-8 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4d-1): a supplied regarding record URL
/// (<see cref="RecordColumnSets.RegardingRecordUrlColumn"/>) must be, character for character, the relative URL Spaarke itself
/// writes for the record the row's regarding pair names (<see cref="RegardingRecordType.BuildRecordUrl"/>, the id lower-case "D"),
/// and an Update may not move the pair away from the stored URL, on the tables of
/// <see cref="RecordColumnSets.R1RegardingRecordUrlTables"/>.
/// </summary>
/// <remarks>
/// <para><b>Which pair.</b> The payload's, when it names either half (and always on a Create); otherwise, on an Update, the stored
/// row's. The two are never merged: the bulk writer omits a blank value from an Update and never sends it as a clear. The pair is
/// read by <c>RegardingPair</c>, which row NEW-7 shares. "Supplied" is <see cref="RowSupply.IsSupplied"/>, so a blank or whitespace
/// URL counts as absent.</para>
/// <para><b>The payload supplies the URL.</b> A whole pair asks the <see cref="RecordTypeTable"/> fact, and the URL must be the
/// canonical URL of the pair's record in that table. A pair that names no record (neither half, one half, an unusable half, or a
/// type the catalog does not have) refuses any URL (<see cref="RecordUrlMismatchCode"/>). A pair bound by alternate key, a stored
/// half that was not read, and a fact that was not loaded refuse the row as undecided (<see cref="UndecidedCode"/>).</para>
/// <para><b>No URL.</b> A Create is accepted, and so is an Update whose payload names neither half, so a stored row is never
/// refused for its stored URL. An Update whose payload names the pair is judged against the stored URL:</para>
/// <list type="bullet">
/// <item>the payload's pair is not whole: undecided when bound by alternate key, otherwise a mismatch (row NEW-7 refuses it first
/// in the registry);</item>
/// <item>the stored URL was not read: undecided. It is empty: accepted;</item>
/// <item>a stored half of the pair was not read: undecided;</item>
/// <item>the stored pair equals the payload's (same record type and record): accepted, and the stored URL is left alone, whatever
/// its form (stored rows hold absolute URLs);</item>
/// <item>otherwise the pair changes: the stored URL must already be the new record's canonical URL, or the row is refused
/// (<see cref="StoredUrlDiffersCode"/>) until the payload sends that URL.</item>
/// </list>
/// <para>What was read of the stored row is <see cref="InvariantOperation.ReadStored"/>.</para>
/// <para><b>Refuse, where the single path rewrites (stated difference).</b> The BFF
/// (<c>RegardingPairWrite.TryAdmitRecordUrl</c>) accepts a non-canonical URL that names the right record (a host, braces, upper
/// case) and stores the canonical form; with an id and no type it compares the id only. A check never changes a row, so the bulk
/// path refuses a non-canonical URL and states the expected form; and it refuses any URL beside a pair that is not whole.</para>
/// <para><b>One judgment.</b> <see cref="FactsNeeded"/> and <see cref="Check"/> share <c>Judge</c>, so the key asked for is the key
/// read. A pair a derivation completes after the facts were asked reads as not loaded, so it is undecided (fail closed).</para>
/// <para><b>Tables.</b> <c>sprk_event</c>, <c>sprk_communication</c> and <c>sprk_project</c>: those the BFF's
/// <c>OwnedChildWrite.RegardingRecordUrlRuleApplies</c> answers for, restricted to the R1 tables.</para>
/// <para><b>Order.</b> <see cref="Order"/> 250, after the pair (240): a half pair keeps that row's code.</para>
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

    /// <summary>A sent URL that is not the canonical URL of the record the pair names, or a URL beside a pair that names none; and
    /// an Update that names a pair which is not whole.</summary>
    public const string RecordUrlMismatchCode = "invariant.NEW-8.record_url_mismatch";

    /// <summary>An Update that moves the pair while the stored URL, which it does not replace, names something else.</summary>
    public const string StoredUrlDiffersCode = "invariant.NEW-8.stored_url_differs";

    /// <summary>The check cannot decide (a stored value was not read, the record type is bound by alternate key, or the type's
    /// table was not loaded): refused.</summary>
    public const string UndecidedCode = "invariant.NEW-8.undecided";

    /// <summary>
    /// The fact "which table does this record type name", keyed by the <c>sprk_recordtype_ref</c> row's id; the value is its
    /// <c>sprk_recordlogicalname</c>. The onboarding job's loader fills it.
    /// </summary>
    public static readonly ReferenceFactKind<Guid, string> RecordTypeTable = new("RecordTypeTable");

    private const string AlternateKeyType = "its regarding type is not named by its id alone";

    private const string StoredNotRead = "the stored values it depends on were not read";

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
        var verdict = Judge(row);
        return verdict.AsksTheTable ? [RecordTypeTable.For(verdict.TypeId)] : [];
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);

        var verdict = Judge(row);
        switch (verdict.Kind)
        {
            case VerdictKind.Accept:
                return CheckResult.Accept;
            case VerdictKind.Mismatch:
                return Mismatch(row, verdict.IsOfThePayload);
            case VerdictKind.Undecided:
                return Undecided(verdict.Why!);
        }

        var named = refs.Lookup(RecordTypeTable, verdict.TypeId);
        if (named.State == FactState.Present && NamesTheRecord(verdict, named.Value))
        {
            return CheckResult.Accept;
        }

        return named.State switch
        {
            FactState.Present or FactState.Absent => verdict.Kind == VerdictKind.CompareStoredUrl ? StoredUrlDiffers() : Mismatch(row, isLasting: false),
            _ => Undecided("the table its regarding type names was not loaded"),
        };
    }

    /// <summary>Whether the URL is, ordinal, the canonical URL of the pair's record in <paramref name="catalogTable"/> (as the
    /// catalog row holds it: trimmed and lower-cased here, as the BFF's <c>CanonicalRecordUrl</c> does).</summary>
    private static bool NamesTheRecord(Verdict verdict, string? catalogTable) =>
        !string.IsNullOrWhiteSpace(catalogTable)
        && verdict.Url is string url
        && string.Equals(
            url,
            RegardingRecordType.BuildRecordUrl(catalogTable.Trim().ToLowerInvariant(), verdict.RecordId.ToString("D")),
            StringComparison.Ordinal);

    /// <summary>Everything but the fact: accepted, refused, or the type whose <see cref="RecordTypeTable"/> fact decides, with the
    /// URL (sent or stored) and the record id to compare.</summary>
    private static Verdict Judge(InvariantRow row)
    {
        var sentUrl = Sent(row, RecordColumnSets.RegardingRecordUrlColumn);
        var sentType = Sent(row, RecordColumnSets.RegardingPairTypeColumn);
        var sentId = Sent(row, RecordColumnSets.RegardingPairIdColumn);
        var namesPair = sentType is not null || sentId is not null;
        var isUpdate = row.Operation.Kind == InvariantOperationKind.Update;

        if (sentUrl is not null)
        {
            RegardingPair judged;
            var isOfThePayload = namesPair || !isUpdate;
            if (isOfThePayload)
            {
                judged = RegardingPair.Of(sentType, sentId);
            }
            else if (!TryReadStoredPair(row.Operation, out judged))
            {
                return Verdict.Undecided(StoredNotRead);
            }

            return judged.Shape switch
            {
                RegardingPairShape.Whole => Verdict.Compare(VerdictKind.CompareSentUrl, judged, sentUrl),
                RegardingPairShape.Undecided => Verdict.Undecided(AlternateKeyType),
                _ => Verdict.Mismatch(isOfThePayload),
            };
        }

        if (!isUpdate || !namesPair)
        {
            return Verdict.Accept;
        }

        var next = RegardingPair.Of(sentType, sentId);
        if (next.Shape != RegardingPairShape.Whole)
        {
            return next.Shape == RegardingPairShape.Undecided ? Verdict.Undecided(AlternateKeyType) : Verdict.Mismatch(isOfThePayload: true);
        }

        var storedUrl = row.Operation.ReadStored(RecordColumnSets.RegardingRecordUrlColumn);
        if (storedUrl.State != StoredValueState.Known)
        {
            return storedUrl.State == StoredValueState.KnownEmpty ? Verdict.Accept : Verdict.Undecided(StoredNotRead);
        }

        if (!TryReadStoredPair(row.Operation, out var held))
        {
            return Verdict.Undecided(StoredNotRead);
        }

        return held.Shape == RegardingPairShape.Whole && held.TypeId == next.TypeId && held.RecordId == next.RecordId
            ? Verdict.Accept
            : Verdict.Compare(VerdictKind.CompareStoredUrl, next, storedUrl.Value!);
    }

    /// <summary>The payload's value for <paramref name="column"/>, or null when it does not supply one.</summary>
    private static object? Sent(InvariantRow row, string column) =>
        row.Row.Attributes.TryGetValue(column, out var value) && RowSupply.IsSupplied(value) ? value : null;

    /// <summary>The stored pair; false when either half was not read.</summary>
    private static bool TryReadStoredPair(InvariantOperation operation, out RegardingPair pair)
    {
        var type = operation.ReadStored(RecordColumnSets.RegardingPairTypeColumn);
        var id = operation.ReadStored(RecordColumnSets.RegardingPairIdColumn);
        pair = RegardingPair.Of(type.Value, id.Value);
        return type.State != StoredValueState.Unread && id.State != StoredValueState.Unread;
    }

    private CheckResult Mismatch(InvariantRow row, bool isLasting) =>
        CheckResult.Reject(RecordUrlMismatchCode, RecordColumnSets.RegardingRecordUrlColumn,
            $"The regarding record URL ('{RecordColumnSets.RegardingRecordUrlColumn}') of a {_table} must be exactly {ExpectedForm} "
            + "for the record its regarding pair names; send that form"
            + (row.Operation.Kind == InvariantOperationKind.Create ? ", or omit the URL." : "."),
            isLasting);

    private CheckResult StoredUrlDiffers() =>
        CheckResult.Reject(StoredUrlDiffersCode, RecordColumnSets.RegardingRecordUrlColumn,
            $"The stored regarding record URL ('{RecordColumnSets.RegardingRecordUrlColumn}') of a {_table} does not name the record "
            + $"this update sets its regarding pair to; send the canonical URL of the new record with it: {ExpectedForm}.");

    private CheckResult Undecided(string why) =>
        CheckResult.Reject(UndecidedCode, RecordColumnSets.RegardingRecordUrlColumn,
            $"Spaarke could not judge this {_table}'s regarding record URL ('{RecordColumnSets.RegardingRecordUrlColumn}'): "
            + $"{why}. It is not written.");

    private enum VerdictKind
    {
        Accept,
        Mismatch,
        Undecided,
        CompareSentUrl,
        CompareStoredUrl,
    }

    /// <summary>A judgment before the fact. <paramref name="Why"/> explains an undecided one; the rest is what a comparison needs.
    /// <paramref name="IsOfThePayload"/> says that a mismatch comes from what the row sends alone.</summary>
    private readonly record struct Verdict(
        VerdictKind Kind, string? Why, Guid TypeId, Guid RecordId, object? Url, bool IsOfThePayload = false)
    {
        public static Verdict Accept => new(VerdictKind.Accept, null, Guid.Empty, Guid.Empty, null);

        public static Verdict Mismatch(bool isOfThePayload) =>
            new(VerdictKind.Mismatch, null, Guid.Empty, Guid.Empty, null, isOfThePayload);

        public bool AsksTheTable => Kind is VerdictKind.CompareSentUrl or VerdictKind.CompareStoredUrl;

        public static Verdict Undecided(string why) => new(VerdictKind.Undecided, why, Guid.Empty, Guid.Empty, null);

        public static Verdict Compare(VerdictKind kind, RegardingPair pair, object url) =>
            new(kind, null, pair.TypeId, pair.RecordId, url);
    }
}
