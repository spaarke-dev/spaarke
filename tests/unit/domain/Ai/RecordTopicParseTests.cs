// DOMAIN — the parse of a persisted topic value (spaarkeai-mcp-bff-api-r2 task 032a; spec FR-10). KEEP path: tests/unit/domain.
// Pure: RecordTopicReader.ParseValue and Clip take a string and return a value; no I/O, no DI, no mock.

using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.Insights;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai;

public sealed class RecordTopicParseTests
{
    private const string Envelope =
        """{"schemaVersion":"1.0","ledgerKey":"k@t1","generatedAt":"2026-11-30T11:50:00+00:00","payload":{"tldr":["a","b","c","d"],"summary":"The summary.","keywords":"x"}}""";

    [Fact]
    public void AnEnvelope_GivesItsSummary_ItsFirstThreePoints_AndItsDate()
    {
        var parsed = RecordTopicReader.ParseValue(Envelope)!;

        parsed.Summary.Should().Be("The summary.");
        parsed.Tldr.Should().Equal("a", "b", "c");
        parsed.GeneratedAt.Should().Be(new DateTimeOffset(2026, 11, 30, 11, 50, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n ")]
    public void NothingInTheColumn_IsNull(string? raw) => RecordTopicReader.ParseValue(raw).Should().BeNull();

    [Fact]
    public void PlainText_IsTheSummary_WithNoPointsAndNoDate()
    {
        var parsed = RecordTopicReader.ParseValue("  A legacy summary.  ")!;

        parsed.Summary.Should().Be("A legacy summary.");
        parsed.Tldr.Should().BeEmpty();
        parsed.GeneratedAt.Should().BeNull();
    }

    [Theory]
    [InlineData("{\"schemaVersion\":\"1.0\",\"payload\":{\"summary\":\"cut")]
    [InlineData("{ not json at all")]
    [InlineData("{\"unrelated\":true}")]
    [InlineData("{\"schemaVersion\":\"1.0\",\"payload\":\"not an object\"}")]
    [InlineData("{\"schemaVersion\":1,\"payload\":{\"summary\":\"S\"}}")]
    public void MalformedJson_OrJsonThatIsNotAnEnvelope_IsText_NotAnError(string raw)
    {
        var parsed = RecordTopicReader.ParseValue(raw)!;

        parsed.Summary.Should().Be(raw);
        parsed.Tldr.Should().BeEmpty();
        parsed.GeneratedAt.Should().BeNull();
    }

    [Fact]
    public void AnEnvelopeWithNothingToShow_IsNull()
    {
        RecordTopicReader.ParseValue("""{"schemaVersion":"1.0","payload":{"tldr":[" ",1],"summary":"  "}}""").Should().BeNull();
        RecordTopicReader.ParseValue("""{"schemaVersion":"1.0","payload":{}}""").Should().BeNull();
    }

    [Fact]
    public void AnEnvelopeWithOnlyPoints_HasNoSummary()
    {
        var parsed = RecordTopicReader.ParseValue("""{"schemaVersion":"1.0","payload":{"tldr":["only"]}}""")!;

        parsed.Summary.Should().BeNull();
        parsed.Tldr.Should().Equal("only");
    }

    [Fact]
    public void TheSummaryAndEachPoint_AreCapped_AtTheirBounds()
    {
        var envelope = RecordTopicReader.ParseValue(
            $$$"""{"schemaVersion":"1.0","payload":{"summary":"{{{new string('s', 9000)}}}","tldr":["{{{new string('t', 900)}}}"]}}""")!;
        var plain = RecordTopicReader.ParseValue(new string('p', 9000))!;

        envelope.Summary!.Length.Should().Be(2000);
        envelope.Summary.Should().EndWith("…");
        envelope.Tldr[0].Length.Should().Be(500);
        plain.Summary!.Length.Should().Be(2000);
    }

    [Fact]
    public void ACutNeverSplitsASurrogatePair()
    {
        // 1,999 'x' then an emoji (two chars): the cut at 2,000 would leave a lone high surrogate.
        var value = new string('x', 1998) + "😀" + new string('y', 50);

        var clipped = RecordTopicReader.Clip(value, 2000);

        clipped.Length.Should().BeLessThanOrEqualTo(2000);
        clipped.Should().EndWith("…");
        for (var i = 0; i < clipped.Length; i++)
        {
            if (char.IsHighSurrogate(clipped[i]))
            {
                (i + 1 < clipped.Length && char.IsLowSurrogate(clipped[i + 1])).Should().BeTrue("no lone surrogate");
            }
        }
    }

    [Fact]
    public void AnUndatedOrBadlyDatedEnvelope_KeepsItsText_WithNoDate()
    {
        RecordTopicReader.ParseValue("""{"schemaVersion":"1.0","generatedAt":"yesterday","payload":{"summary":"S"}}""")!
            .GeneratedAt.Should().BeNull();
        RecordTopicReader.ParseValue("""{"schemaVersion":"1.0","payload":{"summary":"S"}}""")!.GeneratedAt.Should().BeNull();
    }
}
