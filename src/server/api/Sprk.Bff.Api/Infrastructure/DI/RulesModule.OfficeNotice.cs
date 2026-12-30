using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The OfficeNotice area of the docketing rules engine (spaarke-rules-engine-r1 task 505, FR-31; design 9.1): the office-notice detector, the
// asset match and the processor that turns a notice into a candidate. Registered here only (ADR-010), except the one line that puts the
// detector into the shared Communication engine's rung 3 (CommunicationModule.cs).
//
// FLAG (ADR-018). Rules:OfficeNotice:Enabled, default false: the detector answers null and the processor "disabled".
//
// Seams with fail-closed defaults (ADR-032, TryAdd so an adapter registered later is the one resolved):
//  - IOfficeNumberMatcher: UnavailableOfficeNumberMatcher until the IP module's IpRightNumberMatcher is on this branch's master (task 505
//    notes carry the adapter and its one registration line). With the default every notice is an unresolved item, never a guessed right.
//  - IOfficeAssetSuggester: NullOfficeAssetSuggester (the AI step suggests nothing, no model is called); task 508 registers the real one.
//
// Placement (CLAUDE.md section 10, design 16.3): the BFF; the asset match reads Dataverse through the engine's own rungs and the candidate is
// written by the task 500 store. Pure recognition (the reader, the routing phrases) stays free of I/O.
public static partial class RulesModule
{
    static partial void AddOfficeNotice(IServiceCollection services)
    {
        services.AddOptions<OfficeNoticeOptions>()
            .BindConfiguration(OfficeNoticeOptions.SectionName);

        services.TryAddSingleton(TimeProvider.System);

        // Singletons: the detector is one of the engine's rung-3 detectors (singletons) and the held resolver is one per release (task 115).
        services.AddSingleton<OfficeSignalMapSource>();
        services.AddSingleton<OfficeNoticeDetector>();

        services.TryAddScoped<IOfficeNumberMatcher, UnavailableOfficeNumberMatcher>();
        services.TryAddScoped<IOfficeAssetSuggester, NullOfficeAssetSuggester>();

        services.AddScoped<OfficeReleaseLoad>(sp => ct => sp.GetRequiredService<RuleStore>()
            .LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct));
        services.AddScoped<AssetMatcher>();
        services.AddScoped<OfficeNoticeProcessor>();
    }
}
