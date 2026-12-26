using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// The value record of a right (DEF-31; FR-13, FR-20): for each column the family gave a value, a fingerprint of THAT value. It is the ONE
/// owner of the canonical form of a value, of the fingerprint, of the stored text and of the decision what a family push does with a column
/// (<see cref="Decide"/>), which the preview and the apply share.
/// </summary>
/// <remarks>
/// <para><b>The rule.</b> A column that still holds what the family gave last follows the family. A column that holds something else was
/// changed on the right, in whatever way, and is overwritten only on a Confirm. The fingerprint is always of the family's value, never of
/// what the right happens to hold.</para>
/// <para><b>Stored</b> in <see cref="Column"/>: <c>1;column:fingerprint;...</c>, sorted by column. The first part is the format version. A text
/// with another version, or one that does not read whole, holds no fingerprint for any column (<see cref="Parse"/>).</para>
/// <para><b>Sensitive.</b> A short value can be guessed from its fingerprint: the column is the application's alone
/// (<see cref="IpFamilyValueWriter"/>), and neither it nor a value is logged or answered.</para>
/// <para><b>Pure.</b> No caller, no reader, no I/O.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpFieldOwnership"/> says which party rows follow the
/// family, by a flag on each row. Extension: a field has no row to carry a flag, and its rule compares values, so it has its own file.
/// Cost of doing nothing: a push could not tell a value the family gave from one entered on the right.</para>
/// </remarks>
internal static class IpFamilyValues
{
    /// <summary>The right's value record.</summary>
    internal const string Column = "sprk_familyvalues";

    /// <summary>The length of <see cref="Column"/> in Dataverse.</summary>
    internal const int MaxLength = 4000;

    /// <summary>The canonical form of an empty column.</summary>
    internal const string Empty = "e";

    /// <summary>
    /// The entry that says a column does not follow the family: it is the fingerprint of no value, so whatever the column holds, also nothing,
    /// reads as changed here. A push sets it before it writes a column and replaces it once the value has landed
    /// (<see cref="IpFamilyValueWriter"/>); it stays when that is not known. A create sets it for a column whose value a person sent themselves.
    /// </summary>
    internal const string ChangedSince = "-";

    private const string FormatVersion = "1";

    /// <summary>16 hexadecimal digits: 64 bits.</summary>
    private const int FingerprintLength = 16;

