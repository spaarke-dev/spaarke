using DocumentFormat.OpenXml.Spreadsheet;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Excel;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>The <c>excel</c> source (task 031, spec FR-12): sheets, shared strings, serial dates and rows that cannot be read.</summary>
public sealed class ExcelSourceAdapterTests : IDisposable
{
    private readonly InMemorySourceFiles _files = new();
    private readonly string _temporary = Directory.CreateTempSubdirectory("onboarding-excel-").FullName;

    private ExcelSourceAdapter Adapter => new(_files, NullLogger<ExcelSourceAdapter>.Instance, _temporary);

    public void Dispose() => Directory.Delete(_temporary, recursive: true);

    [Fact]
    public async Task Read_TwoSheets_AreTwoSourceSets_WithSharedStringsAsText()
    {
        _files.Add("book.xlsx", Workbooks.Build(
            date1904: false,
            ("People", [[Xl.Text("id"), Xl.Inline("name")], [Xl.Number("1"), Xl.Text("Ada")], [Xl.Empty], [Xl.Number("2")]]),
            ("Matters", [[Xl.Text("ref")], [Xl.Inline("M-1_x000D_")]])));

        var sets = await Adapter.SetsAsync();
        var people = await Adapter.RowsAsync("People");
        var matters = await Adapter.RowsAsync("Matters");

        sets.Select(s => s.Name).Should().Equal("People", "Matters");
        sets[0].Columns.Should().Equal("id", "name");
        sets.Should().OnlyContain(s => !s.ColumnsFromData, "the header names every column");
        people.Select(r => r.Cells()).Should().BeEquivalentTo(
            [new object?[] { "1", "Ada" }, ["2", null]], o => o.WithStrictOrdering());
        people.Select(r => r.RowNumber).Should().Equal(1, 2);
        matters.Should().ContainSingle().Which.Values["ref"].Should().Be("M-1\r");
    }

    [Theory]
    [InlineData(false, "46054")]
    [InlineData(true, "44592")]
    public async Task StreamRows_SerialDate_InThe1900AndThe1904System_IsTheSameDay(bool date1904, string serial)
    {
        _files.Add("book.xlsx", Workbooks.Build(date1904, ("s", [[Xl.Text("opened")], [Xl.Number(serial, Workbooks.Date)]])));

        var rows = await Adapter.RowsAsync("s");

        rows.Should().ContainSingle().Which.Values["opened"].Should().Be("2026-02-01");
    }

    [Theory]
    [InlineData("46054", Workbooks.Date, "2026-02-01")]
    [InlineData("46054.4375", Workbooks.Date, "2026-02-01T10:30:00")] // a time that is there is kept
    [InlineData("46054", Workbooks.DateAndTime, "2026-02-01T00:00:00")]
    [InlineData("46054.000011574075", Workbooks.DateAndTime, "2026-02-01T00:00:01")]
    [InlineData("46054.0000115735", Workbooks.DateAndTime, "2026-02-01T00:00:01")]
    [InlineData("46054.000005787", Workbooks.DateAndTime, "2026-02-01T00:00:00.5")]
    [InlineData("46054", Workbooks.CustomDate, "2026-02-01")]
    [InlineData("46054", Workbooks.ColouredDate, "2026-02-01")]
    [InlineData("1.5", Workbooks.Duration, "1.5")]
    [InlineData("1.5", Workbooks.ElapsedCustom, "1.5")]
    [InlineData("46054", Workbooks.TextWithLetters, "46054")]
    [InlineData("46054", 0u, "46054")]
    [InlineData("46054", Workbooks.Scientific, "46054")]
    [InlineData("1", Workbooks.Date, "1900-01-01")]
    [InlineData("59", Workbooks.Date, "1900-02-28")]
    [InlineData("61", Workbooks.Date, "1900-03-01")]
    [InlineData("0.5", Workbooks.DateAndTime, "12:00:00")] // a time alone has no day
    public async Task StreamRows_NumberCell_IsADateOnlyWhenItsFormatSaysSo(string written, uint style, string expected)
    {
        _files.Add("book.xlsx", Workbooks.One([Xl.Text("v")], [Xl.Number(written, style)]));

        var rows = await Adapter.RowsAsync("Sheet1");

        rows.Should().ContainSingle().Which.Values["v"].Should().Be(expected);
    }

    [Theory]
    [InlineData("1234.5599999999999", "1234.56")]
    [InlineData("0.10000000000000001", "0.1")]
    [InlineData("1.23E+4", "12300")]
    [InlineData("1234.0", "1234")]
    public async Task StreamRows_NumberCell_IsPlainDecimalText(string written, string expected)
    {
        _files.Add("book.xlsx", Workbooks.One([Xl.Text("v"), Xl.Text("b")], [Xl.Number(written), Xl.Boolean(true)]));

        var rows = await Adapter.RowsAsync("Sheet1");

        rows.Should().ContainSingle().Which.Cells().Should().Equal(expected, "true");
    }

