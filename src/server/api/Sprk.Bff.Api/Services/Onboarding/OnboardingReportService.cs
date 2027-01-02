using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>How a call for one of a batch's reports ended.</summary>
public enum OnboardingReportOutcome
{
    /// <summary>Something that the call needs could not be read; the default.</summary>
    Unavailable,

    /// <summary>Answered.</summary>
    Ok,

    /// <summary>No such batch, or the caller may not see it.</summary>
    NotFound,

    /// <summary>The batch has no such report now.</summary>
    NoReport,

    /// <summary>The stored report is not the one that the batch or its last validation names.</summary>
    Changed,

    /// <summary>The batch's last extract, map or validate run is Failed, for a reason other than its report.</summary>
    LastRunFailed,

    /// <summary>A run of the batch is waiting or running.</summary>
    RunOpen,

    /// <summary>The batch's runs cannot be told.</summary>
    RunsUnclear,
}

/// <summary>The report of the batch's last validation, as it is shown.</summary>
/// <param name="BatchId">The batch.</param>
/// <param name="ReportHash">The hash of the whole report, which an approval names.</param>
/// <param name="MappingVersion">The mapping version, which an approval names.</param>
/// <param name="TriggerPolicyHash">The hash of the trigger policy, which an approval names; null when the report blocks.</param>
/// <param name="CanBeApproved">False when the report blocks; otherwise absent, because only an approval can tell.</param>
/// <param name="LeftOut">What the report states and this answer does not show.</param>
/// <param name="MatchedNotShown">How many entries of the listed matched rows are not shown.</param>
/// <param name="Note">What an approval covers.</param>
/// <param name="Report">The report.</param>
public sealed record OnboardingValidationReport(
    Guid BatchId, string ReportHash, int MappingVersion, string? TriggerPolicyHash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? CanBeApproved,
    IReadOnlyList<string> LeftOut, int MatchedNotShown, string Note, JsonObject Report);

/// <summary>Where the batch's last extract found its source unreadable (<see cref="ExtractRefusalNote"/>).</summary>
/// <param name="BatchId">The batch.</param>
/// <param name="RunId">Its last extract run.</param>
/// <param name="Code">Why.</param>
/// <param name="Files">Files.</param>
/// <param name="Sets">Source sets.</param>
/// <param name="Columns">Columns that the mapping or the format names.</param>
/// <param name="ColumnPositions">Columns of the source, counted from 1.</param>
/// <param name="Options">Options of the mapping's source, by name.</param>
/// <param name="Cut">Whether the lists are not whole.</param>
public sealed record OnboardingExtractRefusal(
    Guid BatchId, Guid RunId, string Code, IReadOnlyList<string> Files, IReadOnlyList<string> Sets, IReadOnlyList<string> Columns,
    IReadOnlyList<int> ColumnPositions, IReadOnlyList<string> Options, bool Cut);

