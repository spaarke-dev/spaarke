using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.SignalMap;

/// <summary>
/// What one matching entry looks like to the tie-break of the resolver (CM-2, steps 1 to 6). Built per candidate at runtime, and per
/// hypothetical signal by <see cref="SignalOverlap"/> when content is checked, so both use one ordering.
/// </summary>
/// <remarks>A plain struct, not a record struct: a record's generated <c>ToString</c> would format the date with the thread culture (RulesPurityTests).</remarks>
internal readonly struct SignalRank
{
    internal SignalRank(SignalMapPrecedence tier, SignalConfidence confidence, int prefixLength, bool officeNamed, bool filingNamed, LocalDate effectiveFrom)
    {
        Tier = tier;
        Confidence = confidence;
        PrefixLength = prefixLength;
        OfficeNamed = officeNamed;
        FilingNamed = filingNamed;
        EffectiveFrom = effectiveFrom;
    }

    /// <summary>Step 1: the entry's precedence tier; lower wins.</summary>
    internal SignalMapPrecedence Tier { get; }

    /// <summary>Step 2: exact before pattern.</summary>
    internal SignalConfidence Confidence { get; }

    /// <summary>Step 3: the longer code prefix wins; zero for an entry that is not a prefix.</summary>
    internal int PrefixLength { get; }

    /// <summary>Step 4: the entry names the signal's office (an <c>ANY</c> entry does not).</summary>
    internal bool OfficeNamed { get; }

    /// <summary>Step 5: the entry is restricted to filing types (so the signal names one of them).</summary>
    internal bool FilingNamed { get; }

    /// <summary>Step 6: the entry in force since the later date wins.</summary>
    internal LocalDate EffectiveFrom { get; }

    /// <summary>
    /// Compares two candidates by steps 1 to 6 of the precedence order: negative when <paramref name="a"/> wins, positive when
    /// <paramref name="b"/> wins, zero when they tie on every rule. <paramref name="step"/> is the step (1 to 6) that decided, or 0.
    /// </summary>
    internal static int Compare(SignalRank a, SignalRank b, out int step)
    {
        var result = a.Tier.CompareTo(b.Tier);
        if (result != 0)
        {
            step = 1;
            return result;
        }

        result = a.Confidence.CompareTo(b.Confidence);
        if (result != 0)
        {
            step = 2;
            return result;
        }

        result = b.PrefixLength.CompareTo(a.PrefixLength);
        if (result != 0)
        {
            step = 3;
            return result;
        }

        result = b.OfficeNamed.CompareTo(a.OfficeNamed);
        if (result != 0)
        {
            step = 4;
            return result;
        }

        result = b.FilingNamed.CompareTo(a.FilingNamed);
        if (result != 0)
        {
            step = 5;
            return result;
        }

        result = b.EffectiveFrom.CompareTo(a.EffectiveFrom);
        step = result != 0 ? 6 : 0;
        return result;
    }

    internal static int Compare(SignalRank a, SignalRank b) => Compare(a, b, out _);
}

/// <summary>What the resolver does when one signal matches two entries (worst case over every signal that matches both).</summary>
internal enum SignalOverlapKind
{
    /// <summary>No signal matches both entries.</summary>
    None = 0,

    /// <summary>The tier or the match confidence decides (steps 1 and 2: a code beats a title, an exact entry beats a prefix entry). Ordinary layering; not reported.</summary>
    DecidedByKind,

    /// <summary>The two tie on every rule and give the same result: one entry is redundant.</summary>
    Identical,

    /// <summary>Prefix length, office, filing type or edition (steps 3 to 6) decides: deliberate precedence.</summary>
    Settled,

    /// <summary>The two tie on every rule and give different results: the resolver returns red and lists the alternatives.</summary>
    Ambiguous,
}

/// <summary>The outcome of <see cref="SignalOverlap.Analyze"/>.</summary>
/// <param name="Kind">What the resolver does.</param>
/// <param name="Step">For <see cref="SignalOverlapKind.Settled"/> the deciding step (3 to 6); otherwise 0.</param>
/// <param name="Differences">For <see cref="SignalOverlapKind.Ambiguous"/> what differs between the two results (see <see cref="SignalEntryRules.EffectDifferences"/>); otherwise empty.</param>
internal sealed record SignalOverlapResult(SignalOverlapKind Kind, int Step, IReadOnlyList<string> Differences)
{
    internal static readonly SignalOverlapResult None = new(SignalOverlapKind.None, 0, []);
}

