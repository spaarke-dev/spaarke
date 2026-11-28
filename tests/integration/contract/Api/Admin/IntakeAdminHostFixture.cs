using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Spaarke.Dataverse;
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
public sealed class IntakeAdminHostFixture : AdminJobsTestFixture
{
    public const string CompletionQueue = "intake-engine-completions";
    public const string RequestQueue = "intake-engine-requests";
    public const string JobsQueue = "sdap-jobs";

    internal IntakeRunTestBed Bed { get; private set; } = new();

    internal FakeDlqServiceBus Bus { get; } = new();

    /// <summary>Starts a test on a fresh run store double and an empty Service Bus double.</summary>
    internal IntakeRunTestBed Arrange(IntakeRunTestBed? bed = null)
    {
        Bed = bed ?? new IntakeRunTestBed();
        Bus.Reset();
        Bus.MarkerWritten = () => Bed.Dataverse.Writes.Any(w => w.Fields.ContainsKey("sprk_redrivecount"));
        return Bed;
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // The completion queue is configured, as on a stamp with the engine (its DLQ is then allow-listed).
        builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ServiceBus:IntakeEngineCompletionQueueName"] = CompletionQueue,
        }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGenericEntityService>();
            services.AddScoped<IGenericEntityService>(_ => Bed.Dataverse.Object);

            services.RemoveAll<ServiceBusClient>();
            services.AddSingleton(Bus.Client);
        });
    }
}
