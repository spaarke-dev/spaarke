using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Sources;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// The one form of a JSON value as bytes: UTF-8 without a byte order mark or white space, members in ordinal order at every level, a number
/// in plain digits without trailing zeros, lists in the order given.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <c>ImportTriggerPolicy.ToCanonicalJson</c>. Extension: it writes one
/// fixed shape. Cost of doing nothing: two equal reports can have two hashes.</remarks>
internal static class CanonicalJson
{
    /// <exception cref="ArgumentException">A text or a member name holds half of a surrogate pair.</exception>
    public static byte[] Write(JsonNode? node)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) // the default encoder writes plain ASCII, whatever Unicode version the runtime has
        {
            Write(writer, node);
        }

        return buffer.ToArray();
    }

    private static void Write(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject members:
                writer.WriteStartObject();
                foreach (var (name, value) in members.OrderBy(member => member.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(Whole(name));
                    Write(writer, value);
                }

                writer.WriteEndObject();
                break;
            case JsonArray items:
                writer.WriteStartArray();
                foreach (var item in items)
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValue value when value.TryGetValue(out string? text):
                writer.WriteStringValue(Whole(text));
                break;
            default:
                var written = node.ToJsonString();
                writer.WriteRawValue(node.GetValueKind() is JsonValueKind.Number ? SourceText.Number(written) ?? written : written);
                break;
        }
    }

    /// <summary>The text itself. The writer would put U+FFFD in the place of half a pair.</summary>
    private static string Whole(string text) =>
        SourceText.HasLoneSurrogate(text) ? throw new ArgumentException("A report text must not hold half of a surrogate pair.", nameof(text)) : text;
}
