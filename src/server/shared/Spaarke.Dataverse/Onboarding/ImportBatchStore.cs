using System.Globalization;
using System.ServiceModel;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>What became of one status transition (<see cref="ImportBatchStore.TransitionAsync(Guid, ImportBatchStatus, string?, IReadOnlyDictionary{string, object}?, CancellationToken)"/>).</summary>
public enum ImportBatchTransitionOutcome
{
    /// <summary>The status and its fields were written.</summary>
    Applied,

    /// <summary>The batch already is in the target status with the same inputs (a repeated, completed transition); nothing was written.</summary>
    NoOp,

    /// <summary>The batch does not exist.</summary>
    NotFound,

    /// <summary>The state machine refuses the move, or the stored status names no known status; nothing was written.</summary>
    WrongState,

    /// <summary>The row changed between the read and the write (a lost race); nothing was written.</summary>
    Changed,
}

/// <summary>The result of one transition. <see cref="Code"/> is the stable error code (ADR-019) when it did not succeed.</summary>
/// <param name="Outcome">What became of it.</param>
/// <param name="From">The status the batch was read in; null when it does not exist or its stored status is unknown.</param>
/// <param name="To">The status asked for.</param>
public sealed record ImportBatchTransitionResult(ImportBatchTransitionOutcome Outcome, ImportBatchStatus? From, ImportBatchStatus To)
{
    /// <summary>True for <see cref="ImportBatchTransitionOutcome.Applied"/> and <see cref="ImportBatchTransitionOutcome.NoOp"/>.</summary>
    public bool Succeeded => Outcome is ImportBatchTransitionOutcome.Applied or ImportBatchTransitionOutcome.NoOp;

    /// <summary>The stable error code of a failed outcome; null on success.</summary>
    public string? Code => Outcome switch
    {
        ImportBatchTransitionOutcome.NotFound => ImportBatchStore.NotFoundCode,
        ImportBatchTransitionOutcome.WrongState => ImportBatchStateMachine.WrongStateCode,
        ImportBatchTransitionOutcome.Changed => ImportBatchStore.ChangedCode,
        _ => null,
    };
}

/// <summary>
/// A batch row as the store read it, with the row version a later conditional write is conditioned on.
/// </summary>
/// <remarks>
/// Only <see cref="ImportBatchStore.ReadAsync"/> builds one: the constructor and every setter are internal, so a caller outside this
/// assembly cannot build a snapshot or change one it was given (<c>snapshot with { Status = ... }</c> does not compile there). The
/// store's state check, run on the snapshot, is therefore always a check of what was read at the row version the write is conditioned on.
/// </remarks>
public sealed record ImportBatchSnapshot
{
    internal ImportBatchSnapshot()
    {
    }

    /// <summary><c>sprk_importbatchid</c>.</summary>
    public Guid Id { get; internal init; }

    /// <summary>The stored status; null when the column is empty or holds a value outside the choice (the store then refuses every move).</summary>
    public ImportBatchStatus? Status { get; internal init; }

    /// <summary><c>sprk_statuschangedon</c>, UTC.</summary>
    public DateTime? StatusChangedOn { get; internal init; }

    /// <summary><c>sprk_failurecode</c>.</summary>
    public string? FailureCode { get; internal init; }

    /// <summary><c>sprk_mappingversion</c>; null means "not set", never 0.</summary>
    public int? MappingVersion { get; internal init; }

    /// <summary><c>sprk_reporthash</c>.</summary>
    public string? ReportHash { get; internal init; }

    /// <summary><c>sprk_approvedmappingversion</c>; null means "not set", never 0.</summary>
    public int? ApprovedMappingVersion { get; internal init; }

    /// <summary><c>sprk_approvedreporthash</c>.</summary>
    public string? ApprovedReportHash { get; internal init; }

    /// <summary><c>sprk_approval</c>: the approval's Decision Record, when set.</summary>
    public Guid? ApprovalId { get; internal init; }

    /// <summary><c>sprk_triggerpolicy</c>: the canonical expanded trigger policy the job wrote at validate (D-ON-23).</summary>
    public string? TriggerPolicy { get; internal init; }