    /// <summary>Whether <paramref name="table"/> carries a value record (the right only).</summary>
    internal static bool Tracks(string? table) =>
        string.Equals(table?.Trim(), IpFieldOwnership.RightTable, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a field-mapping rule reads the value record, as its source or in a placeholder. No mapping path applies such a rule, whatever
    /// the tables are: the record is the source of nothing, as it is the target of no rule (its registry entry).
    /// </summary>
    internal static bool IsReadBy(FieldMappingRuleEntity rule) =>
        CreateTimeFieldMapping.CollectSourceColumns([rule]).Any(c => string.Equals(c.Trim(), Column, StringComparison.OrdinalIgnoreCase));

    /// <summary>The warning for a rule that <see cref="IsReadBy"/> refuses: it names the target column, never a value.</summary>
    internal static string RuleSkippedWarning(string? targetField) =>
        $"Field-mapping rule targeting \"{targetField?.Trim()}\" was skipped: the field it reads is managed by the server and cannot be " +
        "copied by a field-mapping rule.";

    // ── The canonical form ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What a stored value is, which says how a value in another shape is compared with it.</summary>
    internal enum Kind
    {
        Text,

        /// <summary>A whole number, a decimal, money or a choice.</summary>
        Number,

        /// <summary>A floating point number, which holds about 15 digits.</summary>
        Double,
        YesNo,

        /// <summary>A date, or a date and time.</summary>
        Date,
        Lookup,
        Choices,
    }

    /// <summary>The kind of a value as the Dataverse SDK returns it; <c>null</c> for an empty one or a type no rule writes.</summary>
    internal static Kind? KindOf(object? stored) => stored switch
    {
        string => Kind.Text,
        Money or OptionSetValue or decimal or int or long => Kind.Number,
        double => Kind.Double,
        bool => Kind.YesNo,
        DateTime => Kind.Date,
        EntityReference or Guid => Kind.Lookup,
        OptionSetValueCollection => Kind.Choices,
        _ => null,
    };

    /// <summary>The canonical form of a value as the Dataverse SDK returns it; <c>null</c> when it has none.</summary>
    internal static string? Canonical(object? stored) =>
        stored is null ? Empty : KindOf(stored) is { } kind ? Canonical(stored, kind) : null;

    /// <summary>
    /// The one canonical form of <paramref name="value"/>, read as a <paramref name="kind"/>: the same for the SDK's value, the Web API's JSON
    /// and the value a push sends. Text: line ends as LF, no white space around it. Numbers: by value, whatever the scale. Dates: the instant
    /// in UTC, a date alone being its midnight. Lookups: the id. Choices: the values, sorted. <c>null</c>: it cannot be read as that kind, and
    /// equals nothing.
    /// </summary>
    internal static string? Canonical(object? value, Kind kind)
    {
        if (value is JsonElement json)
        {
            value = json.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => json.GetString(),
                JsonValueKind.Number => json.TryGetDecimal(out var number) ? number : json.GetDouble(),
                // The form a create's item names a record in: its table and id.
                JsonValueKind.Object when json.TryGetProperty("recordId", out var recordId) && recordId.ValueKind == JsonValueKind.String => recordId.GetString(),
                _ => json,
            };
        }

        if (value is null or DBNull || value is string text && string.IsNullOrWhiteSpace(text)
            || value is EntityReference { Id: var id } && id == Guid.Empty
            || value is OptionSetValueCollection { Count: 0 })
        {
            return Empty;
        }

        return kind switch
        {
            Kind.Text => TextOf(value) is { } t ? "t:" + t.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim() : null,
            Kind.Number => NumberOf(value) is { } n ? "n:" + Plain(n) : null,
            Kind.Double => NumberOf(value) is { } n ? "n:" + Plain(ToDecimal((double)n) ?? n) : null,
            Kind.YesNo => value switch
            {
                bool flag => flag ? "b:1" : "b:0",
                string s when bool.TryParse(s, out var flag) => flag ? "b:1" : "b:0",
                _ => null,
            },
            Kind.Date => InstantOf(value) is { } at ? "d:" + at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : null,
            Kind.Lookup => IdOf(value) is { } reference ? "l:" + reference.ToString("D") : null,
            Kind.Choices => ChoicesOf(value) is { } choices ? "m:" + string.Join(',', choices.Distinct().Order()) : null,
            _ => null,
        };
    }

    private static string? TextOf(object value) => value switch
    {
        string s => s,
        bool flag => flag ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => null,
    };

    private static decimal? NumberOf(object value) => value switch
    {
        Money money => money.Value,
        OptionSetValue choice => choice.Value,
        decimal d => d,
        int i => i,
        long l => l,
        double d => ToDecimal(d),
        string s when decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null,
    };

    private static decimal? ToDecimal(double value) =>
        double.IsFinite(value) && Math.Abs(value) < (double)decimal.MaxValue ? (decimal)value : null;

    /// <summary>A decimal without the zeros its scale adds.</summary>
    private static string Plain(decimal value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        text = text.Contains('.', StringComparison.Ordinal) ? text.TrimEnd('0').TrimEnd('.') : text;
        return text is "-0" ? "0" : text;
    }

    private static DateTime? InstantOf(object value) => value switch
    {
        DateTime { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
        DateTime at => at,
        DateTimeOffset at => at.UtcDateTime,
        DateOnly day => day.ToDateTime(TimeOnly.MinValue),
        string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) => at.UtcDateTime,
        _ => null,
    };

    private static Guid? IdOf(object value)
    {
        switch (value)
        {
            case EntityReference reference: return reference.Id;
            case Guid id: return id;
            case string s when Guid.TryParse(s, out var id): return id;
            case string bind:
                // The form a write names a record in: /{entitySet}({id}).
                var open = bind.LastIndexOf('(');
                var close = bind.LastIndexOf(')');
                return open >= 0 && close > open && Guid.TryParse(bind[(open + 1)..close], out var bound) ? bound : null;
            default: return null;
        }
    }

