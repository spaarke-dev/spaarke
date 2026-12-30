using System.Globalization;
using System.Text.Json;
using Sprk.Onboarding.Job.Sources;

namespace Sprk.Onboarding.Job.Staging;

/// <summary>
/// The row format shared by every store: one JSON object per line (NDJSON). Supported values are null, string, bool, integers that
/// fit a <see cref="long"/>, and float, double or decimal; read back as null, string, bool, <see cref="long"/> and
/// <see cref="decimal"/>. Errors name a value's TYPE at most, never a value or a column name (a column name can be a
/// customer's own).
/// </summary>
public static class StagingRowCodec
{
    private static readonly JsonWriterOptions WriterOptions = new() { Indented = false, SkipValidation = false };

    /// <summary>Writes <paramref name="row"/> as one JSON object followed by a line feed.</summary>
    /// <exception cref="ArgumentException">A column name is empty, or a value is of an unsupported type, not a finite number, or a text with half of a surrogate pair.</exception>
    public static void WriteLine(Stream output, IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(row);

        using (var writer = new Utf8JsonWriter(output, WriterOptions))
        {
            writer.WriteStartObject();
            foreach (var (column, value) in row)
            {
                if (string.IsNullOrEmpty(column))
                {
                    throw new ArgumentException("A row column name must not be empty.", nameof(row));
                }

                writer.WritePropertyName(column);
                WriteValue(writer, value);
            }

            writer.WriteEndObject();
        }

        output.WriteByte((byte)'\n');
    }

    /// <summary>Parses one NDJSON line into a column-to-value map (column order kept).</summary>
    /// <exception cref="InvalidDataException">The line is not a flat JSON object of supported values.</exception>
    public static Dictionary<string, object?> ReadLine(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("A staged row is not valid JSON.");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("A staged row is not a JSON object.");
            }

            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                row[property.Name] = ReadValue(property.Value);
            }

            return row;
        }
    }

    /// <summary>The value as a store gives it back: a value that was staged is its own answer.</summary>
    /// <exception cref="ArgumentException">A store would not take the value.</exception>
    internal static object? AsStored(object? value)
    {
        if (value is null or bool or long or decimal || value is string text && !SourceText.HasLoneSurrogate(text))
        {
            return value;
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteValue(writer, value);
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        return ReadValue(document.RootElement);
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null: writer.WriteNullValue(); break;
            // The writer would put U+FFFD in its place, and the value would come back changed.
            case string s when SourceText.HasLoneSurrogate(s):
                throw new ArgumentException("A row text must not hold half of a surrogate pair.", "row");
            case string s: writer.WriteStringValue(s); break;
            case bool b: writer.WriteBooleanValue(b); break;
            case sbyte or byte or short or ushort or int or uint or long:
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case ulong u when u <= long.MaxValue: writer.WriteNumberValue((long)u); break;
            case decimal d: writer.WriteNumberValue(d); break;
            case double d when double.IsFinite(d): writer.WriteNumberValue(d); break;
            case float f when float.IsFinite(f): writer.WriteNumberValue(f); break;
            case double or float:
                throw new ArgumentException("A row number must be finite.", "row");
            default:
                throw new ArgumentException(
                    $"A row value of type {value.GetType().Name} is not supported; format it as a string.", "row");
        }
    }

    private static object? ReadValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when element.TryGetInt64(out var l) => l,
        JsonValueKind.Number when element.TryGetDecimal(out var m) => m,
        JsonValueKind.Number => element.GetDouble(),
        _ => throw new InvalidDataException("A staged row holds a nested value."),
    };
}
