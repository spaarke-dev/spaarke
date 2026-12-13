using System.Globalization;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The receive-side atomic claim of a batch signal (spaarke-data-onboarding-r1 task 063, FR-18, ADR-004 A2 and the project's
/// ADR-004 Path C): a consumer (the rules engine's docket build, task 415) calls <see cref="TryClaimAsync"/> before it acts on a
/// signal, and acts only when the answer is true. Two deliveries of one signal, or two consumers racing, claim it exactly once.
/// </summary>
/// <remarks>
/// <para><b>How it is atomic.</b> The claim is ONE create of a <c>sprk_processingjob</c> row (job type 8, the batch, key = the signal's
/// key) whose PRIMARY ID is derived from the consumer's name plus the key (<see cref="ClaimIdFor"/>). A second create of the same
/// primary id is refused by Dataverse with the DuplicateRecord fault (<c>0x80040237</c>, "Cannot insert duplicate key") and
/// <see cref="TryClaimAsync"/> answers false once the existing row is shown to be one this process's own application user wrote
/// (see "Duplicate" below). There is no read before the write and no check-then-set on the first claim: <c>IIdempotencyService</c> is
/// check-then-set and fails open, so it is not used (ADR-004). Service Bus duplicate detection is off on these queues, so this is the
/// only de-duplication.</para>
/// <para><b>Duplicate (uac-r2, 2026-12-13).</b> A claim row's id is a pure function of public values (consumer, batch, signal), so a
/// row with that id could have been created by anyone who may create <c>sprk_processingjob</c> rows. On the DuplicateRecord fault the
/// claim therefore reads the existing row by id (only <c>createdby</c> and <c>sprk_correlationid</c>) and compares <c>createdby</c> with
/// the <c>systemuserid</c> of the identity this service authenticates as (<see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/>:
/// WhoAmI, cached by the service for the connection's life; never a name). A row created by that identity means "already claimed" (false).
/// A row created by anyone else, a row with no <c>createdby</c>, or any fault reading it throws
/// <see cref="ImportBatchSignalClaimException"/> with <see cref="ForeignRowCode"/>: fail closed, never treated as claimed.
/// The accepted set is the calling process's own application user, so it is the identity of whichever process claims. If the BFF and the
/// job ever claim for the SAME consumer, each sees the other's row as foreign; both application users' ids would then have to be
/// accepted (an explicit two-id set, not built here because no consumer does it). Logs carry ids and the code, never the creator's id.</para>
/// <para><b>Same-call duplicate.</b> Each call writes a fresh nonce (a GUID) in <c>sprk_correlationid</c>. If the SDK resends this very
/// create after the first reached Dataverse (the response was lost), the duplicate fault is this call's own row: its nonce equals the
/// call's, so the call answers true. A nonce of another call answers false.</para>
/// <para><b>What was shown.</b> A create of an existing primary id on a standard table is refused with <c>0x80040237</c>: measured in
/// DEV 2026-10-16 through <c>DataverseServiceClientImpl.CreateAsync</c> (<c>TrackingNumberAllocator</c>, ebilling-r1 task 045, relies on
/// it for two calls racing on one id; <c>DecisionRecordWriter</c>, 084h-5, too). Microsoft Learn lists the code as DuplicateRecord
/// ("SQL integrity violation") but does not say which operation raises it; the one-row-per-primary-key guarantee is the table's SQL
/// primary key. Only the typed fault code counts as "already claimed": any other fault (a timeout, a privilege fault, an alternate-key
/// fault) propagates and claims nothing, so the consumer's delivery is retried.</para>
/// <para><b>Semantics.</b> A claim means "this consumer took the signal". The consumer makes its own work resumable (415 pages and
/// resumes its own job); a redelivery after a crash between the claim and the work answers false. One claim row per consumer, batch
/// and signal: two different consumers each claim the same signal once.</para>
/// <para><b>Identity and ownership.</b> The row is created by the consumer's own identity and records no person (a marker, like
/// <c>ImportBatchStageRuns</c>' run side acts for nobody). It is a job type 8 row of the batch but never a stage run: its stage is
/// <c>signal-{type}</c> and its key starts with <c>onb-sig:</c>, which no stage run's key does. <c>ImportBatchStageRuns</c> never matches
/// it by run id, but a reader that lists a batch's job type 8 rows MUST exclude it: <see cref="ImportBatchStageRuns.IsSignalClaim"/> and
/// <see cref="ImportBatchStageRuns.NotASignalClaimFilter"/> are the shared predicate.</para>
/// <para>The key format is the contract's (<c>ImportBatchSignalContract.KeyFor</c>, linked into the BFF and the job). This library
/// cannot reference that file, so a contract test pins the two equal.</para>
/// <para>§11: <i>Existing</i> - <c>sprk_processingjob</c> job type 8 and the stage runs' id derivation (<c>ImportBatchStageRuns.RunIdFor</c>).
/// <i>Extension</i> - the stage-run helper only creates and adopts runs of a stage; a claim is a different row with a different id rule and
/// a create that is allowed to fail. <i>Cost of doing nothing</i> - a redelivered Loaded signal starts the consumer's docket build twice.</para>
/// </remarks>
public partial class ImportBatchSignalClaim
{
    /// <summary>"Cannot insert duplicate key", <c>0x80040237</c> (DuplicateRecord): a create whose primary id is taken.</summary>
    internal const int DuplicateRecordFault = unchecked((int)0x80040237);

    /// <summary>The longest consumer name (it is part of the row's name).</summary>
    public const int MaxConsumerLength = 30;

    /// <summary>The key's prefix; the contract's <c>KeyPrefix</c>.</summary>
    internal const string KeyPrefix = ImportBatchStageRuns.SignalClaimKeyPrefix;

    /// <summary>The stable code (ADR-019) of a claim whose existing row is not provably this process's own: a foreign creator, no creator, or a failed read.</summary>
    public const string ForeignRowCode = "ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW";

    private const string StartedColumn = "sprk_starteddate";
    private const string CreatedByColumn = "createdby";

    /// <summary>The signal names a consumer may claim: the contract's <c>signalType</c> values.</summary>
    internal static readonly IReadOnlyList<string> SignalTypes = ["Loaded", "Released", "RolledBack"];

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,29}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ConsumerPattern();

    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _time;
    private readonly ILogger<ImportBatchSignalClaim> _logger;

    /// <param name="entities">The Dataverse seam: <see cref="IGenericEntityService.CreateAsync"/> on every call; on a duplicate fault only,
    /// <see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/> and one <see cref="IGenericEntityService.RetrieveAsync"/>.</param>
    /// <param name="time">The clock the claim's start is stamped from.</param>
    /// <param name="logger">Logs the batch id, the signal and the consumer name only (ADR-015).</param>
    public ImportBatchSignalClaim(IGenericEntityService entities, TimeProvider time, ILogger<ImportBatchSignalClaim> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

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
    /// Claims the signal for <paramref name="consumer"/>: true when THIS call created the claim (act on the signal), false when the
    /// consumer had already claimed it (a duplicate delivery, or a racing instance; do nothing). The first claim is one create and no read.
    /// </summary>
    /// <param name="consumer">The consumer's stable name (<c>^[a-z][a-z0-9-]{0,29}$</c>), for example <c>rules-docket-build</c>.</param>
    /// <param name="batchId">The batch the signal is about.</param>
    /// <param name="signalType"><c>Loaded</c>, <c>Released</c> or <c>RolledBack</c>: the payload's <c>signalType</c>.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="ArgumentException">An invalid consumer, batch or signal; nothing was written.</exception>
    /// <exception cref="InvalidOperationException">Any create fault other than the duplicate: nothing is claimed, so the delivery is retried.</exception>
    /// <exception cref="ImportBatchSignalClaimException">The create was refused as a duplicate but the existing row is not provably this
    /// process's own (<see cref="ForeignRowCode"/>): not claimed, and not "already claimed" either.</exception>
    public virtual async Task<bool> TryClaimAsync(string consumer, Guid batchId, string signalType, CancellationToken ct)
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

        _logger.LogInformation("Import batch {BatchId}: signal {SignalType} claimed by {Consumer}", batchId, signalType, consumer);
        return true;
    }

    /// <summary>
    /// The create was refused as a duplicate: true when the existing row is this very call's (an SDK resend), false when it is another
    /// claim by this process's own application user, and <see cref="ImportBatchSignalClaimException"/> in every other case.
    /// </summary>
    private async Task<bool> ResolveDuplicateAsync(Guid claimId, Guid batchId, string signalType, string consumer, string nonce, CancellationToken ct)
    {
        Guid? createdBy;
        string? rowNonce;
        Guid self;
        try
        {
            self = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var row = await _entities.RetrieveAsync(ImportBatchStageRuns.RunEntity, claimId, [CreatedByColumn, ImportBatchStageRuns.CorrelationColumn], ct)
                .ConfigureAwait(false);
            createdBy = row?.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id;
            rowNonce = row?.GetAttributeValue<string>(ImportBatchStageRuns.CorrelationColumn);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Not the creator's id, and not the fault's text: ids and the code only.
            _logger.LogError("Import batch {BatchId}: claim {ClaimId} for signal {SignalType} exists but could not be read: {Code}", batchId, claimId, signalType, ForeignRowCode);
            throw new ImportBatchSignalClaimException(ForeignRowCode, claimId, ex);
        }

        if (createdBy is not { } creator || creator == Guid.Empty || creator != self)
        {
            _logger.LogError("Import batch {BatchId}: claim {ClaimId} for signal {SignalType} exists and was not created by this identity: {Code}", batchId, claimId, signalType, ForeignRowCode);
            throw new ImportBatchSignalClaimException(ForeignRowCode, claimId, null);
        }

        if (string.Equals(rowNonce, nonce, StringComparison.Ordinal))
        {
            _logger.LogInformation("Import batch {BatchId}: signal {SignalType} claimed by {Consumer} (this call's own create, resent)", batchId, signalType, consumer);
            return true;
        }

        _logger.LogInformation("Import batch {BatchId}: signal {SignalType} was already claimed by {Consumer}", batchId, signalType, consumer);
        return false;
    }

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
