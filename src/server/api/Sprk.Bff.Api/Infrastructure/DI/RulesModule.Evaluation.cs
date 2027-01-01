using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Evaluation area of the docketing rules engine (spaarke-rules-engine-r1 task 401, FR-17): the rules.evaluate job (ADR-004
// IJobHandler), the run record, the executor seam with its null implementation, and the fact resolver of task 400 (registered here, as
// task 400 handed off). Registered unconditionally: no endpoint maps conditionally on it (bff-extensions.md section F.1, ADR-032).
//
// Lifetimes: the handler is scoped like the other IJobHandlers (ServiceBusJobProcessor builds every handler per message), and takes only the
// service provider, so a dependency that cannot be built in an environment (the fact selector outside Development and Testing, with
// IP task 061 not merged) fails the rules job, never the other job types. The fixture reader is a singleton (it loads its folder once);
// the IP adapter, the selector and the run recorder are scoped.
//
// FACT SOURCE. The fixture reader serves only Development and Testing, and the selector built with Rules:Facts:IpAdapterEnabled=false
// refuses to be built anywhere else. A deployed environment therefore needs Rules:Facts:IpAdapterEnabled=true with a real IIpFactSource
// (IP task 061) before rules.evaluate can read a right; until then the job ends a run Failed (rules.facts.not_configured) and the other
// job types are untouched. Rules:Facts:FixtureDirectory is set in every Development/Testing configuration that evaluates (content/ is
// not in the publish).
//
// SYNTHETIC PORTFOLIO (DEV vertical slice before IP 061; notes/dev-synthetic-portfolio.md). With the IP flag off, the selector serves the
// embedded synthetic portfolio only when Rules:Facts:SyntheticPortfolio:Enabled=true AND this BFF's Dataverse:ServiceUrl (and
// Dataverse:EnvironmentUrl when set) is on Rules:Facts:SyntheticPortfolio:AllowedEnvironmentUrls. Anything else is the behaviour above.
// Singleton: the decision is made once from configuration. Remove with the portfolio when IP 061 lands.
//
// EXECUTOR. NullPlanExecutor is added with TryAdd; task 402's RulesModule.Executor.cs adds its IPlanExecutor afterwards (AddExecutor runs
// after AddEvaluation) and the last registration is the one resolved.
public static partial class RulesModule
{
    static partial void AddEvaluation(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        // The fact resolver (task 400). BindConfiguration reads Rules:Facts when the options are first used.
        services.AddOptions<FactResolverOptions>().BindConfiguration(FactResolverOptions.SectionName);
        services.TryAddSingleton<IIpFactSource, UnavailableIpFactSource>();
        services.AddSingleton<FixtureFactResolver>();
        services.AddSingleton<SyntheticPortfolio>();
        services.AddScoped<IpFactResolver>();
        services.AddScoped<IFactResolver, FactResolverSelector>();

        // The run record, the executor seam and the job.
        services.AddScoped<RunRecorder>();

        // Task 411c R3 S3: the right's open blocks for the engine's own decisions (the evaluate job, recalculation); app-only.
        services.AddScoped<EngineOpenBlockReader>();

        // Task 408b-2: beside them, the Tasks people left out when recording the right's earlier Actions; for the same two hosts.
        services.AddScoped<EngineLeftOutTaskReader>();
        services.TryAddScoped<IPlanExecutor, NullPlanExecutor>();
        services.AddScoped<IJobHandler, EvaluateActionJobHandler>();

        // IP task 037b (b2a): the engine-run contract the IP family wizard's run binding asks. Fail-closed default (knows no run) until
        // task 406 registers the engine's own before this runs, or replaces it (TryAdd).
        services.TryAddSingleton<IEngineRunConfirmation, UnavailableEngineRunConfirmation>();
    }
}
