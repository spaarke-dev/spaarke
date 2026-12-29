using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Csv;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>The <c>csv</c> source (task 031, spec FR-12): delimiters, encodings, quoting, and rows that cannot be read.</summary>
public class CsvSourceAdapterTests
{
    private readonly InMemorySourceFiles _files = new();

    private CsvSourceAdapter Adapter => new(_files, NullLogger<CsvSourceAdapter>.Instance);

    [Theory]
    [InlineData(";", "id;name\r\n1;a,b\r\n")]
    [InlineData("tab", "id\tname\n1\ta,b\n")]
    [InlineData("|", "id|name\r1|a,b")]
    public async Task StreamRows_WithADelimiter_ReadsColumnsAndValues(string delimiter, string text)
    {
        _files.Add("people.csv", text);

        var sets = await Adapter.SetsAsync(("delimiter", delimiter));
        var rows = await Adapter.RowsAsync("people", ("delimiter", delimiter));

        sets.Should().ContainSingle().Which.Columns.Should().Equal("id", "name");
        sets.Single().ColumnsFromData.Should().BeFalse("the header names every column");
        rows.Should().ContainSingle().Which.Cells().Should().Equal("1", "a,b");
    }

    [Fact]
    public async Task StreamRows_QuotedFields_KeepTheDelimiterADoubledQuoteAndALineEnd()
    {
        _files.Add("people.csv", "a,b,c\r\n\"x,y\",\"say \"\"no\"\"\",\"one\r\ntwo\"\r\nplain \"quote\",\"\",3\r\n");

        var rows = await Adapter.RowsAsync("people");

        rows.Select(r => r.Cells()).Should().BeEquivalentTo(
            [new object?[] { "x,y", "say \"no\"", "one\r\ntwo" }, ["plain \"quote\"", null, "3"]], o => o.WithStrictOrdering());
        rows.Select(r => r.RowNumber).Should().Equal(1, 2);
    }

    [Fact]
    public async Task StreamRows_Values_StandAsTheFileWritesThem()
    {
        // A blank line is no row; an empty field is null.
        _files.Add("people.csv", "id,n,d,s,e\n\n00123,1.0,02/01/2026, padded ,\n\n");

        var rows = await Adapter.RowsAsync("people");

        rows.Should().ContainSingle().Which.Cells().Should().Equal("00123", "1.0", "02/01/2026", " padded ", null);
    }

    [Fact]
    public async Task StreamRows_Windows1252_IsDecoded()
    {
        _files.Add("people.csv", [.. "name\r\nCaf"u8, 0xE9, (byte)' ', 0x80, (byte)'\r', (byte)'\n']);

        var rows = await Adapter.RowsAsync("people", ("encoding", "windows-1252"));

        rows.Should().ContainSingle().Which.Values["name"].Should().Be("Café €");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("windows-1252")] // a byte order mark wins
    public async Task StreamRows_Utf8ByteOrderMark_IsNoPartOfTheFirstName(string? encoding)
    {
        _files.Add("people.csv", [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("name\nCafé\n")]);
        (string, string)[] options = encoding is null ? [] : [("encoding", encoding)];

        var rows = await Adapter.RowsAsync("people", options);

        rows.Should().ContainSingle().Which.Values.Should().ContainKey("name").WhoseValue.Should().Be("Café");
    }

    [Fact]
    public async Task StreamRows_WithoutAHeader_NumbersTheColumns()
    {
        _files.Add("people.csv", "1,a\n2,b\n3\n");

        var sets = await Adapter.SetsAsync(("header", "false"));
        var rows = await Adapter.RowsAsync("people", ("header", "false"));

        sets.Single().Columns.Should().Equal("column1", "column2");
        sets.Single().ColumnsFromData.Should().BeFalse("every row has the width of the first");
        rows.Take(2).Select(r => r.Values["column2"]).Should().Equal("a", "b");
        rows[2].Error!.Code.Should().Be(SourceErrorCodes.ColumnCount);
    }

    [Theory]
    [InlineData("", "true")]
    [InlineData("", "false")]
    [InlineData("1,\"x\"y\n", "false")] // no row can be read
    public async Task ReadSchema_NothingShowsTheColumns_HasNone_AndSaysTheyComeFromTheData(string text, string header)
    {
        _files.Add("people.csv", text);

        var set = (await Adapter.SetsAsync(("header", header))).Single();

        set.Columns.Should().BeEmpty();
        set.ColumnsFromData.Should().BeTrue();
    }

    [Fact]
    public async Task StreamRows_WrongColumnCount_IsOneRowError_AndTheNextRowsAreRead()
    {
        _files.Add("people.csv", "a,b\n1,2\n3\n4,5,6\n7,8\n");

        var rows = await Adapter.RowsAsync("people");

        rows.Select(r => r.Error?.Code).Should().Equal(null, SourceErrorCodes.ColumnCount, SourceErrorCodes.ColumnCount, null);
        rows.Select(r => r.RowNumber).Should().Equal(1, 2, 3, 4);
        rows[1].Error!.Location.Should().Be("people.csv");
        rows[1].Error!.Reason.Should().StartWith("Line 3:");
        rows[1].Values.Should().BeEmpty();
        rows[3].Cells().Should().Equal("7", "8");
    }

