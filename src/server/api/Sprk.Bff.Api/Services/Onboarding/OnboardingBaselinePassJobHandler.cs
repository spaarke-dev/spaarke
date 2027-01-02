using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary><see cref="SignalBaseline.BaselineBatchAsync"/>, as the pass calls it.</summary>
public delegate Task<SignalBaselineResult> BatchBaseline(
    ImportTriggerPolicy policy, string policyHash, Guid batchId, string? cursor, int cap, CancellationToken ct);

/// <summary>One page of a baseline pass: the whole payload of its message. Ids, the hash, the cursor (a policy code), numbers and a time.</summary>
/// <param name="RunId">The stage run of the pass (<see cref="ImportBatchStageRuns.BaselineStage"/>).</param>
/// <param name="BatchId">The batch.</param>
/// <param name="PolicyHash">The hash of the trigger policy the pass was started for.</param>
/// <param name="Page">The page, from 1. Run and page are the key of the message, which a copy keeps.</param>
/// <param name="Cursor">Where the call goes on; null to start from the first policy.</param>
/// <param name="Attempt">The attempt of this page, from 1.</param>
/// <param name="WaitingSince">When the page first had to wait for another Signal evaluation (UTC).</param>
public sealed record OnboardingBaselinePage(
    Guid RunId, Guid BatchId, string PolicyHash, int Page = 1, string? Cursor = null, int Attempt = 1, DateTime? WaitingSince = null);

/// <summary>
/// The file of a baseline pass, for a person to check before the batch is released. Policy codes, ids, numbers and times only: no name, title,
/// value or reason. M covers every record, not only those of the batch, and N and M can hold the same hit.
/// </summary>
/// <param name="SchemaVersion">1.</param>
/// <param name="BatchVersion">The batch's row version that the numbers are for.</param>
/// <param name="CountedOn">When the call that counted began.</param>
/// <param name="N">Hits that are not live and whose latest Signal stands as Baselined.</param>
/// <param name="M">At most how many hits raise a Signal once the rows count.</param>
/// <param name="Refused">Hits that are not live and that the writer refused.</param>
/// <param name="PassedOver">The codes of the enabled policies that no pass evaluates here.</param>
/// <param name="PastDue">Past-due items that were baselined.</param>
/// <param name="LiveButBaselined">Live hits of the batch's rows whose latest Signal stands as Baselined.</param>
internal sealed record OnboardingBaselineFile(
    int SchemaVersion, Guid BatchId, Guid RunId, string PolicyHash, string BatchVersion, DateTime CountedOn, int N, int M, int Refused,
    IReadOnlyList<string> PassedOver, IReadOnlyList<SignalBaselineItem> PastDue, IReadOnlyList<SignalBaselineItem> LiveButBaselined);

/// <summary>
/// The baseline pass of an import batch that is being released (spaarke-data-onboarding-r1 task 045): one message a page, until a call from the
/// first policy on counts N and M; it stores the file and the counts and stops. The batch stays in Baselining: a person confirms (task 062).
/// </summary>
/// <remarks>
/// <para><b>State.</b> The run's row (<see cref="ImportBatchBaselineProgress"/>). An ended run ends every later message, and a page that is done
/// ends every copy of it. At the end of a page the nightly run is looked after, the next page is sent, and only then the page is marked done: a
/// process that stops in between repeats a step and leaves none out.</para>
/// <para><b>Repeating a call</b> writes no Signal twice (<see cref="SignalBaseline"/>), and the counts are of one call, never a sum.</para>
/// <para><b>The batch.</b> Nothing locks it. Each message compares its status and the hash of its policy, the call compares its row version, and
/// the counts are stored on the version they were counted for. The handler writes the batch's row nowhere else.</para>
/// <para><b>Every open run ends.</b> A page has a limit of attempts and of waiting; the last delivery of its message ends the run; and a run
/// whose message was lost can be ended by a person (<see cref="ImportBatchStageRuns.HasNoProgress"/>).</para>
/// <para><b>Placement (ADR-004, ADR-052).</b> A queue handler in the BFF, where the Signal rules and their writer are. No timer, no host of its
/// own.</para>
/// <para>§11: <i>Existing</i> - <see cref="SignalEvaluationTriggerHandler"/> evaluates one subject. <i>Extension</i> - it has no batch, no pages and no
/// counts. <i>Cost of doing nothing</i> - a release has nothing to confirm, or raises a Signal for every old condition.</para>
/// </remarks>
public sealed class OnboardingBaselinePassJobHandler : IJobHandler
{
    /// <summary>The job type of a page.</summary>
    public const string JobTypeName = "OnboardingBaselinePass";

