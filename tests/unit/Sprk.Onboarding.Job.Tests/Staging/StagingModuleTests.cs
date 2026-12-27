using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Staging;

/// <summary>Staging options, store selection by <c>Staging:Kind</c> and start-up validation (task 019, ADR-010).</summary>
public class StagingModuleTests
{
    private const string Batch = "11111111-1111-1111-1111-111111111111";
    private static readonly JobInvocation Real = new("extract", Guid.NewGuid(), "c");
    private static readonly JobInvocation Noop = new("noop", Guid.Empty, "c");

    private static StagingOptions ValidBlob() => new()
    {
        Kind = "Blob",
        BlobEndpoint = "https://stamp.blob.core.windows.net",
        Container = "onboarding-staging",
    };

    // ---- options validator ----

    [Fact]
    public void Blob_WithEndpointAndContainer_IsValid()
    {
        new StagingOptionsValidator(Real).Validate(null, ValidBlob()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Kind_DefaultsToBlob()
    {
        new StagingOptions().Kind.Should().Be("Blob");
    }

    [Theory]
    [InlineData("Sql")]
    [InlineData("sql")]
    public void Sql_IsNotAvailable_ForAnyStage_IncludingNoop(string kind)
    {
        var options = ValidBlob();
        options.Kind = kind;

        foreach (var invocation in new[] { Real, Noop })
        {
            var result = new StagingOptionsValidator(invocation).Validate(null, options);

            result.Failed.Should().BeTrue();
            result.FailureMessage.Should().Contain("Staging:Kind").And.Contain("not available");
        }
    }

    [Fact]
    public void UnknownKind_IsRefused_WithoutEchoingIt()
    {
        var options = ValidBlob();
        options.Kind = "AcmeStore";

        var result = new StagingOptionsValidator(Real).Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Staging:Kind").And.NotContain("Acme");
    }

    [Fact]
    public void Blob_MissingEndpointAndContainer_Fails_NamingBoth()
    {
        var result = new StagingOptionsValidator(Real).Validate(null, new StagingOptions());

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("BlobEndpoint").And.Contain("Container");
    }

    [Fact]
    public void Noop_NeedsNoEndpointOrContainer()
    {
        new StagingOptionsValidator(Noop).Validate(null, new StagingOptions()).Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData("http://stamp.blob.core.windows.net")]
    [InlineData("not a url")]
    [InlineData("https://stamp.blob.core.windows.net/?x=1")]
    public void Blob_RefusesAnEndpointThatIsNotABareHttpsUri(string endpoint)
    {
        var options = ValidBlob();
        options.BlobEndpoint = endpoint;

        var result = new StagingOptionsValidator(Real).Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("BlobEndpoint");
    }

    [Theory]
    [InlineData("DefaultEndpointsProtocol=https;AccountName=x;AccountKey=SyntheticKeyValue==")]
    [InlineData("https://stamp.blob.core.windows.net/?sv=2024-01-01&sig=SyntheticSig")]
    [InlineData("SharedAccessSignature=SyntheticSig")]
    public void Blob_RefusesSecretBearingValues_WithoutEchoingThem(string endpoint)
    {
        var options = ValidBlob();
        options.BlobEndpoint = endpoint;

        var result = new StagingOptionsValidator(Real).Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("managed identity").And.NotContain("Synthetic");
    }

    // ---- store selection ----

    [Fact]
    public void KindBlob_ResolvesTheBlobStore_WithoutAnyNetworkCall()
    {
        using var provider = Provider(new() { ["Staging:Kind"] = "Blob", ["Staging:BlobEndpoint"] = "https://stamp.blob.core.windows.net", ["Staging:Container"] = "c" });

        provider.GetRequiredService<IStagingStore>().Should().BeOfType<BlobStagingStore>();
        provider.GetRequiredService<IStagingStore>().Should().BeSameAs(provider.GetRequiredService<IStagingStore>());
    }

    [Fact]
    public void KindDefaultsToBlob_AndTheJobsOnboardingKeys_AreUsedWhenStagingKeysAreUnset()
    {
        // What task 018's Container Apps Job sets: Onboarding__StagingBlobEndpoint and Onboarding__StagingContainer.
        using var provider = Provider(new()
        {
            ["Onboarding:StagingBlobEndpoint"] = "https://stamp.blob.core.windows.net",
            ["Onboarding:StagingContainer"] = "onboarding-staging",
        });

        var options = provider.GetRequiredService<IOptions<StagingOptions>>().Value;

        options.Kind.Should().Be("Blob");
        options.BlobEndpoint.Should().Be("https://stamp.blob.core.windows.net");
        options.Container.Should().Be("onboarding-staging");
        provider.GetRequiredService<IStagingStore>().Should().BeOfType<BlobStagingStore>();
    }

    [Fact]
    public void StagingKeys_WinOverTheOnboardingKeys()
    {
        using var provider = Provider(new()
        {
            ["Staging:BlobEndpoint"] = "https://one.blob.core.windows.net",
            ["Staging:Container"] = "one",
            ["Onboarding:StagingBlobEndpoint"] = "https://two.blob.core.windows.net",
            ["Onboarding:StagingContainer"] = "two",
        });

        var options = provider.GetRequiredService<IOptions<StagingOptions>>().Value;

        options.BlobEndpoint.Should().Be("https://one.blob.core.windows.net");
        options.Container.Should().Be("one");
    }

    [Fact]
    public void KindSql_CannotBeResolved_AndSaysNotAvailable()
    {
        using var provider = Provider(new() { ["Staging:Kind"] = "Sql" });

        var act = () => provider.GetRequiredService<IStagingStore>();

        // The options validator refuses Sql when the options are read (and at start); nothing builds a store.
        act.Should().Throw<OptionsValidationException>().WithMessage("*Staging:Kind*not available*");
    }

    // ---- start-up (ValidateOnStart through the job runner) ----

    [Fact]
    public async Task Startup_KindSql_Fails_WithANotAvailableMessage_AndRunsNoStage()
    {
        var logs = new TestLogs();
        var stage = new CountingStage();

        var exit = await Run(logs, stage, new() { ["Staging:Kind"] = "Sql" });

        exit.Should().Be(JobExitCodes.Failure);
        stage.Runs.Should().Be(0);
        logs.Lines.Should().Contain(l => l.Contains("configuration is invalid") && l.Contains("Staging:Kind") && l.Contains("not available"));
    }

    [Fact]
    public async Task Startup_MissingEndpoint_FailsOptionsValidation_AndRunsNoStage()
    {
        var logs = new TestLogs();
        var stage = new CountingStage();

        var exit = await Run(logs, stage, new() { ["Staging:Container"] = "c" }, withStaging: false);

        exit.Should().Be(JobExitCodes.Failure);
        stage.Runs.Should().Be(0);
        logs.Lines.Should().Contain(l => l.Contains("configuration is invalid") && l.Contains("BlobEndpoint"));
    }

    [Fact]
    public async Task Startup_ValidBlobConfiguration_RunsTheStage()
    {
        var stage = new CountingStage();

        var exit = await Run(new TestLogs(), stage, new());

        exit.Should().Be(JobExitCodes.Success);
        stage.Runs.Should().Be(1);
    }

    [Fact]
    public async Task Startup_Noop_NeedsNoStagingConfiguration()
    {
        var exit = await JobRunner.RunAsync(["--stage", "noop"], s => s.AddLogging(b => b.ClearProviders()), new Dictionary<string, string?>(), new StringWriter());

        exit.Should().Be(JobExitCodes.Success);
    }

    // ---- helpers ----

    private static ServiceProvider Provider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Real);
        services.AddSingleton<TokenCredential>(new FakeCredential());
        services.AddStagingStore(configuration);
        return services.BuildServiceProvider();
    }

    private static Task<int> Run(TestLogs logs, CountingStage stage, Dictionary<string, string?> staging, bool withStaging = true)
    {
        var configuration = new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = "https://stamp.crm.example.invalid",
            ["AZURE_CLIENT_ID"] = "22222222-2222-2222-2222-222222222222",
        };
        if (withStaging)
        {
            configuration["Staging:BlobEndpoint"] = "https://stamp.blob.core.windows.net";
            configuration["Staging:Container"] = "onboarding-staging";
        }

        foreach (var (key, value) in staging)
        {
            configuration[key] = value;
        }

        return JobRunner.RunAsync(
            ["--stage", stage.Name, "--batch", Batch],
            services =>
            {
                services.AddLogging(b => b.ClearProviders().AddProvider(logs));
                services.AddOnboardingStage(stage.Name, _ => stage);
            },
            configuration,
            new StringWriter());
    }

    private sealed class CountingStage : IOnboardingStage
    {
        public string Name => "probe";

        public int Runs { get; private set; }

        public Task RunAsync(Guid batchId, CancellationToken ct)
        {
            Runs++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The credential must not be used by these tests.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The credential must not be used by these tests.");
    }
}
