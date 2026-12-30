using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>What <see cref="ImportBatchSignalClaim.TryClaimAsync"/> answered.</summary>
public enum ImportBatchSignalClaimOutcome
{
    /// <summary>This call holds the signal's lease: act on the signal, renew while working, complete when done.</summary>
    Claimed,

    /// <summary>The consumer completed this signal before: do nothing.</summary>
    Done,

    /// <summary>Another delivery holds an unexpired lease: abandon the message (it is redelivered later); never dead-letter it.</summary>
    Held,
}

/// <summary>What <see cref="ImportBatchSignalClaim.CompleteAsync"/> answered.</summary>
public enum ImportBatchSignalCompleteOutcome
{
    /// <summary>The claim row is Completed: a later delivery answers <see cref="ImportBatchSignalClaimOutcome.Done"/>.</summary>
    Completed,

    /// <summary>This holder no longer holds the lease (taken back, gone, or changed by a taker or another writer on every attempt): nothing was written.</summary>
    LeaseLost,
}

/// <summary>What <see cref="ImportBatchSignalClaim.RenewAsync"/> answered.</summary>
public enum ImportBatchSignalRenewOutcome
{
    /// <summary>The lease start was moved to now; the handle carries the row's new version.</summary>
    Renewed,

    /// <summary>This holder no longer holds the lease (taken back, completed, gone, or changed by a taker or another writer on every attempt): nothing was written.</summary>
    LeaseLost,
}

/// <summary>A held claim: what <see cref="ImportBatchSignalClaim.CompleteAsync"/> and <see cref="ImportBatchSignalClaim.RenewAsync"/> need.</summary>
/// <param name="ClaimId">The claim row's id (<see cref="ImportBatchSignalClaim.ClaimIdFor"/>).</param>
/// <param name="BatchId">The batch the signal is about (for logs).</param>
/// <param name="RowVersion">The row version this holder last read, or null when it read none (a first claim is one create and no read;
/// a take-back is one update and no read). Complete and Renew do not depend on it: they fence on <paramref name="HolderNonce"/> and
/// condition their write on the version they read in the same call.</param>
/// <param name="HolderNonce">This holder's mark on the row (<c>sprk_correlationid</c>): the fence.</param>
public sealed record ImportBatchSignalClaimHandle(Guid ClaimId, Guid BatchId, string? RowVersion, string HolderNonce);

/// <summary>The answer of <see cref="ImportBatchSignalClaim.TryClaimAsync"/>.</summary>
/// <param name="Outcome">Claimed, Done or Held.</param>
/// <param name="HeldSince">For <see cref="ImportBatchSignalClaimOutcome.Held"/>: the holder's lease start (UTC), when the row has one.</param>
/// <param name="Claim">For <see cref="ImportBatchSignalClaimOutcome.Claimed"/>: the handle; null otherwise.</param>
public readonly record struct ImportBatchSignalClaimResult(ImportBatchSignalClaimOutcome Outcome, DateTimeOffset? HeldSince, ImportBatchSignalClaimHandle? Claim);

/// <summary>The answer of <see cref="ImportBatchSignalClaim.RenewAsync"/>.</summary>
/// <param name="Outcome">Renewed or LeaseLost.</param>
/// <param name="Claim">For <see cref="ImportBatchSignalRenewOutcome.Renewed"/>: the handle with the row's new version; null otherwise.</param>
public readonly record struct ImportBatchSignalRenewResult(ImportBatchSignalRenewOutcome Outcome, ImportBatchSignalClaimHandle? Claim);

