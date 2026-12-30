using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The IpIntegration area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 412): the engine-owned entry point the
// IP module calls after it writes a creating Action (IpActionEntry). Scoped: it reads app-only through the scope's IGenericEntityService and
// RunRecorder, and submits through JobSubmissionService. No endpoint, no background work of its own (ADR-052): the evaluation is the
// existing rules.evaluate job. Its callers are pinned (ArchTest IpActionEntryCallerGuardTests).
public static partial class RulesModule
{
    static partial void AddIpIntegration(IServiceCollection services)
    {
        services.AddScoped<IpActionEntry>();

        // Task 405b: Rules:IpRenewals:Enabled, default OFF (ADR-018; uac-r2 ruling 2026-12-22). Off, the engine makes no renewal write to IP and
        // a RaiseRenewal intent is held as if no handler were registered. Read with IsOn, never the binder: an empty or unparseable value is OFF,
        // not a fault.
        services.AddOptions<IpRenewalsOptions>()
            .Configure<IConfiguration>((options, configuration) => options.Enabled = IpRenewalsOptions.IsOn(configuration[IpRenewalsOptions.EnabledKey]));

        // Task 405a: the RaiseRenewal handler, an IOutcomeHandler the executor's closed registry (task 402) resolves. It writes each renewal period
        // through IP's W3 writer (IpRenewalPeriodWriter, scoped, built only by IP's factory in IpModule.AddIpModule, which Program.cs registers
        // unconditionally before this module), so it is scoped too. Placement (CLAUDE.md section 10): the BFF, beside the executor and the
        // rules.evaluate job it runs in and IP's in-process W3 seam (no endpoint, ADR-052). Its W3 calls are pinned to its ApplyAsync
        // (IpRenewalPeriodWriterCallerGuardTests). Justification (CLAUDE.md section 11) in the type's remarks.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IOutcomeHandler, RaiseRenewalHandler>());

        // Task 405b: the engine's answer to IP's "was this renewal Task closed as paid?", in place of IP's stub, which confirms nothing (IpModule adds
        // the stub before this module runs). It answers NotKnown while the renewals switch is off. Justification (section 11) in the type's remarks.
        services.Replace(ServiceDescriptor.Scoped<IIpRenewalTaskConfirmation, EngineRenewalTaskConfirmation>());

        // Task 405ad (slice 4): the engine's answer to IP's "is a Task of this period being closed?", in place of IP's default, which cannot tell. Scoped, as the
        // recorder it reads with. Justification (section 11) in the type's remarks.
        services.Replace(ServiceDescriptor.Scoped<IIpRenewalCloseInProgress, EngineRenewalCloseInProgress>());

        // Task 405b part 2: the entry IP's gateway calls when a renewal period is recorded as paid, instructed to lapse or lapsed. One concrete class, no
        // interface (ADR-010); scoped, as the writer and the enqueuer it uses. It answers Unavailable while the renewals switch is off. Its callers are pinned
        // (IpRenewalCompletionIntakeCallerGuardTests). Placement and justification (CLAUDE.md sections 10 and 11) in the type's remarks.
        services.AddScoped<IpRenewalCompletionIntake>();

        // Task 405ad (slice 5): the one place that says whether a renewal period is stated as closed by mistake (rule 14a), over IP's own reader, and the entry IP's
        // gateway calls for such a statement and for its true outcome. Concrete classes, no interface (ADR-010); scoped, as the reader and the enqueuer they use.
        // The entry does not ask the renewals switch for the correction Task. Its callers are pinned (IpRenewalCorrectionIntakeCallerGuardTests). Placement and
        // justification (CLAUDE.md sections 10 and 11) in the types' remarks.
        services.AddScoped<RenewalMistakeStatements>();
        services.AddScoped<IpRenewalCorrectionIntake>();

        // Task 405ah: the last day a renewal period could be paid, by the rules in force now; the entry for IP's gateway, for a period that is about to lapse. One
        // concrete class, no interface (ADR-010); scoped, as the reader it uses. It reads only, and does not ask the renewals switch. Its callers are pinned
        // (IpLapseDateGuardTests). Placement and justification (CLAUDE.md sections 10 and 11) in the type's remarks.
        services.AddScoped<EngineLapseDate>();

        // Task 405ad (rules 21, 22a, 22b): whether a renewal period's completion Action was corrected, and which Action answers instead. One concrete class, no
        // interface (ADR-010), read only; by factory, because its constructor is internal. Scoped, as the readers it uses. Its read of IP's settled mistakes is
        // pinned (IpPeriodCloseCallerGuardTests). Placement and justification (CLAUDE.md sections 10 and 11) in the type's remarks.
        services.AddScoped(sp => new CorrectedCompletionActions(
            sp.GetRequiredService<Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Rules.Store.ReleaseRulesReader>(),
            sp.GetRequiredService<IEngineEventCreator>(),
            sp.GetRequiredService<ILogger<CorrectedCompletionActions>>()));
    }
}
