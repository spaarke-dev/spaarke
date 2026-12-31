using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

/// <summary>
/// The provenance of one field on a row: who wrote the value, its hash (never the value: ADR-015 keeps values out of stamps), the run and
/// the time. An accepted held change is a <see cref="FieldValueSource.Human"/> entry with <see cref="Override"/> set.
/// </summary>
internal sealed record FieldProvenanceEntry
{
    /// <summary>Who wrote the value (<see cref="FieldValueSource"/> name).</summary>
    public required string Source { get; init; }

    /// <summary><c>sha256:</c> and the lower-case hex hash of the value's canonical text (<see cref="FieldProvenance.Canonical"/>).</summary>
    public required string Hash { get; init; }

    /// <summary>The run (or, for an acceptance, the held change) that wrote it.</summary>
    public string? Run { get; init; }

    /// <summary>When it was written (UTC, round-trip format).</summary>
    public string? At { get; init; }

    /// <summary>A person accepted a held change over the engine's or a feed's proposal (FR-17, "records the override").</summary>
    public bool Override { get; init; }

    /// <summary>The held change accepted (its event id).</summary>
    public string? HeldChange { get; init; }

    /// <summary>The person who accepted it (system user id).</summary>
    public string? AcceptedBy { get; init; }

    /// <summary>
    /// Task 409a (D1): the person (system user id) who closed the Task, on the <c>sprk_completionoutcome</c> entry. There is no closed-by
    /// column; this is where the closer is recorded.
    /// </summary>
    public string? ClosedBy { get; init; }

    /// <summary>
    /// Task 409a (uac-r2 pass 2 F1): the close's date (<c>yyyy-MM-dd</c>), on the <c>sprk_completionoutcome</c> entry, for every outcome. A repeat
    /// close records the completion under this date, never the retry's (Completed also has <c>sprk_completeddate</c>; the other outcomes have only this).
    /// </summary>
    public string? ClosedOn { get; init; }

    /// <summary>
    /// Task 405ap: the moment (UTC, to the second) of the decision that a Task created closed records, on the <c>sprk_completionoutcome</c> entry of a do-not-pay record. It tells which
    /// decision about the period the record is of (<see cref="FieldProvenance.DecidedOnOf"/>). Written once, in the record's create.
    /// </summary>
    /// <remarks>
    /// Component justification (CLAUDE.md section 11). (1) Existing: <see cref="ClosedOn"/>, the day alone. (2) Extension: two decisions of one day have the same day, and a repeat close reads the
    /// day, so it cannot hold a moment too. (3) Cost of doing nothing: the record of an earlier decision would be taken for the record of a later one.
    /// </remarks>
    public string? DecidedOn { get; init; }

    /// <summary>
    /// Task 408b-2: the server-made id of a close that left out Tasks, on the <c>sprk_completionoutcome</c> entry of the Task that was closed. Written in the close's own transaction, together
    /// with the close record that has the same id; a close without a list has none. Read by <see cref="FieldProvenance.CloseIdOf"/>.
    /// </summary>
    /// <remarks>
    /// Component justification (CLAUDE.md section 11). (1) Existing: <see cref="ClosedBy"/> and <see cref="ClosedOn"/>, the person and the day. (2) Extension: two closes of one Task on one day
    /// by one person have both the same, so they cannot tell the closes apart. (3) Cost of doing nothing: what was left out at one close would be used for another.
    /// </remarks>
    public string? CloseId { get; init; }

    /// <summary>
    /// Task 409b: the person (system user id) who confirmed a held item, on the <c>sprk_confirmationstate</c> entry. There is no confirmed-by
    /// column; this is where the confirmer is recorded.
    /// </summary>
    public string? ConfirmedBy { get; init; }

    /// <summary>
    /// Task 405h (uac-r2, 2026-12-23): the source Action's id, on the <c>sprk_sourceaction</c> entry of a completion Action, or of an Action that records that
    /// a Task's date has passed (task 405af). Written once, in the Action's create, from the value of the link itself (<see
    /// cref="EngineEventCreate.KeepsSourceActionId"/>); no later write adds, changes or repairs it. Only a candidate id, read by
    /// <see cref="FieldProvenance.SourceActionIdOf"/> for <see cref="SourceDeletedAction"/>; it names no person and no value.
    /// </summary>
    public string? SourceAction { get; init; }

    /// <summary>Members this version does not know. A write of another entry keeps them as they are.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }

    /// <summary>An entry for <paramref name="value"/> written now by <paramref name="source"/> in <paramref name="run"/>.</summary>
    internal static FieldProvenanceEntry For(FieldValueSource source, object value, Guid run) => new()
    {
        Source = source.ToString(),
        Hash = FieldProvenance.Hash(FieldProvenance.Canonical(value)!),
        Run = run.ToString("D"),
        At = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
    };
}