    /// <summary><c>sprk_triggerpolicyhash</c>: the hash of the policy the approval covered; set at approval, cleared by a re-map.</summary>
    public string? TriggerPolicyHash { get; internal init; }

    /// <summary><c>sprk_baselinepasscompletedon</c>, UTC: when the baseline pass finished; null until it has.</summary>
    public DateTime? BaselinePassCompletedOn { get; internal init; }

    /// <summary><c>sprk_baselinedcount</c> (N): rows the baseline pass baselined; null means "not set", never 0.</summary>
    public int? BaselinedCount { get; internal init; }

    /// <summary><c>sprk_willraisecount</c> (M): rows that will raise after release; null means "not set", never 0.</summary>
    public int? WillRaiseCount { get; internal init; }

    /// <summary>The row version (<c>versionnumber</c>) the read saw; null when the read returned none.</summary>
    public string? RowVersion { get; internal init; }

    /// <summary>The extra columns the caller asked <see cref="ImportBatchStore.ReadAsync"/> for, by logical name, as stored (lookups as ids, choices as option values).</summary>
    public IReadOnlyDictionary<string, object?> Extra { get; internal init; } = new Dictionary<string, object?>();

    /// <summary>
    /// True when the batch's approval is linked and its approved mapping version, report hash and trigger policy still equal its own
    /// (<see cref="ImportBatchStateMachine.ApprovedFieldsMatch"/>).
    /// </summary>
    public bool ApprovedFieldsMatch =>
        ImportBatchStateMachine.ApprovedFieldsMatch(
            MappingVersion, ApprovedMappingVersion, ReportHash, ApprovedReportHash, TriggerPolicy, TriggerPolicyHash, ApprovalId);
}

/// <summary>
/// The one writer of an onboarding batch's status (spec FR-02, ADR-017). Every transition is one conditional update on the row
/// version (<c>ConcurrencyBehavior.IfRowVersionMatches</c>) that sets the status and <c>sprk_statuschangedon</c> together, so two
/// writers cannot both move the same batch, and a lost race is reported, never overwritten.
/// </summary>
/// <remarks>
/// <para><b>Rules.</b> The move must be allowed by <see cref="ImportBatchStateMachine"/>. A repeated, completed transition whose
/// inputs (the <c>fields</c>, or the failure code of a move to Failed) equal what is stored, an empty set included, is a no-op success
/// (<see cref="ImportBatchTransitionOutcome.NoOp"/>, ADR-017: Approved to Approved with the same approved hash and version; a bare
/// retry of Loading to Loaded). A repeat of a CLAIM (<see cref="ImportBatchStateMachine.IsClaim"/>: Loading) is never a no-op,
/// whatever its inputs: it is refused, so two runners can never both claim the load. A self-move the machine allows (Staged to
/// Staged, Validated to Validated) is a real move and is written. A row that changed since it was read gives
/// <see cref="ImportBatchTransitionOutcome.Changed"/> (<see cref="ChangedCode"/>); the store never retries a lost race, because the
/// caller's decision was made on the version it read.</para>
/// <para><b>Failure code.</b> A move to Failed requires a stable code (<c>sprk_failurecode</c>: a code, never a message). Leaving
/// Failed clears it. <b>Voiding.</b> Approved to Staged (a re-map) clears the approved mapping version, the approved report hash, the
/// approved trigger policy hash and the approval link in the same write, so a stale approval cannot outlive the report it covered; the Decision Record itself is
/// append-only and untouched.</para>
/// <para><b>Release (D-ON-23).</b> Baselining to Released needs the baseline pass to have completed and the caller to supply, in
/// <c>fields</c>, the counts it confirmed (<see cref="BaselinedCountColumn"/> N and <see cref="WillRaiseCountColumn"/> M); both must
/// equal the stored counts, else the move is refused as a wrong state and nothing is written. Verified to Baselining (a new pass,
/// also after a failed load re-ran) clears the pass time and both counts in the same write, so a release can never confirm against
/// an earlier pass.</para>
/// <para><b>Writer split (task 011, D-ON-23).</b> The status and its time are the only columns this store writes by itself. The caller adds
/// the columns its own role writes through <c>fields</c>, each only on the move that writes it (<see cref="ValidateColumnsForMove"/>):
/// the mapping version, the report hash and the stored trigger policy only on a move into Validated (the job at validate); the
/// approved mapping version, the approved report hash, the approval link and the approved policy hash only on Validated to Approved
/// and its repeat (the BFF at approve). The status, its time, the failure code, <c>ownerid</c> and the policy request (written by its
/// own route, task 048, never with a status move) are never accepted. A column supplied on a move it does not belong to throws, and
/// nothing is written. No content: only ids, codes, hashes and counts reach a column (ADR-015).</para>
/// </remarks>
public class ImportBatchStore
{
    /// <summary>The stable code of a batch that does not exist (ADR-019).</summary>
    public const string NotFoundCode = "ONBOARDING_BATCH_NOT_FOUND";

