using FluentAssertions;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Load;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Load;

/// <summary>The release of the checks is the commit in the job's informational version, and a build without one is refused.</summary>
public sealed class ChecksVersionTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Theory]
    [InlineData("1.0.0+" + Commit)]
    [InlineData("1.0.0-beta.1+build.7." + Commit)]
    public void TheCommit_IsTaken(string informational) => ChecksVersion.Of(informational).Should().Be(Commit);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.0.0")]
    [InlineData("1.0.0+")]
    [InlineData("1.0.0+0123456")]
    [InlineData("1.0.0-" + Commit)]
    [InlineData(Commit)]
    [InlineData("1.0.0+" + Commit + "0")]
    [InlineData("1.0.0+" + Commit + "\n")]
    public void WithoutAWholeCommit_TheLoadIsRefused(string? informational) =>
        ((Action)(() => ChecksVersion.Of(informational))).Should().Throw<StageRefusedException>().Which.Code.Should().Be("ONBOARDING_CHECKS_VERSION_UNKNOWN");
}
