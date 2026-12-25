using System.Globalization;
using System.Text;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 10 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4c): a matter, project or event keeps its legacy
/// record number (Q-F3, owner 2026-12-10), so the number is required on Create, may not take the platform autonumber's shape,
/// may not change on Update (owner 2026-12-16), and on an event may not be one another record already holds.
/// </summary>
/// <remarks>
/// <para><b>The number.</b> The table's <see cref="TableColumnPolicy.AutonumberColumn"/>, normalised as the writer sends it:
/// trimmed. The payload key is found on <see cref="ServerOwnedColumnRule.NormalizeColumn"/>, so any case or padding names it;
/// two keys naming it cannot be judged (<see cref="UndecidedCode"/>). A value that is not text cannot be judged either.</para>
/// <para><b>Create.</b> The number must be present and non-blank (<see cref="NumberRequiredCode"/>). The platform shape, the
/// table's prefix (<see cref="RecordColumnSets.R1RecordNumberPrefixes"/>, ASCII letters in any case) followed by exactly
/// <see cref="RecordColumnSets.PlatformNumberDigits"/> ASCII digits <c>0</c>–<c>9</c>, is refused
/// (<see cref="PlatformNumberShapeCode"/>): the autonumber does not check uniqueness, so a kept number in that shape could
/// collide with a later sequence value. The shape is judged on the value folded as the org collation compares it
/// (<see cref="FoldForCollation"/>; Latin1_General_CI_AI ignores case, accents and width, uac-r2 F1 on #4415), so a lookalike of
/// the shape is refused too: fullwidth letters, digits or hyphen, an accented or combining-marked prefix letter, and an invisible
/// format character (a zero-width space, a BOM). A non-ASCII decimal digit (Arabic-Indic, Devanagari) is not folded to ASCII,
/// and is not the platform shape. <b>Judge only:</b> the fold decides, it never changes the row; the writer sends the raw value,
/// and the alternate key folds it the same way. A value with an unpaired surrogate cannot be folded and is undecided.</para>
/// <para><b>Update.</b> A payload that does not name the number is accepted. One that names it is compared, ordinal after
/// trimming both sides, with the stored value: a different value, a case-only difference and a blank value included, is a
/// renumber and is refused (<see cref="RenumberRefusedCode"/>); the same value is accepted. When the stored row has no number,
/// the payload's value is judged as on Create, the shape rule (and on an event, the taken rule) only: "required" does not apply.</para>
/// <para><b>Taken (event only).</b> Matter and project rely on their alternate keys on the number column. An event has none
/// (<see cref="RecordColumnSets.R1RecordNumberTablesWithoutKey"/>), so the check asks the <see cref="RecordNumberTaken"/> fact,
/// keyed by <see cref="NumberKey"/> (the one key function <see cref="FactsNeeded"/> and <see cref="Check"/> share). A number
/// another record holds is refused (<see cref="NumberTakenCode"/>); on Update "another" is a record whose id is not the stored
/// row's. A fact that was not loaded refuses the row as undecided (<see cref="UndecidedCode"/>), never accepts it.</para>
/// <para><b>Within a batch.</b> Not a row check: the validate stage (task 034) refuses a duplicate across the staged rows with
/// <see cref="NumberDuplicateInBatchCode"/>.</para>
/// <para><b>Order.</b> <see cref="Order"/> 230, after rows 1, 2 and 9.</para>
/// <para><b>No value leaves the check.</b> The codes and reasons name the column, never the number.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: row 1 (<see cref="ServerOwnedColumnsCheck"/>), which allows the
/// number on the bulk path and judges no value; the BFF refuses the number column outright, so there is no single-path rule to
/// extract. Extension: row 1 judges column names, never values or the stored row; a value rule there would mix two rows of the
/// contract. Cost of doing nothing: a bulk load could write a blank or platform-shaped number, renumber an existing record, or
/// give an event a number another event holds.</para>
/// </remarks>
public sealed class RecordNumberCheck : IRowCheck
{
    /// <summary>The invariant's name (contract §4 row 10, "the record number is kept, never platform-shaped, never changed").</summary>
    public const string InvariantName = "RecordNumberLegacyKept";

    /// <summary>Its position among a table's checks: after row 9 (<see cref="SearchIndexColumnsCheck.Order"/>).</summary>
    public const int Order = 230;

    /// <summary>A Create with no number, or a blank one.</summary>
    public const string NumberRequiredCode = "invariant.I-11.number_required";

    /// <summary>A number in the platform autonumber's shape (the table's prefix plus six ASCII digits, any case).</summary>
    public const string PlatformNumberShapeCode = "invariant.I-11.platform_number_shape";