/// <summary>
/// For two signal-map entries: can one signal match both and, if so, what would <see cref="SignalMapResolver"/> do? It uses the same
/// field, value key, office rule, ordering and effect comparison as the resolver. A signal that does not name its source, IP type or
/// code kind matches every one, so none of the three keeps two entries apart; the office, the filing type and the effective dates do.
/// </summary>
internal static class SignalOverlap
{
    /// <summary>The field the entry reads and its value key, or null when the resolver cannot index the entry.</summary>
    internal static (SignalField Field, string Key, bool Prefix)? KeyOf(SignalMapEntry entry)
    {
        if (SignalEntryRules.Problem(entry, patternRule: false) is not null || SignalEntryRules.FieldOf(entry.SignalKind) is not { } field)
        {
            return null;
        }

        return (field, SignalEntryRules.ValueKey(field, entry.Value), entry.MatchMode == SignalMapMatchMode.Prefix);
    }

    /// <summary>What the resolver does when one signal matches both entries; the worst case over every office the two can share.</summary>
    internal static SignalOverlapResult Analyze(SignalMapEntry a, SignalMapEntry b)
    {
        if (KeyOf(a) is not { } keyA || KeyOf(b) is not { } keyB || keyA.Field != keyB.Field || !CanShareValue(keyA, keyB))
        {
            return SignalOverlapResult.None;
        }

        if (a.Effective.From > (b.Effective.To ?? LocalDate.MaxIsoValue) || b.Effective.From > (a.Effective.To ?? LocalDate.MaxIsoValue))
        {
            return SignalOverlapResult.None;
        }

        // An entry restricted to filing types needs a signal that names one of them; two restricted entries share a signal only
        // through a common filing type. An unrestricted entry fits every signal.
        var filingA = a.Scope.FilingTypeCodes.Count > 0;
        var filingB = b.Scope.FilingTypeCodes.Count > 0;
        if (filingA && filingB && !a.Scope.FilingTypeCodes.Intersect(b.Scope.FilingTypeCodes, StringComparer.Ordinal).Any())
        {
            return SignalOverlapResult.None;
        }

        var worst = SignalOverlapResult.None;
        foreach (var office in CandidateOffices(a, b))
        {
            var namedA = SignalEntryRules.NamesOffice(a.Scope.Offices, office, out var fitsA);
            var namedB = SignalEntryRules.NamesOffice(b.Scope.Offices, office, out var fitsB);
            if (!fitsA || !fitsB)
            {
                continue;
            }

            var rankA = new SignalRank(a.Precedence, keyA.Prefix ? SignalConfidence.Pattern : SignalConfidence.Exact, keyA.Prefix ? keyA.Key.Length : 0, namedA, filingA, a.Effective.From);
            var rankB = new SignalRank(b.Precedence, keyB.Prefix ? SignalConfidence.Pattern : SignalConfidence.Exact, keyB.Prefix ? keyB.Key.Length : 0, namedB, filingB, b.Effective.From);
            var order = SignalRank.Compare(rankA, rankB, out var step);
            SignalOverlapResult found;
            if (order != 0)
            {
                found = step <= 2 ? new(SignalOverlapKind.DecidedByKind, 0, []) : new(SignalOverlapKind.Settled, step, []);
            }
            else
            {
                var differences = SignalEntryRules.EffectDifferences(a, b);
                found = differences.Count == 0 ? new(SignalOverlapKind.Identical, 0, []) : new(SignalOverlapKind.Ambiguous, 0, differences);
            }

            if (found.Kind > worst.Kind)
            {
                worst = found;
            }
        }

        return worst;
    }

    /// <summary>Whether some signal value is read by both entries: the same key, or a prefix entry whose prefix starts the other's value.</summary>
    private static bool CanShareValue((SignalField Field, string Key, bool Prefix) a, (SignalField Field, string Key, bool Prefix) b) => (a.Prefix, b.Prefix) switch
    {
        (false, false) => string.Equals(a.Key, b.Key, StringComparison.Ordinal),
        (true, false) => b.Key.StartsWith(a.Key, StringComparison.Ordinal),
        (false, true) => a.Key.StartsWith(b.Key, StringComparison.Ordinal),
        _ => a.Key.StartsWith(b.Key, StringComparison.Ordinal) || b.Key.StartsWith(a.Key, StringComparison.Ordinal),
    };

    /// <summary>
    /// The signal offices that can differ in outcome: every office either entry names, and one office neither names (which only
    /// an <c>ANY</c> entry fits). The office is the one input that decides step 4, so each is a separate case.
    /// </summary>
    private static List<string> CandidateOffices(SignalMapEntry a, SignalMapEntry b)
    {
        var offices = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var office in a.Scope.Offices.Concat(b.Scope.Offices))
        {
            if (!string.Equals(office, "ANY", StringComparison.Ordinal) && seen.Add(office))
            {
                offices.Add(office);
            }
        }

        offices.Add("(any other office)"); // not a valid office code, so no entry names it: only an ANY entry fits it
        return offices;
    }
}
