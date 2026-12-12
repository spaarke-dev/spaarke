using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication.Engine;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// The value of THE retry marker <see cref="EmailDocumentFilingMirror.PendingMarkerColumn"/> on <c>sprk_communication</c>
/// (spaarkeai-word-add-in-r1 task 154; Multiline Text, <see cref="MaxLength"/> characters): a small JSON object the mirror writes
/// and task 158's pass reads.
/// <code>{"since":"2026-12-06T10:00:00.0000000Z","prior":[["sprk_matter","&lt;guid&gt;"],...],"pending":["&lt;documentGuid&gt;",...]}</code>
/// <c>since</c> is when the marker was set (UTC); <c>prior</c> is the records C was filed to BEFORE the move (table, id; the
/// union over every move since the marker was first set — what an email document must be filed within to follow C, uac-r2 gate
/// F1); <c>pending</c> is the ids of the email documents that follow C still to be moved, or the literal string <c>"overflow"</c> when they cannot
/// all be listed (more than <see cref="EmailDocumentFilingMirror.MaxEmailDocuments"/>, or the value would not fit): an overflow
/// marker is VALID and means "the set is unknown", so a reader treats it as unfinished and moves nothing.
/// </summary>
/// <remarks>
/// <para><b>Never truncated.</b> <see cref="Serialize"/> returns a value that fits <see cref="MaxLength"/> or no value: a value
/// that would not fit becomes the capped overflow marker, on a first set and over an existing marker alike (uac-r2 gate K-b: a
/// longer pending set is never dropped in favour of the old, shorter list). The mirror writes it conditionally on C's row
/// version, merging with a marker written meanwhile (gate F-4).</para>
/// <para>The gate (<see cref="CommunicationOpenThreadGate"/>) reads only "null or not": any value, valid or not, hides the
/// communication's documents from an external caller.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — nothing serializes this value; the marker was a DateTime.
/// (2) Extension — a DateTime cannot say which documents are pending (part 2's pass must move only those), and a second column
/// would need its own field security and schema script. (3) Cost of doing nothing — task 158's pass would re-read every email
/// document of C and could not tell a document C's filing moved away from from one that was always elsewhere.</para>
/// </remarks>
internal static class EmailDocumentFilingPendingMarker
{
    /// <summary>
    /// The column's MaxLength (SpaarkeMaster <c>Entity.xml</c>, <c>scripts/Set-DocumentFilingMarkerSchema.ps1</c>). Derived as
    /// 2 × (documents × 39 + pairs × 63 + 64): 500 documents (<see cref="EmailDocumentFilingMirror.MaxEmailDocuments"/>) × 39
    /// (a quoted GUID of 36 characters plus its comma) = 19,500; 20 pairs (the 12 filing columns of
    /// <see cref="RegardingFieldMap.All"/> plus the 8 <c>sprk_related*</c> columns of <c>EmailDocumentFilingMap</c>) × 63 (the longest
    /// pair, <c>["sprk_servicerequest","&lt;guid&gt;"],</c>: 2 + 19 + 3 + 36 + 2 + 1) = 1,260; 64 for the braces, the keys and
    /// <c>since</c>; sum 20,824; doubled 41,648; rounded up to a multiple of 1,000: 42,000. A test recomputes it from the code.
    /// </summary>
    internal const int MaxLength = 42000;

    /// <summary>The literal <c>pending</c> value that says the pending documents cannot all be listed.</summary>
    internal const string OverflowLiteral = "overflow";

    private const string SinceKey = "since";
    private const string PriorKey = "prior";
    private const string PendingKey = "pending";
    private const string CreatedKey = "created";

    /// <summary>The most characters a create entry's binding may hold (<see cref="EmailDocumentFilingMirror.CreateFiling.BindingOf"/>
    /// writes 16).</summary>
    internal const int MaxBindingLength = 64;

