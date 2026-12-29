using System.Text;
using System.Text.Json;
using Sprk.Bff.Api.Api.Filters;

namespace Sprk.Bff.Api.Models.Ai.Chat;

/// <summary>
/// Typed session-ledger entry records (ADR-040 — Session Ledger; FR-P0-01).
///
/// The ledger is the append-only, addressable carrier of cross-capability context:
/// every capability output, text-turn tool chain, widget user-action, and pending
/// gate lands here BEFORE any surface renders it (storage precedes rendering — D2/D8).
///
/// Persistence: these records ride the existing 3-tier session pipeline unchanged —
/// Redis hot copy (System.Text.Json via <c>ITenantCache</c>), Cosmos warm document
/// (mapped to the parallel <c>Stored*</c> shapes in
/// <c>Services/Ai/Sessions/StoredLedgerEntries.cs</c>), Dataverse cold audit.
/// The ledger changes WHAT persists, not WHERE (ADR-040).
///
/// P0 dark-landing contract (spec FR-P0-01): this task ships the model + persistence
/// round-trip ONLY. Zero production readers exist; writers arrive at P1 (FR-P1-02
/// universal ledger-write-before-render), ToolChain writers at P2, ledger-referencing
/// capabilities at P3.
///
/// Governance (ADR-015 / project NFR-07): ledger entries are Tier 3 user-owned,
/// GDPR-erasable data (erased with the session via <c>DeleteSessionAsync</c>).
/// <see cref="SessionToolChain"/> entries carry identifiers / filters / counts /
/// citations ONLY — never verbatim content — so they remain Tier-2-compatible metadata.
///
/// Append-only rule: entries are never mutated or deleted within a session;
/// corrections are NEW entries referencing the superseded key.
/// </summary>
public static class SessionLedger
{
    /// <summary>
    /// Builds the canonical addressable key for an Output entry: <c>{bindingId}@t{n}</c>
    /// (ADR-040: every output MUST be addressable by this key; loop-produced outputs
    /// use the reserved binding id <c>"loop"</c>).
    /// </summary>
    public static string BuildOutputKey(string bindingId, int turn) => $"{bindingId}@t{turn}";

    /// <summary><see cref="SessionOutput.DocumentRef"/> of an output that belongs to nothing: the session's owner check stands alone.</summary>
    public const string NoDocument = "none";

    /// <summary>
    /// <see cref="SessionOutput.DocumentRef"/> of an output that belongs to more than <see cref="MaxDocumentRefLength"/> holds. It
    /// names nothing that can be checked, so the output is held back.
    /// </summary>
    internal const string TooManySources = "too-many-sources";

    /// <summary>The longest <see cref="SessionOutput.DocumentRef"/> that is stored: about 55 document records.</summary>
    internal const int MaxDocumentRefLength = 2048;

    private const char SourceSeparator = ';';
    private const string StoredFilePrefix = "spe:";
    private const char StoredFileSeparator = '|';
    private const string AnalysisPrefix = "analysis:";
    private const string RecordPrefix = "record:";
    private const char RecordSeparator = '|';

    /// <summary>The source of a host whose type can be checked and whose id names no record: it cannot be decided, so the output is held back.</summary>
    internal const string UnreadableHost = "unreadable-host";