    /// <summary>An Update whose number differs from the stored one (owner, 2026-12-16).</summary>
    public const string RenumberRefusedCode = "invariant.I-11.renumber_refused";

    /// <summary>An event number another record already holds.</summary>
    public const string NumberTakenCode = "invariant.I-11.number_taken";

    /// <summary>
    /// A number two staged rows of one batch share. Used by the validate stage's dedupe (task 034, FR-09), not by this check, so
    /// both use one code. Task 034 compares the numbers with <see cref="RecordNumberKey.Comparer"/>: after trimming, folded by
    /// <see cref="FoldForCollation"/> and ignoring case, as Dataverse's alternate keys compare them under the org collation.
    /// </summary>
    public const string NumberDuplicateInBatchCode = "invariant.I-11.number_duplicate_in_batch";

    /// <summary>The check cannot decide (the fact was not loaded, two keys name the number, or a value is not text): refused.</summary>
    public const string UndecidedCode = "invariant.I-11.undecided";

    /// <summary>
    /// The fact "which records hold this number", keyed by <see cref="NumberKey"/> and compared by
    /// <see cref="RecordNumberKey.Comparer"/>. Asked for an event only. The onboarding job's loader fills it.
    /// </summary>
    public static readonly ReferenceFactKind<RecordNumberKey, RecordNumberHolders> RecordNumberTaken =
        new("RecordNumberTaken", RecordNumberKey.Comparer);

    private readonly string _table;
    private readonly string _numberColumn;
    private readonly string _prefix;
    private readonly bool _checksTaken;

