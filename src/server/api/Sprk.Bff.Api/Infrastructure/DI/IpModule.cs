using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Api.Filters;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// spaarke-ip-module-r1 task 021: the IP module's DI home (ADR-010). It registers only what the IP feature needs: today nothing.
/// The IP rules (<c>Services/Ip/</c>), the normaliser and the key-field change are static, and the IP creates use the shared
/// <c>RecordCreationService</c> and <c>IDataverseUserClient</c>, which are registered unconditionally elsewhere.
/// </summary>
/// <remarks>
/// <para>Later IP tasks (027, 028, 036, 051, 061 to 064) add their registrations here, each with its own justification.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>FinanceModule</c> and the other feature modules, which
/// hold their own features only. Extension: putting IP registrations into another feature's module would tie two features'
/// wiring together. Cost of doing nothing: the IP tasks scheduled in later waves would each pick a different module to edit,
/// and parallel tasks would collide in an unrelated file.</para>
/// </remarks>
public static class IpModule
{
    /// <summary>Registers the IP module's services (none in task 021).</summary>
    public static IServiceCollection AddIpModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Task 027 (FR-27): the IP role names, read from configuration (section "Ip"); defaults are the owner's names (2026-12-08). No
        // ValidateOnStart: nothing is demanded of a stamp, and a blank administrator role name refuses every caller (fail closed).
        services.AddOptions<IpAdminOptions>().BindConfiguration(IpAdminOptions.SectionName);

        // Task 036 (FR-19): the family wizard's preview (task 037 adds the commit to the same class). Scoped: it reads as the caller
        // through the request's IDataverseUserClient. The rules engine's tasks preview is a seam (the engine is not live in R1): the
        // no-engine default answers "no tasks" unless a host registers an engine first (TryAdd); task 062 owns the raise gateway (below).
        services.AddScoped<Sprk.Bff.Api.Services.Ip.IpFamilyWizardService>();
        services.TryAddSingleton<Sprk.Bff.Api.Services.Ip.IIpEngineTasksPreview, Sprk.Bff.Api.Services.Ip.NoEngineTasksPreview>();
        // Task 037b (b1): the one writer of the wizard run table (sprk_ipwizardrun), as the application. Scoped like the wizard service
        // that will call it (b2). Justification (CLAUDE.md §11) in IpWizardRunWriter's remarks: no existing component holds a run, a
        // family column cannot hold several runs, and without it uac-r2's 037b condition 1 (audit anchor, re-drive) cannot be met.
        services.AddScoped<Sprk.Bff.Api.Services.Ip.IpWizardRunWriter>();
        // Task 037b (b2a): the run token (singleton: the key ring and the clock are), THE caller gate of the commit and completion and
        // THE run-id rule (scoped: they ask as the request's caller). Justifications (CLAUDE.md section 11) in each class's remarks and
        // notes/task-037b2a-notes.md; the engine's run contract (IEngineRunConfirmation) is registered by RulesModule.Evaluation.
        services.AddSingleton<Sprk.Bff.Api.Services.Ip.IpWizardRunTokenProtector>();
        services.AddScoped<Sprk.Bff.Api.Services.Ip.IpWizardCallerGate>();
        services.AddScoped<Sprk.Bff.Api.Services.Ip.IpWizardRunBinding>();
        // Task 037b (b2b): THE writer of the wizard's member rights (scoped: it creates as the request's caller through RecordCreationService).
        // Justification (CLAUDE.md section 11) in its remarks and notes/task-037b2b-notes.md.
        services.AddScoped<Sprk.Bff.Api.Services.Ip.IpWizardMemberWriter>();
        // Task 037b (b3a): the run's completion job (ADR-004 IJobHandler, scoped like the other handlers; ServiceBusJobProcessor builds every
        // handler per message, so it takes only the provider and resolves its writers when a job of its type runs) and THE fixed-body, app-only
        // link writer it alone calls (pinned by IpWizardRunJobWriterGuardTests). Justifications (CLAUDE.md section 11) in each class's remarks
        // and notes/task-037b3a-notes.md.
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Ip.IpWizardRunCompletionJobHandler>();
        services.AddScoped<Sprk.Bff.Api.Services.Ip.IpWizardLinkWriter>();