    /// <summary>
    /// What <paramref name="session"/> is about now, as the value a new output carries in <see cref="SessionOutput.DocumentRef"/>:
    /// everything a request on the session is checked against (<see cref="AiAuthorizationFilter.AddStoredContext"/>, except the
    /// playbook, which is no content), and the active document. <see cref="NoDocument"/> when that is nothing.
    /// </summary>
    /// <remarks>
    /// A source is a document record id, <c>spe:{drive}|{item}</c> for a stored file without a record, <c>analysis:{id}</c>, or
    /// <c>record:{table}|{id}</c> for a matter, project, work assignment or invoice. Several are joined with <c>;</c>
    /// (<see cref="Join"/>) and all of them are required. A source that cannot be read (<see cref="SourcesOf"/>) holds the output
    /// back. A host of any other type is not used by a request, and is no source.
    /// </remarks>
    public static string DocumentRefOf(ChatSession session)
    {
        var sources = new List<string>(4);
        AddDocument(session.DocumentId, session.DocumentDriveId);
        foreach (var additional in session.AdditionalDocumentIds ?? [])
        {
            AddDocument(additional, driveId: null);
        }

        if (DocumentRecordOf(session.ActiveDocument?.SprkDocumentId)?.ToString("D") is { } active)
        {
            sources.Add(active);
        }

        var (kind, entitySet, hostId) = AiAuthorizationFilter.Classify(session.HostContext);
        switch (kind)
        {
            case AiAuthorizationFilter.HostKind.Record:
                sources.Add(RecordSource(entitySet!, hostId));
                break;
            case AiAuthorizationFilter.HostKind.Document:
                sources.Add(hostId.ToString("D"));
                break;
            case AiAuthorizationFilter.HostKind.Analysis:
                sources.Add(AnalysisSource(hostId));
                break;
            case AiAuthorizationFilter.HostKind.Invalid:
                sources.Add(UnreadableHost);
                break;
        }

        return Join(sources);

        void AddDocument(string? documentId, string? driveId)
        {
            if (DocumentRecordOf(documentId) is { } id)
            {
                sources.Add(id.ToString("D"));
            }
            else if (!string.IsNullOrWhiteSpace(documentId) && !Guid.TryParse(documentId.Trim(), out _))
            {
                // An all-zero id names no document, so it adds nothing.
                sources.Add(StoredFileSource(driveId, documentId));
            }
        }
    }

    /// <summary>
    /// One <see cref="SessionOutput.DocumentRef"/> that requires every source of <paramref name="documentRefs"/>, each once and in
    /// ordinal order. <see cref="NoDocument"/> adds nothing; a source that cannot be read stays and holds the output back. A
    /// value over <see cref="MaxDocumentRefLength"/> becomes <see cref="TooManySources"/>.
    /// </summary>
    internal static string Join(IEnumerable<string> documentRefs)
    {
        var sources = documentRefs.SelectMany(SourcesOf).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (sources.Count == 0)
        {
            return NoDocument;
        }

        var joined = string.Join(SourceSeparator, sources);
        return joined.Length > MaxDocumentRefLength ? TooManySources : joined;
    }

    /// <summary>
    /// <paramref name="session"/> with <see cref="DocumentRefOf"/> in every output that carries no value. It is applied to a
    /// session when it is loaded, so a write that changes what the session is about stores, in the same write, what its earlier
    /// outputs belong to.
    /// </summary>
    internal static ChatSession WithDocumentRefs(ChatSession session)
    {
        if (session.Outputs is not { } outputs || outputs.All(output => output.DocumentRef is not null))
        {
            return session;
        }

        var documentRef = DocumentRefOf(session);
        return session with
        {
            Outputs = outputs.Select(output => output.DocumentRef is null ? output with { DocumentRef = documentRef } : output).ToList(),
        };
    }

    /// <summary>
    /// <paramref name="outputs"/> where an output that names the stored file <paramref name="itemId"/> without its drive names
    /// <paramref name="driveId"/> too: the file was opened from that drive.
    /// </summary>
    internal static IReadOnlyList<SessionOutput>? WithDriveOf(IReadOnlyList<SessionOutput>? outputs, string? itemId, string? driveId)
    {
        if (outputs is null || string.IsNullOrWhiteSpace(itemId) || string.IsNullOrWhiteSpace(driveId))
        {
            return outputs;
        }

        var (withoutDrive, withDrive) = (StoredFileSource(null, itemId), StoredFileSource(driveId, itemId));
        return outputs.Select(output => output.DocumentRef is { } documentRef && SourcesOf(documentRef).Contains(withoutDrive)
            ? output with { DocumentRef = Join(SourcesOf(documentRef).Select(s => s == withoutDrive ? withDrive : s)) }
            : output).ToList();
    }

