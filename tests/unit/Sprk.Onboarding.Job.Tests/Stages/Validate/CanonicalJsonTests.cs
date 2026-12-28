using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Onboarding.Job.Stages.Validate;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The canonical JSON (task 034): one form for one value, whatever it was made from.</summary>
public class CanonicalJsonTests
{
    private static string Text(JsonNode? node) => Encoding.UTF8.GetString(CanonicalJson.Write(node));

    [Fact]
    public void Members_StandInOrdinalOrderAtEveryLevel_WithoutSpaceAndWithoutAByteOrderMark()
    {
        var node = JsonNode.Parse("""{ "b": [ { "z": 1, "Z": 2, "_": 3 }, null ], "a": { "ä": true, "az": false }, "B": "x" }""");

        Text(node).Should().Be("""{"B":"x","a":{"az":false,"\u00E4":true},"b":[{"Z":2,"_":3,"z":1},null]}""");
        CanonicalJson.Write(node)[0].Should().Be((byte)'{');
    }

    [Theory]
    [InlineData("5", "5")]
    [InlineData("5.0", "5")]
    [InlineData("5.10", "5.1")]
    [InlineData("5E+2", "500")]
    [InlineData("-0.0", "0")]
    [InlineData("-1.5", "-1.5")]
    [InlineData("9223372036854775808", "9223372036854775808")]
    [InlineData("1E+300", "1E+300")]
    public void ANumber_IsPlainDigits(string written, string expected) => Text(JsonNode.Parse(written)).Should().Be(expected);

    [Fact]
    public void AValueAsItIsMade_HasTheFormOfTheSameValueRead()
    {
        var id = Guid.Parse("03400000-0000-4000-8000-0000000000AB");
        var made = new JsonObject { ["decimal"] = 5.0m, ["double"] = 5d, ["id"] = id, ["long"] = 5L, ["text"] = "5" };

        Text(made).Should().Be("""{"decimal":5,"double":5,"id":"03400000-0000-4000-8000-0000000000ab","long":5,"text":"5"}""");
        Text(JsonNode.Parse(made.ToJsonString())).Should().Be(Text(made));
    }

    [Fact]
    public void TheMachinesCulture_ChangesNothing()
    {
        var before = CultureInfo.CurrentCulture;
        var node = new JsonObject { ["i"] = -1.5m, ["I"] = 1234567L, ["d"] = 0.25d };
        var expected = Text(node);
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR") { NumberFormat = { NegativeSign = "~", NumberDecimalSeparator = "," } };

            Text(node).Should().Be(expected).And.Be("""{"I":1234567,"d":0.25,"i":-1.5}""");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void ATextWithHalfASurrogatePair_IsRefused_WithoutTheText()
    {
        foreach (var node in new JsonNode[] { new JsonObject { ["a"] = "Zq9\uD83D" }, new JsonObject { ["Zq9\uD83D"] = 1 } })
        {
            FluentActions.Invoking(() => CanonicalJson.Write(node)).Should().Throw<ArgumentException>().Which.Message.Should().NotContain("Zq9");
        }

        Text(JsonValue.Create("\U0001F600")).Should().Be("\"\\uD83D\\uDE00\"");
    }
}
