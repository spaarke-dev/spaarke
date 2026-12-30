using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 011 (spec FR-15, FR-03, FR-10): the shapes RecordDraftStore keeps and returns.
//
// WHAT IS HERE. The draft's metadata entry (RecordDraft), the pre-fill state the job writes (RecordPreFillState), the proposal an update stages
// (RecordUpdateProposal), the file descriptors, the caller binding (RecordDraftOwner) and the outcome of every store method (RecordDraftResult).
//
// NO AUTHORIZATION FIELD (ADR-009 MUST NOT, FR-15d). A draft holds what the user typed or staged, the files' descriptors and the pre-fill's
// result — never "may create", "may update", a privilege, a role or an access decision. Commit and save re-check authorization every time.
// (RowVersion is a Dataverse concurrency token the save sends back, not a permission.)
//
// NO OWNER IN THE VALUE. The caller binding is the cache KEY (tenant + oid + draft id), so a value cannot be read under the wrong caller by
// a missing check: the key of another caller is a different key.
// =====================================================================================================================

/// <summary>What a draft is for.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecordDraftKind
{
    /// <summary>A new matter or project the user will create (FR-01).</summary>
    Create,

    /// <summary>A proposed change to an existing record the user will save (FR-10).</summary>
    Update,
}

/// <summary>
/// The stages of the pre-fill job (FR-03): <c>queued → reading → extracting → done | nothing_found | not_configured | failed</c>.
/// The wire spelling in a tool result is the tool's to choose; the names below are the C# spelling of the same stages.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecordPreFillStage
{
    Queued,
    Reading,
    Extracting,
    Done,
    NothingFound,
    NotConfigured,
    Failed,
}

/// <summary>Where a proposed change came from (FR-11: "its source, typed or file").</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecordChangeSource
{
    Typed,
    File,
}

/// <summary>
/// One staged file's descriptor (kept in the draft's metadata entry; the bytes are their own cache entry, <see cref="FileId"/>).
/// </summary>
/// <param name="FileId">The store's id for the file in this draft: 32 lowercase hex digits.</param>
/// <param name="Name">The file's name as the caller gave it. Never logged.</param>
/// <param name="ContentType">The content type the caller gave, or <c>application/octet-stream</c>.</param>
/// <param name="SizeBytes">The decoded size in bytes.</param>
public sealed record RecordDraftFile(string FileId, string Name, string ContentType, long SizeBytes);

/// <summary>A file to stage with a new draft: its descriptor fields and its decoded bytes.</summary>
public sealed record RecordDraftFileInput(string Name, string ContentType, byte[] Content);

/// <summary>
/// The pre-fill job's state in the draft (FR-03): the stage it reached and, when it has one, the extracted fields and a reason code.
/// </summary>
/// <param name="Stage">The stage reached.</param>
/// <param name="Fields">The extracted field values by field name (a Done result); <c>null</c> before the job has a result.</param>
/// <param name="ReasonCode">A stable reason when the stage is not Done (for example <c>failed</c>); never an exception message.</param>
public sealed record RecordPreFillState(
    RecordPreFillStage Stage,
    IReadOnlyDictionary<string, string?>? Fields = null,
    string? ReasonCode = null);

/// <summary>One proposed change of an update: the field, the old and new values and whether the user left it ticked (FR-11).</summary>
public sealed record RecordDraftChange(
    string Field,
    string? CurrentValue,
    string? NewValue,
    RecordChangeSource Source,
    bool Included = true);

/// <summary>One lookup candidate the user can pick (FR-10: a lookup value that matched several rows).</summary>
public sealed record RecordLookupCandidate(string Id, string Label);

/// <summary>A lookup change's candidates and the user's pick, if any (FR-11b: Save needs exactly one per ticked lookup).</summary>
public sealed record RecordLookupChoice(string Field, IReadOnlyList<RecordLookupCandidate> Candidates, string? SelectedId = null);