    /// <summary>The sources a <see cref="SessionOutput.DocumentRef"/> names; none for <see cref="NoDocument"/>. All are required.</summary>
    internal static IReadOnlyList<string> SourcesOf(string documentRef) =>
        documentRef == NoDocument ? [] : documentRef.Split(SourceSeparator);

    /// <summary>The Analysis a source names, or null when it names none or is not readable.</summary>
    internal static Guid? AnalysisOf(string source) =>
        source.StartsWith(AnalysisPrefix, StringComparison.Ordinal) ? DocumentRecordOf(source[AnalysisPrefix.Length..]) : null;

    /// <summary>The stored file a source names, or null when it names none, or not both of its ids.</summary>
    internal static (string DriveId, string ItemId)? StoredFileOf(string source) =>
        source.StartsWith(StoredFilePrefix, StringComparison.Ordinal)
        && source[StoredFilePrefix.Length..].Split(StoredFileSeparator) is [{ Length: > 0 } driveId, { Length: > 0 } itemId]
            ? (driveId, itemId)
            : null;

    /// <summary>
    /// The entity set and id of the record a source names, or null when it names none, a table whose access is not checked for a
    /// host, or no record id.
    /// </summary>
    internal static (string EntitySet, Guid RecordId)? RecordOf(string source) =>
        source.StartsWith(RecordPrefix, StringComparison.Ordinal)
        && source[RecordPrefix.Length..].Split(RecordSeparator) is [var table, var id]
        && SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet(table, out var entitySet)
        && DocumentRecordOf(id) is { } recordId
            ? (entitySet, recordId)
            : null;

    internal static string StoredFileSource(string? driveId, string itemId) =>
        $"{StoredFilePrefix}{driveId?.Trim()}{StoredFileSeparator}{itemId.Trim()}";

    internal static string AnalysisSource(Guid analysisId) => $"{AnalysisPrefix}{analysisId:D}";

    /// <summary>The source of a record, by the logical name of its table whichever name the host was opened with.</summary>
    internal static string RecordSource(string entitySet, Guid recordId) =>
        $"{RecordPrefix}{SemanticSearchAuthorizationFilter.LogicalNameOf(entitySet)}{RecordSeparator}{recordId:D}";

    /// <summary><paramref name="documentId"/> as a document record id, or null when it is not one.</summary>
    internal static Guid? DocumentRecordOf(string? documentId) =>
        Guid.TryParse(documentId?.Trim(), out var id) && id != Guid.Empty ? id : null;

    /// <summary>
    /// ADR-040 inline payload cap (UTF-8 bytes of the payload's raw JSON text). Payloads
    /// over this cap are ENFORCED at write time — replaced by a deterministic truncation
    /// marker via <see cref="CapInlinePayload"/> (operator ruling 2026-07-07, promoted
    /// from the task-021 warn-only threshold by task 055 of
    /// <c>spaarke-ai-architecture-redesign-r1</c>). The blob/SPE-pointer offload remains
    /// the designed upgrade path: when it lands, the marker becomes a pointer and the
    /// content stops being lossy.
    /// </summary>
    public const int InlinePayloadCapBytes = 128 * 1024;

    /// <summary>
    /// Max characters of the original raw JSON text preserved in the truncation marker's
    /// <c>preview</c> field. 16K chars ≤ 64 KB UTF-8 worst case, keeping the marker itself
    /// comfortably under <see cref="InlinePayloadCapBytes"/>.
    /// </summary>
    public const int TruncationPreviewChars = 16 * 1024;

    /// <summary>Sentinel property marking a payload as an over-cap truncation marker.</summary>
    public const string TruncationMarkerProperty = "$truncated";

