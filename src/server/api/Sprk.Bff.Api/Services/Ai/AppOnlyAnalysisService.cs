using System.Diagnostics;
using System.Text.Json;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Provides AI analysis for documents using app-only authentication.
/// Unlike AnalysisOrchestrationService, this service does not require HttpContext or OBO auth,
/// making it suitable for background job processing (e.g., email-to-document automation).
///
/// Per ADR-013: Extends BFF API pattern with app-only AI analysis capability.
/// </summary>
/// <remarks>
/// Document Profile analysis flow:
/// 1. Get DocumentEntity from Dataverse (metadata with GraphDriveId, GraphItemId)
/// 2. Download file from SPE via ISpeFileOperations (app-only auth)
/// 3. Extract text via ITextExtractor
/// 4. Run the "Document Profiler" Action on the direct-Action spine (ADR-043; <see cref="ProfileViaLinearActionAsync"/>)
/// 5. Update Document Profile fields in Dataverse
///
/// spaarke-ai-platform-consolidation-r1 task 066 (FR-28): this is the ONLY profiling path. The node-engine fallback (a
/// non-default playbook name, or the AI seams absent, ran the playbook's nodes through
/// <c>IPlaybookOrchestrationService.ExecuteAppOnlyAsync</c> or its tools in sequence) was deleted after a parity test on
/// recorded inputs. A non-default name, or absent AI seams, now returns a stable failure (<see cref="UnsupportedPlaybookError"/>,
/// <see cref="ProfilingSeamsAbsentError"/>) before any download or write. This service creates no <c>sprk_analysis</c> row.
/// </remarks>
public class AppOnlyAnalysisService : IAppOnlyAnalysisService
{
    private readonly IDocumentDataverseService _documentService;
    private readonly ISpeFileOperations _speFileOperations;
    private readonly ITextExtractor _textExtractor;
    // unified-access-control-r2 task 166 r1 (owner round 21 item 1b): every app-only download below follows a
    // sprk_document row's pointer, so the pointer's container is verified first (fail closed).
    private readonly RecordContainerResolver _containerResolver;
    // Direct-Action (ADR-043) profiling seams. Present at runtime in every gate combination (the real ones inside the compound
    // AI gate via AddLinearConsumers, the ADR-032 Null peers outside it). Optional so a construction without them fails
    // stably (ProfilingSeamsAbsentError) instead of throwing at construction; task 066 removed the node-engine fallback they
    // used to fall back to.
    private readonly IActionResolver? _actionResolver;
    private readonly IActionRunner? _actionRunner;
    private readonly ILogger<AppOnlyAnalysisService> _logger;
    private readonly MigrationGuard _migrationGuard;

    // FR-14 (spaarke-ai-platform-consolidation-r1 task 030, #3660): the one run-record writer. Optional so fixtures construct without it;
    // null means no run row (as before task 030).
    private readonly PlaybookRuns.PlaybookRunRecordStore? _runRecordStore;

    // Summary status values (Dataverse OptionSet)
    // Pending is internal: OfficeProfileQueue writes it when it queues a Generate Profile request (task 137, #1090), so
    // the value has one definition.
    internal const int SummaryStatusPending = 100000001;
    private const int SummaryStatusCompleted = 100000002;
    private const int SummaryStatusFailed = 100000004;
    private const int SummaryStatusNotSupported = 100000005;

    /// <summary>
    /// Default playbook name for Document Profile analysis, and since task 066 the only one this service runs.
    /// </summary>
    /// <remarks>
    /// Retained as the public name-based contract for callers (<c>ProfileSummaryWorker</c>,
    /// <c>AppOnlyDocumentAnalysisJobHandler</c>, whose payload <c>PlaybookName</c> is optional). The name selects the
    /// "Document Profiler" Action through the <see cref="ConsumerTypes.DocumentProfile"/> Binding (FR-P3-01).
    /// </remarks>
    public const string DefaultPlaybookName = "Document Profile";

    /// <summary>
    /// Task 066: the stable failure for any playbook name other than <see cref="DefaultPlaybookName"/>. It contains
    /// "not supported", so <c>AppOnlyDocumentAnalysisJobHandler</c> treats it as permanent (no retry). No caller in the
    /// repository sends another name (task 066 notes, caller census).
    /// </summary>
    internal const string UnsupportedPlaybookError =
        "Playbook name is not supported for app-only profiling; only 'Document Profile' runs here";