    /// <summary>The check for <paramref name="table"/>, with that table's row-1 policy (for its number column).</summary>
    /// <param name="table">The table the check is registered for: a table in <see cref="RecordColumnSets.R1RecordNumberPrefixes"/>.</param>
    /// <param name="policy">The table's column policy; its <see cref="TableColumnPolicy.AutonumberColumn"/> is the number.</param>
    /// <exception cref="ArgumentException">The table has no number column or no platform prefix.</exception>
    public RecordNumberCheck(string table, TableColumnPolicy policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(policy);
        _table = table;
        _numberColumn = policy.AutonumberColumn
                        ?? throw new ArgumentException($"'{table}' has no record number column.", nameof(policy));
        _prefix = RecordColumnSets.R1RecordNumberPrefixes.TryGetValue(table, out var prefix)
            ? prefix
            : throw new ArgumentException($"'{table}' has no platform number prefix.", nameof(table));
        _checksTaken = RecordColumnSets.R1RecordNumberTablesWithoutKey.Contains(table);
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <summary>
    /// The one key of <see cref="RecordNumberTaken"/>: the table trimmed and lower-cased, the number trimmed. Pure. The check and
    /// the job's loader both build keys with it.
    /// </summary>
    public static RecordNumberKey NumberKey(string table, string number)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(number);
        return new RecordNumberKey(table.Trim().ToLowerInvariant(), number.Trim());
    }

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Judge(row) is { Taken: { } key } ? [RecordNumberTaken.For(key)] : [];
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);

        var verdict = Judge(row);
        if (verdict.Result is { } decided)
        {
            return decided;
        }

        if (verdict.Taken is not { } key)
        {
            return CheckResult.Accept;
        }

        var holders = refs.Lookup(RecordNumberTaken, key);
        switch (holders.State)
        {
            case FactState.Absent:
                return CheckResult.Accept;
            case FactState.Present when verdict.OwnId is { } own && holders.Value.SoleRecordId == own:
                return CheckResult.Accept;
            case FactState.Present:
                return CheckResult.Reject(NumberTakenCode, _numberColumn,
                    $"The {_table}'s number ('{_numberColumn}') is already held by another record; give each record its own.");
            default:
                return Undecided("whether another record holds its number was not loaded");
        }
    }

    /// <summary>Whether <paramref name="trimmed"/> is the platform shape: <paramref name="prefix"/> (ASCII, any case) and exactly
    /// <see cref="RecordColumnSets.PlatformNumberDigits"/> ASCII digits, nothing else.</summary>
    internal static bool IsPlatformShape(string trimmed, string prefix)
    {
        ArgumentNullException.ThrowIfNull(trimmed);
        ArgumentNullException.ThrowIfNull(prefix);
        if (trimmed.Length != prefix.Length + RecordColumnSets.PlatformNumberDigits)
        {
            return false;
        }

        for (var i = 0; i < prefix.Length; i++)
        {
            if (AsciiUpper(trimmed[i]) != AsciiUpper(prefix[i]))
            {
                return false;
            }
        }

        for (var i = prefix.Length; i < trimmed.Length; i++)
        {
            if (trimmed[i] is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>An ASCII letter upper-cased; every other character as it is (so no culture or Unicode case rule applies).</summary>
    private static char AsciiUpper(char c) => c is >= 'a' and <= 'z' ? (char)(c - ('a' - 'A')) : c;

    /// <summary>
    /// <paramref name="value"/> folded as the org collation (Latin1_General_CI_AI: case-, accent- and width-insensitive) compares
    /// it, for judging only: (1) NFKC, so fullwidth and other compatibility forms become their plain form (<c>０</c> → <c>0</c>,
    /// <c>Ｍ</c> → <c>M</c>, <c>－</c> → <c>-</c>); (2) every format character (Unicode category Cf: a zero-width space, a BOM) removed;
    /// (3) NFD, every non-spacing mark (Mn) removed, then NFC, so an accent is dropped (<c>Á</c> → <c>A</c>); (4) trimmed. Case is
    /// left as it is; callers compare ignoring case. A non-ASCII decimal digit (Arabic-Indic, Devanagari) is not changed. An
    /// unpaired surrogate, which cannot be normalised, is replaced by U+FFFD first, so the fold is total. Pure.
    /// </summary>
    public static string FoldForCollation(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = HasUnpairedSurrogate(value) ? ReplaceUnpairedSurrogates(value) : value;

        text = text.Normalize(NormalizationForm.FormKC);
        text = Without(text, UnicodeCategory.Format);
        text = Without(text.Normalize(NormalizationForm.FormD), UnicodeCategory.NonSpacingMark).Normalize(NormalizationForm.FormC);
        return text.Trim();
    }

    /// <summary>Whether <paramref name="value"/> holds a surrogate that is not half of a pair (not valid UTF-16).</summary>
    internal static bool HasUnpairedSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static string ReplaceUnpairedSurrogates(string value)
    {
        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                text.Append(value[i]).Append(value[i + 1]);
                i++;
            }
            else
            {
                text.Append(char.IsSurrogate(value[i]) ? '\uFFFD' : value[i]);
            }
        }

        return text.ToString();
    }

    /// <summary><paramref name="text"/> without the characters of <paramref name="category"/> (by code point).</summary>
    private static string Without(string text, UnicodeCategory category)
    {
        var kept = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(text, i) != category)
            {
                kept.Append(text, i, char.IsSurrogatePair(text, i) ? 2 : 1);
            }
        }

        return kept.ToString();
    }

    /// <summary>
    /// Everything but the fact: either a final result, or the key whose <see cref="RecordNumberTaken"/> fact decides (with the
    /// stored row's id on an Update), or neither (accepted). <see cref="FactsNeeded"/> and <see cref="Check"/> both call it, so the
    /// key asked for is the key read.
    /// </summary>
    private Verdict Judge(InvariantRow row)
    {
        var payload = PayloadNumber(row.Row);
        if (payload.Undecided)
        {
            return new(Undecided("its number is named by more than one key, or is not text"), null, null);
        }

        if (row.Operation.Kind == InvariantOperationKind.Create)
        {
            return string.IsNullOrWhiteSpace(payload.Value)
                ? new(CheckResult.Reject(NumberRequiredCode, _numberColumn,
                    $"A new {_table} needs its record number ('{_numberColumn}'); map the legacy number.", isLasting: true), null, null)
                : Shape(payload.Value.Trim(), ownId: null);
        }

        if (!payload.Present)
        {
            return new(null, null, null);
        }

        var stored = row.Operation.StoredRow!;
        if (!stored.Attributes.TryGetValue(_numberColumn, out var storedValue) || storedValue is null)
        {
            storedValue = null;
        }
        else if (storedValue is not string)
        {
            return new(Undecided("its stored number is not text"), null, null);
        }

        var storedNumber = ((string?)storedValue)?.Trim();
        var sent = payload.Value?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(storedNumber))
        {
            return string.Equals(sent, storedNumber, StringComparison.Ordinal)
                ? new(null, null, null)
                : new(CheckResult.Reject(RenumberRefusedCode, _numberColumn,
                    $"An existing {_table}'s record number ('{_numberColumn}') is not changed by a load; send the stored number or none."), null, null);
        }

        // The stored row has no number: judge the payload's as on Create, without "required".
        if (sent.Length == 0)
        {
            return new(null, null, null);
        }

        return stored.Id == Guid.Empty
            ? new(Undecided("the stored row has no id"), null, null)
            : Shape(sent, stored.Id);
    }

    /// <summary>
    /// The platform-shape rule on <paramref name="number"/> folded as the collation compares it (<see cref="FoldForCollation"/>;
    /// the row keeps the raw value), then (on an event) the taken fact for the raw <paramref name="number"/>. A number that is not
    /// valid UTF-16 cannot be folded, so it is undecided.
    /// </summary>
    private Verdict Shape(string number, Guid? ownId) =>
        HasUnpairedSurrogate(number)
            ? new(Undecided("its number is not valid text"), null, null)
            : IsPlatformShape(FoldForCollation(number), _prefix)
            ? new(CheckResult.Reject(PlatformNumberShapeCode, _numberColumn,
                $"The {_table}'s record number ('{_numberColumn}') has the platform's {_prefix} plus {RecordColumnSets.PlatformNumberDigits} digits shape, which the autonumber may issue later; keep legacy numbers out of it.",
                isLasting: ownId is null), // a stored row can come to hold a number, and is then not given another
                null, null)
            : _checksTaken
                ? new(null, NumberKey(_table, number), ownId)
                : new(null, null, null);

    /// <summary>
    /// The payload's number: whether a key names the number column (on <see cref="ServerOwnedColumnRule.NormalizeColumn"/>,
    /// trimmed), and its text. Undecided when two keys name it, or its value is neither null nor text.
    /// </summary>
    private (bool Present, string? Value, bool Undecided) PayloadNumber(Microsoft.Xrm.Sdk.Entity payload)
    {
        var naming = payload.Attributes
            .Where(attribute => string.Equals(
                ServerOwnedColumnRule.NormalizeColumn(attribute.Key).Trim(), _numberColumn, StringComparison.Ordinal))
            .Take(2)
            .ToList();

        return naming.Count switch
        {
            0 => (false, null, false),
            1 => naming[0].Value switch
            {
                null => (true, null, false),
                string text => (true, text, false),
                _ => (true, null, true),
            },
            _ => (true, null, true),
        };
    }

    private CheckResult Undecided(string why) =>
        CheckResult.Reject(UndecidedCode, _numberColumn,
            $"Spaarke could not judge this {_table}'s record number ('{_numberColumn}'): {why}. It is not written.");

    /// <summary>A judgment before the fact: a final result, or the fact key that decides and the row's own id.</summary>
    private readonly record struct Verdict(CheckResult? Result, RecordNumberKey? Taken, Guid? OwnId);
}