    private static List<int>? ChoicesOf(object value)
    {
        if (value is OptionSetValueCollection options)
            return [.. options.Select(o => o.Value)];
        if (value is not string list)
            return NumberOf(value) is { } single && single == Math.Floor(single) && Math.Abs(single) <= int.MaxValue ? [(int)single] : null;

        var choices = new List<int>();
        foreach (var part in list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var choice))
                return null;
            choices.Add(choice);
        }

        return choices;
    }

    // ── The fingerprint and the stored text ───────────────────────────────────────────────────────────────────────────

    /// <summary>The fingerprint of a canonical value on one right's column: the right's id is in it, so equal values on two rights differ.</summary>
    internal static string Fingerprint(Guid rightId, string column, string canonical)
    {
        var text = $"{FormatVersion}\n{rightId:D}\n{NameOf(column)}\n{canonical}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..FingerprintLength].ToLowerInvariant();
    }

    /// <summary>
    /// The entries of a stored text, by column (lower case). An empty text has none; neither has one with another format version or one that is
    /// damaged in any place, for every column.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Parse(string? stored)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(stored))
            return entries;

        var parts = stored.Split(';');
        if (parts[0] != FormatVersion)
            return entries;

        foreach (var part in parts.Skip(1))
        {
            var pair = part.Split(':');
            if (pair.Length != 2 || !IsName(pair[0]) || !IsEntry(pair[1]) || !entries.TryAdd(pair[0], pair[1]))
                return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return entries;
    }

    private static bool IsName(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    private static bool IsEntry(string entry) =>
        entry == ChangedSince || entry.Length == FingerprintLength && entry.All(char.IsAsciiHexDigitLower);

    /// <summary>
    /// The stored text with <paramref name="entries"/> set over the ones it holds, column by column: every other entry stays. The text is never
    /// cut: a column whose entry does not fit is in <c>LeftOut</c> and has none. A text that reads as holding none is replaced.
    /// </summary>
    internal static (string? Text, IReadOnlyList<string> LeftOut) Merge(string? stored, IReadOnlyDictionary<string, string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var merged = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var length = FormatVersion.Length;
        foreach (var (column, entry) in Parse(stored))
        {
            merged[column] = entry;
            length += LengthOf(column, entry);
        }

        var leftOut = new List<string>();
        foreach (var (name, entry) in entries.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var column = NameOf(name);
            if (merged.Remove(column, out var old))
                length -= LengthOf(column, old);
            if (!IsName(column) || length + LengthOf(column, entry) > MaxLength)
            {
                leftOut.Add(column);
                continue;
            }

            merged[column] = entry;
            length += LengthOf(column, entry);
        }

        return (merged.Count == 0 ? null : FormatVersion + string.Concat(merged.Select(e => $";{e.Key}:{e.Value}")), leftOut);
    }

    private static int LengthOf(string column, string entry) => column.Length + entry.Length + 2;

    private static string NameOf(string column) => column.Trim().ToLowerInvariant();

    // ── The decision ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What a column of a right is to a push.</summary>
    internal enum State
    {
        /// <summary>It holds the family's new value already: nothing to write; its fingerprint is set.</summary>
        AlreadyTheSame,

        /// <summary>It holds what the family gave last (a value, or nothing): written.</summary>
        Inherited,

        /// <summary>It holds something else than the family gave last, also when it was emptied: a Confirm.</summary>
        ChangedHere,

        /// <summary>It is empty and what the family gave last is not known: written, and listed in the preview.</summary>
        EmptyAndUnknown,

        /// <summary>It holds a value and what the family gave last is not known: a Confirm.</summary>
        Unknown,
    }

    /// <summary>
    /// The ONE decision for one column, for the preview, the apply and everything else that asks whether a column follows the family.
    /// </summary>
    /// <param name="entries">The right's entries (<see cref="Parse"/>).</param>
    /// <param name="held">The canonical form of what the column holds; <c>null</c> (not readable as a value) is never the family's.</param>
    /// <param name="next">The canonical form of what the family would give it now; <c>null</c> when it has none.</param>
    internal static State Decide(Guid rightId, string column, IReadOnlyDictionary<string, string> entries, string? held, string? next)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (held is not null && held == next)
            return State.AlreadyTheSame;
        if (entries.TryGetValue(NameOf(column), out var entry))
            return held is not null && entry == Fingerprint(rightId, column, held) ? State.Inherited : State.ChangedHere;
        return held == Empty ? State.EmptyAndUnknown : State.Unknown;
    }

    /// <summary>Whether a push may write a column of this state without asking.</summary>
    internal static bool FollowsTheFamily(State state) => state is State.Inherited or State.EmptyAndUnknown;

    /// <summary>
    /// Whether the entry of <paramref name="column"/> says that the family gave it a VALUE, so that an empty column was emptied on the right.
    /// Not so when the family had nothing, or when there is no entry.
    /// </summary>
    internal static bool WasGivenAValue(Guid rightId, string column, IReadOnlyDictionary<string, string> entries) =>
        entries.TryGetValue(NameOf(column), out var entry) && entry != Fingerprint(rightId, column, Empty);

    // ── What to record after a write ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One column the family gave a value: its entry is the fingerprint of <paramref name="Given"/>, and it is written only while the column
    /// holds exactly <paramref name="Holds"/>. The two are the same value except where a person emptied the column in the create itself.
    /// </summary>
    /// <param name="TypedOver">The create itself held a person's value that is not the family's: the entry is <see cref="ChangedSince"/>.</param>
    internal sealed record Candidate(string Column, object? Given, object? Holds, bool TypedOver = false)
    {
        internal Candidate(string column, object? given) : this(column, given, given) { }

        internal static Candidate TypedOverInTheCreate(string column) => new(column, null, null, TypedOver: true);
    }

    /// <summary>
    /// The entries to write for <paramref name="candidates"/>, decided on the right as it was read back.
    /// <list type="bullet">
    /// <item>The column holds what it must: the fingerprint of the value given.</item>
    /// <item>It does not: no fingerprint of that value. When the entry is still the one the push decided on
    /// (<paramref name="before"/>) and would make what the column holds now look like the family's, it becomes <see cref="ChangedSince"/>.
    /// An entry that somebody else wrote since stays.</item>
    /// <item>A create held a person's own value for it (<see cref="Candidate.TypedOver"/>): <see cref="ChangedSince"/>, whatever it holds.</item>
    /// <item>In a create (<paramref name="before"/> is <c>null</c>), a column that has an entry already keeps it: a push came first.</item>
    /// </list>
    /// </summary>
    /// <param name="heldNow">The columns' values as the SDK returned them; a column that is not there is empty.</param>
    /// <param name="before">The entries a push decided on; <c>null</c> for a create, which had none.</param>
    internal static IReadOnlyDictionary<string, string> EntriesFor(
        Guid rightId,
        IEnumerable<Candidate> candidates,
        IReadOnlyDictionary<string, object?> heldNow,
        IReadOnlyDictionary<string, string> entriesNow,
        IReadOnlyDictionary<string, string>? before)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(heldNow);
        ArgumentNullException.ThrowIfNull(entriesNow);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            var column = NameOf(candidate.Column);
            if (before is null && entriesNow.ContainsKey(column))
                continue;
            if (candidate.TypedOver)
            {
                entries[column] = ChangedSince;
                continue;
            }

            var stored = heldNow.GetValueOrDefault(column);
            var held = Canonical(stored);
            var kind = KindOf(stored) ?? KindOf(candidate.Given) ?? Kind.Text;
            if (held is not null && held == Canonical(candidate.Holds, kind) && Canonical(candidate.Given, kind) is { } given)
            {
                entries[column] = Fingerprint(rightId, column, given);
            }
            else if (before is not null
                     && before.GetValueOrDefault(column) == entriesNow.GetValueOrDefault(column)
                     && FollowsTheFamily(Decide(rightId, column, entriesNow, held, null)))
            {
                entries[column] = ChangedSince;
            }
        }

        return entries;
    }
}
