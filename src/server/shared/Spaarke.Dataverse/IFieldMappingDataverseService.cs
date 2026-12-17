namespace Spaarke.Dataverse;

/// <summary>
/// Field mapping profile, rule, and record operations.
/// Part of the IDataverseService composite (ISP segregation).
/// </summary>
public interface IFieldMappingDataverseService
{
    Task<FieldMappingProfileEntity[]> QueryFieldMappingProfilesAsync(CancellationToken ct = default);

    Task<FieldMappingProfileEntity?> GetFieldMappingProfileAsync(
        string sourceEntity,
        string targetEntity,
        CancellationToken ct = default);

    Task<FieldMappingRuleEntity[]> GetFieldMappingRulesAsync(
        Guid profileId,
        bool activeOnly = true,
        CancellationToken ct = default);

    /// <summary>
    /// The named columns of one row (an empty dictionary when the row does not exist). Values: a string, a bool, null, a whole
    /// JSON number as a <see cref="long"/> (a choice, a whole number, or a money/decimal value without a fraction) and any other
    /// number as a <see cref="double"/>. A consumer reads a number in BOTH shapes (DI-189; ArchTest
    /// <c>RecordReadNumericMatchGuardTests</c>).
    /// </summary>
    Task<Dictionary<string, object?>> RetrieveRecordFieldsAsync(
        string entityLogicalName,
        Guid recordId,
        string[] fields,
        CancellationToken ct = default);

    Task<Guid[]> QueryChildRecordIdsAsync(
        string childEntityLogicalName,
        string parentLookupField,
        Guid parentRecordId,
        CancellationToken ct = default);

