namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI module of the docketing rules engine (spaarke-rules-engine-r1 task 210, FR-13; ADR-010 feature module). One partial-method
/// slot per area and one file per area: a later task registers its services in <c>RulesModule.{Area}.cs</c> and nowhere else, so this
/// file and <c>Program.cs</c> never change again and the module is not a merge hotspot (risk row 210). A slot with no implementation
/// compiles away, so every area is declared now and the BFF builds with all of them empty.
/// </summary>
/// <remarks>
/// <para><b>Registration rules for an area.</b> Register unconditionally when the area's endpoints map unconditionally
/// (bff-extensions.md section F.1; ADR-032): a kill switch is a null object, never a missing registration. Background work is an
/// ADR-004 job handler (the non-generic IJobHandler contract) or an ADR-036 <c>IScheduledJob</c>, never a hand-rolled timer (ADR-052). A service that reads Dataverse
/// as the application identity filters the policy store by domain (<c>RuleDomains.AddDomainFilter</c>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: every other feature has a <c>*Module.cs</c>; none is
/// a slot-per-area module. (2) Extension: extending <c>SignalsModule</c> or <c>FinanceModule</c> would put the engine's 30 areas in
/// another project's hot file. (3) Cost of doing nothing: 30 areas edit one module and one <c>Program.cs</c> region, and the
/// parallel tasks collide on every merge.</para>
/// </remarks>
public static partial class RulesModule
{
    public static IServiceCollection AddRulesModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AddStore(services);
        AddCatalog(services);
        AddEvaluation(services);
        AddExecutor(services);
        AddEventOutcomes(services);
        AddFieldOutcomes(services);
        AddNotifyOutcomes(services);
        AddIpIntegration(services);
        AddFamily(services);
        AddInteractive(services);
        AddClosures(services);
        AddDecisions(services);
        AddMissSweep(services);
        AddReminderSweep(services);
        AddRenewalCheck(services);
        AddRecalculation(services);
        AddImpactPreview(services);
        AddDocketBuild(services);
        AddAdmin(services);
        AddProvenance(services);
        AddTimeline(services);
        AddIntake(services);
        AddReviewQueue(services);
        AddConnectors(services);
        AddReconciliation(services);
        AddOfficeNotice(services);
        AddExtraction(services);
        AddInterpreter(services);
        AddDualPath(services);
        AddIntakeHarness(services);
        AddIntakeMetrics(services);

