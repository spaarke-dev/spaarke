using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>What a baseline run notes about itself in <c>sprk_result</c>: ids, codes, numbers and times (UTC) only.</summary>
public sealed record ImportBatchBaselineProgress
{
    /// <summary>The last page that is done. A later message for it, or for an earlier one, does nothing.</summary>
    public int DonePage { get; init; }

    /// <summary>The page that was sent again last, and its attempt. A message of that page with a lower attempt does nothing.</summary>
    public int AttemptPage { get; init; }

    /// <inheritdoc cref="AttemptPage"/>
    public int Attempt { get; init; }

    /// <summary>How many Signals the pass has written so far.</summary>
    public int Written { get; init; }

    /// <summary>Whether <see cref="Written"/> is only a minimum: a call ended without saying how many it wrote.</summary>
    public bool WrittenIsMinimum { get; init; }

    /// <summary>How many calls were started after the first page only to count.</summary>
    public int CountingCalls { get; init; }

    /// <summary>When the first message began.</summary>
    public DateTime? BeganOn { get; init; }

    /// <summary>When a message last wrote here.</summary>
    public DateTime? LastSignOn { get; init; }

    /// <summary>The calls that were opened and not closed. Each is noted before it begins, so one stays after a process that stopped.</summary>
    public IReadOnlyList<ImportBatchBaselineCall> Calls { get; init; } = [];

    /// <summary>Since when a call may have held the lease of the Signal evaluation; null when none is open.</summary>
    [JsonIgnore]
    public DateTime? CallSince => Calls.Count == 0 ? null : Calls.Min(call => call.Since);

    /// <summary>Whether the pass may have written more than <see cref="Written"/>.</summary>
    [JsonIgnore]
    public bool MayHaveWrittenMore => WrittenIsMinimum || Calls.Any(call => !call.IsNoted);

    /// <summary>The last start of the nightly run that was skipped for a call of this pass and for which a run was started.</summary>
    public DateTime? CaughtUpTo { get; init; }

    /// <summary>A skipped start for which no run could be started yet; null when none waits.</summary>
    public DateTime? CatchUpWaitsFor { get; init; }

    /// <summary>Why the pass ended, or why the last attempt of its page failed, where the failure code alone does not say it: a code.</summary>
    public string? StopReason { get; init; }

    /// <summary>The numbers and their file, from just before the file is stored.</summary>
    public ImportBatchBaselineNumbers? Numbers { get; init; }
}

/// <summary>A call of a baseline pass.</summary>
/// <param name="Since">When it began (UTC).</param>
/// <param name="IsNoted">Whether what it wrote is in <see cref="ImportBatchBaselineProgress.Written"/>.</param>
public sealed record ImportBatchBaselineCall(Guid Id, DateTime Since, bool IsNoted = false);

/// <summary>The numbers of a baseline pass, all from the same call, and the file that holds them with the ids.</summary>
public sealed record ImportBatchBaselineNumbers
{
    /// <summary>N (<c>sprk_baselinedcount</c>).</summary>
    public int BaselinedCount { get; init; }

    /// <summary>M (<c>sprk_willraisecount</c>).</summary>
    public int WillRaiseCount { get; init; }

    /// <summary>Hits that were to be baselined and that the writer refused.</summary>
    public int RefusedCount { get; init; }

    /// <summary>Enabled policies that no pass evaluates here.</summary>
    public int PassedOverCount { get; init; }

    /// <summary>Past-due items to be checked by a person.</summary>
    public int PastDueCount { get; init; }

    /// <summary>Hits that are live and whose last Signal stands as Baselined.</summary>
    public int LiveButBaselinedCount { get; init; }

    /// <summary>The stored file.</summary>
    public Guid FileId { get; init; }

    /// <summary>The hash of the file's content.</summary>
    public string FileSha256 { get; init; } = string.Empty;

    /// <summary>When the call that counted began.</summary>
    public DateTime CountedOn { get; init; }

    /// <summary>The batch's row version that the call counted for.</summary>
    public string CountedVersion { get; init; } = string.Empty;

