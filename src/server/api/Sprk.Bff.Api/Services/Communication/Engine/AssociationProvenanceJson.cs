using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sprk.Bff.Api.Services.Communication.Engine;

/// <summary>
/// Edits to a STORED association trail (<c>sprk_associationprovenance</c>) that keep everything else in it as it is
/// (spaarkeai-word-add-in-r1 task 167): adding rung 5's labels after the save, and carrying them over when an unfiled
/// communication is filed.
/// </summary>
/// <remarks>Works on the JSON, not on <see cref="AssociationProvenance"/>: the review panel adds <c>overrideReason</c>,
/// <c>overriddenField</c> and <c>overriddenAt</c> to the stored <c>decision</c> (<c>ConnectionsWriteHandler.ts</c>), which the typed
/// record does not know and would drop.</remarks>
internal static class AssociationProvenanceJson
{
    /// <summary>What every signal of <see cref="Rungs.AiClassificationRung"/> starts its provenance with. The category is the
    /// model's free text, so it never identifies one.</summary>
    internal const string ClassificationPrefix = "ai-classify:";

    private const string SignalsProperty = "signals";
    private const string RungsFiredProperty = "rungsFired";
    private const string DecisionProperty = "decision";

    /// <summary>What the review panel adds to <c>decision</c> when a person overrides the engine's choice.</summary>
    private static readonly string[] OverrideProperties = ["overrideReason", "overriddenField", "overriddenAt"];

    /// <summary>The stored trail as an editable object, or <c>null</c> when it is not a JSON object with readable lists.</summary>
    internal static JsonObject? TryParse(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject trail
                && trail[SignalsProperty] is null or JsonArray
                && trail[RungsFiredProperty] is null or JsonArray
                    ? trail
                    : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // ArgumentException: a property written twice.
            return null;
        }
    }

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The stored trail to read, or <c>null</c> when there is none or it is not a trail (intake-pipeline-r1 task 040). One written
    /// before trails said so reads as <see cref="AssociationProvenance.Incomplete"/>.</summary>
    internal static AssociationProvenance? Read(string? json)
    {
        try
        {
            var trail = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<AssociationProvenance>(json, ReadOptions);
            return trail is { Version: < AssociationProvenance.FirstVersionWithIncomplete } ? trail with { Incomplete = true } : trail;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>True when the trail already holds rung 5's labels.</summary>
    internal static bool HasClassification(JsonObject trail) => ClassificationSignals(trail).Any();

    /// <summary>
    /// Adds <paramref name="signals"/> (rung 5's) and the rung's name to <paramref name="trail"/>, as many as fit
    /// <paramref name="maxLength"/> characters. Nothing else in the trail changes.
    /// </summary>
    /// <returns>How many were added; with 0 the trail is unchanged.</returns>
    internal static int AddClassification(
        JsonObject trail, IEnumerable<JsonNode> signals, JsonSerializerOptions options, int maxLength)
    {
        var stored = trail[SignalsProperty] as JsonArray;
        var storedRungs = trail[RungsFiredProperty] as JsonArray;

        var rungs = (storedRungs ?? [])
            .Select(r => r is JsonValue v && v.TryGetValue<string>(out var name) ? name : null)
            .OfType<string>()
            .Append(nameof(RungKind.AiClassification))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => (JsonNode?)JsonValue.Create(name))
            .ToArray();
        var list = (JsonArray?)stored?.DeepClone() ?? [];
        trail[RungsFiredProperty] = new JsonArray(rungs);
        trail[SignalsProperty] = list;

        var added = 0;
        foreach (var signal in signals)
        {
            list.Add(signal.DeepClone());
            if (trail.ToJsonString(options).Length <= maxLength)
                added++;
            else
                list.RemoveAt(list.Count - 1);
        }

        if (added == 0)
        {
            trail[SignalsProperty] = stored;
            trail[RungsFiredProperty] = storedRungs;
        }

        return added;
    }

    /// <summary>
    /// <paramref name="newJson"/> (the trail a filing is about to write) with what the row's stored trail holds and the filing did
    /// not produce: the review panel's override fields, then rung 5's labels, as far as they fit.
    /// </summary>
    internal static string CarryOver(string newJson, JsonObject stored, JsonSerializerOptions options, int maxLength)
    {
        if (TryParse(newJson) is not { } trail)
            return newJson;

        if (stored[DecisionProperty] is JsonObject storedDecision && trail[DecisionProperty] is JsonObject decision)
        {
            foreach (var property in OverrideProperties)
            {
                if (storedDecision[property] is not { } value)
                    continue;

                decision[property] = value.DeepClone();
                if (trail.ToJsonString(options).Length > maxLength)
                    decision.Remove(property);
            }
        }

        if (!HasClassification(trail))
        {
            var labels = ClassificationSignals(stored).ToList();
            if (labels.Count > 0)
                AddClassification(trail, labels, options, maxLength);
        }

        return trail.ToJsonString(options);
    }

    private static IEnumerable<JsonNode> ClassificationSignals(JsonObject trail) =>
        (trail[SignalsProperty] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(s => s["provenance"] is JsonValue value
                && value.TryGetValue<string>(out var text)
                && text.StartsWith(ClassificationPrefix, StringComparison.Ordinal));
}