        // Task 064 slice R1b: THE reader of a right's lasting reinstatement, for the fact source and W3 alike. A factory, because the identities its trust
        // check compares with come from the server: the Decision Record writer's own, and the BFF's configured application ids (as W5's below).
        // Justification (CLAUDE.md section 11) in its remarks.
        services.AddScoped(sp => new IpReinstatementReader(
            sp.GetRequiredService<Spaarke.Dataverse.IGenericEntityService>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Signals.DecisionRecordWriter>().WriterUserIdAsync,
            Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.BffApplicationIdsFrom(sp.GetRequiredService<IConfiguration>()),
            sp.GetRequiredService<ILogger<IpReinstatementReader>>()));
        // Close a renewal period by hand, slice S2: THE reader of the statements "closed by mistake" that are in force. It takes the identities of its trust
        // check from the reader above. Justification (CLAUDE.md section 11) in its remarks.
        services.AddScoped<Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader>();

        // Task 061 (FR-21): the ONE adapter that reads an IP right's facts. It implements the rules engine's port IIpFactSource and serves
        // GET /api/ip/rights/{id}/facts from the same code. A plain AddScoped, not TryAdd: AddIpModule runs before AddRulesModule, whose
        // TryAddSingleton of the "not wired" UnavailableIpFactSource then finds this registration and keeps it. Scoped, because it asks
        // as the request's caller. Justification (CLAUDE.md section 11) in IpFactSource's remarks and notes/task-061-notes.md.
        services.AddScoped<Sprk.Bff.Api.Services.Ip.IpFactSource>();
        services.AddScoped<Sprk.Bff.Api.Services.Rules.Facts.IIpFactSource>(sp => sp.GetRequiredService<Sprk.Bff.Api.Services.Ip.IpFactSource>());

        // Task 062 (FR-23; owner decision B, 2026-12-16): the rules engine seam. The gateway is chosen per request scope: the engine-backed
        // RulesEngineIpGateway (the ONE caller of IpActionEntry.RaiseAsync, pinned by IpActionEntryCallerGuardTests) when the engine's entry
        // point Sprk.Bff.Api.Services.Rules.Evaluation.Ip.IpActionEntry is registered (RulesModule.IpIntegration registers it, scoped, and the
        // rules engine has no other on/off switch: a kill switch is a null object, RulesModule remarks), else the no-engine default, which
        // raises nothing (FR-23: records work with no engine). The choice is made when the gateway is resolved, so it does not depend on
        // whether AddIpModule or AddRulesModule runs first. TryAdd: a host that registers a gateway first keeps it. NoEngineGateway stays a
        // singleton, so its one "seam: none" line is logged once, only when it is the one used. THE fixed-body app-only writer of a right's
        // creating Action and the in-request raiser the child-record hooks call after a right's write commits (scoped: it asks as the
        // request's caller). Justifications (CLAUDE.md section 11) in each type's remarks and notes/task-062-notes.md.
        services.TryAddSingleton<Sprk.Bff.Api.Services.Ip.Engine.NoEngineGateway>();
        services.TryAddScoped<Sprk.Bff.Api.Services.Ip.Engine.IIpRulesEngineGateway>(sp =>
            sp.GetService<Sprk.Bff.Api.Services.Rules.Evaluation.Ip.IpActionEntry>() is { } entry
                ? new Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway(
                    entry,
                    sp.GetRequiredService<Spaarke.Dataverse.IGenericEntityService>(),
                    sp.GetRequiredService<ILogger<Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway>>(),
                    // Registered beside IpActionEntry (RulesModule.IpIntegration): the last payable day of a renewal period.
                    sp.GetRequiredService<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.EngineLapseDate>())
                : sp.GetRequiredService<Sprk.Bff.Api.Services.Ip.Engine.NoEngineGateway>());
        services.AddScoped<Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionWriter>();
        services.AddScoped<Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser>();

        // PCT filing date, slice 3: the follow-up of a changed right (ADR-036 scheduled job, every five minutes). Registered DISABLED, and a run
        // works only while Ip:PctFilingDateCorrection:Enabled or Rules:IpRenewals:Enabled is on; it copies dates only under the first. Justification (CLAUDE.md section 11) in the type's remarks.
        services.AddScheduledJob<Sprk.Bff.Api.Services.Ip.IpFactsChangedJob>(Sprk.Bff.Api.Services.Ip.IpFactsChangedJob.DefaultCronSchedule, enabled: false);

