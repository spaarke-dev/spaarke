using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Plans;

/// <summary>
/// Strict reading and writing of an outcome plan, and its canonical JSON and hash (FR-01, FR-03). System.Text.Json only.
/// </summary>
/// <remarks>
/// <para><b>Canonical.</b> <see cref="Canonical"/> is the plan written by <see cref="Serialize"/>, then canonicalised by
/// <see cref="CanonicalJson"/> (RFC 8785, task 101): the same plan gives the same bytes on every run, host and culture, whatever the
/// order the properties were written in. <see cref="Hash"/> is <see cref="ContentHash.OfCanonicalBytes"/> over those bytes. This type
/// has no hasher of its own.</para>
/// <para><b>What reading refuses</b> (each as a <see cref="PlanModelException"/> naming the JSON pointer): malformed JSON, a
/// duplicate property, an explicit <c>null</c> (omit the property instead), an unknown property, a missing required property, a
/// value of the wrong JSON type, an unknown closed-set value (case-sensitive, never an integer), and an unknown intent <c>kind</c>
/// (ADR-039). A plan that parses is then checked by <see cref="OutcomePlan.Validate"/>.</para>
/// <para><b>The reader ships first.</b> Runs keep their plans, and any build in service may read one, also after a rollback. So a new
/// diagnostic kind, intent kind, closed-set value or stored member needs a fixture (<c>tests/fixtures/rules-plans</c>), and its reader ships one
/// build before its writer. Enforced by: <c>PlanReaderBeforeWriterTests</c> (Spaarke.Rules.Tests).</para>
/// </remarks>
public static class PlanJson
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64,
        AllowDuplicateProperties = false,
    };

    /// <summary>The serializer options every plan read and write uses (read-only).</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>Loads a plan from JSON text and validates it.</summary>
    /// <exception cref="PlanModelException">The text is not a valid plan.</exception>
    public static OutcomePlan Parse(string json)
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
            throw new PlanModelException(string.Empty, "The text holds a lone surrogate, which has no UTF-8 form.", ex);
        }

        return Parse(new ReadOnlyMemory<byte>(utf8));
    }

    /// <summary>Loads a plan from UTF-8 bytes (a leading byte-order mark is skipped) and validates it.</summary>
    /// <exception cref="PlanModelException">The bytes are not a valid plan.</exception>
    public static OutcomePlan Parse(ReadOnlyMemory<byte> utf8Json)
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
            throw new PlanModelException(string.Empty, ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            // Raised while the parser reads a property name that holds an invalid UTF-16 escape (a lone surrogate).
            throw new PlanModelException(string.Empty, "A property name holds an invalid UTF-16 escape: " + ex.Message, ex);
        }

        OutcomePlan plan;
        using (document)
        {
            RejectNulls(document.RootElement, string.Empty);
            plan = Deserialize(document.RootElement);
        }

        plan.Validate();
        return plan;
    }

    /// <summary>Loads a plan, reporting a failure instead of throwing it.</summary>
    public static bool TryParse(string json, out OutcomePlan? plan, out PlanModelException? error)
    {
        try
        {
            plan = Parse(json);
            error = null;
            return true;
        }
        catch (PlanModelException ex)
        {
            plan = null;
            error = ex;
            return false;
        }
    }

    /// <summary>Writes a validated plan as compact JSON, properties in declaration order. Not canonical: see <see cref="Canonical"/>.</summary>
    /// <exception cref="PlanModelException">The plan breaks an invariant (<see cref="OutcomePlan.Validate"/>).</exception>
    public static byte[] Serialize(OutcomePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        plan.Validate();
        return JsonSerializer.SerializeToUtf8Bytes(plan, Options);
    }

    /// <summary>The canonical UTF-8 bytes of a plan: stable across runs, hosts, cultures and property order.</summary>
    /// <exception cref="PlanModelException">The plan breaks an invariant.</exception>
    /// <exception cref="CanonicalJsonException">A string in the plan holds a lone surrogate.</exception>
    public static byte[] Canonical(OutcomePlan plan) => CanonicalJson.Canonicalize(Serialize(plan));

    /// <summary>The hash of the plan's canonical bytes: <c>sha256:</c> and 64 lowercase hex digits.</summary>
    public static string Hash(OutcomePlan plan) => ContentHash.OfCanonicalBytes(Canonical(plan));

    private static OutcomePlan Deserialize(JsonElement root)
    {
        try
        {
            return root.Deserialize<OutcomePlan>(Options) ?? throw new PlanModelException(string.Empty, "The plan is empty.");
        }
        catch (JsonException ex)
        {
            throw new PlanModelException(RuleJson.ToPointer(ex.Path ?? PathInMessage(ex.Message)), WithoutPath(ex.Message), ex);
        }
        catch (NotSupportedException ex)
        {
            // An unknown "kind": the polymorphic base is abstract and the discriminator names no registered type.
            throw new PlanModelException(RuleJson.ToPointer(PathInMessage(ex.Message)), WithoutPath(ex.Message), ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new PlanModelException(RuleJson.ToPointer(PathInMessage(ex.Message)), WithoutPath(ex.Message), ex);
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

    /// <summary>The plan has no nullable field: an explicit null is a second spelling of "absent" and is refused.</summary>
    private static void RejectNulls(JsonElement element, string pointer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                throw new PlanModelException(pointer, "null is not allowed: omit the property instead.");
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    RejectNulls(property.Value, pointer + "/" + RuleJson.EscapePointerToken(property.Name));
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

        // The same strict converters the rule model uses: exact ordinal enum spelling (no integers), yyyy-MM-dd dates, plain integers.
        options.Converters.Add(new RuleEnumConverterFactory());
        options.Converters.Add(new RuleInt32Converter());
        options.Converters.Add(new RuleInt64Converter());
        options.Converters.Add(new RuleLocalDateConverter());
        options.MakeReadOnly();
        return options;
    }
}

/// <summary>A plan could not be read, or breaks an invariant. <see cref="Pointer"/> names where.</summary>
public sealed class PlanModelException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PlanModelException(string pointer, string detail, Exception? inner = null)
        : base(pointer.Length == 0 ? detail : pointer + ": " + detail, inner)
    {
        Pointer = pointer;
        Detail = detail;
    }

    /// <summary>The JSON pointer of the failing value (RFC 6901); empty for the plan root or when not known.</summary>
    public string Pointer { get; }

    /// <summary>The reason, without the pointer.</summary>
    public string Detail { get; }
}
