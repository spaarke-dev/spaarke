using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Extraction;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Extraction area of the docketing rules engine (spaarke-rules-engine-r1 task 506, FR-32, NFR-09): field extraction from notices and
// documents through the IDocketExtractionAi facade (D-DK-17 = JPS structured outputs; the DOCKET-EXTRACT Action), and the rules-side
// DocketFieldExtractor that builds its request from a catalog Action type. Registered here only (ADR-010).
//
// FLAG (ADR-018). Rules:Extraction:Enabled, default false. IDocketExtractionAi is registered unconditionally (a kill switch is a null object,
// never a missing registration; bff-extensions.md section F.1, ADR-032) and the factory chooses per scope: flag off resolves the P2 Null-Object
// NullDocketExtractionAi (Disabled result, never throws; see ADR-032) and never constructs DocketExtractionAi, so no Action is resolved and no
// model is called; flag on resolves DocketExtractionAi. The options are validated at start (MaxSourceCharacters range).
//
// Placement (CLAUDE.md section 10, .claude/constraints/bff-extensions.md): the BFF, because the AI call must go through the AI PublicContracts
// facade and the Linear AI Consumer primitives, which live only here; the pure grounding check sits beside the intake code that uses it.
public static partial class RulesModule
{
    static partial void AddExtraction(IServiceCollection services)
    {
        services.AddOptions<DocketExtractionOptions>()
            .BindConfiguration(DocketExtractionOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<NullDocketExtractionAi>();
        services.AddScoped<DocketExtractionAi>();
        services.AddScoped<IDocketExtractionAi>(sp =>
            sp.GetRequiredService<IOptions<DocketExtractionOptions>>().Value.Enabled
                ? sp.GetRequiredService<DocketExtractionAi>()
                : sp.GetRequiredService<NullDocketExtractionAi>());
        services.AddScoped<DocketFieldExtractor>();
    }
}