    /// <summary>The stable code of a lost race: the row changed between the read and the write (ADR-019).</summary>
    public const string ChangedCode = "ONBOARDING_BATCH_CHANGED";

    /// <summary>The batch table.</summary>
    public const string EntityName = "sprk_importbatch";

    /// <summary><c>sprk_batchstatus</c>.</summary>
    public const string StatusColumn = "sprk_batchstatus";

    /// <summary><c>sprk_statuschangedon</c>.</summary>
    public const string StatusChangedOnColumn = "sprk_statuschangedon";

    /// <summary><c>sprk_failurecode</c> (text, 100).</summary>
    public const string FailureCodeColumn = "sprk_failurecode";

    /// <summary><c>sprk_mappingversion</c>.</summary>
    public const string MappingVersionColumn = "sprk_mappingversion";

    /// <summary><c>sprk_reporthash</c>.</summary>
    public const string ReportHashColumn = "sprk_reporthash";

    /// <summary><c>sprk_approvedmappingversion</c>.</summary>
    public const string ApprovedMappingVersionColumn = "sprk_approvedmappingversion";

    /// <summary><c>sprk_approvedreporthash</c>.</summary>
    public const string ApprovedReportHashColumn = "sprk_approvedreporthash";

    /// <summary><c>sprk_approval</c>.</summary>
    public const string ApprovalColumn = "sprk_approval";

    /// <summary><c>sprk_triggerpolicy</c> (D-ON-23).</summary>
    public const string TriggerPolicyColumn = "sprk_triggerpolicy";

    /// <summary><c>sprk_triggerpolicyhash</c> (D-ON-23).</summary>
    public const string TriggerPolicyHashColumn = "sprk_triggerpolicyhash";

    /// <summary><c>sprk_triggerpolicyrequest</c> (D-ON-23): the operator's policy request, written by task 048's route, never with a status move.</summary>
    public const string TriggerPolicyRequestColumn = "sprk_triggerpolicyrequest";

    /// <summary><c>ownerid</c>: never written by a status move (the owner is the resolver's, set at create).</summary>
    public const string OwnerColumn = "ownerid";

    /// <summary><c>sprk_baselinepasscompletedon</c> (D-ON-23).</summary>
    public const string BaselinePassCompletedOnColumn = "sprk_baselinepasscompletedon";

    /// <summary><c>sprk_baselinedcount</c> (N, D-ON-23).</summary>
    public const string BaselinedCountColumn = "sprk_baselinedcount";

    /// <summary><c>sprk_willraisecount</c> (M, D-ON-23).</summary>
    public const string WillRaiseCountColumn = "sprk_willraisecount";

    /// <summary>The longest failure code the column holds.</summary>
    public const int MaxFailureCodeLength = 100;

    private const string RowVersionColumn = "versionnumber";

    /// <summary>The ObjectDoesNotExist fault code (0x80040217) as a signed 32-bit integer.</summary>
    private const int ObjectDoesNotExistErrorCode = -2147220969;

