using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Sources.Csv;

/// <summary>
/// The <c>csv</c> source: each <c>.csv</c> and <c>.txt</c> file under the location is one source set, named after the file (spec FR-12).
/// </summary>
/// <remarks>
/// Options: <c>delimiter</c> (one character, or <c>tab</c>; default comma), <c>encoding</c> (a .NET name; default <c>utf-8</c>; a byte
/// order mark wins), <c>header</c> (<c>true</c> or <c>false</c>; without one the columns are <c>column1</c>, <c>column2</c>, ...). A value
/// is the field as the file writes it; an empty field is null. A row with bytes that are no text in the encoding is an error.
/// </remarks>
internal sealed class CsvSourceAdapter(ISourceFiles files, ILogger<CsvSourceAdapter> logger) : ISourceAdapter
{
    private static readonly string[] Extensions = [".csv", ".txt"];

    // The code pages (windows-1252 and the like) are not registered by default.
    static CsvSourceAdapter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public string Name => "csv";

    public async Task<SourceSchema> ReadSchemaAsync(SourceReference source, CancellationToken ct)
    {
        var settings = Settings(source);
        var parts = await PartsAsync(source, ct).ConfigureAwait(false);
        var sets = new List<SourceSet>(parts.Parts.Count);
        foreach (var part in parts.Parts)
        {
            await using var table = await CsvTable.OpenAsync(files, part.File, part.FileName, settings, ct).ConfigureAwait(false);
            var columns = settings.Header ? table.Columns : await table.ColumnsOfFirstRowAsync(ct).ConfigureAwait(false);

            // Without a header every row has the width of the first, so a further column does not exist, unless no row could be read.
            sets.Add(new SourceSet(part.Set, columns, ColumnsFromData: columns.Count == 0));
        }

        return new SourceSchema(sets);
    }

    public async IAsyncEnumerable<SourceRow> StreamRowsAsync(
        SourceReference source, string sourceSet, [EnumeratorCancellation] CancellationToken ct)
    {
        var settings = Settings(source);
        var parts = await PartsAsync(source, ct).ConfigureAwait(false);
        var part = SourceChecks.Find(parts.Parts, sourceSet);
        await using var table = await CsvTable.OpenAsync(files, part.File, part.FileName, settings, ct).ConfigureAwait(false);
        long rows = 0, errors = 0;
        try
        {
            await foreach (var row in table.RowsAsync(ct).ConfigureAwait(false))
            {
                rows++;
                errors += row.Error is null ? 0 : 1;
                yield return row;
            }
        }
        finally
        {
            logger.LogInformation(
                "Source set read. Adapter={Adapter} Rows={Rows} Errors={Errors} SkippedFiles={SkippedFiles}", Name, rows, errors, parts.Skipped);
        }
    }

    private async Task<SourceParts> PartsAsync(SourceReference source, CancellationToken ct)
    {
        var parts = await SourceChecks.FilesAsync(files, source.Location, Extensions, ct).ConfigureAwait(false);
        SourceChecks.UniqueSets(parts.Parts);
        return parts;
    }

    private static CsvSettings Settings(SourceReference source)
    {
        SourceChecks.Options(source, "delimiter", "encoding", "header");

        var delimiter = ',';
        if (source.Options.TryGetValue("delimiter", out var text))
        {
            delimiter = text == "tab" ? '\t'
                : text is [var one] && one is not ('"' or '\r' or '\n') ? one
                : throw new SourceReadException(SourceErrorCodes.OptionInvalid, "The option 'delimiter' must be one character, or tab.", SourceNames.Option("delimiter"));
        }

        Encoding encoding = Encoding.UTF8;
        if (source.Options.TryGetValue("encoding", out var name))
        {
            try
            {
                // The fallback is the job's own: a code page's writes a character that text can hold, a question mark or U+30FB.
                encoding = Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, new DecoderReplacementFallback("\uFFFD"));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                throw new SourceReadException(SourceErrorCodes.OptionInvalid, "The option 'encoding' names no encoding the job knows.", SourceNames.Option("encoding"));
            }
        }

        return new CsvSettings(delimiter, encoding, SourceChecks.Flag(source, "header", fallback: true));
    }
}