    /// <param name="impersonateSystemUserId">
    /// OPTIONAL Dataverse <c>systemuserid</c> to run the write AS (via <c>MSCRMCallerID</c> impersonation —
    /// effective privileges = intersection of the app user and the impersonated user; honest <c>modifiedby</c>).
    /// Null = app-only (existing callers byte-unchanged). <see cref="Guid.Empty"/> is refused with an
    /// <see cref="ArgumentException"/> before the write is sent (unified-access-control-r2 task 104, fail closed;
    /// the app-only EntitySetName metadata lookup may already have run). It used to be read as app-only, which
    /// silently dropped the caller's row-level security from the write.
    /// Added for the Job B apply path (task 031); the confirming user's identity is threaded here so the field
    /// update is attributed to and gated by them.
    /// </param>
    Task UpdateRecordFieldsAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        CancellationToken ct = default,
        Guid? impersonateSystemUserId = null);

    /// <summary>
    /// Updates fields on an EXISTING record and never creates one. Same app-only PATCH as
    /// <see cref="UpdateRecordFieldsAsync"/>, plus <c>If-Match: *</c>, which turns Dataverse's default
    /// upsert into update-only.
    /// </summary>
    /// <remarks>
    /// <para><b>Why a separate method (unified-access-control-r2 task 130).</b> A Web API PATCH without
    /// <c>If-Match</c> UPSERTS: if the id does not exist, Dataverse creates a row with it. That default is
    /// load-bearing elsewhere (callers that create a row by PATCHing a fresh GUID; <c>InvoiceReviewService</c> did until ebilling-r1 050a) — so
    /// it cannot be changed on <see cref="UpdateRecordFieldsAsync"/>. The recalculate routes must not create:
    /// a matter or project deleted between the authorization check and the rollup write would otherwise come
    /// back as an empty row carrying only derived rollup fields.</para>
    /// </remarks>
    /// <exception cref="KeyNotFoundException">The record does not exist (Dataverse refused the precondition).</exception>
    Task UpdateExistingRecordFieldsAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        CancellationToken ct = default);

    /// <summary>
    /// <see cref="UpdateExistingRecordFieldsAsync(string, Guid, Dictionary{string, object?}, CancellationToken)"/> that can
    /// run AS a Dataverse user (<c>MSCRMCallerID</c> impersonation, the counterpart of
    /// <see cref="UpdateRecordFieldsAsync"/>'s <c>impersonateSystemUserId</c>): <c>If-Match: *</c> AND the impersonation
    /// header, so a write that acts for a person cannot re-create a row deleted since it was checked (#2081).
    /// </summary>
    /// <param name="impersonateSystemUserId">The <c>systemuserid</c> to act as; null = app-only (the same request as the
    /// overload without it). <see cref="Guid.Empty"/> is refused before anything is sent (task 104, fail closed).</param>
    /// <exception cref="KeyNotFoundException">The record does not exist (Dataverse refused the precondition).</exception>
    /// <remarks>An overload, not an optional parameter on the method above: that one is set up in expression trees by
    /// existing tests, which cannot call a method through an optional argument.</remarks>
    Task UpdateExistingRecordFieldsAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        Guid? impersonateSystemUserId,
        CancellationToken ct = default);

    /// <summary>
    /// Updates fields on an existing record ONLY IF it is still at <paramref name="expectedVersion"/> — its
    /// <c>versionnumber</c> as read earlier. Sends <c>If-Match: W/"{expectedVersion}"</c> (a Dataverse row's
    /// ETag is its version number), so a concurrent write in between makes this one fail instead of silently
    /// overwriting it. Never creates.
    /// </summary>
    /// <remarks>
    /// Added by unified-access-control-r2 task 130 for invoice confirm: two concurrent confirms of the same
    /// document each created an invoice and the second link PATCH overwrote the first, orphaning an invoice.
    /// The link is now conditional on the version read in the resume check.
    /// </remarks>
    /// <exception cref="KeyNotFoundException">The record does not exist.</exception>
    /// <exception cref="System.Data.DBConcurrencyException">The record changed since
    /// <paramref name="expectedVersion"/> was read (HTTP 412); nothing was written.</exception>
    Task UpdateRecordFieldsIfUnchangedAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        long expectedVersion,
        CancellationToken ct = default);

    /// <summary>
    /// Creates a row with <paramref name="recordId"/> and NEVER updates one: an app-only PATCH sent only with <c>If-None-Match: *</c>,
    /// which turns Dataverse's default upsert into create-only (spaarke-rules-engine-r1 task 407b, uac-r2 option A). A row that already
    /// holds the id is refused by Dataverse (HTTP 412) and surfaces as <see cref="RecordIdTakenException"/>; nothing is written and nothing
    /// is retried as an update.
    /// </summary>
    /// <exception cref="RecordIdTakenException">A row already holds <paramref name="recordId"/> (HTTP 412); it was not touched.</exception>
    /// <remarks>A default body so a test double that never creates by a fixed id need not implement it; the one implementation is
    /// <c>DataverseWebApiService</c>.</remarks>
    Task CreateRecordFieldsOnlyAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        CancellationToken ct = default) =>
        throw new NotSupportedException("This Dataverse service does not create rows by a fixed id.");

    /// <summary>
    /// The active profile for the (source, target) pair whose purpose key is BLANK, with its rules (spaarke-ip-module-r1 task
    /// 034: a profile with a purpose is never returned here; before task 034 every profile was blank).
    /// </summary>
    Task<FieldMappingProfileEntity?> GetFieldMappingProfileWithRulesAsync(
        string sourceEntity,
        string targetEntity,
        bool activeRulesOnly = true,
        CancellationToken ct = default);

    /// <summary>
    /// spaarke-ip-module-r1 task 034 (FR-20, rules engine D-DK-23): the active profiles for the (source, target) pair whose
    /// purpose key is <paramref name="purposeKey"/> or blank, each with its rules and <see cref="FieldMappingProfileEntity.PurposeKey"/>
    /// set, in the order Dataverse returns them. The caller chooses (the BFF's <c>CreateTimeFieldMapping.SelectProfile</c>: the
    /// purpose's profile, else the blank one). Empty when the pair has neither.
    /// </summary>
    /// <param name="purposeKey">A purpose code from the BFF's closed list: lower-case letters, digits and hyphens only; any other
    /// value is refused with an <see cref="ArgumentException"/> before anything is sent.</param>
    /// <remarks>A default member so a test double of this interface compiles unchanged; the BFF's implementation is
    /// <c>DataverseWebApiService</c>.</remarks>
    Task<FieldMappingProfileEntity[]> GetFieldMappingProfilesForPurposeWithRulesAsync(
        string sourceEntity,
        string targetEntity,
        string purposeKey,
        bool activeRulesOnly = true,
        CancellationToken ct = default) =>
        throw new NotSupportedException(
            $"{GetType().Name} does not read purpose-keyed field mapping profiles; inject DataverseWebApiService.");
}