    /// <summary>
    /// Task 066: the stable failure when the direct-Action seams are absent (no runtime gate combination does this; the
    /// ADR-032 Null peers are registered outside the AI gate). Permanent for the job handler, like a non-default name.
    /// </summary>
    internal const string ProfilingSeamsAbsentError =
        "App-only profiling is not supported in this configuration: the direct-Action seams are absent";

    public AppOnlyAnalysisService(
        IDocumentDataverseService documentService,
        ISpeFileOperations speFileOperations,
        ITextExtractor textExtractor,
        ILogger<AppOnlyAnalysisService> logger,
        RecordContainerResolver containerResolver,
        MigrationGuard migrationGuard,
        IActionResolver? actionResolver = null,
        IActionRunner? actionRunner = null,
        PlaybookRuns.PlaybookRunRecordStore? runRecordStore = null)
    {
        _documentService = documentService;
        _speFileOperations = speFileOperations;
        _textExtractor = textExtractor;
        _containerResolver = containerResolver ?? throw new ArgumentNullException(nameof(containerResolver));
        _migrationGuard = migrationGuard ?? throw new ArgumentNullException(nameof(migrationGuard));
        _actionResolver = actionResolver;
        _actionRunner = actionRunner;
        _logger = logger;
        _runRecordStore = runRecordStore;
    }


    /// <summary>
    /// THE ownership question for a NEW analysis of <paramref name="documentId"/> (unified-access-control-r2 task 146): its
    /// document, alone. Every create of an analysis anchored on a document asks it — <c>AnalysisEndpoints</c>' create route
    /// and <c>AnalysisResultPersistence</c> (UAC task 194b fix round, slice 3: one builder, so the reconciler's existing-row
    /// question is pinned against the writers' own, not a copy). It stays here, where it was introduced, although this
    /// service itself has created no analysis since task 066.
    /// </summary>
    internal static Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext OwnershipOfNewAnalysis(Guid documentId) =>
        Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ForRow( // 194b R (B3): the one builder
            "sprk_analysis",
            new[]
            {
                KeyValuePair.Create(
                    "sprk_documentid",
                    (Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent?)new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent(
                        "sprk_document", documentId)),
            });

