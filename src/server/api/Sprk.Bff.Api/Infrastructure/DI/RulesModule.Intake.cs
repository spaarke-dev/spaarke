using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Intake area of the docketing rules engine (spaarke-rules-engine-r1 task 500; FR-28, FR-29; design 9). Registered here only (ADR-010).
// Placement (CLAUDE.md section 10, design 16.3): the BFF, beside the evaluation job and the engine's write route that the confirmation uses.
//
// What is registered: the intake entry every channel calls, the dispositions the review queue (task 501) calls, the access check over the
// fact resolver's record security, and two seams with Null Objects (ADR-032): the candidate store and the Action recorder. While
// Rules:DocketCandidates:Enabled is off (the default) every call answers "unavailable" and writes nothing (RulesModule.CandidateStore.cs).
//
// CandidateGate and CandidateDeduper are pure static functions and are not registered: a registration would only add a seam with one
// implementation (ADR-010).
public static partial class RulesModule
{
    static partial void AddIntake(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        AddCandidateStore(services);
        services.TryAddScoped<ICandidateAccess, FactResolverCandidateAccess>();

        services.AddScoped<CandidateIntake>();
        services.AddScoped<CandidateDispositions>();
    }
}