/// <summary>What the stored provenance says about a field's current value.</summary>
internal enum StoredProvenanceKind
{
    /// <summary>The field is empty: there is no value to protect.</summary>
    Empty,

    /// <summary>No entry for the field, or the column cannot be read (absent, malformed, an unknown source): who wrote it is not known.</summary>
    Unknown,

    /// <summary>An entry exists but the value changed since (its hash differs): someone wrote it outside the engine route, so it is manual.</summary>
    Stale,

    /// <summary>The entry matches the current value: <see cref="StoredProvenance.Source"/> wrote it.</summary>
    Known,
}

/// <summary>The stored provenance of a field's current value.</summary>
internal sealed record StoredProvenance(StoredProvenanceKind Kind, FieldValueSource? Source = null)
{
    /// <summary>The source the trust order compares: a stale entry is a person's (manual) value; unknown and empty have none.</summary>
    internal FieldValueSource? EffectiveSource => Kind switch
    {
        StoredProvenanceKind.Known => Source,
        StoredProvenanceKind.Stale => FieldValueSource.Human,
        _ => null,
    };
}

/// <summary>
/// The per-field provenance stamp <c>sprk_fieldprovenance</c> (spaarke-rules-engine-r1 task 300 column, task 404; field-write inventory
/// section 5 option 1): a JSON object <c>{"v":1,"fields":{column:entry}}</c> on the row, written only by the engine route
/// (<see cref="EngineEventWriter"/>; writer-only is a BFF rule, task 305: every BFF generic writer refuses the column, but it is NOT
/// field-secured, so a form or <c>Xrm.WebApi</c> can write it). "Manual" is decided from it, never from the value alone (FR-17): a value counts
/// as written by an entry's source only while the value still hashes to that entry.
/// </summary>
/// <remarks>
/// <para><b>Why a hash comparison is enough per field.</b> Every BFF writer other than the engine route (the SPA, a playbook, a confirmed
/// proposal) can change the value but not the stamp, and a form edit of the value leaves the stamp as it was, so any such change leaves the
/// entry stale and the field reads as manual. A person who re-enters the identical value is not seen (known limit: the engine's own value
/// stands, as it already held that value). A person who edits the stamp itself (form or <c>Xrm.WebApi</c>, on a row they can write) can only
/// make their own value read as another source's (task notes K5).</para>
/// <para>Pure: no I/O. <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: none (inventory section 5: no per-field last-writer
/// stamp exists; Dataverse audit is per column but retention-bound and too slow for recalculation). (2) Extension: the column was added for
/// this by task 300; this class is its reader and writer format. (3) Cost of doing nothing: "manual" cannot be decided (FR-17), so every
/// engine write over a stored value would be held forever, or a person's value overwritten.</para>
/// </remarks>
internal static class FieldProvenance
{
    /// <summary>The format version.</summary>
    internal const int Version = 1;

