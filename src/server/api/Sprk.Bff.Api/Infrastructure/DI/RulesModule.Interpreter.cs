using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Interpreter;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Interpreter area of the docketing rules engine (spaarke-rules-engine-r1 task 508, FR-33, NFR-09): the AI signal interpreter behind the
// IDocketSignalInterpreter facade (the DOCKET-INTERPRET Action, task 507). Registered here only (ADR-010).
//
// FLAG (ADR-018). Rules:Interpreter:Enabled, default false. The facade is registered unconditionally and the factory chooses per scope
// (bff-extensions.md section F.1, ADR-032), as RulesModule.Extraction.cs does: off resolves the P2 Null-Object (Unresolved, never throws) and
// never constructs DocketSignalInterpreter, so no Action is resolved and no model is called. The options are validated at start.
//
// Placement (CLAUDE.md section 10, .claude/constraints/bff-extensions.md): the BFF, because the AI call must go through the AI PublicContracts
// facade and the ADR-043 spine, which live only here; the pure checks sit beside the intake gate that uses their result.
public static partial class RulesModule
{
    static partial void AddInterpreter(IServiceCollection services)
    {
        services.AddOptions<DocketInterpreterOptions>()
            .BindConfiguration(DocketInterpreterOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<NullDocketSignalInterpreter>();
        services.AddScoped<DocketSignalInterpreter>();
        services.AddScoped<IDocketSignalInterpreter>(sp =>
            sp.GetRequiredService<IOptions<DocketInterpreterOptions>>().Value.Enabled
                ? sp.GetRequiredService<DocketSignalInterpreter>()
                : sp.GetRequiredService<NullDocketSignalInterpreter>());
    }
}
