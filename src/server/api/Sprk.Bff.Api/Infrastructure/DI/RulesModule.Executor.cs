using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Executor area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 402 fills it). Registered here only
// (ADR-010). Placement (CLAUDE.md section 10, design 16.3): the BFF, beside the evaluation job that calls the executor (ADR-004).
public static partial class RulesModule
{
    static partial void AddExecutor(IServiceCollection services)
    {
        // Task 305's engine update route and its manual-value guard: fail closed by default; task 404's RulesModule.FieldOutcomes.cs replaces it with the trust-order guard (TrustOrderManualValueGuard).
        services.TryAddSingleton<IEngineManualValueGuard>(FailClosedManualValueGuard.Instance);
        services.TryAddScoped<EngineEventWriter>();

        // Task 402: the engine create route (the atomic claim), the closed handler registry (handlers come from tasks 403 to 407 as
        // IOutcomeHandler registrations), the gate settings (none until task 418) and the executor. Replace task 401's NullPlanExecutor:
        // the last IPlanExecutor registration is the one resolved.
        services.TryAddScoped<EngineEventCreator>();
        services.TryAddScoped<IEngineEventCreator>(sp => sp.GetRequiredService<EngineEventCreator>());
        services.TryAddScoped<OutcomeHandlerRegistry>();
        services.TryAddSingleton(GateSettings.None);

        // Task 405n: the guards of a renewal period. The lease is SchedulingModule's IScheduledJobLease; the period writer is IP's (IpModule).
        services.TryAddScoped<RenewalInputsReader>();
        services.TryAddScoped<RenewalRightGuard>();
        services.TryAddScoped<RenewalPeriodTaskGuard>();
        services.AddScoped<IPlanExecutor, PlanExecutor>();
    }
}
