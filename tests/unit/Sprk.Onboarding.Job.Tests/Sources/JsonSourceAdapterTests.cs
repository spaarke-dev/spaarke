using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Json;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>The <c>json</c> source (task 031, spec FR-12): an array and JSON Lines, and rows that cannot be read.</summary>
public class JsonSourceAdapterTests
{
    private readonly InMemorySourceFiles _files = new();

    private JsonSourceAdapter Adapter => new(_files, NullLogger<JsonSourceAdapter>.Instance);

    [Fact]
    public async Task StreamRows_AnArrayAndJsonLines_GiveTheSameRows()
    {
        const string first = "{\"id\":\"A1\",\"n\":1.50,\"ok\":true,\"note\":\"\"}";
        const string second = "{\"id\":\"A2\",\"n\":1E3,\"ok\":false,\"extra\":null,\"late\":\"x\"}";
        _files.Add("array.json", $"[\r\n  {first},\r\n  {second}\r\n]");
        _files.Add("lines.jsonl", [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes($"{first}\r\n\r\n{second}\r\n")]);

        var sets = await Adapter.SetsAsync();
        var array = await Adapter.RowsAsync("array");
        var lines = await Adapter.RowsAsync("lines");

        sets.Select(s => s.Name).Should().Equal("array", "lines");
        sets.Should().AllSatisfy(s => s.Columns.Should().Equal("id", "n", "ok", "note", "extra", "late"));
        sets.Should().OnlyContain(s => s.ColumnsFromData, "a member that no object has is not among them");
        array.Select(r => r.Cells()).Should().BeEquivalentTo(
            [new object?[] { "A1", "1.5", "true", null, null, null }, ["A2", "1000", "false", null, null, "x"]], o => o.WithStrictOrdering());
        lines.Should().BeEquivalentTo(array, o => o.WithStrictOrdering());
        lines.Select(r => r.RowNumber).Should().Equal(1, 2);
    }

    [Theory]
    [InlineData("{\"id\":\"2\",\"address\":{\"city\":\"x\"}}", SourceErrorCodes.JsonNested, "'address'")]
    [InlineData("{\"id\":\"2\",\"tags\":[1]}", SourceErrorCodes.JsonNested, "'tags'")]
    [InlineData("{\"id\":\"2\",\"id\":\"3\"}", SourceErrorCodes.JsonMemberInvalid, "'id'")]
    [InlineData("{\"id\":\"2\",\"\":1}", SourceErrorCodes.JsonMemberInvalid, "no name")]
    [InlineData("{\"id\":0.123456789012345678901234567891}", SourceErrorCodes.NumberTooLong, "'id'")]
    [InlineData("7", SourceErrorCodes.JsonNotObject, "not an object")]
    public async Task StreamRows_ValueThatIsNoFlatRow_IsARowErrorWithAReason_AndTheNextRowIsRead(string value, string code, string named)
    {
        _files.Add("array.json", $"[{{\"id\":\"1\"}},{value},{{\"id\":\"4\"}}]");
        _files.Add("lines.jsonl", $"{{\"id\":\"1\"}}\n{value}\n{{\"id\":\"4\"}}\n");

        foreach (var (set, place) in new[] { ("array", "Item 2 of the array"), ("lines", "Line 2") })
        {
            var rows = await Adapter.RowsAsync(set);

            rows.Select(r => r.Error?.Code).Should().Equal(null, code, null);
            rows[1].Error!.Reason.Should().StartWith(place).And.Contain(named);
            rows[1].Values.Should().BeEmpty();
            rows[2].Values["id"].Should().Be("4");
        }
    }

    [Fact]
    public async Task StreamRows_InvalidJsonLine_IsARowError_AndTheNextLineIsRead()
    {
        _files.Add("lines.jsonl", "{\"a\":1}\n{\"a\":\n{\"a\":3}\n");

        var rows = await Adapter.RowsAsync("lines");

        rows.Select(r => r.Error?.Code).Should().Equal(null, SourceErrorCodes.JsonInvalid, null);
        rows[1].Error!.Reason.Should().StartWith("Line 2:");
        rows[2].Values["a"].Should().Be("3");
    }

    [Theory]
    [InlineData("[\n{\"a\":1},\n{\"a\":2},\n{\"a\":oops},\n{\"a\":4}\n]", 2, "Line 4:")]
    [InlineData("[\n{\"a\":1},\n{\"a\":2}", 2, "Line 3:")]
    [InlineData("[{\"a\":1}] trailing", 1, "Line 1:")]
    [InlineData("{\"a\":1}", 0, "not a JSON array")]
    [InlineData("", 0, "Line 1:")]
    public async Task StreamRows_BrokenArray_KeepsTheRowsBeforeTheError_AndSaysTheRestWasNotRead(string text, int before, string named)
    {
        _files.Add("array.json", text);

        var rows = await Adapter.RowsAsync("array");

        rows.Should().HaveCount(before + 1);
        rows.Take(before).Select(r => r.Values["a"]).Should().Equal(Enumerable.Range(1, before).Select(i => (object)$"{i}"));
        rows[^1].Error!.Code.Should().Be(SourceErrorCodes.JsonRestUnread);
        rows[^1].Error!.Reason.Should().Contain(named).And.NotContain("oops");
    }

