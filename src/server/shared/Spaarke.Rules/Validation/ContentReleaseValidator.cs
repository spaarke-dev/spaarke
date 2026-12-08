using System.Globalization;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

/// <summary>
/// Cross-file checks of one content release: the catalogs and the signal maps together (spec FR-06, FR-08; notes/schema-v1.md
/// SV-24; task 102 hand-offs CM-2 and CM-6). It works on content the caller has already loaded (<see cref="CatalogSet.Load"/>,
/// <see cref="SignalMapLoader"/>); a file that did not load has no document to check. Findings are <see cref="RuleDiagnostic"/>s with
/// an empty rule key; <see cref="RuleDiagnostic.Pointer"/> is the pointer inside the file named by <see cref="RuleDiagnostic.Source"/>.
/// </summary>
public static class ContentReleaseValidator
{
    /// <summary>
    /// CM-6: a code that is both an Action type and a Task type. The two namespaces are separate in the catalog files, but the Task
    /// and the Action are stored as event types keyed by one code (<c>sprk_eventtype_ref.sprk_eventtypecode</c>, FR-06), and a rule
    /// or a diagnostic that names such a code would not say which it means. Error: <see cref="DiagnosticCodes.CodeUsedAsActionAndTask"/>.
    /// </summary>
    public static RuleValidationReport CheckCatalog(CatalogSet catalog, string source = "")
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var findings = new List<RuleDiagnostic>();
        foreach (var document in catalog.Documents)
        {
            for (var i = 0; i < document.TaskTypes.Count; i++)
            {
                var code = document.TaskTypes[i].Code;
                if (catalog.FindActionType(code) is not null)
                {
                    findings.Add(new RuleDiagnostic(
                        DiagnosticCodes.CodeUsedAsActionAndTask,
                        ContentSeverity.Error,
                        string.Empty,
                        "/taskTypes/" + Number(i) + "/code",
                        "code '" + code + "' (catalog '" + document.CatalogId + "') is a Task type and also an Action type of the release; one code names one thing",
                        code,
                        source));
                }
            }
        }

