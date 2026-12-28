using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Onboarding.Job.Tests;

/// <summary>
/// The Dataverse client's SDK retry is off in the job: the bulk writer (task 014) owns retries and Retry-After pacing, and an SDK
/// resend of an applied CreateMultiple becomes a duplicate-key fault that leaves written rows reported as Failed for good.
/// </summary>
public class DataverseClientConfigurationTests
{
    private static IConfiguration Process(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value))
            .Build();

    [Fact]
    public void TheJob_TurnsTheSdkRetryOff()
    {
        var configuration = OnboardingJobModule.BuildDataverseConfiguration(Process(("Dataverse:ServiceUrl", "https://stamp.crm.example.invalid")));

        configuration[DataverseServiceClientImpl.MaxRetryCountConfigKey].Should().Be("0");
        configuration["Dataverse:ServiceUrl"].Should().Be("https://stamp.crm.example.invalid");
        configuration["Graph:ManagedIdentity:Enabled"].Should().Be("true");
    }

    [Theory]
    [InlineData("5")]
    [InlineData("0")]
    [InlineData("")]
    public void AnEnvironmentValue_CannotOverrideIt(string environmentValue)
    {
        var configuration = OnboardingJobModule.BuildDataverseConfiguration(Process((DataverseServiceClientImpl.MaxRetryCountConfigKey, environmentValue)));

        configuration[DataverseServiceClientImpl.MaxRetryCountConfigKey].Should().Be("0");
    }
}