/// <summary>
/// The receive-side claim of a batch signal (spaarke-data-onboarding-r1 task 063, FR-18, ADR-004 A2 and the project's ADR-004 Path C):
/// a consumer (the rules engine's docket build, task 415) calls <see cref="TryClaimAsync"/> before it acts on a signal and acts only on
/// <see cref="ImportBatchSignalClaimOutcome.Claimed"/>; it renews the lease while it works (<see cref="RenewAsync"/>) and completes the
/// claim when it is done (<see cref="CompleteAsync"/>). The claim is a LEASE, so a signal whose holder vanished (a crash, or a create
/// whose response was lost) is taken back after the lease instead of being skipped for ever.
/// </summary>
/// <remarks>
/// <para><b>The first claim.</b> ONE create of a <c>sprk_processingjob</c> row (job type 8, the batch, key = the signal's key, status In
/// progress, <c>sprk_starteddate</c> = now, <c>sprk_correlationid</c> = this call's fresh GUID nonce) whose PRIMARY ID is derived from
/// the consumer's name plus the key (<see cref="ClaimIdFor"/>). No read before the write and no check-then-set: <c>IIdempotencyService</c>
/// was check-then-set and failed open when this was chosen (fixed in #984), so it is not used (ADR-004). Service Bus duplicate detection is off on these queues. A second create
/// of the same primary id is refused by Dataverse with the DuplicateRecord fault (<c>0x80040237</c>, "Cannot insert duplicate key").</para>
/// <para><b>Duplicate: whose row (uac-r2, 2026-12-13).</b> A claim row's id is a pure function of public values, so a row with that id
/// could have been created by anyone who may create <c>sprk_processingjob</c> rows. On the DuplicateRecord fault the claim reads the row
/// by id and compares <c>createdby</c> with the <c>systemuserid</c> of the identity this service authenticates as
/// (<see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/>: WhoAmI, cached for the connection's life; never a name), and
/// <c>modifiedby</c> with the same id (uac-r2, 2026-12-14: a row someone else edited may carry a status, lease or holder this identity
/// never wrote). A row created or last modified by anyone else, a row with no <c>createdby</c> or no <c>modifiedby</c>, or any fault
/// reading it throws <see cref="ImportBatchSignalClaimException"/> with <see cref="ForeignRowCode"/>: fail closed, never Claimed,
/// Done or Held. The same check runs on the re-read after a lost take-back (a row deleted and recreated by someone else) and on the
/// read of <see cref="CompleteAsync"/> and <see cref="RenewAsync"/> (a foreign row throws; it is not LeaseLost). If the BFF and the job ever claim for the SAME consumer, each
/// sees the other's row as foreign (an explicit two-id set would be needed; not built, no consumer does it).</para>
/// <para><b>Duplicate: the lease.</b> A row this identity created is then answered from its state. Completed (<c>sprk_status</c> 2) is
/// <see cref="ImportBatchSignalClaimOutcome.Done"/>. This call's own nonce (the SDK resent this very create after the first reached
/// Dataverse) is <see cref="ImportBatchSignalClaimOutcome.Claimed"/>. In progress with a lease start less than <see cref="Lease"/> ago is
/// <see cref="ImportBatchSignalClaimOutcome.Held"/>, with the lease start as <c>HeldSince</c>. Otherwise (the lease expired, or the row
/// has no live lease: no start, or a status this class never writes) the call TAKES IT BACK with ONE update conditional on the row version
/// it read (<see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>), writing this call's nonce, a new lease start and In
/// progress. If that update loses the race (the row changed since the read), the call re-reads the row ONCE and answers from the new state
/// with no second take-back: never a loop (a row that still looks expired answers Held, and a redelivery tries again).</para>
/// <para><b>Fencing.</b> The holder nonce is the fence. <see cref="CompleteAsync"/> and <see cref="RenewAsync"/> read the row, answer
/// LeaseLost unless it carries the handle's nonce and is In progress (a row already completed by this holder answers Completed to
/// <see cref="CompleteAsync"/>), and write conditionally on the version they read. If that write finds the version moved, they read
/// and check again (at most 3 attempts, as <c>IntakeRunStore.WriteRunAsync</c>): a renewal racing a completion by the same holder
/// leaves a row that is still this holder's. LeaseLost then means the row is no longer this holder's, or the version moved on every
/// attempt (a taker or another writer). After a take-back the old holder's Complete and Renew answer LeaseLost and write nothing. A lost lease never throws;
/// any other fault propagates.</para>
/// <para><b>Lease columns.</b> The lease start is <c>sprk_starteddate</c> and the state is <c>sprk_status</c> (In progress 1, Completed 2),
/// existing <c>sprk_processingjob</c> columns; completion also stamps <c>sprk_completeddate</c>. No column was added. The lease is
/// <see cref="DefaultLease"/> (30 minutes) unless the consumer passes its own; time comes from the injected <see cref="TimeProvider"/>.</para>
/// <para><b>Faults.</b> Only the typed DuplicateRecord code counts as a duplicate: any other create fault (a timeout, a privilege fault, an
/// alternate-key fault) propagates and claims nothing, so the delivery is retried. The duplicate-id create was measured in DEV 2026-10-16
/// through <c>DataverseServiceClientImpl.CreateAsync</c> (<c>TrackingNumberAllocator</c>, ebilling-r1 task 045; <c>DecisionRecordWriter</c>,
/// 084h-5); Microsoft Learn lists the code as DuplicateRecord ("SQL integrity violation"). Logs carry ids, the signal, the consumer name,
/// the outcome and the code, never the creator's id.</para>
/// <para><b>Identity and ownership.</b> The row is created by the consumer's own identity and records no person. It is a job type 8 row
/// of the batch but never a stage run: its stage is <c>signal-{type}</c> and its key starts with <c>onb-sig:</c>. A reader that lists a
/// batch's job type 8 rows MUST exclude it: <see cref="ImportBatchStageRuns.IsSignalClaim"/> and
/// <see cref="ImportBatchStageRuns.NotASignalClaimFilter"/> are the shared predicate. One claim row per consumer, batch and signal.</para>
/// <para>The key format is the contract's (<c>ImportBatchSignalContract.KeyFor</c>, linked into the BFF and the job). This library
/// cannot reference that file, so a contract test pins the two equal.</para>
/// <para>§11: <i>Existing</i> - <c>sprk_processingjob</c> job type 8, the stage runs' id derivation (<c>ImportBatchStageRuns.RunIdFor</c>)
/// and the fenced conditional write of <c>IntakeRunStore.WriteRunAsync</c> and <c>ImportBatchStageRuns.AdoptAsync</c>, copied here.
/// <i>Extension</i> - the stage-run helper only adopts and completes runs of a stage; a claim is a different row with a different id rule
/// and a create that is allowed to fail. <i>Cost of doing nothing</i> - a redelivered Loaded signal starts the consumer's docket build
/// twice, and (without the lease) a claim whose create response was lost is never built.</para>
/// </remarks>
public partial class ImportBatchSignalClaim
{
    /// <summary>"Cannot insert duplicate key", <c>0x80040237</c> (DuplicateRecord): a create whose primary id is taken.</summary>
    internal const int DuplicateRecordFault = unchecked((int)0x80040237);

