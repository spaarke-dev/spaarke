namespace Sprk.Bff.Api.Api.Rules;

/// <summary>
/// Routes of the docketing rules engine, all under <c>/api/rules</c> (spaarke-rules-engine-r1 task 210, FR-13). The group demands an
/// authenticated caller; each area's route adds its own policy (ADR-008, ADR-028) and answers errors as ProblemDetails with a stable
/// <c>errorCode</c> (ADR-019). One partial-method slot per area and one file per area (<c>Rules{Area}Endpoints.cs</c>), so a later
/// task edits only its own area's file and this file and <c>Program.cs</c> never change again. A slot with no implementation compiles
/// away.
/// </summary>
/// <remarks>
/// <para><b>Route-authorization guard.</b> Every slot is called qualified (<c>RulesEndpoints.RegisterStoreRoutes(group)</c>), not bare, and is not
/// named <c>Map*</c>: the guard's scanner binds a bare call only inside one file (and each slot's routes live in another file), and it
/// refuses a <c>.Map*(</c> call whose method has no body, which an unimplemented slot has not (RouteAuthorizationGuardTests.Scanner.cs,
/// CallSitesOf; RouteAuthorizationGuardTests.cs, UnreadRegistrationViolations). This file is a pinned aggregator in the guard's
/// <c>Aggregators</c> list, so each area's routes are judged against <c>/api/rules</c> and its sign-in requirement. A task that
/// adds the first route of an area also lists that file in <c>GovernedFiles</c> and its routes in <c>AdminOnlyRoutes</c> or
/// <c>HandlerDecisions</c>, and raises <c>ExpectedEndpointFileCount</c> (RouteAuthorizationGuardTests.Ledger.cs).</para>
/// <para>Component justification (CLAUDE.md section 11). (1) Existing: <c>Api/Admin/*Endpoints.cs</c> map one group per feature; none
/// shares a group across 30 areas. (2) Extension: a route added to another feature's group would inherit that feature's policy and
/// tags. (3) Cost of doing nothing: 30 areas edit one endpoints file and the parallel tasks collide on every merge.</para>
/// </remarks>
public static partial class RulesEndpoints
{
    public static IEndpointRouteBuilder MapRulesEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/rules")
            .RequireAuthorization()
            .WithTags("Rules");

        RulesEndpoints.RegisterStoreRoutes(group);
        RulesEndpoints.RegisterCatalogRoutes(group);
        RulesEndpoints.RegisterEvaluationRoutes(group);
        RulesEndpoints.RegisterExecutorRoutes(group);
        RulesEndpoints.RegisterEventOutcomesRoutes(group);
        RulesEndpoints.RegisterFieldOutcomesRoutes(group);
        RulesEndpoints.RegisterNotifyOutcomesRoutes(group);
        RulesEndpoints.RegisterIpIntegrationRoutes(group);
        RulesEndpoints.RegisterFamilyRoutes(group);
        RulesEndpoints.RegisterInteractiveRoutes(group);
        RulesEndpoints.RegisterClosuresRoutes(group);
        RulesEndpoints.RegisterDecisionsRoutes(group);
        RulesEndpoints.RegisterMissSweepRoutes(group);
        RulesEndpoints.RegisterReminderSweepRoutes(group);
        RulesEndpoints.RegisterRecalculationRoutes(group);
        RulesEndpoints.RegisterImpactPreviewRoutes(group);
        RulesEndpoints.RegisterDocketBuildRoutes(group);
        RulesEndpoints.RegisterAdminRoutes(group);
        RulesEndpoints.RegisterProvenanceRoutes(group);
        RulesEndpoints.RegisterTimelineRoutes(group);
        RulesEndpoints.RegisterIntakeRoutes(group);
        RulesEndpoints.RegisterReviewQueueRoutes(group);
        RulesEndpoints.RegisterConnectorsRoutes(group);
        RulesEndpoints.RegisterReconciliationRoutes(group);
        RulesEndpoints.RegisterOfficeNoticeRoutes(group);
        RulesEndpoints.RegisterExtractionRoutes(group);
        RulesEndpoints.RegisterInterpreterRoutes(group);
        RulesEndpoints.RegisterDualPathRoutes(group);
        RulesEndpoints.RegisterIntakeHarnessRoutes(group);
        RulesEndpoints.RegisterIntakeMetricsRoutes(group);