    [Theory]
    [InlineData("_x0041_", "A")]
    [InlineData("_x005F_x0041_", "_x0041_")] // an escaped underscore: the text itself
    [InlineData("_x00000041_", "_x00000041_")] // eight digits are no escape of Excel's
    [InlineData("_x41_", "_x41_")]
    public async Task StreamRows_EscapedCharacter_IsDecodedOnlyInExcelsForm(string written, string expected)
    {
        _files.Add("book.xlsx", Workbooks.One([Xl.Text("t")], [Xl.Text(written)]));

        (await Adapter.RowsAsync("Sheet1")).Should().ContainSingle().Which.Values["t"].Should().Be(expected);
    }

    [Fact]
    public async Task StreamRows_FormulaWithoutItsResult_IsARowError_AndOneOfEmptyTextIsEmpty()
    {
        _files.Add("book.xlsx", Workbooks.One(
            [Xl.Text("id"), Xl.Text("f")], [Xl.Number("1"), Xl.FormulaWithoutResult], [Xl.Number("2"), Xl.FormulaOfEmptyText]));

        var rows = await Adapter.RowsAsync("Sheet1");

        rows.Select(r => r.Error?.Code).Should().Equal(SourceErrorCodes.CellFormulaNoValue, null);
        rows[1].Values["f"].Should().BeNull();
    }

    [Fact]
    public async Task StreamRows_FormulaTextAndIsoDateCells_AreRead()
    {
        _files.Add("book.xlsx", Workbooks.One(
            [Xl.Text("f"), Xl.Text("d")],
            [new Xl(CellValues.String, "from a formula"), new Xl(CellValues.Date, "2026-02-01", Workbooks.Date)]));

        var rows = await Adapter.RowsAsync("Sheet1");

        rows.Should().ContainSingle().Which.Cells().Should().Equal("from a formula", "2026-02-01");
    }

    [Theory]
    [InlineData("2026-02-01T23:30:00-05:00")]
    [InlineData("2026-02-01T00:00:00Z")]
    [InlineData("10:30:00")] // a time alone would take this machine's day
    public async Task StreamRows_IsoDateCell_ThatNeedsThisMachinesClockOrZone_IsARowError(string written)
    {
        _files.Add("book.xlsx", Workbooks.One([Xl.Text("d")], [new Xl(CellValues.Date, written)], [new Xl(CellValues.Date, "2026-02-01T10:30:00.500")]));

        var rows = await Adapter.RowsAsync("Sheet1");

        rows.Select(r => r.Error?.Code).Should().Equal(SourceErrorCodes.CellDateInvalid, null);
        rows[1].Values["d"].Should().Be("2026-02-01T10:30:00.5");
    }

    public static TheoryData<string, string> TextsThatAreNone()
    {
        var cases = new TheoryData<string, string>();
        foreach (var kind in new[] { "shared", "inline", "formula" })
        {
            cases.Add(kind, "x_xD83D_"); // half of a pair, as the file escapes it
            cases.Add(kind, "_xDE00__xD83D_");
            cases.Add(kind, "x\uFFFD");
        }

        return cases;
    }

    private static Xl TextCell(string kind, string text) => kind switch
    {
        "shared" => Xl.Text(text),
        "inline" => Xl.Inline(text),
        _ => new Xl(CellValues.String, text, Formula: true),
    };

