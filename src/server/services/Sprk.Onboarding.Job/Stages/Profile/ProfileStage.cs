using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Profile;

/// <summary>
/// Describes the batch's raw rows before anything is mapped (spec FR-12, task 031): one section of the profile report per registered
/// <see cref="IProfileContributor"/>. It moves nothing and leaves the raw rows alone; run again, it replaces its own report.
/// </summary>
/// <remarks>The report names the extract run it describes. When an extract replaced the rows meanwhile, no report is written.</remarks>
public sealed class ProfileStage(
    StageRunner runner,
    ImportBatchStore batches,
    ExtractReader extracts,
    ProfileContributorRegistry contributors,
    IStagingStore staging,
    ILogger<ProfileStage> logger) : IOnboardingStage
{
    public string Name => StageNames.Profile;

    public Task RunAsync(Guid batchId, CancellationToken ct) => runner.RunAsync(Name, batchId, (runId, token) => ProfileAsync(runId, batchId, token), ct);

    private async Task ProfileAsync(Guid runId, Guid batchId, CancellationToken ct)
    {
        var batch = await batches.ReadAsync(batchId, null, ct).ConfigureAwait(false) ?? throw new StageRefusedException(ImportBatchStore.NotFoundCode);
        if (batch.Status is not (ImportBatchStatus.Staged or ImportBatchStatus.Validated))
        {
            throw new StageRefusedException(ImportBatchStateMachine.WrongStateCode);
        }

        var extract = await extracts.ReadSummaryAsync(batchId, ct).ConfigureAwait(false) ?? throw new StageRefusedException(StageCodes.ExtractSummaryMissing);
        var sections = new JsonObject();
        foreach (var contributor in contributors.All)
        {
            sections[contributor.SectionName] = await contributor.ProfileAsync(batchId, ct).ConfigureAwait(false);
        }

        // The contributors read the summary for themselves: the same one, unless an extract ended in between.
        if ((await extracts.ReadSummaryAsync(batchId, ct).ConfigureAwait(false))?.RunId != extract.RunId)
        {
            throw new StageRefusedException(ImportBatchStore.ChangedCode);
        }

        var report = new JsonObject { ["extractRunId"] = extract.RunId, ["sections"] = sections };
        await staging.PutReportAsync(batchId, StagingReportName.Profile, BinaryData.FromString(report.ToJsonString()), overwrite: true, ct).ConfigureAwait(false);
        logger.LogInformation("Profile written. BatchId={BatchId} RunId={RunId} ExtractRunId={ExtractRunId} Sections={Sections}",
            batchId, runId, extract.RunId, sections.Count);
    }
}
