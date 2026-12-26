extern alias OnboardingJobHost;

using Sprk.Bff.Api.Services.Onboarding;
using Xunit;
using JobStagingPaths = OnboardingJobHost::Sprk.Onboarding.Job.Staging.StagingPaths;
using JobStagingReportName = OnboardingJobHost::Sprk.Onboarding.Job.Staging.StagingReportName;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 036c (uac-r2 ruling 2026-12-08 (b)): the BFF reads a batch's validation report at a path it builds
/// itself (<see cref="OnboardingStagedReportReader.PathOf"/>), because it cannot reference the onboarding job. This pins that path to the
/// job's own rule (<c>StagingPaths.Report(batch, Validation)</c>), so the two cannot drift: a change on either side fails here.
/// Enforced by: this test (ArchTests in CI and the Stop hook).
/// </summary>
public class OnboardingStagedReportPathTests
{
    [Fact(DisplayName = "Task 036c: the BFF's validation report path is the job's")]
    public void TheBffsReportPath_IsTheJobs()
    {
        foreach (var batch in new[] { Guid.Parse("0036c000-0000-4000-8000-0000000000b1"), Guid.NewGuid() })
        {
            Assert.Equal(JobStagingPaths.Report(batch, JobStagingReportName.Validation), OnboardingStagedReportReader.PathOf(batch));
        }
    }
}