    [Theory]
    [MemberData(nameof(TextsThatAreNone))]
    public async Task StreamRows_TextWithAHalfPairOrAReplacementCharacter_FailsItsRowOrItsHeader(string kind, string text)
    {
        _files.Add("book.xlsx", Workbooks.One(
            [Xl.Text("id"), Xl.Text("t")], [Xl.Number("1"), TextCell(kind, text)], [Xl.Number("2"), TextCell(kind, "_xD83D__xDE00_")]));
        _files.Add("header.xlsx", Workbooks.Build(date1904: false, ("header", [[TextCell(kind, text)], [Xl.Number("1")]])));

        var rows = await Adapter.RowsAsync("Sheet1");
        var header = () => Adapter.RowsAsync("header");

        rows.Select(r => r.Error?.Code).Should().Equal(SourceErrorCodes.EncodingInvalid, null);
        rows[0].Error!.Reason.Should().StartWith("Row 2 on the sheet: column 't'");
        rows[1].Values["t"].Should().Be("\U0001F600");
        (await header.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(SourceErrorCodes.HeaderUnreadable);
    }

    [Fact]
    public async Task StreamRows_AfterTheSchemaRead_OpensTheSheetsWorkbookOnly()
    {
        var source = SourceAdapterTestExtensions.Source();
        var adapter = Adapter;
        foreach (var file in new[] { "a", "b", "c" })
        {
            _files.Add($"{file}.xlsx", Workbooks.Build(date1904: false, ($"{file}1", [[Xl.Text("v")], [Xl.Text(file)]]), ($"{file}2", [[Xl.Text("v")]])));
        }

        var sets = (await adapter.ReadSchemaAsync(source, CancellationToken.None)).Sets;
        _files.Opened.Should().Be(3);
        var read = new List<object?>();
        foreach (var set in sets)
        {
            await foreach (var row in adapter.StreamRowsAsync(source, set.Name, CancellationToken.None))
            {
                read.Add(row.Values["v"]);
            }
        }

        read.Should().Equal("a", "b", "c");
        _files.Opened.Should().Be(3 + 6, "each of the six sheets opens one workbook");
    }

    [Fact]
    public async Task StreamRows_SheetThatLeftItsWorkbookAfterTheSchemaRead_IsUnknown()
    {
        var source = SourceAdapterTestExtensions.Source();
        var adapter = Adapter;
        _files.Add("a.xlsx", Workbooks.One([Xl.Text("v")]));
        await adapter.ReadSchemaAsync(source, CancellationToken.None);
        _files.Add("a.xlsx", Workbooks.Build(date1904: false, ("Renamed", [[Xl.Text("v")]])));

        var act = async () => await adapter.StreamRowsAsync(source, "Sheet1", CancellationToken.None).ToListAsync();

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(SourceErrorCodes.SetUnknown);
    }

    [Theory]
    [InlineData("sharedstrings", "</x:sst>", "<", "true")]
    [InlineData("sheet1", "r=\"A3\"", "r=\"ZZZZ3\"", "false")]
    public async Task StreamRows_CancelledBeforeTheSharedStringsOrTheColumnScan_ReadsNoFurther(string part, string text, string broken, string header)
    {
        // What stands behind the point of the cancellation cannot be read, so going on would say workbook-invalid.
        _files.Add("book.xlsx", Workbooks.Edit(
            Workbooks.One([Xl.Text("1")], [Xl.Text("2")], [Xl.Text("3")]), $"{part}.xml", xml => xml.Replace(text, broken, StringComparison.Ordinal)));
        using var cancel = new CancellationTokenSource();
        var closed = 0;
        _files.OnClosed = () =>
        {
            if (++closed == 2)
            {
                cancel.Cancel(); // the workbook is copied for the second time: its rows come next
            }
        };

        var act = async () => await Adapter.StreamRowsAsync(SourceAdapterTestExtensions.Source(("header", header)), "Sheet1", cancel.Token).ToListAsync();

        await act.Should().ThrowAsync<OperationCanceledException>();
        Directory.GetFiles(_temporary).Should().BeEmpty();
    }

    [Theory]
    [InlineData("#N/A", 0u, SourceErrorCodes.CellError)]
    [InlineData("60", Workbooks.Date, SourceErrorCodes.CellDateInvalid)] // 29 February 1900, which there was not
    [InlineData("-1", Workbooks.Date, SourceErrorCodes.CellDateInvalid)]
    [InlineData("0", Workbooks.Date, SourceErrorCodes.CellDateInvalid)] // "0 January 1900", a date never entered
    [InlineData("1E+40", 0u, SourceErrorCodes.NumberTooLong)]
    public async Task StreamRows_CellThatCannotBeTaken_IsARowErrorNamingTheColumn(string written, uint style, string code)
    {
        var cell = written == "#N/A" ? Xl.Error : Xl.Number(written, style);
        _files.Add("book.xlsx", Workbooks.One([Xl.Text("id"), Xl.Text("when")], [Xl.Number("1"), cell], [Xl.Number("2")]));

        var rows = await Adapter.RowsAsync("Sheet1");

        rows.Select(r => r.Error?.Code).Should().Equal(code, null);
        rows[0].Error!.Location.Should().Be("book.xlsx, sheet 'Sheet1'");
        rows[0].Error!.Reason.Should().StartWith("Row 2 on the sheet: column 'when'");
        rows[1].Values["id"].Should().Be("2");
    }

    [Fact]
    public async Task StreamRows_ValueBeyondTheHeader_IsARowError()
    {
        _files.Add("book.xlsx", Workbooks.One([Xl.Text("a")], [Xl.Number("1"), Xl.Number("2")], [Xl.Number("3")]));

        var rows = await Adapter.RowsAsync("Sheet1");

        rows.Select(r => r.Error?.Code).Should().Equal(SourceErrorCodes.ColumnCount, null);
    }

    [Fact]
    public async Task StreamRows_WithoutAHeader_NumbersTheColumnsUpToTheLastOneUsed()
    {
        _files.Add("book.xlsx", Workbooks.One([Xl.Number("1")], [Xl.Empty, Xl.Empty, Xl.Number("3")]));

        var sets = await Adapter.SetsAsync(("header", "false"));
        var rows = await Adapter.RowsAsync("Sheet1", ("header", "false"));

        sets.Single().Columns.Should().Equal("column1", "column2", "column3");
        sets.Single().ColumnsFromData.Should().BeTrue("a last column that no row uses is not among them");
        rows.Select(r => r.Cells()).Should().BeEquivalentTo(
            [new object?[] { "1", null, null }, [null, null, "3"]], o => o.WithStrictOrdering());
    }

    [Theory]
    [InlineData("name", "Name", SourceErrorCodes.HeaderRepeated, "'Name'")]
    [InlineData("name", null, SourceErrorCodes.HeaderEmpty, "Column 2")]
    public async Task Read_BadHeader_FailsBeforeAnyRow_NamingTheColumn(string first, string? second, string code, string named)
    {
        _files.Add("book.xlsx", Workbooks.One(
            [Xl.Text(first), second is null ? null : Xl.Text(second), second is null ? Xl.Text("z") : null], [Xl.Number("1")]));

        var schema = async () => await Adapter.SetsAsync();
        var rows = async () => await Adapter.RowsAsync("Sheet1");

        var error = (await schema.Should().ThrowAsync<SourceReadException>()).Which;
        error.Code.Should().Be(code);
        error.Message.Should().Contain(named);
        (await rows.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(code);
    }

    [Fact]
    public async Task Read_OneSheetNameInTwoFiles_FailsBeforeAnyRow_NamingTheFiles()
    {
        var book = Workbooks.One([Xl.Text("a")], [Xl.Number("1")]);
        _files.Add("a.xlsx", book).Add("b.xlsx", book);

        var schema = async () => await Adapter.SetsAsync();
        var rows = async () => await Adapter.RowsAsync("Sheet1");

        (await schema.Should().ThrowAsync<SourceReadException>()).Which.Message.Should().Contain("'a.xlsx'").And.Contain("'b.xlsx'");
        (await rows.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(SourceErrorCodes.SetRepeated);
    }

    [Theory]
    [InlineData("seperator", "x", SourceErrorCodes.OptionUnknown)]
    [InlineData("header", "1", SourceErrorCodes.OptionInvalid)]
    public async Task Read_UnknownOrBadOption_FailsNamingIt(string name, string value, string code)
    {
        var act = async () => await Adapter.SetsAsync((name, value));

        var error = (await act.Should().ThrowAsync<SourceReadException>()).Which;
        error.Code.Should().Be(code);
        error.Message.Should().Contain($"'{name}'");
    }

    [Fact]
    public async Task ReadSchema_FileThatIsNoWorkbook_FailsNamingIt_AndLeavesNoCopy()
    {
        _files.Add("broken.xlsx", "this is not a zip");

        var act = async () => await Adapter.SetsAsync();

        var error = (await act.Should().ThrowAsync<SourceReadException>()).Which;
        error.Code.Should().Be(SourceErrorCodes.WorkbookInvalid);
        error.Message.Should().Contain("'broken.xlsx'");
        error.InnerException.Should().BeNull();
        _files.OpenStreams.Should().Be(0);
        Directory.GetFiles(_temporary).Should().BeEmpty();
    }

    [Fact]
    public async Task StreamRows_ReadThroughStoppedOrCancelled_LeavesNoCopyAndNoOpenStream()
    {
        _files.Add("book.xlsx", Workbooks.One([Xl.Text("a")], [Xl.Number("1")], [Xl.Number("2")]));
        var source = SourceAdapterTestExtensions.Source();

        await Adapter.RowsAsync("Sheet1");
        Directory.GetFiles(_temporary).Should().BeEmpty();

        await foreach (var _ in Adapter.StreamRowsAsync(source, "Sheet1", CancellationToken.None))
        {
            Directory.GetFiles(_temporary).Should().ContainSingle("the workbook is read from a copy");
            break;
        }

        using var cancel = new CancellationTokenSource();
        var act = async () =>
        {
            await foreach (var _ in Adapter.StreamRowsAsync(source, "Sheet1", cancel.Token))
            {
                await cancel.CancelAsync();
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        Directory.GetFiles(_temporary).Should().BeEmpty();
        _files.OpenStreams.Should().Be(0);
    }
}