    /// <summary>Whether a marker value is absent, valid or invalid.</summary>
    internal enum MarkerState
    {
        /// <summary>Null or white space: no marker.</summary>
        Absent,

        /// <summary>A well-formed marker (<see cref="ParsedMarker.Overflow"/> says whether its pending set is unknown).</summary>
        Valid,

        /// <summary>A value that is not a marker this type writes: bad JSON, a missing field, a table that is not one of
        /// <see cref="RegardingFieldMap.All"/>'s, a bad GUID or time, or longer than <see cref="MaxLength"/>.</summary>
        Invalid,
    }

    /// <summary>What <see cref="Parse"/> read. <see cref="Since"/>, <see cref="Prior"/> and <see cref="Pending"/> are meaningful
    /// only when <see cref="State"/> is <see cref="MarkerState.Valid"/>.</summary>
    internal sealed record ParsedMarker(
        MarkerState State, DateTime Since, IReadOnlyList<EntityReference> Prior, IReadOnlyList<Guid> Pending, bool Overflow)
    {
        /// <summary>
        /// Task 158 round 4a (uac-r2 Q1 option A): the "unfiled at create" entries — document id → the binding of C's filing when
        /// the document was created unfiled (<see cref="EmailDocumentFilingMirror.CreateFiling"/> alone writes them). Empty when
        /// the marker carries none (every marker written before round 4a).
        /// </summary>
        internal IReadOnlyDictionary<Guid, string> Created { get; init; } = EmptyCreated;

        internal static ParsedMarker Absent { get; } = new(MarkerState.Absent, default, [], [], false);

        internal static ParsedMarker Invalid { get; } = new(MarkerState.Invalid, default, [], [], false);
    }

    /// <summary>How <see cref="Serialize"/> answered.</summary>
    internal enum SerializeOutcome
    {
        /// <summary>The marker as asked for; <see cref="SerializeResult.Value"/> is set.</summary>
        Written,

        /// <summary>The pending set was not known, did not fit, or exceeded
        /// <see cref="EmailDocumentFilingMirror.MaxEmailDocuments"/>: <see cref="SerializeResult.Value"/> is the capped overflow
        /// marker, <c>pending:"overflow"</c> (whether or not a marker is already held).</summary>
        CappedOverflow,

        /// <summary>Nothing may be written: the input is not a marker this type can write (an unknown table, an empty id), or even
        /// the capped overflow marker does not fit.</summary>
        Refused,
    }

    /// <summary>The value to write (<see langword="null"/> when <see cref="Outcome"/> is <see cref="SerializeOutcome.Refused"/>).</summary>
    internal sealed record SerializeResult(SerializeOutcome Outcome, string? Value);

    /// <summary>No "unfiled at create" entries.</summary>
    internal static readonly IReadOnlyDictionary<Guid, string> EmptyCreated = new Dictionary<Guid, string>();

