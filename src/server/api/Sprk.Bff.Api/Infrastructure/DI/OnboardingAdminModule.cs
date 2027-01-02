using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Services.Onboarding.Signals;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI for the onboarding admin routes (spaarke-data-onboarding-r1 task 036c; ADR-010: one feature module, concrete registrations).
/// </summary>
/// <remarks>
/// <para><b>Placement</b> (bff-extensions, ADR-052 B1): the approval is in the BFF because the approver's identity, resolved from their own
/// token, goes into the Decision Record; the state model is in <c>Spaarke.Dataverse</c> because the onboarding job shares it. The
/// baseline pass (task 045) is queue work on the existing job pipeline. No hosted service, no new package (Azure.Storage.Blobs is already
/// referenced).</para>
/// <para><b>Unconditional</b> (ADR-032): an unset approver team, staging endpoint or job is a runtime state (403 / 503), never a DI state.
/// <see cref="AddImportBatchState"/> and <see cref="OnboardingStageRunCreator"/> are registered now that task 011's D-ON-23 columns are
/// live on DEV (036c item d, 2026-12-08); the store reads them on every transition.</para>
/// </remarks>
public static class OnboardingAdminModule
{
    public static IServiceCollection AddOnboardingAdminModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<OnboardingAdminOptions>()
            .Bind(configuration.GetSection(OnboardingAdminOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<OnboardingAdminOptions>, OnboardingAdminOptionsValidator>();

        // The shared batch state model (store and the job's stage-run side) and the BFF's one stage-run creator (tasks 042/045/062 call it).
        services.AddImportBatchState();
        services.AddTransient<OnboardingStageRunCreator>();

        // Singleton: one managed-identity gateway over the staging account, no per-request state.
        services.AddSingleton<OnboardingStagedReportReader>();

        // Scoped: per request, like the CallerRecordAccessProbe and StoredFileService they take.
        services.AddScoped<OnboardingCapabilityAuthority>();
        services.AddScoped<OnboardingApprovalService>();

        // Task 048: the one creator of import batches and writer of their trigger policy request and fallback team (scoped: the resolver it takes is).
        services.AddScoped<OnboardingBatchCreateService>();

        // Task 015 slice 4e-2: the owner answers. Scoped: one instance answers one call and keeps its lookups for it only.
        services.AddScoped<OwnerAnswersService>();

        // Task 035: the person answers. Scoped for the same reason.
        services.AddScoped<PersonAnswersService>();

        // Task 034: a person confirms the matches of a batch. Scoped: per request, like the record probe it takes.
        services.AddScoped<MatchConfirmationService>();

        // Task 042: shows a person the job's reports about a batch. Scoped for the same reason.
        services.AddScoped<OnboardingReportService>();

        // Task 042: the one caller of the onboarding job in Azure. Singleton: no per-request state. No redirect is followed, so the managed
        // identity's token goes to the address it was made for, and no handler repeats a start.
        services.AddHttpClient(OnboardingJobStarter.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<OnboardingJobStarter>();

        // Task 042: a person starts a stage. Scoped: per request, like the run creator's ownership resolver.
        services.AddScoped<OnboardingStageStartService>();

        // Task 045: the baseline pass of a batch, one message a page (task 062 sends the first), and the nightly run beside it. Scoped: per message,
        // like the StoredFileService and the SignalBaseline they take.
        services.AddScoped<BatchBaseline>(sp => sp.GetRequiredService<SignalBaseline>().BaselineBatchAsync);
        services.AddScoped<OnboardingBaselineCatchUp>();
        services.AddScoped<IJobHandler>(sp => sp.GetRequiredService<OnboardingBaselineCatchUp>());
        services.AddScoped<IJobHandler, OnboardingBaselinePassJobHandler>();

        // Task 063: the batch signal sender (Released; task 062 calls it). A concrete (ADR-010); the queue name is the one setting, validated at
        // start. It sends through the existing JobSubmissionService, so there is no new package and no new background work.
        services.AddOptions<OnboardingSignalOptions>()
            .Bind(configuration.GetSection(OnboardingSignalOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OnboardingSignalOptions>, OnboardingSignalOptionsValidator>();
        services.AddTransient<ImportBatchSignalPublisher>();
        return services;
    }
}
