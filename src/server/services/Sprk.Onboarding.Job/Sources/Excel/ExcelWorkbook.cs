using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Sprk.Onboarding.Job.Sources.Excel;

/// <summary>A cell that holds something: its text, or why it has none that can be taken.</summary>
internal readonly record struct ExcelCell(string? Text, string? ErrorCode = null);

/// <summary>One sheet row that holds something, by its number on the sheet and its cells by column, from 1.</summary>
internal sealed record ExcelRow(long Number, SortedDictionary<int, ExcelCell> Cells);

/// <summary>
/// One <c>.xlsx</c> file, read from a copy in a temporary file, which is deleted when this is disposed. Sheets are read row by row
/// (SAX); the shared strings are held in memory.
/// </summary>
internal sealed partial class ExcelWorkbook : IDisposable
{
    private const int MaxColumn = 16_384; // XFD, the last column of a sheet

    // A date cell without an offset. Anything looser would take the day or the time zone of this machine.
    private static readonly string[] IsoDates = ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"];

    private readonly string _file;
    private readonly FileStream _copy;
    private readonly List<(string Name, WorksheetPart Part)> _sheets = [];
    private SpreadsheetDocument? _document;
    private List<string>? _strings;
    private bool?[]? _styles;
    private bool _date1904;

    private ExcelWorkbook(string file, FileStream copy)
    {
        _file = file;
        _copy = copy;
    }

    /// <summary>The names of the worksheets, in the workbook's order.</summary>
    public IReadOnlyList<string> Sheets => [.. _sheets.Select(sheet => sheet.Name)];

    /// <exception cref="SourceReadException">The file is no readable workbook.</exception>
    public static async Task<ExcelWorkbook> OpenAsync(
        ISourceFiles files, SourceFile file, string fileName, string temporaryFolder, CancellationToken ct)
    {
        // The package needs a stream it can seek in.
        var copy = new FileStream(
            Path.Combine(temporaryFolder, $"sprk-source-{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        var workbook = new ExcelWorkbook(fileName, copy);
        try
        {
            await using (var source = await files.OpenReadAsync(file, ct).ConfigureAwait(false))
            {
                await source.CopyToAsync(copy, ct).ConfigureAwait(false);
            }

            copy.Position = 0;
            workbook.Load();
            return workbook;
        }
        catch
        {
            workbook.Dispose();
            throw;
        }
    }

    /// <summary>The rows of the sheet that hold something, in sheet order.</summary>
    public IEnumerable<ExcelRow> Rows(string sheet, CancellationToken ct)
    {
        using var rows = Read(_sheets.First(candidate => candidate.Name == sheet).Part, ct).GetEnumerator();
        while (true)
        {
            bool more;
            try
            {
                more = rows.MoveNext();
            }
            catch (Exception ex) when (IsUnreadable(ex))
            {
                throw Invalid();
            }

            if (!more)
            {
                yield break;
            }

            yield return rows.Current;
        }
    }

    public void Dispose()
    {
        _document?.Dispose();
        _copy.Dispose();
    }

    private void Load()
    {
        try
        {
            _document = SpreadsheetDocument.Open(_copy, false);
            var part = _document.WorkbookPart;
            if (part?.Workbook?.Sheets is not { } sheets)
            {
                throw Invalid();
            }

            _date1904 = part.Workbook.WorkbookProperties?.Date1904?.Value ?? false;
            foreach (var sheet in sheets.Elements<Sheet>())
            {
                // A chart sheet holds no rows.
                if (sheet.Id?.Value is { } id && sheet.Name?.Value is { Length: > 0 } name && part.GetPartById(id) is WorksheetPart worksheet)
                {
                    _sheets.Add((name, worksheet));
                }
            }
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            throw Invalid();
        }
    }

    private IEnumerable<ExcelRow> Read(WorksheetPart part, CancellationToken ct)
    {
        _strings ??= SharedStrings(ct);
        _styles ??= Styles();

        using var reader = OpenXmlReader.Create(part);
        long number = 0;
        while (reader.Read())
        {
            if (reader.ElementType != typeof(Row) || !reader.IsStartElement)
            {
                continue;
            }

            ct.ThrowIfCancellationRequested();
            var row = (Row)reader.LoadCurrentElement()!;
            number = row.RowIndex?.Value ?? number + 1;
            var cells = new SortedDictionary<int, ExcelCell>();
            var column = 0;
            foreach (var cell in row.Elements<Cell>())
            {
                column = cell.CellReference?.Value is { } reference ? ColumnOf(reference) : column + 1;
                if (column is < 1 or > MaxColumn)
                {
                    throw Invalid();
                }

                if (Value(cell) is var value && (value.Text is not null || value.ErrorCode is not null))
                {
                    cells[column] = value;
                }
            }

            if (cells.Count > 0)
            {
                yield return new ExcelRow(number, cells);
            }
        }
    }

    private ExcelCell Value(Cell cell)
    {
        var type = cell.DataType?.Value;
        if (type == CellValues.InlineString)
        {
            return Text(cell.InlineString is { } inline ? Plain(inline) : null);
        }

        var written = cell.CellValue?.Text;
        if (type == CellValues.Error)
        {
            return new ExcelCell(null, SourceErrorCodes.CellError);
        }

        if (string.IsNullOrEmpty(written))
        {
            // A formula saved without its result (a workbook a tool wrote and Excel never opened) is not an empty cell.
            return cell.CellFormula is not null && cell.CellValue is null
                ? new ExcelCell(null, SourceErrorCodes.CellFormulaNoValue)
                : default;
        }

        if (type == CellValues.SharedString)
        {
            return int.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < _strings!.Count
                ? Text(_strings[index])
                : new ExcelCell(null, SourceErrorCodes.CellInvalid);
        }

        if (type == CellValues.String)
        {
            return Text(written);
        }

        if (type == CellValues.Boolean)
        {
            return written is "1" or "0"
                ? new ExcelCell(SourceText.Boolean(written == "1"))
                : new ExcelCell(null, SourceErrorCodes.CellInvalid);
        }

        var style = cell.StyleIndex?.Value ?? 0;
        var showsTime = style < _styles!.Length ? _styles[style] : null;
        if (type == CellValues.Date)
        {
            return DateTime.TryParseExact(written, IsoDates, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stated)
                ? new ExcelCell(SourceText.Date(stated, showsTime ?? false))
                : new ExcelCell(null, SourceErrorCodes.CellDateInvalid);
        }

        if (showsTime is { } shows)
        {
            if (!double.TryParse(written, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial)
                || ExcelDates.FromSerial(serial, _date1904) is not { } date)
            {
                return new ExcelCell(null, SourceErrorCodes.CellDateInvalid);
            }

            if (!_date1904 && date.Year == 1899)
            {
                // Day 0 of the 1900 system is no day: with a time it is a time alone, without one a date that was never entered.
                return shows ? new ExcelCell(SourceText.Time(date.TimeOfDay)) : new ExcelCell(null, SourceErrorCodes.CellDateInvalid);
            }

            return new ExcelCell(SourceText.Date(date, shows));
        }

        return SourceText.ExcelNumber(written) is { } plain
            ? new ExcelCell(plain)
            : new ExcelCell(null, SourceErrorCodes.NumberTooLong);
    }

    // A control character stands in the file as _x000D_ and the like: four hex digits. XmlConvert.DecodeName also takes eight, which Excel does not write.
    private static ExcelCell Text(string? written) =>
        string.IsNullOrEmpty(written) ? default
        : Escape().Replace(written, escape => ((char)Convert.ToInt32(escape.Groups["code"].Value, 16)).ToString()) is var text && SourceText.IsText(text) ? new ExcelCell(text)
        : new ExcelCell(null, SourceErrorCodes.EncodingInvalid);

    /// <summary>The text of a string item: its text and its runs, without the phonetic guide.</summary>
    private static string Plain(RstType item)
    {
        var text = new StringBuilder(item.GetFirstChild<Text>()?.Text);
        foreach (var run in item.Elements<Run>())
        {
            text.Append(run.Text?.Text);
        }

        return text.ToString();
    }

    private List<string> SharedStrings(CancellationToken ct)
    {
        var strings = new List<string>();
        if (_document!.WorkbookPart!.SharedStringTablePart is not { } part)
        {
            return strings;
        }

        using var reader = OpenXmlReader.Create(part);
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.ElementType == typeof(SharedStringItem) && reader.IsStartElement)
            {
                strings.Add(Plain((SharedStringItem)reader.LoadCurrentElement()!));
            }
        }

        return strings;
    }