    /// <summary>
    /// Analyze a document and update its Document Profile fields in Dataverse.
    /// Uses app-only authentication for all operations, and the direct-Action spine only (task 066).
    /// </summary>
    /// <param name="documentId">The Dataverse Document ID to analyze.</param>
    /// <param name="playbookName">Optional; null or "Document Profile". Any other name returns <see cref="UnsupportedPlaybookError"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Analysis result with success status and any generated profile data.</returns>
    public async Task<AppOnlyDocumentAnalysisResult> AnalyzeDocumentAsync(
        Guid documentId,
        string? playbookName = null,
        CancellationToken cancellationToken = default)
    {
        var effectivePlaybookName = playbookName ?? DefaultPlaybookName;

        // Task 066 (FR-28): one profiling path. A non-default name, or absent AI seams, used to fall back to the node engine; both now
        // fail stably here, before any read, download or write (so a refused request leaves the document as it was).
        if (!string.Equals(effectivePlaybookName, DefaultPlaybookName, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "App-only document profile refused for {DocumentId}: outcome {Outcome} (only the default playbook name runs here).",
                documentId, "unsupported_playbook_name");
            return AppOnlyDocumentAnalysisResult.Failed(documentId, UnsupportedPlaybookError);
        }

        if (_actionResolver is null || _actionRunner is null)
        {
            _logger.LogError(
                "App-only document profile refused for {DocumentId}: outcome {Outcome} (the direct-Action seams are absent).",
                documentId, "profiling_seams_absent");
            return AppOnlyDocumentAnalysisResult.Failed(documentId, ProfilingSeamsAbsentError);
        }

        _logger.LogInformation(
            "Starting app-only document analysis for {DocumentId} using playbook '{PlaybookName}'",
            documentId, effectivePlaybookName);

        // FR-14 (task 030): the run row of this analysis (one prompted Action run). Begun where the analysis starts its AI work
        // (below, before the spine); ended in the finally below, with the analysis's own outcome.
        var run = new AppOnlyRun(documentId);
        AppOnlyDocumentAnalysisResult? outcome = null;

        try
        {
            // 1. Get document metadata from Dataverse
            var document = await _documentService.GetDocumentAsync(documentId.ToString(), cancellationToken);
            if (document == null)
            {
                _logger.LogWarning("Document {DocumentId} not found in Dataverse", documentId);
                return AppOnlyDocumentAnalysisResult.Failed(documentId, "Document not found");
            }

            _logger.LogDebug(
                "Document retrieved: Id={DocumentId}, Name={Name}, GraphDriveId={DriveId}, GraphItemId={ItemId}",
                documentId, document.Name, document.GraphDriveId, document.GraphItemId);

            // Data onboarding task 016 (FR-19, design §9.3): a migrated document of an unreleased batch, or one whose content
            // was not migrated, is never profiled: no status write, no download, no AI call, no field write. Asked from the
            // row just read, before any side effect; logged with ids and the reason code only.
            var suppression = await _migrationGuard.GetContentSuppressionAsync(
                new MigrationGuardRow(MigrationGuard.DocumentTable, document.ImportBatchId, ContentNotMigrated: document.ContentNotMigrated),
                cancellationToken);
            if (suppression.IsSuppressed)
            {
                _logger.LogInformation(
                    "App-only document profile skipped for {DocumentId}: suppressed ({ReasonCode})",
                    documentId, suppression.ReasonCode);
                return AppOnlyDocumentAnalysisResult.Suppressed(documentId, suppression.ReasonCode!);
            }

            // 2. Validate document has SPE file reference
            if (string.IsNullOrEmpty(document.GraphDriveId) || string.IsNullOrEmpty(document.GraphItemId))
            {
                _logger.LogWarning("Document {DocumentId} has no SPE file reference", documentId);
                await UpdateSummaryStatusAsync(documentId, SummaryStatusNotSupported, cancellationToken);
                return AppOnlyDocumentAnalysisResult.Failed(documentId, "Document has no file reference");
            }

            // 3. Check if file type is supported for extraction
            var fileName = document.FileName ?? document.Name ?? "unknown";
            var extension = Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty;

            if (!_textExtractor.IsSupported(extension))
            {
                _logger.LogWarning(
                    "File type {Extension} not supported for text extraction (Document: {DocumentId})",
                    extension, documentId);
                await UpdateSummaryStatusAsync(documentId, SummaryStatusNotSupported, cancellationToken);
                return AppOnlyDocumentAnalysisResult.Failed(documentId, $"File type '{extension}' not supported");
            }

            // Mark as pending before processing
            await UpdateSummaryStatusAsync(documentId, SummaryStatusPending, cancellationToken);

            // 4. Verify the row's pointer names a container this document may use (task 166 r1, fail closed),
            //    then download file from SPE using app-only auth
            if (!await _containerResolver.IsDocumentPointerContainerAllowedAsync(
                    documentId, document.GraphDriveId, document.GraphItemId, cancellationToken))
            {
                await UpdateSummaryStatusAsync(documentId, SummaryStatusFailed, cancellationToken);
                return AppOnlyDocumentAnalysisResult.Failed(documentId, "Document storage could not be verified");
            }

            _logger.LogInformation(
                "Downloading document {DocumentId} from SPE (Drive={DriveId}, Item={ItemId})",
                documentId, document.GraphDriveId, document.GraphItemId);

            using var fileStream = await _speFileOperations.DownloadFileAsync(
                document.GraphDriveId,
                document.GraphItemId,
                cancellationToken);

            if (fileStream == null)
            {
                _logger.LogWarning("Failed to download document {DocumentId} from SPE", documentId);
                await UpdateSummaryStatusAsync(documentId, SummaryStatusFailed, cancellationToken);
                return AppOnlyDocumentAnalysisResult.Failed(documentId, "Failed to download file");
            }

            // 5. Extract text from document
            var extractionResult = await _textExtractor.ExtractAsync(fileStream, fileName, cancellationToken);

            if (!extractionResult.Success || string.IsNullOrWhiteSpace(extractionResult.Text))
            {
                _logger.LogWarning(
                    "Text extraction failed for document {DocumentId}: {Error}",
                    documentId, extractionResult.ErrorMessage);
                await UpdateSummaryStatusAsync(documentId, SummaryStatusFailed, cancellationToken);
                return AppOnlyDocumentAnalysisResult.Failed(documentId, extractionResult.ErrorMessage ?? "Text extraction failed");
            }

            _logger.LogInformation(
                "Extracted {CharCount} characters from document {DocumentId}",
                extractionResult.Text.Length, documentId);

            // 6. Profile on the direct-Action (ADR-043) spine — the SAME ACT-011 "Document Profiler" Action and
            //    DocumentProfileOutputMapper the interactive wizard (AnalysisEndpoints.ExecuteDocumentProfilePipelineAsync) and
            //    Compose/OBO path (DocumentProfileAi) use (GitHub #919 convergence). It writes the document only; no sprk_analysis
            //    row (#3652). FR-14 (task 030): one prompted Action run (no playbook).
            _logger.LogInformation(
                "Playbook '{PlaybookName}' routed to the direct-Action profiling spine (ADR-043) for document {DocumentId}.",
                effectivePlaybookName, documentId);
            await BeginRunRecordAsync(run, PlaybookRuns.PlaybookRunKind.Prompted, playbookId: null);
            var analysisResult = await ProfileViaLinearActionAsync(
                documentId, fileName, extractionResult.Text, document.GraphDriveId, document.GraphItemId, cancellationToken, run);

            if (!analysisResult.IsSuccess)
            {
                await UpdateSummaryStatusAsync(documentId, SummaryStatusFailed, cancellationToken);
                return outcome = analysisResult;
            }

            // Mark as completed (the spine stamped Completed itself; this second stamp is the shape the parity recording holds).
            await UpdateSummaryStatusAsync(documentId, SummaryStatusCompleted, cancellationToken);

            _logger.LogInformation(
                "Document Profile updated for {DocumentId} via playbook '{PlaybookName}'",
                documentId, effectivePlaybookName);

            return outcome = analysisResult;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error analyzing document {DocumentId}", documentId);

            // Try to mark as failed
            try
            {
                await UpdateSummaryStatusAsync(documentId, SummaryStatusFailed, cancellationToken);
            }
            catch (Exception updateEx)
            {
                _logger.LogWarning(updateEx, "Failed to update summary status for document {DocumentId}", documentId);
            }

            return outcome = AppOnlyDocumentAnalysisResult.Failed(documentId, ex.Message);
        }
        finally
        {
            // FR-14 / NFR-02: never throws and never changes the outcome returned above.
            await EndRunRecordAsync(run, outcome, cancellationToken.IsCancellationRequested);
        }
    }

