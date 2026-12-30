using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Runtime.CompilerServices;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.AccessControl;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Notify;

/// <summary>
/// The Notify handler's host dependencies, as strict stand-ins, for tests that build a bare <c>AddRulesModule()</c> container and resolve
/// the <see cref="Sprk.Bff.Api.Services.Rules.Execution.Core.OutcomeHandlerRegistry"/> (which builds every registered handler). In the host
/// these are unconditional registrations of other modules (AnalysisServicesModule: OutboxService; NotificationsModule: the identity
/// resolver and SignalRDeliveryService or its Null Object; ExternalAccessModule: ContactUserRepresentation; task 407b: OfficeModule's
/// RecordCreationService, which the EmailDraft handler takes; task 405a: IpModule's W3 IpRenewalPeriodWriter, which the RaiseRenewal handler
/// takes; task 405b part 2: the CompletionActionEnqueuer it also takes, whose job queue and release store are the host's). Strict: a test that
/// only resolves the registry calls none of them.
/// </summary>
internal static class NotifyHandlerStandIns
{
    internal static IServiceCollection AddNotifyHandlerStandIns(this IServiceCollection services)
    {
        services.TryAddSingleton(Mock.Of<IGenericEntityService>(MockBehavior.Strict));
        services.AddSingleton(Mock.Of<ISystemUserIdentityResolver>(MockBehavior.Strict));
        services.TryAddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(sp => new OutboxService(sp.GetRequiredService<IGenericEntityService>(), NullLogger<OutboxService>.Instance));
        services.AddSingleton<SignalRDeliveryService>(new NullSignalRDeliveryService(NullLogger<SignalRDeliveryService>.Instance));
        services.AddScoped(_ => AssignedAccessTestDoubles.Representation(
            new AssignedAccessTestDoubles.FakeAssignedAccessStore(), Mock.Of<IContactIdentityStore>(MockBehavior.Strict)));
        services.TryAddScoped(_ => (RecordCreationService)RuntimeHelpers.GetUninitializedObject(typeof(RecordCreationService))); // never called
        // Task 405a: never called; uninitialized, so no second W3 construction site exists even in a test (IpRenewalWriterConstructionGuardTests).
        services.TryAddScoped(_ => (IpRenewalPeriodWriter)RuntimeHelpers.GetUninitializedObject(typeof(IpRenewalPeriodWriter)));
        services.AddScoped(_ => (CompletionActionEnqueuer)RuntimeHelpers.GetUninitializedObject(typeof(CompletionActionEnqueuer))); // never called
        services.TryAddSingleton(_ => (Sprk.Bff.Api.Services.Finance.Files.StoredFileService)RuntimeHelpers.GetUninitializedObject(typeof(Sprk.Bff.Api.Services.Finance.Files.StoredFileService))); // never called
        services.TryAddScoped(_ => Shared.Ip.IpPeriodCloseSamples.NoStatements()); // IP's own reader, which IpModule registers (task 405ad)
        return services;
    }
}
