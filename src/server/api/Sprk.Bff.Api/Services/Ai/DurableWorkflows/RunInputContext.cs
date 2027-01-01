using System.Globalization;
using System.Text;
using System.Text.Json;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows;

/// <summary>
/// Task 061 (FR-24a; notes/task-061-design.md §4, agreed with mcp-r2 2026-12-10): the <c>sprk_playbookrun.sprk_inputcontextjson</c>
/// document. Version 1 holds the run's document ids and its arguments as references and small values only (ADR-015, ADR-052):
/// <code>{ "version": 1, "documentIds": [...], "declaredBy": "start-node", "arguments": { "matterId": { "type": "recordId",
///   "entity": "sprk_matter", "id": "…" }, "timeWindowHours": { "type": "integer", "value": 24 },
///   "focus": { "type": "text", "length": 38 } } }</code>
/// </summary>
/// <remarks>
/// <para><b>Inline</b>: a record id (entity and id), an integer, a boolean, an ISO date and a token (at most
/// <see cref="RunArgumentLimits.MaxInlineValueLength"/> characters). <b>Text is never inline</b>: a run held in memory stores its length;
/// a BFF-runner run stores a claim-check <c>ref</c> (task 063). A server-owned or reserved name is never written.</para>
/// <para><b>Version 0</b> (every row before task 061): <c>{"documentIds":[...]}</c>, no <c>version</c>. It reads as before: its
/// document ids, no arguments. No backfill. Code from before task 061 reading a v1 row still finds <c>documentIds</c> (it ignores
/// unknown members), so a rolling deploy reads both.</para>
/// <para><b>Review fields</b> (specialist-legal-agents-contracts-r2 tasks 020/021, on its branch): <c>reviewType</c>,
/// <c>reviewSide</c> and <c>reviewOperation</c> are top-level members with the names and casing that branch writes
/// (<c>JsonSerializerDefaults.Web</c>), written only when set, in v0 and v1 alike. Their reader (a <c>JsonSerializer</c> read of
/// <c>documentIds</c> and the three fields) reads a v1 row unchanged, because it ignores the members v1 adds.</para>
/// <para><b>Size</b>: at most <see cref="RunArgumentLimits.MaxArguments"/> arguments; when the document would pass
/// <see cref="RunArgumentLimits.MaxInputContextBytes"/>, the arguments are left out (<c>"argumentsOmitted": true</c>) and the document ids
/// kept. The start-time check bounds a declared run well below that, so only an undeclared run with very long names can reach it.</para>
/// <para><b>On-behalf-of scope</b> (task 063f; mcp-r2's binding, 2026-12-11): <c>onBehalfOfScope</c>, a top-level member, <c>"status"</c> or
/// <c>"full"</c>. The run record's writer stores it explicitly on every run no person started (<see cref="RunOnBehalfOfScope"/>), from the
/// server's own start-time decision; nothing a caller sends reaches it (a run argument of that name is reserved and is stored, if at all,
/// under <c>arguments</c>, never at the top level). A person's run stores none. It survives the size fallback.</para>
/// </remarks>
public static class RunInputContext
{
    /// <summary>The version this code writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Task 063f: the top-level member that carries the on-behalf-of person's read scope.</summary>
    public const string OnBehalfOfScopeMember = "onBehalfOfScope";

    /// <summary>Task 063f: the stored value of <see cref="RunOnBehalfOfScope.Status"/>.</summary>
    public const string StatusScopeValue = "status";

