using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Sources.Excel;

/// <summary>
/// The <c>excel</c> source: each sheet of each <c>.xlsx</c> file under the location is one source set, named after the sheet (spec FR-12).
/// </summary>
/// <remarks>
/// <para>Option: <c>header</c> (<c>true</c> or <c>false</c>). The header is the first row that holds something; its names start in column
/// A. Without a header the columns are <c>column1</c> (A), <c>column2</c>, ... up to the last column a row uses. An empty row is no row.</para>
/// <para>Values are text (<see cref="SourceText"/>): a number cell whose format is a date gives the date, in the 1900 or the 1904 system.
/// A formula gives the value the file keeps for it.</para>
/// </remarks>
internal sealed class ExcelSourceAdapter : ISourceAdapter
{
    private static readonly string[] Extensions = [".xlsx"];

    // The workbook of each sheet, from a source's schema read, so that reading a sheet opens one workbook and not all of them.
    private readonly ConditionalWeakTable<SourceReference, SourceParts> _sheets = [];

    private readonly ISourceFiles _files;
    private readonly ILogger<ExcelSourceAdapter> _logger;
    private readonly string _temporaryFolder;

    public ExcelSourceAdapter(ISourceFiles files, ILogger<ExcelSourceAdapter> logger)
        : this(files, logger, Path.GetTempPath())
    {
    }

    /// <summary>Test constructor: where the copies of the workbooks are written.</summary>
    internal ExcelSourceAdapter(ISourceFiles files, ILogger<ExcelSourceAdapter> logger, string temporaryFolder)
    {
        _files = files;
        _logger = logger;
        _temporaryFolder = temporaryFolder;
    }

    public string Name => "excel";

    public async Task<SourceSchema> ReadSchemaAsync(SourceReference source, CancellationToken ct)
    {
        var header = Header(source);
        var parts = new List<SourcePart>();
        var sets = new List<SourceSet>();
        var files = await SourceChecks.FilesAsync(_files, source.Location, Extensions, ct).ConfigureAwait(false);
        foreach (var file in files.Parts)
        {
            using var workbook = await OpenAsync(file, ct).ConfigureAwait(false);
            foreach (var sheet in workbook.Sheets)
            {
                ct.ThrowIfCancellationRequested();
                parts.Add(file with { Set = sheet });
                sets.Add(new SourceSet(sheet, Columns(workbook, sheet, file.FileName, header, ct), ColumnsFromData: !header));
            }
        }

        SourceChecks.UniqueSets(parts);
        _sheets.AddOrUpdate(source, files with { Parts = parts });
        return new SourceSchema(sets);
    }

    public async IAsyncEnumerable<SourceRow> StreamRowsAsync(
        SourceReference source, string sourceSet, [EnumeratorCancellation] CancellationToken ct)
    {
        var header = Header(source);
        var sheets = _sheets.TryGetValue(source, out var known) ? known : await SheetsAsync(source, ct).ConfigureAwait(false);
        var part = SourceChecks.Find(sheets.Parts, sourceSet);
        using var workbook = await OpenAsync(part, ct).ConfigureAwait(false);
        if (!workbook.Sheets.Contains(part.Set, StringComparer.Ordinal))
        {
            throw SourceChecks.UnknownSet(sourceSet); // the file was replaced since the schema read
        }

        long rows = 0, errors = 0;
        try
        {
            foreach (var row in Rows(workbook, part, header, ct))
            {
                ct.ThrowIfCancellationRequested();
                rows++;
                errors += row.Error is null ? 0 : 1;
                yield return row;
            }
        }
        finally
        {
            _logger.LogInformation(
                "Source set read. Adapter={Adapter} Rows={Rows} Errors={Errors} SkippedFiles={SkippedFiles}", Name, rows, errors, sheets.Skipped);
        }
    }

    private static bool Header(SourceReference source)
    {
        SourceChecks.Options(source, "header");
        return SourceChecks.Flag(source, "header", fallback: true);
    }

