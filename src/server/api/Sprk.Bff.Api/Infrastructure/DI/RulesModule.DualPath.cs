using Sprk.Bff.Api.Services.Rules.Intake.DualPath;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The DualPath area of the docketing rules engine (spaarke-rules-engine-r1 task 510; FR-34; design 9.0 step 4, 9.1 step 5). Registered here only (ADR-010).
// Placement (CLAUDE.md section 10, design 16.3): the BFF, beside the intake the channels call (Services/Rules/Intake/Gate).
//
// What is registered: the verifier, a concrete with no dependencies (pure comparison over two candidates: no store, no clock, no AI call), so it is
// a singleton and no interface is added (ADR-010). The channels that pair two candidates for one Action inject it.
public static partial class RulesModule
{
    static partial void AddDualPath(IServiceCollection services)
    {
        services.AddSingleton<DualPathVerifier>();
    }
}
