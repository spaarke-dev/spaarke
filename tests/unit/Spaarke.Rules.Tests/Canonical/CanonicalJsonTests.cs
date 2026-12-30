using System.Globalization;
using System.Text;
using System.Text.Json;
using Spaarke.Rules.Canonical;
using Xunit;

namespace Spaarke.Rules.Tests.Canonical;

/// <summary>
/// The canonical JSON form (RFC 8785, JSON Canonicalization Scheme) and where this implementation is stricter than the RFC.
/// </summary>
public class CanonicalJsonTests
{
    private static string Canon(string json) => CanonicalJson.CanonicalizeToString(json);

    /// <summary>The canonical text of one double: the shortest round-trip invariant text of the bits, as a JSON number.</summary>
    private static string CanonOf(double value) =>
        Canon("[" + value.ToString("R", CultureInfo.InvariantCulture) + "]")[1..^1];

    // ── Numbers: the RFC 8785 appendix B vectors, each given as IEEE-754 bits ────────────────────────────────────────────

    [Theory(DisplayName = "Numbers: the RFC 8785 Appendix B test vectors")]
    [InlineData(0x0000000000000000UL, "0")]
    [InlineData(0x8000000000000000UL, "0")]                          // -0 is written 0
    [InlineData(0x0000000000000001UL, "5e-324")]                     // the smallest subnormal
    [InlineData(0x8000000000000001UL, "-5e-324")]
    [InlineData(0x7fefffffffffffffUL, "1.7976931348623157e+308")]    // the largest double
    [InlineData(0xffefffffffffffffUL, "-1.7976931348623157e+308")]
    [InlineData(0x4340000000000000UL, "9007199254740992")]           // 2^53
    [InlineData(0xc340000000000000UL, "-9007199254740992")]
    [InlineData(0x4430000000000000UL, "295147905179352830000")]      // 2^68, still written in full (below 1e21)
    [InlineData(0x44b52d02c7e14af5UL, "9.999999999999997e+22")]
    [InlineData(0x44b52d02c7e14af6UL, "1e+23")]
    [InlineData(0x44b52d02c7e14af7UL, "1.0000000000000001e+23")]
    [InlineData(0x444b1ae4d6e2ef4eUL, "999999999999999700000")]
    [InlineData(0x444b1ae4d6e2ef4fUL, "999999999999999900000")]
    [InlineData(0x444b1ae4d6e2ef50UL, "1e+21")]                      // the switch to exponent form
    [InlineData(0x3eb0c6f7a0b5ed8cUL, "9.999999999999997e-7")]
    [InlineData(0x3eb0c6f7a0b5ed8dUL, "0.000001")]                   // the switch back from exponent form
    [InlineData(0x41b3de4355555553UL, "333333333.3333332")]
    [InlineData(0x41b3de4355555554UL, "333333333.33333325")]
    [InlineData(0x41b3de4355555555UL, "333333333.3333333")]
    [InlineData(0x41b3de4355555556UL, "333333333.3333334")]
    [InlineData(0x41b3de4355555557UL, "333333333.33333343")]
    [InlineData(0xbecbf647612f3696UL, "-0.0000033333333333333333")]
    [InlineData(0x43143ff3c1cb0959UL, "1424953923781206.2")]
    public void NumbersFollowRfc8785(ulong bits, string expected)
    {
        Assert.Equal(expected, CanonOf(BitConverter.UInt64BitsToDouble(bits)));
    }

    [Theory(DisplayName = "Numbers: one value has one spelling, whatever it was written as")]
    [InlineData("1", "1")]
    [InlineData("1.0", "1")]
    [InlineData("1.00", "1")]
    [InlineData("1e0", "1")]
    [InlineData("1E0", "1")]
    [InlineData("10e-1", "1")]
    [InlineData("0.1e1", "1")]
    [InlineData("100", "100")]
    [InlineData("1e2", "100")]
    [InlineData("1E+2", "100")]
    [InlineData("-0", "0")]
    [InlineData("-0.0", "0")]
    [InlineData("0e5", "0")]
    [InlineData("0.50", "0.5")]
    [InlineData("1.5e1", "15")]
    [InlineData("-12.250", "-12.25")]
    [InlineData("1.2345678901234568e20", "123456789012345680000")]
    [InlineData("1e21", "1e+21")]
    [InlineData("1E21", "1e+21")]
    [InlineData("0.000001", "0.000001")]
    [InlineData("0.0000001", "1e-7")]
    [InlineData("1e-7", "1e-7")]
    [InlineData("0.1", "0.1")]
    [InlineData("0.30000000000000004", "0.30000000000000004")]
    public void NumbersAreNormalised(string written, string expected)
    {
        Assert.Equal("[" + expected + "]", Canon("[" + written + "]"));
    }