    /// <summary>
    /// True when <paramref name="payload"/> is a truncation marker produced by
    /// <see cref="CapInlinePayload"/> (readers use this to distinguish a lossy marker
    /// from capability output — e.g. <c>ledger_resolution</c> resolving a truncated
    /// entry should fail loudly rather than feed the preview to a capability).
    /// </summary>
    public static bool IsTruncationMarker(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object
        && payload.TryGetProperty(TruncationMarkerProperty, out var flag)
        && flag.ValueKind == JsonValueKind.True;

    /// <summary>
    /// Enforces the ADR-040 inline payload size cap at the ledger write seam. Under-cap
    /// payloads pass through untouched. Over-cap payloads are deterministically replaced
    /// by a truncation marker object:
    /// <c>{ "$truncated": true, "original_bytes": n, "cap_bytes": n, "preview": "…" }</c>.
    /// The marker is valid JSON, addressable like any entry payload, and carries the
    /// first <see cref="TruncationPreviewChars"/> characters of the original raw text
    /// (ledger content is Tier 3 — the preview is stored, never logged, per NFR-07).
    /// </summary>
    /// <param name="payload">The payload to store (caller supplies a detached/cloned element).</param>
    /// <returns>The payload to write, the ORIGINAL payload's UTF-8 byte size, and whether truncation occurred.</returns>
    public static CappedLedgerPayload CapInlinePayload(JsonElement payload)
    {
        var rawText = payload.GetRawText();
        var originalBytes = Encoding.UTF8.GetByteCount(rawText);
        if (originalBytes <= InlinePayloadCapBytes)
        {
            return new CappedLedgerPayload(payload, originalBytes, Truncated: false);
        }

        var previewLength = Math.Min(TruncationPreviewChars, rawText.Length);
        if (previewLength > 0 && char.IsHighSurrogate(rawText[previewLength - 1]))
        {
            previewLength--; // never split a surrogate pair at the preview boundary
        }

        var marker = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            [TruncationMarkerProperty] = true,
            ["original_bytes"] = originalBytes,
            ["cap_bytes"] = InlinePayloadCapBytes,
            ["preview"] = rawText[..previewLength],
        });
        return new CappedLedgerPayload(marker, originalBytes, Truncated: true);
    }
}

/// <summary>
/// Result of <see cref="SessionLedger.CapInlinePayload"/>: the payload to store (original
/// or truncation marker), the original payload's UTF-8 byte size (for identifier-only
/// logging per NFR-07), and whether the cap fired.
/// </summary>
public readonly record struct CappedLedgerPayload(JsonElement Payload, int OriginalBytes, bool Truncated);

/// <summary>
/// A single capability output — the P4 composition carrier (canonical design §5.2, T-01).
///
/// Addressable by <see cref="Key"/> (<c>{bindingId}@t{n}</c>); later capabilities
/// reference it via <c>ledger_resolution</c> in their input schema (readers arrive P3).
/// <see cref="Disposition"/> is the ONLY rendering contract (ADR-040) — storage is
/// never coupled to how (or whether) a surface renders the entry.
/// </summary>
public sealed record SessionOutput
{
    /// <summary>Addressable ledger key: <c>{bindingId}@t{n}</c> (or <c>loop@t{n}</c>). Unique within a session.</summary>
    public required string Key { get; init; }

    /// <summary>Binding (<c>sprk_playbookconsumer</c>) id that produced this output; <c>"loop"</c> for loop-native outputs.</summary>
    public required string BindingId { get; init; }

    /// <summary>Stable use-case vocabulary id (canonical design §3).</summary>
    public required string UcId { get; init; }

    /// <summary>1-based session turn number the output was produced on.</summary>
    public required int Turn { get; init; }

    /// <summary>
    /// Rendering contract: <c>informational | work_product | overlay | email | record | notification | compose | surface_launch</c>.
    /// The only contract between storage and rendering (ADR-040).
    /// The <c>surface_launch</c> member (assistant-enhancements-r1 — the create-flow fix) is a routable
    /// pass-through like <c>compose</c>: the stored payload carries a pre-seeded surface-launch envelope
    /// and the CLIENT re-materializes it into a wizard/OOB-form/workspace-tab launch (no server side-effect).
    /// The <c>compose</c> member (ComposeDisposition v1 seam — spaarke-ai-architecture-redesign-r2
    /// task 010, FR-A0-06/08) rides this SAME string field and the existing SSE/ledger surface;
    /// it is NOT a second rendering path. Its SSE frame + supersession keying live in
    /// <see cref="Services.Ai.PublicContracts.ComposeDispositionFrame"/> / <see cref="Services.Ai.PublicContracts.ComposeDisposition"/>.
    /// The structured-edit payload inside <see cref="Payload"/> (target_text / new_text / match_mode / …)
    /// is Compose-owned and opaque to the platform — the core owns the envelope only.
    /// </summary>
    public required string Disposition { get; init; }

