namespace Sprk.Bff.Api.Services.Ai.Safety;

/// <summary>
/// Input to the Prompt Shields scan.
///
/// ADR-015: The text fields in this record are sent to the Azure AI Content Safety API.
/// They MUST NOT be logged — only counts and identifiers are permitted in Tier 1 app logs.
/// </summary>
/// <param name="UserMessage">
/// The user's chat turn text. Required. Scanned for direct jailbreak attempts
/// (userPromptAttack class in the Prompt Shields API response).
/// </param>
/// <param name="Documents">
/// Text that did not come from the user's own typing: attached files with their names, and passages retrieved from
/// the RAG knowledge index. Plain text of any length. Optional — pass an empty list
/// or null when there is none. Scanned for indirect injection attacks
/// (documentAttack class in the Prompt Shields API response).
/// </param>
public sealed record PromptShieldRequest(
    string UserMessage,
    IReadOnlyList<string>? Documents = null);
