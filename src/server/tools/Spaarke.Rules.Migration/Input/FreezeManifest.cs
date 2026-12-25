using Spaarke.Rules.Migration.Reports;

namespace Spaarke.Rules.Migration.Input;

/// <summary>One frozen input file: name, role, hash and row count. No row content.</summary>
public sealed record FreezeEntry(string File, string Table, string Role, string Sha256, long Bytes, int Rows, IReadOnlyList<string> Columns);

/// <summary>
/// Step 0 of the migration spike: the SHA-256 and row count of every allow-listed legacy file.
/// The manifest names the forbidden prefixes only as excluded; it never lists, hashes or counts
/// such a file. It records the folder by label, not by path, so it does not change with the machine.
/// </summary>
public sealed class FreezeManifest
{
    public const string FolderLabel = "legacy-json";

    public FreezeManifest(IEnumerable<LegacyTable> tables)
    {
        Entries = tables
            .Select(t => new FreezeEntry(
                t.Table.FileName,
                t.Table.TableName,
                t.Table.Role.ToString().ToLowerInvariant(),
                t.Sha256,
                t.Bytes,
                t.RowCount,
                t.Columns))
            .OrderBy(e => e.File, StringComparer.Ordinal)
            .ToArray();
    }

    public IReadOnlyList<FreezeEntry> Entries { get; }

    public FreezeEntry? Find(string tableName) =>
        Entries.FirstOrDefault(e => string.Equals(e.Table, tableName, StringComparison.Ordinal));

    public string Render()
    {
        var json = new ReportJson("spaarke.rules.migration.freeze-manifest/1");
        var w = json.Writer;

        w.WriteStartObject("source");
        w.WriteString("folderLabel", FolderLabel);
        w.WriteString("origin", "Decoded JSON of the legacy IP rules database (bacpac), kept outside the repository and read in place.");
        w.WriteNumber("allowListedFiles", Entries.Count);
        w.WriteNumber("totalRows", Entries.Sum(e => (long)e.Rows));
        w.WriteEndObject();

        w.WriteStartObject("excluded");
        json.Strings("namePrefixes", ForbiddenTables.ForbiddenPrefixes);
        w.WriteString("matching", "case-insensitive on the final path segment, judged before any file is opened");
        w.WriteString("reason", "credentials and personal data");
        w.WriteBoolean("opened", false);
        w.WriteBoolean("hashed", false);
        w.WriteBoolean("counted", false);
        w.WriteString("alsoNotRead", "DataSync bookkeeping files (*_dss_tracking.json, *_dss.json): not on the allow-list");
        w.WriteEndObject();

        json.Rows("tables", Entries);

        return json.Finish();
    }
}