    /// <summary>
    /// Schema-validated output payload. Inline payloads are size-capped per ADR-040 —
    /// beyond <see cref="SessionLedger.InlinePayloadCapBytes"/> the payload holds a
    /// deterministic truncation marker (see <see cref="SessionLedger.CapInlinePayload"/>;
    /// blob/SPE pointer offload is the designed upgrade path), not the content.
    /// </summary>
    public required JsonElement Payload { get; init; }

    /// <summary>Overlay target widget instance id, when <see cref="Disposition"/> is <c>overlay</c>.</summary>
    public string? WidgetId { get; init; }

    /// <summary>Citations / document ids / ledger keys this output was grounded on.</summary>
    public IReadOnlyList<string>? SourceRefs { get; init; }

    /// <summary>
    /// What this output belongs to, set by the server when it is written: what the session is about
    /// (<see cref="SessionLedger.DocumentRefOf"/>) and what the request that wrote it used of other outputs and documents. No later
    /// change of the session changes it. Null on an output stored without the value: the session's load sets it
    /// (<see cref="SessionLedger.WithDocumentRefs"/>).
    /// </summary>
    public string? DocumentRef { get; init; }

    /// <summary>UTC timestamp the output was written to the ledger.</summary>
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// Client projection of a <c>compose</c>-disposition <see cref="SessionOutput"/> for the FR-04
/// render-follows-store read endpoint (<c>GET /api/ai/chat/sessions/{id}/compose-outputs</c> —
/// spaarkeai-compose-r2 task 016). ComposeWorkspace re-reads these to materialize AI-drafted
/// content into the editor (ADR-040: the durable ledger entry is the source of truth, never a
/// client buffer).
///
/// <para>
/// <see cref="Payload"/> is passed through OPAQUELY — its snake_case Compose-owned fields
/// (<c>target_text</c> / <c>new_text</c> / <c>match_mode</c> / …) are preserved verbatim; the
/// platform never parses it (ADR-013 / ADR-040 envelope-only ownership). The serializer's
/// camelCase policy applies only to this record's OUTER property names, not the nested element.
/// </para>
/// </summary>
/// <param name="Key">The addressable ledger key.</param>
/// <param name="BindingId">The Binding that produced the output.</param>
/// <param name="Turn">The session turn.</param>
/// <param name="Disposition">Always <c>compose</c>.</param>
/// <param name="Payload">The draft; JSON <c>null</c> when <paramref name="State"/> is set.</param>
/// <param name="State">
/// Absent when the draft is returned. <c>unavailable</c>: the caller may not read what the draft belongs to, or it is gone;
/// <c>try-again</c>: that could not be checked now. The ledger entry stays in both cases.
/// </param>
public sealed record ComposeLedgerOutputDto(
    string Key,
    string BindingId,
    int Turn,
    string Disposition,
    JsonElement Payload,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? State = null);

/// <summary>
/// Request body for the FR-17 undo/replace supersession seam
/// (<c>POST /api/ai/chat/sessions/{sessionId}/compose-outputs/supersede</c> —
/// spaarkeai-compose-r2 task 034). Carries the addressable <c>{bindingId}@t{n}</c> key of the
/// prior compose output to retract; the server appends a NEW superseding <c>compose</c>
/// <see cref="SessionOutput"/> (ADR-040 "corrections are new entries referencing the superseded
/// key") so the retraction is ledger-durable, NOT a client-only DOM undo (HANDOFF §1 item 5).
/// </summary>
public sealed record ComposeSupersedeRequest(string SupersedesRef);

/// <summary>
/// Response for the FR-17 supersession seam. <see cref="Key"/> is the addressable key the client
/// re-materializes the CURRENT ledger state from (the newly-written retraction entry on
/// <see cref="OutcomeSuperseded"/>; the existing head on <see cref="OutcomeNoop"/> — an already-
/// superseded ref is an idempotent no-op). <see cref="SupersedesRef"/> echoes the retracted key
/// for provenance.
/// </summary>
public sealed record ComposeSupersedeResponse(string Key, string SupersedesRef, string Outcome)
{
    /// <summary>A new superseding compose output was written to the ledger.</summary>
    public const string OutcomeSuperseded = "superseded";