    /// <summary>The column's length (task 300 script: Memo, 100,000).</summary>
    internal const int MaxLength = 100_000;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    /// <summary>The canonical text of a value the hash is taken over (a Date Only value as <c>yyyy-MM-dd</c>); null when empty.</summary>
    internal static string? Canonical(object? value) => value switch
    {
        null => null,
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime time => DateOnly.FromDateTime(time).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        string text => text.Length == 0 ? null : text,
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    /// <summary><c>sha256:</c> and the lower-case hex SHA-256 of the UTF-8 text.</summary>
    internal static string Hash(string canonical)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>The entries of a stored column, or <see langword="null"/> when it is absent or cannot be read (fail closed: unknown).</summary>
    internal static IReadOnlyDictionary<string, FieldProvenanceEntry>? Read(string? stored) => DocumentOf(stored)?.Fields;

    private static Document? DocumentOf(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return null;
        try
        {
            var document = JsonSerializer.Deserialize<Document>(stored, Json);
            return document is { V: Version, Fields: not null } ? document : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>What the provenance of <paramref name="row"/> says about <paramref name="column"/>, whose current value is <paramref name="currentValue"/>.</summary>
    internal static StoredProvenance Of(Entity row, string column, object? currentValue)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        if (Canonical(currentValue) is not { } canonical)
            return new StoredProvenance(StoredProvenanceKind.Empty);

        if (Read(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance)) is not { } entries
            || !entries.TryGetValue(column, out var entry)
            || !Enum.TryParse<FieldValueSource>(entry.Source, ignoreCase: false, out var source)
            || !Enum.IsDefined(source)
            || string.IsNullOrEmpty(entry.Hash))
        {
            return new StoredProvenance(StoredProvenanceKind.Unknown);
        }

        return string.Equals(entry.Hash, Hash(canonical), StringComparison.Ordinal)
            ? new StoredProvenance(StoredProvenanceKind.Known, source)
            : new StoredProvenance(StoredProvenanceKind.Stale, source);
    }

    /// <summary>
    /// The column text with <paramref name="entries"/> set (each replaces the field's earlier entry; other fields' entries are kept). A stored
    /// text that cannot be read is replaced: its fields then read as unknown, which holds (fail closed). Throws when the result would not fit. A source
    /// Action id or a close id the stored text does not give strictly (<see cref="SourceActionIdOf"/>, <see cref="CloseIdOf"/>) is not kept, so a write never turns it into one.
    /// </summary>
    internal static string With(string? stored, IEnumerable<(string Column, FieldProvenanceEntry Entry)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var fields = new SortedDictionary<string, FieldProvenanceEntry>(StringComparer.Ordinal);
        var before = DocumentOf(stored);
        foreach (var (column, entry) in before?.Fields ?? [])
            fields[column] = entry;
        if (fields.TryGetValue(EngineEventColumns.SourceAction, out var source) && source.SourceAction is not null && SourceActionIdOf(stored) is null)
            fields[EngineEventColumns.SourceAction] = source with { SourceAction = null };
        if (fields.TryGetValue(EngineEventColumns.CompletionOutcome, out var closed) && closed.CloseId is not null && CloseIdOf(stored) is null)
            fields[EngineEventColumns.CompletionOutcome] = closed with { CloseId = null };
        foreach (var (column, entry) in entries)
            fields[column] = entry;

        var text = JsonSerializer.Serialize(new Document { V = Version, Fields = new Dictionary<string, FieldProvenanceEntry>(fields, StringComparer.Ordinal), Unknown = before?.Unknown }, Json);
        return text.Length <= MaxLength
            ? text
            : throw new InvalidOperationException($"engine_write.provenance_too_long: the field provenance would exceed {MaxLength} characters.");
    }

    /// <summary>
    /// The source Action's id in the stored text, or null. Read strictly: one document of this version, exactly one entry on <c>sprk_sourceaction</c> in it and
    /// exactly one id in that entry, written as the engine writes it. A name that occurs twice (in any case), a text that cannot be read, and an empty or
    /// other id give null.
    /// </summary>
    internal static Guid? SourceActionIdOf(string? stored) => IdOf(stored, EngineEventColumns.SourceAction, "sourceAction");

    /// <summary>
    /// The id of the close with a list that the Task was closed with (<see cref="FieldProvenanceEntry.CloseId"/>), or null. Read as strictly as <see cref="SourceActionIdOf"/>: a text that
    /// gives it twice, or in another spelling, gives none.
    /// </summary>
    internal static Guid? CloseIdOf(string? stored) => IdOf(stored, EngineEventColumns.CompletionOutcome, "closeId");

    /// <summary>The one id in the member <paramref name="member"/> of the one entry on <paramref name="column"/>, or null.</summary>
    private static Guid? IdOf(string? stored, string column, string member)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return null;
        try
        {
            using var document = JsonDocument.Parse(stored);
            return Only(document.RootElement, "v") is { ValueKind: JsonValueKind.Number } version && version.TryGetInt32(out var number) && number == Version
                   && Only(document.RootElement, "fields") is { } fields
                   && Only(fields, column) is { } entry
                   && Only(entry, member) is { ValueKind: JsonValueKind.String } text
                   && Guid.TryParseExact(text.GetString(), "D", out var id) && id != Guid.Empty
                   && string.Equals(text.GetString(), id.ToString("D"), StringComparison.Ordinal)
                ? id
                : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null; // not JSON, or a text that is no text (a lone surrogate)
        }
    }

    private const string MomentFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    /// <summary>A moment in UTC, to the second, as <see cref="FieldProvenanceEntry.DecidedOn"/> holds it.</summary>
    internal static string MomentText(DateTime utc) => utc.ToString(MomentFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// The moment of the decision that a do-not-pay record is of (task 405ap), in UTC, from its stored text; null when the text holds none, or none that can be read. A record that was
    /// made before the moment was stored, or that somebody closed again, holds none.
    /// </summary>
    internal static DateTime? DecidedOnOf(string? stored) =>
        Read(stored)?.GetValueOrDefault(EngineEventColumns.CompletionOutcome)?.DecidedOn is { } text
        && DateTime.TryParseExact(text, MomentFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var moment)
            ? moment
            : null;

    /// <summary>The value of <paramref name="name"/> when it occurs exactly once, in this very spelling; else null.</summary>
    private static JsonElement? Only(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        var named = element.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return named.Count == 1 && named[0].NameEquals(name) ? named[0].Value : null;
    }

    /// <summary>Whether the stored text names <c>sprk_sourceaction</c> at all, readable or not.</summary>
    internal static bool NamesSourceAction(string? stored) => stored?.Contains(EngineEventColumns.SourceAction, StringComparison.OrdinalIgnoreCase) == true;

    private sealed record Document
    {
        public int V { get; init; }

        public Dictionary<string, FieldProvenanceEntry>? Fields { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; init; }
    }
}