    [Fact]
    public async Task StreamRows_ArrayLargerThanTheReadBuffer_GivesEveryValue()
    {
        var wide = new string('w', 300_000);
        var items = Enumerable.Range(0, 5000).Select(i => i == 2500 ? $"{{\"i\":{i},\"v\":\"{wide}\"}}" : $"{{\"i\":{i},\"v\":\"short\"}}");
        _files.Add("array.json", $"[{string.Join(",\n", items)}]");

        var rows = await Adapter.RowsAsync("array");

        rows.Should().HaveCount(5000).And.OnlyContain(r => r.Error == null);
        rows.Select(r => r.Values["i"]).Should().Equal(Enumerable.Range(0, 5000).Select(i => (object)$"{i}"));
        rows[2500].Values["v"].Should().Be(wide);
    }

    [Fact]
    public async Task StreamRows_ArrayValueOverTheLimit_StopsWithARowError()
    {
        _files.Add("array.json", $"[{{\"a\":1}},{{\"a\":\"{new string('x', 5 * 1024 * 1024)}\"}},{{\"a\":3}}]");

        var rows = await Adapter.RowsAsync("array");

        rows.Select(r => r.Error?.Code).Should().Equal(null, SourceErrorCodes.JsonRestUnread);
        rows[1].Error!.Reason.Should().StartWith("Item 2 of the array is longer than").And.EndWith("nothing from it on was read.");
    }

    [Fact]
    public async Task StreamRows_BytesThatAreNotUtf8_FailTheRow()
    {
        byte[] bad = [.. "{\"a\":\"Caf"u8, 0xE9, .. "\"}"u8];
        _files.Add("array.json", [(byte)'[', .. bad, (byte)']']).Add("lines.jsonl", bad);

        foreach (var set in new[] { "array", "lines" })
        {
            (await Adapter.RowsAsync(set)).Should().ContainSingle().Which.Error!.Code.Should().Be(SourceErrorCodes.EncodingInvalid);
        }
    }

    [Theory]
    [InlineData("\\ud83d")] // half of a pair
    [InlineData("\\ufffd")]
    public async Task StreamRows_EscapeThatIsNoText_FailsTheRow(string escape)
    {
        var bad = $"{{\"a\":\"x{escape}\"}}";
        _files.Add("array.json", $"[{bad},{{\"a\":\"\\ud83d\\ude00\"}}]");

        var rows = await Adapter.RowsAsync("array");

        rows.Select(r => r.Error?.Code).Should().Equal(SourceErrorCodes.EncodingInvalid, null);
        rows[1].Values["a"].Should().Be("\U0001F600");
    }

    [Theory]
    [InlineData("{\"name\":1}\n{\"other\":1}\n{\"Name\":2}\n")]
    [InlineData("{\"name\":1,\"Name\":2}\n")]
    public async Task Read_MembersThatDifferInCaseOnly_FailBeforeAnyRow_AsAHeaderDoes(string text)
    {
        _files.Add("lines.jsonl", text);

        var schema = async () => await Adapter.SetsAsync();
        var rows = async () => await Adapter.RowsAsync("lines");

        var error = (await schema.Should().ThrowAsync<SourceReadException>()).Which;
        error.Code.Should().Be(SourceErrorCodes.HeaderRepeated);
        error.Message.Should().Contain("'Name'").And.Contain("lines.jsonl");
        (await rows.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(SourceErrorCodes.HeaderRepeated);
        _files.OpenStreams.Should().Be(0);
    }

    [Fact]
    public async Task Read_AnyOption_FailsNamingIt()
    {
        _files.Add("array.json", "[]");

        var act = async () => await Adapter.RowsAsync("array", ("encoding", "utf-8"));

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Message.Should().Contain("'encoding'");
    }

    [Fact]
    public async Task Read_TwoFilesWithOneSetName_FailsNamingThem()
    {
        _files.Add("people.json", "[]").Add("people.jsonl", "");

        var act = async () => await Adapter.SetsAsync();

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Message.Should().Contain("'people.json'").And.Contain("'people.jsonl'");
    }

    [Fact]
    public async Task StreamRows_StoppedEarly_ClosesTheFile()
    {
        _files.Add("array.json", "[{\"a\":1},{\"a\":2}]");

        await foreach (var _ in Adapter.StreamRowsAsync(SourceAdapterTestExtensions.Source(), "array", CancellationToken.None))
        {
            break;
        }

        _files.OpenStreams.Should().Be(0);
    }
}