    [Theory]
    [InlineData("a,b\n1,\"x\"y\n2,z\n3,w\n", SourceErrorCodes.RecordTextAfterQuote)]
    [InlineData("a,b\n1,\"never closed\n2,z\n3,w\n", SourceErrorCodes.RecordQuoteOpen)]
    [InlineData("a,b\n1,\"closed by the next\n2,\"z\"\n3,w\n", SourceErrorCodes.RecordTextAfterQuote)]
    public async Task StreamRows_MalformedQuoting_IsOneRowError_AndEveryLaterLineIsRead(string text, string code)
    {
        _files.Add("people.csv", text);

        var rows = await Adapter.RowsAsync("people");

        rows.Select(r => r.Error?.Code).Should().Equal(code, null, null);
        rows[0].Error!.Reason.Should().StartWith("Line 2:");
        rows.Skip(1).Select(r => r.Values["a"]).Should().Equal("2", "3");
    }

    [Fact]
    public async Task StreamRows_LineOverTheLimit_IsOneRowError()
    {
        _files.Add("people.csv", $"a,b\n1,{new string('x', CsvRecordReader.MaxRecordLength)}\n2,z\n");

        var rows = await Adapter.RowsAsync("people");

        rows.Select(r => r.Error?.Code).Should().Equal(SourceErrorCodes.RecordTooLong, null);
        rows[1].Cells().Should().Equal("2", "z");
    }

    [Fact]
    public async Task StreamRows_RecordOverTheLimit_GoesOnAtTheLineAfterItsFirst()
    {
        var later = string.Concat(Enumerable.Range(0, 30_000).Select(i => $"{i},{new string('y', 40)}\n"));
        _files.Add("people.csv", "a,b\n1,\"open\n" + later);

        var rows = await Adapter.RowsAsync("people");

        rows[0].Error!.Code.Should().Be(SourceErrorCodes.RecordTooLong);
        rows.Should().HaveCount(30_001);
        rows.Skip(1).Should().OnlyContain(r => r.Error == null);
        rows.Skip(1).Select(r => r.Values["a"]).Should().Equal(Enumerable.Range(0, 30_000).Select(i => (object)$"{i}"));
    }

    [Fact]
    public async Task StreamRows_BytesThatAreNotTextInTheEncoding_FailTheRow()
    {
        // Latin-1 bytes read as UTF-8 would otherwise become a replacement character, and part of a source key.
        _files.Add("people.csv", [.. "name\nCaf"u8, 0xE9, (byte)'\n', (byte)'b', (byte)'\n']);

        var rows = await Adapter.RowsAsync("people");

        rows.Select(r => r.Error?.Code).Should().Equal(SourceErrorCodes.EncodingInvalid, null);
    }