    /// <summary>
    /// Profiles a document via the direct-Action (ADR-043 completion-engine) spine, app-only — the
    /// SAME "Document Profiler" Action (ACT-011) and output mapper the interactive wizard
    /// (<c>AnalysisEndpoints.ExecuteDocumentProfilePipelineAsync</c>) and Compose/OBO path
    /// (<c>DocumentProfileAi.ProfileDocumentAsUserAsync</c>) use. Converges all three profiling
    /// surfaces onto one spine and removes the app-only path from the node engine's
    /// <c>UpdateRecordNodeExecutor.ParseConfig</c> "0x0A" failure class (GitHub #919;
    /// <c>docs/architecture/DOCUMENT-PROFILE-AND-AI-EXECUTION-MODELS.md</c> Part 4, Fix Option 3).
    /// The text is ALREADY extracted app-only by the caller (<c>ISpeFileOperations</c> +
    /// <c>ITextExtractor</c>), so this wraps it as the Document operand and never touches the
    /// OBO-only <c>IDocumentTextSource</c>. Stamps status itself; since task 066 it is the only profiling path here.
    /// </summary>
    private async Task<AppOnlyDocumentAnalysisResult> ProfileViaLinearActionAsync(
        Guid documentId,
        string fileName,
        string extractedText,
        string? graphDriveId,
        string? graphItemId,
        CancellationToken cancellationToken,
        AppOnlyRun? run = null)
    {
        // Resolve the "Document Profiler" Action (ACT-011) via the document-profile Binding — the
        // SAME single routing surface (sprk_playbookconsumer) the wizard + Compose paths use.
        var action = await _actionResolver!.ResolveAsync(ConsumerTypes.DocumentProfile, cancellationToken);

        // FR-14 (task 030): the run row of this prompted run names the Action it ran (on its final write).
        run?.RanAction(action.Id);

        // Wrap the already-extracted text as the Document-channel operand (no OBO text source).
        var documentText = new DocumentText
        {
            DocumentId = documentId,
            FileName = fileName,
            ExtractedText = extractedText,
            GraphDriveId = graphDriveId,
            GraphItemId = graphItemId,
        };

        var runContext = new LinearRunContext
        {
            ConsumerType = ConsumerTypes.DocumentProfile,
            CorrelationId = Activity.Current?.Id,
            // App-only has no user tenant claim; ACT-011 is not knowledge-grounded, so this is unused.
            TenantId = null,
        };

        _logger.LogInformation(
            "App-only document-profile (linear ADR-043 spine): running action '{ActionName}' for {DocumentId} ({CharCount} chars).",
            action.Name, documentId, extractedText.Length);

        // One structured LLM call on the completion engine (auth-agnostic; wraps IOpenAiClient).
        JsonElement aiOutput = await _actionRunner!.RunAsync(action, documentText, runContext, cancellationToken);

        // Shared mapper — identical to the wizard + Compose paths (one source of truth, no drift).
        var fields = DocumentProfileOutputMapper.BuildFields(documentId, aiOutput, fileName, parentEntity: null, _logger);
        if (fields.Count == 0)
        {
            _logger.LogWarning(
                "App-only document-profile: action produced no mappable fields for {DocumentId}.", documentId);
            await UpdateSummaryStatusAsync(documentId, SummaryStatusFailed, cancellationToken);
            return AppOnlyDocumentAnalysisResult.Failed(documentId, "action produced no mappable profile fields");
        }

        // Persist app-only via the SDK-based document service.
        await _documentService.UpdateDocumentFieldsAsync(documentId.ToString(), fields, cancellationToken);

        // Stamp Completed here so the method is self-contained: AnalyzeDocumentAsync stamps Completed again
        // (redundant, harmless; the task 066 parity recording holds both stamps).
        await UpdateSummaryStatusAsync(documentId, SummaryStatusCompleted, cancellationToken);

        _logger.LogInformation(
            "App-only document-profile: {DocumentId} profiled + {FieldCount} fields written [{Fields}].",
            documentId, fields.Count, string.Join(",", fields.Keys));

        // ProfileUpdate=null → success without a typed profile-update (fields already persisted above). No
        // sprk_analysis row (#3652): this spine stores its output on the document only, so there is nothing to put on a
        // row, and AnalysisId stays null.
        return AppOnlyDocumentAnalysisResult.Success(documentId, profileUpdate: null);
    }