    /// <summary>Task 063f: the stored value of <see cref="RunOnBehalfOfScope.Full"/>. Only this exact text reads as Full.</summary>
    public const string FullScopeValue = "full";

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = false };

    /// <summary>The v1 document for a run over <paramref name="documentIds"/> with <paramref name="arguments"/>.</summary>
    /// <param name="documentIds">The run's documents.</param>
    /// <param name="arguments">The run's arguments; null for none.</param>
    /// <param name="review">contracts-r2's review keys (type, side, operation), written at the top level when set; null for none.</param>
    /// <param name="onBehalfOfScope">
    /// Task 063f: the on-behalf-of person's read scope, written as <see cref="OnBehalfOfScopeMember"/> when set; null writes nothing (a
    /// person's run). Only the run record's writer passes it, from server state.
    /// </param>
    public static string Serialize(
        IReadOnlyList<Guid> documentIds, RunArguments? arguments, StoredReviewKeys? review = null, RunOnBehalfOfScope? onBehalfOfScope = null)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        var args = arguments ?? RunArguments.None;
        var full = Write(documentIds, args, review, onBehalfOfScope, includeArguments: true);
        return Encoding.UTF8.GetByteCount(full) <= RunArgumentLimits.MaxInputContextBytes
            ? full
            : Write(documentIds, args, review, onBehalfOfScope, includeArguments: false);
    }

    /// <summary>Reads any version; blank or malformed JSON is version 0 with nothing in it (as the v0 reader answered).</summary>
    public static StoredRunInput Read(string? inputContextJson)
    {
        if (string.IsNullOrWhiteSpace(inputContextJson))
        {
            return StoredRunInput.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(inputContextJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return StoredRunInput.Empty;
            }

            var version = TryGet(root, "version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var number) ? number : 0;
            var documentIds = ReadDocumentIds(root);
            var review = ReadReview(root);
            var onBehalfOfScope = ReadOnBehalfOfScope(root);
            if (version < 1)
            {
                return new StoredRunInput(0, documentIds, null, new Dictionary<string, StoredRunArgument>(StringComparer.OrdinalIgnoreCase))
                {
                    Review = review,
                    OnBehalfOfScope = onBehalfOfScope,
                };
            }

            var declaredBy = TryGet(root, "declaredBy", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            var arguments = new Dictionary<string, StoredRunArgument>(StringComparer.OrdinalIgnoreCase);
            if (version == CurrentVersion && TryGet(root, "arguments", out var a) && a.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in a.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Object)
                    {
                        arguments[property.Name] = ReadArgument(property.Value);
                    }
                }
            }

            return new StoredRunInput(version, documentIds, declaredBy, arguments) { Review = review, OnBehalfOfScope = onBehalfOfScope };
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return StoredRunInput.Empty;
        }
    }

    /// <summary>
    /// Reads a stored document in full, or answers <see langword="null"/>: for a run that takes its arguments from its record, where "nothing
    /// readable" and "no arguments" are different answers (<see cref="Read"/> gives both as empty). In full means: an object of exactly
    /// <see cref="CurrentVersion"/>, with its document ids, and with every argument as a small value of its own stored type. Blank, malformed
    /// or another version, arguments that were left out for size, a member that is there twice, a text or a record id (the row holds no value
    /// for the one, and the other is no small value), and a value that is not of its type are not readable.
    /// </summary>
    internal static RunInputInFull? ReadInFull(string? inputContextJson)
    {
        if (string.IsNullOrWhiteSpace(inputContextJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(inputContextJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !HasDistinctMembers(root)
                || !TryGet(root, "version", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var number) || number != CurrentVersion
                || TryGet(root, "argumentsOmitted", out _)
                || !TryGet(root, "documentIds", out var ids) || ids.ValueKind != JsonValueKind.Array
                || !TryGet(root, "arguments", out var stored) || stored.ValueKind != JsonValueKind.Object || !HasDistinctMembers(stored))
            {
                return null;
            }

            var arguments = new Dictionary<string, RunArgumentValue>(StringComparer.OrdinalIgnoreCase);
            foreach (var argument in stored.EnumerateObject())
            {
                if (ReadSmallValue(argument.Value) is not { } value)
                {
                    return null;
                }

                arguments[argument.Name] = value;
            }

            return new RunInputInFull(ReadDocumentIds(root), arguments);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A stored argument whose value is on the row, as its type is written (<see cref="WriteValue"/>); otherwise null.</summary>
    private static RunArgumentValue? ReadSmallValue(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object || !HasDistinctMembers(element)
            || !TryGet(element, "type", out var type) || type.ValueKind != JsonValueKind.String
            || !TryGet(element, "value", out var value))
        {
            return null;
        }

        return (type.GetString(), value.ValueKind) switch
        {
            ("integer", JsonValueKind.Number) when value.TryGetInt32(out var number) =>
                new RunArgumentValue(RunArgumentType.Integer, number.ToString(CultureInfo.InvariantCulture)),
            ("boolean", JsonValueKind.True or JsonValueKind.False) => new RunArgumentValue(RunArgumentType.Boolean, value.GetBoolean() ? "true" : "false"),
            ("isoDateTime", JsonValueKind.String) => new RunArgumentValue(RunArgumentType.IsoDateTime, value.GetString()!),
            ("token", JsonValueKind.String) => new RunArgumentValue(RunArgumentType.Token, value.GetString()!),
            _ => null,
        };
    }

    private static bool HasDistinctMembers(JsonElement element)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return element.EnumerateObject().All(member => names.Add(member.Name));
    }

    /// <summary>
    /// <paramref name="inputContextJson"/> with its <see cref="OnBehalfOfScopeMember"/> changed from <see cref="FullScopeValue"/> to
    /// <see cref="StatusScopeValue"/> and every other character as it is, or <see langword="null"/> when there is nothing to change: the
    /// scope is not full, or the text is not readable (which reads as status). It only lowers.
    /// </summary>
    internal static string? LowerScopeToStatus(string? inputContextJson)
    {
        if (Read(inputContextJson).OnBehalfOfScope != RunOnBehalfOfScope.Full)
        {
            return null;
        }

        var json = Encoding.UTF8.GetBytes(inputContextJson!);
        var reader = new Utf8JsonReader(json);
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            // The member the reader above answered from: the first one with this name, at the top level.
            var isScope = string.Equals(reader.GetString(), OnBehalfOfScopeMember, StringComparison.OrdinalIgnoreCase);
            reader.Read();
            if (isScope)
            {
                return $"{Encoding.UTF8.GetString(json.AsSpan(0, (int)reader.TokenStartIndex))}\"{StatusScopeValue}\""
                    + Encoding.UTF8.GetString(json.AsSpan((int)reader.BytesConsumed));
            }

            reader.Skip();
        }

        return null;
    }

    private static string Write(
        IReadOnlyList<Guid> documentIds, RunArguments args, StoredReviewKeys? review, RunOnBehalfOfScope? onBehalfOfScope, bool includeArguments)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", CurrentVersion);
            writer.WriteStartArray("documentIds");
            foreach (var id in documentIds)
            {
                writer.WriteStringValue(id.ToString("D"));
            }

            writer.WriteEndArray();
            if (review?.ReviewType is { } reviewType)
            {
                writer.WriteString("reviewType", reviewType);
            }

            if (review?.ReviewSide is { } reviewSide)
            {
                writer.WriteString("reviewSide", reviewSide);
            }

            if (review?.ReviewOperation is { } reviewOperation)
            {
                writer.WriteString("reviewOperation", reviewOperation);
            }

            writer.WriteString("declaredBy", args.DeclaredBy);
            if (includeArguments)
            {
                writer.WriteStartObject("arguments");
                foreach (var (name, value) in StoredValues(args).Take(RunArgumentLimits.MaxArguments))
                {
                    writer.WriteStartObject(name);
                    WriteValue(writer, value);
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }
            else
            {
                writer.WriteBoolean("argumentsOmitted", true);
            }

            if (onBehalfOfScope is { } scope)
            {
                writer.WriteString(OnBehalfOfScopeMember, scope == RunOnBehalfOfScope.Full ? FullScopeValue : StatusScopeValue);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// The values to store, by name in ordinal order: the typed values of a validated run; otherwise the caller's map typed by the global
    /// allow-list (a record key with a GUID is a record id, a typed key that parses is its type, everything else is text). A reserved or
    /// over-long name is never stored.
    /// </summary>
    private static IEnumerable<(string Name, RunArgumentValue Value)> StoredValues(RunArguments args)
    {
        if (args.IsTyped)
        {
            return args.Values
                .Where(v => Storable(v.Key))
                .OrderBy(v => v.Key, StringComparer.Ordinal)
                .Select(v => (v.Key, v.Value));
        }

        return (args.StringMap ?? new Dictionary<string, string>())
            .Select(p => (Name: p.Key?.Trim() ?? string.Empty, Value: p.Value?.Trim() ?? string.Empty))
            .Where(p => Storable(p.Name))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => (p.Name, ByPolicy(p.Name, p.Value)));
    }

    private static bool Storable(string name) =>
        name.Length is > 0 and <= RunArgumentLimits.MaxNameLength && !RunArgumentNames.IsReserved(name);

    private static RunArgumentValue ByPolicy(string name, string value)
    {
        if (PlaybookParameterPolicy.RecordIdentityParameters.TryGetValue(name, out var entity)
            && Guid.TryParse(value, out var id) && id != Guid.Empty)
        {
            return new RunArgumentValue(RunArgumentType.RecordId, value, entity);
        }

        if (PlaybookParameterPolicy.TypedParameters.TryGetValue(name, out var typed) && PlaybookParameterPolicy.IsValidTypedValue(typed, value))
        {
            return new RunArgumentValue(
                typed.Type == PlaybookParameterPolicy.ParameterValueType.Integer ? RunArgumentType.Integer : RunArgumentType.IsoDateTime, value);
        }

        return new RunArgumentValue(RunArgumentType.Text, value);
    }

    private static void WriteValue(Utf8JsonWriter writer, RunArgumentValue value)
    {
        switch (value.Type)
        {
            case RunArgumentType.RecordId when Guid.TryParse(value.Value, out var id):
                writer.WriteString("type", "recordId");
                writer.WriteString("entity", value.EntityLogicalName);
                writer.WriteString("id", id.ToString("D"));
                return;
            case RunArgumentType.Integer when int.TryParse(value.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number):
                writer.WriteString("type", "integer");
                writer.WriteNumber("value", number);
                return;
            case RunArgumentType.Boolean when bool.TryParse(value.Value, out var flag):
                writer.WriteString("type", "boolean");
                writer.WriteBoolean("value", flag);
                return;
            case RunArgumentType.IsoDateTime when value.Value.Length <= RunArgumentLimits.MaxInlineValueLength:
                writer.WriteString("type", "isoDateTime");
                writer.WriteString("value", value.Value);
                return;
            case RunArgumentType.Token when value.Value.Length <= RunArgumentLimits.MaxInlineValueLength:
                writer.WriteString("type", "token");
                writer.WriteString("value", value.Value);
                return;
            default:
                // Text, or anything that is not a small value of its type: its length only (ADR-015: no content on the run row).
                writer.WriteString("type", "text");
                writer.WriteNumber("length", value.Value.Length);
                return;
        }
    }

    private static Guid[] ReadDocumentIds(JsonElement root)
    {
        if (!TryGet(root, "documentIds", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        // As the v0 reader: one id that is not a GUID makes the whole list unreadable (it answered an empty list).
        var ids = new List<Guid>();
        foreach (var item in array.EnumerateArray())
        {
            ids.Add(item.GetGuid());
        }

        return [.. ids];
    }

    private static StoredReviewKeys? ReadReview(JsonElement root)
    {
        string? Text(string member) => TryGet(root, member, out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;

        var keys = new StoredReviewKeys(Text("reviewType"), Text("reviewSide"), Text("reviewOperation"));
        return keys is { ReviewType: null, ReviewSide: null, ReviewOperation: null } ? null : keys;
    }

    /// <summary>
    /// Task 063f: the stored scope, or <see langword="null"/> when the member is missing or is anything but the exact text
    /// <see cref="StatusScopeValue"/> or <see cref="FullScopeValue"/> (its reader treats null as Status: fail closed).
    /// </summary>
    private static RunOnBehalfOfScope? ReadOnBehalfOfScope(JsonElement root)
    {
        if (!TryGet(root, OnBehalfOfScopeMember, out var member) || member.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return member.GetString() switch
        {
            FullScopeValue => RunOnBehalfOfScope.Full,
            StatusScopeValue => RunOnBehalfOfScope.Status,
            _ => null,
        };
    }

    private static StoredRunArgument ReadArgument(JsonElement element)
    {
        string? Text(string member) => TryGet(element, member, out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;

        var value = TryGet(element, "value", out var raw) ? raw.ValueKind switch
        {
            JsonValueKind.String => raw.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => raw.GetRawText(),
            _ => null,
        } : null;
        var length = TryGet(element, "length", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) ? n : (int?)null;

        return new StoredRunArgument(Text("type") ?? "text", Text("entity"), Text("id"), value, length, Text("ref"));
    }

    // JsonSerializerDefaults.Web read the v0 member case-insensitively; this reader does the same.
    private static bool TryGet(JsonElement element, string member, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, member, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}

/// <summary>A read <c>sprk_inputcontextjson</c> document: identifiers and small values only (never shown to a model).</summary>
/// <param name="Version">0 for a row from before task 061; 1 now.</param>
/// <param name="DocumentIds">The run's documents.</param>
/// <param name="DeclaredBy">Where the run's argument declaration came from (v1).</param>
/// <param name="Arguments">The stored arguments by name (v1; empty for v0).</param>
public sealed record StoredRunInput(
    int Version, Guid[] DocumentIds, string? DeclaredBy, IReadOnlyDictionary<string, StoredRunArgument> Arguments)
{
    /// <summary>contracts-r2's review keys (top-level members), in v0 and v1 alike; null when the run has none.</summary>
    public StoredReviewKeys? Review { get; init; }

    /// <summary>
    /// Task 063f: the stored <c>onBehalfOfScope</c>, exactly as written; <see langword="null"/> when it is missing or unreadable. Only a run
    /// no person started has one, and only there does it count (<c>PlaybookRunRecordStore</c> reads null as Status).
    /// </summary>
    public RunOnBehalfOfScope? OnBehalfOfScope { get; init; }

    /// <summary>Nothing readable (blank or malformed), as the v0 reader answered.</summary>
    public static StoredRunInput Empty { get; } =
        new(0, [], null, new Dictionary<string, StoredRunArgument>(StringComparer.OrdinalIgnoreCase));
}

/// <summary>A <c>sprk_inputcontextjson</c> document that was read in full (<see cref="RunInputContext.ReadInFull"/>).</summary>
/// <param name="DocumentIds">The run's documents, in the order they are stored.</param>
/// <param name="Arguments">Every stored argument by name, with its value and its stored type.</param>
internal sealed record RunInputInFull(IReadOnlyList<Guid> DocumentIds, IReadOnlyDictionary<string, RunArgumentValue> Arguments);

/// <summary>One stored argument: its type and either its small value, its record reference, or its length or claim-check reference.</summary>
public sealed record StoredRunArgument(string Type, string? Entity, string? Id, string? Value, int? Length, string? Ref);

/// <summary>
/// The review keys contracts-r2 records on a review run's input context (keys, not content): the agreement type, the side and the
/// operation (<c>markup</c> for a redline). Kept at the top level of <c>sprk_inputcontextjson</c> with their current names in every version.
/// </summary>
public sealed record StoredReviewKeys(string? ReviewType, string? ReviewSide, string? ReviewOperation);

/// <summary>
/// Task 063f (uac-r2 and mcp-r2 bindings, 2026-12-11): how far the person a run no person started acts on behalf of
/// (<c>sprk_onbehalfofuser</c>) may read it. Decided once, at the start, by <c>RunOnBehalfOfResolver</c>, and stored as
/// <c>onBehalfOfScope</c> in <c>sprk_inputcontextjson</c> v1. The default is <see cref="Status"/>: anything unknown fails closed.
/// </summary>
public enum RunOnBehalfOfScope
{
    /// <summary>The run's status only (the subject-reader fields): no detail, no results, no free-text error.</summary>
    Status = 0,

    /// <summary>Everything a starter reads (never cancel): the person could read the run's subject record and every subject document.</summary>
    Full = 1,
}
