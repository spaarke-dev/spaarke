using Spaarke.Rules.Model;

namespace Spaarke.Rules.SignalMap;

/// <summary>Which signal value an entry reads. A signal carries up to one value per field; entries of different fields never compete for the same value.</summary>
internal enum SignalField
{
    Code,
    Form,
    Title,
    Fingerprint,
}

/// <summary>
/// What the resolver decides about one signal-map entry on its own: which field it reads, the key it is indexed under, whether it is
/// usable at all, and the effect it has when it wins. The resolver (<see cref="SignalMapResolver"/>) and the content-release
/// overlap check (<c>ContentReleaseValidator</c>, RV112 and RV114) both go through this one place, so a content check can never
/// disagree with runtime about whether two entries read the same signal or give the same result.
/// </summary>
internal static class SignalEntryRules
{
    internal static SignalField? FieldOf(SignalMapKind kind) => kind switch
    {
        SignalMapKind.IfwDocumentCode or SignalMapKind.TransactionCode or SignalMapKind.NotificationType
            or SignalMapKind.StatusCode or SignalMapKind.LegalEventCode => SignalField.Code,
        SignalMapKind.FormNumber => SignalField.Form,
        SignalMapKind.TitlePhrase => SignalField.Title,
        SignalMapKind.TemplateFingerprint => SignalField.Fingerprint,
        _ => null,
    };

    /// <summary>The problem with an entry the resolver cannot index (so it never matches anything), or null.</summary>
    internal static string? Problem(SignalMapEntry entry, bool patternRule)
    {
        if (FieldOf(entry.SignalKind) is null)
        {
            return "unknown signal kind";
        }

        if (string.IsNullOrWhiteSpace(entry.Value))
        {
            return "empty value";
        }

        var fiction = !string.IsNullOrWhiteSpace(entry.Fiction);
        if (entry.BaseDate == SignalMapBaseDate.NotificationFiction ? !fiction : entry.Fiction is not null)
        {
            return entry.BaseDate == SignalMapBaseDate.NotificationFiction
                ? "a notification-fiction base date must name its fiction"
                : "a fiction is allowed only with a notification-fiction base date";
        }

        if (!patternRule)
        {
            var titleLike = FieldOf(entry.SignalKind) is SignalField.Title or SignalField.Fingerprint;
            if (titleLike ? entry.MatchMode == SignalMapMatchMode.Prefix : entry.MatchMode == SignalMapMatchMode.Phrase)
            {
                return "a " + (titleLike ? "title phrase or fingerprint" : "code or form number") + " cannot use the " + entry.MatchMode.ToString().ToLowerInvariant() + " match mode";
            }
        }

        return null;
    }

    /// <summary>
    /// The key the resolver indexes (and looks up) the entry's value under: a code or form number as trimmed ordinal text; a title
    /// phrase or fingerprint folded with <see cref="SignalPhrase.Fold"/>. The match mode is deliberately not part of it: an
    /// <c>exact</c> and a <c>phrase</c> title are the same lookup. Source and code kind are not part of it either: a signal that does
    /// not name them reads every source and every code kind.
    /// </summary>
    internal static string ValueKey(SignalField field, string value)
    {
        var trimmed = value.Trim();
        return field is SignalField.Title or SignalField.Fingerprint ? SignalPhrase.Fold(trimmed) : trimmed;
    }

    /// <summary>True when the scope lists the office by name; <paramref name="fits"/> is also true for <c>ANY</c>.</summary>
    internal static bool NamesOffice(IReadOnlyList<string> offices, string office, out bool fits)
    {
        var named = false;
        var any = false;
        foreach (var candidate in offices)
        {
            if (string.Equals(candidate, office, StringComparison.OrdinalIgnoreCase))
            {
                named = true;
            }
            else if (string.Equals(candidate, "ANY", StringComparison.Ordinal))
            {
                any = true;
            }
        }

        fits = named || any;
        return named;
    }

    /// <summary>The trust the entry can earn: its cap, held to yellow for a title phrase or fingerprint.</summary>
    internal static SignalMapTrust CapTrust(SignalMapEntry entry)
    {
        var titleLike = entry.SignalKind is SignalMapKind.TitlePhrase or SignalMapKind.TemplateFingerprint
            || entry.Precedence == SignalMapPrecedence.TitlePhrase;
        return titleLike && entry.MaxTrust > SignalMapTrust.Yellow ? SignalMapTrust.Yellow : entry.MaxTrust;
    }

    /// <summary>
    /// What differs in the result two entries would give when either one wins: Action type, base date, fiction, extracted facts
    /// (compared as a set of name and source), and the trust cap. Empty means the two are interchangeable.
    /// </summary>
    internal static IReadOnlyList<string> EffectDifferences(SignalMapEntry a, SignalMapEntry b)
    {
        var differences = new List<string>();
        if (!string.Equals(a.ActionTypeCode, b.ActionTypeCode, StringComparison.Ordinal))
        {
            differences.Add("Action type");
        }

        if (a.BaseDate != b.BaseDate)
        {
            differences.Add("base date");
        }

        if (!string.Equals(a.Fiction, b.Fiction, StringComparison.Ordinal))
        {
            differences.Add("fiction");
        }

        if (!FactSet(a).SequenceEqual(FactSet(b), StringComparer.Ordinal))
        {
            differences.Add("extracted facts");
        }

        if (CapTrust(a) != CapTrust(b))
        {
            differences.Add("trust cap");
        }

        return differences;
    }

    /// <summary>True when the two entries give the same result whichever wins (see <see cref="EffectDifferences"/>).</summary>
    internal static bool SameEffect(SignalMapEntry a, SignalMapEntry b) => EffectDifferences(a, b).Count == 0;

    private static IEnumerable<string> FactSet(SignalMapEntry entry) =>
        entry.Facts.Select(f => f.Name + "\n" + f.From).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
}