    [Theory(DisplayName = "Numbers: the integer limit is 2^53, in both directions")]
    [InlineData("9007199254740992", true)]
    [InlineData("-9007199254740992", true)]
    [InlineData("9007199254740993", false)]
    [InlineData("-9007199254740993", false)]
    [InlineData("9223372036854775807", false)]
    [InlineData("99999999999999999999", false)]
    public void IntegersBeyondTwoToTheFiftyThirdAreRefused(string number, bool accepted)
    {
        if (accepted)
        {
            Assert.Equal("[" + number + "]", Canon("[" + number + "]"));
        }
        else
        {
            var ex = Assert.Throws<CanonicalJsonException>(() => Canon("[" + number + "]"));
            Assert.Equal("/0", ex.Pointer);
            Assert.Contains("2^53", ex.Message, StringComparison.Ordinal);
        }
    }

    [Theory(DisplayName = "Numbers: overflow, and a non-zero number that underflows to zero, are refused with a pointer")]
    [InlineData("1e999")]
    [InlineData("-1e999")]
    [InlineData("1e-999")]
    [InlineData("-2.5e-400")]
    [InlineData("4e-325")]
    public void NumbersOutsideTheDoubleRangeAreRefused(string number)
    {
        var ex = Assert.Throws<CanonicalJsonException>(() => Canon("{\"a\":[" + number + "]}"));

        Assert.Equal("/a/0", ex.Pointer);
        Assert.Contains("double range", ex.Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Numbers: a token that is not exactly the double it parses to is refused with a pointer (it would share a hash with its neighbours)")]
    [InlineData("9007199254740993.0")]
    [InlineData("-9007199254740993.0")]
    [InlineData("90071992547409930e-1")]
    [InlineData("0.1234567890123456789")]
    [InlineData("1.00000000000000011")]
    [InlineData("123456789012345678901234567890.5")]
    [InlineData("0.30000000000000004441")]
    public void ANumberThatWouldRoundIsRefused(string number)
    {
        var ex = Assert.Throws<CanonicalJsonException>(() => Canon("{\"a\":[" + number + "]}"));

        Assert.Equal("/a/0", ex.Pointer);
        Assert.Contains("without rounding", ex.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Numbers: the two values that used to collapse no longer hash alike (9007199254740993.0 is refused, 9007199254740992 is not)")]
    public void TheCollapsingPairIsNoLongerOne()
    {
        Assert.Equal("[9007199254740992]", Canon("[9007199254740992]"));
        Assert.Throws<CanonicalJsonException>(() => Canon("[9007199254740993.0]"));
        Assert.Equal("[9007199254740992]", Canon("[9007199254740992.0]"));
    }

    [Theory(DisplayName = "Numbers: equivalent spellings of an exactly held value still canonicalise alike (17 digits, exponents, trailing zeros)")]
    [InlineData("0.12345678901234568", "0.12345678901234568")]
    [InlineData("0.123456789012345680", "0.12345678901234568")]
    [InlineData("1234.5000000000000000", "1234.5")]
    [InlineData("12345e-2", "123.45")]
    [InlineData("1.2345e2", "123.45")]
    [InlineData("0.5e0", "0.5")]
    [InlineData("1E+2", "100")]
    [InlineData("2.5e-1", "0.25")]
    [InlineData("5e-324", "5e-324")]
    [InlineData("1.7976931348623157e308", "1.7976931348623157e+308")]
    [InlineData("1000000000000000000000.0", "1e+21")]
    public void EquivalentSpellingsOfAnExactValueAreAccepted(string written, string expected)
    {
        Assert.Equal("[" + expected + "]", Canon("[" + written + "]"));
    }

    [Theory(DisplayName = "Numbers: a zero written with an exponent is zero, not an underflow")]
    [InlineData("0e-999")]
    [InlineData("0.000e5")]
    [InlineData("-0e0")]
    public void AZeroWithAnExponentIsAccepted(string number)
    {
        Assert.Equal("[0]", Canon("[" + number + "]"));
    }

    // ── Objects: key order ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Keys: sorted by UTF-16 code unit, so a supplementary character sorts before U+FB33 (RFC 8785 section 3.2.3)")]
    public void KeysSortByUtf16CodeUnit()
    {
        const string input = """
            {
              "\u20ac": "Euro Sign",
              "\r": "Carriage Return",
              "\ufb33": "Hebrew Letter Dalet With Dagesh",
              "1": "One",
              "\ud83d\ude00": "Emoji: Grinning Face",
              "\u0080": "Control",
              "\u00f6": "Latin Small Letter O With Diaeresis"
            }
            """;

        var expected =
            "{\"\\r\":\"Carriage Return\",\"1\":\"One\",\"\u0080\":\"Control\",\"\u00f6\":\"Latin Small Letter O With Diaeresis\"," +
            "\"\u20ac\":\"Euro Sign\",\"\ud83d\ude00\":\"Emoji: Grinning Face\",\"\ufb33\":\"Hebrew Letter Dalet With Dagesh\"}";

        Assert.Equal(expected, Canon(input));
    }

    [Fact(DisplayName = "Keys: a supplementary character sorts before U+E000..U+FFFF, which UTF-8 byte order would reverse")]
    public void KeyOrderIsNotUtf8ByteOrder()
    {
        // U+FF5E is EF BD 9E in UTF-8 and U+1F600 is F0 9F 98 80: byte order puts U+FF5E first. UTF-16 puts U+1F600 (D83D DE00) first.
        var canonical = Canon("{\"\uff5e\":1,\"\ud83d\ude00\":2}");

        Assert.Equal("{\"\ud83d\ude00\":2,\"\uff5e\":1}", canonical);
    }

    [Fact(DisplayName = "Keys: ordering is ordinal (upper case before lower case) and not affected by the thread culture")]
    public void KeyOrderIsOrdinal()
    {
        Assert.Equal("{\"B\":1,\"a\":2,\"b\":3,\"\u00e4\":4}", Canon("{\"b\":3,\"\u00e4\":4,\"a\":2,\"B\":1}"));
    }

    [Fact(DisplayName = "Keys: a key is compared by its unescaped text, so an escaped spelling sorts and writes the same")]
    public void KeysAreComparedUnescaped()
    {
        Assert.Equal(Canon("{\"a\":1,\"b\":2}"), Canon("{\"\\u0062\":2,\"\\u0061\":1}"));
    }

    [Fact(DisplayName = "Keys: nested objects are sorted at every depth; array order is kept")]
    public void NestingIsSortedAndArraysKeepOrder()
    {
        Assert.Equal(
            "{\"a\":[{\"x\":1,\"y\":2},{\"x\":3,\"y\":4}],\"b\":{\"c\":[3,1,2],\"d\":{\"e\":true,\"f\":null}}}",
            Canon("{\"b\":{\"d\":{\"f\":null,\"e\":true},\"c\":[3,1,2]},\"a\":[{\"y\":2,\"x\":1},{\"y\":4,\"x\":3}]}"));
    }

    // ── Strings ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Strings: the quote, the reverse solidus and the controls are escaped; nothing else is")]
    public void StringsAreEscapedTheOneMinimalWay()
    {
        // Input written with every JSON escape form, including escapes the canonical form does not use (\/ and \u00e9).
        const string input = """
            ["\"", "\\", "\/", "\b", "\f", "\n", "\r", "\t", "\u0000", "\u001f", "\u0020", "\u007f", "\u00e9", "\u20ac", "\ud83d\ude00"]
            """;

        var expected =
            "[\"\\\"\",\"\\\\\",\"/\",\"\\b\",\"\\f\",\"\\n\",\"\\r\",\"\\t\",\"\\u0000\",\"\\u001f\",\" \",\"\u007f\",\"\u00e9\",\"\u20ac\",\"\ud83d\ude00\"]";

        Assert.Equal(expected, Canon(input));
    }

    [Fact(DisplayName = "Strings: control characters use lowercase hex")]
    public void ControlEscapesUseLowercaseHex()
    {
        Assert.Equal("[\"\\u000b\\u001a\\u001f\"]", Canon("[\"\\u000B\\u001A\\u001F\"]"));
    }

    [Fact(DisplayName = "Strings: no Unicode normalisation, so a composed and a decomposed letter stay two values")]
    public void UnicodeIsNotNormalised()
    {
        var composed = CanonicalJson.Canonicalize("[\"\u00e9\"]");
        var decomposed = CanonicalJson.Canonicalize("[\"e\u0301\"]");

        Assert.NotEqual(composed, decomposed);
        Assert.NotEqual(ContentHash.OfCanonicalBytes(composed), ContentHash.OfCanonicalBytes(decomposed));
    }

    [Fact(DisplayName = "Output: UTF-8 with no byte-order mark, characters above ASCII written as their UTF-8 bytes")]
    public void OutputIsUtf8WithoutABom()
    {
        var bytes = CanonicalJson.Canonicalize("[\"\u00e9\",\"\ud83d\ude00\"]");

        Assert.Equal((byte)'[', bytes[0]);
        Assert.Equal(
            new byte[] { (byte)'[', (byte)'"', 0xC3, 0xA9, (byte)'"', (byte)',', (byte)'"', 0xF0, 0x9F, 0x98, 0x80, (byte)'"', (byte)']' },
            bytes);
    }

    // ── Whitespace, literals, structure ──────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Whitespace: all insignificant whitespace is removed, whitespace inside strings is kept")]
    public void WhitespaceIsRemoved()
    {
        const string input = "  {\r\n\t\"a\" :  [ 1 ,\n 2 , { } , [ ] ] ,\r\n \"b\"\t:\t\" x  y \" }\r\n";

        Assert.Equal("{\"a\":[1,2,{},[]],\"b\":\" x  y \"}", Canon(input));
    }

    [Fact(DisplayName = "Literals and empty containers are written compactly")]
    public void LiteralsAreCompact()
    {
        Assert.Equal("[true,false,null,{},[],\"\",0]", Canon("[ true , false , null , { } , [ ] , \"\" , 0 ]"));
    }

    [Theory(DisplayName = "A scalar at the top level is a document too")]
    [InlineData("\"x\"", "\"x\"")]
    [InlineData("1.50", "1.5")]
    [InlineData("null", "null")]
    [InlineData("true", "true")]
    [InlineData("{}", "{}")]
    [InlineData("[]", "[]")]
    public void ATopLevelScalarIsCanonicalised(string json, string expected)
    {
        Assert.Equal(expected, Canon(json));
    }

    [Fact(DisplayName = "Idempotent: canonicalising canonical text changes nothing")]
    public void CanonicalFormIsAFixedPoint()
    {
        const string input = "{\"z\":[1.0,{\"b\":1e2,\"a\":\"\u00e9\\n\"}],\"a\":{\"y\":-0,\"x\":[]}}";

        var once = Canon(input);

        Assert.Equal(once, Canon(once));
    }

    [Fact(DisplayName = "Array order is significant: the same elements in another order are another document")]
    public void ArrayOrderIsKept()
    {
        Assert.NotEqual(Canon("[\"US\",\"EP\"]"), Canon("[\"EP\",\"US\"]"));
        Assert.Equal("[\"US\",\"EP\"]", Canon("[\"US\",\"EP\"]"));
    }

    // ── Input forms ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Bytes: UTF-8 bytes and the same text give the same canonical bytes, with or without a byte-order mark")]
    public void BytesAndTextAgree()
    {
        const string json = "{\"b\":\"\u00e9\",\"a\":[1.0]}";
        var plain = Encoding.UTF8.GetBytes(json);
        var withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(plain).ToArray();

        var fromText = CanonicalJson.Canonicalize(json);

        Assert.Equal(fromText, CanonicalJson.Canonicalize(plain));
        Assert.Equal(fromText, CanonicalJson.Canonicalize(withBom));
    }

    [Fact(DisplayName = "JsonElement: a parsed element canonicalises the same as the text it came from")]
    public void AnElementAndItsTextAgree()
    {
        const string json = "{\"b\":2,\"a\":[1.50]}";
        using var document = JsonDocument.Parse(json);

        Assert.Equal(CanonicalJson.Canonicalize(json), CanonicalJson.Canonicalize(document.RootElement));
    }

    // ── Refusals: input that has no safe canonical form ──────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Refusal: a duplicate key, even one spelled with an escape, is refused rather than merged")]
    [InlineData("{\"a\":1,\"a\":2}")]
    [InlineData("{\"a\":1,\"\\u0061\":2}")]
    [InlineData("{\"x\":{\"a\":1,\"b\":2,\"a\":3}}")]
    [InlineData("[{\"a\":1,\"a\":1}]")]
    public void ADuplicateKeyIsRefused(string json)
    {
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(json));
    }

    [Theory(DisplayName = "Refusal: a lone surrogate written as a JSON escape, in a value or in a key, has no UTF-8 form")]
    [InlineData("[\"\\ud800\"]")]
    [InlineData("[\"\\udc00\"]")]
    [InlineData("[\"a\\ud83dz\"]")]
    [InlineData("{\"\\ud800\":1}")]
    [InlineData("{\"x\":{\"a\\udc00\":1}}")]
    public void ALoneSurrogateEscapeIsRefused(string json)
    {
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(json));
    }

    [Theory(DisplayName = "Refusal: a lone surrogate in the .NET string itself is refused, not turned into U+FFFD")]
    [InlineData(0xD800)]
    [InlineData(0xDBFF)]
    [InlineData(0xDC00)]
    [InlineData(0xDFFF)]
    public void ALoneSurrogateCharacterIsRefused(int surrogate)
    {
        // Built at run time: a lone surrogate in a C# attribute argument does not survive compilation.
        var inValue = "[\"" + (char)surrogate + "\"]";
        var inKey = "{\"" + (char)surrogate + "\":1}";
        var swapped = "[\"" + (char)0xDC00 + (char)0xD800 + "\"]";

        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(inValue));
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(inKey));
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(swapped));
    }

    [Fact(DisplayName = "A valid surrogate pair in the .NET string is kept, as the 4-byte UTF-8 character")]
    public void AValidSurrogatePairIsKept()
    {
        var pair = "[\"" + (char)0xD83D + (char)0xDE00 + "\"]";

        Assert.Equal("[\"\ud83d\ude00\"]", Canon(pair));
    }

    [Theory(DisplayName = "Refusal: text that is not JSON")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("[1,]")]
    [InlineData("{\"a\":1,}")]
    [InlineData("{\"a\"}")]
    [InlineData("{'a':1}")]
    [InlineData("nul")]
    [InlineData("[1] [2]")]
    [InlineData("// c\n[1]")]
    [InlineData("[1 /* c */]")]
    [InlineData("[NaN]")]
    [InlineData("[Infinity]")]
    [InlineData("[01]")]
    [InlineData("[+1]")]
    [InlineData("[1.]")]
    [InlineData("[.5]")]
    public void NonJsonIsRefused(string json)
    {
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(json));
    }

    [Fact(DisplayName = "Refusal: bytes that are not UTF-8")]
    public void BytesThatAreNotUtf8AreRefused()
    {
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(new byte[] { (byte)'[', (byte)'"', 0xFF, (byte)'"', (byte)']' }));
    }

    [Fact(DisplayName = "Refusal: nesting deeper than 64 levels")]
    public void NestingBeyondTheLimitIsRefused()
    {
        var within = new string('[', 60) + new string(']', 60);
        var beyond = new string('[', 70) + new string(']', 70);

        Assert.Equal(within, Canon(within));
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(beyond));
    }

    [Fact(DisplayName = "Refusal: a null argument is an argument error, not a canonical-form error")]
    public void NullArgumentsAreArgumentErrors()
    {
        Assert.Throws<ArgumentNullException>(() => CanonicalJson.Canonicalize((string)null!));
        Assert.Throws<ArgumentNullException>(() => CanonicalJson.Serialize(null!));
    }

    [Fact(DisplayName = "Refusal: the pointer names a number deep in the document")]
    public void ThePointerNamesTheValue()
    {
        var ex = Assert.Throws<CanonicalJsonException>(() => Canon("{\"a/b\":{\"c~d\":[0,9007199254740993]}}"));

        Assert.Equal("/a~1b/c~0d/1", ex.Pointer);
    }

    // ── Culture ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Culture: the canonical bytes are the same under every thread culture, negative numbers and decimals included")]
    [InlineData("sv-SE")]   // writes the minus sign as U+2212
    [InlineData("ar-SA")]   // Arabic-Indic digits and a different decimal separator in some formats
    [InlineData("fa-IR")]   // Persian digits, U+2212 minus
    [InlineData("th-TH")]   // Buddhist calendar
    [InlineData("de-DE")]   // comma as the decimal separator
    [InlineData("fr-FR")]   // narrow no-break space as the group separator
    [InlineData("tr-TR")]   // the dotted and dotless i
    [InlineData("he-IL")]
    [InlineData("hi-IN")]
    [InlineData("en-US")]
    [InlineData("")]        // invariant
    public void CanonicalBytesDoNotDependOnTheCulture(string cultureName)
    {
        const string json = "{\"neg\":-12.25,\"small\":0.000001,\"tiny\":1e-7,\"big\":1e21,\"huge\":1.2345678901234568e20,\"int\":-42,\"frac\":0.1,\"i\":\"I\u0131i\u0130\",\"Z\":[1.5e1,-0,2.5E-3]}";
        var expected = CanonicalJson.Canonicalize(json);

        var actual = CultureScope.Run(cultureName, () => CanonicalJson.Canonicalize(json));

        Assert.Equal(expected, actual);
        Assert.Equal(
            "{\"Z\":[15,0,0.0025],\"big\":1e+21,\"frac\":0.1,\"huge\":123456789012345680000,\"i\":\"I\u0131i\u0130\",\"int\":-42,\"neg\":-12.25,\"small\":0.000001,\"tiny\":1e-7}",
            Encoding.UTF8.GetString(actual));
    }
}
