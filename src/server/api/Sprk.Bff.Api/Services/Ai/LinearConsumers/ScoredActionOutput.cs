using System.Text;
using System.Text.Json;

namespace Sprk.Bff.Api.Services.Ai.LinearConsumers;

/// <summary>
/// An Action's output and the probability of the field asked for; null when the model gave none, or it cannot be tied to the field.
/// <paramref name="Model"/> is <see cref="StructuredCompletion.Model"/>: a probability says something only about the model that gave it.
/// </summary>
public sealed record ScoredActionOutput(JsonElement Output, double? Probability, string? Model = null);

/// <summary>
/// The probability of one output field: the product of the probabilities of the tokens that wrote its value and the quote that ends it. The
/// closing quote counts because it is where the model decided the value was complete. A token that also holds a neighbouring character counts
/// whole, so the figure can only be too low.
/// </summary>
internal static class FieldProbability
{
    internal static double? Of(StructuredCompletion completion, string field)
    {
        var json = Encoding.UTF8.GetBytes(completion.Json);
        if (completion.Tokens.Count == 0 || !WritesExactly(completion.Tokens, json) || ValueRange(json, field) is not var (start, end))
        {
            return null;
        }

        var position = 0;
        var sum = 0.0;
        foreach (var token in completion.Tokens)
        {
            var next = position + token.Utf8.Length;
            if (next > start && position < end)
            {
                sum += Math.Min(0, token.LogProbability); // The service can round one to slightly above zero; it must not offset another.
            }

            position = next;
        }

        return double.IsNaN(sum) ? null : Math.Exp(sum);
    }

    /// <summary>Positions mean something only when the tokens are the text, byte for byte.</summary>
    private static bool WritesExactly(IReadOnlyList<CompletionToken> tokens, ReadOnlySpan<byte> json)
    {
        foreach (var token in tokens)
        {
            if (!json.StartsWith(token.Utf8.Span))
            {
                return false;
            }

            json = json[token.Utf8.Length..];
        }

        return json.IsEmpty;
    }

    /// <summary>The bytes of the field's string value and its closing quote. Only a top-level string that occurs once is accepted.</summary>
    private static (int Start, int End)? ValueRange(ReadOnlySpan<byte> json, string field)
    {
        (int, int)? found = null;
        var reader = new Utf8JsonReader(json);
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1 || !reader.ValueTextEquals(field))
                {
                    continue;
                }

                if (found is not null || !reader.Read() || reader.TokenType != JsonTokenType.String)
                {
                    return null;
                }

                var start = (int)reader.TokenStartIndex + 1;
                found = (start, start + reader.ValueSpan.Length + 1);
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return found;
    }
}
