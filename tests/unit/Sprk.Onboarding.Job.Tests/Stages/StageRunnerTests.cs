using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages;

/// <summary>
/// Task 042: adopting the run is the first thing every stage does, and only a Queued run is adopted. The BFF closes a run that did not start
/// on that ground: an execution that comes later does no work.
/// </summary>
public class StageRunnerTests
{
    private const int Failed = 3;

    [Theory(DisplayName = "042: an execution whose run was closed reads neither the batch nor the staging area, and leaves the run as it was closed")]
    [InlineData("extract")]
    [InlineData("profile")]
    [InlineData("map")]
    [InlineData("validate")]
    public async Task AClosedRun_StartsNoWork(string stage)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(ImportBatchStatus.Staged);
        var run = fixture.Queue(stage);
        fixture.Tables.Change(OnboardingTables.Runs, run,
            ("sprk_status", new OptionSetValue(Failed)), ("sprk_errorcode", ImportBatchStageRuns.NeverStartedCode));

        (await fixture.JobAsync(stage, run)).Should().Be(JobExitCodes.Failure);

        fixture.Tables.Asked.Should().Contain("sprk_status").And.NotContain("sprk_batchstatus");
        fixture.Tables.Updates.Should().BeEmpty();
        fixture.Staging.Writes.Should().BeEmpty();
        fixture.Staging.RowReads.Should().BeEmpty();
        fixture.Staging.LedgerReads.Should().BeEmpty();
        fixture.Run(run).Should().Be((Failed, ImportBatchStageRuns.NeverStartedCode));
    }

    [Theory(DisplayName = "042 (control): with a Queued run the same stages adopt it and read the batch")]
    [InlineData("extract")]
    [InlineData("profile")]
    [InlineData("map")]
    [InlineData("validate")]
    public async Task AQueuedRun_IsAdopted_ThenTheBatchIsRead(string stage)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(ImportBatchStatus.Staged);

        await fixture.JobAsync(stage, fixture.Queue(stage));

        fixture.Tables.Asked.Should().Contain("sprk_batchstatus");
        fixture.Tables.Updates[0].Table.Should().Be(OnboardingTables.Runs);
    }

    [Theory(DisplayName = "042: while the job's own user holds the rollback role, or that cannot be read, the run ends as Failed and no work is done")]
    [InlineData("extract", false)]
    [InlineData("profile", false)]
    [InlineData("map", false)]
    [InlineData("validate", false)]
    [InlineData("extract", true)]
    public async Task WithTheRollbackRole_NoStageWorks(string stage, bool isFault)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(ImportBatchStatus.Staged);
        fixture.Tables.RoleName = isFault ? fixture.Tables.RoleName : "SPAARKE onboarding rollback";
        fixture.Tables.RolesFault = isFault ? new TimeoutException("slow") : null;
        var run = fixture.Queue(stage);

        (await fixture.JobAsync(stage, run)).Should().Be(JobExitCodes.Failure);

        fixture.Run(run).Should().Be((Failed, "ONBOARDING_ROLLBACK_ROLE_HELD"));
        fixture.Tables.Asked.Should().NotContain("sprk_batchstatus");
        fixture.Tables.Updates.Should().OnlyContain(update => update.Table == OnboardingTables.Runs);
        fixture.Staging.Writes.Should().BeEmpty();
    }
}