/// <summary>
/// Shows a person what the import job reported about a batch (spaarke-data-onboarding-r1 task 042, slice 4).
/// </summary>
/// <remarks>
/// <para><b>Who.</b> The route's filter admitted a member of the approver team that owns the batch; <see cref="ImportBatchPeople.OpenForAsync"/>
/// asks the rest. The batch's creator and those who staged it may look: a report decides nothing.</para>
/// <para><b>What.</b> The note on a refused extract has a fixed name and no hash, so the batch's runs are read first, and it is shown only when it
/// states this batch and its last extract run, which is Failed. While a run is open, or the runs are not clear, there is none to show.</para>
/// <para><b>The validation report</b> is read under a hash and only shown when the bytes have it. The batch's status says which: a Staged batch
/// has the hash that its last validation noted when it blocked, a Validated or later one its own. The report must state the batch and its last
/// extract and map run. <see cref="OnboardingReportView"/> takes out what it says about single existing records. An approval asks its own
/// questions and none of these.</para>
/// <para>No name from a note, and nothing of a report, is logged.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="MatchConfirmationService"/>. Extension: it is about the pairs of a
/// Staged batch, and a refused extract leaves none. Cost of doing nothing: a person learns that a source is unreadable, but not which file, and
/// approves a report by its hash without having seen it.</para>
/// </remarks>
public class OnboardingReportService(
    ImportBatchStore batches, ImportBatchStageRuns runs, OnboardingStagedReportReader reports, CallerRecordAccessProbe probe,
    ICallerSystemUserResolver callers, ISystemUserIdentityResolver identities, ILogger<OnboardingReportService> logger)
{
    internal const string ApprovalNote =
        "An approval is for the whole report with this hash, also for what leftOut names, which is not shown here.";

    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    /// <summary>The report of the batch's last validation. An unexpected fault is <see cref="OnboardingReportOutcome.Unavailable"/>.</summary>
    public virtual async Task<(OnboardingReportOutcome Outcome, OnboardingValidationReport? Report)> ReadValidationReportAsync(
        Guid batchId, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
    {
        try
        {
            if (await ImportBatchPeople.OpenForAsync(new(batches, probe, callers, identities), batchId, person, principal, bearerToken, ct)
                    .ConfigureAwait(false) is not { } batch)
            {
                logger.LogInformation("Import batch {BatchId}: its reports are refused to {PersonId}, who is external or may not read it", batchId, person);
                return (OnboardingReportOutcome.NotFound, null);
            }

            var isStaged = batch.Status is ImportBatchStatus.Staged;
            if (!isStaged && batch.Status is not (ImportBatchStatus.Validated or ImportBatchStatus.Approved or ImportBatchStatus.Baselining
                or ImportBatchStatus.Loading or ImportBatchStatus.Loaded or ImportBatchStatus.Verified)
                && ImportBatchStatuses.EndOf(batch.Status, batch.ReleasedById, batch.RolledBackById) is not ImportBatchEnd.Released)
            {
                return (OnboardingReportOutcome.NoReport, null);
            }

            var stageRuns = await runs.ReadBatchRunsAsync(batchId, ct).ConfigureAwait(false);
            if (stageRuns.Code is not null)
            {
                return (OnboardingReportOutcome.RunsUnclear, null);
            }

            // A baseline pass changes nothing that the report is about.
            if (stageRuns.Open.Any(run => run.Stage != ImportBatchStageRuns.BaselineStage))
            {
                return (OnboardingReportOutcome.RunOpen, null);
            }

            // A Staged batch: a map that stopped is what its report is about, when that report states exactly this map run.
            var failedMap = isStaged && EndsFailed(ImportBatchStageRuns.MapStage);
            if (isStaged ? EndsFailed(ImportBatchStageRuns.ExtractStage) : stageRuns.EndsInAFailedRun)
            {
                return (OnboardingReportOutcome.LastRunFailed, null);
            }

            if (!stageRuns.Latest.TryGetValue(ImportBatchStageRuns.ExtractStage, out var extract)
                || !stageRuns.Latest.TryGetValue(ImportBatchStageRuns.MapStage, out var map)
                || !stageRuns.Latest.TryGetValue(ImportBatchStageRuns.ValidateStage, out var validation))
            {
                return (failedMap ? OnboardingReportOutcome.LastRunFailed : OnboardingReportOutcome.NoReport, null);
            }

            var hash = isStaged ? await runs.ReadBlockedReportHashAsync(validation.RunId, batchId, ct).ConfigureAwait(false) : batch.ReportHash;
            if (hash is null)
            {
                return (failedMap ? OnboardingReportOutcome.LastRunFailed : OnboardingReportOutcome.NoReport, null);
            }

            var staged = await reports.ReadVerifiedAsync(batchId, hash, ct).ConfigureAwait(false);
            if (staged.Status is not OnboardingStagedReportStatus.Verified)
            {
                return (staged.Status is OnboardingStagedReportStatus.NotConfigured or OnboardingStagedReportStatus.TooLarge
                    ? OnboardingReportOutcome.Unavailable : OnboardingReportOutcome.Changed, null);
            }

            var report = JsonNode.Parse(staged.Content!, documentOptions: Strict)!.AsObject();
            var version = report["mappingVersion"]!.GetValue<int>();
            var policyHash = report["triggerPolicyHash"]?.GetValue<string>();
            if (report["batchId"]!.GetValue<Guid>() != batchId || report["extractRunId"]!.GetValue<Guid>() != extract.RunId
                || report["mapRunId"]!.GetValue<Guid>() != map.RunId || (failedMap && !IsOfAStoppedMap(report)) || report["blocked"]!.GetValue<bool>() != isStaged
                || (isStaged ? policyHash is not null
                    : version != batch.MappingVersion || policyHash is null || string.IsNullOrEmpty(batch.TriggerPolicy)
                        || !string.Equals(policyHash, ImportBatchStateMachine.PolicyHashOf(batch.TriggerPolicy), StringComparison.OrdinalIgnoreCase)))
            {
                logger.LogWarning("Import batch {BatchId}: the staged validation report is not about its last extract and map run", batchId);
                return (failedMap ? OnboardingReportOutcome.LastRunFailed : OnboardingReportOutcome.Changed, null);
            }

            if (OnboardingReportView.Of(report) is not { } view)
            {
                logger.LogWarning("Import batch {BatchId}: the validation report does not have the form that can be shown", batchId);
                return (OnboardingReportOutcome.Unavailable, null);
            }

            return (OnboardingReportOutcome.Ok, new OnboardingValidationReport(
                batchId, hash, version, policyHash, isStaged ? false : null, view.LeftOut, view.MatchedNotShown, ApprovalNote, view.Report));

            bool EndsFailed(string stage) => stageRuns.Latest.TryGetValue(stage, out var last) && last.Status == ImportBatchStageRuns.StatusFailed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("Import batch {BatchId}: its validation report could not be shown ({Fault})", batchId, ex.GetType().Name);
            return (OnboardingReportOutcome.Unavailable, null);
        }
    }

    /// <summary>Whether the report says of checks that they did not run, and of each that the map stopped for its users or its code lists.</summary>
    private static bool IsOfAStoppedMap(JsonObject report) => report["notRun"]!.AsObject() is { Count: > 0 } notRun
        && notRun.All(check => check.Value!.GetValue<string>() is "ONBOARDING_USERS_UNDECIDED" or "ONBOARDING_CODE_LISTS_INVALID");

    /// <summary>Where the batch's last extract found its source unreadable. An unexpected fault is <see cref="OnboardingReportOutcome.Unavailable"/>.</summary>
    public virtual async Task<(OnboardingReportOutcome Outcome, OnboardingExtractRefusal? Refusal)> ReadExtractRefusalAsync(
        Guid batchId, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
    {
        try
        {
            if (await ImportBatchPeople.OpenForAsync(new(batches, probe, callers, identities), batchId, person, principal, bearerToken, ct)
                    .ConfigureAwait(false) is null)
            {
                logger.LogInformation("Import batch {BatchId}: its reports are refused to {PersonId}, who is external or may not read it", batchId, person);
                return (OnboardingReportOutcome.NotFound, null);
            }

            // The runs before the file: a later extract that replaces the file meanwhile states another run.
            var stageRuns = await runs.ReadBatchRunsAsync(batchId, ct).ConfigureAwait(false);
            if (stageRuns.Code is not null || stageRuns.Open.Count > 0
                || !stageRuns.Latest.TryGetValue(ImportBatchStageRuns.ExtractStage, out var extract) || extract.Status != ImportBatchStageRuns.StatusFailed)
            {
                return (OnboardingReportOutcome.NoReport, null);
            }

            var staged = await reports.ReadExtractRefusalAsync(batchId, ct).ConfigureAwait(false);
            if (staged.Status is OnboardingStagedReportStatus.Missing)
            {
                return (OnboardingReportOutcome.NoReport, null);
            }

            if (staged.Status is not OnboardingStagedReportStatus.Unverified || ExtractRefusalNote.Read(staged.Content) is not { } note)
            {
                logger.LogWarning("Import batch {BatchId}: the note on its refused extract could not be read ({Status})", batchId, staged.Status);
                return (OnboardingReportOutcome.Unavailable, null);
            }

            return note.BatchId == batchId && note.RunId == extract.RunId
                ? (OnboardingReportOutcome.Ok, new OnboardingExtractRefusal(
                    batchId, note.RunId, note.Code, note.Files, note.Sets, note.Columns, note.ColumnPositions, note.Options, note.Cut))
                : (OnboardingReportOutcome.NoReport, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("Import batch {BatchId}: the note on its refused extract could not be shown ({Fault})", batchId, ex.GetType().Name);
            return (OnboardingReportOutcome.Unavailable, null);
        }
    }
}
