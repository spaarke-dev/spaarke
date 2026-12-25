using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Spaarke.Rules.Migration.Input;

/// <summary>An allow-listed table was asked for, but its file is not in the legacy folder.</summary>
public sealed class MissingTableException(string fileName)
    : Exception($"Allow-listed legacy table '{fileName}' is missing from the legacy folder.")
{
    public string FileName { get; } = fileName;
}

/// <summary>A table name that is not on the explicit allow-list was requested.</summary>
public sealed class TableNotAllowListedException(string fileName)
    : Exception($"'{fileName}' is not on the allow-list of rule tables this tool reads.")
{
    public string FileName { get; } = fileName;
}

/// <summary>One decoded legacy row: column name to a number, string, boolean or null.</summary>
public sealed class LegacyRow(IReadOnlyDictionary<string, object?> values)
{
    private readonly IReadOnlyDictionary<string, object?> _values = values;

    /// <summary>The integer in the column, or null when it is missing, null or not an integer.</summary>
    public long? Long(string column)
    {
        if (!_values.TryGetValue(column, out var value))
        {
            return null;
        }

        return value switch
        {
            long l => l,
            string s when long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>The text in the column, or null when it is missing or null. Numbers and booleans are rendered invariantly.</summary>
    public string? Text(string column)
    {
        if (!_values.TryGetValue(column, out var value))
        {
            return null;
        }

        return value switch
        {
            null => null,
            string s => s,
            long l => l.ToString(CultureInfo.InvariantCulture),
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            _ => value.ToString(),
        };
    }

    /// <summary>The column as a flag: null when it is missing or null, else what <see cref="Flag"/> reads.</summary>
    public bool? NullableFlag(string column) =>
        _values.TryGetValue(column, out var value) && value is not null ? Flag(column) : null;

    /// <summary>True when the column holds a non-zero number or the boolean true.</summary>
    public bool Flag(string column)
    {
        if (!_values.TryGetValue(column, out var value))
        {
            return false;
        }

        return value switch
        {
            long l => l != 0,
            bool b => b,
            _ => false,
        };
    }
}

/// <summary>A frozen table: its file facts, its columns and (for rule and lookup tables) its rows.</summary>
public sealed record LegacyTable(
    AllowedTable Table,
    string Sha256,
    long Bytes,
    int RowCount,
    IReadOnlyList<string> Columns,
    IReadOnlyList<LegacyRow> Rows);

/// <summary>
/// Reads allow-listed legacy tables from the legacy folder in place. Every call is judged by the
/// <see cref="ForbiddenTables"/> guard first, then by the allow-list, and only then touches the file
/// system. The reader never lists the folder: it opens one explicitly named file per call.
/// </summary>
public sealed class LegacyTableReader
{
    public LegacyTableReader(string folder)
    {
        ForbiddenTables.EnsureAllowed(folder);
        Folder = folder;
    }

    public string Folder { get; }

    /// <summary>Hash, count and (when <paramref name="materialiseRows"/>) decode one allow-listed table.</summary>
    public LegacyTable Read(string fileName, bool materialiseRows = true)
    {
        ForbiddenTables.EnsureAllowed(fileName);

        if (!AllowedTables.TryGet(fileName, out var table))
        {
            throw new TableNotAllowListedException(fileName);
        }

        var path = Path.Combine(Folder, table.FileName);
        if (!File.Exists(path))
        {
            throw new MissingTableException(table.FileName);
        }

        var bytes = File.ReadAllBytes(path);
        var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Legacy table '{table.FileName}' is not a JSON array of rows.");
        }

        var columns = new SortedSet<string>(StringComparer.Ordinal);
        var rows = new List<LegacyRow>();
        var count = 0;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Legacy table '{table.FileName}' row {count + 1} is not an object.");
            }

            count++;
            Dictionary<string, object?>? values = materialiseRows ? new(StringComparer.Ordinal) : null;
            foreach (var property in element.EnumerateObject())
            {
                columns.Add(property.Name);
                if (values is not null)
                {
                    values[property.Name] = ToValue(property.Value);
                }
            }

            if (values is not null)
            {
                rows.Add(new LegacyRow(values));
            }
        }

        return new LegacyTable(table, sha256, bytes.LongLength, count, columns.ToArray(), rows);
    }

    private static object? ToValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => element.TryGetInt64(out var l) ? (object)l : element.GetDouble(),
        _ => element.GetRawText(),
    };
}
