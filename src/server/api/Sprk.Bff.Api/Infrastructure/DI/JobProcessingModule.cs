using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI registration module for background job processing services (ADR-004, ADR-010).
/// Registers job handlers, Service Bus client, background services, and AI platform options.
/// </summary>
public static class JobProcessingModule
{
    /// <summary>
    /// Adds job submission, job handlers, Service Bus client, background hosted services,
    /// and AI platform foundation options.
    /// </summary>
    public static IServiceCollection AddJobProcessingModule(
        this IServiceCollection services,
        IConfiguration configuration,
        ILoggingBuilder logging)
    {
        // Job submission (unified entry point)
        // By factory so the container uses the shared-sender-cache constructor (the (options, logger, client) overload exists for
        // unit tests and would otherwise be ambiguous with it).
        services.AddSingleton(sp => new Sprk.Bff.Api.Services.Jobs.JobSubmissionService(
            sp.GetRequiredService<IOptions<ServiceBusOptions>>(),
            sp.GetRequiredService<ILogger<Sprk.Bff.Api.Services.Jobs.JobSubmissionService>>(),
            sp.GetRequiredService<Sprk.Bff.Api.Infrastructure.Auth.ServiceBusSenderCache>()));

        // Job handlers — split by feature gate.
        // Handlers that depend on AI/RAG services (IFileIndexingService, IOpenAiClient, SearchIndexClient)
        // must only register when DocumentIntelligence:Enabled=true, since those services are gated
        // there (see AnalysisServicesModule). Otherwise IJobHandler enumeration fails at startup.
        var documentIntelligenceEnabled = configuration.GetValue<bool>("DocumentIntelligence:Enabled");

        // Unconditional handlers (no AI dependencies)
        // (DocumentProcessing, EmailAnalysis and ProfileSummary handlers were deleted: no producer, intake-pipeline-r1 task 005.)
        // Task 156: re-stamps ONE child the storage resolver refused as container_ancestor_stale (ADR-052: queue →
        // ADR-004 IJobHandler). Its dependency, CoreAncestorRestamper, is registered unconditionally beside
        // CoreAncestorResolver (MetadataServiceExtensions.AddCoreAncestorResolver).
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestampJobHandler>();
        // #2159: the durable retry of an F3 release a re-file could not record inline (ADR-052: queue → ADR-004
        // IJobHandler). Its dependency, DocumentContainerRelocator, is registered unconditionally (DocumentsModule).
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Documents.RelocationReleaseRetryJobHandler>();
        // Field-mapping-server-write-path-r1 task 049 Part B: the "Assigned *" pass of a created root, queued by
        // RecordCreationService (ADR-052: queue → ADR-004 IJobHandler). It resolves AssignedAccessMaterializer (ExternalAccessModule)
        // only when it runs; IScheduledJobLease is SchedulingModule's. Both are registered unconditionally.
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Jobs.Handlers.AssignedAccessCreateGrantJobHandler>();
        // AI-coupled handlers relocated to Services/Ai/Jobs/ per task 051 (FR-E3); JobType strings unchanged
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Ai.Jobs.AppOnlyDocumentAnalysisJobHandler>();

        // spaarkeai-mcp-bff-api-r3 task 023 (FR-03, ADR-052: queue -> ADR-004 IJobHandler): the Copilot record pre-fill job, which reads a
        // draft's staged files from RecordDraftStore (WorkspaceModule, singleton) and calls the pre-fill services (WorkspaceModule,
        // scoped); IIdempotencyService is WorkersModule's. All unconditional, so IJobHandler enumeration never fails. The queue is the
        // producer tasks 024 (create) and 042 (update) call; concrete, no interface (ADR-010).
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Records.Jobs.RecordPrefillJobHandler>();
        services.AddScoped<Sprk.Bff.Api.Services.Records.Jobs.RecordPrefillQueue>();

        // Insights Engine Phase 1 — D-P8 SPE-upload consumer (task 050).
        // Zone B IJobHandler per SPEC §3.5 (Services/Jobs/Insights/) — injects
        // IInsightsAi only (the Zone-A → Zone-B facade) and routes JobType
        // "InsightsUniversalIngest" through the existing sdap-jobs queue.
        // Opt-in via AiProcessingOptions.InsightsIngest=true (Phase 1 default off);
        // queued from UploadFinalizationWorker.QueueNextStageAsync.
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Jobs.Insights.InsightsIngestJobHandler>();

        // Intake pipeline (spaarke-intake-pipeline-r1 task 012, FR-08): the harness registry, built from every
        // registered IIntakeHarness (one AddScoped<IIntakeHarness, …> line each). Scoped because IConsumerRoutingService
        // (RoutingModule, unconditional) and the harnesses are scoped. Unconditional: it has no AI dependency of its own.
        services.AddScoped<Sprk.Bff.Api.Services.Intake.Harnesses.IntakeHarnessRegistry>();
        // Task 015 (FR-09): the NDA harness, key "nda" (Binding row from task 012).
        services.AddScoped<Sprk.Bff.Api.Services.Intake.Harnesses.IIntakeHarness, Sprk.Bff.Api.Services.Intake.Harnesses.Nda.NdaIntakeHarness>();
        // spaarke-rules-engine-r1 task 511: the docketing harness, key "docketing" (its parts: RulesModule.IntakeHarness.cs).
        services.AddScoped<Sprk.Bff.Api.Services.Intake.Harnesses.IIntakeHarness>(sp =>
            sp.GetRequiredService<Sprk.Bff.Api.Services.Intake.Harnesses.Docketing.DocketingIntakeHarness>());

        // Intake run orchestrator (task 013, FR-07). ADR-052 placement: queue → ADR-004 IJobHandler in the BFF, with the run
        // row as the state machine (design §4 written reason: every stage uses BFF domain code; low volume; the one long wait,
        // approval, is a persisted status). Unconditional: IAgreementAi resolves to its Null peer when the AI gate is off
        // (the run is then held), and ITextExtractor has its Null peer too. Kill switches: IntakePipelineOptions, read per run.
        // Door returns plug in as IIntakeDoorReturn (Front Door 021b, Console 022, email 043 and Copilot 044 below).
        // Task 021c-5: bound with a validator (MaxSubjectsPerRun 1..3: above 3 the engine dispatch id cannot name the subject) checked at
        // start; a later invalid reload fails the reads of the options, which the review-path routes answer with their own 503.
        services.AddOptions<IntakePipelineOptions>()
            .Bind(configuration.GetSection(IntakePipelineOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<IntakePipelineOptions>, IntakePipelineOptionsValidator>();
        // Task 020 (FR-12): the requester status email. Called only by IntakeRunStore (the one owner of the request stage). Off until
        // IntakePipeline:StatusEmails:Enabled is true (ADR-032); it sends through CommunicationService, shared mailbox, app-only.
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IntakeStatusNotifier>();
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IntakeRunStore>();
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IntakeContentTextReader>();
        // Task 021c-4: the one intake document classifier (the run's Classify stage and the external classify route), with its Redis
        // cache through ITenantCache. Unconditional like its callers: IAgreementAi resolves to its Null peer when the AI gate is off.
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IntakeSubjectClassifier>();
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Intake.IntakeRunJobHandler>();

        // spaarke-ai-platform-consolidation-r1 task 063h (FR-25): the workflow runner, on the same runner core. ADR-052 placement: queue → ADR-004
        // IJobHandler in the BFF. Unconditional, like its own dependencies (NotificationRecipientAccess and IGenericEntityService are); the run
        // records (PlaybookRunRecordStore, DurableRunRecorder) exist only with the analysis services and are optional. Every workflow is off until
        // DurableRunner:Workflows:{key}:Enabled is true (ADR-032); no IDurableWorkflow is registered yet.
        services.AddOptions<Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunnerOptions>()
            .Bind(configuration.GetSection(Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunnerOptions.SectionName));
        services.AddScoped<Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunStore>();
        services.AddScoped<Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableWorkflowRegistry>();
        services.AddScoped<Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunAccessCheck>();
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunJobHandler>();
        // Task 017: the approval's claim / approve / reject transitions and their one authorization chain (the claim route and the
        // approve-intake / reject-intake executors). Scoped: it uses the caller's request and the scoped ContactUserRepresentation.
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IntakeApprovalService>();
        // Task 024: the run-status read of a request (the internal and external status routes, and the MCP status tool, task 044).
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IntakeRunStatusService>();
        // Tasks 021a and 021c-5 (FR-13): the Front Door door, called by the submit route (POST /servicerequests/{id}/submit) after its
        // gates. Unconditional (the route maps unconditionally; its dependencies are); off by IntakePipeline:Doors:FrontDoor (ADR-032).
        services.AddScoped<Sprk.Bff.Api.Services.Intake.FrontDoorIntake>();
        // Task 021b (FR-13 b/c): the Front Door door's Return (channel Front Door): release the approved ReturnRoles outputs through
        // CoreAncestorResolver's Return release (uac-r2 reviews it), then the one return message. Unconditional, like the orchestrator
        // that resolves it; a run reaches Return only after approval.
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IIntakeDoorReturn, Sprk.Bff.Api.Services.Intake.FrontDoorReturn>();

        // Task 022 (FR-14): the Console door. The run start is shared with the Front Door (IntakeRunStarter; it takes the plain ILogger, so a
        // factory), the submit service is the internal door's one writer of request, document and run (also for tasks 041 and 044), and the
        // Console's Return releases the outputs through the same code as the Front Door's (IntakeDoorReturnBase), then sends the submitter
        // one bell through NotificationService (owner 2026-12-10; already an unconditional singleton, AnalysisServicesModule B1). All
        // unconditional (the route maps unconditionally); the door ships off: IntakePipeline:Doors:Console (ADR-032).
        services.AddScoped(sp => new Sprk.Bff.Api.Services.Intake.IntakeRunStarter(
            sp.GetRequiredService<Sprk.Bff.Api.Services.Intake.IntakeRunStore>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Jobs.JobSubmissionService>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<Sprk.Bff.Api.Services.Intake.IntakeRunStarter>>()));
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IntakeRequestSubmitService>();
        // Task 040 (FR-17): the email door, called by IncomingCommunicationProcessor once an email is filed. Unconditional; ships off:
        // IntakePipeline:Doors:Email (ADR-032). A factory only for the column probe, which is the ancestor resolver's own.
        services.AddScoped(sp => ActivatorUtilities.CreateInstance<Sprk.Bff.Api.Services.Intake.IntakeMailboxStep>(
            sp, (Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.EntityColumnProbe)
                sp.GetRequiredService<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>().ProbeColumnsAsync));
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IIntakeDoorReturn, Sprk.Bff.Api.Services.Intake.ConsoleReturn>();
        // Task 043 (FR-20): the email door's Return: the same release, then one reply from the shared mailbox with the approved outputs.
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IIntakeDoorReturn, Sprk.Bff.Api.Services.Intake.EmailReturn>();
        // Task 044 (FR-21): a stored document submitted from Copilot, the filing question it asks (a factory for the column probe and the plain
        // ILogger), and the Copilot door's Return, the Console's on its own channel. Unconditional; ships off: IntakePipeline:Doors:Copilot (ADR-032).
        services.AddScoped(sp => new Sprk.Bff.Api.Services.Intake.IntakeFilingQuestion(
            sp.GetRequiredService<Spaarke.Dataverse.IGenericEntityService>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Communication.Engine.CommunicationContainerResolver>(),
            sp.GetRequiredService<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>().ProbeColumnsAsync,
            sp.GetRequiredService<ILogger<Sprk.Bff.Api.Services.Intake.IntakeFilingQuestion>>()));
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IntakeDocumentSubmit>();
        services.AddScoped<Sprk.Bff.Api.Services.Intake.IIntakeDoorReturn, Sprk.Bff.Api.Services.Intake.CopilotReturn>();

        // Intake engine plumbing (task 014, FR-07/FR-09; ADR-004 A2 claim check, ADR-052 placement: queue → ADR-004 consumer,
        // schedule → a scheduled message handled by an IJobHandler). All unconditional and inert without an engine: the staging
        // gateway is built on first use and the dispatcher holds the run when no staging endpoint is configured.
        //  - the dispatcher is called by a harness's Build step (task 015);
        //  - the timeout handler is the BFF's own scheduled message on the jobs queue (an IJobHandler);
        //  - the completion handler is registered CONCRETE ONLY, run solely by IntakeEngineCompletionProcessor, so a completion
        //    arriving on sdap-jobs finds no handler (the engine identity holds Sender on the completion queue only).
        services.AddSingleton<Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineStaging>();
        services.AddScoped<Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineDispatcher>();
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineTimeoutJobHandler>();
        services.AddScoped<Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineCompletionJobHandler>();
        //  - and its claim (a static descriptor, nothing constructed): the processor routes a completion by operation to the one handler
        //    type that claims it, built once at startup; startup fails when segment or redline is unclaimed (task 014 of
        //    specialist-legal-agents-contracts-r2).
        Sprk.Bff.Api.Services.Intake.Engine.EngineCompletionClaims.ClaimEngineCompletions<Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineCompletionJobHandler>(
            services,
            Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineOperations.Segment,
            Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineOperations.Redline);

        // The contract agents' engine operations (specialist-legal-agents-contracts-r2 task 014 part B; ADR-032, ADR-052). Their own switch
        // ContractAgents:EngineOperations:Enabled (off by default) is read per call by the three types below; intake's switches never
        // affect it and it never affects intake. Registration is UNCONDITIONAL and symmetric: every constructor dependency is registered on
        // every stamp (options, the scope's provider, the clock, intake's dispatcher and staging), and the run records, which exist only
        // where the AI services do, are resolved lazily after the switch. No Null peer is needed: with the switch off nothing is written,
        // staged or sent.
        //  - the dispatch service is called by a review function (task 020 onwards);
        //  - the timeout handler is an IJobHandler of its own job type on the jobs queue (not intake's IntakeEngineTimeout);
        //  - the completion handler is concrete only, claimed by operation like intake's, so a fault constructing it cannot touch
        //    an intake completion.
        services.Configure<Sprk.Bff.Api.Configuration.ContractEngineOptions>(
            configuration.GetSection(Sprk.Bff.Api.Configuration.ContractEngineOptions.SectionName));
        services.AddScoped<Sprk.Bff.Api.Services.Ai.ContractEngine.ContractEngineDispatchService>();
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Ai.ContractEngine.ContractEngineTimeoutJobHandler>();
        //  - the general contract review's ONE follow-up job (task 020; owner decision 2026-12-09, intake-r1 and consolidation-r1 conditions): the
        //    completion handler sends it through the sender when a review-segment completes, and its own IJobHandler runs the position plan, so the
        //    model call never runs on intake's completion processor. The handler never sends, submits or builds a job (ContractReviewJobNeverSendsGuardTests).
        services.AddScoped<Sprk.Bff.Api.Services.Ai.ContractEngine.ContractReviewJobSender>();
        services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Ai.ContractEngine.ContractReviewJobHandler>();
        services.AddScoped<Sprk.Bff.Api.Services.Ai.ContractEngine.ContractEngineCompletionHandler>();
        Sprk.Bff.Api.Services.Intake.Engine.EngineCompletionClaims.ClaimEngineCompletions<Sprk.Bff.Api.Services.Ai.ContractEngine.ContractEngineCompletionHandler>(
            services,
            [.. Sprk.Bff.Api.Services.Ai.ContractEngine.ContractEngineCompletionHandler.ClaimedOperations]);

        // The completion consumer is the ONE hosted service this adds, and only on a stamp that deploys the engine: no queue name,
        // no processor (ADR-032 conditional registration; the engine's queues exist only where it is deployed).
        if (!string.IsNullOrWhiteSpace(configuration["ServiceBus:IntakeEngineCompletionQueueName"]))
        {
            services.AddHostedService<Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineCompletionProcessor>();
        }

        // AI-dependent handlers (require IFileIndexingService and/or IOpenAiClient)
        // Mixed handlers (RagIndexing references Dataverse) stay in Services/Jobs/Handlers/;
        // pure-AI handler (BulkRagIndexing) relocated per task 051 (FR-E3)
        if (documentIntelligenceEnabled)
        {
            services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Jobs.Handlers.RagIndexingJobHandler>();
            services.AddScoped<Sprk.Bff.Api.Services.Jobs.IJobHandler, Sprk.Bff.Api.Services.Ai.Jobs.BulkRagIndexingJobHandler>();
        }

        // Service Bus client — THE single registration for the whole BFF (auth-v4 task 051 / FR-E2).
        //
        // Previously three modules each registered a ServiceBusClient singleton (WorkersModule at
        // Program.cs:75, OfficeWorkersModule at :124, and this one at :196). .NET DI resolves
        // last-registration-wins, so this was the only one anything ever received; the other two
        // were shadowed. They are now deleted and point here.
        //
        // Registration is UNCONDITIONAL and the credential decision is deferred to resolution time,
        // per ADR-032 / CLAUDE.md §10 F.1: the old shape gated registration on a credential being
        // present, so clearing the connection string would have silently un-registered the client
        // and every hosted service that injects it — the asymmetric-registration anti-pattern.
        // Failure now surfaces where it can be read (ServiceBusClientFactory.Create) instead of as
        // an unresolvable-dependency error naming a type nobody configured.
        services.AddSingleton(sp => Sprk.Bff.Api.Infrastructure.Auth.ServiceBusClientFactory.Create(
            sp.GetRequiredService<IOptions<ServiceBusOptions>>().Value,
            sp.GetRequiredService<Azure.Core.TokenCredential>()));

        // One shared sender (AMQP link) per queue/topic for every send site on that client, so a send reuses a link instead of
        // opening one (~300 ms on dev). The container disposes it at host shutdown, before the client it wraps.
        services.AddSingleton<Sprk.Bff.Api.Infrastructure.Auth.ServiceBusSenderCache>();

        // Registered as a singleton FIRST, then handed to the hosted-service and health-check
        // pipelines, so all three share ONE instance. AddHostedService<T>() alone registers only
        // IHostedService->T, and AddCheck<T>() would then construct a SECOND, stateless T via
        // ActivatorUtilities — a health check that can never observe the processor's auth-failure
        // state. (RoutingConsumerTypeHealthCheck has that same shape and gets away with it only
        // because its check re-derives everything from scratch.)
        services.AddSingleton<Sprk.Bff.Api.Services.Jobs.ServiceBusJobProcessor>();
        services.AddHostedService(sp => sp.GetRequiredService<Sprk.Bff.Api.Services.Jobs.ServiceBusJobProcessor>());

        // auth-v4 task 051 (FR-E2): make "authorized but processing nothing" visible. Persistent
        // Service Bus authorization failure previously left /healthz returning 200 while the queue
        // silently stopped draining.
        services.AddHealthChecks()
            .AddCheck<Sprk.Bff.Api.Services.Jobs.ServiceBusJobProcessor>(
                "servicebus-job-processing",
                failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
                tags: new[] { "jobs", "servicebus", "auth" });

        // Background hosted services
        services.Configure<Sprk.Bff.Api.Services.Ai.Jobs.EmbeddingMigrationOptions>(
            configuration.GetSection(Sprk.Bff.Api.Services.Ai.Jobs.EmbeddingMigrationOptions.SectionName));
        services.AddHostedService<Sprk.Bff.Api.Services.Ai.Jobs.EmbeddingMigrationService>();

        services.Configure<Sprk.Bff.Api.Services.Jobs.ScheduledRagIndexingOptions>(
            configuration.GetSection(Sprk.Bff.Api.Services.Jobs.ScheduledRagIndexingOptions.SectionName));
        services.AddHostedService<Sprk.Bff.Api.Services.Jobs.ScheduledRagIndexingService>();

        // RecordSyncJob — Dataverse to records-index sync (AIPU2-041). GitHub #3321: an ADR-036 scheduled job (ADR-052: the hand-rolled
        // timer migrated when its behaviour changed), so one instance runs each tick under the host's lease. Enabled and
        // IntervalMinutes are read at startup; the admin job endpoints enable or disable it at run time.
        var recordSync = configuration.GetSection(Sprk.Bff.Api.Services.Jobs.RecordSyncOptions.SectionName);
        services.Configure<Sprk.Bff.Api.Services.Jobs.RecordSyncOptions>(recordSync);
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, TimeProvider.System);
        Spaarke.Scheduling.ScheduledJobServiceCollectionExtensions.AddScheduledJob<Sprk.Bff.Api.Services.Jobs.RecordSyncJob>(
            services,
            Sprk.Bff.Api.Services.Jobs.RecordSyncJob.CronFor(recordSync.GetValue("IntervalMinutes", 30)),
            enabled: recordSync.GetValue("Enabled", false));

        services.Configure<ReindexingOptions>(
            configuration.GetSection(ReindexingOptions.SectionName));

        // AI Platform Foundation Options
        services.Configure<LlamaParseOptions>(configuration.GetSection("LlamaParse"));
        services.Configure<AiSearchOptions>(configuration.GetSection("AiSearch"));

        logging.AddConsole();
        // D9-01 (config-deployment): removed 6 Console.WriteLine startup echoes that bypassed the
        // ILogger/OTel pipeline. These ran at service-registration time (pre-host-build) with no
        // ILogger available; the AddHostedService registrations above are the source of truth.

        return services;
    }
}
