using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Ai.Sessions;

/// <summary>
/// Persisted snapshot of a single non-Home workspace tab (NFR-09).
///
/// Wire shape (System.Text.Json camelCase): <c>{ id, widgetType, widgetData, displayName }</c>.
///
/// <para><b>Why no <c>kind</c> field</b>: the Home tab is never persisted — it is recreated
/// by <c>ensureHomeTab()</c> on every <c>WorkspacePane</c> mount. Only widget-kind tabs reach
/// this DTO, so <c>kind</c> would be a constant and is omitted.</para>
///
/// <para><b>Why <see cref="JsonElement"/> for <see cref="WidgetData"/></b>: the members differ per widget type. Which of them
/// are saved and returned, and in which form, is decided by the one table in <see cref="SessionTabContentRules"/>.</para>
///
/// <para><b>Placement (CLAUDE.md §10 / ADR-013)</b>: in-process DTO on the existing
/// <see cref="SessionPersistenceService"/> pipeline. No new DI module, no new service, no new
/// NuGet packages — purely additive to <see cref="StoredSession"/>. Cosmos partition key
/// <c>/tenantId</c> is unchanged (ADR-015).</para>
/// </summary>
/// <param name="Id">Tab identifier (client-generated, stable across persist/restore).</param>
/// <param name="WidgetType">Widget kind to re-resolve via the client widget registry on restore.</param>
/// <param name="WidgetData">The widget's data (see <see cref="SessionTabContentRules"/>); null if the widget has no state.</param>
/// <param name="DisplayName">Tab title displayed in the workspace tab strip: the general title of the widget type.</param>
/// <param name="Withheld">
/// Server only, never on the wire: this tab was not returned in full when the session was last reopened, so its absence from a
/// save does not mean it was closed. One of <see cref="WithheldNow"/>, <see cref="WithheldBefore"/>, or null.
/// </param>
public record StoredWorkspaceTab(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("widgetType")] string WidgetType,
    [property: JsonPropertyName("widgetData")] JsonElement? WidgetData,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("withheld")] string? Withheld = null)
{
    /// <summary>The tab was left out, or marked unavailable or "try again", at the last return.</summary>
    internal const string WithheldNow = "now";

    /// <summary>The tab was withheld before and has been returned in full since; no save has carried its draft back yet.</summary>
    internal const string WithheldBefore = "before";
}
