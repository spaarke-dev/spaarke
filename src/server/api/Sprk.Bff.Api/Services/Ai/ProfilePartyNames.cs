using System.Text.Json;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Splits the party text the document profile stores on <c>sprk_document</c> (<c>sprk_extractorganization</c>,
/// <c>sprk_extractpeople</c>) into the names the files index carries as filterable collections
/// (spaarke-ai-platform-consolidation-r1 task 041, FR-19).
/// </summary>
/// <remarks>
/// <para><b>Stored formats.</b> The Document Profiler Action (ACT-011) is told to write a comma-separated list
/// (<c>.claude/skills/jps-action-create/examples/document-profiler.json</c>), and <see cref="DocumentProfileOutputMapper"/> stores a
/// string as given. The same mapper stores a JSON array the model returned instead as its raw JSON text, and the legacy node path
/// (<c>AppOnlyAnalysisService</c>) joins names with <c>", "</c>. So the two formats a column holds are a delimited list and a JSON array
/// of strings; both are read. Anything else is read as a delimited list, which never throws.</para>
/// <para><b>Delimiters.</b> Comma, semicolon and line breaks. A name that itself holds a comma (<c>Acme, Inc.</c>) is split at it; the
/// profile gives no way to tell it from two names, and this does not guess.</para>
/// <para>Entries are trimmed, blanks dropped, and repeats (ignoring case) kept once, first spelling wins. The index filter on a
/// collection compares exact strings, so the spelling is never changed.</para>
/// <para>ADR-015: this code never logs; the names are index content only.</para>
/// </remarks>
internal static class ProfilePartyNames
{
    private static readonly char[] Delimiters = [',', ';', '\n', '\r'];

    /// <summary>The names in <paramref name="stored"/>; an empty list when it is null, blank or holds no name. Never null, never throws.</summary>
    public static List<string> Parse(string? stored)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(stored))
        {
            return result;
        }

        var text = stored.Trim();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? candidate)
        {
            var name = candidate?.Trim();
            if (!string.IsNullOrEmpty(name) && seen.Add(name))
            {
                result.Add(name);
            }
        }

        if (text[0] == '[' && TryParseJsonArray(text, Add))
        {
            return result;
        }

        foreach (var part in text.Split(Delimiters))
        {
            Add(part);
        }

        return result;
    }

    /// <summary>Reads a JSON array of strings (other element kinds are skipped); false when the text is not one, so it is read as a list.</summary>
    private static bool TryParseJsonArray(string text, Action<string?> add)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.String)
                {
                    add(element.GetString());
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
