using System.Globalization;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;

namespace Spaarke.Rules.Validation;

/// <summary>
/// The checks of one content release: <see cref="CheckRelease"/> is all of them, and the cross-file checks are the catalogs and the signal
/// maps together (spec FR-06, FR-08; notes/schema-v1.md SV-24; task 102 hand-offs CM-2 and CM-6). It works on content the caller has already
/// loaded (<see cref="CatalogSet.Load"/>, <see cref="SignalMapLoader"/>); a file that did not load has no document to check. The findings of
/// the cross-file checks are <see cref="RuleDiagnostic"/>s with an empty rule key; <see cref="RuleDiagnostic.Pointer"/> is the pointer inside the file named by <see cref="RuleDiagnostic.Source"/>.
/// </summary>
public static class ContentReleaseValidator
{
    /// <summary>
    /// Every check of one release: <see cref="RuleValidator"/> over each rule, then <see cref="CheckCatalog"/> and <see cref="CheckSignalMaps"/>
    /// when the context has a catalog. The content CLI (<c>validate</c>, <c>build-bundle</c>, <c>assemble</c>) and the release import
    /// (<c>POST /api/rules/releases</c>) both ask this one method, so a check added here or in the rule validator applies to both (task 405t).
    /// </summary>
    /// <param name="rules">The text of each rule as it was read, under the name of its file. A rule is never serialized again to get its text.</param>
    /// <param name="context">The stage and the release's reference data; its <see cref="RuleValidationContext.Source"/> is replaced by each rule's file name.</param>
    /// <param name="signalMaps">The release's signal maps, keyed by file.</param>
    /// <returns>The findings: the rules' in the order given, then the catalogs', then the signal maps'.</returns>
    public static RuleValidationReport CheckRelease(
        IEnumerable<CatalogSource> rules, RuleValidationContext context, IReadOnlyList<KeyValuePair<string, SignalMapDocument>> signalMaps)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(signalMaps);
        var findings = new List<RuleDiagnostic>();
        foreach (var rule in rules)
        {
            findings.AddRange(RuleValidator.Validate(rule.Json, context.For(rule.Name)).Diagnostics);
        }

        if (context.Catalog is { } catalog)
        {
            findings.AddRange(CheckCatalog(catalog, "catalog").Diagnostics);
            findings.AddRange(CheckSignalMaps(catalog, signalMaps).Diagnostics);
        }

        return new RuleValidationReport(findings);
    }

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
    /// target Action type exists and declares every fact the entry extracts. Across all entries (CM-2): every pair of entries that
    /// one signal can match is run through the same key, ordering and effect comparison the resolver uses
    /// (<c>SignalEntryRules</c>, <c>SignalRank</c>, <c>SignalOverlap</c>), and the result is what the resolver would do:
    /// <list type="bullet">
    /// <item><description><see cref="DiagnosticCodes.SignalMapConflict"/> (error): the pair ties on every rule and differs in any effect (Action type, base date, fiction, extracted facts, trust cap), so the resolver returns red and lists the other entry.</description></item>
    /// <item><description><see cref="DiagnosticCodes.SignalMapDuplicate"/> (warning): the resolver settles the pair by steps 3 to 6 (longer prefix, office named before <c>ANY</c>, filing-type-restricted before unrestricted, newer edition), which is deliberate precedence content may rely on, or the two are identical in effect (one is redundant).</description></item>
    /// </list>
    /// Pairs the resolver settles by its first two steps (a code beats a title, an exact entry beats a prefix entry) are layering, not
    /// overlap, and are not reported; entries of different fields (code, form number, title, fingerprint) are never compared.
    /// A signal that does not name its source, IP type or code kind matches every one, so those three never keep two entries apart.
    /// </summary>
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

        // Entries the resolver would not index are left out, as the resolver leaves them out. Non-prefix entries can only meet an
        // entry with the same field and value key; prefix entries meet other prefix entries of the same field. A prefix entry against
        // a non-prefix one is settled by confidence (step 2) and never reported, so that pair is not enumerated.
        var byKey = new Dictionary<string, List<Located>>(StringComparer.Ordinal);
        var prefixes = new Dictionary<SignalField, List<Located>>();
        foreach (var (source, map) in maps)
        {
            for (var i = 0; i < map.Entries.Count; i++)
            {
                var entry = map.Entries[i];
                if (SignalOverlap.KeyOf(entry) is not { } key)
                {
                    continue;
                }

                var self = new Located(source, i, entry);
                List<Located>? peers;
                if (key.Prefix)
                {
                    if (!prefixes.TryGetValue(key.Field, out peers))
                    {
                        peers = [];
                        prefixes.Add(key.Field, peers);
                    }
                }
                else
                {
                    var bucket = Number((int)key.Field) + "|" + key.Key;
                    if (!byKey.TryGetValue(bucket, out peers))
                    {
                        peers = [];
                        byKey.Add(bucket, peers);
                    }
                }

                // The earlier entry the later one clashes with: an ambiguous pair first, else the first redundant or settled pair.
                Located? clash = null;
                SignalOverlapResult? clashResult = null;
                foreach (var earlier in peers)
                {
                    var result = SignalOverlap.Analyze(earlier.Entry, entry);
                    if (result.Kind == SignalOverlapKind.Ambiguous)
                    {
                        clash = earlier;
                        clashResult = result;
                        break;
                    }

                    if (clash is null && result.Kind is SignalOverlapKind.Identical or SignalOverlapKind.Settled)
                    {
                        clash = earlier;
                        clashResult = result;
                    }
                }

                if (clash is { } found && clashResult is not null)
                {
                    findings.Add(Overlap(found, self, clashResult));
                }

                peers.Add(self);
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

    private readonly record struct Located(string Source, int Index, SignalMapEntry Entry);

    private static RuleDiagnostic Overlap(Located earlier, Located later, SignalOverlapResult result)
    {
        var where = earlier.Source.Length == 0 ? "entry '" + earlier.Entry.Id + "'" : "entry '" + earlier.Entry.Id + "' of " + earlier.Source;
        var ambiguous = result.Kind == SignalOverlapKind.Ambiguous;
        string message;
        if (ambiguous)
        {
            message = "entry '" + later.Entry.Id + "' and " + where + " read the same signal in overlapping scope and dates, tie on every resolver rule, and differ in "
                + string.Join(", ", result.Differences) + " (Action types '" + later.Entry.ActionTypeCode + "' and '" + earlier.Entry.ActionTypeCode + "'): the resolver would return red and list both";
        }
        else if (result.Kind == SignalOverlapKind.Identical)
        {
            message = "entry '" + later.Entry.Id + "' repeats " + where + ": the same signal, scope and dates give the same result twice";
        }
        else
        {
            message = "entry '" + later.Entry.Id + "' overlaps " + where + ": the resolver settles it by " + StepName(result.Step) + " (deliberate precedence, not an error)";
        }

        return new RuleDiagnostic(
            ambiguous ? DiagnosticCodes.SignalMapConflict : DiagnosticCodes.SignalMapDuplicate,
            ambiguous ? ContentSeverity.Error : ContentSeverity.Warning,
            string.Empty,
            "/entries/" + Number(later.Index),
            message,
            later.Entry.Id,
            later.Source);
    }

    private static string StepName(int step) => step switch
    {
        3 => "the longer code prefix (step 3)",
        4 => "the entry that names the signal's office before an ANY entry (step 4)",
        5 => "the entry restricted to the signal's filing type before an unrestricted one (step 5)",
        _ => "the entry in force since the later date (step 6)",
    };

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
