using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Tools;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Resolution;
using Sprk.Bff.Api.Services.Finance.Coding;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Finance.Tools;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Infrastructure.DI;

public static class FinanceModule
{
    /// <summary>
    /// True when the real <c>IInvoiceAi</c> is bound: the compound AI gate of <c>AnalysisServicesModule</c>
    /// (<c>Analysis:Enabled</c>, default true, and <c>DocumentIntelligence:Enabled</c>). The invoice attachment classification job
    /// (ebilling-r1 task 208) is registered only then. Not a new switch: the same two keys, read the same way.
    /// </summary>
    internal static bool RegistersInvoiceAttachmentClassification(IConfiguration configuration) =>
        configuration.GetValue<bool>("DocumentIntelligence:Enabled") && configuration.GetValue<bool>("Analysis:Enabled", true);

    public static IServiceCollection AddFinanceModule(this IServiceCollection services, IConfiguration configuration)
    {
        // ============================================================================
        // Finance Intelligence Module Configuration (ADR-013: Extend BFF)
        // ============================================================================
        // Bind FinanceOptions from "Finance" configuration section
        // Provides: FinanceSummaryCacheTtlMinutes (and the file store settings)
        // task 061 fail-fast sweep: canonical AddOptions chain with ValidateOnStart. No member is required (all have
        // safe defaults).
        // ebilling-r1 tasks 092 and 124 retired both eBilling SPE container keys (Finance:EbillingOutputContainerId and
        // Finance:ProcedureLibraryContainerId): every eBilling file is a Stored File in Finance:FileStore, so FinanceOptionsValidator
        // checks only the file store and IOptionsDriftTests demands no container key.
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<FinanceOptions>, FinanceOptionsValidator>();
        services.AddOptions<FinanceOptions>()
            .Bind(configuration.GetSection(FinanceOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // ============================================================================
        // eBilling flag (ebilling-r1 task 040, FR-45, ADR-018 rule 2, ADR-032)
        // ============================================================================
        // ONE flag for the whole capability: Ebilling:Enabled (default false). No per-service flags, except the temporary hard-rule guard Ebilling:StoredFileReconcileEnabled (default false; StoredFileReconcileJob stays off until F4 is merged and DEF-044 is fixed).
        // FLAG-OFF REGISTRATION RULE (every later eBilling task follows this):
        //   * eBilling services register UNCONDITIONALLY - no `if (ebillingEnabled)` registration gates.
        //   * The kill switch is the endpoint filter (chain RequireEbillingEnabled() AFTER each eBilling
        //     route's authorization filter; it returns 503 `ebilling.disabled`) plus the job-handler check
        //     (an eBilling IJobHandler reads EbillingOptions.Enabled itself - ADR-018 "same flag in
        //     endpoints and async handlers").
        //   * A Null-Object peer (ADR-032) is needed ONLY where an eBilling service depends on something
        //     that is itself conditionally registered - e.g. the AI facade IInvoiceAi, which already has
        //     NullInvoiceAi. Do not add a Null peer for a service just because eBilling is off.
        //   * The flag never bypasses or replaces authorization.
        services.AddOptions<EbillingOptions>()
            .Bind(configuration.GetSection(EbillingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // eBilling settings (ebilling-r1 task 025, FR-48, D-59): the one audited sprk_ebillingsetting row, read with a
        // 30 s IMemoryCache copy (ADR-009 exception documented on the class). Singleton: it takes a scope per load for the
        // scoped IGenericEntityService, so background jobs and requests share one cache. Unconditional (see the flag rule above).
        services.AddSingleton<IEbillingSettingsReader, EbillingSettingsReader>();

        // Invoice totals (ebilling-r1 task 016, FR-07, I-1, D-42): the one server-side owner of an invoice's five totals and its
        // Adjustment-line amounts. Scoped: stateless, holds only the (singleton) Dataverse clients. Unconditional (flag rule above).
        services.AddScoped<IInvoiceTotalsService, InvoiceTotalsService>();

        // Invoice resolution (ebilling-r1 task 046, FR-23, D-47, D-69): Processing Pipeline step 2 - arithmetic checks, timekeeper
        // match against the firm roster (exact, normalized, AI-assisted through IInvoiceAi.GenerateEmbeddingAsync only), rate
        // lookup in the Published rate card, and the combined confidence per field. Scoped: IInvoiceAi and IGenericEntityService
        // are scoped, and TimekeeperMatcher keeps its embedding memo per call, not per instance. Unconditional (flag rule above):
        // IInvoiceAi already has its Null peer, so the AI-assisted name step degrades to "unmatched" when AI is off.
        // Caller: task 049 (pipeline orchestration). IInvoiceResolutionService is the seam 049's tests fake.
        services.AddScoped<TimekeeperMatcher>();
        services.AddScoped<IInvoiceResolutionService, InvoiceResolutionService>();

        // Billing compliance evaluation (ebilling-r1 task 072, FR-25, D-23 in-memory strategy): BillingFactLoader reads the published
        // billing rules (the legacy client-default and firm sets, and the Procedure stream through the static ProcedureResolver, 082c: no
        // registration), the core record, the firm's priors and their secure roots (D-112) once per submission; InvoiceComplianceEvaluator
        // selects the versions in force per line (rank and PrecedenceOf, 082c), gates them (FR-24) and runs the 071 handlers. Writes nothing. Concrete (ADR-010: no interface, one implementation each). Scoped:
        // the loader holds the scoped SecureChildShareSynchronizer (ExternalAccessModule, unconditional); the gate PolicyVersionValidator
        // is a singleton (SignalsModule). Unconditional (flag rule above). Caller: task 049 (pipeline orchestration).
        services.AddScoped<Sprk.Bff.Api.Services.Signals.Billing.BillingFactLoader>();
        services.AddScoped<Sprk.Bff.Api.Services.Signals.Billing.InvoiceComplianceEvaluator>();

        // Submission rejection rule (ebilling-r1 task 073, FR-26, I-5, NFR-06; Processing Pipeline step 5): decides Accepted / Rejected from
        // the evaluator's findings (consequence Reject, every read field at or above the threshold, reject-eligible type). Concrete (ADR-010:
        // no interface, one implementation). Singleton: its only dependency is the singleton settings reader and it holds no state; the
        // threshold is read on every decision, so a change applies at once. Unconditional (flag rule above). Caller: task 049.
        services.AddSingleton<SubmissionRejectionRule>();

        // Invoice lifecycle (ebilling-r1 task 014, FR-06, I-6, ADR-002): the single server-side owner of sprk_invoice
        // statecode / statuscode. Scoped, unconditional (write-path owner; see the flag rule above). Callers: 103, 104, 150, 151.
        services.AddScoped<IInvoiceLifecycleService, InvoiceLifecycleService>();

        // Notification seam of the submission pipeline (ebilling-r1 task 049 part A, Processing Pipeline step 9): the processor reports every
        // Accepted / Rejected submission here after its decision commits. Task 132 replaced the no-op default with the job-enqueuing sink
        // (NoOpEbillingNotificationSink stays as the seam's test double), so the interface is a real seam with two implementations (ADR-010).
        // Scoped like its callers (the pipeline's scoped processor). Unconditional (flag rule above): the processor always calls it.
        services.AddScoped<IEbillingNotificationSink, EbillingNotificationSink>();

        // eBilling notifications (ebilling-r1 task 132, FR-39, FR-35, FR-50, ADR-004): the one enqueuer (103 approve, 104 reject / return, the sink above),
        // the recipients reader and the job. Concrete (ADR-010: one implementation each), scoped (the recipients and the job hold scoped Dataverse
        // services; the enqueuer holds the scoped JobSubmissionService's dependencies). Unconditional (flag rule above): the job reads EbillingOptions.Enabled
        // itself (ADR-018) and the routes carry the kill switch.
        services.AddScoped<EbillingNotificationEnqueuer>();
        services.AddScoped<Sprk.Bff.Api.Api.ExternalAccess.EbillingRecipientAccessRule>(); // the outcome route's row rule, asked for a recipient (D-70); concrete, no interface
        services.AddScoped<EbillingNotificationRecipients>();
        services.AddScoped<IJobHandler, Sprk.Bff.Api.Services.Jobs.Handlers.EbillingNotificationJobHandler>();

        // The external notification feed's eBilling source (task 132): derived from invoice status, each invoice re-checked by the outcome route's own
        // rule. Scoped (it holds the scoped participation and data services). Unconditional; the feed route carries the module and ceiling checks.
        services.AddScoped<Sprk.Bff.Api.Api.ExternalAccess.EbillingFeedSource>();

        // Submission outcome bell (ebilling-r1 task 095b): the job handler tells the submitter, in the model-driven app's bell, when a submission
        // reaches a final status (after it is committed; never fails or delays the outcome). Concrete (ADR-010: one implementation; no second
        // is planned, task 132's channels are the sink's). Scoped like the handler that calls it. Unconditional (flag rule above): NotificationService
        // is a singleton registered by AnalysisServicesModule's unconditional notification services.
        services.AddScoped<SubmissionOutcomeNotifier>();

        // Rate card and timekeeper import / publish (ebilling-r1 task 078, FR-29 / FR-08): template, all-or-nothing import into a Draft card,
        // overlap re-check and publish. Concrete (ADR-010: no interface, no second implementation). Scoped: holds the scoped Dataverse
        // clients and the SPE facade. Unconditional (flag rule above); the routes carry the kill switch.
        services.AddScoped<RateCardImportService>();
        // Billing rule sets (ebilling-r1 task 076, FR-28): create from a source document, review proposals, edit / accept / reject, publish
        // (PolicyVersionValidator, all or nothing, immutable versions), assign, visibility, and the one firm-facing clause-visibility decision.
        // Concrete (ADR-010: no interface, no second implementation). Scoped: holds the scoped SPE facade and ownership resolver; it uses the
        // singleton PolicyVersionValidator and RuleBodyDescriber (SignalsModule). Unconditional (flag rule above); the routes carry the kill switch.
        services.AddScoped<RuleSetService>();
        // Procedures and Procedure Versions (ebilling-r1 task 081, EB-D-148): create, version (copy-forward), publish in one transaction,
        // retire, and the caller-scoped retire preview. Concrete (ADR-010: no interface, no second implementation). Scoped: it holds the
        // scoped RuleSetService and ownership resolver; it uses the singleton SignalClosureService (SignalsModule) for the one selection and
        // close. AffectedInvoiceCounter is the one caller-scoped "open invoices you can see" count (081 and 089 share it); scoped over the
        // per-request CallerRecordAccessProbe (ExternalAccessModule). Unconditional (flag rule above); the routes carry the kill switch.
        services.AddScoped<AffectedInvoiceCounter>();
        services.AddScoped<ProcedureService>();
        // Procedure assignments and record overrides (ebilling-r1 task 089b, EB-D-148, model 6.2 / 6.3): assign, pin or exclude a Procedure
        // and exclude a rule for one core record; 089c adds change rule and remove. Concrete (ADR-010). Scoped: it holds the scoped ownership
        // resolver. Unconditional (flag rule above); the routes carry the kill switch.
        services.AddScoped<ProcedureAssignmentService>();
        // ebilling-r1 task 117 (model 5.2 / 12, O-17): the no-plugin cleanup after a core record's delete — retires each record-scoped rule
        // set left with no record (RuleSetService, the one rule-set lifecycle writer) and deletes each assignment row left with no core record
        // (ProcedureAssignmentService). ADR-036 IScheduledJob, ADR-052 "BFF, schedule". Registered DISABLED, as CommunicationThreadFilingSweepJob:
        // it runs when an admin triggers it (POST /api/admin/jobs/finance-record-rule-set-retire/trigger) or enables the schedule, and writes only
        // while RecordRuleSetRetireSweep:Apply is true (task 079 switches it on with the owner's OK).
        services.AddScheduledJob<RecordRuleSetRetireJob>(RecordRuleSetRetireJob.CronOf(configuration), enabled: false);
        services.AddScoped<RecordProcedureReadService>(); // ebilling-r1 task 084: the caller-read lists of a record's Procedures and rules in force
        services.AddScoped<BillingGuidelinesService>(); // ebilling-r1 task 135 (FR-49): the SPA Billing Guidelines read; the route carries the kill switch

        // Rule drafting job (ebilling-r1 task 075, FR-27): ADR-004 IJobHandler, the same shape as the other Finance handlers. Reads the rule
        // set's source document, asks IInvoiceAi.DraftRulesAsync (which has its Null peer, so AI-off is a clear Poisoned outcome, not a
        // missing registration), and stores validated proposals through RuleSetService. §11: no new interface (ADR-010).
        services.AddScoped<IJobHandler, BillingRuleDraftJobHandler>();
        // Invoice Review context panel (ebilling-r1 task 106, FR-33): read-only, deterministic assembly of five independent sections for
        // one invoice (core record, budget rollups, other invoices, disallow history, rate history). Concrete (ADR-010: no interface, no second
        // implementation). Scoped: per-request, holds the (singleton) generic Dataverse client. Unconditional (flag rule above); the route carries the kill switch.
        services.AddScoped<InvoiceContextService>();
        // Invoice Review related work product (ebilling-r1 task 107, FR-34): candidate documents of one fee line from Dataverse (core record,
        // author, window), each checked for Read as the caller, ranked by ISemanticSearchService in documentIds scope. Concrete (ADR-010).
        // Scoped (holds the scoped AuthorizationService and search). Unconditional (flag rule above); ISemanticSearchService resolves to its
        // Null-Object (AnalysisServicesModule, ADR-032 P3) when AI is off, so the answer is "unavailable", never a silent empty.
        services.AddScoped<InvoiceRelatedWorkService>();
        // Invoice Review read model and line decisions (ebilling-r1 task 100, FR-31, D-64, D-75). Two concrete services (ADR-010: no interface, one
        // implementation each). Scoped: per request, they hold the scoped AuthorizationService (read) and the singleton generic Dataverse client, 016 totals,
        // 074 recorder and processing lock (decisions). Unconditional (flag rule above); the routes carry the kill switch. The read model also takes
        // the caller's IDataverseUserClient and EarlierInvoiceReadability (SignalsModule, unconditional) for the D-176 Duplicate check (task 119).
        services.AddScoped<InvoiceReviewReadService>();
        // Read-time Procedure-change banner (ebilling-r1 task 113, model 8.2): the review read model's one extra member, computed on GET /review only,
        // for an internal caller of an open invoice. Concrete (ADR-010: no interface, one implementation). Scoped, like the read model that holds it.
        // It reads the Procedure rows with the singleton app-only Dataverse client (the evaluation's identity) and writes nothing. Unconditional (flag
        // rule above): the read model that takes it maps unconditionally.
        services.AddScoped<ProcedureChangeBanner>();
        services.AddScoped<InvoiceLineDecisionService>();
        // Invoice-level adjustments (ebilling-r1 task 102, FR-32, D-74): add / remove an Adjustment line and the rule list; 016 owns the amounts and totals.
        services.AddScoped<InvoiceAdjustmentService>();
        // Firm-visible outcome projection (ebilling-r1 task 130a, FR-38, D-66, EB-D-202): read-only, no caller check (its callers establish that the
        // invoice may be shown). Concrete (ADR-010: no interface, one implementation). Scoped: it holds the singleton generic Dataverse client. It takes
        // the clause reader as a delegate resolved lazily, as ExternalInvoiceHiding is, so it does not hold RuleSetService's nine dependencies.
        // Unconditional (flag rule above); the routes (130b) carry the kill switch.
        services.AddScoped<FirmClauseReader>(sp => (policyVersionId, invoiceId, ct) =>
            sp.GetRequiredService<RuleSetService>().GetFirmClauseAsync(policyVersionId, invoiceId, ct));
        // 130b: the writer identity (BillingDecisionRecorder.WriterUserIdAsync, the source 165b's readers use) is passed as a delegate, resolved lazily, so
        // a reason comes only from a Decision Record the writer created and the singleton recorder is not built for an invoice with no decided lines.
        services.AddScoped<FirmFindingsProjection>(sp => new FirmFindingsProjection(
            sp.GetRequiredService<Spaarke.Dataverse.IGenericEntityService>(),
            sp.GetRequiredService<FirmClauseReader>(),
            ct => sp.GetRequiredService<BillingDecisionRecorder>().WriterUserIdAsync(ct),
            sp.GetRequiredService<ILogger<FirmFindingsProjection>>()));
        // Firm notice (ebilling-r1 task 131, FR-50, D-60): composes the notice from the projection above and the prose of IInvoiceAi.DraftFirmNoticeAsync
        // (the Null peer when the AI kill switch is off: the composer then uses its fixed template, never a 500). Concrete (ADR-010), scoped: it holds the
        // scoped projection. Unconditional (flag rule above); the draft route carries the kill switch. The public constructor is the DI one.
        services.AddScoped<FirmNoticeComposer>();
        // Add line (ebilling-r1 task 164, EB-D-188): a reviewer-typed Fee or Expense line. Concrete (ADR-010), scoped: it holds the scoped CodeSetResolver,
        // IInvoiceResolutionService, BillingFactLoader and InvoiceComplianceEvaluator. Unconditional (flag rule above); the route carries the kill switch.
        services.AddScoped<InvoiceLineAddService>();
        // Value and code corrections (ebilling-r1 task 101 part B1, FR-31, FR-22, D-64): the D-64 correction rows and the corrected value. Concrete (ADR-010).
        // Scoped: it holds the scoped CodeSetResolver and the scoped EligibleApproverResolver. Unconditional (flag rule above); the routes carry the kill switch.
        services.AddScoped<InvoiceCorrectionService>();
        // B2b-1: the follow-through of a saved correction (re-evaluation diff, findings patch, line status), the service's onValueWritten seam. Concrete
        // (ADR-010), scoped: it holds the scoped BillingFactLoader and InvoiceComplianceEvaluator. Unconditional (flag rule above). B2b-2: it also takes the
        // singleton SignalWriter (SignalsModule) for the Signals step; no registration added.
        services.AddScoped<InvoiceCorrectionReevaluation>();
        // UTBMS line coding (ebilling-r1 task 047, FR-22, D-46): resolves an invoice's code set (CodeSetResolver), codes its
        // lines through IInvoiceAi.CodeLinesAsync in chunks, and refuses any code outside the set (ILineCodingService).
        // Scoped (they hold the scoped IInvoiceAi and the scoped suggestion provider; IGenericEntityService is a singleton);
        // unconditional (flag rule above - IInvoiceAi is always registered, as NullInvoiceAi when AI is off).
        // ICodeSetSuggestionProvider is the FR-22 step 4 seam. Task 048: CodeSetProposalService is the AI provider (it replaces
        // NoCodeSetSuggestionProvider here) and also serves the code-set-mapping routes (proposals, confirm). One scoped instance plays
        // both roles, so its per-scope code-set embeddings are loaded once. Unconditional (flag rule above): IInvoiceAi has its Null
        // peer, which throws the feature-disabled exception rather than guessing.
        services.AddScoped<CodeSetProposalService>();
        services.AddScoped<ICodeSetSuggestionProvider>(sp => sp.GetRequiredService<CodeSetProposalService>());
        services.AddScoped<CodeSetResolver>();
        services.AddScoped<ILineCodingService, LineCodingService>();
        // Tracking numbers (ebilling-r1 task 045, FR-10, D-37, D-87, ADR-002): the single server-side owner of a submission's
        // {firm invoice number}.{n} and sprk_submissionsequence, and the creator of the submission row that carries them; made unique
        // by the (firm, tracking number) alternate key with a bounded retry. Scoped (takes the scoped IGenericEntityService),
        // unconditional (flag rule above). Caller: 044 (a resubmission, D-37, is a new submission through the same route).
        services.AddScoped<ITrackingNumberAllocator, TrackingNumberAllocator>();
        // Invoice submission (ebilling-r1 task 044, FR-17): the one intake both the SPA and the internal route call (validate, store the
        // PDF, create the document and the submission through the allocator, enqueue processing). Concrete (ADR-010: one implementation).
        // Scoped like its scoped dependencies (SpeFileStore, RecordContainerResolver, the allocator); unconditional (flag rule above).
        services.AddScoped<InvoiceSubmissionService>();
        // 050a review round 3 (uac-r2 F1-a / F1-b): the isolation rule of a confirmed existing document, decided at confirm (the service above)
        // and again at commit (the persister below), over uac-r2's SecureChildShareSynchronizer.SecureRootsAboveAsync. Concrete (ADR-010: one
        // implementation). Scoped like the synchronizer it composes (ExternalAccessModule); every dependency is registered unconditionally.
        services.AddScoped<ExistingDocumentIsolationCheck>();
        // Submit Invoice from an email (ebilling-r1 task 095, model §9.1): the from-email route's orchestration (marks, firm, replay, the
        // in-process Office save, the .eml's resolution), scoped like its scoped dependencies (the Office save, InvoiceSubmissionService).
        // The seam onto Submit Invoice is task 094's operation (it replaced 095's not-yet-available stand-in): step 1, the intake's checks,
        // step A, the marked parts read out of the .eml and staged with their source, the submission and its job. Scoped like its scoped
        // dependencies (InvoiceSubmissionService, the allocator, StoredFileService). The .eml's byte read (EmlMarkedPartReader, which the
        // operation calls at staging) is scoped like IGenericEntityService and SpeFileStore. All unconditional (flag rule above).
        services.AddScoped<FromEmailSubmissionService>();
        services.AddScoped<ISubmitInvoiceFromEmail, SubmitInvoiceFromEmailOperation>();
        services.AddScoped<EmlMarkedPartReader>();
        // Billing Decision Records (ebilling-r1 task 074, FR-30, D-75, D-100, D-101): the one Finance-side owner of a billing decision's record,
        // over the writer's additive WriteBillingDecisionAsync. Concrete (ADR-010: no interface, one implementation). Singleton: it holds no
        // state and its dependencies are singletons (DecisionRecordWriter, SignalsModule; IIdentityNormalizationService, MembershipModule, for
        // the deciding user's contact, K3). Unconditional (flag rule above).
        // Callers: 049, 100, 103, 104, 105.
        services.AddSingleton<BillingDecisionRecorder>();

        // Override / Return of a blocked internal submission (ebilling-r1 task 105, FR-19, FR-37, D-24, D-73, D-76). Concrete (ADR-010: no
        // interface, one implementation). Scoped like its scoped dependencies (IGenericEntityService, IInvoiceLifecycleService). The privilege
        // check is a static class over the existing CallerRecordAccessProbe, so it adds no registration. Unconditional (flag rule above). The
        // blocked view also takes the caller's IDataverseUserClient and EarlierInvoiceReadability (SignalsModule) for the D-176 Duplicate check
        // (task 119 round 2, DuplicateDetailGate, shared with InvoiceReviewReadService).
        services.AddScoped<SubmissionOverrideService>();

        // Approval (ebilling-r1 task 103, FR-35, FR-11, D-40, D-72, D-78): the eligible-approver resolver (live at approve, recheck on GET,
        // 049's acceptance step, the refresh job) and the approve service. Concrete (ADR-010). Scoped like their scoped dependencies
        // (InvoiceLineDecisionService, IInvoiceLifecycleService). Unconditional (flag rule above); the routes and the job read the kill switch.
        // The refresh is an ADR-036 scheduled job (no BackgroundService), every 15 minutes.
        services.AddScoped<EligibleApproverResolver>();
        services.AddScoped<InvoiceApprovalService>();

        // Set firm on a held no-firm invoice (ebilling-r1 task 095d-1b, notes 095c 16.4-16.7): concrete (ADR-010), scoped like its scoped
        // dependencies (IGenericEntityService, InvoiceSubmissionService, CoreAncestorResolver). It hands its one-transaction apply to the
        // allocator (095d-1a), the number columns' only writer. Unconditional (flag rule above); the route reads the kill switch.
        services.AddScoped<InvoiceAssignFirmService>();

        // Assign a firm to a core record from the Outlook pane (ebilling-r1 task 095g, EB-D-224): the one writer of the record's assigned
        // law-firm slots for that route, which then runs the Assigned-To owner (AssignedAccessMaterializer, ExternalAccessModule) inline.
        // Concrete (ADR-010), scoped like its scoped dependencies. Unconditional (flag rule above); the routes read the kill switch.
        services.AddScoped<CoreRecordFirmAssignmentService>();

        // Reject and Return to Firm of an invoice (ebilling-r1 task 104, FR-36): concrete (ADR-010), scoped like the approval service it follows.
        services.AddScoped<InvoiceRejectReturnService>();

        // AP export batch (ebilling-r1 task 150, FR-41, EB-D-178): the service (claim, generate, store, send) and the one seam that decides who may export.
        // Concrete (ADR-010), scoped like the Stored File service and the lifecycle service it uses. Unconditional (flag rule above); the routes read the kill switch.
        services.AddScoped<ApExportAuthorization>();
        services.AddScoped<ApExportService>();

        // Email to AP and Mark Sent to AP (ebilling-r1 task 151c-1a, EB-D-181 / EB-D-182): the delivery service and the one seam over the communication
        // send (CommunicationService is sealed). Concrete (ADR-010), scoped like ApExportService and the Stored File service they use. Unconditional (flag
        // rule above); the routes read the kill switch.
        services.AddScoped<ApExportMailer>();
        services.AddScoped<ApExportDeliveryService>();
        services.AddScheduledJob<EligibleApproverRefreshJob>(EligibleApproverRefreshJob.DefaultCronSchedule);

        // Invoice submission processing (ebilling-r1 task 049 parts B-E, FR-20 / FR-21, D-101; Processing Pipeline steps 1-9). The pipeline is
        // three scoped components behind the seams the handler tests fake, plus the ADR-004 job handler that composes them:
        //   * IInvoiceSubmissionProcessor  - read (043), resolve (046), code (047), evaluate (072), decide (073); writes nothing.
        //   * IInvoiceSubmissionPersister  - the one all-or-nothing transaction (invoice, its Stored File row, lines, approval, the source
        //     guard, submission link), then the commit gate.
        //   * IInvoiceSubmissionAfterSteps - Signals, the automatic rejection's Decision Record, notification, terminal status last.
        //   * InvoiceSubmissionProcessingJobHandler - payload, the eBilling flag (read by the handler itself), the per-submission lock, the
        //     step-0 re-read, the document download, and the mapping of every result to a JobOutcome.
        // Scoped like their scoped dependencies (IGenericEntityService, IInvoiceAi, the evaluator, the lifecycle and totals services). Every
        // dependency is registered unconditionally (the flag rule above; IInvoiceAi has its Null peer, so AI-off is a Failed submission with
        // ai.invoice.disabled, not a missing registration). The queue consumer is the handler's job type, InvoiceSubmissionService.JobType.
        services.AddScoped<IInvoiceSubmissionProcessor, InvoiceSubmissionProcessor>();
        services.AddScoped<IInvoiceSubmissionPersister, InvoiceSubmissionPersister>();
        services.AddScoped<IInvoiceSubmissionAfterSteps, InvoiceSubmissionAfterSteps>();
        //   * SubmissionCommitGate (ebilling-r1 task 094; procedure-and-file-model 9.1 steps 5-6) - the post-commit gate of every channel,
        //     shared by the persister (after its commit), the after-steps' resume (first) and the handler (a held undo): the source re-run,
        //     the flip of every file, and the undo. Concrete (ADR-010: one implementation). Scoped like the isolation check and the share
        //     synchronizer it composes. It replaces 050a's InvoiceDocumentRefile (retired: a Submit Invoice source is copied, never re-filed).
        services.AddScoped<SubmissionCommitGate>();
        services.AddScoped<IJobHandler, InvoiceSubmissionProcessingJobHandler>();

        // The rules re-run after Set firm (ebilling-r1 task 095d-2b-1; EB-D-185..187; notes/095d-2b-1.md). Unconditional (flag rule above;
        // the handler reads the kill switch, so a queued message never dead-letters NoHandler). Scoped like their scoped dependencies.
        //   * InvoiceSubmissionProcessor (concrete) - the re-run calls EvaluateFromReadAsync, which is not on IInvoiceSubmissionProcessor (the
        //     049 seam the handler tests fake). Existing: the interface registration above. Extension: widening the 049 seam would put a
        //     re-run-only entry point on every fake of it. Cost of nothing: InvoiceSubmissionRerun cannot be resolved, so no re-run runs.
        //   * InvoiceSubmissionRerun (concrete, ADR-010: one implementation) - the re-run's evaluation and its one commit (095d-2a-2). Existing:
        //     the persister (writes an intake once) and InvoiceCorrectionReevaluation (one field's diff). Extension: neither may re-evaluate a
        //     committed outcome. Cost of nothing: the job handler cannot be built, and the rerun-pending hold never lifts.
        //   * InvoiceSubmissionRerunJobHandler (Services/Ai/Jobs: the re-run can call AI coding, uac-r2 Q7) - the queued, retried run Set firm
        //     enqueues. Existing: the 049 handler. Extension: its "never re-evaluate a linked submission" invariant. Cost of nothing: Set
        //     firm's enqueued message dead-letters NoHandler and the invoice stays held for ever.
        services.AddScoped<InvoiceSubmissionProcessor>();
        services.AddScoped<InvoiceSubmissionRerun>();
        services.AddScoped<IJobHandler, Sprk.Bff.Api.Services.Ai.Jobs.InvoiceSubmissionRerunJobHandler>();

        // ============================================================================
        // Invoice Review Service (human-in-the-loop confirmation workflow)
        // ============================================================================
        // Scoped: confirms a classified document as an invoice by creating its Internal submission through InvoiceSubmissionService
        // (050a, D-134: no confirm path creates an invoice; the submission job creates it), and rejects documents. Scoped like
        // InvoiceSubmissionService.
        services.AddScoped<IInvoiceReviewService, InvoiceReviewService>();

        // ============================================================================
        // Invoice Search Service (semantic search for invoices)
        // ============================================================================
        // Scoped: performs semantic search across invoices using Azure AI Search
        // Generates embeddings via IOpenAiClient (text-embedding-3-large)
        // Hybrid search: vector + semantic reranking for best results
        // Uses SearchIndexClient for accessing spaarke-invoices-index
        //
        // Depends on IOpenAiClient + SearchIndexClient — both gated on DocumentIntelligence:Enabled.
        var documentIntelligenceEnabled = configuration.GetValue<bool>("DocumentIntelligence:Enabled");
        if (documentIntelligenceEnabled)
        {
            services.AddScoped<IInvoiceSearchService, InvoiceSearchService>();
        }
        else
        {
            // L2 — NullInvoiceSearchService (P3 Fail-Fast). Task 011 Phase 1b Tier 2, D-09 §2 L2.
            // FinanceEndpoints.SearchInvoices consumes IInvoiceSearchService unconditionally;
            // registering Null-Object here keeps DI param-inference green when
            // DocumentIntelligence:Enabled=false. Endpoint catch converts to 503 ProblemDetails.
            services.AddScoped<IInvoiceSearchService, NullInvoiceSearchService>();
        }

        // ============================================================================
        // Finance Summary Service (counted spend, budget and recent invoices, with caching)
        // ============================================================================
        // Scoped: composes financial summary for a matter from multiple sources
        // Sources (ebilling-r1 task 198, ISS-063 #3832): the counted invoices from FinanceBaseValues.ReadCountedInvoicesAsync (D-103
        // statuses with the approve record, EB-D-208), the budget sum and the spend/velocity formulas of FinanceRollupService, so the
        // figures equal the rollup's; recent invoices (last 5). A budget with no counted invoice gives spend 0 (EB-D-275). Active signals:
        // always empty; spend alerts are "not available here" until task 201 reads them as the caller (EB-D-277).
        // sprk_spendsnapshot and sprk_spendsignal are no longer read. Takes BillingDecisionRecorder (writer id) and TimeProvider,
        // both already registered.
        // Caching: Redis-backed with TTL from FinanceOptions (default: 5 minutes)
        // Invalidation: TTL only. InvalidateSummaryAsync has no caller; the summary reads base rows, not the rollup's stored columns,
        // so the rollup path does not invalidate it.
        services.AddScoped<IFinanceSummaryService, FinanceSummaryService>();

        // ebilling-r1 task 201 (EB-D-277): the matter's open spend, budget and utilization alerts the caller can see, read AS THE CALLER per
        // request through SignalReadService (narrowed to the matter and the finance policies, FinanceSignalPolicies). Scoped like
        // SignalReadService, which it takes. Never cached: the summary above is shared across users (ADR-009), the alerts are not.
        services.AddScoped<IMatterFinanceAlertReader, MatterFinanceAlertReader>();

        // ============================================================================
        // Playbook Lookup — MOVED to AnalysisServicesModule
        // ============================================================================
        // ai-architecture-redesign-r1 task 006 (FR-P0-05, 2026-07-05): IPlaybookLookupService
        // is an AI playbook service that landed here during earlier Finance accretion. Its real
        // registration now lives in AnalysisServicesModule.AddPlaybookServices (compound
        // Analysis:Enabled && DocumentIntelligence:Enabled gate); the ADR-032 P3 Null-Object peer
        // is registered in AnalysisServicesModule.AddNullObjectsForCompoundOff so unconditional
        // consumers (ChatEndpoints, WorkspaceFileEndpoints, Workspace prefill services) keep
        // resolving and surface the 503 kill-switch pattern when the compound AI gate is OFF.

        // ============================================================================
        // Dataverse Update Handler (low-level update operations with concurrency control)
        // ============================================================================
        // Scoped: handles Dataverse entity updates with optimistic concurrency and retry logic
        // NOT a tool handler. ebilling-r1 task 050b deleted OutputOrchestratorService, its only injector; the handler's
        // static helpers are still used by FieldMappingEndpoints and UpdateRecordActionCore, and the instance is kept
        // for the writer guards that resolve it (see projects/ebilling-r1/notes/050b-retire-legacy-extraction.md).
        // Features: row version checking, exponential backoff, concurrency conflict detection
        services.AddScoped<IDataverseUpdateHandler, DataverseUpdateHandler>();

        // ============================================================================
        // Telemetry: Finance metrics and distributed tracing (OpenTelemetry-compatible)
        // ============================================================================
        // Singleton: stateless, tracks metrics across all requests
        // Meter name: "Sprk.Bff.Api.Finance" for OpenTelemetry configuration
        services.AddSingleton<FinanceTelemetry>();

        // ============================================================================
        // AI Tool Handlers (IAiToolHandler) - called by playbooks for workflow orchestration
        // ============================================================================
        // Tool handlers execute specific actions during playbook-driven workflows
        // Registered as IAiToolHandler for playbook tool discovery and execution

        // FinancialCalculationToolHandler - calculates and updates matter/project financial totals
        // Operations: "recalculate" (from all invoices) or "increment" (add single invoice)
        // Uses optimistic concurrency with row version checks and exponential backoff retry
        // Dual registration: the concrete type, and interface forwarding needed by playbook tool discovery
        // (GetServices<IAiToolHandler>).
        services.AddScoped<FinancialCalculationToolHandler>();
        services.AddScoped<IAiToolHandler>(sp => sp.GetRequiredService<FinancialCalculationToolHandler>());

        // NOTE (spaarke-ai-platform-consolidation-r1 task 032, #3653): the attachment-classification job (job type
        // "AttachmentClassification"; its handler, payload type and tests) was retired: nothing ever enqueued it (the producer
        // search is recorded in that task's notes), and the FinanceOptions threshold only it read went with it. A message of
        // that job type still on a queue dead-letters as NoHandler. The classify capability itself (IInvoiceAi.ClassifyAsync,
        // Action INVOICE-CLASSIFY@v1) is untouched.

        // NOTE (ebilling-r1 task 197, #2641): the dormant spend snapshot job (its handler, the spend snapshot service and the
        // spend signal evaluation service) was retired: nothing ever enqueued it, and it counted spend without the approve-record
        // rule (165b-4). A message of its old job type still on a queue dead-letters as NoHandler. SpendSnapshotGeneration stays unwired.
        // FinanceRollupService runs via the manual POST /api/finance/{matters|projects}/{id}/recalculate endpoints, from
        // SignalReevaluationJob (ontology task 232, D-230) for the one record it raises a finance Threshold Signal on, and (owner 2026-12-09,
        // ebilling-r1 task 203) from InvoiceParentRollupJobHandler, queued once per invoice change: the roll-up alone is queued per invoice
        // change; the snapshot is not.

        // ============================================================================
        // Invoice Indexing Job Handler (indexes invoices into Azure AI Search)
        // ============================================================================
        // Scoped: builds one search document per invoice from its structured records (sprk_invoice + sprk_billingevent lines;
        // ebilling-r1 task 152, FR-43) and indexes it with an embedding for semantic search
        // IdempotencyKey: invoice-index-{invoiceId:N}-{change} (InvoiceIndexingJobHandler.BuildJob). Producers: the acceptance
        // (InvoiceSubmissionAfterSteps, change "accepted") and every lifecycle move (InvoiceLifecycleService, change "v{replaced row version}")
        // Index: spaarke-invoices-index (MVP single index; per-tenant fan-out is a future extension)
        // Embeddings: text-embedding-3-large (3072 dimensions)
        //
        // UNCONDITIONAL (flag rule above): every lifecycle move and line/adjustment/correction/override change queues this job, so a missing
        // handler would dead-letter each message NoHandler. SearchIndexClient (registered only with DocumentIntelligence:Enabled) is an
        // OPTIONAL constructor dependency (default null; IInvoiceAi already has its Null peer), and the handler reads Ebilling:Enabled itself
        // (ADR-018): flag off = completes with nothing done; no search client = completes with one warning; no embedding = indexed without a vector.
        services.AddScoped<IJobHandler, InvoiceIndexingJobHandler>();

        // ============================================================================
        // Invoice Parent Roll-up Job Handler (recalculates the matter's and project's Financials after an invoice change)
        // ============================================================================
        // Scoped: reads the invoice's sprk_matter / sprk_project and calls FinanceRollupService.RecalculateMatterAsync / RecalculateProjectAsync
        // (ebilling-r1 task 203, owner 2026-12-09); it writes nothing itself.
        // IdempotencyKey: invoice-rollup-{invoiceId:N}-{change} (InvoiceParentRollupJobHandler.BuildJob). Producers: InvoiceChangeJobs.TryEnqueueAsync
        // (the same nine call sites as the re-index) and the acceptance (InvoiceSubmissionAfterSteps, change "accepted").
        // UNCONDITIONAL (flag rule above): every invoice change queues this job, so a missing handler would dead-letter each message NoHandler.
        // Ebilling:Enabled off = completes with nothing done (ADR-018). Its dependencies (IGenericEntityService, FinanceRollupService) are always registered.
        services.AddScoped<IJobHandler, InvoiceParentRollupJobHandler>();

        // ============================================================================
        // Invoice Attachment Classification Job Handler (classifies one filed email attachment for the Invoice Review Queue)
        // ============================================================================
        // Scoped: reads the sprk_document, its text app-only (IntakeContentTextReader), classifies through IInvoiceAi.ClassifyAsync and
        // writes the classification columns with one version-conditional PATCH (ebilling-r1 task 208, EB-D-281).
        // Payload: { DocumentId } only. IdempotencyKey: InvoiceClassification:{documentId}. Producer: intake-pipeline-r1 task 042, which
        // enqueues only when this job type is in the handler set ServiceBusJobProcessor dispatches from.
        // CONDITIONAL, deliberately (an exception to the unconditional rule above): registered under exactly the condition under which
        // AnalysisServicesModule binds the real InvoiceAi instead of NullInvoiceAi (Analysis:Enabled, default true, AND
        // DocumentIntelligence:Enabled). With the AI off the handler is absent, so intake does not enqueue work that could only skip.
        // No new config switch: both keys are the AI gate's own. Every dependency is registered under the same gate or unconditionally
        // (IntakeContentTextReader in JobProcessingModule, IFieldMappingDataverseService, FinanceTelemetry, TimeProvider), so the
        // IJobHandler enumeration never throws (GateCombinationConstructibilityTests).
        // The organization base currency the job binds a currency-less document to for its Money total hint (K2): read once, cached per process.
        services.AddSingleton<OrganizationBaseCurrency>();

        if (RegistersInvoiceAttachmentClassification(configuration))
        {
            services.AddScoped<IJobHandler, InvoiceAttachmentClassificationJobHandler>();
        }

        // ============================================================================
        // Finance Rollup Service (denormalized field write-back to Matter/Project)
        // ============================================================================
        // Scoped: recalculates 9 financial fields on parent Matter/Project records
        // Called by: FinanceRollupEndpoints (subgrid parent rollup web resource)
        //            InvoiceApprovalService and InvoiceLifecycleService (task 199: RefreshInvoiceParentsAsync after an approve
        //            and after Approved -> Cancelled; both take it as a constructor dependency resolved here)
        //            SignalReevaluationJob (ontology task 232: the matter/project a finance Threshold Signal was raised on)
        //            InvoiceParentRollupJobHandler (task 203: the matter and project of every invoice that changed, queued per change)
        // Fields: TotalSpendToDate, InvoiceCount, MonthlySpendCurrent, TotalBudget,
        //         RemainingBudget, BudgetUtilizationPercent, MonthOverMonthVelocity,
        //         AverageInvoiceAmount, MonthlySpendTimeline
        services.AddScoped<FinanceRollupService>();

        // ============================================================================
        // Finance file store (ebilling-r1 task 090; procedure-and-file-model section 4; EB-D-148)
        // ============================================================================
        // Placement (ADR-052 B2, B3): in the BFF - request-scoped authorization over the caller's token, short app-only writes and
        // an hourly sweep; no new process, no new package (Azure.Storage.Blobs is already referenced by the session store).
        //   * StoredFileBlobs - singleton: one managed-identity BlobGateway (Infrastructure/Storage, shared with SessionFileBlobStore)
        //     over the shared TokenCredential. An empty Finance:FileStore:BlobEndpoint is a runtime state ("not configured"), not
        //     a DI state, so the registration is unconditional (ADR-032 P1; the flag rule above).
        //   * StoredFileService - scoped: per request, like its CallerRecordAccessProbe (a transient typed HttpClient) and request
        //     IServiceProvider; IGenericEntityService is a singleton (GraphModule). Concrete (ADR-010: one implementation).
        //   * StoredFileReconcileJob - the ONE scheduled job of the store (ADR-036 A1 rule 6: AddScheduledJob, no BackgroundService);
        //     it reads Ebilling:Enabled itself (ADR-018).
        services.AddSingleton<StoredFileBlobs>();
        services.AddScoped<StoredFileService>();
        services.AddScheduledJob<StoredFileReconcileJob>(StoredFileReconcileJob.DefaultCronSchedule);

        return services;
    }
}
