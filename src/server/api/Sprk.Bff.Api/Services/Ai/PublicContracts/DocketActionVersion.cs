using System.Security.Cryptography;
using System.Text.Json;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// The version of a docketing Action: a hash of everything its row adds to the request (prompt, output schema, schema name, temperature),
/// so an edited row is another version. A calibration holds for one version; the eval computes it with this same code.
/// </summary>
/// <remarks>
/// <para><b>An Action with reference knowledge has no version</b>, so it never has a threshold: its request also holds text that is searched for on
/// the day, which no version can name. The same holds for an Action whose prompt has a <c>$choices</c> reference: its values are read from Dataverse
/// on the day. Any such key counts, whatever it refers to, and so does a prompt that is not JSON and mentions one.</para>
/// <para>The scripts that write the row format and escape JSON differently from the eval, which does not change what the Action says. So JSON is
/// compared by its content in its order (the order shapes the prompt), and other text as it is, but for line endings.</para>
/// </remarks>
internal static class DocketActionVersion
{
    /// <summary>The first 16 hex digits of the hash, as in <c>interpreter-thresholds.json</c>; null for an Action with reference knowledge or live choices.</summary>
    internal static string? Of(AnalysisAction action)
    {
        if (action.AllowsKnowledge || MayHaveLiveChoices(action.SystemPrompt))
        {
            return null;
        }

        using var content = new MemoryStream();
        using (var writer = new Utf8JsonWriter(content))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(action.Name);
            Write(writer, action.SystemPrompt);
            Write(writer, action.OutputSchemaJson);
            writer.WriteNumberValue((float)(action.Temperature ?? 0m)); // A row without one is sent as 0.
            writer.WriteEndArray();
        }

        return Convert.ToHexStringLower(SHA256.HashData(content.ToArray()))[..16];
    }

    /// <summary>Broader than what <c>LookupChoicesResolver</c> resolves, so that a reference it learns to read later is covered too.</summary>
    private static bool MayHaveLiveChoices(string? prompt)
    {
        try
        {
            using var json = JsonDocument.Parse(prompt ?? string.Empty);
            return HasChoicesKey(json.RootElement);
        }
        catch (JsonException)
        {
            return prompt?.Contains("choices", StringComparison.OrdinalIgnoreCase) == true;
        }
    }

    private static bool HasChoicesKey(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(p =>
            string.Equals(p.Name, "$choices", StringComparison.OrdinalIgnoreCase) || HasChoicesKey(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(HasChoicesKey),
        _ => false,
    };

    private static void Write(Utf8JsonWriter writer, string? text)
    {
        try
        {
            using var json = JsonDocument.Parse(text ?? string.Empty);
            json.RootElement.WriteTo(writer);
        }
        catch (JsonException)
        {
            writer.WriteStringValue(text?.ReplaceLineEndings("\n"));
        }
    }
}
