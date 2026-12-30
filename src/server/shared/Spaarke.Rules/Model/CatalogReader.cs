using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NodaTime;
using NodaTime.Text;

namespace Spaarke.Rules.Model;

/// <summary>
/// A schema string pattern, compiled once. Patterns are the schemas' patterns with <c>$</c> written <c>\z</c> (in .NET, <c>$</c>
/// also matches before a trailing newline; in JSON Schema it does not) and <c>[0-9]</c> instead of <c>\d</c> (Unicode digits).
/// Culture-invariant and case-sensitive: codes are ordinal strings (design 6.7).
/// </summary>
internal sealed class ContentPattern
{
    private readonly Regex _regex;

    internal ContentPattern(string name, string pattern, int maxLength = int.MaxValue)
    {
        Name = name;
        MaxLength = maxLength;
        _regex = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);
    }

    internal string Name { get; }

    internal int MaxLength { get; }

    internal bool IsMatch(string text) => text.Length <= MaxLength && _regex.IsMatch(text);

    internal Match Match(string text) => _regex.Match(text);
}

/// <summary>The patterns of the shared schema <c>$defs</c> that the three content loaders use.</summary>
internal static class ContentPatterns
{
    internal static readonly ContentPattern Date = new("date (yyyy-MM-dd)", @"^[0-9]{4}-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])\z");

    internal static readonly ContentPattern Period = new(
        "canonical period",
        @"^P(?:(?<y>[1-9][0-9]{0,2})Y(?:(?<ym>[1-9]|1[01])M)?|(?<m>[1-9]|1[01])M|(?<d>[1-9][0-9]{0,3})D)\z");

    internal static readonly ContentPattern HyphenCode = new("hyphen code", @"^[A-Z][A-Z0-9]*(-[A-Z0-9]+)*\z", 64);

    internal static readonly ContentPattern Code = new("code", @"^[A-Z][A-Z0-9_]*\z", 64);

    internal static readonly ContentPattern DottedCode = new("dotted code", @"^[A-Z][A-Z0-9_]*(\.[A-Z0-9][A-Z0-9_]*)+\z", 100);

    internal static readonly ContentPattern OfficeOrAny = new("office code or ANY", @"^([A-Z]{2}|ANY)\z");

    internal static readonly ContentPattern FactName = new("fact name", @"^[a-z][A-Za-z0-9]{0,63}\z");

    internal static readonly ContentPattern AssetDateFact = new(
        "asset date fact path",
        @"^asset(\.[a-z][A-Za-z0-9]*)*\.(dates\.[a-z][A-Za-z0-9]*|[a-z][A-Za-z0-9]*Date)\z",
        120);

    internal static readonly ContentPattern GapId = new("gap id", @"^[A-Z][A-Z0-9]*-?[0-9]{1,3}\z");

    internal static readonly ContentPattern HeliosRef = new("Helios reference (table:key)", @"^[a-z][a-z0-9_]*(:[A-Za-z0-9_.-]+)+\z", 100);

    internal static readonly ContentPattern AuthorityCode = new("authority code", @"^[A-Z0-9][A-Z0-9._-]*\z", 64);

    internal static readonly ContentPattern Edition = new("edition", @"^[A-Za-z0-9][A-Za-z0-9._-]*\z", 32);

    internal static readonly ContentPattern MemberKey = new("member key", @"^[a-z][A-Za-z0-9]{0,31}\z");

    internal static readonly ContentPattern HttpsUrl = new("https URL", @"^https://[^\s]+\z", 500);

    internal static readonly ContentPattern CalendarId = new("calendar id", @"^[A-Z][A-Z0-9_-]{1,31}\z");
}

/// <summary>
/// Reads a content file's JSON into the typed models of task 102 and records every problem as a <see cref="ContentDiagnostic"/>
/// instead of throwing. It mirrors the closed schemas: required properties, unknown properties, types, enums, patterns, lengths,
/// ranges and uniqueness. Cross-field rules (<c>if/then</c>) are checked by each loader.
/// </summary>
/// <remarks>
/// A reader never returns null for a required value: on error it records a diagnostic and returns a harmless default, and the
/// loader discards the half-built document because <see cref="ErrorCount"/> is above zero. That keeps the loaders readable.
/// </remarks>
internal sealed class ContentReader
{
    private readonly List<ContentDiagnostic> _diagnostics = [];