        return new RuleValidationReport(findings);
    }

    /// <summary>Checks one signal map against the release's catalogs. See <see cref="CheckSignalMaps"/>.</summary>
    public static RuleValidationReport CheckSignalMap(CatalogSet catalog, SignalMapDocument map, string source = "") =>
        CheckSignalMaps(catalog, [new KeyValuePair<string, SignalMapDocument>(source, map)]);

    /// <summary>
    /// Checks the release's signal maps against its catalogs. Per entry (SV-24, through <see cref="SignalMapCatalogCheck"/>): the
    /// target Action type exists and declares every fact the entry extracts. Across all entries (CM-2): two entries that read the
    /// same signal (same data source, kind, match mode and value; phrases compared with case and spacing folded) in overlapping
    /// scope and dates are a conflict when they map to different Action types, and a redundancy when they map to the same one.
    /// Prefix entries of different lengths are NOT compared: which prefix wins is the resolver's rule (task 115).
    /// </summary>
    /// <param name="catalog">The release's catalogs.</param>
    /// <param name="maps">The signal maps, each keyed by its file name (may be empty strings).</param>
    public static RuleValidationReport CheckSignalMaps(CatalogSet catalog, IReadOnlyList<KeyValuePair<string, SignalMapDocument>> maps)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(maps);
        var findings = new List<RuleDiagnostic>();

        foreach (var (source, map) in maps)
        {
            foreach (var content in SignalMapCatalogCheck.Check(map, catalog, source))
            {
                findings.Add(FromContent(content));
            }
        }

        var groups = new Dictionary<string, List<(string Source, int Index, SignalMapEntry Entry)>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var (source, map) in maps)
        {
            for (var i = 0; i < map.Entries.Count; i++)
            {
                var entry = map.Entries[i];
                var key = Number((int)entry.SignalKind) + "|" + Number((int)entry.MatchMode) + "|" + entry.Source + "|" + SignalText(entry);
                if (!groups.TryGetValue(key, out var group))
                {
                    group = [];
                    groups.Add(key, group);
                    order.Add(key);
                }

                group.Add((source, i, entry));
            }
        }

        foreach (var key in order)
        {
            var group = groups[key];
            for (var later = 1; later < group.Count; later++)
            {
                for (var earlier = 0; earlier < later; earlier++)
                {
                    if (Overlaps(group[earlier].Entry, group[later].Entry))
                    {
                        findings.Add(Overlap(group[earlier], group[later]));
                        break;
                    }
                }
            }
        }

        return new RuleValidationReport(findings);
    }

    private static RuleDiagnostic FromContent(ContentDiagnostic content)
    {
        // The two ids SignalMapCatalogCheck gives. An id from a later check passes through unchanged rather than being mislabelled.
        var code = content.Id switch
        {
            "SIGNALMAP-UNKNOWN-ACTION" => DiagnosticCodes.SignalMapUnknownActionType,
            "SIGNALMAP-UNDECLARED-FACT" => DiagnosticCodes.SignalMapUndeclaredFact,
            _ => content.Id,
        };
        return new RuleDiagnostic(code, content.Severity, string.Empty, content.Pointer, content.Message, content.Code, content.Source);
    }

    private static RuleDiagnostic Overlap((string Source, int Index, SignalMapEntry Entry) earlier, (string Source, int Index, SignalMapEntry Entry) later)
    {
        var sameAction = string.Equals(earlier.Entry.ActionTypeCode, later.Entry.ActionTypeCode, StringComparison.Ordinal);
        var where = earlier.Source.Length == 0 ? "entry '" + earlier.Entry.Id + "'" : "entry '" + earlier.Entry.Id + "' of " + earlier.Source;
        return new RuleDiagnostic(
            sameAction ? DiagnosticCodes.SignalMapDuplicate : DiagnosticCodes.SignalMapConflict,
            sameAction ? ContentSeverity.Warning : ContentSeverity.Error,
            string.Empty,
            "/entries/" + Number(later.Index),
            sameAction
                ? "entry '" + later.Entry.Id + "' repeats " + where + ": the same signal, scope and dates map to Action type '" + later.Entry.ActionTypeCode + "' twice"
                : "entry '" + later.Entry.Id + "' maps the same signal, in overlapping scope and dates, to '" + later.Entry.ActionTypeCode + "'; " + where + " maps it to '" + earlier.Entry.ActionTypeCode + "'",
            later.Entry.Id,
            later.Source);
    }

    /// <summary>The comparison text of a signal: exact and prefix are ordinal; a phrase folds case and whitespace.</summary>
    private static string SignalText(SignalMapEntry entry)
    {
        if (entry.MatchMode != SignalMapMatchMode.Phrase)
        {
            return entry.Value;
        }

        var words = entry.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(' ', words).ToUpperInvariant();
    }

    private static bool Overlaps(SignalMapEntry a, SignalMapEntry b) =>
        OfficesOverlap(a.Scope.Offices, b.Scope.Offices)
        && a.Scope.IpTypes.Any(t => b.Scope.IpTypes.Contains(t))
        && (a.Scope.FilingTypeCodes.Count == 0 || b.Scope.FilingTypeCodes.Count == 0 || a.Scope.FilingTypeCodes.Intersect(b.Scope.FilingTypeCodes, StringComparer.Ordinal).Any())
        && a.Effective.From <= (b.Effective.To ?? NodaTime.LocalDate.MaxIsoValue)
        && b.Effective.From <= (a.Effective.To ?? NodaTime.LocalDate.MaxIsoValue);

    private static bool OfficesOverlap(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Contains("ANY", StringComparer.Ordinal) || b.Contains("ANY", StringComparer.Ordinal) || a.Intersect(b, StringComparer.Ordinal).Any();

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
