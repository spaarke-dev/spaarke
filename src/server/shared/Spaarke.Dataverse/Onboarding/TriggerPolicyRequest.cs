using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The operator's trigger policy REQUEST (<c>sprk_importbatch.sprk_triggerpolicyrequest</c>, D-ON-21/23; task 048): which preset, or a
/// custom policy document, before the job expands it into the batch's <c>sprk_triggerpolicy</c> at validate. ONE definition for both
/// sides: the BFF parses what an operator sends and stores <see cref="Canonical"/>; the onboarding job (task 034, ADR-052: it cannot
/// reference the BFF) parses the stored text with the same <see cref="Parse(string)"/>.
/// </summary>
/// <remarks>
/// <para>Canonical spellings (ordinal keys, no whitespace), so two spellings of one request store identically:
/// <c>{"preset":"delta"}</c>, <c>{"preset":"initial-import","recordCutoff":"yyyy-MM-dd"}</c> and
/// <c>{"document":{…<see cref="ImportTriggerPolicy.ToCanonicalJson"/>…},"preset":"custom"}</c>.</para>
/// <para>Structure only (D-ON-23 §1): the preset is one of the three; a cutoff is an absolute date, only on initial-import; a document
/// is only on custom and passes the policy's strict parse. Its column names are checked against the job's descriptors at validate.
/// Unknown and duplicate properties are refused.</para>
/// </remarks>
public sealed record TriggerPolicyRequest
{
    /// <summary>The preset name of a custom policy document.</summary>
    public const string PresetCustom = "custom";

    /// <summary>The earliest date a request or a batch date may name: Dataverse's date columns start here.</summary>
    public static readonly DateOnly MinDate = new(1753, 1, 1);

    /// <summary>The latest day a Dataverse date column takes.</summary>
    public static readonly DateOnly MaxDate = new(9999, 12, 30);

    private static readonly string[] Properties = ["document", "preset", "recordCutoff"];

    private TriggerPolicyRequest(string preset, DateOnly? recordCutoff, ImportTriggerPolicy? document, string canonical)
    {
        Preset = preset;
        RecordCutoff = recordCutoff;
        Document = document;
        Canonical = canonical;
    }

    /// <summary><see cref="TriggerPolicyPresets.InitialImportName"/>, <see cref="TriggerPolicyPresets.DeltaName"/> or <see cref="PresetCustom"/>.</summary>
    public string Preset { get; }

    /// <summary>The initial-import preset's cutoff; null for the others.</summary>
    public DateOnly? RecordCutoff { get; }

    /// <summary>The custom policy; null for the presets.</summary>
    public ImportTriggerPolicy? Document { get; }

    /// <summary>The canonical text the column stores.</summary>
    public string Canonical { get; }

    /// <summary>The outcome of a parse: the request, or the name of the property that is missing or invalid (never its value).</summary>
    public sealed record ParseResult(TriggerPolicyRequest? Request, string? InvalidField)
    {
        /// <summary>True when <see cref="Request"/> is set.</summary>
        public bool IsValid => Request is not null;
    }

    /// <summary>Parses stored or sent text. Text that is not one JSON object is invalid with field <c>request</c>.</summary>
    public static ParseResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ParseResult(null, "request");
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            return Parse(document.RootElement);
        }
        catch (JsonException)
        {
            return new ParseResult(null, "request");
        }
    }

    /// <summary>Parses a request element (see the type's remarks).</summary>
    public static ParseResult Parse(JsonElement element)
    {
        if (ReadObject(element, Properties) is not { } properties)
        {
            return new ParseResult(null, "request");
        }

        var hasCutoff = properties.ContainsKey("recordCutoff");
        var hasDocument = properties.ContainsKey("document");
        switch (ReadText(properties, "preset"))
        {
            case TriggerPolicyPresets.InitialImportName:
                if (hasDocument)
                {
                    return new ParseResult(null, "document");
                }

                if (!TryParseDate(ReadText(properties, "recordCutoff"), out var cutoff))
                {
                    return new ParseResult(null, "recordCutoff");
                }

                return Valid(TriggerPolicyPresets.InitialImportName, cutoff, null, w =>
                {
                    w.WriteString("preset", TriggerPolicyPresets.InitialImportName);
                    w.WriteString("recordCutoff", cutoff.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                });

            case TriggerPolicyPresets.DeltaName:
                if (hasCutoff || hasDocument)
                {
                    return new ParseResult(null, hasCutoff ? "recordCutoff" : "document");
                }

                return Valid(TriggerPolicyPresets.DeltaName, null, null, w => w.WriteString("preset", TriggerPolicyPresets.DeltaName));

            case PresetCustom:
                if (hasCutoff)
                {
                    return new ParseResult(null, "recordCutoff");
                }

                if (!properties.TryGetValue("document", out var body) || body.ValueKind != JsonValueKind.Object)
                {
                    return new ParseResult(null, "document");
                }

                ImportTriggerPolicy policy;
                try
                {
                    policy = ImportTriggerPolicy.Parse(body.GetRawText());
                }
                catch (TriggerPolicyException)
                {
                    return new ParseResult(null, "document");
                }

                var canonical = policy.ToCanonicalJson();
                return Valid(PresetCustom, null, policy, w =>
                {
                    w.WritePropertyName("document");
                    w.WriteRawValue(canonical, skipInputValidation: true);
                    w.WriteString("preset", PresetCustom);
                });

            default:
                return new ParseResult(null, "preset");
        }
    }

    /// <summary>
    /// An absolute <c>yyyy-MM-dd</c> date from <see cref="MinDate"/> to <see cref="MaxDate"/>. Anything relative ("today", "-30d"),
    /// malformed, or outside what a Dataverse date column holds is false.
    /// </summary>
    public static bool TryParseDate(string? text, out DateOnly date)
    {
        date = default;
        return text is { Length: 10 }
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            && date >= MinDate && date <= MaxDate;
    }

    private static ParseResult Valid(string preset, DateOnly? cutoff, ImportTriggerPolicy? document, Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return new ParseResult(new TriggerPolicyRequest(preset, cutoff, document, Encoding.UTF8.GetString(buffer.ToArray())), null);
    }

    /// <summary>The object's properties, or null when it is not an object, holds a duplicate, or holds a property not in <paramref name="allowed"/>.
    /// Also the BFF's reader of the batch create body, so a request and the body that carries it are read by the same rules.</summary>
    public static Dictionary<string, JsonElement>? ReadObject(JsonElement element, string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        try
        {
            foreach (var property in element.EnumerateObject())
            {
                if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !properties.TryAdd(property.Name, property.Value))
                {
                    return null;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // A property name that is not valid UTF-16 (a lone surrogate escape).
            return null;
        }

        return properties;
    }

    /// <summary>The named property's text; null when it is missing, not a string, empty, or not valid UTF-16.</summary>
    public static string? ReadText(Dictionary<string, JsonElement> properties, string name)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString() is { Length: > 0 } text ? text : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
