using System.Text.Json;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// #5051: does a playbook read the run's ONE document (<see cref="PlaybookRunContext.Document"/>)? The run authorization asks it (such a
/// playbook takes one document) and the engine asks it (it loads the document's text only then). One rule for both.
/// </summary>
/// <remarks>
/// <para>The rule is the executors' own <c>Validate</c>: an AI analysis node refuses a run with no document, and so does a Deliver To Index
/// node unless its source is <c>content</c>. An AI completion node refuses a run WITH a document, so the text is never loaded for a playbook
/// that does not need it. Disabled nodes never run and do not count.</para>
/// <para>CLAUDE.md §11: <see cref="ExecutorSideEffects"/> classifies what a node writes, not what it reads; without this rule the two callers
/// could disagree, and a run would start that must fail.</para>
/// </remarks>
internal static class PlaybookDocumentNeed
{
    internal static bool ReadsTheDocument(IReadOnlyCollection<PlaybookNodeDto> nodes) =>
        nodes.Any(n => n.IsActive && n.SprkExecutortype switch
        {
            ExecutorType.AiAnalysis => true,
            ExecutorType.DeliverToIndex => !IndexesContent(n.ConfigJson),
            _ => false,
        });

    private static bool IndexesContent(string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            return false;
        }

        try
        {
            using var config = JsonDocument.Parse(configJson);
            return config.RootElement.ValueKind == JsonValueKind.Object
                   && config.RootElement.EnumerateObject().Any(p =>
                       string.Equals(p.Name, "source", StringComparison.OrdinalIgnoreCase)
                       && p.Value.ValueKind == JsonValueKind.String
                       && p.Value.GetString() == "content");
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
