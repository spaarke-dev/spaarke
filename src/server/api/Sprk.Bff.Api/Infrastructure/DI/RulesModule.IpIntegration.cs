using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;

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
    }
}
