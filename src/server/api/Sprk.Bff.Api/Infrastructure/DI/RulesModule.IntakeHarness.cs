using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The IntakeHarness area of the docketing rules engine (spaarke-rules-engine-r1 task 511, FR-31): the harness of docketing requests. Registered here
// only (ADR-010), except the one IIntakeHarness line beside the other harnesses (JobProcessingModule.cs).
//
// Registered without a condition and reached only through a request of the type "docketing" and its Binding row. While
// Rules:DocketCandidates:Enabled is off (the default) a run is held before it reads anything.
//
// Placement (CLAUDE.md section 10, design 16.3): the BFF, where the intake run, the document text and the candidate store are.
public static partial class RulesModule
{
    static partial void AddIntakeHarness(IServiceCollection services)
    {
        // Factories: the questions the harness asks are delegates, not services of their own.
        services.AddScoped(sp => new DocketingAccess(
            (documentId, ct) => sp.GetRequiredService<IntakeFilingQuestion>().AskDocumentAsync(documentId, ct),
            OrdinaryRights(sp).OrdinaryAsync,
            ct => DocketingAccess.ProtectionIsReadableAsync(
                sp.GetRequiredService<IGenericEntityService>(), sp.GetRequiredService<ILogger<DocketingAccess>>(), ct),
            sp.GetRequiredService<IGenericEntityService>(),
            sp.GetRequiredService<ILogger<DocketingAccess>>()));
        services.AddScoped(sp => ActivatorUtilities.CreateInstance<DocketingMatchStep>(
            sp,
            (CandidatesAreStored)(() => DocketCandidatesOn(sp.GetRequiredService<IConfiguration>())),
            (SecureSetupIsKnown)(async ct => !(await OrdinaryRights(sp).SecureTeamAsync(ct).ConfigureAwait(false)).IsUnknown)));
        services.AddScoped<DocketingPersistStep>();
        services.AddScoped<DocketingIntakeHarness>();
    }

    private static OrdinaryRightCheck OrdinaryRights(IServiceProvider sp) => new(
        sp.GetRequiredService<IGenericEntityService>(),
        sp.GetRequiredService<SecureChildShareSynchronizer>(),
        sp.GetRequiredService<ILogger<OrdinaryRightCheck>>());
}