/// <summary>
/// The key of <see cref="RecordNumberCheck.RecordNumberTaken"/>: a table and a record number, as <see cref="RecordNumberCheck.NumberKey"/>
/// builds them (table trimmed and lower-cased, number trimmed). Compared by <see cref="Comparer"/>.
/// </summary>
/// <param name="Table">The table, trimmed and lower-cased.</param>
/// <param name="Number">The number, trimmed. A fact key, never logged.</param>
public readonly record struct RecordNumberKey(string Table, string Number)
{
    /// <summary>
    /// The fact kind's key comparer, and task 034's dedupe comparer: the table ordinal; the number folded by
    /// <see cref="RecordNumberCheck.FoldForCollation"/> and compared ordinal-ignore-case, so equality is judged as Dataverse's
    /// alternate keys judge it under the org collation (case-, accent- and width-insensitive; uac-r2 F1 on #4415).
    /// </summary>
    public static IEqualityComparer<RecordNumberKey> Comparer { get; } = new KeyComparer();

    private sealed class KeyComparer : IEqualityComparer<RecordNumberKey>
    {
        public bool Equals(RecordNumberKey x, RecordNumberKey y) =>
            string.Equals(x.Table, y.Table, StringComparison.Ordinal)
            && string.Equals(Fold(x.Number), Fold(y.Number), StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(RecordNumberKey key) =>
            HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(key.Table ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(Fold(key.Number)));

        private static string Fold(string? number) => RecordNumberCheck.FoldForCollation(number ?? string.Empty);
    }
}

/// <summary>
/// The fact of <see cref="RecordNumberCheck.RecordNumberTaken"/> for one number: the records that hold it. Loaded only when at least
/// one record holds it (none is <see cref="FactState.Absent"/>).
/// </summary>
/// <param name="SoleRecordId">The id of the one record holding it, or null when two or more do.</param>
public sealed record RecordNumberHolders(Guid? SoleRecordId)
{
    /// <summary>Exactly one record, <paramref name="recordId"/>, holds the number.</summary>
    public static RecordNumberHolders One(Guid recordId) => new(recordId);

    /// <summary>Two or more records hold the number.</summary>
    public static RecordNumberHolders Several { get; } = new((Guid?)null);
}