    /// <summary>
    /// FR-14 (task 030): writes the start (Running) row of an app-only analysis run that does not go through the node engine, when such runs
    /// are recorded (<see cref="PlaybookRuns.PlaybookRunRecordStore.Records"/>: the System-run switch, off by default). Never throws.
    /// </summary>
    private async Task BeginRunRecordAsync(AppOnlyRun? run, PlaybookRuns.PlaybookRunKind kind, Guid? playbookId)
    {
        if (run is null || _runRecordStore is null || !_runRecordStore.Records(PlaybookRuns.PlaybookRunTriggerSource.AppOnly))
        {
            return;
        }

        run.Begin(kind, playbookId, DateTimeOffset.UtcNow);
        await _runRecordStore.TryWriteRunAsync(run.ToRecord(PlaybookRunState.Running, completedAt: null, errorCode: null), "start", _logger);
    }

    /// <summary>
    /// FR-14 (task 030): writes the final row of a begun app-only run: Completed when the analysis succeeded, Cancelled when its token was
    /// cancelled, otherwise Failed with <see cref="PlaybookRunReasonCodes.Failed"/> (a stable code whose category, from
    /// <see cref="PlaybookFailureCategories.FromCode"/>, is one of the shipped set; ADR-017). The analysis's own message is not written: it
    /// can carry exception text. Never throws; a run that was not begun writes nothing.
    /// </summary>
    private async Task EndRunRecordAsync(AppOnlyRun run, AppOnlyDocumentAnalysisResult? outcome, bool cancelled)
    {
        if (!run.Begun || _runRecordStore is null)
        {
            return;
        }

        var state = cancelled ? PlaybookRunState.Cancelled
            : outcome is { IsSuccess: true } ? PlaybookRunState.Completed
            : PlaybookRunState.Failed;
        await _runRecordStore.TryWriteRunAsync(
            run.ToRecord(state, DateTimeOffset.UtcNow, state == PlaybookRunState.Failed ? PlaybookRunReasonCodes.Failed : null), "complete", _logger);
    }