    /// <summary>The longest consumer name (it is part of the row's name).</summary>
    public const int MaxConsumerLength = 30;

    /// <summary>The key's prefix; the contract's <c>KeyPrefix</c>.</summary>
    internal const string KeyPrefix = ImportBatchStageRuns.SignalClaimKeyPrefix;

    /// <summary>The stable code (ADR-019) of a claim whose existing row is not provably this process's own: a foreign or missing creator or modifier, or a failed read of the duplicate.</summary>
    public const string ForeignRowCode = "ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW";

    /// <summary>The lease when the consumer passes none: 30 minutes.</summary>
    public static readonly TimeSpan DefaultLease = TimeSpan.FromMinutes(30);

    /// <summary>The lease start (an existing date and time column).</summary>
    private const string StartedColumn = "sprk_starteddate";
    private const string CompletedColumn = "sprk_completeddate";
    private const string CreatedByColumn = "createdby";
    private const string ModifiedByColumn = "modifiedby";
    private const string RowVersionColumn = "versionnumber";

    /// <summary>
    /// How many times <see cref="CompleteAsync"/> and <see cref="RenewAsync"/> read, check and write before they answer LeaseLost on
    /// conflicts alone (the same bound as <c>IntakeRunStore.MaxConcurrencyRetries</c>).
    /// </summary>
    private const int MaxConcurrencyAttempts = 3;