    private static readonly string[] CoreColumns =
    [
        StatusColumn, StatusChangedOnColumn, FailureCodeColumn, MappingVersionColumn, ReportHashColumn,
        ApprovedMappingVersionColumn, ApprovedReportHashColumn, ApprovalColumn, TriggerPolicyColumn, TriggerPolicyHashColumn,
        BaselinePassCompletedOnColumn, BaselinedCountColumn, WillRaiseCountColumn, RowVersionColumn,
    ];

    /// <summary>
    /// The columns a caller can never supply on any move: the status, its time and the failure code (the store writes them), the
    /// owner (the resolver's, set at create) and the policy request (task 048's route writes it, never with a status move).
    /// </summary>
    private static readonly HashSet<string> ReservedColumns =
        new([StatusColumn, StatusChangedOnColumn, FailureCodeColumn, OwnerColumn, TriggerPolicyRequestColumn], StringComparer.Ordinal);

    /// <summary>The columns a re-map clears (Approved to Staged): the approved fields, the approval link and the approved policy hash.</summary>
    private static readonly string[] ApprovalColumns =
        [ApprovedMappingVersionColumn, ApprovedReportHashColumn, ApprovalColumn, TriggerPolicyHashColumn];

    /// <summary>The columns the job writes at validate: accepted only on a move into Validated (from Staged or Validated).</summary>
    private static readonly string[] ValidateColumns = [MappingVersionColumn, ReportHashColumn, TriggerPolicyColumn];

    /// <summary>The columns a new baseline pass starts from empty (Verified to Baselining clears them).</summary>
    private static readonly string[] BaselinePassColumns = [BaselinePassCompletedOnColumn, BaselinedCountColumn, WillRaiseCountColumn];

    /// <summary>The whole-number count columns: written as <see cref="int"/>, refused outside 0 to <see cref="int.MaxValue"/>.</summary>
    private static readonly string[] CountColumns = [BaselinedCountColumn, WillRaiseCountColumn];

    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _time;
    private readonly ILogger<ImportBatchStore> _logger;

