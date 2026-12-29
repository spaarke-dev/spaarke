using System.Globalization;
using System.Text.RegularExpressions;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.SignalMap;

/// <summary>
/// The one pure resolver every channel uses to map a signal to an Action type code (FR-29, D-DK-29, design 9.0). Built once from the
/// loaded signal maps; <see cref="Resolve"/> is then a read-only lookup, so one instance serves any number of threads.
/// </summary>
/// <remarks>
/// <para><b>Precedence.</b> Every entry that matches and applies is a candidate. The winner is the best by this fixed order, each
/// step deciding only what the steps before it left tied: (1) precedence tier, structured code, then document code or form number,
/// then title phrase or template fingerprint (<see cref="SignalMapPrecedence"/>: a lower value wins); (2) confidence, exact before
/// pattern; (3) the longer code prefix; (4) an entry naming the signal's office before an <c>ANY</c> entry; (5) an entry restricted
/// to the signal's filing type before an unrestricted one; (6) the entry in force since the later date (the newer edition of the
/// office's list); (7) the lower entry id, ordinal; (8) the earlier position in the input. The first six steps are the CM-2 rule for
/// overlapping entries; steps 7 and 8 only make the choice repeatable. When entries still tied after step 6 differ in any effect
/// (Action type, base date, fiction, extracted facts or trust cap) the result is <see cref="SignalResolution.IsAmbiguous"/> with
/// trust red, so a person decides; tied entries with the same effect are interchangeable and not ambiguous. The ordering
/// (<see cref="SignalRank"/>), the match key and the effect comparison (<see cref="SignalEntryRules"/>) are shared with the
/// content-release overlap check (<c>ContentReleaseValidator</c>, RV112 and RV114), so what that check reports is what this resolver does.</para>
/// <para><b>Matching.</b> A code or form number matches by its whole value (ordinal, case-sensitive) or, for a prefix entry, as a
/// code prefix. A title phrase and a fingerprint match as a whole phrase after <see cref="SignalPhrase"/> folding, for both the
/// exact and the phrase mode: there is no containment and no fuzzy match (fuzzy matching belongs to the AI layer). An entry applies
/// only when the signal's office, source, IP type and filing type fit its scope and it is in force on <see cref="SignalInput.AsOf"/>.</para>
/// <para><b>Regular expressions.</b> Only <see cref="SignalPatternRule"/> patterns, supplied by the host. Every one has a match
/// timeout; a timeout, or a pattern that does not compile, never throws: the first returns an unresolved result with
/// <c>PATTERN-TIMEOUT</c> (fail closed), the second leaves the rule out and is listed in <see cref="BuildDiagnostics"/>.</para>
/// <para><b>Trust.</b> The entry's cap, held to yellow for a title phrase or fingerprint, and red when ambiguous. The resolver never
/// raises it: the channel (authenticated feed or email) lowers it further.</para>
/// </remarks>
public sealed class SignalMapResolver
{
    /// <summary>The match timeout of a pattern rule when the host names none.</summary>
    public static readonly TimeSpan DefaultPatternTimeout = TimeSpan.FromMilliseconds(250);

    private const int MaxRejectedDiagnostics = 5;

    private sealed class Indexed
    {
        internal required SignalMapEntry Entry { get; init; }

        internal required int Seq { get; init; }

        internal required SignalField Field { get; init; }

        internal int PrefixLength { get; init; }

        internal Regex? Pattern { get; init; }
    }

    private readonly record struct Candidate(Indexed Item, SignalConfidence Confidence, bool OfficeNamed, bool FilingNamed)
    {
        internal SignalRank Rank => new(Item.Entry.Precedence, Confidence, Item.PrefixLength, OfficeNamed, FilingNamed, Item.Entry.Effective.From);
    }

    private readonly Dictionary<string, List<Indexed>> _codes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Indexed>> _forms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Indexed>> _titles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Indexed>> _fingerprints = new(StringComparer.Ordinal);
    private readonly List<Indexed> _prefixes = [];
    private readonly List<Indexed> _patterns = [];
    private readonly List<SignalDiagnostic> _buildDiagnostics = [];

