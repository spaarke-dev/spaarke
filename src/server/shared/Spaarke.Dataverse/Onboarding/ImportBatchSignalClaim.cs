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
/// <see cref="TryClaimAsync"/> answers false. There is no read before the write and no check-then-set: <c>IIdempotencyService</c> is
/// check-then-set and fails open, so it is not used (ADR-004). Service Bus duplicate detection is off on these queues, so this is the
/// only de-duplication.</para>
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
/// <c>signal-{type}</c>, its key is not a stage run's key, and <c>ImportBatchStageRuns</c> never matches it.</para>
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
    internal const string KeyPrefix = "onb-sig:";

    private const string StartedColumn = "sprk_starteddate";

    /// <summary>The signal names a consumer may claim: the contract's <c>signalType</c> values.</summary>
    internal static readonly IReadOnlyList<string> SignalTypes = ["Loaded", "Released", "RolledBack"];

    [GeneratedRegex("^[a-z][a-z0-9-]{0,29}$", RegexOptions.CultureInvariant)]
    private static partial Regex ConsumerPattern();

    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _time;
    private readonly ILogger<ImportBatchSignalClaim> _logger;

    /// <param name="entities">The Dataverse seam: <see cref="IGenericEntityService.CreateAsync"/> is the only call this class makes.</param>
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
    /// consumer had already claimed it (a duplicate delivery, or a racing instance; do nothing). One create; no read.
    /// </summary>
    /// <param name="consumer">The consumer's stable name (<c>^[a-z][a-z0-9-]{0,29}$</c>), for example <c>rules-docket-build</c>.</param>
    /// <param name="batchId">The batch the signal is about.</param>
    /// <param name="signalType"><c>Loaded</c>, <c>Released</c> or <c>RolledBack</c>: the payload's <c>signalType</c>.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="ArgumentException">An invalid consumer, batch or signal; nothing was written.</exception>
    /// <exception cref="InvalidOperationException">Any create fault other than the duplicate: nothing is claimed, so the delivery is retried.</exception>
    public virtual async Task<bool> TryClaimAsync(string consumer, Guid batchId, string signalType, CancellationToken ct)
    {
        var claimId = ClaimIdFor(consumer, batchId, signalType); // validates all three before any I/O
        var key = KeyFor(batchId, signalType);

        var claim = new Entity(ImportBatchStageRuns.RunEntity, claimId)
        {
            [ImportBatchStageRuns.NameColumn] = $"Onboarding signal {signalType} {consumer} {batchId:N}",
            [ImportBatchStageRuns.JobTypeColumn] = new OptionSetValue(ImportBatchStageRuns.JobType),
            [ImportBatchStageRuns.StatusColumn] = new OptionSetValue(ImportBatchStageRuns.StatusRunning),
            [ImportBatchStageRuns.BatchColumn] = new EntityReference(ImportBatchStore.EntityName, batchId),
            [ImportBatchStageRuns.StageColumn] = "signal-" + signalType.ToLowerInvariant(),
            [ImportBatchStageRuns.IdempotencyKeyColumn] = key,
            [ImportBatchStageRuns.CorrelationColumn] = claimId.ToString("D", CultureInfo.InvariantCulture),
            [StartedColumn] = _time.GetUtcNow().UtcDateTime,
        };

        try
        {
            await _entities.CreateAsync(claim, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsPrimaryKeyDuplicate(ex) && !ct.IsCancellationRequested)
        {
            _logger.LogInformation("Import batch {BatchId}: signal {SignalType} was already claimed by {Consumer}", batchId, signalType, consumer);
            return false;
        }

        _logger.LogInformation("Import batch {BatchId}: signal {SignalType} claimed by {Consumer}", batchId, signalType, consumer);
        return true;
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