    /// <param name="entities">The Dataverse seam. It must model row versions: <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>.</param>
    /// <param name="time">The clock <c>sprk_statuschangedon</c> is stamped from.</param>
    /// <param name="logger">Logs ids and statuses only.</param>
    public ImportBatchStore(IGenericEntityService entities, TimeProvider time, ILogger<ImportBatchStore> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Reads the batch, with the row version a later <see cref="TransitionAsync(ImportBatchSnapshot, ImportBatchStatus, string?, IReadOnlyDictionary{string, object}?, CancellationToken)"/>
    /// is conditioned on. Null when the batch does not exist; any other read fault propagates.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="extraColumns">Further columns to read (for example the ones a repeated transition is compared on).</param>
    /// <param name="ct">Cancellation.</param>
    public virtual async Task<ImportBatchSnapshot?> ReadAsync(Guid batchId, IEnumerable<string>? extraColumns, CancellationToken ct)
    {
        var extras = (extraColumns ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal).ToList();
        var columns = CoreColumns.Concat(extras.Where(c => !CoreColumns.Contains(c, StringComparer.Ordinal))).ToArray();

        Entity row;
        try
        {
            row = await _entities.RetrieveAsync(EntityName, batchId, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRecordNotFound(ex))
        {
            return null;
        }

        if (row is null)
        {
            return null;
        }

        var statusValue = row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
        return new ImportBatchSnapshot
        {
            Id = batchId,
            Status = ImportBatchStatuses.TryFromOptionValue(statusValue, out var status) ? status : null,
            StatusChangedOn = row.GetAttributeValue<DateTime?>(StatusChangedOnColumn),
            FailureCode = row.GetAttributeValue<string>(FailureCodeColumn),
            MappingVersion = row.GetAttributeValue<int?>(MappingVersionColumn),
            ReportHash = row.GetAttributeValue<string>(ReportHashColumn),
            ApprovedMappingVersion = row.GetAttributeValue<int?>(ApprovedMappingVersionColumn),
            ApprovedReportHash = row.GetAttributeValue<string>(ApprovedReportHashColumn),
            ApprovalId = row.GetAttributeValue<EntityReference>(ApprovalColumn)?.Id,
            TriggerPolicy = row.GetAttributeValue<string>(TriggerPolicyColumn),
            TriggerPolicyHash = row.GetAttributeValue<string>(TriggerPolicyHashColumn),
            BaselinePassCompletedOn = row.GetAttributeValue<DateTime?>(BaselinePassCompletedOnColumn),
            BaselinedCount = row.GetAttributeValue<int?>(BaselinedCountColumn),
            WillRaiseCount = row.GetAttributeValue<int?>(WillRaiseCountColumn),
            RowVersion = row.RowVersion
                ?? (row.Contains(RowVersionColumn) ? Convert.ToString(row[RowVersionColumn], CultureInfo.InvariantCulture) : null),
            Extra = extras.ToDictionary(c => c, c => row.Contains(c) ? Normalize(row[c]) : null, StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// Moves the batch to <paramref name="target"/>: reads it, then writes conditionally on the version that read saw. A write
    /// that follows a decision the caller made on an earlier read uses the snapshot overload instead.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="target">The status asked for.</param>
    /// <param name="failureCode">The stable code for a move to Failed (required there, refused elsewhere).</param>
    /// <param name="fields">Further columns written in the same update, each only on the move it belongs to (see the class remarks);
    /// never the status, its time, the failure code, the owner or the policy request.</param>
    /// <param name="ct">Cancellation.</param>
    public virtual async Task<ImportBatchTransitionResult> TransitionAsync(
        Guid batchId, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields, CancellationToken ct)
    {
        ValidateInputs(target, failureCode, fields);
        var snapshot = await ReadAsync(batchId, fields?.Keys, ct).ConfigureAwait(false);
        return snapshot is null
            ? new ImportBatchTransitionResult(ImportBatchTransitionOutcome.NotFound, null, target)
            : await TransitionAsync(snapshot, target, failureCode, fields, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves the batch to <paramref name="target"/> only while its row version is still <paramref name="snapshot"/>'s: the write
    /// the caller's decision was made on. A snapshot read with <c>fields</c>' columns in <c>extraColumns</c> lets a repeated,
    /// completed transition be recognised.
    /// </summary>
    /// <exception cref="InvalidOperationException">The snapshot carries no row version: the write cannot be conditional, and is never made unconditionally.</exception>
    public virtual async Task<ImportBatchTransitionResult> TransitionAsync(
        ImportBatchSnapshot snapshot, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateInputs(target, failureCode, fields);

        if (snapshot.Status is not { } from)
        {
            _logger.LogWarning("Import batch {BatchId}: stored status is empty or unknown; move to {Target} refused", snapshot.Id, target);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, null, target);
        }

        var check = ImportBatchStateMachine.Check(from, target, snapshot.ApprovedFieldsMatch, BaselineConfirmed(snapshot, fields));
        var isRepeat = from == target && !check.Allowed;
        if (!check.Allowed && !isRepeat)
        {
            _logger.LogInformation("Import batch {BatchId}: move {From} to {Target} refused ({Code})", snapshot.Id, from, target, check.Code);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, from, target);
        }

        // A column that belongs to another move is refused before anything is decided on it, a repeat's no-op included.
        ValidateColumnsForMove(from, target, fields);

        if (isRepeat)
        {
            // A completed transition, repeated: the same inputs are a success that writes nothing; different inputs, or a repeated
            // claim, are a wrong state.
            return RepeatsCompletedTransition(snapshot, target, failureCode, fields)
                ? new ImportBatchTransitionResult(ImportBatchTransitionOutcome.NoOp, from, target)
                : new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, from, target);
        }

        if (string.IsNullOrWhiteSpace(snapshot.RowVersion))
        {
            throw new InvalidOperationException(
                $"Import batch {snapshot.Id}: no row version was read; the status is never written unconditionally.");
        }

        var write = BuildWrite(from, target, failureCode, fields);
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(EntityName, snapshot.Id, snapshot.RowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation("Import batch {BatchId}: changed since it was read; move {From} to {Target} not applied", snapshot.Id, from, target);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Changed, from, target);
        }

        _logger.LogInformation("Import batch {BatchId}: {From} to {Target}", snapshot.Id, from, target);
        return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Applied, from, target);
    }

    private Dictionary<string, object> BuildWrite(
        ImportBatchStatus from, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields)
    {
        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [StatusColumn] = new OptionSetValue((int)target),
            [StatusChangedOnColumn] = _time.GetUtcNow().UtcDateTime,
        };

        if (target == ImportBatchStatus.Failed)
        {
            write[FailureCodeColumn] = failureCode!;
        }
        else if (from == ImportBatchStatus.Failed)
        {
            write[FailureCodeColumn] = DBNull.Value;
        }

        if (from == ImportBatchStatus.Approved && target == ImportBatchStatus.Staged)
        {
            // A re-map voids the approval (ValidateColumnsForMove refused its columns in fields).
            foreach (var column in ApprovalColumns)
            {
                write[column] = DBNull.Value;
            }
        }

        if (from == ImportBatchStatus.Verified && target == ImportBatchStatus.Baselining)
        {
            // A new baseline pass starts from nothing: a release confirms only the counts of the pass that ran after this move.
            foreach (var column in BaselinePassColumns)
            {
                write[column] = DBNull.Value;
            }
        }

        if (fields is not null)
        {
            foreach (var (column, value) in fields)
            {
                write[column] = CountColumns.Contains(column, StringComparer.Ordinal) ? WholeNumberCount(column, value) : value;
            }
        }

        return write;
    }

    /// <summary>
    /// Refuses (throws) a column supplied on a move it does not belong to: the validate columns outside a move into Validated, the
    /// approval columns outside Validated to Approved and its repeat, and the baseline pass's columns on Verified to Baselining (that move
    /// clears them). Nothing is written then.
    /// </summary>
    private static void ValidateColumnsForMove(ImportBatchStatus from, ImportBatchStatus target, IReadOnlyDictionary<string, object>? fields)
    {
        if (fields is not { Count: > 0 })
        {
            return;
        }

        var validates = target == ImportBatchStatus.Validated && from is ImportBatchStatus.Staged or ImportBatchStatus.Validated;
        var approves = target == ImportBatchStatus.Approved && from is ImportBatchStatus.Validated or ImportBatchStatus.Approved;
        var startsPass = from == ImportBatchStatus.Verified && target == ImportBatchStatus.Baselining;

        foreach (var column in fields.Keys)
        {
            var refused =
                (!validates && ValidateColumns.Contains(column, StringComparer.Ordinal))
                || (!approves && ApprovalColumns.Contains(column, StringComparer.Ordinal))
                || (startsPass && BaselinePassColumns.Contains(column, StringComparer.Ordinal));
            if (refused)
            {
                throw new ArgumentException(
                    $"The column {column} is not written by a move from {from} to {target}; it cannot be supplied there.", nameof(fields));
            }
        }
    }

    /// <summary>A count as the whole-number column holds it (<see cref="int"/>); anything else, or a value outside 0 to int.MaxValue, throws.</summary>
    private static int WholeNumberCount(string column, object value) =>
        Normalize(value) is long count and >= 0 and <= int.MaxValue
            ? (int)count
            : throw new ArgumentException($"The column {column} holds a whole number from 0 to {int.MaxValue}.", nameof(value));

    /// <summary>
    /// For Baselining to Released: whether the pass completed and the counts the caller supplied in <paramref name="fields"/>
    /// (<see cref="BaselinedCountColumn"/> N, <see cref="WillRaiseCountColumn"/> M) equal the stored ones. A count that is absent or
    /// not a whole number is not confirmed.
    /// </summary>
    private static bool BaselineConfirmed(ImportBatchSnapshot snapshot, IReadOnlyDictionary<string, object>? fields) =>
        ImportBatchStateMachine.BaselineConfirmed(
            snapshot.BaselinePassCompletedOn, snapshot.BaselinedCount, snapshot.WillRaiseCount,
            SuppliedCount(fields, BaselinedCountColumn), SuppliedCount(fields, WillRaiseCountColumn));

    private static int? SuppliedCount(IReadOnlyDictionary<string, object>? fields, string column) =>
        fields is not null && fields.TryGetValue(column, out var value) && Normalize(value) is long count and >= 0 and <= int.MaxValue
            ? (int)count
            : null;

    private static bool RepeatsCompletedTransition(
        ImportBatchSnapshot snapshot, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields)
    {
        if (!ImportBatchStateMachine.IsEnterable(target))
        {
            return false; // nothing moves a batch into this status (Draft), so there is no completed transition to repeat
        }

        if (ImportBatchStateMachine.IsClaim(target))
        {
            // Loading to Loading is a second claim of the load, not a retry, whatever it carries: two runners must never both
            // believe they own the load.
            return false;
        }

        if (target == ImportBatchStatus.Failed && !string.Equals(snapshot.FailureCode, failureCode, StringComparison.Ordinal))
        {
            return false;
        }

        if (fields is not { Count: > 0 })
        {
            // Nothing to compare, and the batch already is where the move leads: a bare retry (Loading to Loaded) converges.
            return true;
        }

        foreach (var (column, value) in fields)
        {
            var stored = StoredValue(snapshot, column, out var known);
            if (!known || !Equals(stored, Normalize(value)))
            {
                return false;
            }
        }

        return true;
    }

    private static object? StoredValue(ImportBatchSnapshot snapshot, string column, out bool known)
    {
        known = true;
        switch (column)
        {
            case MappingVersionColumn: return Normalize(snapshot.MappingVersion);
            case ReportHashColumn: return snapshot.ReportHash;
            case ApprovedMappingVersionColumn: return Normalize(snapshot.ApprovedMappingVersion);
            case ApprovedReportHashColumn: return snapshot.ApprovedReportHash;
            case ApprovalColumn: return snapshot.ApprovalId;
            case TriggerPolicyColumn: return snapshot.TriggerPolicy;
            case TriggerPolicyHashColumn: return snapshot.TriggerPolicyHash;
            case BaselinedCountColumn: return Normalize(snapshot.BaselinedCount);
            case WillRaiseCountColumn: return Normalize(snapshot.WillRaiseCount);
        }

        if (snapshot.Extra.TryGetValue(column, out var extra))
        {
            return extra;
        }

        known = false;
        return null;
    }

    /// <summary>One comparable form of a stored or supplied value: choices as option values, lookups as ids, integers as long, nulls as null.</summary>
    private static object? Normalize(object? value) => value switch
    {
        null or DBNull => null,
        OptionSetValue option => (long)option.Value,
        EntityReference reference => reference.Id,
        int or short or byte or long or uint or ushort => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        _ => value,
    };

    private static void ValidateInputs(ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields)
    {
        if (!Enum.IsDefined(target))
        {
            throw new ArgumentOutOfRangeException(nameof(target), "Not an onboarding batch status.");
        }

        if (target == ImportBatchStatus.Failed)
        {
            if (string.IsNullOrWhiteSpace(failureCode) || failureCode.Length > MaxFailureCodeLength)
            {
                throw new ArgumentException(
                    $"A move to Failed needs a stable failure code of 1 to {MaxFailureCodeLength} characters.", nameof(failureCode));
            }
        }
        else if (failureCode is not null)
        {
            throw new ArgumentException("A failure code goes only with a move to Failed.", nameof(failureCode));
        }

        if (fields is not null && fields.Keys.FirstOrDefault(ReservedColumns.Contains) is { } reserved)
        {
            throw new ArgumentException($"The column {reserved} is never written by a status move; it cannot be supplied.", nameof(fields));
        }
    }

    /// <summary>True for Dataverse's ObjectDoesNotExist fault, or an exception wrapping it. A timeout or an authorization fault is not "not found".</summary>
    internal static bool IsRecordNotFound(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is FaultException<OrganizationServiceFault> fault && fault.Detail?.ErrorCode == ObjectDoesNotExistErrorCode)
            {
                return true;
            }
        }

        return false;
    }
}
