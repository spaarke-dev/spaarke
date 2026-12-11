using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Spaarke.Rules.Model;

/// <summary>
/// Strict loading of a rule document into the typed model, and plain serialisation back. System.Text.Json only (FR-01).
/// </summary>
/// <remarks>
/// <para><b>What loading refuses</b> (each as a <see cref="RuleModelException"/> that names the JSON pointer): malformed JSON, a
/// duplicate property, an explicit <c>null</c> (the schema has no nullable field), an unknown property, a missing required
/// property, a value of the wrong JSON type, an unknown closed-set value (case-sensitive, never an integer), an unknown operator,
/// test, outcome or activation, a date that is not <c>yyyy-MM-dd</c> or does not exist, a fraction where an integer is required,
/// and a flag written as <c>false</c>.</para>
/// <para><b>What loading keeps</b> instead of refusing: reserved operators and outcome types (marker types, see
/// <see cref="RuleMarkers"/>), an unknown domain and an unrecognized trigger (open sets). These are reported, never lost.</para>
/// <para>Key order never matters: the polymorphic discriminator is read wherever it appears.</para>
/// <para><see cref="Serialize"/> writes compact JSON in property declaration order. It is NOT the canonical form: hash and store
/// through <c>Spaarke.Rules.Canonical.CanonicalJson</c> and <c>ContentHash</c>.</para>
/// </remarks>
public static class RuleJson
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64,
        AllowDuplicateProperties = false,
    };

    /// <summary>
    /// The serializer options every rule read and write uses (read-only). Exposed for tooling that inspects the contract; use
    /// <see cref="Parse(string)"/> and <see cref="Serialize"/> to load and write.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>Loads a rule document from JSON text.</summary>
    /// <exception cref="RuleModelException">The text is not a valid schema v1 rule document shape.</exception>
    public static RuleDocument Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        // Transcode strictly: JsonDocument.Parse(string) would quietly turn a lone surrogate into U+FFFD.
        byte[] utf8;
        try
        {
            utf8 = StrictUtf8.GetBytes(json);
        }
        catch (EncoderFallbackException ex)
        {
            throw new RuleModelException(string.Empty, "The text holds a lone surrogate, which has no UTF-8 form.", ex);
        }

        return Parse(new ReadOnlyMemory<byte>(utf8));
    }

    /// <summary>Loads a rule document from UTF-8 bytes. A leading byte-order mark is skipped.</summary>
    /// <exception cref="RuleModelException">The bytes are not a valid schema v1 rule document shape.</exception>
    public static RuleDocument Parse(ReadOnlyMemory<byte> utf8Json)
    {
        if (utf8Json.Length >= 3 && utf8Json.Span[0] == 0xEF && utf8Json.Span[1] == 0xBB && utf8Json.Span[2] == 0xBF)
        {
            utf8Json = utf8Json[3..];
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8Json, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new RuleModelException(string.Empty, ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            // Raised while the parser reads a property name that holds an invalid UTF-16 escape (a lone surrogate).
            throw new RuleModelException(string.Empty, "A property name holds an invalid UTF-16 escape: " + ex.Message, ex);
        }

        return Load(document);
    }

    /// <summary>Loads a rule document, reporting a failure instead of throwing it.</summary>
    public static bool TryParse(string json, [NotNullWhen(true)] out RuleDocument? document, [NotNullWhen(false)] out RuleModelException? error)
    {
        try
        {
            document = Parse(json);
            error = null;
            return true;
        }
        catch (RuleModelException ex)
        {
            document = null;
            error = ex;
            return false;
        }
    }

    /// <summary>Writes a document as compact JSON (not canonical; see the type remarks).</summary>
    public static byte[] Serialize(RuleDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.SerializeToUtf8Bytes(document, Options);
    }

    private static RuleDocument Load(JsonDocument document)
    {
        using (document)
        {
            var root = document.RootElement;
            RejectNulls(root, string.Empty);

            try
            {
                return root.Deserialize<RuleDocument>(Options)
                       ?? throw new RuleModelException(string.Empty, "The document is empty.");
            }
            catch (JsonException ex) when (ex.InnerException is RuleModelException inner)
            {
                // A converter (the cycle) reported its own pointer; keep it.
                throw inner;
            }
            catch (JsonException ex)
            {
                throw new RuleModelException(ToPointer(ex.Path ?? PathInMessage(ex.Message)), WithoutPath(ex.Message), ex);
            }
            catch (NotSupportedException ex)
            {
                // An abstract polymorphic base without a usable discriminator (a step with no "op"). The path is only in the text.
                throw new RuleModelException(ToPointer(PathInMessage(ex.Message)), WithoutPath(ex.Message), ex);
            }
            catch (InvalidOperationException ex)
            {
                throw new RuleModelException(ToPointer(PathInMessage(ex.Message)), WithoutPath(ex.Message), ex);
            }
        }
    }

    private const string PathMarker = " Path: $";

    /// <summary>System.Text.Json appends " Path: $.a[0].b | LineNumber: n | BytePositionInLine: m." to some messages.</summary>
    private static string? PathInMessage(string message)
    {
        var start = message.IndexOf(PathMarker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += PathMarker.Length - 1;
        var end = message.IndexOf(" |", start, StringComparison.Ordinal);
        return end < 0 ? message[start..].TrimEnd('.') : message[start..end];
    }

    private static string WithoutPath(string message)
    {
        var start = message.IndexOf(PathMarker, StringComparison.Ordinal);
        return start < 0 ? message : message[..start].TrimEnd();
    }

    /// <summary>The schema has no nullable field: an explicit null is a second spelling of "absent" and is refused.</summary>
    private static void RejectNulls(JsonElement element, string pointer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                throw new RuleModelException(pointer, "null is not allowed: omit the property instead.");
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    RejectNulls(property.Value, pointer + "/" + EscapePointerToken(property.Name));
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    RejectNulls(item, pointer + "/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    index++;
                }

                break;
        }
    }

    /// <summary>Converts a System.Text.Json path ($.members[0].formula[1]) to a JSON pointer (/members/0/formula/1).</summary>
    internal static string ToPointer(string? path)
    {
        if (string.IsNullOrEmpty(path) || path == "$")
        {
            return string.Empty;
        }

        var pointer = new StringBuilder();
        var i = path.StartsWith('$') ? 1 : 0;
        while (i < path.Length)
        {
            switch (path[i])
            {
                case '.':
                    {
                        var end = i + 1;
                        while (end < path.Length && path[end] != '.' && path[end] != '[')
                        {
                            end++;
                        }

                        pointer.Append('/').Append(EscapePointerToken(path[(i + 1)..end]));
                        i = end;
                        break;
                    }

                case '[' when i + 1 < path.Length && path[i + 1] == '\'':
                    {
                        var end = path.IndexOf("']", i + 2, StringComparison.Ordinal);
                        end = end < 0 ? path.Length : end;
                        pointer.Append('/').Append(EscapePointerToken(path[(i + 2)..end]));
                        i = Math.Min(end + 2, path.Length);
                        break;
                    }

                case '[':
                    {
                        var end = path.IndexOf(']', i + 1);
                        end = end < 0 ? path.Length : end;
                        pointer.Append('/').Append(path[(i + 1)..end]);
                        i = Math.Min(end + 1, path.Length);
                        break;
                    }

                default:
                    i++;
                    break;
            }
        }

        return pointer.ToString();
    }

    internal static string EscapePointerToken(string token) => token.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowOutOfOrderMetadataProperties = true,
            AllowDuplicateProperties = false,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            NumberHandling = JsonNumberHandling.Strict,
            WriteIndented = false,
            MaxDepth = 64,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };

        options.Converters.Add(new RuleEnumConverterFactory());
        options.Converters.Add(new RuleInt32Converter());
        options.Converters.Add(new RuleInt64Converter());
        options.Converters.Add(new RuleLocalDateConverter());
        options.Converters.Add(new RuleCycleConverter());
        options.MakeReadOnly();
        return options;
    }
}

/// <summary>A rule document could not be loaded into the model. <see cref="Pointer"/> names where.</summary>
public sealed class RuleModelException : Exception
{
    public RuleModelException(string pointer, string detail, Exception? inner = null)
        : base(pointer.Length == 0 ? detail : pointer + ": " + detail, inner)
    {
        Pointer = pointer;
        Detail = detail;
    }

    /// <summary>The JSON pointer of the failing value (RFC 6901); empty for the document root or when not known.</summary>
    public string Pointer { get; }

    /// <summary>The reason, without the pointer.</summary>
    public string Detail { get; }
}
