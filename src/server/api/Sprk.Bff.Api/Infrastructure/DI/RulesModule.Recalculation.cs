using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Recalculation area of the docketing rules engine (spaarke-rules-engine-r1 task 413a-4; FR-04, FR-24; notes/task-413a-4-wiring.md).
// Concrete registrations only (ADR-010), unconditional: no endpoint maps on them (bff-extensions.md section F.1).
//
// - ChangeSetStore: by factory, so its owner question goes to THE registered IRecordOwnershipResolver, the app-only singleton
//   (MetadataServiceExtensions.AddRecordOwnershipResolver), never one built over a user's connection (413a-2b notes). Its D6 question
//   (ForRulesChangeSet) names no caller.
// - RecalculationService and RollbackService: compute, apply and rollback. Only the job calls compute; apply and rollback have NO caller
//   (RecalculationApplyUnreachableGuardTests) until 413b ships approval, four-eyes and the K2 run state.
// - The rules.recalculate job (ADR-004; scoped like every IJobHandler, built per message, its dependencies resolved when it runs) and the
//   release handler that enqueues it (the task 210 seam; 413a decision 6).
// - ActionPlanEvaluator: the one shared "read the Action, derive its right from its intact evaluate run, evaluate against the release"
//   (uac-r2 2026-12-12 ruling (b)). The job evaluates through it; 408 and 409a/409b may adopt it (their seams are unchanged here).
//
// Lifetimes: scoped, as their dependencies (StoredFileService, UpdateFieldHandler, IEngineEventCreator) are scoped.
public static partial class RulesModule
{
    static partial void AddRecalculation(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        services.AddScoped(sp => new ChangeSetStore(
            sp.GetRequiredService<IGenericEntityService>(),
            sp.GetRequiredService<StoredFileService>(),
            sp.GetRequiredService<IRecordOwnershipResolver>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<ChangeSetStore>>()));
        services.AddScoped<RecalculationService>();
        services.AddScoped<RollbackService>();
        services.AddScoped<ActionPlanEvaluator>();

        services.AddScoped<IJobHandler, RecalculationJobHandler>();
        services.AddScoped<IReleaseImportedHandler, RecalculationReleaseHandler>();
    }
}
