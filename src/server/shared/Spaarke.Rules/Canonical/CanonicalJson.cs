using System.Globalization;
using System.Text;
using System.Text.Json;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Canonical;

/// <summary>
/// Canonical JSON: one byte sequence for one meaning (FR-01). The model is RFC 8785 (JSON Canonicalization Scheme): object keys in
/// ascending order of their UTF-16 code units, no insignificant whitespace, strings escaped the one minimal way, numbers in
/// ECMAScript form, UTF-8 out without a byte-order mark, array order preserved.
/// </summary>
/// <remarks>
/// <para><b>Culture.</b> Nothing here reads the thread culture: numbers go through <see cref="CultureInfo.InvariantCulture"/> and
/// keys through ordinal comparison. The same input gives the same bytes on every host and under every culture.</para>
/// <para><b>Where this follows RFC 8785 exactly:</b> key order (code units, not UTF-8 bytes), string escaping (\b \t \n \f \r \" \\
/// by name, other controls as lowercase \u00xx, nothing else escaped), number text (shortest round-trip digits, exponent form
/// outside 1e-6 up to 1e21, -0 written 0), and no Unicode normalisation (two spellings of one accented letter stay two values).</para>
/// <para><b>Where this is stricter, on purpose:</b> a duplicate object key, a lone surrogate, a number outside the double range (it
/// overflows, or is non-zero and underflows to zero), an integer literal above 2^53, and a number token that is not exactly the
/// double it parses to (more than about 17 significant digits, or a fraction a double cannot hold: <c>0.1234567890123456789</c>,
/// <c>9007199254740993.0</c>) are refused (<see cref="CanonicalJsonException"/>) instead of being silently merged or rounded, because a
/// hash that cannot tell two different values apart is not an identity. "Exactly" is numeric: <c>1.0</c>, <c>1e2</c> and <c>100</c>
/// spell the same value and canonicalise alike.</para>
/// <para><b>Arrays are order-significant.</b> A set-like array (offices, test values) written in a different order is a different
/// document with a different hash. Content authors and the assembler write them sorted; the validator (task 105) may enforce it.</para>
/// </remarks>
public static class CanonicalJson
{
    // The largest integer every double up to it represents exactly. A larger integer literal is not safe to canonicalise.
    private const long MaxExactInteger = 9_007_199_254_740_992L;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64,
        AllowDuplicateProperties = false,
    };

    /// <summary>The canonical UTF-8 bytes of a JSON text.</summary>
    /// <exception cref="CanonicalJsonException">The text is not JSON, or holds a value that has no safe canonical form.</exception>
    public static byte[] Canonicalize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        // Transcode here, strictly: JsonDocument.Parse(string) would quietly turn a lone surrogate into U+FFFD, and a hash must
        // never be the same for two texts that differ.
        byte[] utf8;
        try
        {
            utf8 = StrictUtf8.GetBytes(json);
        }
        catch (EncoderFallbackException ex)
        {
            throw new CanonicalJsonException("The text holds a lone surrogate, which has no UTF-8 form.", ex);
        }

        return ParseAndCanonicalize(utf8, "The text");
    }

    /// <summary>The canonical UTF-8 bytes of UTF-8 JSON. A leading byte-order mark is skipped.</summary>
    /// <exception cref="CanonicalJsonException">The bytes are not JSON, or hold a value that has no safe canonical form.</exception>
    public static byte[] Canonicalize(ReadOnlyMemory<byte> utf8Json)
    {
        if (utf8Json.Length >= 3 && utf8Json.Span[0] == 0xEF && utf8Json.Span[1] == 0xBB && utf8Json.Span[2] == 0xBF)
        {
            utf8Json = utf8Json[3..];
        }

        return ParseAndCanonicalize(utf8Json, "The bytes");
    }

    private static byte[] ParseAndCanonicalize(ReadOnlyMemory<byte> utf8Json, string what)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8Json, DocumentOptions);
            return Canonicalize(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new CanonicalJsonException(what + " is not valid JSON: " + ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            // Raised while the parser reads a property name that holds an invalid UTF-16 escape (a lone surrogate).
            throw new CanonicalJsonException(what + " holds a key with an invalid UTF-16 escape: " + ex.Message, ex);
        }
    }

    /// <summary>The canonical UTF-8 bytes of a JSON value.</summary>
    /// <exception cref="CanonicalJsonException">The value has no safe canonical form.</exception>
    public static byte[] Canonicalize(JsonElement element)
    {
        var text = new StringBuilder();
        Write(element, text, string.Empty);

        try
        {
            return StrictUtf8.GetBytes(text.ToString());
        }
        catch (EncoderFallbackException ex)
        {
            throw new CanonicalJsonException("A string holds a lone surrogate, which has no UTF-8 form.", ex);
        }
    }

    /// <summary>The canonical form of a JSON text, as a string (the UTF-8 bytes decoded). For logs and tests; hash the bytes.</summary>
    public static string CanonicalizeToString(string json) => StrictUtf8.GetString(Canonicalize(json));

    /// <summary>
    /// The canonical UTF-8 bytes of a rule document: the document written by <see cref="RuleJson"/>, then canonicalised. For a
    /// document loaded from valid JSON this equals <see cref="Canonicalize(string)"/> of that JSON.
    /// </summary>
    public static byte[] Serialize(RuleDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Canonicalize(RuleJson.Serialize(document));
    }

    private static void Write(JsonElement element, StringBuilder output, string pointer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(element, output, pointer);
                break;

            case JsonValueKind.Array:
                output.Append('[');
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (index > 0)
                    {
                        output.Append(',');
                    }

                    Write(item, output, pointer + "/" + index.ToString(CultureInfo.InvariantCulture));
                    index++;
                }

                output.Append(']');
                break;

            case JsonValueKind.String:
                WriteString(ReadString(element, pointer), output);
                break;

            case JsonValueKind.Number:
                output.Append(FormatNumber(element.GetRawText(), pointer));
                break;

            case JsonValueKind.True:
                output.Append("true");
                break;

            case JsonValueKind.False:
                output.Append("false");
                break;

            case JsonValueKind.Null:
                output.Append("null");
                break;

            default:
                throw new CanonicalJsonException("An undefined JSON value has no canonical form.", pointer);
        }
    }

    private static void WriteObject(JsonElement element, StringBuilder output, string pointer)
    {
        var properties = new List<KeyValuePair<string, JsonElement>>();
        foreach (var property in element.EnumerateObject())
        {
            properties.Add(new KeyValuePair<string, JsonElement>(ReadName(property, pointer), property.Value));
        }

        // RFC 8785 3.2.3: ascending order of the key's UTF-16 code units, which is exactly string.CompareOrdinal.
        properties.Sort((left, right) => string.CompareOrdinal(left.Key, right.Key));

        output.Append('{');
        for (var i = 0; i < properties.Count; i++)
        {
            if (i > 0)
            {
                if (string.Equals(properties[i - 1].Key, properties[i].Key, StringComparison.Ordinal))
                {
                    throw new CanonicalJsonException("Duplicate object key '" + properties[i].Key + "'.", pointer);
                }

                output.Append(',');
            }

            WriteString(properties[i].Key, output);
            output.Append(':');
            Write(properties[i].Value, output, pointer + "/" + JsonPointerToken(properties[i].Key));
        }

        output.Append('}');
    }

    private static string ReadString(JsonElement element, string pointer)
    {
        try
        {
            return element.GetString()!;
        }
        catch (InvalidOperationException ex)
        {
            throw new CanonicalJsonException("A string holds an invalid UTF-16 escape.", pointer, ex);
        }
    }

    private static string ReadName(JsonProperty property, string pointer)
    {
        try
        {
            return property.Name;
        }
        catch (InvalidOperationException ex)
        {
            throw new CanonicalJsonException("A key holds an invalid UTF-16 escape.", pointer, ex);
        }
    }

    // RFC 8785 3.2.2.2: quotation mark, reverse solidus and the control characters below U+0020 are escaped; everything else is
    // written as it is. The two-character forms are used where JSON defines them, \u00xx (lowercase hex) for the other controls.
    private static void WriteString(string value, StringBuilder output)
    {
        output.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"':
                    output.Append("\\\"");
                    break;
                case '\\':
                    output.Append("\\\\");
                    break;
                case '\b':
                    output.Append("\\b");
                    break;
                case '\f':
                    output.Append("\\f");
                    break;
                case '\n':
                    output.Append("\\n");
                    break;
                case '\r':
                    output.Append("\\r");
                    break;
                case '\t':
                    output.Append("\\t");
                    break;
                case < ' ':
                    output.Append("\\u00");
                    output.Append(HexDigit(c >> 4));
                    output.Append(HexDigit(c & 0xF));
                    break;
                default:
                    output.Append(c);
                    break;
            }
        }

        output.Append('"');
    }

    private static char HexDigit(int value) => (char)(value < 10 ? '0' + value : 'a' + (value - 10));

    private static string JsonPointerToken(string name) => RuleJson.EscapePointerToken(name);

    // RFC 8785 3.2.2.3 defers to ECMAScript Number::toString, applied to the IEEE-754 double the token denotes.
    private static string FormatNumber(string token, string pointer)
    {
        var isInteger = token.AsSpan().IndexOfAny('.', 'e', 'E') < 0;

        if (isInteger)
        {
            if (!long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)
                || integer is < -MaxExactInteger or > MaxExactInteger)
            {
                throw new CanonicalJsonException(
                    "The integer " + token + " is beyond 2^53 and cannot be written canonically without rounding.", pointer);
            }

            return integer.ToString(CultureInfo.InvariantCulture);
        }

        var value = double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (double.IsInfinity(value) || double.IsNaN(value) || (value == 0 && HasNonZeroDigit(token)))
        {
            // Overflow, or underflow of a non-zero number to zero: either would let two different documents share one hash.
            throw new CanonicalJsonException("The number " + token + " is outside the IEEE-754 double range.", pointer);
        }

        // A double holds about 17 significant digits. A token with more, or a fraction a double cannot hold, would round to the
        // nearest double and share a hash with the values around it. Accept the token only when it denotes exactly the shortest
        // decimal that round-trips to its double (compared as numbers, so 1.0, 1e0 and 1 are one value).
        if (value != 0 && !SameDecimalValue(token, value.ToString("R", CultureInfo.InvariantCulture)))
        {
            throw new CanonicalJsonException(
                "The number " + token + " cannot be written canonically without rounding: its nearest IEEE-754 double is "
                + FormatDouble(value) + ".",
                pointer);
        }

        return FormatDouble(value);
    }

    // True when two decimal texts (a JSON number token, or a double's round-trip text) denote the same number.
    private static bool SameDecimalValue(string left, string right) => Normalize(left) == Normalize(right);

    // The value as sign, significant digits (no leading or trailing zero) and the power of ten of the last digit; zero is (false, "", 0).
    private static (bool Negative, string Digits, long Exponent) Normalize(string text)
    {
        var negative = text.StartsWith('-');
        var exponentAt = text.IndexOfAny(['e', 'E']);
        var mantissa = text[(negative ? 1 : 0)..(exponentAt < 0 ? text.Length : exponentAt)];
        var exponent = exponentAt < 0
            ? 0L
            : long.Parse(text.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

        var dot = mantissa.IndexOf('.');
        if (dot >= 0)
        {
            exponent -= mantissa.Length - dot - 1;
            mantissa = mantissa.Remove(dot, 1);
        }

        var digits = mantissa.TrimStart('0');
        var trimmed = digits.TrimEnd('0');
        exponent += digits.Length - trimmed.Length;
        return trimmed.Length == 0 ? (false, string.Empty, 0L) : (negative, trimmed, exponent);
    }

    // True when the mantissa of a JSON number token (the part before any exponent) holds a digit other than zero.
    private static bool HasNonZeroDigit(string token)
    {
        foreach (var c in token)
        {
            if (c is 'e' or 'E')
            {
                return false;
            }

            if (c is >= '1' and <= '9')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>ECMAScript Number::toString for a finite double (ECMA-262, 6.1.6.1.20), which is what RFC 8785 requires.</summary>
    internal static string FormatDouble(double value)
    {
        if (value == 0)
        {
            return "0"; // also -0
        }

        var negative = value < 0;
        // On .NET Core 3.0 and later the default text of a double is the shortest string that round-trips (invariant culture here).
        var r = Math.Abs(value).ToString(CultureInfo.InvariantCulture);

        // Split the shortest round-trip text into its digits and the position of the decimal point: value = 0.DIGITS * 10^n.
        var exponent = 0;
        var mantissa = r;
        var e = r.IndexOfAny(['E', 'e']);
        if (e >= 0)
        {
            exponent = int.Parse(r.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            mantissa = r[..e];
        }

        var dot = mantissa.IndexOf('.');
        var integerPart = dot < 0 ? mantissa : mantissa[..dot];
        var fractionPart = dot < 0 ? string.Empty : mantissa[(dot + 1)..];
        var digits = integerPart + fractionPart;
        var n = integerPart.Length + exponent;

        var leadingZeros = 0;
        while (leadingZeros < digits.Length - 1 && digits[leadingZeros] == '0')
        {
            leadingZeros++;
        }

        digits = digits[leadingZeros..].TrimEnd('0');
        n -= leadingZeros;
        var k = digits.Length;

        var text = new StringBuilder();
        if (negative)
        {
            text.Append('-');
        }

        if (k <= n && n <= 21)
        {
            text.Append(digits).Append('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            text.Append(digits, 0, n).Append('.').Append(digits, n, k - n);
        }
        else if (-6 < n && n <= 0)
        {
            text.Append("0.").Append('0', -n).Append(digits);
        }
        else
        {
            text.Append(digits[0]);
            if (k > 1)
            {
                text.Append('.').Append(digits, 1, k - 1);
            }

            text.Append('e').Append(n - 1 < 0 ? '-' : '+').Append(Math.Abs(n - 1).ToString(CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }
}

/// <summary>A JSON value has no safe canonical form (not JSON, a duplicate key, a lone surrogate, a number that would round).</summary>
public sealed class CanonicalJsonException : Exception
{
    public CanonicalJsonException(string detail, Exception? inner = null)
        : this(detail, string.Empty, inner)
    {
    }

    public CanonicalJsonException(string detail, string pointer, Exception? inner = null)
        : base(pointer.Length == 0 ? detail : pointer + ": " + detail, inner)
    {
        Pointer = pointer;
    }

    /// <summary>The JSON pointer of the offending value; empty for the root or when unknown.</summary>
    public string Pointer { get; }
}
