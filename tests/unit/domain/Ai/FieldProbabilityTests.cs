using System.Text;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai;

/// <summary>spaarke-rules-engine-r1 task 509: a score is given only when the tokens can be tied to the field, and never above 1.</summary>
public class FieldProbabilityTests
{
    private static StructuredCompletion Completion(string json, params (string Text, double LogProb)[] tokens) =>
        new(json, tokens.Select(t => new CompletionToken(Encoding.UTF8.GetBytes(t.Text), t.LogProb)).ToList());

    [Fact]
    public void Of_CountsBytesNotCharacters_SoTextBeforeTheFieldCannotShiftIt()
    {
        const string json = """{"q":"é—ü","code":"A"}""";

        FieldProbability.Of(Completion(json, ("""{"q":"é—ü","code":""", -9), ("\"", -9), ("A", -0.5), ("\"}", -0.25)), "code")
            .Should().BeApproximately(Math.Exp(-0.75), 1e-9);
    }

    [Fact]
    public void Of_ACharacterSplitOverTwoTokens_StillLinesUp()
    {
        var bytes = Encoding.UTF8.GetBytes("""{"q":"é","code":"A"}""");
        var cut = Array.IndexOf(bytes, (byte)0xC3) + 1;
        var value = bytes.Length - 3;
        var tokens = new[] { (0, cut, -9.0), (cut, value, -9.0), (value, bytes.Length, -0.5) }
            .Select(t => new CompletionToken(bytes.AsMemory(t.Item1, t.Item2 - t.Item1), t.Item3)).ToList();

        FieldProbability.Of(new StructuredCompletion(Encoding.UTF8.GetString(bytes), tokens), "code").Should().BeApproximately(Math.Exp(-0.5), 1e-9);
    }

    [Theory]
    [InlineData("""{"code":"A"}""", """{"code":"B"}""")] // Tokens of another text.
    [InlineData("""{"code":"A"}""", """{"code":"A""")] // Tokens cut short.
    [InlineData("""{"code":7}""", """{"code":7}""")] // Not a string.
    [InlineData("""{"other":"A"}""", """{"other":"A"}""")]
    [InlineData("""{"inner":{"code":"A"}}""", """{"inner":{"code":"A"}}""")] // Not the top-level field.
    [InlineData("""{"code":"A","code":"B"}""", """{"code":"A","code":"B"}""")] // Which one was read is unclear.
    [InlineData("""{"code":"A",""", """{"code":"A",""")] // Cut-off JSON.
    public void Of_WhenTheTokensCannotBeTiedToTheField_IsNull(string json, string tokens) =>
        FieldProbability.Of(Completion(json, (tokens, -0.1)), "code").Should().BeNull();

    [Fact]
    public void Of_WithoutTokens_IsNull() => FieldProbability.Of(Completion("""{"code":"A"}"""), "code").Should().BeNull();

    [Fact]
    public void Of_ALogProbabilityRoundedAboveZero_CountsAsOne_AndDoesNotOffsetAnother() =>
        FieldProbability.Of(Completion("""{"code":"AB"}""", ("""{"code":"A""", 0.0006), ("""B"}""", -0.0015)), "code")
            .Should().BeApproximately(Math.Exp(-0.0015), 1e-9);
}