        // Task 063 (slice 063a; contract §3.3 W3, owner decisions 2026-12-17): THE app-only writer of the rules engine's renewal period row and
        // the right's next renewal date, one transaction. Concrete and scoped, no interface; its callers are pinned (empty until rules task 405's
        // executor adds itself, IpRenewalPeriodWriterCallerGuardTests). Justification (CLAUDE.md section 11) in the type's remarks.
        // Task 064a (uac-r2 review 1, K): W3 and W5 are constructed ONLY by these factories (IL newobj pin, IpRenewalWriterConstructionGuardTests),
        // so no second construction site can hand a writer a forged record-writer identity or a different W5.
        services.AddScoped(sp => new Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter(
            sp.GetRequiredService<Spaarke.Dataverse.IGenericEntityService>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>(),
            sp.GetRequiredService<Spaarke.Scheduling.IScheduledJobLease>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter>(),
            sp.GetRequiredService<IpReinstatementReader>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper>(),
            sp.GetRequiredService<ILogger<Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter>>()));

        // Task 064a (contract §3.6 W5): THE writer of a renewal's decision and outcome columns, app-only, no principal. Concrete and scoped, no
        // interface; its closure and outcome entries' callers are pinned EMPTY until rules task 410 and the engine's close path add themselves,
        // and its standing entry's one caller is W3's post-commit hand-off (IpRenewalDecisionWriterCallerGuardTests). A Decision Record counts only when the Decision Record writer's own identity
        // created it. The engine's Task confirmation is a stub that confirms nothing until the engine provides its seam (TryAdd: the engine
        // registration replaces it). Justification (CLAUDE.md section 11) in the types' remarks.
        services.TryAddSingleton<Sprk.Bff.Api.Services.Ip.Renewals.IIpRenewalTaskConfirmation,
            Sprk.Bff.Api.Services.Ip.Renewals.NoEngineRenewalTaskConfirmation>();
        // Close a renewal period by hand, slice S4: whether a Task of the period is being closed. It cannot be told until the engine registers its answer
        // (TryAdd: the engine's registration replaces it, as for the confirmation above). And whether the routes that close a period may do their work here:
        // scoped, because it reads the switch and the columns for each request. Justifications (CLAUDE.md section 11) in the types' remarks.
        services.TryAddSingleton<Sprk.Bff.Api.Services.Ip.Renewals.IIpRenewalCloseInProgress,
            Sprk.Bff.Api.Services.Ip.Renewals.NoEngineRenewalCloseInProgress>();
        services.AddScoped<Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalCloseAvailability>();
        // Slice S5: what the routes under /api/ip/renewals/{id} do for a person. Scoped, as the W5 that it asks. Justification in the type's remarks.
        services.AddScoped<Sprk.Bff.Api.Services.Ip.IpRenewalByHand>();
        // The standing path (uac-r2 ruling on the 064a stop point, option (b)) writes its keyed record FIRST, as the Decision Record writer,
        // through WriteIpRenewalDecisionAsync; this factory is that entry's ONE caller (IL-pinned), and W5 reads the record back and checks it. The same holds
        // for a person's change of the decision and WriteIpPeriodDecisionChangeAsync.
        services.AddScoped(sp =>
        {
            var records = sp.GetRequiredService<Sprk.Bff.Api.Services.Signals.DecisionRecordWriter>();
            return new Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter(
                sp.GetRequiredService<Spaarke.Dataverse.IGenericEntityService>(),
                sp.GetRequiredService<Spaarke.Scheduling.IScheduledJobLease>(),
                sp.GetRequiredService<Sprk.Bff.Api.Services.Ip.Renewals.IIpRenewalTaskConfirmation>(),
                records.WriterUserIdAsync,
                (request, ct) => records.WriteIpRenewalDecisionAsync(request, ct),
                records.WriteIpPeriodDecisionChangeAsync,
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetRequiredService<IpReinstatementReader>(),
                sp.GetRequiredService<Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader>(),
                sp.GetRequiredService<ILogger<Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter>>(),
                Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.BffApplicationIdsFrom(sp.GetRequiredService<IConfiguration>()));
        });

        return services;
    }
}