    /// <summary><see cref="OnboardingAdminOptions.BaselineCap"/> is not set.</summary>
    public const string NotConfiguredCode = "ONBOARDING_BASELINE_NOT_CONFIGURED";

    /// <summary>The batch's policy is not the one the pass was started for.</summary>
    public const string PolicyChangedCode = "ONBOARDING_TRIGGER_POLICY_CHANGED";

    /// <summary>The batch changed after the pass had written Signals, or before its counts were stored.</summary>
    public const string StoppedCode = "ONBOARDING_BASELINE_STOPPED";

    /// <summary>The person who releases is not set, is not the person of the run, or is no enabled person.</summary>
    public const string NoPersonCode = "ONBOARDING_BASELINE_NO_PERSON";

    /// <summary>The pass went from the start more often than <see cref="MaxCountingCalls"/>.</summary>
    public const string CountLimitCode = "ONBOARDING_BASELINE_COUNT_LIMIT";

    /// <summary>A page waited for longer than <see cref="ImportBatchStageRuns.BaselineBusyLimit"/>.</summary>
    public const string BusyCode = "ONBOARDING_BASELINE_BUSY";

    /// <summary>A call ran as long as one may and wrote nothing.</summary>
    public const string TooLongCode = "ONBOARDING_BASELINE_TOO_LONG";

    /// <summary>A page failed <see cref="MaxAttempts"/> times.</summary>
    public const string FailedCode = "ONBOARDING_BASELINE_FAILED";

    /// <summary>The message of a page came to its last delivery.</summary>
    public const string MessageFailedCode = "ONBOARDING_BASELINE_MESSAGE_FAILED";

    /// <summary><see cref="SignalBaseline.CodeColumnNotComparable"/>.</summary>
    public const string CodeColumnNotComparableCode = "ONBOARDING_BASELINE_CODE_COLUMN_NOT_COMPARABLE";

    /// <summary><see cref="SignalBaseline.CodeColumnMismatch"/>.</summary>
    public const string CodeColumnMismatchCode = "ONBOARDING_BASELINE_CODE_COLUMN_MISMATCH";

    /// <summary><see cref="SignalBaseline.PolicyColumnNotProven"/>.</summary>
    public const string PolicyColumnNotProvenCode = "ONBOARDING_BASELINE_POLICY_COLUMN_NOT_PROVEN";

    /// <summary><see cref="SignalBaseline.CodeNotResolved"/>.</summary>
    public const string CodeNotResolvedCode = "ONBOARDING_BASELINE_CODE_NOT_RESOLVED";

    /// <summary>The most attempts of a page.</summary>
    internal const int MaxAttempts = 5;

    /// <summary>The most calls that a pass makes after its first page only to count.</summary>
    internal const int MaxCountingCalls = 5;

    /// <summary>The time before a page is tried again, and after the start of the nightly run.</summary>
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