    [Theory]
    [InlineData("us-ascii", new byte[] { 0xE9 })]
    [InlineData("shift_jis", new byte[] { 0x81, 0x20 })] // no such pair; without the job's own fallback it reads as U+30FB
    [InlineData("shift_jis", new byte[] { 0xFF })] // the code page gives it a private-use character
    [InlineData("windows-1253", new byte[] { 0xAA })] // the same, in a code page of single bytes
    [InlineData("windows-1252", new byte[] { 0x81 })] // the code page gives it a control character
    [InlineData("gb18030", new byte[] { 0xFF })]
    [InlineData("iso-2022-jp", new byte[] { 0xE9 })]
    public async Task StreamRows_BytesThatAreNoTextInTheNamedEncoding_FailTheRow(string encoding, byte[] bytes)
    {
        _files.Add("people.csv", [.. "name\nCaf"u8, .. bytes, .. "x\nb\n"u8]).Add("header.csv", [.. "na"u8, .. bytes, .. "me\nb\n"u8]);

        var rows = await Adapter.RowsAsync("people", ("encoding", encoding));
        var header = () => Adapter.RowsAsync("header", ("encoding", encoding));

        rows.Select(r => r.Error?.Code).Should().Equal(SourceErrorCodes.EncodingInvalid, null);
        rows[1].Values["name"].Should().Be("b");
        (await header.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(SourceErrorCodes.HeaderUnreadable);
    }

    [Fact]
    public async Task StreamRows_FileThatEndsInsideACharacter_FailsTheLastRow()
    {
        _files.Add("people.csv", [.. "name\nb\nCaf"u8, 0x88]);

        var rows = await Adapter.RowsAsync("people", ("encoding", "shift_jis"));

        rows.Select(r => r.Error?.Code).Should().Equal(null, SourceErrorCodes.EncodingInvalid);
    }

    [Fact]
    public async Task StreamRows_ShiftJis_ReadsItsOwnCharacters()
    {
        _files.Add("people.csv", [.. "name\n"u8, 0x81, 0x45, 0x82, 0xA0, 0xB1, (byte)'\n']);

        var rows = await Adapter.RowsAsync("people", ("encoding", "shift_jis"));

        rows.Should().ContainSingle().Which.Values["name"].Should().Be("\u30FB\u3042\uFF71");
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("gb18030")]
    [InlineData("windows-1252")] // a byte order mark wins
    public async Task StreamRows_PrivateUseCharacterInAUnicodeFile_IsText(string encoding)
    {
        var content = Encoding.UTF8.GetBytes("name\n\uE000\n");
        _files.Add("people.csv", encoding switch
        {
            "gb18030" => [.. "name\n"u8, 0xAA, 0xA1, (byte)'\n'],
            "utf-8" => content,
            _ => [.. Encoding.UTF8.Preamble, .. content],
        });

        var rows = await Adapter.RowsAsync("people", ("encoding", encoding));

        rows.Should().ContainSingle().Which.Values["name"].Should().Be("\uE000");
    }

    [Fact]
    public async Task ReadSchema_ReadsCsvAndTxtFiles_AndLeavesOthersAlone()
    {
        _files.Add("a.csv", "x\n1\n").Add("sub/b.TXT", "y\n2\n").Add("c.json", "[]").Add("d.xlsx", "no");

        var sets = await Adapter.SetsAsync();

        sets.Select(s => s.Name).Should().Equal("a", "b");
        (await Adapter.RowsAsync("b")).Should().ContainSingle().Which.Values["y"].Should().Be("2");
    }

    [Theory]
    [InlineData("seperator", ";", SourceErrorCodes.OptionUnknown, "seperator")]
    [InlineData("delimiter", ";;", SourceErrorCodes.OptionInvalid, "delimiter")]
    [InlineData("delimiter", "\"", SourceErrorCodes.OptionInvalid, "delimiter")]
    [InlineData("encoding", "klingon", SourceErrorCodes.OptionInvalid, "encoding")]
    [InlineData("header", "yes", SourceErrorCodes.OptionInvalid, "header")]
    public async Task Read_UnknownOrBadOption_FailsBeforeAnyRow_NamingTheOption(string name, string value, string code, string named)
    {
        _files.Add("people.csv", "a\n1\n");

        await FailsBeforeAnyRowAsync("people", code, $"'{named}'", (name, value));
    }

    [Theory]
    [InlineData("id,Name,name\n1,2,3\n", SourceErrorCodes.HeaderRepeated, "'name'")]
    [InlineData("id,,name\n1,2,3\n", SourceErrorCodes.HeaderEmpty, "Column 2")]
    [InlineData("id,\"name\n1,2\n", SourceErrorCodes.HeaderUnreadable, "people.csv")]
    public async Task Read_BadHeader_FailsBeforeAnyRow_NamingTheColumn(string text, string code, string named)
    {
        _files.Add("people.csv", text);

        await FailsBeforeAnyRowAsync("people", code, named);
        _files.OpenStreams.Should().Be(0);
    }

    [Fact]
    public async Task Read_TwoFilesWithOneSetName_FailsBeforeAnyRow_NamingTheFiles()
    {
        _files.Add("people.csv", "a\n1\n").Add("old/People.txt", "a\n2\n");

        var error = await FailsBeforeAnyRowAsync("people", SourceErrorCodes.SetRepeated, "'people.csv'");

        error.Message.Should().Contain("'old/People.txt'");
    }

    [Fact]
    public async Task StreamRows_StoppedEarlyOrCancelled_ClosesTheFile()
    {
        _files.Add("people.csv", "a\n1\n2\n3\n");

        await foreach (var _ in Adapter.StreamRowsAsync(SourceAdapterTestExtensions.Source(), "people", CancellationToken.None))
        {
            break;
        }

        _files.OpenStreams.Should().Be(0);

        using var cancel = new CancellationTokenSource();
        var act = async () =>
        {
            await foreach (var _ in Adapter.StreamRowsAsync(SourceAdapterTestExtensions.Source(), "people", cancel.Token))
            {
                await cancel.CancelAsync();
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        _files.OpenStreams.Should().Be(0);
    }

    private async Task<SourceReadException> FailsBeforeAnyRowAsync(
        string set, string code, string named, params (string Name, string Value)[] options)
    {
        var schema = async () => await Adapter.SetsAsync(options);
        var rows = async () => await Adapter.RowsAsync(set, options);

        var error = (await schema.Should().ThrowAsync<SourceReadException>()).Which;
        (await rows.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(code);
        error.Code.Should().Be(code);
        error.Message.Should().Contain(named);
        return error;
    }
}