/// <summary>
/// What an update draft stages (FR-10): the record, its row version, the typed changes, the lookup candidates, the proposals the
/// file job adds and the answer to "Save this file to the record's documents?" (<c>null</c> until answered, FR-11).
/// <see cref="CurrentValues"/> (task 042): the editable fields' values as the caller's read returned them when the proposal was staged,
/// by field key (a field the read did not return is absent), so a file proposal (which the job makes with no Dataverse read and a
/// <c>null</c> current value) is shown old → new and dropped when it equals the current value. <see cref="RecordNumber"/> and
/// <see cref="RecordTitle"/> (task 042, for task 044's confirm card): the record's number and title from the same read, display only
/// (never compared, never written). <see cref="PinnedFields"/> (task 042 fix round 1): the keys of the fields the user typed that were
/// already equal to the current value, so no change was staged; the pre-fill job never proposes them from a file and the card never shows
/// a file row for them (the typed value, "leave it as it is", wins over a file as every typed change does).
/// </summary>
public sealed record RecordUpdateProposal(
    string RecordId,
    string? RowVersion,
    IReadOnlyList<RecordDraftChange> Changes,
    IReadOnlyList<RecordLookupChoice> LookupChoices,
    IReadOnlyList<RecordDraftChange> FileProposals,
    bool? SaveFileToRecord = null,
    IReadOnlyDictionary<string, string?>? CurrentValues = null,
    string? RecordNumber = null,
    string? RecordTitle = null,
    IReadOnlyList<string>? PinnedFields = null);

/// <summary>
/// A draft's metadata entry: what the model staged, the file descriptors, the pre-fill state and, for an update, the proposal.
/// </summary>
/// <param name="DraftId">The draft's id: 32 lowercase hex digits.</param>
/// <param name="Kind">Create or update.</param>
/// <param name="RecordType">The record type key (<c>matter</c> or <c>project</c>, <see cref="RecordFieldSets"/>).</param>
/// <param name="CreatedAtUtc">When the draft was created.</param>
/// <param name="ExpiresAtUtc">When the draft lapses: <see cref="CreatedAtUtc"/> plus the 4 h lifetime. Updates never move it.</param>
/// <param name="Revision">Starts at 1; each update adds 1.</param>
/// <param name="Hints">The plain-word field hints the model gave (FR-01), by field name.</param>
/// <param name="Files">The staged files' descriptors.</param>
/// <param name="PreFill">The pre-fill job's state; <c>null</c> when no pre-fill was requested (no files).</param>
/// <param name="Proposal">An update draft's proposal; <c>null</c> for a create draft.</param>
/// <param name="IdempotencyKeyHash">The hash of the retry key the draft was created under (never the key), so a delete frees it; or <c>null</c>.</param>
public sealed record RecordDraft(
    string DraftId,
    RecordDraftKind Kind,
    string RecordType,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    int Revision,
    IReadOnlyDictionary<string, string> Hints,
    IReadOnlyList<RecordDraftFile> Files,
    RecordPreFillState? PreFill = null,
    RecordUpdateProposal? Proposal = null,
    string? IdempotencyKeyHash = null);

/// <summary>What a new draft is made of (the input of <see cref="RecordDraftStore.CreateAsync"/>).</summary>
/// <param name="Kind">Create or update.</param>
/// <param name="RecordType">The record type key.</param>
/// <param name="Hints">The plain-word field hints; may be empty.</param>
/// <param name="Files">Files to stage (at most 5, 10 MB each, 30 MB in all, FR-02); may be empty.</param>
/// <param name="IdempotencyKey">An optional retry key: the same key from the same caller returns the first draft (FR-01d, FR-10d).</param>
/// <param name="Proposal">An update draft's initial proposal.</param>
public sealed record RecordDraftNew(
    RecordDraftKind Kind,
    string RecordType,
    IReadOnlyDictionary<string, string> Hints,
    IReadOnlyList<RecordDraftFileInput> Files,
    string? IdempotencyKey = null,
    RecordUpdateProposal? Proposal = null);

/// <summary>
/// One staged file's descriptor and bytes (the result of <see cref="RecordDraftStore.GetFileAsync"/>).
/// </summary>
public sealed record RecordDraftFileContent(RecordDraftFile File, byte[] Content);

