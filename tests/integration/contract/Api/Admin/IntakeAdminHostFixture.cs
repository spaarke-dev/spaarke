using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>
/// The real BFF host (<see cref="AdminJobsTestFixture"/>: the real <c>SystemAdmin</c> policy, the real route mapping) for the intake
/// admin tests (spaarke-intake-pipeline-r1 task 023), with the two outside boundaries doubled: Dataverse
/// (<see cref="IntakeRunTestBed"/>'s in-memory <see cref="IGenericEntityService"/>) and Service Bus (<see cref="FakeDlqServiceBus"/>).
/// <see cref="IntakeRunStore"/> and <c>DeadLetterQueueService</c> are the production classes, built by the host's own DI.
/// </summary>
/// <remarks>
/// The doubles are swapped per test with <see cref="Arrange"/>: the host and its singletons live once per class, the Dataverse double
/// is resolved per request scope, and the bus double is one long-lived object that is reset.
/// </remarks>
public class IntakeAdminHostFixture : AdminJobsTestFixture
{
    public const string CompletionQueue = "intake-engine-completions";
    public const string RequestQueue = "intake-engine-requests";
    public const string JobsQueue = "sdap-jobs";

    internal IntakeRunTestBed Bed { get; private set; } = new();

    internal FakeDlqServiceBus Bus { get; } = new();

    /// <summary>The test's own email door; null: the host's.</summary>
    internal IntakeMailboxStep? Door { get; private set; }

    /// <summary>Starts a test on a fresh run store double and an empty Service Bus double.</summary>
    internal IntakeRunTestBed Arrange(IntakeRunTestBed? bed = null, IntakeMailboxStep? door = null)
    {
        Door = door;
        Bed = bed ?? new IntakeRunTestBed();
        Bus.Reset();
        Bus.MarkerWritten = () => Bed.Dataverse.Writes.Any(w => w.Fields.ContainsKey("sprk_redrivecount"));
        return Bed;
    }

    /// <summary>
    /// The engine's staging endpoint (<c>IntakePipeline:Engine:StagingBlobEndpoint</c>): set, as on a stamp with the engine deployed;
    /// null for a stamp without one (<see cref="IntakeAdminNoEngineHostFixture"/>). A placeholder host, never a real account.
    /// </summary>
    protected virtual string? EngineStagingEndpoint => "https://intakestaging.blob.core.windows.net";

    /// <summary>The engine completion queue (<c>ServiceBus:IntakeEngineCompletionQueueName</c>); null on a stamp without the engine.</summary>
    protected virtual string? EngineCompletionQueueName => CompletionQueue;

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // The engine is deployed (staging endpoint and completion queue set): its queues' DLQs are then allow-listed and listed.
        var settings = new Dictionary<string, string?>();
        if (EngineCompletionQueueName is { } completion)
        {
            settings["ServiceBus:IntakeEngineCompletionQueueName"] = completion;
        }

        if (EngineStagingEndpoint is { } staging)
        {
            settings["IntakePipeline:Engine:StagingBlobEndpoint"] = staging;
        }

        builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(settings));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGenericEntityService>();
            services.AddScoped<IGenericEntityService>(_ => Bed.Dataverse.Object);

            var door = services.Single(d => d.ServiceType == typeof(IntakeMailboxStep)).ImplementationFactory!;
            services.RemoveAll<IntakeMailboxStep>();
            services.AddScoped(sp => Door ?? (IntakeMailboxStep)door(sp));

            services.RemoveAll<ServiceBusClient>();
            services.AddSingleton(Bus.Client);
        });
    }
}

/// <summary>
/// The same host on a stamp with no intake engine (<c>deployIntakeEngine=false</c>): no staging endpoint and no completion queue, so the
/// engine request queue name keeps its default but the engine does not exist (task 023 review: such a stamp must not report the engine
/// queues as unavailable).
/// </summary>
public sealed class IntakeAdminNoEngineHostFixture : IntakeAdminHostFixture
{
    protected override string? EngineStagingEndpoint => null;

    protected override string? EngineCompletionQueueName => null;
}