    internal ContentReader(string source) => Source = source;

    internal string Source { get; }

    internal int ErrorCount { get; private set; }

    internal IReadOnlyList<ContentDiagnostic> Diagnostics => _diagnostics;

    internal void Error(string id, string pointer, string message, string? code = null)
    {
        ErrorCount++;
        _diagnostics.Add(new ContentDiagnostic(ContentSeverity.Error, id, message, Source, pointer, code));
    }

    internal void Warning(string id, string pointer, string message, string? code = null) =>
        _diagnostics.Add(new ContentDiagnostic(ContentSeverity.Warning, id, message, Source, pointer, code));

    internal static string Child(string pointer, string name) =>
        pointer + "/" + name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    internal static string Child(string pointer, int index) => pointer + "/" + index.ToString(CultureInfo.InvariantCulture);

    internal static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    // ── Parsing ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Parses <paramref name="json"/>; records <c>JSON-SYNTAX</c> and returns null when it is not valid JSON.</summary>
    internal JsonDocument? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            Error("JSON-SYNTAX", string.Empty, "the content is empty");
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
        }
        catch (JsonException exception)
        {
            var line = exception.LineNumber is { } l ? (l + 1).ToString(CultureInfo.InvariantCulture) : "?";
            var position = exception.BytePositionInLine is { } p ? (p + 1).ToString(CultureInfo.InvariantCulture) : "?";
            Error("JSON-SYNTAX", string.Empty, "not valid JSON (line " + line + ", position " + position + ")");
            return null;
        }
        catch (InvalidOperationException)
        {
            // Raised while the parser reads a property name that holds an invalid UTF-16 escape (a lone surrogate).
            Error("INVALID-STRING", string.Empty, "a property name holds an invalid UTF-16 escape (a lone surrogate)");
            return null;
        }

        // Every later read of a string value or a property name (GetString, JsonProperty.Name) throws InvalidOperationException on an
        // escaped lone surrogate ("\ud800"). Find them once, here, so no loader has to guard each read and none can abort the release.
        if (RejectInvalidStrings(document.RootElement, string.Empty))
        {
            document.Dispose();
            return null;
        }

        return document;
    }

    /// <summary>
    /// Records <c>INVALID-STRING</c> for every string value and property name under <paramref name="element"/> that holds an escaped
    /// lone surrogate, and returns true when it found any. A loader given an already parsed element calls this before reading it.
    /// </summary>
    internal bool RejectInvalidStrings(JsonElement element, string pointer)
    {
        var before = ErrorCount;
        CheckStrings(element, pointer);
        return ErrorCount > before;
    }

    private void CheckStrings(JsonElement element, string pointer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                try
                {
                    _ = element.GetString();
                }
                catch (InvalidOperationException)
                {
                    Error("INVALID-STRING", pointer, "the string holds an invalid UTF-16 escape (a lone surrogate)");
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    CheckStrings(item, Child(pointer, index));
                    index++;
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    string name;
                    try
                    {
                        name = property.Name;
                    }
                    catch (InvalidOperationException)
                    {
                        // The name cannot be spelled in a pointer, so the error points at the object that holds it.
                        Error("INVALID-STRING", pointer, "a property name holds an invalid UTF-16 escape (a lone surrogate)");
                        continue;
                    }

                    CheckStrings(property.Value, Child(pointer, name));
                }

                break;
        }
    }

    // ── Objects ─────────────────────────────────────────────────────────────────────────────────────────────────────

    internal bool IsObject(JsonElement element, string pointer)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        Error("TYPE-MISMATCH", pointer, "expected an object");
        return false;
    }

    /// <summary>Closed object: any property not in <paramref name="allowed"/> is an error, and so is a repeated property name.</summary>
    internal void Closed(JsonElement obj, string pointer, params string[] allowed)
    {
        var known = new HashSet<string>(allowed, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in obj.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                Error("DUPLICATE-PROPERTY", Child(pointer, property.Name), "property '" + property.Name + "' appears more than once");
            }
            else if (!known.Contains(property.Name))
            {
                Error("UNKNOWN-PROPERTY", Child(pointer, property.Name), "property '" + property.Name + "' is not part of the schema");
            }
        }
    }

    internal static bool Has(JsonElement obj, string name) => obj.TryGetProperty(name, out _);

    // ── Scalars ─────────────────────────────────────────────────────────────────────────────────────────────────────

    internal string String(JsonElement obj, string pointer, string name, ContentPattern? pattern = null, int minLength = 1, int maxLength = 200)
    {
        if (!obj.TryGetProperty(name, out var element))
        {
            Error("REQUIRED-PROPERTY", Child(pointer, name), "required property '" + name + "' is missing");
            return string.Empty;
        }

        return StringValue(element, Child(pointer, name), pattern, minLength, maxLength) ?? string.Empty;
    }

    internal string? OptionalString(JsonElement obj, string pointer, string name, ContentPattern? pattern = null, int minLength = 1, int maxLength = 200) =>
        obj.TryGetProperty(name, out var element) ? StringValue(element, Child(pointer, name), pattern, minLength, maxLength) : null;

    internal string? StringValue(JsonElement element, string pointer, ContentPattern? pattern, int minLength, int maxLength)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            Error("TYPE-MISMATCH", pointer, "expected a string");
            return null;
        }

        var text = element.GetString() ?? string.Empty;
        if (text.Length < minLength || text.Length > maxLength)
        {
            Error("LENGTH", pointer, "length " + Number(text.Length) + " is outside " + Number(minLength) + ".." + Number(maxLength));
        }
        else if (pattern is not null && !pattern.IsMatch(text))
        {
            Error("PATTERN", pointer, "'" + Truncate(text) + "' is not a valid " + pattern.Name);
        }

        return text;
    }

    internal long Integer(JsonElement obj, string pointer, string name, long min, long max)
    {
        if (!obj.TryGetProperty(name, out var element))
        {
            Error("REQUIRED-PROPERTY", Child(pointer, name), "required property '" + name + "' is missing");
            return min;
        }

        return IntegerValue(element, Child(pointer, name), min, max) ?? min;
    }

    internal long? OptionalInteger(JsonElement obj, string pointer, string name, long min, long max) =>
        obj.TryGetProperty(name, out var element) ? IntegerValue(element, Child(pointer, name), min, max) : null;

    internal long? IntegerValue(JsonElement element, string pointer, long min, long max)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var value))
        {
            Error("TYPE-MISMATCH", pointer, "expected an integer");
            return null;
        }

        if (value < min || value > max)
        {
            Error("RANGE", pointer, "must be from " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture));
        }

        return value;
    }

    internal bool Boolean(JsonElement obj, string pointer, string name)
    {
        if (!obj.TryGetProperty(name, out var element))
        {
            Error("REQUIRED-PROPERTY", Child(pointer, name), "required property '" + name + "' is missing");
            return false;
        }

        return BooleanValue(element, Child(pointer, name)) ?? false;
    }

    internal bool? BooleanValue(JsonElement element, string pointer)
    {
        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return element.GetBoolean();
        }

        Error("TYPE-MISMATCH", pointer, "expected true or false");
        return null;
    }

    /// <summary>A <c>const: true</c> flag: absent means false; present must be exactly <c>true</c> (one meaning, one spelling).</summary>
    internal bool ConstTrueFlag(JsonElement obj, string pointer, string name)
    {
        if (!obj.TryGetProperty(name, out var element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        Error("CONST", Child(pointer, name), "'" + name + "' may only be true; leave it out for false");
        return false;
    }

    // ── Enums ───────────────────────────────────────────────────────────────────────────────────────────────────────

    internal T Enum<T>(JsonElement obj, string pointer, string name)
        where T : struct, Enum
    {
        if (!obj.TryGetProperty(name, out var element))
        {
            Error("REQUIRED-PROPERTY", Child(pointer, name), "required property '" + name + "' is missing");
            return default;
        }

        return EnumValue<T>(element, Child(pointer, name)) ?? default;
    }

    internal T? OptionalEnum<T>(JsonElement obj, string pointer, string name)
        where T : struct, Enum =>
        obj.TryGetProperty(name, out var element) ? EnumValue<T>(element, Child(pointer, name)) : null;

    internal T? EnumValue<T>(JsonElement element, string pointer)
        where T : struct, Enum
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            Error("TYPE-MISMATCH", pointer, "expected a string");
            return null;
        }

        var text = element.GetString() ?? string.Empty;
        if (ContentEnumNames.TryParse<T>(text, out var value))
        {
            return value;
        }

        Error("UNKNOWN-VALUE", pointer, "'" + Truncate(text) + "' is not one of: " + string.Join(", ", ContentEnumNames.AllNames<T>()));
        return null;
    }

    // ── Arrays ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Finds an array property and checks its size. Returns false when it is absent (an error only if <paramref name="required"/>) or wrong.</summary>
    internal bool TryArray(JsonElement obj, string pointer, string name, bool required, int minItems, int maxItems, out JsonElement array)
    {
        array = default;
        var path = Child(pointer, name);
        if (!obj.TryGetProperty(name, out var element))
        {
            if (required)
            {
                Error("REQUIRED-PROPERTY", path, "required property '" + name + "' is missing");
            }

            return false;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            Error("TYPE-MISMATCH", path, "expected an array");
            return false;
        }

        var count = element.GetArrayLength();
        if (count < minItems || count > maxItems)
        {
            Error("ITEM-COUNT", path, "has " + Number(count) + " items; must have " + Number(minItems) + ".." + Number(maxItems));
        }

        array = element;
        return true;
    }

    internal IReadOnlyList<string> StringList(
        JsonElement obj, string pointer, string name, ContentPattern? pattern, int minItems, int maxItems, bool unique, bool required, int maxLength = 200)
    {
        var result = new List<string>();
        if (!TryArray(obj, pointer, name, required, minItems, maxItems, out var array))
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = Child(Child(pointer, name), index);
            if (StringValue(item, path, pattern, 1, maxLength) is { } text)
            {
                result.Add(text);
                if (unique && !seen.Add(text))
                {
                    Error("DUPLICATE-ITEM", path, "'" + Truncate(text) + "' is listed more than once");
                }
            }

            index++;
        }

        return result;
    }

    internal IReadOnlyList<T> EnumList<T>(JsonElement obj, string pointer, string name, int minItems, int maxItems, bool unique, bool required)
        where T : struct, Enum
    {
        var result = new List<T>();
        if (!TryArray(obj, pointer, name, required, minItems, maxItems, out var array))
        {
            return result;
        }

        var seen = new HashSet<T>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = Child(Child(pointer, name), index);
            if (EnumValue<T>(item, path) is { } value)
            {
                result.Add(value);
                if (unique && !seen.Add(value))
                {
                    Error("DUPLICATE-ITEM", path, "'" + ContentEnumNames.ToSchemaName(value) + "' is listed more than once");
                }
            }

            index++;
        }

        return result;
    }

    // ── Dates ───────────────────────────────────────────────────────────────────────────────────────────────────────

    internal LocalDate Date(JsonElement obj, string pointer, string name)
    {
        if (!obj.TryGetProperty(name, out var element))
        {
            Error("REQUIRED-PROPERTY", Child(pointer, name), "required property '" + name + "' is missing");
            return default;
        }

        return DateValue(element, Child(pointer, name)) ?? default;
    }

    internal LocalDate? OptionalDate(JsonElement obj, string pointer, string name) =>
        obj.TryGetProperty(name, out var element) ? DateValue(element, Child(pointer, name)) : null;

    internal LocalDate? DateValue(JsonElement element, string pointer)
    {
        var text = StringValue(element, pointer, ContentPatterns.Date, 10, 10);
        if (text is null)
        {
            return null;
        }

        // The pattern allows 2027-02-30; whether the day exists is a loader check (rule schema $defs/date).
        var parsed = LocalDatePattern.Iso.Parse(text);
        if (parsed.Success)
        {
            return parsed.Value;
        }

        if (ContentPatterns.Date.IsMatch(text))
        {
            Error("INVALID-DATE", pointer, "'" + text + "' is not a day that exists in the calendar");
        }

        return null;
    }

    // ── Shared content-file parts ───────────────────────────────────────────────────────────────────────────────────

    internal void SchemaVersion(JsonElement root)
    {
        var version = String(root, string.Empty, "schemaVersion", null, 1, 16);
        if (version.Length > 0 && !string.Equals(version, "1.0", StringComparison.Ordinal))
        {
            Error("SCHEMA-VERSION", "/schemaVersion", "schemaVersion must be 1.0, not '" + Truncate(version) + "'");
        }
    }

    internal ContentAssurance Assurance(JsonElement root) => Enum<ContentAssurance>(root, string.Empty, "assurance");

    internal IReadOnlyList<string> Gaps(JsonElement obj, string pointer) =>
        StringList(obj, pointer, "gaps", ContentPatterns.GapId, 1, 30, unique: true, required: false);

    internal IReadOnlyList<int> MigratedFrom(JsonElement obj, string pointer)
    {
        var result = new List<int>();
        if (!TryArray(obj, pointer, "migratedFrom", false, 1, 200, out var array))
        {
            return result;
        }

        var seen = new HashSet<int>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = Child(Child(pointer, "migratedFrom"), index);
            if (IntegerValue(item, path, 1, int.MaxValue) is { } value)
            {
                result.Add((int)value);
                if (!seen.Add((int)value))
                {
                    Error("DUPLICATE-ITEM", path, "legacy id " + Number((int)value) + " is listed more than once");
                }
            }

            index++;
        }

        return result;
    }

    internal IReadOnlyList<string> HeliosFrom(JsonElement obj, string pointer) =>
        StringList(obj, pointer, "heliosFrom", ContentPatterns.HeliosRef, 1, 50, unique: true, required: false, maxLength: 100);

    internal ContentEffective Effective(JsonElement obj, string pointer, string name)
    {
        if (!obj.TryGetProperty(name, out var element))
        {
            Error("REQUIRED-PROPERTY", Child(pointer, name), "required property '" + name + "' is missing");
            return new ContentEffective(default, null);
        }

        var path = Child(pointer, name);
        if (!IsObject(element, path))
        {
            return new ContentEffective(default, null);
        }

        Closed(element, path, "from", "to");
        var from = Date(element, path, "from");
        var to = OptionalDate(element, path, "to");
        if (to is { } end && end < from)
        {
            Error("WINDOW-INVERTED", Child(path, "to"), "the window ends before it starts");
        }

        return new ContentEffective(from, to);
    }

    internal ContentSourceCitation Citation(JsonElement element, string pointer)
    {
        if (!IsObject(element, pointer))
        {
            return new ContentSourceCitation(string.Empty, null, default, null, string.Empty, null, null);
        }

        Closed(element, pointer, "authorityCode", "edition", "part", "member", "locator", "quote", "url");
        return new ContentSourceCitation(
            String(element, pointer, "authorityCode", ContentPatterns.AuthorityCode, 1, 64),
            OptionalString(element, pointer, "edition", ContentPatterns.Edition, 1, 32),
            Enum<ContentCitationPart>(element, pointer, "part"),
            OptionalString(element, pointer, "member", ContentPatterns.MemberKey, 1, 32),
            String(element, pointer, "locator", null, 1, 200),
            OptionalString(element, pointer, "quote", null, 1, 4000),
            OptionalString(element, pointer, "url", ContentPatterns.HttpsUrl, 1, 500));
    }

    internal IReadOnlyList<ContentSourceCitation> Citations(JsonElement obj, string pointer, string name, bool required, int maxItems)
    {
        var result = new List<ContentSourceCitation>();
        if (!TryArray(obj, pointer, name, required, 0, maxItems, out var array))
        {
            return result;
        }

        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            result.Add(Citation(item, Child(Child(pointer, name), index)));
            index++;
        }

        return result;
    }

    internal ContentScope Scope(JsonElement obj, string pointer, string name, bool allowFilingTypes)
    {
        var path = Child(pointer, name);
        if (!obj.TryGetProperty(name, out var element))
        {
            Error("REQUIRED-PROPERTY", path, "required property '" + name + "' is missing");
            return new ContentScope([], [], []);
        }

        if (!IsObject(element, path))
        {
            return new ContentScope([], [], []);
        }

        if (allowFilingTypes)
        {
            Closed(element, path, "offices", "ipTypes", "filingTypeCodes");
        }
        else
        {
            Closed(element, path, "offices", "ipTypes");
        }

        var offices = StringList(element, path, "offices", ContentPatterns.OfficeOrAny, 1, 200, unique: true, required: true);
        var ipTypes = EnumList<ContentIpType>(element, path, "ipTypes", 1, 5, unique: true, required: true);
        IReadOnlyList<string> filing = allowFilingTypes
            ? StringList(element, path, "filingTypeCodes", ContentPatterns.HyphenCode, 1, 100, unique: true, required: false, maxLength: 64)
            : [];
        return new ContentScope(offices, ipTypes, filing);
    }

    internal static string Truncate(string text) => text.Length <= 60 ? text : text[..57] + "...";
}