    /// <summary>The batch's row version after the counts were stored on it; empty until the run is completed.</summary>
    public string? RecordedVersion { get; init; }
}

/// <summary>A baseline run as <see cref="ImportBatchStageRuns.ReadBaselineAsync"/> read it.</summary>
/// <param name="Status">Its <c>sprk_status</c>.</param>
/// <param name="PersonId">The person it was created for (<c>sprk_createdbyperson</c>); null when the row gave none.</param>
public sealed record ImportBatchBaselineRun(Guid RunId, Guid BatchId, int? Status, Guid? PersonId, ImportBatchBaselineProgress Progress)
{
    /// <summary>Whether the run is Completed or Failed.</summary>
    public bool HasEnded => Status is ImportBatchStageRuns.StatusCompleted or ImportBatchStageRuns.StatusFailed;
}

// The run of a baseline pass (task 045). Its messages run in the BFF, one page each, and the run's row is the state of the whole pass. Every
// write is conditional on the row version it was decided on.
public partial class ImportBatchStageRuns
{
    /// <summary>The baseline pass. It is no stage of <see cref="ImportBatchStageStarts.Stages"/>: no start route takes it.</summary>
    public const string BaselineStage = "baseline";

    /// <summary>The code of a baseline run that was ended because nothing happened in it any more (<see cref="HasNoProgress"/>).</summary>
    public const string BaselineNoProgressCode = "ONBOARDING_BASELINE_NO_PROGRESS";

    /// <summary>How long a page waits for another Signal evaluation before the pass ends.</summary>
    public static readonly TimeSpan BaselineBusyLimit = TimeSpan.FromHours(12);

    /// <summary>How long an open baseline run may be silent before a person may end it: longer than every wait of a page, and every call.</summary>
    public static readonly TimeSpan BaselineNoProgressLimit = BaselineBusyLimit + TimeSpan.FromHours(1);

    private const int BaselineWriteTries = 3;

    private static string[] BaselineColumns => [.. ReadColumns, ResultColumn, RecordCreatorPersonColumn.LogicalName];

    private static readonly JsonSerializerOptions BaselineJson = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Whether <paramref name="run"/> is an open baseline run whose messages have been silent for longer than
    /// <see cref="BaselineNoProgressLimit"/>. <see cref="CloseOpenAsync"/> ends such a run with <see cref="BaselineNoProgressCode"/>, and no
    /// other baseline run.</summary>
    public static bool HasNoProgress(ImportBatchOpenRun run, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(run);
        return string.Equals(run.Stage, BaselineStage, StringComparison.Ordinal)
            && (run.LastSignOn ?? run.StartedOn ?? run.CreatedOn) is { } last && nowUtc - last > BaselineNoProgressLimit;
    }

    /// <summary>The baseline run <paramref name="runId"/> of the batch, whatever its status; null when there is no such run. A read fault
    /// propagates, and so does a progress that cannot be read.</summary>
    public virtual async Task<ImportBatchBaselineRun?> ReadBaselineAsync(Guid runId, Guid batchId, CancellationToken ct) =>
        await ReadBaselineRowAsync(runId, batchId, ct).ConfigureAwait(false) is { } row ? BaselineRunOf(row, batchId, ProgressOf(row)) : null;

    /// <summary>Changes the progress of a Running baseline run, and stamps its times. <paramref name="change"/> is given the stored
    /// progress, again when another message wrote first.</summary>
    /// <returns>The run as written, or null when it is not Running, or was read without its row version: nothing was written then.</returns>
    public virtual Task<ImportBatchBaselineRun?> NoteBaselineAsync(
        Guid runId, Guid batchId, Func<ImportBatchBaselineProgress, ImportBatchBaselineProgress> change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        return WriteBaselineAsync(runId, batchId, change, ends: false, failureCode: null, ct);
    }