    /// <summary>The referenced entry was already superseded (or is itself a retraction) — idempotent no-op.</summary>
    public const string OutcomeNoop = "noop";
}

/// <summary>
/// A replayable audit record of one text-turn's tool-call chain (ADR-040 ToolChain entry).
///
/// NFR-07 / ADR-015 BINDING: carries identifiers, filters, counts, durations, and
/// citation ids ONLY — NEVER verbatim tool arguments, result content, or user text.
/// This keeps ToolChain entries Tier-2-compatible metadata.
/// </summary>
public sealed record SessionToolChain
{
    /// <summary>1-based session turn number this chain executed on.</summary>
    public required int Turn { get; init; }

    /// <summary>Ordered tool calls executed during the turn.</summary>
    public IReadOnlyList<SessionToolCall> Calls { get; init; } = Array.Empty<SessionToolCall>();

    /// <summary>UTC timestamp the chain record was written to the ledger.</summary>
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// One tool invocation within a <see cref="SessionToolChain"/>.
/// Identifiers / filters / counts only — no content (NFR-07).
/// </summary>
public sealed record SessionToolCall
{
    /// <summary>Namespaced tool id (<c>sprk_analysistool</c> row / handler id).</summary>
    public required string ToolId { get; init; }

    /// <summary>
    /// Compact identifier/filter summary of the call's arguments (e.g.
    /// <c>"matterId=123; top=5"</c>). MUST NOT contain document text, user content,
    /// or verbatim argument payloads.
    /// </summary>
    public string? ArgsSummary { get; init; }

    /// <summary>Number of results the tool returned, when countable.</summary>
    public int? ResultCount { get; init; }

    /// <summary>Citation / source ids the call emitted (ids only — never quotes).</summary>
    public IReadOnlyList<string>? Citations { get; init; }

    /// <summary>Wall-clock duration of the call in milliseconds.</summary>
    public long? DurationMs { get; init; }
}

/// <summary>
/// A widget user-action (selection, highlight, edit, …) recorded as a consumable
/// session event (ADR-040 WidgetEvent entry; extends tab persistence + PaneEventBus
/// emissions — ADR-030). Written by widget surfaces from P1 onward.
/// </summary>
public sealed record SessionWidgetEvent
{
    /// <summary>Widget instance id the action occurred in.</summary>
    public required string WidgetId { get; init; }

    /// <summary>Event type vocabulary (e.g. <c>selection</c>, <c>highlight</c>, <c>edit</c>).</summary>
    public required string EventType { get; init; }

    /// <summary>1-based session turn number the action occurred on.</summary>
    public required int Turn { get; init; }

    /// <summary>Ledger keys / document ids the event references (e.g. the Output entry the widget renders).</summary>
    public IReadOnlyList<string>? EntryRefs { get; init; }

    /// <summary>Small structured event payload (size-capped per ADR-040). Null when the event carries refs only.</summary>
    public JsonElement? Payload { get; init; }

    /// <summary>UTC timestamp the event was written to the ledger.</summary>
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// A pending confirmation or in-flight elicitation marker (ADR-040 Gate entry).
///
/// Generalizes the <c>PendingPlanManager</c> store shape (D12 — unification lands P2);
/// gate state is ledger entries, not a dedicated approval entity. Because the ledger
/// is append-only, a resolved gate is recorded as a NEW entry (same <see cref="GateId"/>,
/// new <see cref="Status"/>) referencing the pending entry it supersedes.
/// </summary>
public sealed record SessionGate
{
    /// <summary>Stable gate id correlating the pending entry with its resolution entry.</summary>
    public required string GateId { get; init; }