    /// <summary>No call starts this shortly before the nightly run.</summary>
    internal static readonly TimeSpan NightlyMargin = TimeSpan.FromMinutes(30);

    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerDefaults.Web);

    private readonly ImportBatchStageRuns _runs;
    private readonly ImportBatchStore _batches;
    private readonly BatchBaseline _baseline;
    private readonly OnboardingBaselineCatchUp _nightly;
    private readonly StoredFileService _files;
    private readonly IGenericEntityService _entities;
    private readonly JobSubmissionService _queue;
    private readonly OnboardingAdminOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OnboardingBaselinePassJobHandler> _logger;

    public OnboardingBaselinePassJobHandler(
        ImportBatchStageRuns runs, ImportBatchStore batches, BatchBaseline baseline, OnboardingBaselineCatchUp nightly, StoredFileService files,
        IGenericEntityService entities, JobSubmissionService queue, IOptions<OnboardingAdminOptions> options, TimeProvider time,
        ILogger<OnboardingBaselinePassJobHandler> logger)
    {
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _batches = batches ?? throw new ArgumentNullException(nameof(batches));
        _baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        _nightly = nightly ?? throw new ArgumentNullException(nameof(nightly));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>A message and what it knows of its run.</summary>
    private sealed class Delivery(OnboardingBaselinePage page, ImportBatchBaselineRun run)
    {
        public OnboardingBaselinePage Page => page;

        public ImportBatchBaselineRun Run { get; set; } = run;

        /// <summary>The call of this message that held the lease; null without one.</summary>
        public Guid? CallId { get; set; }
    }

    /// <inheritdoc />
    public string JobType => JobTypeName;

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>The message of a page. A copy has the same key; what ends it is the page's mark on the run, not the queue.</summary>
    public static JobContract JobFor(OnboardingBaselinePage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return new JobContract
        {
            JobType = JobTypeName,
            SubjectId = page.BatchId.ToString("D"),
            CorrelationId = page.RunId.ToString("D"),
            IdempotencyKey = $"onboarding-baseline-{page.RunId:N}-{page.Page}",
            Payload = JsonSerializer.SerializeToDocument(page),
        };
    }

    /// <inheritdoc />
    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();
        if (PageOf(job) is not { } page)
        {
            _logger.LogError("Baseline job {JobId} has an unreadable payload; it is poisoned.", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid baseline payload", job.Attempt, stopwatch.Elapsed);
        }

        try
        {
            await HandleAsync(page, ct).ConfigureAwait(false);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            // Also when this process stops: the queue delivers the page again, and that uses none of its attempts.
            _logger.LogError(ex, "Baseline run {RunId} of batch {BatchId}: page {Page} was not finished ({ExceptionType}, delivery {Delivery}).",
                page.RunId, page.BatchId, page.Page, ex.GetType().Name, job.DeliveryCount);
            if (job.IsFinalDelivery)
            {
                await EndAfterTheLastDeliveryAsync(page).ConfigureAwait(false);
            }

            return JobOutcome.Failure(job.JobId, JobType, ex.GetType().Name, job.Attempt, stopwatch.Elapsed);
        }
    }

    private static OnboardingBaselinePage? PageOf(JobContract job)
    {
        try
        {
            return job.Payload?.Deserialize<OnboardingBaselinePage>() is { Page: >= 1, Attempt: >= 1 } page
                && page.RunId != Guid.Empty && page.BatchId != Guid.Empty && !string.IsNullOrWhiteSpace(page.PolicyHash) ? page : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task HandleAsync(OnboardingBaselinePage page, CancellationToken ct)
    {
        var run = await _runs.ReadBaselineAsync(page.RunId, page.BatchId, ct).ConfigureAwait(false);
        if (run is null || run.HasEnded || run.Progress.DonePage >= page.Page)
        {
            _logger.LogInformation("Baseline run {RunId} of batch {BatchId}: nothing to do for page {Page} (status {Status}, page {DonePage} done).",
                page.RunId, page.BatchId, page.Page, run?.Status, run?.Progress.DonePage);
            return;
        }

        if (run.Status == ImportBatchStageRuns.StatusQueued)
        {
            // Lost to another delivery of the page: the first note says whether the run is Running.
            await _runs.AdoptAsync(page.RunId, page.BatchId, ImportBatchStageRuns.BaselineStage, ct).ConfigureAwait(false);
        }

        var delivery = new Delivery(page, run);
        try
        {
            await CallAsync(delivery, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Baseline run {RunId} of batch {BatchId}: page {Page} failed ({ExceptionType}, attempt {Attempt} of {MaxAttempts}).",
                page.RunId, page.BatchId, page.Page, ex.GetType().Name, page.Attempt, MaxAttempts);
            await AgainAsync(delivery, page.Cursor, ct).ConfigureAwait(false);
        }
    }

    private async Task CallAsync(Delivery delivery, CancellationToken ct)
    {
        var page = delivery.Page;
        if (delivery.Run.Progress.Numbers is not null && await IsRecordedAsync(delivery, ct).ConfigureAwait(false))
        {
            return;
        }

        if (_options.BaselineCap is not { } cap)
        {
            await EndAsync(delivery, NotConfiguredCode, reason: null, ct).ConfigureAwait(false);
            return;
        }

        var (batch, policy, refusal) = await ReadBatchAsync(page, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            await EndAsync(delivery, delivery.Run.Progress.Written > 0 ? StoppedCode : refusal, refusal, ct).ConfigureAwait(false);
            return;
        }

        if (!await IsReleasedByItsPersonAsync(batch!, delivery.Run, ct).ConfigureAwait(false))
        {
            await EndAsync(delivery, NoPersonCode, reason: null, ct).ConfigureAwait(false);
            return;
        }

        if (await _nightly.NextStartAsync(ct).ConfigureAwait(false) is { } next && next - Now < NightlyMargin)
        {
            await WaitAsync(delivery, page.Cursor, next + RetryDelay, ct).ConfigureAwait(false);
            return;
        }

        // Noted before the call, so that a start of the nightly run is not forgotten when this process stops.
        var (callId, startedOn, isOpenedHere) = (Guid.NewGuid(), Now, false);
        if (!await NoteAsync(delivery, progress =>
            {
                isOpenedHere = progress.CallSince is null;
                return progress with { CallSince = progress.CallSince ?? startedOn, CallId = callId };
            }, ct).ConfigureAwait(false))
        {
            return;
        }

        delivery.CallId = callId;
        SignalBaselineResult result;
        try
        {
            result = await _baseline(policy!, page.PolicyHash, page.BatchId, page.Cursor, cap, ct).ConfigureAwait(false);
        }
        catch (SignalEvaluationRefusedException ex)
        {
            await EndAsync(delivery, SignalEvaluationRefusedException.Code, ex.Reason, ct).ConfigureAwait(false);
            return;
        }

        _logger.LogInformation(
            "Baseline run {RunId} of batch {BatchId}: page {Page} {Outcome} {Reason} {PolicyCode}; written={Written} (pass {WrittenInPass}) N={N} M={M} " +
            "refused={Refused} passedOver={PassedOver} pastDue={PastDue} liveButBaselined={LiveButBaselined}.",
            page.RunId, page.BatchId, page.Page, result.Outcome, result.Reason, result.PolicyCode, result.Baselined,
            delivery.Run.Progress.Written + result.Baselined, result.StandsBaselined, result.WillRaise, result.Refused, result.PassedOver.Count,
            result.PastDue.Count, result.LiveButBaselined.Count);

        // Busy before its first policy: another evaluation has the lease and this call never had it.
        if (result is { Outcome: SignalBaselineOutcome.Busy, PolicyCode: null })
        {
            if (isOpenedHere)
            {
                await NoteAsync(delivery, progress => progress.CallId == callId ? progress with { CallSince = null } : progress, ct).ConfigureAwait(false);
            }

            delivery.CallId = null;
            await WaitAsync(delivery, result.Cursor, Now + RetryDelay, ct).ConfigureAwait(false);
            return;
        }

        if (!await NoteAsync(delivery, progress => progress with { Written = progress.Written + result.Baselined }, ct).ConfigureAwait(false))
        {
            await LookAfterTheNightlyAsync(delivery, ct).ConfigureAwait(false); // the run was ended meanwhile; the lease was held all the same
            return;
        }

        switch (result.Outcome)
        {
            case SignalBaselineOutcome.Completed when page.Cursor is null:
                await FinishAsync(delivery, result, ct).ConfigureAwait(false);
                break;
            case SignalBaselineOutcome.Completed when delivery.Run.Progress.CountingCalls >= MaxCountingCalls:
                await EndAsync(delivery, CountLimitCode, reason: null, ct).ConfigureAwait(false);
                break;
            case SignalBaselineOutcome.Completed:
                await NextAsync(delivery, cursor: null, ct).ConfigureAwait(false);
                break;
            case SignalBaselineOutcome.More:
            case SignalBaselineOutcome.Failed when result is { Reason: SignalBaseline.RanTooLong, Baselined: > 0 }:
                await NextAsync(delivery, result.Cursor, ct).ConfigureAwait(false);
                break;
            case SignalBaselineOutcome.Failed when result.Reason == SignalBaseline.RanTooLong:
                await EndAsync(delivery, TooLongCode, result.PolicyCode, ct).ConfigureAwait(false);
                break;
            case SignalBaselineOutcome.Busy:
                await WaitAsync(delivery, result.Cursor, Now + RetryDelay, ct).ConfigureAwait(false);
                break;
            case SignalBaselineOutcome.Refused:
                await EndAsync(delivery, CodeOf(result.Reason, delivery.Run.Progress.Written), result.Reason, ct).ConfigureAwait(false);
                break;
            default:
                await AgainAsync(delivery, result.Cursor, ct).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>The code of a refused call.</summary>
    private static string CodeOf(string? reason, int written) => reason switch
    {
        SignalBaseline.BatchNotFound or SignalBaseline.BatchNotBaselining or SignalBaseline.TriggerPolicyChanged or SignalBaseline.BatchChanged
            when written > 0 => StoppedCode,
        SignalBaseline.BatchNotFound or SignalBaseline.BatchNotBaselining => ImportBatchStateMachine.WrongStateCode,
        SignalBaseline.TriggerPolicyChanged => PolicyChangedCode,
        SignalBaseline.BatchChanged => ImportBatchStore.ChangedCode,
        SignalBaseline.CodeColumnNotComparable => CodeColumnNotComparableCode,
        SignalBaseline.CodeColumnMismatch => CodeColumnMismatchCode,
        SignalBaseline.PolicyColumnNotProven => PolicyColumnNotProvenCode,
        SignalBaseline.CodeNotResolved => CodeNotResolvedCode,
        _ => FailedCode,
    };

    /// <summary>The batch and its policy, or why the pass may not go on for it.</summary>
    private async Task<(ImportBatchSnapshot? Batch, ImportTriggerPolicy? Policy, string? Refusal)> ReadBatchAsync(OnboardingBaselinePage page, CancellationToken ct)
    {
        var batch = await _batches.ReadAsync(page.BatchId, extraColumns: null, ct).ConfigureAwait(false);
        if (batch?.Status != ImportBatchStatus.Baselining)
        {
            return (batch, null, ImportBatchStateMachine.WrongStateCode);
        }

        try
        {
            var policy = ImportTriggerPolicy.Parse(batch.TriggerPolicy ?? string.Empty);
            return IsHash(policy.Hash, page.PolicyHash) && IsHash(batch.TriggerPolicyHash, page.PolicyHash)
                ? (batch, policy, null) : (batch, null, PolicyChangedCode);
        }
        catch (TriggerPolicyException)
        {
            return (batch, null, PolicyChangedCode); // what was approved could be read
        }
    }

    private static bool IsHash(string? stored, string asked) => string.Equals(stored?.Trim(), asked.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the batch names the person of this run as the one who releases it, and that is an enabled person now.</summary>
    private async Task<bool> IsReleasedByItsPersonAsync(ImportBatchSnapshot batch, ImportBatchBaselineRun run, CancellationToken ct)
    {
        if (batch.ReleasedById is not { } person || person == Guid.Empty || person != run.PersonId)
        {
            return false;
        }

        try
        {
            return FallbackTeamCheck.IsEnabledPerson(
                await _entities.RetrieveAsync("systemuser", person, FallbackTeamCheck.PersonColumns, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ImportBatchStore.IsRecordNotFoundFault(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// The file, then the counts on the version that was counted, then the end of the run. The numbers are noted on the run before the file is
    /// stored. When the page is repeated and the numbers are the same, the file is the same too, with the time of the earlier call; otherwise
    /// there is a new file, and the run names only that one.
    /// </summary>
    private async Task FinishAsync(Delivery delivery, SignalBaselineResult result, CancellationToken ct)
    {
        var (batch, _, refusal) = await ReadBatchAsync(delivery.Page, ct).ConfigureAwait(false);
        if (refusal is null && !await IsReleasedByItsPersonAsync(batch!, delivery.Run, ct).ConfigureAwait(false))
        {
            await EndAsync(delivery, NoPersonCode, reason: null, ct).ConfigureAwait(false);
            return;
        }

        if (refusal is null && !string.IsNullOrEmpty(result.BatchVersion) && batch!.RowVersion == result.BatchVersion)
        {
            var (numbers, content) = NumbersOf(delivery, result);
            if (!await NoteAsync(delivery, progress => progress with { Numbers = numbers }, ct).ConfigureAwait(false))
            {
                return; // another copy of the page ended the run
            }

            var file = await _files.CreateForAppAsync(
                new StoredFileRowSpec
                {
                    FileId = numbers.FileId,
                    Purpose = StoredFilePurpose.ImportReport,
                    Parent = new StoredFileParent(StoredFileParentKind.ImportBatch, delivery.Page.BatchId),
                    Name = $"baseline-{delivery.Page.RunId:N}.json",
                    ContentType = "application/json",
                },
                new MemoryStream(content, writable: false), batch.ReleasedById, ct).ConfigureAwait(false);
            if (!file.IsCreated)
            {
                throw new InvalidOperationException($"The file of the baseline pass was refused ({file.RefusalCode}, owner {file.OwnerRefusalCode}).");
            }

            await _batches.RecordBaselinePassAsync(batch, numbers.BaselinedCount, numbers.WillRaiseCount, ct).ConfigureAwait(false);
        }

        // What the batch holds now decides, whoever wrote it: this message, or another copy of the page.
        if (!await IsRecordedAsync(delivery, ct).ConfigureAwait(false))
        {
            await EndAsync(delivery, StoppedCode, refusal ?? SignalBaseline.BatchChanged, ct).ConfigureAwait(false);
        }
    }

    private static (ImportBatchBaselineNumbers Numbers, byte[] Content) NumbersOf(Delivery delivery, SignalBaselineResult result)
    {
        if (delivery.Run.Progress.Numbers is { } earlier && earlier.CountedVersion == result.BatchVersion)
        {
            var again = ContentOf(delivery.Page, result, earlier.CountedOn);
            if (HashOf(again) == earlier.FileSha256)
            {
                return (earlier, again);
            }
        }

        var countedOn = result.StartedOn ?? throw new InvalidOperationException("The call does not say when it began.");
        var content = ContentOf(delivery.Page, result, countedOn);
        var hash = HashOf(content);
        return (new ImportBatchBaselineNumbers
        {
            BaselinedCount = result.StandsBaselined,
            WillRaiseCount = result.WillRaise,
            RefusedCount = result.Refused,
            PassedOverCount = result.PassedOver.Count,
            PastDueCount = result.PastDue.Count,
            LiveButBaselinedCount = result.LiveButBaselined.Count,
            FileId = FileIdOf(delivery.Page.RunId, hash),
            FileSha256 = hash,
            CountedOn = countedOn,
            CountedVersion = result.BatchVersion!,
        }, content);
    }

    private static byte[] ContentOf(OnboardingBaselinePage page, SignalBaselineResult result, DateTime countedOn)
    {
        return JsonSerializer.SerializeToUtf8Bytes(
            new OnboardingBaselineFile(
                1, page.BatchId, page.RunId, page.PolicyHash, result.BatchVersion!, countedOn, result.StandsBaselined, result.WillRaise, result.Refused,
                [.. result.PassedOver.Order(StringComparer.Ordinal)], Sorted(result.PastDue), Sorted(result.LiveButBaselined)),
            FileJson);

        // In one order, so that equal results are equal files.
        static SignalBaselineItem[] Sorted(IEnumerable<SignalBaselineItem> items) =>
            [.. items.OrderBy(item => item.PolicyCode, StringComparer.Ordinal).ThenBy(item => item.Table, StringComparer.Ordinal).ThenBy(item => item.Id)];
    }

    private static string HashOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>The file's id, of the run and the content (a name-based id, as <see cref="ImportBatchStageRuns.RunIdFor"/>).</summary>
    private static Guid FileIdOf(Guid runId, string contentHash)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"onboarding-baseline-file|{runId:N}|{contentHash}")).AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version 5 (name-based) in the Guid byte layout
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    /// <summary>Completes the run when the batch holds the numbers that the run notes; true when the run has ended, by this or another message.
    /// A message that follows a stop after the counts ends here and counts nothing again.</summary>
    private async Task<bool> IsRecordedAsync(Delivery delivery, CancellationToken ct)
    {
        var page = delivery.Page;
        var run = await _runs.ReadBaselineAsync(page.RunId, page.BatchId, ct).ConfigureAwait(false);
        if (run is null || run.HasEnded)
        {
            return true;
        }

        var (batch, _, refusal) = await ReadBatchAsync(page, ct).ConfigureAwait(false);
        if (refusal is not null || run.Progress.Numbers is not { } numbers || batch!.BaselinePassCompletedOn is null
            || batch.BaselinedCount != numbers.BaselinedCount || batch.WillRaiseCount != numbers.WillRaiseCount || batch.RowVersion == numbers.CountedVersion)
        {
            return false;
        }

        delivery.Run = run;
        await EndAsync(delivery, code: null, reason: null, ct, progress => progress with
        {
            DonePage = page.Page,
            Numbers = numbers with { RecordedVersion = batch.RowVersion },
        }).ConfigureAwait(false);
        return true;
    }

    /// <summary>Ends the run, after the nightly run is looked after. Completed without a <paramref name="code"/>.</summary>
    private async Task EndAsync(
        Delivery delivery, string? code, string? reason, CancellationToken ct, Func<ImportBatchBaselineProgress, ImportBatchBaselineProgress>? change = null)
    {
        var page = delivery.Page;
        var caughtUpTo = await LookAfterTheNightlyAsync(delivery, ct).ConfigureAwait(false);
        await _runs.EndBaselineAsync(page.RunId, page.BatchId, code, progress =>
        {
            progress = change is null ? progress : change(progress);
            return progress with { StopReason = reason, CaughtUpTo = caughtUpTo, CallSince = null };
        }, ct).ConfigureAwait(false);
        if (code is not null)
        {
            _logger.LogWarning("Baseline run {RunId} of batch {BatchId} ended at page {Page}: {Code} {Reason}; {Written} Signal(s) were written.",
                page.RunId, page.BatchId, page.Page, code, reason, delivery.Run.Progress.Written);
        }
    }

    /// <summary>The run must not stay open when its message is given up. A fault here leaves it to <see cref="ImportBatchStageRuns.HasNoProgress"/>.</summary>
    private async Task EndAfterTheLastDeliveryAsync(OnboardingBaselinePage page)
    {
        try
        {
            if (await _runs.ReadBaselineAsync(page.RunId, page.BatchId, CancellationToken.None).ConfigureAwait(false) is { } run
                && !run.HasEnded && run.Progress.DonePage < page.Page)
            {
                await EndAsync(new Delivery(page, run), MessageFailedCode, reason: null, CancellationToken.None).ConfigureAwait(false);
            }

            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Baseline run {RunId} of batch {BatchId}: the run could not be ended with its progress ({ExceptionType}).",
                page.RunId, page.BatchId, ex.GetType().Name);
        }

        try
        {
            await _runs.EndBaselineAsync(page.RunId, page.BatchId, MessageFailedCode, change: null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Baseline run {RunId} of batch {BatchId} stays open after its last message ({ExceptionType}).",
                page.RunId, page.BatchId, ex.GetType().Name);
        }
    }

    private Task NextAsync(Delivery delivery, string? cursor, CancellationToken ct) => SendAsync(
        delivery, new OnboardingBaselinePage(delivery.Page.RunId, delivery.Page.BatchId, delivery.Page.PolicyHash, delivery.Page.Page + 1, cursor), at: null, ct);

    /// <summary>The same page once more, as its next attempt.</summary>
    private Task AgainAsync(Delivery delivery, string? cursor, CancellationToken ct) => delivery.Page.Attempt >= MaxAttempts
        ? EndAsync(delivery, FailedCode, reason: null, ct)
        : SendAsync(delivery, delivery.Page with { Cursor = cursor, Attempt = delivery.Page.Attempt + 1 }, Now + RetryDelay, ct);

    /// <summary>The same page later, which uses no attempt. Every wait of a page counts toward one limit.</summary>
    private Task WaitAsync(Delivery delivery, string? cursor, DateTime until, CancellationToken ct)
    {
        var since = delivery.Page.WaitingSince ?? Now;
        return Now - since >= ImportBatchStageRuns.BaselineBusyLimit
            ? EndAsync(delivery, BusyCode, reason: null, ct)
            : SendAsync(delivery, delivery.Page with { Cursor = cursor, WaitingSince = since }, until, ct);
    }

    /// <summary>Looks after the nightly run, sends the message, and then notes both. Nothing is to be noted when this message held no lease and the
    /// page is not done.</summary>
    private async Task SendAsync(Delivery delivery, OnboardingBaselinePage next, DateTime? at, CancellationToken ct)
    {
        var caughtUpTo = delivery.CallId is null ? null : await LookAfterTheNightlyAsync(delivery, ct).ConfigureAwait(false);
        await (at is { } time ? _queue.ScheduleJobAsync(JobFor(next), time, ct) : _queue.SubmitJobAsync(JobFor(next), ct)).ConfigureAwait(false);
        var isPageDone = next.Page > delivery.Page.Page;
        if (delivery.CallId is null && !isPageDone)
        {
            return;
        }

        await NoteAsync(delivery, progress => progress with
        {
            DonePage = isPageDone ? Math.Max(progress.DonePage, delivery.Page.Page) : progress.DonePage,
            CountingCalls = progress.CountingCalls + (isPageDone && progress.DonePage < delivery.Page.Page && next.Cursor is null ? 1 : 0),
            CaughtUpTo = caughtUpTo ?? progress.CaughtUpTo,
            CallSince = progress.CallId == delivery.CallId ? null : progress.CallSince,
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Starts the nightly run when a call of the pass made it be skipped (<see cref="OnboardingBaselineCatchUp"/>).</summary>
    private async Task<DateTime?> LookAfterTheNightlyAsync(Delivery delivery, CancellationToken ct) =>
        delivery.Run.Progress is { CallSince: { } since } progress
            ? await _nightly.LookAsync(delivery.Page.RunId, delivery.Page.BatchId, since, progress.CaughtUpTo, ct).ConfigureAwait(false)
            : delivery.Run.Progress.CaughtUpTo;

    /// <summary>Notes a change on the run; false when the run is not Running any more.</summary>
    private async Task<bool> NoteAsync(
        Delivery delivery, Func<ImportBatchBaselineProgress, ImportBatchBaselineProgress> change, CancellationToken ct)
    {
        if (await _runs.NoteBaselineAsync(delivery.Page.RunId, delivery.Page.BatchId, change, ct).ConfigureAwait(false) is not { } run)
        {
            return false;
        }

        delivery.Run = run;
        return true;
    }
}
