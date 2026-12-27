using System.Globalization;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>A cell of a synthetic workbook.</summary>
internal sealed record Xl(CellValues? Type, string? Value, uint Style = 0, bool Shared = false, bool Formula = false)
{
    public static Xl Text(string text) => new(null, text, Shared: true);

    public static Xl Inline(string text) => new(CellValues.InlineString, text);

    public static Xl Number(string written, uint style = 0) => new(CellValues.Number, written, style);

    public static Xl Error { get; } = new(CellValues.Error, "#N/A");

    public static Xl Boolean(bool value) => new(CellValues.Boolean, value ? "1" : "0");

    public static Xl FormulaWithoutResult { get; } = new(null, null, Formula: true);

    public static Xl FormulaOfEmptyText { get; } = new(CellValues.String, "", Formula: true);

    public static Xl? Empty => null;
}

/// <summary>Builds synthetic <c>.xlsx</c> files. Each row is a list of cells from column A; null is no cell.</summary>
internal static class Workbooks
{
    // The cell styles, by index. 0 is General.
    public const uint Date = 1;          // built in 14
    public const uint DateAndTime = 2;   // built in 22
    public const uint CustomDate = 3;    // dd/mm/yyyy;@
    public const uint Duration = 4;      // built in 46, [h]:mm:ss
    public const uint TextWithLetters = 5; // 0 "days"
    public const uint ElapsedCustom = 6; // [hh]:mm
    public const uint ColouredDate = 7;  // [$-409][Red]d\-mmm\-yy
    public const uint Scientific = 8;    // built in 11

    public static byte[] One(params Xl?[][] rows) => Build(date1904: false, ("Sheet1", rows));

    public static byte[] Build(bool date1904, params (string Name, Xl?[][] Rows)[] sheets)
    {
        var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook(new WorkbookProperties { Date1904 = date1904 }, new Sheets());
            workbook.AddNewPart<WorkbookStylesPart>().Stylesheet = Styles();
            var strings = new SharedStringTable();
            workbook.AddNewPart<SharedStringTablePart>().SharedStringTable = strings;

            uint id = 1;
            foreach (var (name, rows) in sheets)
            {
                var part = workbook.AddNewPart<WorksheetPart>();
                var data = new SheetData();
                uint number = 0;
                foreach (var cells in rows)
                {
                    var row = new Row { RowIndex = ++number };
                    for (var i = 0; i < cells.Length; i++)
                    {
                        if (cells[i] is { } cell)
                        {
                            row.Append(Cell(cell, $"{(char)('A' + i)}{number.ToString(CultureInfo.InvariantCulture)}", strings));
                        }
                    }

                    data.Append(row);
                }

                part.Worksheet = new Worksheet(data);
                workbook.Workbook.GetFirstChild<Sheets>()!.Append(new Sheet { Id = workbook.GetIdOfPart(part), SheetId = id++, Name = name });
            }
        }

        return stream.ToArray();
    }

    /// <summary>The workbook with one part's XML changed, for what no library writes.</summary>
    public static byte[] Edit(byte[] workbook, string part, Func<string, string> change)
    {
        var stream = new MemoryStream();
        stream.Write(workbook);
        using (var package = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = package.Entries.Single(entry => entry.FullName.EndsWith(part, StringComparison.OrdinalIgnoreCase));
            using var content = entry.Open();
            var xml = new StreamReader(content).ReadToEnd();
            var changed = change(xml);
            if (changed == xml)
            {
                throw new InvalidOperationException("The part holds no such text.");
            }

            content.SetLength(0);
            content.Write(Encoding.UTF8.GetBytes(changed));
        }

        return stream.ToArray();
    }

    private static Cell Cell(Xl cell, string reference, SharedStringTable strings)
    {
        var result = new Cell { CellReference = reference, StyleIndex = cell.Style };
        if (cell.Shared)
        {
            result.DataType = CellValues.SharedString;
            result.CellValue = new CellValue(strings.ChildElements.Count.ToString(CultureInfo.InvariantCulture));

            // A phonetic guide is not part of the text.
            strings.Append(new SharedStringItem(
                new Run(new Text(cell.Value!)),
                new PhoneticRun(new Text("guide")) { BaseTextStartIndex = 0, EndingBaseIndex = 1 }));
        }
        else if (cell.Type == CellValues.InlineString)
        {
            result.DataType = CellValues.InlineString;
            result.InlineString = new InlineString(new Text(cell.Value!));
        }
        else
        {
            result.CellFormula = cell.Formula ? new CellFormula("A1") : null;
            if (cell.Type is { } type)
            {
                result.DataType = type;
            }

            if (cell.Value is { } value)
            {
                result.CellValue = new CellValue(value);
            }
        }

        return result;
    }

    private static Stylesheet Styles()
    {
        static NumberingFormat Format(uint id, string code) => new() { NumberFormatId = id, FormatCode = code };
        static CellFormat Style(uint format) => new() { NumberFormatId = format };

        return new Stylesheet(
            new NumberingFormats(
                Format(164, "dd/mm/yyyy;@"), Format(165, "0 \"days\""), Format(166, "[hh]:mm"), Format(167, "[$-409][Red]d\\-mmm\\-yy")),
            new CellFormats(Style(0), Style(14), Style(22), Style(164), Style(46), Style(165), Style(166), Style(167), Style(11)));
    }
}
