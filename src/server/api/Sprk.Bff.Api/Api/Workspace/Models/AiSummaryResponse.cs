namespace Sprk.Bff.Api.Api.Workspace.Models;

/// <summary>
/// Response DTO for the AI Summary endpoint.
/// </summary>
/// <param name="Analysis">Narrative analysis text produced by the AI Playbook.</param>
/// <param name="SuggestedActions">Array of suggested action strings derived from the analysis.</param>
/// <param name="Confidence">Confidence score from the AI Playbook, ranging 0.0 to 1.0.</param>
/// <param name="GeneratedAt">UTC timestamp when the analysis was produced.</param>
/// <param name="IsFallback">
/// <c>true</c> when the AI Playbook could not produce an analysis (no playbook routed, lookup or run failure,
/// timeout, or an empty result) and <see cref="Analysis"/>, <see cref="SuggestedActions"/> and
/// <see cref="Confidence"/> are canned template text, NOT an analysis of this record. The endpoint still answers
/// 200 so the workspace tile renders; a client must not present a fallback as a real summary.
/// <c>false</c> for an analysis the playbook produced. Defaults to <c>false</c>.
/// </param>
public record AiSummaryResponse(
    string Analysis,
    string[] SuggestedActions,
    double Confidence,
    DateTimeOffset GeneratedAt,
    bool IsFallback = false);