    /// <summary>Reads a marker value. Never throws.</summary>
    internal static ParsedMarker Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return ParsedMarker.Absent;
        if (raw.Length > MaxLength)
            return ParsedMarker.Invalid;

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty(SinceKey, out var sinceElement) || sinceElement.ValueKind != JsonValueKind.String
                || !root.TryGetProperty(PriorKey, out var priorElement) || priorElement.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty(PendingKey, out var pendingElement))
            {
                return ParsedMarker.Invalid;
            }

            if (!DateTimeOffset.TryParse(sinceElement.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var since))
            {
                return ParsedMarker.Invalid;
            }

            var prior = new List<EntityReference>();
            foreach (var pair in priorElement.EnumerateArray())
            {
                if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() != 2)
                    return ParsedMarker.Invalid;

                var table = pair[0];
                var id = pair[1];
                if (table.ValueKind != JsonValueKind.String || id.ValueKind != JsonValueKind.String
                    || CanonicalTable(table.GetString()) is not { } canonical
                    || !Guid.TryParse(id.GetString(), out var guid) || guid == Guid.Empty)
                {
                    return ParsedMarker.Invalid;
                }

                prior.Add(new EntityReference(canonical, guid));
            }

            if (pendingElement.ValueKind == JsonValueKind.String)
            {
                // An overflow marker carries no create entries (Render writes none); one that does is not a marker this type writes.
                return string.Equals(pendingElement.GetString(), OverflowLiteral, StringComparison.Ordinal)
                       && !root.TryGetProperty(CreatedKey, out _)
                    ? new ParsedMarker(MarkerState.Valid, since.UtcDateTime, prior, [], Overflow: true)
                    : ParsedMarker.Invalid;
            }

            if (pendingElement.ValueKind != JsonValueKind.Array || pendingElement.GetArrayLength() > EmailDocumentFilingMirror.MaxEmailDocuments)
                return ParsedMarker.Invalid;

            var pending = new List<Guid>();
            foreach (var item in pendingElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var guid) || guid == Guid.Empty)
                    return ParsedMarker.Invalid;

                pending.Add(guid);
            }

            if (ParseCreated(root) is not { } created)
                return ParsedMarker.Invalid;

            return new ParsedMarker(MarkerState.Valid, since.UtcDateTime, prior, pending, Overflow: false) { Created = created };
        }
        catch (JsonException)
        {
            return ParsedMarker.Invalid;
        }
    }

    /// <summary>
    /// Writes a marker, never truncating. When <paramref name="pending"/> holds more than
    /// <see cref="EmailDocumentFilingMirror.MaxEmailDocuments"/> distinct ids, or the value would pass <see cref="MaxLength"/>, the
    /// answer is the capped overflow marker (<see cref="SerializeOutcome.CappedOverflow"/>), whether or not C holds a marker now
    /// (uac-r2 gate K-b). <paramref name="pending"/> <see langword="null"/> says the set could not be read (the same as one that
    /// does not fit).
    /// </summary>
    internal static SerializeResult Serialize(
        DateTime since, IEnumerable<EntityReference> prior, IEnumerable<Guid>? pending,
        IReadOnlyDictionary<Guid, string>? created = null) =>
        Serialize(since, prior, pending, MaxLength, created);

    /// <summary><see cref="Serialize(DateTime, IEnumerable{EntityReference}, IEnumerable{Guid}?)"/> with the length bound given (a
    /// test drives the over-length path with a small one; the 500-document bound is always met by <see cref="MaxLength"/>).</summary>
    /// <remarks>Task 158 round 4a: <paramref name="created"/> (the "unfiled at create" entries) is written only on a listed
    /// marker; the capped overflow marker carries none (a reader of an overflow marker moves nothing anyway).</remarks>
    internal static SerializeResult Serialize(
        DateTime since, IEnumerable<EntityReference> prior, IEnumerable<Guid>? pending, int maxLength,
        IReadOnlyDictionary<Guid, string>? created = null)
    {
        ArgumentNullException.ThrowIfNull(prior);

        var pairs = new List<(string Table, Guid Id)>();
        foreach (var record in prior)
        {
            if (record is null || record.Id == Guid.Empty || CanonicalTable(record.LogicalName) is not { } table)
                return new SerializeResult(SerializeOutcome.Refused, null);

            if (!pairs.Contains((table, record.Id)))
                pairs.Add((table, record.Id));
        }

        var ids = pending?.Distinct().ToList();
        if (ids is not null && ids.Contains(Guid.Empty))
            return new SerializeResult(SerializeOutcome.Refused, null);

        var entries = (created ?? EmptyCreated).OrderBy(e => e.Key).ToList();
        if (entries.Any(e => e.Key == Guid.Empty || !IsBinding(e.Value)))
            return new SerializeResult(SerializeOutcome.Refused, null);

        var utc = since.Kind == DateTimeKind.Local ? since.ToUniversalTime() : DateTime.SpecifyKind(since, DateTimeKind.Utc);
        if (ids is not null && ids.Count <= EmailDocumentFilingMirror.MaxEmailDocuments
            && entries.Count <= EmailDocumentFilingMirror.MaxEmailDocuments
            && Render(utc, pairs, ids, overflow: false, entries) is { } listed && listed.Length <= maxLength)
        {
            return new SerializeResult(SerializeOutcome.Written, listed);
        }

        return Render(utc, pairs, [], overflow: true, []) is { } capped && capped.Length <= maxLength
            ? new SerializeResult(SerializeOutcome.CappedOverflow, capped)
            : new SerializeResult(SerializeOutcome.Refused, null);
    }

    private static string Render(
        DateTime utc, IReadOnlyList<(string Table, Guid Id)> pairs, IReadOnlyList<Guid> ids, bool overflow,
        IReadOnlyList<KeyValuePair<Guid, string>> created)
    {
        var builder = new StringBuilder(256 + ids.Count * 39);
        builder.Append("{\"").Append(SinceKey).Append("\":\"").Append(utc.ToString("O", CultureInfo.InvariantCulture)).Append("\",\"")
            .Append(PriorKey).Append("\":[");
        for (var i = 0; i < pairs.Count; i++)
        {
            builder.Append(i == 0 ? string.Empty : ",").Append("[\"").Append(pairs[i].Table).Append("\",\"")
                .Append(pairs[i].Id.ToString("D")).Append("\"]");
        }

        builder.Append("],\"").Append(PendingKey).Append("\":");
        if (overflow)
        {
            builder.Append('"').Append(OverflowLiteral).Append('"');
        }
        else
        {
            builder.Append('[');
            for (var i = 0; i < ids.Count; i++)
                builder.Append(i == 0 ? string.Empty : ",").Append('"').Append(ids[i].ToString("D")).Append('"');
            builder.Append(']');
        }

        // Task 158 round 4a: written only when there is an entry, so every marker without one reads exactly as before.
        if (created.Count > 0)
        {
            builder.Append(",\"").Append(CreatedKey).Append("\":[");
            for (var i = 0; i < created.Count; i++)
            {
                builder.Append(i == 0 ? string.Empty : ",").Append("[\"").Append(created[i].Key.ToString("D")).Append("\",\"")
                    .Append(created[i].Value).Append("\"]");
            }

            builder.Append(']');
        }

        return builder.Append('}').ToString();
    }

    /// <summary>
    /// Task 158 round 4a: the optional <c>created</c> entries of a listed marker (<c>[["&lt;documentGuid&gt;","&lt;binding&gt;"],...]</c>);
    /// an empty map when the key is absent, <see langword="null"/> when it is malformed (the marker is then invalid).
    /// </summary>
    private static IReadOnlyDictionary<Guid, string>? ParseCreated(JsonElement root)
    {
        if (!root.TryGetProperty(CreatedKey, out var element))
            return EmptyCreated;
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > EmailDocumentFilingMirror.MaxEmailDocuments)
            return null;

        var created = new Dictionary<Guid, string>();
        foreach (var entry in element.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() != 2
                || entry[0].ValueKind != JsonValueKind.String || entry[1].ValueKind != JsonValueKind.String
                || !Guid.TryParse(entry[0].GetString(), out var id) || id == Guid.Empty
                || entry[1].GetString() is not { } binding || !IsBinding(binding)
                || !created.TryAdd(id, binding))
            {
                return null;
            }
        }

        return created;
    }

    /// <summary>A binding is 1 to <see cref="MaxBindingLength"/> lower-case hex characters.</summary>
    private static bool IsBinding(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= MaxBindingLength && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>The table's name as <see cref="RegardingFieldMap.All"/> spells it; <see langword="null"/> when it is not one.</summary>
    private static string? CanonicalTable(string? table) =>
        RegardingFieldMap.All
            .Select(m => m.EntityLogicalName)
            .FirstOrDefault(name => string.Equals(name, table?.Trim(), StringComparison.OrdinalIgnoreCase));
}