        return services;
    }

    /// <summary>The Store area's registrations: implemented in <c>RulesModule.Store.cs</c>, and only there.</summary>
    static partial void AddStore(IServiceCollection services);

    /// <summary>The Catalog area's registrations: implemented in <c>RulesModule.Catalog.cs</c>, and only there.</summary>
    static partial void AddCatalog(IServiceCollection services);

    /// <summary>The Evaluation area's registrations: implemented in <c>RulesModule.Evaluation.cs</c>, and only there.</summary>
    static partial void AddEvaluation(IServiceCollection services);

    /// <summary>The Executor area's registrations: implemented in <c>RulesModule.Executor.cs</c>, and only there.</summary>
    static partial void AddExecutor(IServiceCollection services);

    /// <summary>The EventOutcomes area's registrations: implemented in <c>RulesModule.EventOutcomes.cs</c>, and only there.</summary>
    static partial void AddEventOutcomes(IServiceCollection services);

    /// <summary>The FieldOutcomes area's registrations: implemented in <c>RulesModule.FieldOutcomes.cs</c>, and only there.</summary>
    static partial void AddFieldOutcomes(IServiceCollection services);

    /// <summary>The NotifyOutcomes area's registrations: implemented in <c>RulesModule.NotifyOutcomes.cs</c>, and only there.</summary>
    static partial void AddNotifyOutcomes(IServiceCollection services);

    /// <summary>The IpIntegration area's registrations: implemented in <c>RulesModule.IpIntegration.cs</c>, and only there.</summary>
    static partial void AddIpIntegration(IServiceCollection services);

    /// <summary>The Family area's registrations: implemented in <c>RulesModule.Family.cs</c>, and only there.</summary>
    static partial void AddFamily(IServiceCollection services);

    /// <summary>The Interactive area's registrations: implemented in <c>RulesModule.Interactive.cs</c>, and only there.</summary>
    static partial void AddInteractive(IServiceCollection services);

    /// <summary>The Closures area's registrations: implemented in <c>RulesModule.Closures.cs</c>, and only there.</summary>
    static partial void AddClosures(IServiceCollection services);

    /// <summary>The Decisions area's registrations: implemented in <c>RulesModule.Decisions.cs</c>, and only there.</summary>
    static partial void AddDecisions(IServiceCollection services);

    /// <summary>The MissSweep area's registrations: implemented in <c>RulesModule.MissSweep.cs</c>, and only there.</summary>
    static partial void AddMissSweep(IServiceCollection services);

    /// <summary>The ReminderSweep area's registrations: implemented in <c>RulesModule.ReminderSweep.cs</c>, and only there.</summary>
    static partial void AddReminderSweep(IServiceCollection services);

    /// <summary>The RenewalCheck area's registrations: implemented in <c>RulesModule.RenewalCheck.cs</c>, and only there.</summary>
    static partial void AddRenewalCheck(IServiceCollection services);

    /// <summary>The Recalculation area's registrations: implemented in <c>RulesModule.Recalculation.cs</c>, and only there.</summary>
    static partial void AddRecalculation(IServiceCollection services);

    /// <summary>The ImpactPreview area's registrations: implemented in <c>RulesModule.ImpactPreview.cs</c>, and only there.</summary>
    static partial void AddImpactPreview(IServiceCollection services);

    /// <summary>The DocketBuild area's registrations: implemented in <c>RulesModule.DocketBuild.cs</c>, and only there.</summary>
    static partial void AddDocketBuild(IServiceCollection services);

    /// <summary>The Admin area's registrations: implemented in <c>RulesModule.Admin.cs</c>, and only there.</summary>
    static partial void AddAdmin(IServiceCollection services);

    /// <summary>The Provenance area's registrations: implemented in <c>RulesModule.Provenance.cs</c>, and only there.</summary>
    static partial void AddProvenance(IServiceCollection services);

    /// <summary>The Timeline area's registrations: implemented in <c>RulesModule.Timeline.cs</c>, and only there.</summary>
    static partial void AddTimeline(IServiceCollection services);

    /// <summary>The Intake area's registrations: implemented in <c>RulesModule.Intake.cs</c>, and only there.</summary>
    static partial void AddIntake(IServiceCollection services);

    /// <summary>The ReviewQueue area's registrations: implemented in <c>RulesModule.ReviewQueue.cs</c>, and only there.</summary>
    static partial void AddReviewQueue(IServiceCollection services);

    /// <summary>The Connectors area's registrations: implemented in <c>RulesModule.Connectors.cs</c>, and only there.</summary>
    static partial void AddConnectors(IServiceCollection services);

    /// <summary>The Reconciliation area's registrations: implemented in <c>RulesModule.Reconciliation.cs</c>, and only there.</summary>
    static partial void AddReconciliation(IServiceCollection services);

    /// <summary>The OfficeNotice area's registrations: implemented in <c>RulesModule.OfficeNotice.cs</c>, and only there.</summary>
    static partial void AddOfficeNotice(IServiceCollection services);

    /// <summary>The Extraction area's registrations: implemented in <c>RulesModule.Extraction.cs</c>, and only there.</summary>
    static partial void AddExtraction(IServiceCollection services);

    /// <summary>The Interpreter area's registrations: implemented in <c>RulesModule.Interpreter.cs</c>, and only there.</summary>
    static partial void AddInterpreter(IServiceCollection services);

    /// <summary>The DualPath area's registrations: implemented in <c>RulesModule.DualPath.cs</c>, and only there.</summary>
    static partial void AddDualPath(IServiceCollection services);

    /// <summary>The IntakeHarness area's registrations: implemented in <c>RulesModule.IntakeHarness.cs</c>, and only there.</summary>
    static partial void AddIntakeHarness(IServiceCollection services);

    /// <summary>The IntakeMetrics area's registrations: implemented in <c>RulesModule.IntakeMetrics.cs</c>, and only there.</summary>
    static partial void AddIntakeMetrics(IServiceCollection services);
}