    /// <summary>The sheets of every workbook, for a source whose schema this adapter has not read.</summary>
    private async Task<SourceParts> SheetsAsync(SourceReference source, CancellationToken ct)
    {
        var parts = new List<SourcePart>();
        var files = await SourceChecks.FilesAsync(_files, source.Location, Extensions, ct).ConfigureAwait(false);
        foreach (var file in files.Parts)
        {
            using var workbook = await OpenAsync(file, ct).ConfigureAwait(false);
            parts.AddRange(workbook.Sheets.Select(sheet => file with { Set = sheet }));
        }

        SourceChecks.UniqueSets(parts);
        return files with { Parts = parts };
    }

    private Task<ExcelWorkbook> OpenAsync(SourcePart part, CancellationToken ct) =>
        ExcelWorkbook.OpenAsync(_files, part.File, part.FileName, _temporaryFolder, ct);

    private static IReadOnlyList<string> Columns(ExcelWorkbook workbook, string sheet, string fileName, bool header, CancellationToken ct)
    {
        if (!header)
        {
            return SourceChecks.Numbered(workbook.Rows(sheet, ct).Aggregate(0, (width, row) => Math.Max(width, row.Cells.Keys.Last())));
        }

        var first = workbook.Rows(sheet, ct).FirstOrDefault();
        return first is null ? [] : HeaderNames(first, Where(fileName, sheet), new SourceNames { Files = [fileName], Sets = [sheet] });
    }

    private static IReadOnlyList<string> HeaderNames(ExcelRow row, string where, SourceNames source)
    {
        if (row.Cells.Values.Any(cell => cell.ErrorCode is not null))
        {
            throw new SourceReadException(SourceErrorCodes.HeaderUnreadable, $"The header of {where} holds a cell that cannot be read.", source);
        }

        List<string> names = [.. Enumerable.Range(1, row.Cells.Keys.Last()).Select(column => row.Cells.GetValueOrDefault(column).Text ?? "")];
        SourceChecks.Header(names, where, source);
        return names;
    }

    private static string Where(string fileName, string sheet) => $"the file '{fileName}', sheet '{sheet}'";

    private static IEnumerable<SourceRow> Rows(ExcelWorkbook workbook, SourcePart part, bool header, CancellationToken ct)
    {
        var location = $"{part.FileName}, sheet '{part.Set}'";
        var columns = header ? null : Columns(workbook, part.Set, part.FileName, header: false, ct);
        long number = 0;
        foreach (var row in workbook.Rows(part.Set, ct))
        {
            if (columns is null)
            {
                columns = HeaderNames(row, Where(part.FileName, part.Set), new SourceNames { Files = [part.FileName], Sets = [part.Set] });
                continue;
            }

            yield return Row(++number, row, columns, location);
        }
    }

    private static SourceRow Row(long number, ExcelRow row, IReadOnlyList<string> columns, string location)
    {
        if (row.Cells.Keys.Last() > columns.Count)
        {
            return SourceChecks.Failed(number, location, SourceErrorCodes.ColumnCount,
                FormattableString.Invariant($"Row {row.Number} on the sheet: a value stands beyond the last column."));
        }

        var values = new Dictionary<string, object?>(columns.Count, StringComparer.Ordinal);
        for (var i = 0; i < columns.Count; i++)
        {
            var cell = row.Cells.GetValueOrDefault(i + 1);
            if (cell.ErrorCode is { } code)
            {
                var what = code switch
                {
                    SourceErrorCodes.CellError => "holds an Excel error",
                    SourceErrorCodes.CellFormulaNoValue => "holds a formula without its result; open the workbook in Excel and save it",
                    SourceErrorCodes.CellDateInvalid => "holds no date of the calendar in a cell formatted as a date",
                    SourceErrorCodes.NumberTooLong => "holds a number with more digits than can be kept",
                    SourceErrorCodes.EncodingInvalid => "holds a character that is no text",
                    _ => "cannot be read",
                };
                return SourceChecks.Failed(number, location, code,
                    FormattableString.Invariant($"Row {row.Number} on the sheet: column '{columns[i]}' {what}."));
            }

            values[columns[i]] = cell.Text;
        }

        return new SourceRow(number, values);
    }
}