        return app;
    }

    /// <summary>The Store area's routes: implemented in <c>RulesStoreEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterStoreRoutes(RouteGroupBuilder group);

    /// <summary>The Catalog area's routes: implemented in <c>RulesCatalogEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterCatalogRoutes(RouteGroupBuilder group);

    /// <summary>The Evaluation area's routes: implemented in <c>RulesEvaluationEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterEvaluationRoutes(RouteGroupBuilder group);

    /// <summary>The Executor area's routes: implemented in <c>RulesExecutorEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterExecutorRoutes(RouteGroupBuilder group);

    /// <summary>The EventOutcomes area's routes: implemented in <c>RulesEventOutcomesEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterEventOutcomesRoutes(RouteGroupBuilder group);

    /// <summary>The FieldOutcomes area's routes: implemented in <c>RulesFieldOutcomesEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterFieldOutcomesRoutes(RouteGroupBuilder group);

    /// <summary>The NotifyOutcomes area's routes: implemented in <c>RulesNotifyOutcomesEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterNotifyOutcomesRoutes(RouteGroupBuilder group);

    /// <summary>The IpIntegration area's routes: implemented in <c>RulesIpIntegrationEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterIpIntegrationRoutes(RouteGroupBuilder group);

    /// <summary>The Family area's routes: implemented in <c>RulesFamilyEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterFamilyRoutes(RouteGroupBuilder group);

    /// <summary>The Interactive area's routes: implemented in <c>RulesInteractiveEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterInteractiveRoutes(RouteGroupBuilder group);

    /// <summary>The Closures area's routes: implemented in <c>RulesClosuresEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterClosuresRoutes(RouteGroupBuilder group);

    /// <summary>The Decisions area's routes: implemented in <c>RulesDecisionsEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterDecisionsRoutes(RouteGroupBuilder group);

    /// <summary>The MissSweep area's routes: implemented in <c>RulesMissSweepEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterMissSweepRoutes(RouteGroupBuilder group);

    /// <summary>The ReminderSweep area's routes: implemented in <c>RulesReminderSweepEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterReminderSweepRoutes(RouteGroupBuilder group);

    /// <summary>The Recalculation area's routes: implemented in <c>RulesRecalculationEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterRecalculationRoutes(RouteGroupBuilder group);

    /// <summary>The ImpactPreview area's routes: implemented in <c>RulesImpactPreviewEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterImpactPreviewRoutes(RouteGroupBuilder group);

    /// <summary>The DocketBuild area's routes: implemented in <c>RulesDocketBuildEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterDocketBuildRoutes(RouteGroupBuilder group);

    /// <summary>The Admin area's routes: implemented in <c>RulesAdminEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterAdminRoutes(RouteGroupBuilder group);

    /// <summary>The Provenance area's routes: implemented in <c>RulesProvenanceEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterProvenanceRoutes(RouteGroupBuilder group);

    /// <summary>The Timeline area's routes: implemented in <c>RulesTimelineEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterTimelineRoutes(RouteGroupBuilder group);

    /// <summary>The Intake area's routes: implemented in <c>RulesIntakeEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterIntakeRoutes(RouteGroupBuilder group);

    /// <summary>The ReviewQueue area's routes: implemented in <c>RulesReviewQueueEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterReviewQueueRoutes(RouteGroupBuilder group);

    /// <summary>The Connectors area's routes: implemented in <c>RulesConnectorsEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterConnectorsRoutes(RouteGroupBuilder group);

    /// <summary>The Reconciliation area's routes: implemented in <c>RulesReconciliationEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterReconciliationRoutes(RouteGroupBuilder group);

    /// <summary>The OfficeNotice area's routes: implemented in <c>RulesOfficeNoticeEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterOfficeNoticeRoutes(RouteGroupBuilder group);

    /// <summary>The Extraction area's routes: implemented in <c>RulesExtractionEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterExtractionRoutes(RouteGroupBuilder group);

    /// <summary>The Interpreter area's routes: implemented in <c>RulesInterpreterEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterInterpreterRoutes(RouteGroupBuilder group);

    /// <summary>The DualPath area's routes: implemented in <c>RulesDualPathEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterDualPathRoutes(RouteGroupBuilder group);

    /// <summary>The IntakeHarness area's routes: implemented in <c>RulesIntakeHarnessEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterIntakeHarnessRoutes(RouteGroupBuilder group);

    /// <summary>The IntakeMetrics area's routes: implemented in <c>RulesIntakeMetricsEndpoints.cs</c>, and only there.</summary>
    static partial void RegisterIntakeMetricsRoutes(RouteGroupBuilder group);
}
