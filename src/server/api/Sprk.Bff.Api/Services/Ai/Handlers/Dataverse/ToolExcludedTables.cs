using System.Xml.Linq;

namespace Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;

/// <summary>
/// The tables the AI tools do not read or write: the stored chat messages and chat summaries. The chat has its own way to
/// use them (<c>ChatDataverseRepository</c>). Every tool that takes a table from the model asks this list before any
/// request to Dataverse.
/// </summary>
internal static class ToolExcludedTables
{
    private static readonly IReadOnlySet<string> Names =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_aichatmessage", "sprk_aichatsummary" };

    /// <summary>The one answer of every tool for such a table.</summary>
    internal const string RefusalMessage = "The chat tables are not available to this tool.";

    internal static bool Contains(string? logicalName) => logicalName is not null && Names.Contains(logicalName.Trim());

    /// <summary>Whether a FetchXML query names such a table, as its root or in any linked table.</summary>
    internal static bool AreNamedIn(string fetchXml) =>
        XDocument.Parse(fetchXml).Descendants()
            .Where(e => e.Name.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase)
                || e.Name.LocalName.Equals("link-entity", StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => e.Attributes())
            .Any(a => a.Name.LocalName.Equals("name", StringComparison.OrdinalIgnoreCase) && Contains(a.Value));
}
