using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Dataverse adapters of docket candidates (spaarke-rules-engine-r1 task 500b): the store, the recorder of a confirmed candidate's Action, the resumer and the
// register check, and the notifier all of them and the office pollers tell people through. Called by AddIntake.
//
// FLAG (ADR-018, ADR-032). Rules:DocketCandidates:Enabled, default false. Everything is registered in both states. The two seams answer with the adapters when it is
// on and with the Null Objects, which say "unavailable" and write nothing, when it is off; one flag decides both, because a store without the recorder could confirm
// and never record. The resumer's job reads it too, and its schedule is registered DISABLED. The flag never replaces a check of the store: that both columns are
// field-secured is asked in either case before anything is read or written.
public static partial class RulesModule
{
    /// <summary>The one configuration key of the flag. On only for <c>true</c> (any case).</summary>
    internal const string DocketCandidatesEnabledKey = "Rules:DocketCandidates:Enabled";

    /// <summary>Whether docket candidates are stored in Dataverse here. Absent, empty or unparseable is no.</summary>
    internal static bool DocketCandidatesOn(IConfiguration configuration) => bool.TryParse(configuration[DocketCandidatesEnabledKey], out var on) && on;

    private static void AddCandidateStore(IServiceCollection services)
    {
        services.AddScoped<CandidateEventCreator>();
        services.AddScoped<CandidateDefaultReviewer>();
        services.AddScoped<CandidateRowReplacer>();
        services.AddScoped<DataverseCandidateStore>();
        services.AddScoped<CandidateActionRecorder>();
        services.AddScoped<CandidateNotifier>();
        services.AddScoped<CandidateResumer>();
        services.AddScoped<CandidateRegisterCheck>();
        services.AddScheduledJob<CandidateResumeJob>(CandidateResumeJob.DefaultCronSchedule, enabled: false);

        // TryAdd: a host that registers its own first keeps it.
        services.TryAddScoped<ICandidateStore>(sp => DocketCandidatesOn(sp.GetRequiredService<IConfiguration>())
            ? sp.GetRequiredService<DataverseCandidateStore>() : new UnavailableCandidateStore());
        services.TryAddScoped<ICandidateActionRecorder>(sp => DocketCandidatesOn(sp.GetRequiredService<IConfiguration>())
            ? sp.GetRequiredService<CandidateActionRecorder>() : new UnavailableCandidateActionRecorder());
    }
}
