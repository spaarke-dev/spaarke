using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Spaarke.Rules.Migration.Reports;

/// <summary>
/// Deterministic JSON writer for the draft reports: two-space indent, LF newlines, no BOM, no
/// timestamps, ordinal key order supplied by the callers. Running the tool twice must give
/// byte-identical files (task 003 acceptance 3).
/// </summary>
public sealed class ReportJson
{
    /// <summary>Written on every report: migrated content is never labelled verified in R1.</summary>
    public const string Assurance = "migrated-draft";

    public const string Statement = "Draft - not counsel-verified. Generated from decoded legacy data; carries no legal assurance.";

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly MemoryStream _stream = new();

    public ReportJson(string schema)
    {
        Writer = new Utf8JsonWriter(_stream, new JsonWriterOptions
        {
            Indented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        Writer.WriteStartObject();
        Writer.WriteString("schema", schema);
        Writer.WriteString("assurance", Assurance);
        Writer.WriteString("statement", Statement);
    }

    public Utf8JsonWriter Writer { get; }

    /// <summary>Closes the document and returns it as text ending in one LF.</summary>
    public string Finish()
    {
        Writer.WriteEndObject();
        Writer.Flush();
        return Encoding.UTF8.GetString(_stream.ToArray()) + "\n";
    }

    /// <summary>An object of name to count, in ordinal key order.</summary>
    public void Counts(string name, IEnumerable<KeyValuePair<string, int>> counts)
    {
        Writer.WriteStartObject(name);
        foreach (var pair in counts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            Writer.WriteNumber(pair.Key, pair.Value);
        }

        Writer.WriteEndObject();
    }

    /// <summary>An array of ids, one line.</summary>
    public void Ids(string name, IEnumerable<long> ids)
    {
        Writer.WritePropertyName(name);
        Writer.WriteRawValue("[" + string.Join(",", ids) + "]");
    }

    /// <summary>An array of strings, one line.</summary>
    public void Strings(string name, IEnumerable<string> values)
    {
        Writer.WritePropertyName(name);
        Writer.WriteRawValue(JsonSerializer.Serialize(values.ToArray(), CompactOptions));
    }

    /// <summary>An array whose elements are written one compact object per line.</summary>
    public void Rows<T>(string name, IEnumerable<T> rows)
    {
        Writer.WriteStartArray(name);
        foreach (var row in rows)
        {
            Writer.WriteRawValue(JsonSerializer.Serialize(row, CompactOptions));
        }

        Writer.WriteEndArray();
    }
}
