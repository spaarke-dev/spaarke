using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources.Csv;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Sources.Canonical;

/// <summary>
/// The <c>canonical</c> source: the Spaarke canonical format, a <c>manifest.json</c> and one CSV file per table
/// (<see cref="CanonicalFormatGenerator"/>). The source sets are the tables. No options.
/// </summary>
/// <remarks>
/// The whole export is checked before a row is read: the manifest and its source system, a descriptor for each table, each file, and each file's columns. A file
/// that holds another number of rows than the manifest states ends with an error row.
/// </remarks>
internal sealed class CanonicalFormatSourceAdapter(
    ISourceFiles files, TableDescriptorRegistry tables, ILogger<CanonicalFormatSourceAdapter> logger) : ISourceAdapter
{
    private const long MaxManifestBytes = 1024 * 1024;

    private static readonly CsvSettings CommaUtf8 = new(',', Encoding.UTF8, Header: true);

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
    };

    public string Name => "canonical";

    public async Task<SourceSchema> ReadSchemaAsync(SourceReference source, CancellationToken ct)
    {
        var export = await CheckAsync(source, ct).ConfigureAwait(false);
        return new SourceSchema([.. export.Select(table => new SourceSet(table.Part.Set, table.Columns))]);
    }

    public async IAsyncEnumerable<SourceRow> StreamRowsAsync(
        SourceReference source, string sourceSet, [EnumeratorCancellation] CancellationToken ct)
    {
        var export = await CheckAsync(source, ct).ConfigureAwait(false);
        var part = SourceChecks.Find([.. export.Select(table => table.Part)], sourceSet);
        var expected = export.First(table => table.Part == part).Rows;
        await using var file = await CsvTable.OpenAsync(files, part.File, part.FileName, CommaUtf8, ct).ConfigureAwait(false);
        long rows = 0, errors = 0;
        try
        {
            await foreach (var row in file.RowsAsync(ct).ConfigureAwait(false))
            {
                rows++;
                errors += row.Error is null ? 0 : 1;
                yield return row;
            }

            if (rows != expected)
            {
                errors++;
                yield return SourceChecks.Failed(rows + 1, part.FileName, SourceErrorCodes.RowCountDiffers,
                    FormattableString.Invariant($"The manifest states {expected} rows and the file holds {rows}."));
            }
        }
        finally
        {
            logger.LogInformation("Source set read. Adapter={Adapter} Rows={Rows} Errors={Errors}", Name, rows, errors);
        }
    }

    private sealed record CanonicalTable(SourcePart Part, long Rows, IReadOnlyList<string> Columns);

    private async Task<IReadOnlyList<CanonicalTable>> CheckAsync(SourceReference source, CancellationToken ct)
    {
        SourceChecks.Options(source);
        var listed = (await files.ListAsync(source.Location, ct).ConfigureAwait(false)).ToDictionary(file => file.Name, StringComparer.Ordinal);
        var manifest = await ManifestAsync(listed.GetValueOrDefault(source.Location + CanonicalFormatGenerator.ManifestFile), source.SourceSystem, ct).ConfigureAwait(false);

        var export = new List<CanonicalTable>();
        foreach (var entry in manifest.Tables)
        {
            if (entry is null || !StagingPaths.IsValidTable(entry.Table) || !Regex.IsMatch(entry.File, CanonicalFormatGenerator.FilePattern, RegexOptions.CultureInvariant) || entry.Rows < 0)
            {
                throw Invalid("Each entry of 'tables' needs a table, the name of a .csv file without a folder, and a number of rows.");
            }

            var descriptor = tables.Find(entry.Table)
                ?? throw new SourceReadException(SourceErrorCodes.TableUnknown, $"The manifest names the table '{entry.Table}', which cannot be loaded.",
                    new SourceNames { Files = [CanonicalFormatGenerator.ManifestFile], Sets = [entry.Table] });
            if (export.Any(table => table.Part.Set == entry.Table))
            {
                throw Invalid($"The manifest names the table '{entry.Table}' twice.");
            }

            var file = listed.GetValueOrDefault(source.Location + entry.File)
                ?? throw new SourceReadException(SourceErrorCodes.FileMissing, $"The file '{entry.File}' of the table '{entry.Table}' is missing.",
                    new SourceNames { Files = [entry.File], Sets = [entry.Table] });
            var expected = CanonicalFormatGenerator.Columns(descriptor);
            await using (var csv = await CsvTable.OpenAsync(files, file, entry.File, CommaUtf8, ct).ConfigureAwait(false))
            {
                if (!csv.Columns.SequenceEqual(expected, StringComparer.Ordinal))
                {
                    throw Differs(entry, expected, csv.Columns);
                }
            }

            export.Add(new CanonicalTable(new SourcePart(entry.Table, file, entry.File), entry.Rows, expected));
        }

        return export;
    }

    private async Task<CanonicalManifest> DeserializeAsync(SourceFile file, CancellationToken ct)
    {
        await using var stream = await files.OpenReadAsync(file, ct).ConfigureAwait(false);
        try
        {
            return await JsonSerializer.DeserializeAsync<CanonicalManifest>(stream, Strict, ct).ConfigureAwait(false)
                ?? throw Invalid("The manifest is empty.");
        }
        catch (JsonException ex)
        {
            throw Invalid(FormattableString.Invariant($"Line {(ex.LineNumber ?? 0) + 1}: the manifest does not have the format's members."));
        }
    }

    private async Task<CanonicalManifest> ManifestAsync(SourceFile? file, string sourceSystem, CancellationToken ct)
    {
        if (file is null)
        {
            throw new SourceReadException(SourceErrorCodes.FileMissing, $"The file '{CanonicalFormatGenerator.ManifestFile}' is missing.", Manifest);
        }

        if (file.Length > MaxManifestBytes)
        {
            throw Invalid("The manifest is too large.");
        }

        var manifest = await DeserializeAsync(file, ct).ConfigureAwait(false);
        if (manifest.FormatVersion != CanonicalFormatGenerator.FormatVersion)
        {
            throw Invalid(FormattableString.Invariant($"The format version must be {CanonicalFormatGenerator.FormatVersion}."));
        }

        if (!Regex.IsMatch(manifest.SourceSystem, CanonicalFormatGenerator.SourceSystemPattern, RegexOptions.CultureInvariant))
        {
            throw Invalid("'sourceSystem' must be a code of lower-case letters, digits and hyphens, 50 characters at most.");
        }

        // The rows' keys belong to the system the batch was made for. An export of another one would take them over.
        if (!string.Equals(manifest.SourceSystem, sourceSystem, StringComparison.Ordinal))
        {
            throw new SourceReadException(
                SourceErrorCodes.SourceSystemDiffers, $"{CanonicalFormatGenerator.ManifestFile}: 'sourceSystem' is not the source system of the batch.", Manifest);
        }

        return manifest.Tables.Count > 0 ? manifest : throw Invalid("The manifest names no table.");
    }

    private static SourceReadException Invalid(string what) =>
        new(SourceErrorCodes.ManifestInvalid, $"{CanonicalFormatGenerator.ManifestFile}: {what}", Manifest);

    private static SourceNames Manifest => new() { Files = [CanonicalFormatGenerator.ManifestFile] };

    private static SourceReadException Differs(CanonicalManifestTable entry, IReadOnlyList<string> expected, IReadOnlyList<string> found)
    {
        static string Names(IEnumerable<string> columns) => string.Join(", ", columns.Select(column => $"'{column}'")) is { Length: > 0 } names ? names : "none";

        return new SourceReadException(
            SourceErrorCodes.ColumnsDiffer,
            $"The columns of the file '{entry.File}' differ from the format of the table '{entry.Table}'. Missing: "
            + $"{Names(expected.Except(found, StringComparer.Ordinal))}. Not in the format: {Names(found.Except(expected, StringComparer.Ordinal))}. "
            + "The order must be the format's.",
            // The format's own names only: the first line of a file without a header is a row, and its values are no names.
            new SourceNames { Files = [entry.File], Sets = [entry.Table], Columns = [.. expected.Except(found, StringComparer.Ordinal)] });
    }

    private sealed record CanonicalManifest
    {
        public required int FormatVersion { get; init; }

        public required string SourceSystem { get; init; }

        public required IReadOnlyList<CanonicalManifestTable?> Tables { get; init; }
    }

    private sealed record CanonicalManifestTable
    {
        public required string Table { get; init; }

        public required string File { get; init; }

        public required long Rows { get; init; }
    }
}
