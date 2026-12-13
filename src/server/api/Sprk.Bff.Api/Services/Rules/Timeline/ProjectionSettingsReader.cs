using System.Text.Json.Nodes;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Timeline;

namespace Sprk.Bff.Api.Services.Rules.Timeline;

/// <summary>
/// Reads the <c>projection</c> section of a docketing settings body (task 418's settings, <c>content/docketing/schema/settings.schema.json</c>) into the
/// <see cref="ProjectionSettings"/> the projection takes (spaarke-rules-engine-r1 task 420). Pure. The body was checked against the schema when it
/// was saved; a body that does not read here (changed outside the settings service) is <see langword="null"/>, never a default: the route says
/// "settings unavailable" rather than project with limits nobody chose.
/// </summary>
internal static class ProjectionSettingsReader
{
    /// <summary>The settings of <paramref name="body"/>, or null when the body has no readable <c>projection</c> section.</summary>
    public static ProjectionSettings? Read(string? body)
    {
        JsonNode? root;
        try
        {
            root = string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        if (root is not JsonObject settings || settings["projection"] is not JsonObject projection)
        {
            return null;
        }

        if (!DatePeriod.TryParse(TextOf(projection["horizon"]), out var horizon)
            || projection["maxSteps"] is not JsonValue steps || !steps.TryGetValue<int>(out var maxSteps)
            || projection["expectations"] is not JsonArray expectations)
        {
            return null;
        }

        var specs = new List<ExpectedActionSpec>(expectations.Count);
        foreach (var node in expectations)
        {
            if (node is not JsonObject entry || ExpectationOf(entry) is not { } spec)
            {
                return null;
            }

            specs.Add(spec);
        }

        return new ProjectionSettings { Horizon = horizon, MaxSteps = maxSteps, Expectations = specs };
    }

    private static ExpectedActionSpec? ExpectationOf(JsonObject entry)
    {
        if (TextOf(entry["actionTypeCode"]) is not { Length: > 0 } code
            || TextOf(entry["anchorFact"]) is not { Length: > 0 } anchor
            || !DatePeriod.TryParse(TextOf(entry["lag"]), out var lag))
        {
            return null;
        }

        var stages = new List<string>();
        if (entry["whenStageCodes"] is { } stageNode)
        {
            if (stageNode is not JsonArray stageArray)
            {
                return null;
            }

            foreach (var stage in stageArray)
            {
                if (TextOf(stage) is not { Length: > 0 } text)
                {
                    return null;
                }

                stages.Add(text);
            }
        }

        var sets = new List<KeyValuePair<string, string>>();
        if (entry["setsCodes"] is { } setsNode)
        {
            if (setsNode is not JsonArray setsArray)
            {
                return null;
            }

            foreach (var set in setsArray)
            {
                if (set is not JsonObject pair || TextOf(pair["fact"]) is not { Length: > 0 } fact || TextOf(pair["code"]) is not { Length: > 0 } setCode)
                {
                    return null;
                }

                sets.Add(new KeyValuePair<string, string>(fact, setCode));
            }
        }

        return new ExpectedActionSpec { ActionTypeCode = code, AnchorFact = anchor, Lag = lag, WhenStageCodes = stages, SetsCodes = sets };
    }

    private static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