    /// <summary>For each cell style, what <see cref="ExcelDates.ShowsTime"/> says of its number format.</summary>
    private bool?[] Styles()
    {
        var sheet = _document!.WorkbookPart!.WorkbookStylesPart?.Stylesheet;
        var codes = new Dictionary<uint, string>();
        foreach (var format in sheet?.NumberingFormats?.Elements<NumberingFormat>() ?? [])
        {
            if (format.NumberFormatId?.Value is { } id && format.FormatCode?.Value is { } code)
            {
                codes[id] = code;
            }
        }

        return [.. (sheet?.CellFormats?.Elements<CellFormat>() ?? []).Select(format =>
        {
            var id = format.NumberFormatId?.Value ?? 0;
            return ExcelDates.ShowsTime(id, codes.GetValueOrDefault(id));
        })];
    }

    private static int ColumnOf(string reference)
    {
        var column = 0;
        foreach (var c in reference)
        {
            if (!char.IsAsciiLetter(c) || column > MaxColumn)
            {
                break;
            }

            column = (column * 26) + (char.ToUpperInvariant(c) - 'A' + 1);
        }

        return column;
    }

    // The parser's own message may hold text of the file, so it is not passed on.
    private SourceReadException Invalid() =>
        new(SourceErrorCodes.WorkbookInvalid, $"The file '{_file}' is not a readable .xlsx workbook.", new SourceNames { Files = [_file] });

    [GeneratedRegex("_x(?<code>[0-9A-Fa-f]{4})_", RegexOptions.CultureInvariant)]
    private static partial Regex Escape();

    private static bool IsUnreadable(Exception ex) =>
        ex is OpenXmlPackageException or XmlException or InvalidDataException or FileFormatException or IOException or ArgumentException
            or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or NotSupportedException;
}
