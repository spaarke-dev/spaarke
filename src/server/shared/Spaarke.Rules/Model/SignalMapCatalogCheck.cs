namespace Spaarke.Rules.Model;

/// <summary>
/// Checks a loaded signal map against the catalog set of the same release (notes/schema-v1.md SV-24): every entry's target Action
/// type exists, and every fact an entry extracts is a fact that Action type declares. A signal map that names an Action type no
/// catalog defines would record Actions that no rule can trigger on, silently.
/// </summary>
public static class SignalMapCatalogCheck
{
    /// <summary>Returns one error per unknown target Action type (<c>SIGNALMAP-UNKNOWN-ACTION</c>) and per undeclared fact (<c>SIGNALMAP-UNDECLARED-FACT</c>).</summary>
    /// <param name="map">The loaded signal map.</param>
    /// <param name="catalog">The release's catalogs.</param>
    /// <param name="source">Names the signal-map file in diagnostics (may be empty).</param>
    public static IReadOnlyList<ContentDiagnostic> Check(SignalMapDocument map, CatalogSet catalog, string source = "")
    {
        var diagnostics = new List<ContentDiagnostic>();
        for (var i = 0; i < map.Entries.Count; i++)
        {
            var entry = map.Entries[i];
            var entryPointer = "/entries/" + ContentReader.Number(i);
            var action = catalog.FindActionType(entry.ActionTypeCode);
            if (action is null)
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentSeverity.Error,
                    "SIGNALMAP-UNKNOWN-ACTION",
                    "entry '" + entry.Id + "' maps to Action type '" + entry.ActionTypeCode + "', which no catalog of the release defines",
                    source,
                    entryPointer + "/actionTypeCode",
                    entry.ActionTypeCode));
                continue;
            }

            for (var f = 0; f < entry.Facts.Count; f++)
            {
                if (action.FindFact(entry.Facts[f].Name) is null)
                {
                    diagnostics.Add(new ContentDiagnostic(
                        ContentSeverity.Error,
                        "SIGNALMAP-UNDECLARED-FACT",
                        "entry '" + entry.Id + "' extracts fact '" + entry.Facts[f].Name + "', which Action type '" + action.Code + "' does not declare",
                        source,
                        entryPointer + "/facts/" + ContentReader.Number(f) + "/name",
                        entry.Facts[f].Name));
                }
            }
        }

        return diagnostics;
    }
}
