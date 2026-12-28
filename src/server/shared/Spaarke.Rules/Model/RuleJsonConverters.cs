using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using NodaTime;
using NodaTime.Text;

namespace Spaarke.Rules.Model;

// The converters behind RuleJson. Each one is strict on purpose: the model reads exactly what the schema allows, so a document has
// one spelling and one meaning (FR-01). All of them are culture-free: no thread culture, no default NodaTime formatting.

/// <summary>
/// Reads and writes every enum by its schema spelling: an exact, ordinal, case-sensitive match of a JSON string. No integers, no
/// case folding, no alias. The spelling is <see cref="JsonStringEnumMemberNameAttribute"/> (the Rule* enums), else
/// <see cref="ContentSchemaNameAttribute"/> (the Content* and ParametersCycle* enums of task 102), else the C# name.
/// </summary>
internal sealed class RuleEnumConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(RuleEnumConverter<>).MakeGenericType(typeToConvert))!;
}

internal sealed class RuleEnumConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    private static readonly Dictionary<string, TEnum> ByName = new(StringComparer.Ordinal);
    private static readonly Dictionary<TEnum, string> ByValue = new();

    static RuleEnumConverter()
    {
        foreach (var field in typeof(TEnum).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var value = (TEnum)field.GetValue(null)!;
            var name = field.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name
                       ?? field.GetCustomAttribute<ContentSchemaNameAttribute>()?.Name
                       ?? field.Name;
            ByName.Add(name, value);
            ByValue.Add(value, name);
        }
    }

    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a string for {typeof(TEnum).Name}, found {reader.TokenType}.");
        }

        var text = reader.GetString()!;
        if (!ByName.TryGetValue(text, out var value))
        {
            throw new JsonException($"'{text}' is not a {typeof(TEnum).Name}. Allowed: {string.Join(", ", ByName.Keys)}.");
        }

        return value;
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        if (!ByValue.TryGetValue(value, out var name))
        {
            throw new JsonException($"{typeof(TEnum).Name} has no schema spelling for the value {value}.");
        }

        writer.WriteStringValue(name);
    }
}

/// <summary>
/// An integer, whatever its spelling: 1, 1.0 and 1e0 are the same integer and give the same canonical bytes (FR-01: the content
/// hash is identical for semantically identical documents). A fraction, a value out of range, a string or a boolean is refused.
/// </summary>
internal sealed class RuleInt32Converter : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = RuleIntegerReader.ReadInt64(ref reader);
        return value is >= int.MinValue and <= int.MaxValue
            ? (int)value
            : throw new JsonException("The integer is outside the 32-bit range.");
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

/// <summary>See <see cref="RuleInt32Converter"/>.</summary>
internal sealed class RuleInt64Converter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        RuleIntegerReader.ReadInt64(ref reader);

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

internal static class RuleIntegerReader
{
    internal static long ReadInt64(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.Number)
        {
            throw new JsonException($"Expected an integer, found {reader.TokenType}.");
        }

        if (reader.TryGetInt64(out var integer))
        {
            return WithinSafeRange(integer);
        }

        // 1.0, 1e0 and the like: integral in value, not in spelling. decimal holds 28 digits, more than any rule integer needs.
        if (reader.TryGetDecimal(out var number) && number == decimal.Truncate(number) && number >= long.MinValue && number <= long.MaxValue)
        {
            return WithinSafeRange((long)number);
        }

        throw new JsonException("Expected an integer; a fraction or a value outside the 64-bit range is not allowed.");
    }

    // The largest integer every double represents exactly. CanonicalJson refuses a larger literal (it could not be hashed), so
    // a rule holding one is refused here, at its pointer, instead of loading and then failing to hash with no location.
    private const long MaxExactInteger = 9_007_199_254_740_992L;

    private static long WithinSafeRange(long value) =>
        value is < -MaxExactInteger or > MaxExactInteger
            ? throw new JsonException("The integer is beyond 2^53 (9007199254740992) and cannot be hashed canonically without rounding.")
            : value;
}

