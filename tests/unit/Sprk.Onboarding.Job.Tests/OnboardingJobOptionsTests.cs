using FluentAssertions;
using Sprk.Onboarding.Job;
using Xunit;

namespace Sprk.Onboarding.Job.Tests;

/// <summary>Options validation (ValidateOnStart) for task 017.</summary>
public class OnboardingJobOptionsTests
{
    private static readonly JobInvocation Noop = new("noop", Guid.Empty, "c");
    private static readonly JobInvocation Real = new("extract", Guid.NewGuid(), "c");

    private static OnboardingJobOptions Valid() => new()
    {
        DataverseServiceUrl = "https://stamp.crm.example.invalid",
        ManagedIdentityClientId = "22222222-2222-2222-2222-222222222222",
    };

    [Fact]
    public void Valid_Options_Succeed()
    {
        new OnboardingJobOptionsValidator(Real).Validate(null, Valid()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Noop_NeedsNoStampConfiguration()
    {
        new OnboardingJobOptionsValidator(Noop).Validate(null, new OnboardingJobOptions()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Noop_StillRejectsABadTimeout()
    {
        var result = new OnboardingJobOptionsValidator(Noop).Validate(null, new OnboardingJobOptions { StageTimeoutMinutes = 0 });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("StageTimeoutMinutes");
    }

    [Fact]
    public void RealStage_MissingValues_FailsNamingBothOptions()
    {
        var result = new OnboardingJobOptionsValidator(Real).Validate(null, new OnboardingJobOptions());

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Dataverse:ServiceUrl").And.Contain("AZURE_CLIENT_ID");
    }

    [Theory]
    [InlineData("http://stamp.crm.example.invalid")]
    [InlineData("not a url")]
    [InlineData("")]
    public void RealStage_RejectsNonHttpsDataverseUrl(string url)
    {
        var options = Valid();
        options.DataverseServiceUrl = url;

        var result = new OnboardingJobOptionsValidator(Real).Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Dataverse:ServiceUrl");
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void RealStage_RejectsBadClientId_WithoutEchoingIt(string clientId)
    {
        var options = Valid();
        options.ManagedIdentityClientId = clientId;

        var result = new OnboardingJobOptionsValidator(Real).Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("AZURE_CLIENT_ID").And.NotContain(clientId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1441)]
    public void TimeoutOutsideRange_Fails(int minutes)
    {
        var options = Valid();
        options.StageTimeoutMinutes = minutes;

        new OnboardingJobOptionsValidator(Real).Validate(null, options).Failed.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 1, "ExtractRowsPerPart")]
    [InlineData(1_000_001, 1, "ExtractRowsPerPart")]
    [InlineData(1, 0, "ProfileDistinctValues")]
    [InlineData(1, 10_001, "ProfileDistinctValues")]
    public void ALimitOutsideItsRange_Fails_NamingTheOption(int rowsPerPart, int distinctValues, string option)
    {
        var options = Valid();
        options.ExtractRowsPerPart = rowsPerPart;
        options.ProfileDistinctValues = distinctValues;

        var result = new OnboardingJobOptionsValidator(Real).Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain(option);
    }

    [Fact]
    public void Defaults_AreSixHours()
    {
        new OnboardingJobOptions().StageTimeoutMinutes.Should().Be(360);
    }
}