    /// <summary>
    /// What every read of a claim row takes (the duplicate, the re-read after a lost take-back, complete and renew): who created it and
    /// who last modified it (whose row it is), and the lease.
    /// </summary>
    private static readonly string[] DuplicateReadColumns =
        [CreatedByColumn, ModifiedByColumn, ImportBatchStageRuns.CorrelationColumn, ImportBatchStageRuns.StatusColumn, StartedColumn, RowVersionColumn];

    /// <summary>The signal names a consumer may claim: the contract's <c>signalType</c> values.</summary>
    internal static readonly IReadOnlyList<string> SignalTypes = ["Loaded", "Released", "RolledBack"];

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,29}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ConsumerPattern();

    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _time;
    private readonly ILogger<ImportBatchSignalClaim> _logger;

    /// <param name="entities">The Dataverse seam: <see cref="IGenericEntityService.CreateAsync"/> on every claim; on a duplicate fault,
    /// <see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/>, <see cref="IGenericEntityService.RetrieveAsync"/> and, for a
    /// take-back, one <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>. It must model row versions.</param>
    /// <param name="time">The clock the lease start is stamped from and measured against.</param>
    /// <param name="logger">Logs ids, the signal, the consumer name, the outcome and the code only (ADR-015).</param>
    /// <param name="lease">How long a lease lasts from its start or last renewal; <see cref="DefaultLease"/> when null. Each consumer
    /// sets its own and renews well inside it.</param>
    /// <exception cref="ArgumentOutOfRangeException">A lease that is not longer than zero.</exception>
    public ImportBatchSignalClaim(IGenericEntityService entities, TimeProvider time, ILogger<ImportBatchSignalClaim> logger, TimeSpan? lease = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        Lease = lease ?? DefaultLease;
        if (Lease <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lease), "A lease is longer than zero.");
        }
    }

    /// <summary>How long a lease lasts from its start or last renewal.</summary>
    public TimeSpan Lease { get; }

    /// <summary>The signal's idempotency key: <c>onb-sig:{batchId:N}:{loaded|released|rolledback}</c>.</summary>
    /// <exception cref="ArgumentException">An empty batch id, or a signal type that is not <c>Loaded</c>, <c>Released</c> or <c>RolledBack</c> (ordinal).</exception>
    public static string KeyFor(Guid batchId, string signalType)
    {
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("A signal names a batch.", nameof(batchId));
        }

        if (!SignalTypes.Contains(signalType, StringComparer.Ordinal))
        {
            throw new ArgumentException("The signal type is Loaded, Released or RolledBack.", nameof(signalType));
        }

        return string.Concat(KeyPrefix, batchId.ToString("N", CultureInfo.InvariantCulture), ":", signalType.ToLowerInvariant());
    }

    /// <summary>
    /// The claim row's primary id: a name-based GUID (SHA-256, version 5 layout, as <see cref="ImportBatchStageRuns.RunIdFor"/>) of the
    /// consumer's name and the signal key. The same consumer, batch and signal always name the same row.
    /// </summary>
    /// <exception cref="ArgumentException">A consumer name outside <c>^[a-z][a-z0-9-]{0,29}$</c>, or an invalid batch or signal.</exception>
    public static Guid ClaimIdFor(string consumer, Guid batchId, string signalType)
    {
        ValidateConsumer(consumer);
        var key = KeyFor(batchId, signalType);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"onboarding-signal-claim|{consumer}|{key}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    /// <summary>
    /// Claims the signal for <paramref name="consumer"/>: <see cref="ImportBatchSignalClaimOutcome.Claimed"/> (act; the result carries
    /// the handle), <see cref="ImportBatchSignalClaimOutcome.Done"/> (completed before; do nothing) or
    /// <see cref="ImportBatchSignalClaimOutcome.Held"/> (another delivery holds an unexpired lease; abandon the message, never dead-letter
    /// it). The first claim is one create and no read; the remarks give the duplicate path.
    /// </summary>
    /// <param name="consumer">The consumer's stable name (<c>^[a-z][a-z0-9-]{0,29}$</c>), for example <c>rules-docket-build</c>.</param>
    /// <param name="batchId">The batch the signal is about.</param>
    /// <param name="signalType"><c>Loaded</c>, <c>Released</c> or <c>RolledBack</c>: the payload's <c>signalType</c>.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="ArgumentException">An invalid consumer, batch or signal; nothing was written.</exception>
    /// <exception cref="InvalidOperationException">Any create fault other than the duplicate, or a fault of the take-back or its re-read:
    /// the delivery is retried.</exception>
    /// <exception cref="ImportBatchSignalClaimException">The create was refused as a duplicate but the existing row is not provably this
    /// process's own (<see cref="ForeignRowCode"/>): not Claimed, Done or Held.</exception>
    public virtual async Task<ImportBatchSignalClaimResult> TryClaimAsync(string consumer, Guid batchId, string signalType, CancellationToken ct)
    {
        var claimId = ClaimIdFor(consumer, batchId, signalType); // validates all three before any I/O
        var key = KeyFor(batchId, signalType);
        var nonce = Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture); // this call's mark on the row (sprk_correlationid, text 36)

        var claim = new Entity(ImportBatchStageRuns.RunEntity, claimId)
        {
            [ImportBatchStageRuns.NameColumn] = $"Onboarding signal {signalType} {consumer} {batchId:N}",
            [ImportBatchStageRuns.JobTypeColumn] = new OptionSetValue(ImportBatchStageRuns.JobType),
            [ImportBatchStageRuns.StatusColumn] = new OptionSetValue(ImportBatchStageRuns.StatusRunning),
            [ImportBatchStageRuns.BatchColumn] = new EntityReference(ImportBatchStore.EntityName, batchId),
            [ImportBatchStageRuns.StageColumn] = "signal-" + signalType.ToLowerInvariant(),
            [ImportBatchStageRuns.IdempotencyKeyColumn] = key,
            [ImportBatchStageRuns.CorrelationColumn] = nonce,
            [StartedColumn] = _time.GetUtcNow().UtcDateTime,
        };

        try
        {
            await _entities.CreateAsync(claim, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsPrimaryKeyDuplicate(ex) && !ct.IsCancellationRequested)
        {
            return await ResolveDuplicateAsync(claimId, batchId, signalType, consumer, nonce, ct).ConfigureAwait(false);
        }

        return Answer(new ImportBatchSignalClaimResult(ImportBatchSignalClaimOutcome.Claimed, null, new ImportBatchSignalClaimHandle(claimId, batchId, null, nonce)),
            claimId, batchId, signalType, consumer);
    }

    /// <summary>
    /// Completes the claim <paramref name="claim"/> holds: one write, conditional on the row version read in this call and on the row
    /// still carrying the handle's nonce, that sets the status to Completed. <see cref="ImportBatchSignalCompleteOutcome.LeaseLost"/> when
    /// the lease was taken back, the row is gone, or it changed between the read and the write; nothing is written then. A row already
    /// completed by this holder answers Completed again. If the write finds the version moved, the row is read and checked again (3 attempts
    /// at most): LeaseLost only when the row is no longer this holder's or the version moved every time. Never throws for a lost lease;
    /// any other fault propagates.
    /// </summary>
    /// <exception cref="ImportBatchSignalClaimException">The row was not created and last modified by this identity (<see cref="ForeignRowCode"/>).</exception>
    public virtual async Task<ImportBatchSignalCompleteOutcome> CompleteAsync(ImportBatchSignalClaimHandle claim, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claim);

        var self = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        for (var attempt = 1; ; attempt++)
        {
            var row = await ReadOwnRowAsync(claim.ClaimId, claim.BatchId, self, ct).ConfigureAwait(false);
            if (row is not null && IsHeldBy(row, claim) && StatusOf(row) == ImportBatchStageRuns.StatusCompleted)
            {
                return LogLease(claim, ImportBatchSignalCompleteOutcome.Completed);
            }

            if (row is null || !IsHeldBy(row, claim) || StatusOf(row) != ImportBatchStageRuns.StatusRunning || RowVersionOf(row) is not { Length: > 0 } version)
            {
                return LogLease(claim, ImportBatchSignalCompleteOutcome.LeaseLost);
            }

            var write = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [ImportBatchStageRuns.StatusColumn] = new OptionSetValue(ImportBatchStageRuns.StatusCompleted),
                [CompletedColumn] = _time.GetUtcNow().UtcDateTime,
            };

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(ImportBatchStageRuns.RunEntity, claim.ClaimId, version, write, ct).ConfigureAwait(false);
                return LogLease(claim, ImportBatchSignalCompleteOutcome.Completed);
            }
            catch (DBConcurrencyException) when (attempt < MaxConcurrencyAttempts)
            {
                // The row's version moved between the read and the write. It may still be this holder's (a renewal): read and check again.
            }
            catch (DBConcurrencyException)
            {
                return LogLease(claim, ImportBatchSignalCompleteOutcome.LeaseLost); // conflicts every time: a taker or another writer
            }
        }
    }

    /// <summary>
    /// Renews the lease <paramref name="claim"/> holds: the same fenced, conditional write as <see cref="CompleteAsync"/>, moving the lease
    /// start to now; then one read for the row's new version, returned in the handle. <see cref="ImportBatchSignalRenewOutcome.LeaseLost"/>
    /// when the lease was taken back, the claim is completed or gone, or the row changed between the read and the write; nothing is
    /// written then. A moved version is retried as in <see cref="CompleteAsync"/> (3 attempts at most). Never throws for a lost lease;
    /// any other fault propagates.
    /// </summary>
    /// <exception cref="ImportBatchSignalClaimException">The row was not created and last modified by this identity (<see cref="ForeignRowCode"/>).</exception>
    public virtual async Task<ImportBatchSignalRenewResult> RenewAsync(ImportBatchSignalClaimHandle claim, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claim);

        var self = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        for (var attempt = 1; ; attempt++)
        {
            var row = await ReadOwnRowAsync(claim.ClaimId, claim.BatchId, self, ct).ConfigureAwait(false);
            if (row is null || !IsHeldBy(row, claim) || StatusOf(row) != ImportBatchStageRuns.StatusRunning || RowVersionOf(row) is not { Length: > 0 } version)
            {
                return new ImportBatchSignalRenewResult(LogLease(claim, ImportBatchSignalRenewOutcome.LeaseLost), null);
            }

            var write = new Dictionary<string, object>(StringComparer.Ordinal) { [StartedColumn] = _time.GetUtcNow().UtcDateTime };

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(ImportBatchStageRuns.RunEntity, claim.ClaimId, version, write, ct).ConfigureAwait(false);
            }
            catch (DBConcurrencyException) when (attempt < MaxConcurrencyAttempts)
            {
                continue; // The row's version moved between the read and the write; it may still be this holder's (a completion is not): read and check again.
            }
            catch (DBConcurrencyException)
            {
                return new ImportBatchSignalRenewResult(LogLease(claim, ImportBatchSignalRenewOutcome.LeaseLost), null); // a taker or another writer
            }

            // The conditional update returns no version, so the new one is read back (the fence stays the nonce).
            var after = await ReadOwnRowAsync(claim.ClaimId, claim.BatchId, self, ct).ConfigureAwait(false);
            if (after is null || !IsHeldBy(after, claim))
            {
                return new ImportBatchSignalRenewResult(LogLease(claim, ImportBatchSignalRenewOutcome.LeaseLost), null);
            }

            return new ImportBatchSignalRenewResult(LogLease(claim, ImportBatchSignalRenewOutcome.Renewed), claim with { RowVersion = RowVersionOf(after) });
        }
    }

    /// <summary>
    /// The create was refused as a duplicate: <see cref="ImportBatchSignalClaimException"/> unless the existing row is provably this
    /// process's own; then the answer from the row's lease (see the remarks).
    /// </summary>
    private async Task<ImportBatchSignalClaimResult> ResolveDuplicateAsync(Guid claimId, Guid batchId, string signalType, string consumer, string nonce, CancellationToken ct)
    {
        Entity? row;
        Guid self;
        try
        {
            self = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            row = await _entities.RetrieveAsync(ImportBatchStageRuns.RunEntity, claimId, DuplicateReadColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Not the creator's id, and not the fault's text: ids and the code only.
            _logger.LogError("Import batch {BatchId}: claim {ClaimId} for signal {SignalType} exists but could not be read: {Code}", batchId, claimId, signalType, ForeignRowCode);
            throw new ImportBatchSignalClaimException(ForeignRowCode, claimId, ex);
        }

        if (row is null || !IsOwn(row, self))
        {
            throw ForeignRow(claimId, batchId, signalType);
        }

        return await AnswerFromRowAsync(row, self, claimId, batchId, signalType, consumer, nonce, mayTakeBack: true, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Done, Claimed (this call's own nonce), Held (an unexpired lease), or a take-back by ONE conditional update. After a lost take-back
    /// race the row is re-read once and answered with <paramref name="mayTakeBack"/> false: never a second update.
    /// </summary>
    private async Task<ImportBatchSignalClaimResult> AnswerFromRowAsync(
        Entity row, Guid self, Guid claimId, Guid batchId, string signalType, string consumer, string nonce, bool mayTakeBack, CancellationToken ct)
    {
        var status = StatusOf(row);
        var since = LeaseStartOf(row);
        var version = RowVersionOf(row);

        if (status == ImportBatchStageRuns.StatusCompleted)
        {
            return Answer(new ImportBatchSignalClaimResult(ImportBatchSignalClaimOutcome.Done, null, null), claimId, batchId, signalType, consumer);
        }

        if (string.Equals(row.GetAttributeValue<string>(ImportBatchStageRuns.CorrelationColumn), nonce, StringComparison.Ordinal))
        {
            // The SDK resent this very call's create after the first reached Dataverse.
            return Answer(new ImportBatchSignalClaimResult(ImportBatchSignalClaimOutcome.Claimed, null, new ImportBatchSignalClaimHandle(claimId, batchId, version, nonce)),
                claimId, batchId, signalType, consumer);
        }

        var now = _time.GetUtcNow();
        var live = status == ImportBatchStageRuns.StatusRunning && since is { } start && now - start < Lease;
        if (live || !mayTakeBack || version is not { Length: > 0 })
        {
            return Answer(new ImportBatchSignalClaimResult(ImportBatchSignalClaimOutcome.Held, since, null), claimId, batchId, signalType, consumer);
        }

        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [ImportBatchStageRuns.CorrelationColumn] = nonce,
            [StartedColumn] = now.UtcDateTime,
            [ImportBatchStageRuns.StatusColumn] = new OptionSetValue(ImportBatchStageRuns.StatusRunning),
        };

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(ImportBatchStageRuns.RunEntity, claimId, version, write, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            _logger.LogInformation("Import batch {BatchId}: claim {ClaimId} for signal {SignalType}: the take-back lost the race; re-read once", batchId, claimId, signalType);
            var again = await ReadOwnRowAsync(claimId, batchId, self, ct, signalType).ConfigureAwait(false); // the same creator and modifier check: the row may have been replaced
            if (again is null)
            {
                // The row is gone: a redelivery creates it afresh.
                return Answer(new ImportBatchSignalClaimResult(ImportBatchSignalClaimOutcome.Held, null, null), claimId, batchId, signalType, consumer);
            }

            return await AnswerFromRowAsync(again, self, claimId, batchId, signalType, consumer, nonce, mayTakeBack: false, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Import batch {BatchId}: claim {ClaimId} for signal {SignalType}: the lease had expired and was taken back", batchId, claimId, signalType);
        return Answer(new ImportBatchSignalClaimResult(ImportBatchSignalClaimOutcome.Claimed, null, new ImportBatchSignalClaimHandle(claimId, batchId, null, nonce)),
            claimId, batchId, signalType, consumer);
    }

    private ImportBatchSignalClaimResult Answer(ImportBatchSignalClaimResult result, Guid claimId, Guid batchId, string signalType, string consumer)
    {
        _logger.LogInformation("Import batch {BatchId}: signal {SignalType} claim {ClaimId} by {Consumer}: {Outcome}", batchId, signalType, claimId, consumer, result.Outcome);
        return result;
    }

    private T LogLease<T>(ImportBatchSignalClaimHandle claim, T outcome) where T : struct, Enum
    {
        _logger.LogInformation("Import batch {BatchId}: claim {ClaimId}: {Outcome}", claim.BatchId, claim.ClaimId, outcome);
        return outcome;
    }

    /// <summary>
    /// The claim row (<see cref="DuplicateReadColumns"/>), or null when it does not exist (ObjectDoesNotExist); any other fault propagates.
    /// A row that exists but was not created AND last modified by <paramref name="self"/> throws <see cref="ImportBatchSignalClaimException"/>
    /// (<see cref="ForeignRowCode"/>): its status, lease and holder are never trusted.
    /// </summary>
    private async Task<Entity?> ReadOwnRowAsync(Guid claimId, Guid batchId, Guid self, CancellationToken ct, string? signalType = null)
    {
        Entity row;
        try
        {
            row = await _entities.RetrieveAsync(ImportBatchStageRuns.RunEntity, claimId, DuplicateReadColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ImportBatchStore.IsRecordNotFound(ex))
        {
            return null;
        }

        return IsOwn(row, self) ? row : throw ForeignRow(claimId, batchId, signalType);
    }

    /// <summary>True only when <c>createdby</c> AND <c>modifiedby</c> are both present and both are <paramref name="self"/> (a missing one is foreign).</summary>
    private static bool IsOwn(Entity row, Guid self) =>
        self != Guid.Empty && IdOf(row, CreatedByColumn) == self && IdOf(row, ModifiedByColumn) == self;

    private static Guid? IdOf(Entity row, string column) =>
        row.GetAttributeValue<EntityReference>(column)?.Id is { } id && id != Guid.Empty ? id : null;

    /// <summary>Logs the foreign row (ids and the code only, never the other identity's id) and builds the exception to throw.</summary>
    private ImportBatchSignalClaimException ForeignRow(Guid claimId, Guid batchId, string? signalType)
    {
        _logger.LogError("Import batch {BatchId}: claim {ClaimId} (signal {SignalType}) exists and was not created and last modified by this identity: {Code}",
            batchId, claimId, signalType ?? "(unknown)", ForeignRowCode);
        return new ImportBatchSignalClaimException(ForeignRowCode, claimId, null);
    }

    private static bool IsHeldBy(Entity row, ImportBatchSignalClaimHandle claim) =>
        !string.IsNullOrEmpty(claim.HolderNonce)
        && string.Equals(row.GetAttributeValue<string>(ImportBatchStageRuns.CorrelationColumn), claim.HolderNonce, StringComparison.Ordinal);

    private static int? StatusOf(Entity row) => row.GetAttributeValue<OptionSetValue>(ImportBatchStageRuns.StatusColumn)?.Value;

    /// <summary>The lease start as UTC (Dataverse returns UTC; an unspecified kind is taken as UTC).</summary>
    private static DateTimeOffset? LeaseStartOf(Entity row) =>
        row.GetAttributeValue<DateTime?>(StartedColumn) is { } at
            ? new DateTimeOffset(at.Kind == DateTimeKind.Local ? at.ToUniversalTime() : DateTime.SpecifyKind(at, DateTimeKind.Utc), TimeSpan.Zero)
            : null;

    private static string? RowVersionOf(Entity row) =>
        row.RowVersion ?? (row.Contains(RowVersionColumn) ? Convert.ToString(row[RowVersionColumn], CultureInfo.InvariantCulture) : null);

    /// <summary>
    /// True when <paramref name="ex"/> or an inner exception is an <see cref="OrganizationServiceFault"/> (or has one as an inner
    /// fault) with exactly the DuplicateRecord code. The typed code only, never words in a message.
    /// </summary>
    internal static bool IsPrimaryKeyDuplicate(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is FaultException<OrganizationServiceFault> fault)
            {
                for (var detail = fault.Detail; detail is not null; detail = detail.InnerFault)
                {
                    if (detail.ErrorCode == DuplicateRecordFault)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static void ValidateConsumer(string consumer)
    {
        if (string.IsNullOrEmpty(consumer) || !ConsumerPattern().IsMatch(consumer))
        {
            throw new ArgumentException(
                $"A consumer name is lowercase letters, digits and hyphens, starting with a letter, at most {MaxConsumerLength} characters.", nameof(consumer));
        }
    }
}