    /// <summary>
    /// FR-14 (task 030): one app-only analysis run's record, built up as the run goes (its kind and playbook when it starts its AI work, the
    /// Action a prompted run ran). Identifiers and timings only (ADR-015). Regarding the analysed document, which is also its one document.
    /// </summary>
    internal sealed class AppOnlyRun
    {
        public AppOnlyRun(Guid documentId) => DocumentId = documentId;

        public Guid RunId { get; } = Guid.NewGuid();

        public Guid DocumentId { get; }

        public bool Begun { get; private set; }

        public PlaybookRuns.PlaybookRunKind Kind { get; private set; }

        public Guid? PlaybookId { get; private set; }

        public Guid? ActionId { get; private set; }

        public DateTimeOffset StartedAt { get; private set; }

        public void Begin(PlaybookRuns.PlaybookRunKind kind, Guid? playbookId, DateTimeOffset startedAt)
        {
            Begun = true;
            Kind = kind;
            PlaybookId = playbookId;
            StartedAt = startedAt;
        }

        public void RanAction(Guid actionId) => ActionId = actionId == Guid.Empty ? null : actionId;

        public PlaybookRuns.PlaybookRunRecord ToRecord(PlaybookRunState state, DateTimeOffset? completedAt, string? errorCode) => new()
        {
            RunId = RunId,
            PlaybookId = PlaybookId,
            Kind = Kind,
            TriggerSource = PlaybookRuns.PlaybookRunTriggerSource.AppOnly,
            State = state,
            StartedAt = StartedAt,
            CompletedAt = completedAt,
            ErrorCode = errorCode,
            // No person started the run: no sprk_triggeredby.
            TriggeredBy = null,
            CorrelationId = RunId.ToString("D"),
            Regarding = new PlaybookRuns.PlaybookRunRegarding("sprk_document", DocumentId),
            DocumentIds = [DocumentId],
            ActionId = ActionId,
        };
    }

    /// <summary>
    /// Update only the summary status field.
    /// </summary>
    private async Task UpdateSummaryStatusAsync(
        Guid documentId,
        int status,
        CancellationToken cancellationToken)
    {
        var update = new UpdateDocumentRequest { SummaryStatus = status };
        await _documentService.UpdateDocumentAsync(documentId.ToString(), update, cancellationToken);
    }
}

/// <summary>
/// Result of an app-only document analysis operation (background job context).
/// Distinct from <c>Sprk.Bff.Api.Models.Ai.DocumentAnalysisResult</c> which holds the
/// AI-extracted structured content (Summary, Keywords, Entities).
/// </summary>
public class AppOnlyDocumentAnalysisResult
{
    public Guid DocumentId { get; init; }
    public bool IsSuccess { get; init; }
    public string? ErrorMessage { get; init; }
    public UpdateDocumentRequest? ProfileUpdate { get; init; }

    /// <summary>
    /// The Dataverse Analysis record ID, if one was created.
    /// Used for telemetry correlation and Analysis Workspace visibility.
    /// </summary>
    public Guid? AnalysisId { get; init; }

    public static AppOnlyDocumentAnalysisResult Success(Guid documentId, UpdateDocumentRequest? profileUpdate, Guid? analysisId = null)
        => new()
        {
            DocumentId = documentId,
            IsSuccess = true,
            ProfileUpdate = profileUpdate,
            AnalysisId = analysisId
        };

    public static AppOnlyDocumentAnalysisResult Failed(Guid documentId, string errorMessage)
        => new()
        {
            DocumentId = documentId,
            IsSuccess = false,
            ErrorMessage = errorMessage
        };

    /// <summary>
    /// Data onboarding task 016: <c>MigrationGuard</c> suppressed the document, so nothing was done. Not a failure to retry:
    /// <see cref="IsSuccess"/> is false (no profile exists) and <see cref="SuppressedReasonCode"/> carries the guard's code.
    /// </summary>
    public string? SuppressedReasonCode { get; init; }

    /// <summary>The document was suppressed by <c>MigrationGuard</c> (<paramref name="reasonCode"/>); nothing was read from SPE or written.</summary>
    public static AppOnlyDocumentAnalysisResult Suppressed(Guid documentId, string reasonCode)
        => new()
        {
            DocumentId = documentId,
            IsSuccess = false,
            ErrorMessage = $"Suppressed by MigrationGuard ({reasonCode})",
            SuppressedReasonCode = reasonCode,
        };
}