    /// <summary>Ends a baseline run that is Queued or Running: Completed without a <paramref name="failureCode"/>, otherwise Failed with it. The
    /// status and the last progress are one write.</summary>
    /// <param name="change">The last change of the progress; null leaves the progress as it is, also one that cannot be read.</param>
    /// <returns>False when the run had ended already, or was read without its row version: nothing was written then.</returns>
    public virtual async Task<bool> EndBaselineAsync(
        Guid runId, Guid batchId, string? failureCode, Func<ImportBatchBaselineProgress, ImportBatchBaselineProgress>? change, CancellationToken ct)
    {
        if (failureCode is not null)
        {
            ValidateFailureCode(failureCode);
        }

        if (await WriteBaselineAsync(runId, batchId, change, ends: true, failureCode, ct).ConfigureAwait(false) is null)
        {
            return false;
        }

        _logger.LogInformation("Baseline run {RunId} of batch {BatchId}: ended ({Code})", runId, batchId, failureCode ?? "completed");
        return true;
    }

    private async Task<ImportBatchBaselineRun?> WriteBaselineAsync(
        Guid runId, Guid batchId, Func<ImportBatchBaselineProgress, ImportBatchBaselineProgress>? change, bool ends, string? failureCode, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var row = await ReadBaselineRowAsync(runId, batchId, ct).ConfigureAwait(false);
            var status = row?.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
            if (row is null || !(status == StatusRunning || (ends && status == StatusQueued)) || RowVersionOf(row) is not { Length: > 0 } rowVersion)
            {
                _logger.LogInformation("Baseline run {RunId} of batch {BatchId}: not open; nothing was written", runId, batchId);
                return null;
            }

            var now = _time.GetUtcNow().UtcDateTime;
            var progress = new ImportBatchBaselineProgress();
            var write = new Dictionary<string, object>(StringComparer.Ordinal);
            if (change is not null)
            {
                progress = change(ProgressOf(row));
                progress = progress with { BeganOn = progress.BeganOn ?? now, LastSignOn = now };
                write[ResultColumn] = JsonSerializer.Serialize(progress, BaselineJson);
            }

            if (ends)
            {
                write[StatusColumn] = new OptionSetValue(failureCode is null ? StatusCompleted : StatusFailed);
                write[CompletedColumn] = now;
                if (failureCode is not null)
                {
                    write[ErrorCodeColumn] = failureCode;
                }
            }

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, rowVersion, write, ct).ConfigureAwait(false);
            }
            catch (DBConcurrencyException) when (attempt < BaselineWriteTries)
            {
                continue; // another message of the pass wrote first: decide again on what it wrote
            }

            return BaselineRunOf(row, batchId, progress);
        }
    }

    private async Task<Entity?> ReadBaselineRowAsync(Guid runId, Guid batchId, CancellationToken ct)
    {
        var row = runId == Guid.Empty || batchId == Guid.Empty ? null : await ReadRunAsync(runId, ct, BaselineColumns).ConfigureAwait(false);
        return row is not null
            && row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value == JobType
            && row.GetAttributeValue<EntityReference>(BatchColumn)?.Id == batchId
            && string.Equals(row.GetAttributeValue<string>(StageColumn), BaselineStage, StringComparison.Ordinal) ? row : null;
    }

    private static ImportBatchBaselineRun BaselineRunOf(Entity row, Guid batchId, ImportBatchBaselineProgress progress) => new(
        row.Id, batchId, row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value, ImportBatchStore.PersonIn(row, RecordCreatorPersonColumn.LogicalName), progress);

    private static ImportBatchBaselineProgress ProgressOf(Entity row) =>
        row.GetAttributeValue<string>(ResultColumn) is { Length: > 0 } stored
            ? JsonSerializer.Deserialize<ImportBatchBaselineProgress>(stored, BaselineJson) ?? new()
            : new();

    /// <summary>When an open baseline run last gave a sign of life; null for another stage, and for a progress that cannot be read.</summary>
    private static DateTime? LastSignOf(Entity row)
    {
        if (!string.Equals(row.GetAttributeValue<string>(StageColumn), BaselineStage, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return ProgressOf(row).LastSignOn;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