    /// <summary>Builds the resolver from loaded signal maps (in file order) and optional pattern rules.</summary>
    /// <param name="maps">The signal maps of the release, in a fixed order.</param>
    /// <param name="patternRules">Regular-expression rules, or null for none.</param>
    /// <param name="patternTimeout">Match timeout of every pattern rule; null uses <see cref="DefaultPatternTimeout"/>. Must be positive and at most one minute.</param>
    public SignalMapResolver(
        IEnumerable<SignalMapDocument> maps,
        IEnumerable<SignalPatternRule>? patternRules = null,
        TimeSpan? patternTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(maps);
        var timeout = patternTimeout ?? DefaultPatternTimeout;
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(1))
        {
            throw new ArgumentOutOfRangeException(nameof(patternTimeout), "The pattern timeout must be positive and at most one minute.");
        }

        var seq = 0;
        foreach (var map in maps)
        {
            foreach (var entry in map.Entries)
            {
                AddEntry(entry, seq++);
            }
        }

        if (patternRules is not null)
        {
            foreach (var rule in patternRules)
            {
                AddPattern(rule, seq++, timeout);
            }
        }

        BuildDiagnostics = _buildDiagnostics;
    }

    /// <summary>The diagnostic of a pattern that did not finish: the signal was not read, which is not the same as "no entry matches".</summary>
    public const string PatternTimeoutId = "PATTERN-TIMEOUT";

    /// <summary>Entries and pattern rules left out of the resolver, and why (<c>ENTRY-INVALID</c>, <c>PATTERN-INVALID</c>). Empty when every one was taken.</summary>
    public IReadOnlyList<SignalDiagnostic> BuildDiagnostics { get; }

    /// <summary>Maps one signal. Never throws for a bad signal or a bad pattern: those give an unresolved result with diagnostics.</summary>
    public SignalResolution Resolve(SignalInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (string.IsNullOrWhiteSpace(input.Office))
        {
            return Unresolved(new SignalDiagnostic("OFFICE-REQUIRED", "The signal names no office.", null));
        }

        var values = new Dictionary<SignalField, string>();
        AddValue(values, SignalField.Code, input.Code);
        AddValue(values, SignalField.Form, input.FormNumber);
        AddValue(values, SignalField.Title, input.Title);
        AddValue(values, SignalField.Fingerprint, input.TemplateFingerprint);
        if (values.Count == 0)
        {
            return Unresolved(new SignalDiagnostic("NO-SIGNAL", "The signal has no code, form number, title or fingerprint.", null));
        }

        var candidates = new List<Candidate>();
        var rejected = new List<SignalDiagnostic>();

        // Exact code and form number, and whole folded phrases: a dictionary lookup each.
        Look(_codes, values, SignalField.Code, value => SignalEntryRules.ValueKey(SignalField.Code, value), SignalConfidence.Exact, input, candidates, rejected);
        Look(_forms, values, SignalField.Form, value => SignalEntryRules.ValueKey(SignalField.Form, value), SignalConfidence.Exact, input, candidates, rejected);
        Look(_titles, values, SignalField.Title, value => SignalEntryRules.ValueKey(SignalField.Title, value), SignalConfidence.Exact, input, candidates, rejected);
        Look(_fingerprints, values, SignalField.Fingerprint, value => SignalEntryRules.ValueKey(SignalField.Fingerprint, value), SignalConfidence.Exact, input, candidates, rejected);

        // Prefix entries.
        foreach (var item in _prefixes)
        {
            if (values.TryGetValue(item.Field, out var value) && value.StartsWith(item.Entry.Value.Trim(), StringComparison.Ordinal))
            {
                Consider(item, SignalConfidence.Pattern, input, candidates, rejected);
            }
        }

        // Pattern rules, each under a match timeout. A timeout fails the whole resolution closed.
        foreach (var item in _patterns)
        {
            if (!values.TryGetValue(item.Field, out var value))
            {
                continue;
            }

            try
            {
                if (item.Pattern!.IsMatch(value))
                {
                    Consider(item, SignalConfidence.Pattern, input, candidates, rejected);
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return Unresolved(new SignalDiagnostic(
                    PatternTimeoutId,
                    "The pattern of entry " + item.Entry.Id + " did not finish within " + ((int)item.Pattern!.MatchTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms, so the signal is left unresolved.",
                    item.Entry.Id));
            }
        }

        if (candidates.Count == 0)
        {
            var diagnostics = new List<SignalDiagnostic> { new("NO-MATCH", "No signal-map entry matches the signal.", null) };
            diagnostics.AddRange(rejected.OrderBy(d => d.EntryId, StringComparer.Ordinal).ThenBy(d => d.Id, StringComparer.Ordinal).Take(MaxRejectedDiagnostics));
            return SignalResolution.Unresolved(diagnostics);
        }

        candidates.Sort(Compare);
        var best = candidates[0];
        var tied = candidates
            .Skip(1)
            .TakeWhile(c => CompareRank(c, best) == 0)
            .Where(c => !SignalEntryRules.SameEffect(c.Item.Entry, best.Item.Entry))
            .ToList();
        var conflicting = tied
            .Select(c => c.Item.Entry.Id)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        var ambiguous = conflicting.Count > 0;
        var trust = ambiguous ? SignalMapTrust.Red : SignalEntryRules.CapTrust(best.Item.Entry);
        var notes = ambiguous
            ? new List<SignalDiagnostic>
            {
                new(
                    "AMBIGUOUS",
                    "Entry " + best.Item.Entry.Id + " and " + string.Join(", ", conflicting) + " tie on every rule and differ in "
                        + string.Join(", ", tied.SelectMany(c => SignalEntryRules.EffectDifferences(best.Item.Entry, c.Item.Entry)).Distinct(StringComparer.Ordinal)) + ".",
                    best.Item.Entry.Id),
            }
            : [];

        return new SignalResolution(best.Item.Entry, best.Confidence, trust, ambiguous, conflicting, notes);
    }

    private static SignalResolution Unresolved(SignalDiagnostic diagnostic) => SignalResolution.Unresolved([diagnostic]);

    private static void AddValue(Dictionary<SignalField, string> values, SignalField field, string? raw)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            values[field] = raw.Trim();
        }
    }

    private void Look(
        Dictionary<string, List<Indexed>> index,
        Dictionary<SignalField, string> values,
        SignalField field,
        Func<string, string> key,
        SignalConfidence confidence,
        SignalInput input,
        List<Candidate> candidates,
        List<SignalDiagnostic> rejected)
    {
        if (values.TryGetValue(field, out var value) && index.TryGetValue(key(value), out var hits))
        {
            foreach (var item in hits)
            {
                Consider(item, confidence, input, candidates, rejected);
            }
        }
    }

    /// <summary>Adds the entry as a candidate when its scope and dates fit the signal; otherwise records why not.</summary>
    private static void Consider(Indexed item, SignalConfidence confidence, SignalInput input, List<Candidate> candidates, List<SignalDiagnostic> rejected)
    {
        var entry = item.Entry;

        // A channel that knows the code kind keeps entries of other code kinds out silently: they are another code space.
        if (item.Field == SignalField.Code && input.CodeKind is { } kind && entry.SignalKind != kind)
        {
            return;
        }

        var officeNamed = SignalEntryRules.NamesOffice(entry.Scope.Offices, input.Office.Trim(), out var officeFits);
        var filingNamed = entry.Scope.FilingTypeCodes.Count > 0;
        var fits = officeFits
            && (input.Source is null || string.Equals(entry.Source, input.Source.Trim(), StringComparison.Ordinal))
            && (input.IpType is not { } ipType || entry.Scope.IpTypes.Contains(ipType))
            && (!filingNamed || (!string.IsNullOrWhiteSpace(input.FilingTypeCode) && entry.Scope.FilingTypeCodes.Contains(input.FilingTypeCode.Trim(), StringComparer.Ordinal)));
        if (!fits)
        {
            rejected.Add(new("ENTRY-OUT-OF-SCOPE", "Entry " + entry.Id + " matches the value but not the office, source, IP type or filing type of the signal.", entry.Id));
            return;
        }

        if (!entry.Effective.Contains(input.AsOf))
        {
            rejected.Add(new("ENTRY-NOT-IN-FORCE", "Entry " + entry.Id + " matches the value but is not in force on the signal date.", entry.Id));
            return;
        }

        candidates.Add(new Candidate(item, confidence, officeNamed, filingNamed));
    }

    /// <summary>Steps 1 to 6 of the precedence order (<see cref="SignalRank"/>). Zero means the two candidates tie on every rule.</summary>
    private static int CompareRank(Candidate a, Candidate b) => SignalRank.Compare(a.Rank, b.Rank);

    /// <summary>The full order: the rank, then entry id (ordinal), then position. Never returns zero for two different candidates.</summary>
    private static int Compare(Candidate a, Candidate b)
    {
        var result = CompareRank(a, b);
        if (result != 0)
        {
            return result;
        }

        result = string.CompareOrdinal(a.Item.Entry.Id, b.Item.Entry.Id);
        return result != 0 ? result : a.Item.Seq.CompareTo(b.Item.Seq);
    }

    private void AddEntry(SignalMapEntry entry, int seq)
    {
        if (SignalEntryRules.Problem(entry, patternRule: false) is { } problem)
        {
            _buildDiagnostics.Add(new("ENTRY-INVALID", "Entry " + entry.Id + " is left out: " + problem + ".", entry.Id));
            return;
        }

        var field = SignalEntryRules.FieldOf(entry.SignalKind)!.Value;
        var value = entry.Value.Trim();
        switch (field)
        {
            case SignalField.Code or SignalField.Form when entry.MatchMode == SignalMapMatchMode.Prefix:
                _prefixes.Add(new Indexed { Entry = entry, Seq = seq, Field = field, PrefixLength = value.Length });
                break;
            case SignalField.Code:
                Add(_codes, value, new Indexed { Entry = entry, Seq = seq, Field = field });
                break;
            case SignalField.Form:
                Add(_forms, value, new Indexed { Entry = entry, Seq = seq, Field = field });
                break;
            case SignalField.Title:
                Add(_titles, SignalEntryRules.ValueKey(field, value), new Indexed { Entry = entry, Seq = seq, Field = field });
                break;
            default:
                Add(_fingerprints, SignalEntryRules.ValueKey(field, value), new Indexed { Entry = entry, Seq = seq, Field = field });
                break;
        }
    }

    private void AddPattern(SignalPatternRule rule, int seq, TimeSpan timeout)
    {
        var entry = rule.Entry;
        if (SignalEntryRules.Problem(entry, patternRule: true) is { } problem)
        {
            _buildDiagnostics.Add(new("ENTRY-INVALID", "Pattern rule of entry " + entry.Id + " is left out: " + problem + ".", entry.Id));
            return;
        }

        if (string.IsNullOrEmpty(rule.Pattern))
        {
            _buildDiagnostics.Add(new("PATTERN-INVALID", "The pattern of entry " + entry.Id + " is empty.", entry.Id));
            return;
        }

        Regex regex;
        try
        {
            regex = new Regex(rule.Pattern, RegexOptions.CultureInvariant, timeout);
        }
        catch (ArgumentException)
        {
            _buildDiagnostics.Add(new("PATTERN-INVALID", "The pattern of entry " + entry.Id + " is not a valid regular expression.", entry.Id));
            return;
        }

        _patterns.Add(new Indexed { Entry = entry, Seq = seq, Field = SignalEntryRules.FieldOf(entry.SignalKind)!.Value, Pattern = regex });
    }

    private static void Add(Dictionary<string, List<Indexed>> index, string key, Indexed item)
    {
        if (!index.TryGetValue(key, out var list))
        {
            list = [];
            index.Add(key, list);
        }

        list.Add(item);
    }
}