/// <summary>
/// An office-local calendar date as yyyy-MM-dd, nothing else: no time, no zone, no other spelling. The check on the text is
/// strict (two-digit month and day) and the date must exist (a 30 February is refused: it is a loader check in the schema).
/// </summary>
internal sealed class RuleLocalDateConverter : JsonConverter<LocalDate>
{
    public override LocalDate Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a yyyy-MM-dd date string, found {reader.TokenType}.");
        }

        return Parse(reader.GetString()!);
    }

    public override void Write(Utf8JsonWriter writer, LocalDate value, JsonSerializerOptions options) =>
        writer.WriteStringValue(LocalDatePattern.Iso.Format(value));

    internal static bool LooksLikeDate(string text) =>
        text.Length == 10
        && text[4] == '-'
        && text[7] == '-'
        && IsDigits(text, 0, 4)
        && IsDigits(text, 5, 2)
        && IsDigits(text, 8, 2);

    internal static LocalDate Parse(string text)
    {
        if (!LooksLikeDate(text))
        {
            throw new JsonException($"'{text}' is not a yyyy-MM-dd date.");
        }

        var result = LocalDatePattern.Iso.Parse(text);
        return result.Success ? result.Value : throw new JsonException($"'{text}' is not a valid calendar date.");
    }

    private static bool IsDigits(string text, int start, int count)
    {
        for (var i = start; i < start + count; i++)
        {
            if (text[i] is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>A flag that is <c>true</c> or absent. An explicit <c>false</c> is a second spelling of absent and is refused (FR-01).</summary>
internal sealed class RuleConstTrueConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.True
            ? true
            : throw new JsonException("A flag is either true or absent; write nothing instead of false.");

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
}

internal sealed class RuleDomainNameConverter : JsonConverter<RuleDomainName>
{
    public override RuleDomainName Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String
            ? new RuleDomainName(reader.GetString()!)
            : throw new JsonException($"Expected a domain name string, found {reader.TokenType}.");

    public override void Write(Utf8JsonWriter writer, RuleDomainName value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}

/// <summary>
/// A string is an Action type code and an array of strings is a list of them, refused when it is empty, has one code or repeats one (one
/// trigger has one written form, so equal rules have equal bytes). Any other JSON value is kept as an <see cref="UnrecognizedTrigger"/>.
/// </summary>
internal sealed class RuleTriggerConverter : JsonConverter<RuleTrigger>
{
    public override RuleTrigger Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return new ActionTypeTrigger(reader.GetString()!);
        }

        var value = JsonElement.ParseValue(ref reader);
        if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
        {
            return new UnrecognizedTrigger(value);
        }

        return ActionTypeTrigger.TryOfList(value.EnumerateArray().Select(item => item.GetString()!).ToList(), out var trigger, out var problem)
            ? trigger
            : throw new JsonException(problem);
    }

    public override void Write(Utf8JsonWriter writer, RuleTrigger value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case ActionTypeTrigger { IsList: false } action:
                writer.WriteStringValue(action.Codes[0]);
                break;
            case ActionTypeTrigger list:
                writer.WriteStartArray();
                foreach (var code in list.Codes)
                {
                    writer.WriteStringValue(code);
                }

                writer.WriteEndArray();
                break;
            case UnrecognizedTrigger raw:
                raw.Raw.WriteTo(writer);
                break;
            default:
                throw new JsonException("Unknown trigger type.");
        }
    }
}

/// <summary>A code string or an integer. A date-looking string is still a code here; only a range bound reads dates.</summary>
internal sealed class RuleTestValueConverter : JsonConverter<RuleTestValue>
{
    public override RuleTestValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => RuleTestValue.FromText(reader.GetString()!),
            JsonTokenType.Number => RuleTestValue.FromInteger(RuleIntegerReader.ReadInt64(ref reader)),
            _ => throw new JsonException($"A test value is a code string or an integer, found {reader.TokenType}."),
        };

    public override void Write(Utf8JsonWriter writer, RuleTestValue value, JsonSerializerOptions options)
    {
        if (value.Text is { } text)
        {
            writer.WriteStringValue(text);
        }
        else if (value.Integer is { } integer)
        {
            writer.WriteNumberValue(integer);
        }
        else
        {
            throw new JsonException("An empty test value cannot be written.");
        }
    }
}

/// <summary>A yyyy-MM-dd date string or an integer.</summary>
internal sealed class RuleBoundConverter : JsonConverter<RuleBound>
{
    public override RuleBound Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => RuleBound.FromDate(RuleLocalDateConverter.Parse(reader.GetString()!)),
            JsonTokenType.Number => RuleBound.FromInteger(RuleIntegerReader.ReadInt64(ref reader)),
            _ => throw new JsonException($"A range bound is a yyyy-MM-dd date or an integer, found {reader.TokenType}."),
        };

    public override void Write(Utf8JsonWriter writer, RuleBound value, JsonSerializerOptions options)
    {
        if (value.Date is { } date)
        {
            writer.WriteStringValue(LocalDatePattern.Iso.Format(date));
        }
        else if (value.Integer is { } integer)
        {
            writer.WriteNumberValue(integer);
        }
        else
        {
            throw new JsonException("An empty range bound cannot be written.");
        }
    }
}

/// <summary>A string, a boolean or an integer.</summary>
internal sealed class RuleOutcomeValueConverter : JsonConverter<RuleOutcomeValue>
{
    public override RuleOutcomeValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => RuleOutcomeValue.FromText(reader.GetString()!),
            JsonTokenType.True => RuleOutcomeValue.FromBoolean(true),
            JsonTokenType.False => RuleOutcomeValue.FromBoolean(false),
            JsonTokenType.Number => RuleOutcomeValue.FromInteger(RuleIntegerReader.ReadInt64(ref reader)),
            _ => throw new JsonException($"An outcome value is a string, a boolean or an integer, found {reader.TokenType}."),
        };

    public override void Write(Utf8JsonWriter writer, RuleOutcomeValue value, JsonSerializerOptions options)
    {
        if (value.Text is { } text)
        {
            writer.WriteStringValue(text);
        }
        else if (value.Boolean is { } boolean)
        {
            writer.WriteBooleanValue(boolean);
        }
        else if (value.Integer is { } integer)
        {
            writer.WriteNumberValue(integer);
        }
        else
        {
            throw new JsonException("An empty outcome value cannot be written.");
        }
    }
}