    /// <summary>Gate kind: <c>confirmation</c> (side-effect approval) or <c>elicitation</c> (in-flight arg capture).</summary>
    public required string Kind { get; init; }

    /// <summary>Gate state: <c>pending | confirmed | rejected | expired | superseded</c>.</summary>
    public required string Status { get; init; }

    /// <summary>1-based session turn number the gate was raised on.</summary>
    public required int Turn { get; init; }

    /// <summary>Binding id the gated invocation targets, when known.</summary>
    public string? BindingId { get; init; }

    /// <summary>Declared side-effect class driving the gate (<c>read | write | communicate | pure</c>).</summary>
    public string? SideEffectClass { get; init; }

    /// <summary>
    /// For <c>elicitation</c> gates: the declared input-schema field NAMES still missing
    /// when the marker was written (FR-P2-03). Identifiers only — schema field names,
    /// never captured values (NFR-07).
    /// </summary>
    public IReadOnlyList<string>? MissingFields { get; init; }

    /// <summary>Ledger key of the Output entry produced once the gate resolved, when applicable.</summary>
    public string? OutputKey { get; init; }

    /// <summary>UTC timestamp the gate entry was written.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>UTC timestamp the gate was resolved; null while pending.</summary>
    public DateTimeOffset? ResolvedAt { get; init; }
}

/// <summary>
/// A no-content fingerprint of the context slices that grounded ONE turn (ADR-040
/// ContextEnvelope-fingerprint ledger entry; spaarke-ai-architecture-redesign-r2
/// task AIR2-038 / FR-A1-09, D-F4). This is the context-selection leg of the
/// decision-traceability trace (request → CONTEXT SLICES → tools → gate → outcome)
/// that no prior ledger marker recorded: <see cref="SessionToolChain"/> records tool
/// calls, <see cref="SessionGate"/> records approvals, <see cref="SessionOutput"/>
/// records results — but "which context slices/memory items were consulted this turn"
/// had no anchor.
///
/// <para>
/// <b>NFR-07 / ADR-015 BINDING</b>: carries the ContextEnvelope fingerprint IDENTIFIER
/// and the slice COUNT ONLY — never slice content, never memory-item bodies, never
/// prompt text. The record is structurally constrained (no free-text member) so
/// content cannot ride it by construction. It is the STORED form the read projection
/// (<see cref="Services.Ai.PublicContracts.TraceContextFingerprint"/> →
/// <see cref="Services.Ai.PublicContracts.TraceEventKind.Context"/>) reads back.
/// </para>
///
/// <para>
/// <b>Write seam</b>: <see cref="Sprk.Bff.Api.Services.Ai.Chat.ChatSessionManager.AppendContextFingerprintAsync"/>.
/// The production writer is the Context Binder (FR-B-04 / task 053) once per-turn
/// ContextEnvelope assembly lands; until then the entry persists round-trip DARK
/// (same dark-landing convention as the P0 ledger entries — the read projection is
/// live now so a fingerprint that IS written surfaces immediately in the trace view).
/// Append-only (ADR-040): never mutated in place.
/// </para>
/// </summary>
public sealed record SessionContextFingerprint
{
    /// <summary>1-based session turn the context selection applied to.</summary>
    public required int Turn { get; init; }

    /// <summary>
    /// Opaque ContextEnvelope fingerprint id (later: the ContextEnvelope v1 fingerprint,
    /// FR-A0-01 / task 015). Identifier ONLY — never slice content.
    /// </summary>
    public required string FingerprintId { get; init; }

    /// <summary>Number of context slices the fingerprint covered. Count ONLY (NFR-07).</summary>
    public required int SliceCount { get; init; }

    /// <summary>UTC timestamp the context selection was made / entry was written.</summary>
    public DateTimeOffset CreatedAt { get; init; }
}
