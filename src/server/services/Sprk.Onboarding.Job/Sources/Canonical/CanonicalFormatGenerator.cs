using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Sources.Canonical;

/// <summary>
/// The Spaarke canonical import format (spec FR-12), from the table descriptors alone: the document a partner reads and the JSON Schema of
/// the manifest. Pure, with LF line ends and ordinal order, so the same descriptors give the same bytes. A test compares both with the
/// committed files, and writes them when <see cref="RegenerateVariable"/> is set.
/// </summary>
internal static class CanonicalFormatGenerator
{
    public const int FormatVersion = 1;
    public const string ManifestFile = "manifest.json";
    public const string RegenerateVariable = "ONBOARDING_REGENERATE_CANONICAL_FORMAT";
    public const string SourceSystemPattern = "^[a-z0-9-]{1,50}\\z";

    /// <summary>A file name without a folder, so a manifest cannot point outside its own location.</summary>
    public const string FilePattern = "^[^/\\\\]+\\.csv\\z";

    /// <summary>The columns of a table's file, in order: the source id, the descriptor's columns, its lookups.</summary>
    public static IReadOnlyList<string> Columns(TableDescriptor table) =>
        [LandingColumns.SourceId, .. table.Columns, .. table.ParentLookups.Select(lookup => lookup.Column)];

    public static string Document(TableDescriptorRegistry tables)
    {
        var text = new StringBuilder();
        void Line(string line = "") => text.Append(line).Append('\n');

        Line("# Canonical import format");
        Line();
        Line("> Generated from the table descriptors by `Sprk.Onboarding.Job.Sources.Canonical.CanonicalFormatGenerator`. Do not edit by hand.");
        Line($"> To regenerate this file and the manifest schema, set the environment variable `{RegenerateVariable}=1` and run");
        Line("> `dotnet test tests/unit/Sprk.Onboarding.Job.Tests --filter CanonicalFormatDriftTests`.");
        Line();
        Line(FormattableString.Invariant($"Format version: {FormatVersion}. The mapping's source format is `canonical`."));
        Line();
        Line("## Files");
        Line();
        Line($"One `{ManifestFile}` and one file per table, all in one folder. A table you have no rows for is left out.");
        Line();
        Line("- Each table's file is UTF-8 CSV (RFC 4180) with a comma as delimiter and a header row.");
        Line("- The header holds the table's columns below, all of them, in that order.");
        Line("- An empty field is no value.");
        Line("- A date is `yyyy-MM-dd`, a date with a time `yyyy-MM-ddTHH:mm:ss`; a number is plain digits with a point; a two-option value is `true` or `false`.");
        Line();
        Line("## Manifest");
        Line();
        Line("Its JSON Schema is `src/server/services/Sprk.Onboarding.Job/Sources/Canonical/canonical-manifest.schema.json`.");
        Line();
        Line("| Member | Holds |");
        Line("|---|---|");
        Line(FormattableString.Invariant($"| `formatVersion` | {FormatVersion} |"));
        Line("| `sourceSystem` | The code of your source system: lower-case letters, digits and hyphens, 50 characters at most. It must be the source system of the import batch, or nothing is read. |");
        Line("| `tables` | One entry per file: `table`, `file` (the file's name) and `rows` (the number of rows, the header not counted). |");

        foreach (var table in tables.All)
        {
            Line();
            Line($"## Table `{table.Table}`");
            Line();
            Line($"File, for example: `{table.Table}.csv`");
            Line();
            Line("| Column | Holds |");
            Line("|---|---|");
            Line($"| `{LandingColumns.SourceId}` | The row's id in your system. Required, and unique in the file. |");
            foreach (var column in table.Columns)
            {
                Line($"| `{column}` | The column's value. |");
            }

            foreach (var lookup in table.ParentLookups)
            {
                Line(lookup.Reference
                    ? $"| `{lookup.Column}` | A text that a code list translates into a row of `{lookup.TargetTable}`. |"
                    : $"| `{lookup.Column}` | The `{LandingColumns.SourceId}` of a row of `{lookup.TargetTable}`. |");
            }

            Line();
            var set = LandingColumns.WriterOwned.Where(column => column != LandingColumns.SourceId).Order(StringComparer.Ordinal);
            Line($"Set by the load, so not in the file: {string.Join(", ", set.Select(column => $"`{column}`"))}.");
        }

        return text.ToString();
    }

    public static string Schema(TableDescriptorRegistry tables)
    {
        var entry = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("table", "file", "rows"),
            ["properties"] = new JsonObject
            {
                ["table"] = new JsonObject { ["enum"] = new JsonArray([.. tables.Tables.Select(table => JsonValue.Create(table))]) },
                ["file"] = new JsonObject { ["type"] = "string", ["pattern"] = FilePattern.Replace("\\z", "$", StringComparison.Ordinal) },
                ["rows"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0 },
            },
        };
        var schema = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["title"] = "Canonical import manifest",
            ["description"] = "Generated from the table descriptors by CanonicalFormatGenerator. Do not edit by hand.",
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("formatVersion", "sourceSystem", "tables"),
            ["properties"] = new JsonObject
            {
                ["formatVersion"] = new JsonObject { ["const"] = FormatVersion },
                ["sourceSystem"] = new JsonObject { ["type"] = "string", ["pattern"] = SourceSystemPattern.Replace("\\z", "$", StringComparison.Ordinal) },
                ["tables"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["items"] = entry },
            },
        };

        var options = new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        return schema.ToJsonString(options) + "\n";
    }
}