/// <summary>
/// Whose draft it is: the tenant and the caller's Entra object id, as opaque ids. Both come from the verified token (the caller's
/// <c>tid</c> and <c>oid</c>) or, in the job, from the job payload the tool wrote from them; never from a request argument.
/// </summary>
/// <remarks>
/// <see cref="TryCreate"/> lower-cases both (the GUID canonical form, ADR-044) and refuses any value that is not 1–64 characters of
/// letters, digits, <c>-</c>, <c>_</c> or <c>.</c>: a value holding <c>:</c> could otherwise move the boundary between the parts of
/// a cache key.
/// </remarks>
public sealed record RecordDraftOwner
{
    private RecordDraftOwner(string tenantId, string oid)
    {
        TenantId = tenantId;
        Oid = oid;
    }

    /// <summary>The tenant (<c>tid</c>), lower case.</summary>
    public string TenantId { get; }

    /// <summary>The caller's object id (<c>oid</c>), lower case.</summary>
    public string Oid { get; }

    /// <summary>The owner, or <c>null</c> when either id is missing or not a safe key part.</summary>
    public static RecordDraftOwner? TryCreate(string? tenantId, string? oid)
    {
        var tenant = Canonical(tenantId);
        var caller = Canonical(oid);
        return tenant is null || caller is null ? null : new RecordDraftOwner(tenant, caller);
    }

    private static string? Canonical(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64)
        {
            return null;
        }

        foreach (var c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            {
                return null;
            }
        }

        return value.ToLowerInvariant();
    }
}

/// <summary>The outcome of a store call. A cache fault is <see cref="Unavailable"/>, never an exception.</summary>
public enum RecordDraftOutcome
{
    /// <summary>It worked; <see cref="RecordDraftResult{T}.Value"/> is set (except for Delete).</summary>
    Ok,

    /// <summary>No such draft or file for this caller: an unknown id, another caller's, another tenant's and an expired draft look the same.</summary>
    NotFound,

    /// <summary>The cache failed (unreachable, timed out, refused a write). Nothing is left half-written.</summary>
    Unavailable,

    /// <summary>The files are over the limits (FR-02). Nothing was stored.</summary>
    LimitExceeded,
}

/// <summary>
/// A store method's result: the outcome, the value when Ok, and a stable reason code when it is not.
/// </summary>
/// <typeparam name="T">The value type (<see cref="RecordDraft"/>, <see cref="RecordDraftFileContent"/>, or <see cref="bool"/> for Delete).</typeparam>
public sealed record RecordDraftResult<T>
{
    private RecordDraftResult(RecordDraftOutcome outcome, T? value, string? reasonCode, bool created)
    {
        Outcome = outcome;
        Value = value;
        ReasonCode = reasonCode;
        Created = created;
    }

    /// <summary>What happened.</summary>
    public RecordDraftOutcome Outcome { get; }

    /// <summary>The value, when <see cref="Outcome"/> is Ok.</summary>
    public T? Value { get; }

    /// <summary>The stable reason code of a result that is not Ok (<c>record.draft_store_unavailable</c>, <c>record.draft_not_found</c>, <c>record.files_too_many</c>, <c>record.files_too_large</c>).</summary>
    public string? ReasonCode { get; }

    /// <summary>For Create: <c>true</c> when this call stored a new draft, <c>false</c> when the retry key returned the first one.</summary>
    public bool Created { get; }

    /// <summary>Whether <see cref="Outcome"/> is Ok.</summary>
    public bool IsOk => Outcome == RecordDraftOutcome.Ok;

    internal static RecordDraftResult<T> Ok(T value, bool created = false) => new(RecordDraftOutcome.Ok, value, null, created);

    internal static RecordDraftResult<T> NotFound() =>
        new(RecordDraftOutcome.NotFound, default, RecordDraftStore.NotFoundReasonCode, false);

    internal static RecordDraftResult<T> Unavailable() =>
        new(RecordDraftOutcome.Unavailable, default, RecordDraftStore.UnavailableReasonCode, false);

    internal static RecordDraftResult<T> LimitExceeded(string reasonCode) =>
        new(RecordDraftOutcome.LimitExceeded, default, reasonCode, false);
}
