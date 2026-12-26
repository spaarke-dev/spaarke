using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Spaarke.Rules.Canonical;

namespace Spaarke.Rules.Plans;

/// <summary>
/// The seal of one engine event (spaarke-rules-engine-r1 task 405h): the SHA-256 of the canonical JSON of the event's own id and its stamps, written
/// <c>v1:sha256:</c> and 64 lowercase hex digits (74 characters). The host stores it in the event's create, and recomputes it wherever it relies on a
/// stamp.
/// </summary>
/// <remarks>
/// <para><b>Every field, always.</b> The hashed object has exactly the 17 fields of <see cref="EventSealValues"/> and <see cref="Scheme"/>; one with no
/// value is JSON <c>null</c>, never left out, so a value and the field beside it cannot be told as one another. An empty text is no value.</para>
/// <para><b>As stored.</b> Text is taken exactly as written (ordinal, no trimming, no case folding), an id in lower case with dashes, a date as its
/// calendar day.</para>
/// <para><b>One hasher.</b> <see cref="ContentHash.OfCanonicalBytes"/> over <see cref="CanonicalJson"/> bytes, as <see cref="IntentId"/>. The seal is
/// not a secret and uses no key: only who can read and write the column where it is stored protects it.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="IntentId"/>, the same hash over five values. (2) Extension: it
/// takes no empty value and its result is a stored claim, so its input cannot grow. (3) Cost of doing nothing: the host cannot show that a stored
/// event still carries the stamps the engine gave it.</para>
/// </remarks>
public static class EventSeal
{
    /// <summary>The hashing scheme, part of the hashed text, so a later scheme cannot collide with this one.</summary>
    public const string Scheme = "spaarke.rules.event-seal/1";

    /// <summary>What a stored seal of this scheme starts with. A seal with any other start is not one this code can check.</summary>
    public const string Version = "v1:";

    /// <summary>The length of every seal of this scheme.</summary>
    public const int Length = 74;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The seal of <paramref name="values"/>.</summary>
    /// <exception cref="ArgumentException">The event has no id, or a text holds a lone surrogate.</exception>
    public static string Compute(EventSealValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.EventId == Guid.Empty)
            throw new ArgumentException("A seal covers the event's own id: it is required.", nameof(values));

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("scheme", Scheme);
            WriteId(writer, "id", values.EventId);
            if (values.Source is { } source)
                writer.WriteNumber("source", source);
            else
                writer.WriteNull("source");
            WriteText(writer, "intentKey", values.IntentKey);
            WriteText(writer, "ruleKey", values.RuleKey);
            WriteText(writer, "ruleVersion", values.RuleVersion);
            WriteText(writer, "releaseId", values.ReleaseId);
            WriteText(writer, "contentHash", values.ContentHash);
            WriteId(writer, "engineRight", values.EngineRight);
            WriteId(writer, "sourceAction", values.SourceAction);
            WriteText(writer, "memberKey", values.MemberKey);
            WriteText(writer, "blockId", values.BlockId);
            WriteText(writer, "closureGroup", values.ClosureGroup);
            WriteText(writer, "typeCode", values.TypeCode);
            WriteText(writer, "baseDate", values.BaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            WriteId(writer, "regardingRight", values.RegardingRight);
            WriteText(writer, "officeTimeZone", values.OfficeTimeZone);
            writer.WriteEndObject();
        }

        return Version + ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(buffer.WrittenMemory));
    }

    private static void WriteId(Utf8JsonWriter writer, string name, Guid? id) =>
        WriteText(writer, name, id is { } value && value != Guid.Empty ? value.ToString("D", CultureInfo.InvariantCulture) : null);

    private static void WriteText(Utf8JsonWriter writer, string name, string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            writer.WriteNull(name);
            return;
        }

        // Utf8JsonWriter would quietly write U+FFFD for a lone surrogate, so two different texts would share a seal.
        try
        {
            StrictUtf8.GetByteCount(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new ArgumentException("The text holds a lone surrogate, which has no UTF-8 form, so no stable seal.", name, ex);
        }

        writer.WriteString(name, text);
    }
}

/// <summary>
/// The sealed values of one event, as stored: its id, its origin and the engine's stamps (<see cref="EventSeal"/>). Null is no value. Every member is
/// required, so a caller that builds one names each of them.
/// </summary>
public sealed record EventSealValues
{
    /// <summary>The event's own id, so a seal holds for one row only.</summary>
    public required Guid EventId { get; init; }

    /// <summary>The origin's option number.</summary>
    public required int? Source { get; init; }

    public required string? IntentKey { get; init; }

    public required string? RuleKey { get; init; }

    /// <summary>The rule version as the stored text.</summary>
    public required string? RuleVersion { get; init; }

    public required string? ReleaseId { get; init; }

    public required string? ContentHash { get; init; }

    /// <summary>The right the engine row is about.</summary>
    public required Guid? EngineRight { get; init; }

    public required Guid? SourceAction { get; init; }

    public required string? MemberKey { get; init; }

    public required string? BlockId { get; init; }

    public required string? ClosureGroup { get; init; }

    public required string? TypeCode { get; init; }

    /// <summary>The base date's stored calendar day.</summary>
    public required DateOnly? BaseDate { get; init; }

    /// <summary>The right a person filed the event under. The engine never writes it on its own rows, so theirs are sealed with none.</summary>
    public required Guid? RegardingRight { get; init; }

    public required string? OfficeTimeZone { get; init; }
}
