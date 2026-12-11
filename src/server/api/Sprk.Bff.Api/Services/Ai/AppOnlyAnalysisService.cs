using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Spaarke.Dataverse;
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
/// 4. Load playbook by name (e.g., "Document Profile") and execute tools
/// 5. Update Document Profile fields in Dataverse
///
/// A <c>sprk_analysis</c> row is created only where an output is stored on it, never before the run (#3652).
/// </remarks>
public class AppOnlyAnalysisService : IAppOnlyAnalysisService
{
    private readonly IDocumentDataverseService _documentService;
    private readonly IAnalysisDataverseService _analysisService;
    private readonly ISpeFileOperations _speFileOperations;
    private readonly ITextExtractor _textExtractor;
    private readonly IPlaybookService _playbookService;
    private readonly IPlaybookLookupService _playbookLookup;
    private readonly IConsumerRoutingService _consumerRouting;
    private readonly IScopeResolverService _scopeResolver;
    private readonly IToolHandlerRegistry _toolHandlerRegistry;
    private readonly INodeService _nodeService;
    private readonly IPlaybookOrchestrationService _playbookOrchestrator;
    // unified-access-control-r2 task 166 r1 (owner round 21 item 1b): every app-only download below follows a
    // sprk_document row's pointer, so the pointer's container is verified first (fail closed).
    private readonly RecordContainerResolver _containerResolver;
    // Direct-Action (ADR-043) profiling seams — optional so unit construction without them falls
    // back to the legacy node path; present at runtime whenever the compound AI gate that also
    // constructs this service is on (GitHub #919 convergence / Fix Option 3).
    private readonly IActionResolver? _actionResolver;
    private readonly IActionRunner? _actionRunner;
    private readonly ILogger<AppOnlyAnalysisService> _logger;

    // FR-14 (spaarke-ai-platform-consolidation-r1 task 030, #3660): the one run-record writer. Optional so fixtures construct without it;
    // null means no run row (as before task 030).
    private readonly PlaybookRuns.PlaybookRunRecordStore? _runRecordStore;

    // unified-access-control-r2 task 146: the analysis rows this service creates are owned by the analysed document's
    // team (record-first; the named Secure team for a document of a secure record), never by the application user.
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;

    // Summary status values (Dataverse OptionSet)
    // Pending is internal: OfficeProfileQueue writes it when it queues a Generate Profile request (task 137, #1090), so
    // the value has one definition.
    internal const int SummaryStatusPending = 100000001;
    private const int SummaryStatusCompleted = 100000002;
    private const int SummaryStatusFailed = 100000004;
    private const int SummaryStatusNotSupported = 100000005;

    /// <summary>
    /// Default playbook name for Document Profile analysis.
    /// </summary>
    /// <remarks>
    /// Retained as the public name-based contract for backward compatibility with callers
    /// (<c>ProfileSummaryWorker</c>, <c>AppOnlyDocumentAnalysisJobHandler</c>)
    /// during the FR-03 deprecation window. Internal playbook resolution routes through
    /// <see cref="IConsumerRoutingService.ResolveAsync"/> with
    /// <see cref="ConsumerTypes.DocumentProfile"/> (FR-P3-01).
    /// </remarks>
    public const string DefaultPlaybookName = "Document Profile";

    /// <summary>
    /// Well-known playbook name for Email Analysis. Still a routed name in <see cref="ResolvePlaybookAsync"/> (it resolves
    /// through <see cref="ConsumerTypes.EmailAnalysis"/>); the email-analysis entry point that used it had no caller and
    /// was deleted (#3653).
    /// </summary>
    public const string EmailAnalysisPlaybookName = "Email Analysis";

    // FR-P3-01 (spaarke-ai-architecture-redesign-r1 task 040): the FR-1R-05
    // hardcoded fallback playbook GUIDs (Document Profile / Email Analysis)
    // were DELETED. The `sprk_playbookconsumer` Binding table is the single
    // routing surface (ADR-039 / NFR-08 hard cutover — no shims); a missing
    // Binding row is a hard InvalidOperationException, not a graceful degrade.

    public AppOnlyAnalysisService(
        IDocumentDataverseService documentService,
        IAnalysisDataverseService analysisService,
        ISpeFileOperations speFileOperations,
        ITextExtractor textExtractor,
        IPlaybookService playbookService,
        IPlaybookLookupService playbookLookup,
        IConsumerRoutingService consumerRouting,
        IScopeResolverService scopeResolver,
        IToolHandlerRegistry toolHandlerRegistry,
        INodeService nodeService,
        IPlaybookOrchestrationService playbookOrchestrator,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        ILogger<AppOnlyAnalysisService> logger,
        RecordContainerResolver containerResolver,
        IActionResolver? actionResolver = null,
        IActionRunner? actionRunner = null,
        PlaybookRuns.PlaybookRunRecordStore? runRecordStore = null)
    {
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _documentService = documentService;
        _analysisService = analysisService;
        _speFileOperations = speFileOperations;
        _textExtractor = textExtractor;
        _playbookService = playbookService;
        _playbookLookup = playbookLookup ?? throw new ArgumentNullException(nameof(playbookLookup));
        _consumerRouting = consumerRouting ?? throw new ArgumentNullException(nameof(consumerRouting));
        _scopeResolver = scopeResolver;
        _toolHandlerRegistry = toolHandlerRegistry;
        _nodeService = nodeService;
        _playbookOrchestrator = playbookOrchestrator;
        _containerResolver = containerResolver ?? throw new ArgumentNullException(nameof(containerResolver));
        _actionResolver = actionResolver;
        _actionRunner = actionRunner;
        _logger = logger;
        _runRecordStore = runRecordStore;
    }

    /// <summary>
    /// THE ownership question for a NEW analysis of <paramref name="documentId"/> (unified-access-control-r2 task 146): its
    /// document, alone. Every create of an analysis anchored on a document asks it — this service,
    /// <c>AnalysisEndpoints</c>' create route and <c>AnalysisResultPersistence</c> (UAC task 194b fix round, slice 3: one builder,
    /// so the reconciler's existing-row question is pinned against the writers' own, not a copy).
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
    /// Creates the analysis record OWNED by the analysed document's team (unified-access-control-r2 task 146) — the
    /// named Secure team for a document of a secure record. Returns <c>null</c> on a REFUSAL (logged): analysis creation
    /// here is best-effort, so a refusal is a skipped row, never a failed profile (word-add-in-r1 note 080 §6.6). A
    /// Dataverse fault propagates to the caller's existing best-effort catch, which logs it as a write failure.
    /// </summary>
    private async Task<Guid?> TryCreateOwnedAnalysisAsync(
        Guid documentId, string name, Guid? playbookId, CancellationToken cancellationToken)
    {
        var owner = await _ownership.ResolveOwnerAsync(OwnershipOfNewAnalysis(documentId), cancellationToken);

        if (!owner.IsOwned)
        {
            _logger.LogWarning(
                "[OWNERSHIP-REFUSED] Analysis record NOT created for document {DocumentId}: {Reason} ({Code}). "
                + "The analysis itself continues (task 146).",
                documentId, owner.Reason, owner.RefusalCode);
            return null;
        }

        return await _analysisService.CreateAnalysisAsync(
            documentId, name, playbookId, owningTeamId: owner.OwningTeamId, ct: cancellationToken);
    }

    /// <summary>
    /// Resolves a playbook by name. Well-known names ("Document Profile", "Email Analysis")
    /// route exclusively through the owner-managed <c>sprk_playbookconsumer</c> Binding table
    /// via <see cref="IConsumerRoutingService.ResolveAsync"/>, then materialize through
    /// <see cref="IPlaybookLookupService.GetByIdAsync"/>. A missing/disabled Binding row is a
    /// hard <see cref="InvalidOperationException"/> (FR-P3-01: the hardcoded fallback GUIDs
    /// were removed — single routing surface, no graceful degrade). Custom names fall back to
    /// <see cref="IPlaybookService.GetByNameAsync"/> during the FR-03 deprecation window.
    /// </summary>
    /// <remarks>
    /// This is the single resolution point in this service — both
    /// <see cref="AnalyzeDocumentAsync"/> and <see cref="ExecutePlaybookAnalysisAsync"/>
    /// delegate here so routing changes take effect in one place.
    ///
    /// <para>
    /// Hardening (code-review S-5): the well-known playbook routes call
    /// <c>ResolveAsync</c> with <see cref="ConsumerTypes"/> constants, never literal
    /// strings — compile-time typo defense.
    /// </para>
    /// </remarks>
    private async Task<Models.Ai.PlaybookResponse> ResolvePlaybookAsync(
        string playbookName,
        CancellationToken cancellationToken)
    {
        if (string.Equals(playbookName, DefaultPlaybookName, StringComparison.Ordinal))
        {
            return await ResolveViaRoutingTableAsync(ConsumerTypes.DocumentProfile, cancellationToken)
                .ConfigureAwait(false);
        }

        if (string.Equals(playbookName, EmailAnalysisPlaybookName, StringComparison.Ordinal))
        {
            return await ResolveViaRoutingTableAsync(ConsumerTypes.EmailAnalysis, cancellationToken)
                .ConfigureAwait(false);
        }

        // Legacy by-name path retained for the FR-03 deprecation window. Custom playbook
        // overrides (test fixtures, future custom playbooks) still resolve here. Task 024
        // adds deprecation telemetry; this site does NOT call the deprecated endpoint
        // directly — it goes through IPlaybookService.GetByNameAsync which task 024 owns.
        _logger.LogInformation(
            "AppOnlyAnalysisService: resolving custom playbook '{PlaybookName}' via legacy " +
            "by-name path (not a well-known routing-table-mapped playbook).",
            playbookName);

        return await _playbookService
            .GetByNameAsync(playbookName, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// FR-P3-01: resolve a well-known consumer type through the <c>sprk_playbookconsumer</c>
    /// Binding table (the single routing surface) and materialize the playbook via
    /// <see cref="IPlaybookLookupService.GetByIdAsync"/>. Throws when no enabled Binding
    /// row matches — there is no hardcoded fallback.
    /// </summary>
    private async Task<Models.Ai.PlaybookResponse> ResolveViaRoutingTableAsync(
        string consumerType,
        CancellationToken cancellationToken)
    {
        var routedPlaybookId = await _consumerRouting
            .ResolveAsync(consumerType, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!routedPlaybookId.HasValue || routedPlaybookId.Value == Guid.Empty)
        {
            throw new InvalidOperationException(
                $"No enabled sprk_playbookconsumer row resolves consumerType '{consumerType}' " +
                "for the current environment; seed the Binding row " +
                "(FR-P3-01: hardcoded fallback removed).");
        }

        _logger.LogDebug(
            "FR-P3-01: AppOnlyAnalysisService resolved consumerType '{ConsumerType}' via " +
            "IConsumerRoutingService (playbookId={PlaybookId})",
            consumerType, routedPlaybookId.Value);

        return await _playbookLookup
            .GetByIdAsync(routedPlaybookId.Value.ToString(), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Analyze a document and update its Document Profile fields in Dataverse.
    /// Uses app-only authentication for all operations.
    /// Loads the playbook by name to get tools and prompts from Dataverse configuration.
    /// </summary>
    /// <param name="documentId">The Dataverse Document ID to analyze.</param>
    /// <param name="playbookName">Optional playbook name override (default: "Document Profile").</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Analysis result with success status and any generated profile data.</returns>
    public async Task<AppOnlyDocumentAnalysisResult> AnalyzeDocumentAsync(
        Guid documentId,
        string? playbookName = null,
        CancellationToken cancellationToken = default)
    {
        var effectivePlaybookName = playbookName ?? DefaultPlaybookName;
        _logger.LogInformation(
            "Starting app-only document analysis for {DocumentId} using playbook '{PlaybookName}'",
            documentId, effectivePlaybookName);

        // FR-14 (task 030): the run row of this analysis, when it runs off the node engine (the engine writes its own). Begun where the
        // analysis starts its AI work (ExecutePlaybookAnalysisAsync); ended in the finally below, with the analysis's own outcome.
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

            // 5. Execute playbook-based analysis. No sprk_analysis row is created here (#3652): a row is created only
            // where an output is stored on it (ExecutePlaybookAnalysisAsync, tool path), so a profile with nothing to
            // store leaves no empty row behind.
            var analysisResult = await ExecutePlaybookAnalysisAsync(
                documentId,
                document.Name ?? fileName,
                fileName,
                extractionResult.Text,
                effectivePlaybookName,
                cancellationToken,
                graphDriveId: document.GraphDriveId,
                graphItemId: document.GraphItemId,
                run: run);

            if (!analysisResult.IsSuccess)
            {
                await UpdateSummaryStatusAsync(documentId, SummaryStatusFailed, cancellationToken);
                return outcome = analysisResult;
            }

            // Mark as completed
            if (analysisResult.ProfileUpdate != null)
            {
                analysisResult.ProfileUpdate.SummaryStatus = SummaryStatusCompleted;
                await _documentService.UpdateDocumentAsync(documentId.ToString(), analysisResult.ProfileUpdate, cancellationToken);
            }
            else
            {
                await UpdateSummaryStatusAsync(documentId, SummaryStatusCompleted, cancellationToken);
            }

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
    /// OBO-only <c>IDocumentTextSource</c>. Stamps status itself so BOTH callers stay correct.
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

        // Persist app-only via the SDK-based document service (same interface the node path writes with).
        await _documentService.UpdateDocumentFieldsAsync(documentId.ToString(), fields, cancellationToken);

        // Stamp Completed here so the method is self-contained: AnalyzeDocumentAsync also stamps Completed
        // when ProfileUpdate is null (redundant, harmless).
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
    /// Execute playbook-based analysis using tools from the specified playbook.
    /// </summary>
    /// <remarks>
    /// #3652: only the tool path (below) stores outputs on a <c>sprk_analysis</c> row, and it creates that row at the point
    /// it has an output to store. The direct-Action spine and the node path put their output on the document only, so
    /// they create no row.
    /// </remarks>
    /// <param name="documentId">The Dataverse Document ID.</param>
    /// <param name="documentName">The document name for display.</param>
    /// <param name="fileName">The file name for extension detection.</param>
    /// <param name="documentText">The extracted document text.</param>
    /// <param name="playbookName">The playbook name to execute.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private async Task<AppOnlyDocumentAnalysisResult> ExecutePlaybookAnalysisAsync(
        Guid documentId,
        string documentName,
        string fileName,
        string documentText,
        string playbookName,
        CancellationToken cancellationToken,
        string? graphDriveId = null,
        string? graphItemId = null,
        AppOnlyRun? run = null)
    {
        // Convergence (GitHub #919 / Fix Option 3): the document-profile consumer runs on the
        // direct-Action (ADR-043) completion-engine spine — the SAME ACT-011 "Document Profiler"
        // Action + DocumentProfileOutputMapper the interactive wizard
        // (AnalysisEndpoints.ExecuteDocumentProfilePipelineAsync) and Compose/OBO path
        // (DocumentProfileAi) use — instead of the node-based "Document Profile" playbook. This
        // removes the app-only path from the UpdateRecord ConfigJson re-parse "0x0A" failure class.
        // Gated on the AI seams being present (they are whenever the compound AI gate that also
        // constructs this service is on); if absent (e.g. a unit test constructing without them),
        // fall through to the legacy node/tool path unchanged.
        if (string.Equals(playbookName, DefaultPlaybookName, StringComparison.Ordinal)
            && _actionResolver is not null && _actionRunner is not null)
        {
            _logger.LogInformation(
                "Playbook '{PlaybookName}' routed to the direct-Action profiling spine (ADR-043) for document {DocumentId}.",
                playbookName, documentId);

            // FR-14 (task 030): one prompted Action run (no playbook).
            await BeginRunRecordAsync(run, PlaybookRuns.PlaybookRunKind.Prompted, playbookId: null);
            return await ProfileViaLinearActionAsync(
                documentId, fileName, documentText, graphDriveId, graphItemId, cancellationToken, run);
        }

        // 1. Load playbook — FR-P3-01: well-known names resolve via the
        //    sprk_playbookconsumer Binding table; custom names fall back to legacy by-name.
        Models.Ai.PlaybookResponse playbook;
        try
        {
            playbook = await ResolvePlaybookAsync(playbookName, cancellationToken);
            _logger.LogDebug(
                "Loaded playbook '{PlaybookName}' (Id={PlaybookId}) with {ToolCount} tools",
                playbook.Name, playbook.Id, playbook.ToolIds?.Length ?? 0);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load playbook '{PlaybookName}'", playbookName);
            return AppOnlyDocumentAnalysisResult.Failed(documentId, $"Playbook '{playbookName}' not found");
        }

        // 2. Check for node-based playbook — delegate to PlaybookOrchestrationService
        var nodes = await _nodeService.GetNodesAsync(playbook.Id, cancellationToken);
        if (nodes.Length > 0)
        {
            _logger.LogInformation(
                "Playbook '{PlaybookName}' (Id={PlaybookId}) has {NodeCount} nodes — using node-based execution via PlaybookOrchestrationService",
                playbookName, playbook.Id, nodes.Length);

            return await ExecuteNodeBasedAnalysisAsync(
                documentId, documentName, fileName, documentText,
                playbook.Id, cancellationToken,
                graphDriveId, graphItemId);
        }

        // Legacy path: no nodes — execute tools sequentially using playbook-level scopes
        _logger.LogInformation(
            "Playbook '{PlaybookName}' (Id={PlaybookId}) has no nodes — using legacy sequential tool execution",
            playbookName, playbook.Id);

        // FR-14 (task 030): a playbook run off the node engine is recorded as the engine records its own no-node (legacy mode) run: Engine,
        // with the playbook. (The node path above is recorded by the engine itself, with trigger source AppOnly.)
        await BeginRunRecordAsync(run, PlaybookRuns.PlaybookRunKind.Engine, playbook.Id);

        var scopes = await _scopeResolver.ResolvePlaybookScopesAsync(playbook.Id, cancellationToken);
        _logger.LogDebug(
            "Resolved scopes: {SkillCount} skills, {KnowledgeCount} knowledge, {ToolCount} tools",
            scopes.Skills.Length, scopes.Knowledge.Length, scopes.Tools.Length);

        if (scopes.Tools.Length == 0)
        {
            _logger.LogWarning("Playbook '{PlaybookName}' has no tools configured", playbookName);
            return AppOnlyDocumentAnalysisResult.Failed(documentId, $"Playbook '{playbookName}' has no tools configured");
        }

        // 3. Build execution context
        var analysisId = Guid.NewGuid();
        var executionContext = new ToolExecutionContext
        {
            AnalysisId = analysisId,
            TenantId = "app-only", // App-only context doesn't have tenant claims
            Document = new DocumentContext
            {
                DocumentId = documentId,
                Name = documentName,
                FileName = fileName,
                ExtractedText = documentText,
                Metadata = new Dictionary<string, object?>
                {
                    ["PlaybookId"] = playbook.Id,
                    ["PlaybookName"] = playbook.Name,
                    ["GraphDriveId"] = graphDriveId,
                    ["GraphItemId"] = graphItemId
                }
            }
        };

        // 4. Execute tools and collect results
        var toolResults = new List<ToolResult>();
        var structuredOutputs = new Dictionary<string, string?>();

        foreach (var tool in scopes.Tools)
        {
            _logger.LogDebug("Executing tool '{ToolName}' (Type={ToolType}, HandlerClass={HandlerClass})",
                tool.Name, tool.Type, tool.HandlerClass ?? "null");

            // Get handler for this tool
            // Priority: 1) HandlerClass (if specified), 2) Type-based lookup, 3) GenericAnalysisHandler fallback
            IAnalysisToolHandler? handler = null;

            if (!string.IsNullOrWhiteSpace(tool.HandlerClass))
            {
                // Try to get specific handler by class name
                handler = _toolHandlerRegistry.GetHandler(tool.HandlerClass);

                if (handler == null)
                {
                    // Handler not found - log available handlers and fall back to generic
                    var availableHandlers = _toolHandlerRegistry.GetRegisteredHandlerIds();
                    _logger.LogWarning(
                        "Custom handler '{HandlerClass}' not found for tool '{ToolName}'. " +
                        "Available handlers: [{AvailableHandlers}]. Falling back to GenericAnalysisHandler.",
                        tool.HandlerClass, tool.Name, string.Join(", ", availableHandlers));

                    // Fall back to GenericAnalysisHandler
                    handler = _toolHandlerRegistry.GetHandler("GenericAnalysisHandler");
                }
            }
            else
            {
                // No HandlerClass specified - use type-based lookup
                var handlers = _toolHandlerRegistry.GetHandlersByType(tool.Type);
                handler = handlers.FirstOrDefault();
            }

            if (handler == null)
            {
                var availableHandlers = _toolHandlerRegistry.GetRegisteredHandlerIds();
                _logger.LogWarning(
                    "No handler found for tool '{ToolName}' (Type={ToolType}). " +
                    "Available handlers: [{AvailableHandlers}]. Skipping tool.",
                    tool.Name, tool.Type, string.Join(", ", availableHandlers));
                continue;
            }

            // Validate
            var validation = handler.Validate(executionContext, tool);
            if (!validation.IsValid)
            {
                _logger.LogWarning(
                    "Tool validation failed for '{ToolName}': {Errors}",
                    tool.Name, string.Join(", ", validation.Errors));
                continue;
            }

            // Execute
            try
            {
                var toolResult = await handler.ExecuteAsync(executionContext, tool, cancellationToken);
                if (toolResult.Success)
                {
                    toolResults.Add(toolResult);
                    ExtractStructuredOutputs(toolResult, structuredOutputs);

                    _logger.LogDebug(
                        "Tool '{ToolName}' completed successfully: {Summary}",
                        tool.Name, toolResult.Summary?[..Math.Min(100, toolResult.Summary?.Length ?? 0)]);
                }
                else
                {
                    _logger.LogWarning(
                        "Tool '{ToolName}' execution failed: {Error}",
                        tool.Name, toolResult.ErrorMessage);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error executing tool '{ToolName}'", tool.Name);
            }
        }

        if (toolResults.Count == 0)
        {
            _logger.LogWarning("No tools executed successfully for document {DocumentId}", documentId);
            return AppOnlyDocumentAnalysisResult.Failed(documentId, "No tools executed successfully");
        }

        // 5. Create the Analysis record and its AnalysisOutput records in Dataverse (best effort - dual-write pattern).
        //    #3652: the row is created HERE, and only when there is an output to store on it — never before the run, so a
        //    profile that yields nothing leaves no empty row. A refused or failed create skips the outputs and never fails
        //    the profile; the document update below still runs.
        Guid? dataverseAnalysisId = null;
        if (structuredOutputs.Values.Any(v => !string.IsNullOrWhiteSpace(v)))
        {
            try
            {
                dataverseAnalysisId = await TryCreateOwnedAnalysisAsync(
                    documentId,
                    $"Document Profile - {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}",
                    playbook.Id,
                    cancellationToken);

                if (dataverseAnalysisId is not null)
                {
                    _logger.LogInformation(
                        "Created Analysis record {AnalysisId} for document {DocumentId} with playbook {PlaybookId}",
                        dataverseAnalysisId, documentId, playbook.Id);

                    // Task 146: outputs are owned like their analysis (record-first from it). A refusal skips the outputs
                    // — best-effort, never a failed profile.
                    var outputOwner = await _ownership.ResolveOwnerAsync(
                        new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext
                        {
                            TargetEntityLogicalName = "sprk_analysis",
                            TargetRecordId = dataverseAnalysisId.Value,
                        },
                        cancellationToken);
                    if (!outputOwner.IsOwned)
                    {
                        throw new Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException("sprk_analysisoutput", outputOwner);
                    }

                    var sortOrder = 0;
                    foreach (var (outputTypeName, value) in structuredOutputs)
                    {
                        if (string.IsNullOrWhiteSpace(value))
                        {
                            continue;
                        }

                        var output = new AnalysisOutputEntity
                        {
                            Name = outputTypeName,
                            Value = value,
                            AnalysisId = dataverseAnalysisId.Value,
                            OutputTypeId = null, // Output type lookup optional for Phase 1
                            SortOrder = sortOrder++,
                            OwningTeamId = outputOwner.OwningTeamId,
                        };

                        await _analysisService.CreateAnalysisOutputAsync(output, cancellationToken);
                        _logger.LogDebug("Stored output {OutputType} in sprk_analysisoutput", outputTypeName);
                    }

                    _logger.LogInformation(
                        "Created {OutputCount} AnalysisOutput records for Analysis {AnalysisId}",
                        sortOrder, dataverseAnalysisId.Value);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to store the Analysis record or its outputs for document {DocumentId} (AnalysisId {AnalysisId}). Continuing with Document update.",
                    documentId, dataverseAnalysisId);
                // Continue with Document field update even if the Analysis record or its outputs cannot be written
            }
        }

        // 6. Build profile update from structured outputs (for Document entity dual-write)
        var profileUpdate = BuildProfileUpdateFromOutputs(structuredOutputs);

        _logger.LogInformation(
            "Playbook analysis completed for {DocumentId}: {ToolCount} tools executed, {OutputCount} outputs extracted",
            documentId, toolResults.Count, structuredOutputs.Count);

        return AppOnlyDocumentAnalysisResult.Success(documentId, profileUpdate, dataverseAnalysisId);
    }

    /// <summary>
    /// Execute a node-based playbook via PlaybookOrchestrationService (app-only mode).
    /// Collects NodeCompleted outputs and extracts Document Profile fields from tool results
    /// to build an UpdateDocumentRequest for the sprk_document Dataverse record.
    /// </summary>
    private async Task<AppOnlyDocumentAnalysisResult> ExecuteNodeBasedAnalysisAsync(
        Guid documentId,
        string documentName,
        string fileName,
        string documentText,
        Guid playbookId,
        CancellationToken cancellationToken,
        string? graphDriveId = null,
        string? graphItemId = null)
    {
        var documentContext = new DocumentContext
        {
            DocumentId = documentId,
            Name = documentName,
            FileName = fileName,
            ExtractedText = documentText,
            Metadata = new Dictionary<string, object?>
            {
                ["PlaybookId"] = playbookId,
                ["GraphDriveId"] = graphDriveId,
                ["GraphItemId"] = graphItemId
            }
        };

        var runRequest = new PlaybookRunRequest
        {
            PlaybookId = playbookId,
            // #2257 (owner round 123): a Service Bus job (profile on upload, email analysis) runs a playbook the routing
            // table chose, with no person in the run; it writes app-only, behind the deny-lists.
            StartedBy = PlaybookRunStartedBy.System,
            // FR-14 (task 030): the engine's run row says app-only document analysis started it.
            TriggerSource = PlaybookRuns.PlaybookRunTriggerSource.AppOnly,
            DocumentIds = [documentId],
            UserContext = null,
            Document = documentContext
        };

        // Consume the stream events — collect NodeCompleted outputs for field mapping.
        var succeeded = false;
        string? errorMessage = null;
        var completedOutputs = new List<NodeOutput>();

        await foreach (var evt in _playbookOrchestrator.ExecuteAppOnlyAsync(
            runRequest, "app-only", cancellationToken))
        {
            switch (evt.Type)
            {
                case PlaybookEventType.NodeCompleted:
                    if (evt.NodeOutput is { Success: true })
                    {
                        completedOutputs.Add(evt.NodeOutput);
                        _logger.LogDebug(
                            "Node '{NodeName}' completed with output variable '{OutputVar}', " +
                            "ToolResults={ToolCount}, HasText={HasText}, HasStructured={HasStructured}",
                            evt.NodeName,
                            evt.NodeOutput.OutputVariable,
                            evt.NodeOutput.ToolResults.Count,
                            !string.IsNullOrWhiteSpace(evt.NodeOutput.TextContent),
                            evt.NodeOutput.StructuredData.HasValue);
                    }
                    break;

                case PlaybookEventType.RunCompleted:
                    succeeded = true;
                    _logger.LogInformation(
                        "Node-based playbook completed for document {DocumentId}: {Metrics}",
                        documentId,
                        evt.Metrics != null
                            ? $"{evt.Metrics.CompletedNodes}/{evt.Metrics.TotalNodes} nodes, " +
                              $"{evt.Metrics.TotalTokensIn}+{evt.Metrics.TotalTokensOut} tokens"
                            : "no metrics");
                    break;

                case PlaybookEventType.RunFailed:
                    errorMessage = evt.Error ?? "Playbook execution failed";
                    _logger.LogError(
                        "Node-based playbook failed for document {DocumentId}: {Error}",
                        documentId, errorMessage);
                    break;

                case PlaybookEventType.NodeFailed:
                    _logger.LogWarning(
                        "Node '{NodeName}' failed during app-only execution for document {DocumentId}: {Error}",
                        evt.NodeName, documentId, evt.Error);
                    break;
            }
        }

        if (!succeeded)
        {
            return AppOnlyDocumentAnalysisResult.Failed(
                documentId,
                errorMessage ?? "Node-based playbook execution failed");
        }

        // Extract Document Profile fields from node outputs.
        // Try tool results first (AI analysis nodes), then structured data, then text content.
        var profileUpdate = ExtractProfileFromNodeOutputs(completedOutputs, documentId);

        return AppOnlyDocumentAnalysisResult.Success(documentId, profileUpdate);
    }

    /// <summary>
    /// Extract Document Profile fields from node-based playbook outputs.
    /// Scans NodeOutput.ToolResults for structured data (same tool handlers as legacy path),
    /// then falls back to StructuredData and TextContent on each output.
    /// </summary>
    private UpdateDocumentRequest? ExtractProfileFromNodeOutputs(
        List<NodeOutput> completedOutputs,
        Guid documentId)
    {
        if (completedOutputs.Count == 0)
        {
            _logger.LogWarning(
                "No completed node outputs to extract profile from for document {DocumentId}",
                documentId);
            return null;
        }

        var structuredOutputs = new Dictionary<string, string?>();

        // Pass 1: Extract from ToolResults (AI analysis nodes produce these)
        foreach (var output in completedOutputs)
        {
            foreach (var toolResult in output.ToolResults)
            {
                ExtractStructuredOutputs(toolResult, structuredOutputs);
            }
        }

        // Pass 2: If no tool results extracted fields, try StructuredData on outputs
        if (structuredOutputs.Count == 0)
        {
            foreach (var output in completedOutputs)
            {
                if (output.StructuredData.HasValue)
                {
                    TryExtractFromStructuredData(output, structuredOutputs);
                }
            }
        }

        // Pass 3: If still nothing, try text content with output variable name matching
        if (structuredOutputs.Count == 0)
        {
            foreach (var output in completedOutputs)
            {
                if (!string.IsNullOrWhiteSpace(output.TextContent))
                {
                    TryExtractFromTextContent(output, structuredOutputs);
                }
            }
        }

        if (structuredOutputs.Count == 0)
        {
            _logger.LogWarning(
                "Could not extract any Document Profile fields from {OutputCount} node outputs for document {DocumentId}",
                completedOutputs.Count, documentId);
            return null;
        }

        _logger.LogInformation(
            "Extracted {FieldCount} Document Profile fields from node outputs for document {DocumentId}: [{Fields}]",
            structuredOutputs.Count, documentId,
            string.Join(", ", structuredOutputs.Keys));

        return BuildProfileUpdateFromOutputs(structuredOutputs);
    }

    /// <summary>
    /// Try to extract Document Profile fields from a node's StructuredData JSON.
    /// Looks for known property names (summary, keywords, entities, documentType, tldr).
    /// </summary>
    private static void TryExtractFromStructuredData(
        NodeOutput output,
        Dictionary<string, string?> structuredOutputs)
    {
        try
        {
            var root = output.StructuredData!.Value;

            // Try known property names in the structured data
            TryExtractJsonProperty(root, "summary", "Summary", structuredOutputs);
            TryExtractJsonProperty(root, "tldr", "TL;DR", structuredOutputs);
            TryExtractJsonProperty(root, "tl_dr", "TL;DR", structuredOutputs);
            TryExtractJsonProperty(root, "keywords", "Keywords", structuredOutputs);
            TryExtractJsonProperty(root, "documentType", "Document Type", structuredOutputs);
            TryExtractJsonProperty(root, "document_type", "Document Type", structuredOutputs);

            // For entities, look for entities array or object
            if (root.TryGetProperty("entities", out var entities) ||
                root.TryGetProperty("Entities", out entities))
            {
                if (!structuredOutputs.ContainsKey("Entities"))
                {
                    structuredOutputs["Entities"] = entities.GetRawText();
                }
            }

            // Check for nested "content" property (DeliverOutput wraps in { content, format })
            if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
            {
                // DeliverOutput auto-assembly — content is the assembled markdown
                // Try to parse it for known sections
                var contentText = content.GetString();
                if (!string.IsNullOrWhiteSpace(contentText) && structuredOutputs.Count == 0)
                {
                    // Use the text content as Summary if nothing else matched
                    structuredOutputs["Summary"] = contentText;
                }
            }
        }
        catch (Exception)
        {
            // Ignore parsing errors — structured data may not match expected format
        }
    }

    /// <summary>
    /// Try to extract a JSON property value and add it to the outputs dictionary.
    /// </summary>
    private static void TryExtractJsonProperty(
        JsonElement root,
        string propertyName,
        string outputType,
        Dictionary<string, string?> outputs)
    {
        if (outputs.ContainsKey(outputType))
            return;

        // Try exact name, then PascalCase
        var pascalName = char.ToUpperInvariant(propertyName[0]) + propertyName[1..];

        if (root.TryGetProperty(propertyName, out var value) ||
            root.TryGetProperty(pascalName, out value))
        {
            var text = value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : value.GetRawText();

            if (!string.IsNullOrWhiteSpace(text))
            {
                outputs[outputType] = text;
            }
        }
    }

    /// <summary>
    /// Try to match a node's output variable name to a Document Profile field
    /// and use its text content as the value.
    /// </summary>
    private static void TryExtractFromTextContent(
        NodeOutput output,
        Dictionary<string, string?> structuredOutputs)
    {
        var varName = output.OutputVariable?.ToLowerInvariant() ?? "";

        // Match common output variable naming patterns to Document Profile types
        if (varName.Contains("summary") && !structuredOutputs.ContainsKey("Summary"))
        {
            structuredOutputs["Summary"] = output.TextContent;
        }
        else if ((varName.Contains("tldr") || varName.Contains("tl_dr") || varName.Contains("tl;dr"))
                 && !structuredOutputs.ContainsKey("TL;DR"))
        {
            structuredOutputs["TL;DR"] = output.TextContent;
        }
        else if (varName.Contains("keyword") && !structuredOutputs.ContainsKey("Keywords"))
        {
            structuredOutputs["Keywords"] = output.TextContent;
        }
        else if ((varName.Contains("doctype") || varName.Contains("document_type") || varName.Contains("classification"))
                 && !structuredOutputs.ContainsKey("Document Type"))
        {
            structuredOutputs["Document Type"] = output.TextContent;
        }
        else if ((varName.Contains("entit") || varName.Contains("extract"))
                 && !structuredOutputs.ContainsKey("Entities"))
        {
            structuredOutputs["Entities"] = output.TextContent;
        }
    }

    /// <summary>
    /// Extract structured outputs from tool results for Document Profile storage.
    /// </summary>
    private void ExtractStructuredOutputs(ToolResult toolResult, Dictionary<string, string?> outputs)
    {
        if (toolResult.Data is null)
        {
            return;
        }

        try
        {
            using var dataDoc = JsonDocument.Parse(toolResult.Data.Value.GetRawText());
            var root = dataDoc.RootElement;

            // Map tool result structures to output type names based on handler ID
            if (toolResult.HandlerId.Equals("SummaryHandler", StringComparison.OrdinalIgnoreCase))
            {
                if (root.TryGetProperty("fullText", out var fullTextValue) ||
                    root.TryGetProperty("FullText", out fullTextValue))
                {
                    var summaryText = fullTextValue.GetString();
                    if (!string.IsNullOrWhiteSpace(summaryText))
                    {
                        outputs["Summary"] = summaryText;
                        outputs["TL;DR"] = ExtractTldr(summaryText);
                    }
                }

                if (root.TryGetProperty("keywords", out var keywordsValue) ||
                    root.TryGetProperty("Keywords", out keywordsValue))
                {
                    outputs["Keywords"] = keywordsValue.GetString();
                }
            }
            else if (toolResult.HandlerId.Equals("DocumentClassifierHandler", StringComparison.OrdinalIgnoreCase))
            {
                if (root.TryGetProperty("documentType", out var docTypeValue) ||
                    root.TryGetProperty("DocumentType", out docTypeValue) ||
                    root.TryGetProperty("classification", out docTypeValue))
                {
                    outputs["Document Type"] = docTypeValue.ValueKind == JsonValueKind.String
                        ? docTypeValue.GetString()
                        : docTypeValue.ToString();
                }
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse tool data for {ToolName}", toolResult.ToolName);
        }
    }

    /// <summary>
    /// Extract TL;DR from full summary text.
    /// </summary>
    private static string ExtractTldr(string summaryText)
    {
        if (string.IsNullOrWhiteSpace(summaryText))
            return string.Empty;

        // Take first 1-2 sentences (up to 200 chars)
        var sentences = System.Text.RegularExpressions.Regex.Split(summaryText, @"(?<=[.!?])\s+");
        var tldr = new StringBuilder();
        var charCount = 0;

        foreach (var sentence in sentences.Take(2))
        {
            if (charCount + sentence.Length > 200 && tldr.Length > 0)
                break;

            tldr.Append(sentence);
            if (!sentence.EndsWith(" "))
                tldr.Append(" ");
            charCount += sentence.Length;
        }

        return tldr.ToString().Trim();
    }

    /// <summary>
    /// Build UpdateDocumentRequest from extracted structured outputs.
    /// </summary>
    private static UpdateDocumentRequest BuildProfileUpdateFromOutputs(Dictionary<string, string?> outputs)
    {
        var request = new UpdateDocumentRequest();

        if (outputs.TryGetValue("TL;DR", out var tldr) && !string.IsNullOrWhiteSpace(tldr))
        {
            request.TlDr = tldr;
        }

        if (outputs.TryGetValue("Summary", out var summary) && !string.IsNullOrWhiteSpace(summary))
        {
            request.Summary = summary;
        }

        if (outputs.TryGetValue("Keywords", out var keywords) && !string.IsNullOrWhiteSpace(keywords))
        {
            request.Keywords = keywords;
        }

        if (outputs.TryGetValue("Document Type", out var docType) && !string.IsNullOrWhiteSpace(docType))
        {
            request.ExtractDocumentType = docType;
        }

        if (outputs.TryGetValue("Entities", out var entities) && !string.IsNullOrWhiteSpace(entities))
        {
            // Parse entities JSON and populate individual fields
            ParseEntitiesJson(entities, request);
        }

        return request;
    }

    /// <summary>
    /// Parse entities JSON from analysis handler output and populate request fields.
    /// </summary>
    private static void ParseEntitiesJson(string entitiesJson, UpdateDocumentRequest request)
    {
        try
        {
            using var doc = JsonDocument.Parse(entitiesJson);
            var root = doc.RootElement;

            // Handle array of entities
            if (root.ValueKind == JsonValueKind.Array)
            {
                var organizations = new List<string>();
                var people = new List<string>();
                var dates = new List<string>();
                var amounts = new List<string>();
                var references = new List<string>();

                foreach (var entity in root.EnumerateArray())
                {
                    var type = entity.TryGetProperty("type", out var typeValue)
                        ? typeValue.GetString()?.ToLowerInvariant()
                        : null;
                    var name = entity.TryGetProperty("name", out var nameValue)
                        ? nameValue.GetString()
                        : entity.TryGetProperty("value", out var valueVal)
                            ? valueVal.GetString()
                            : null;

                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    switch (type)
                    {
                        case "organization":
                        case "company":
                        case "org":
                            organizations.Add(name);
                            break;
                        case "person":
                        case "people":
                        case "individual":
                            people.Add(name);
                            break;
                        case "date":
                        case "datetime":
                            dates.Add(name);
                            break;
                        case "money":
                        case "amount":
                        case "currency":
                            amounts.Add(name);
                            break;
                        case "reference":
                        case "id":
                        case "number":
                            references.Add(name);
                            break;
                    }
                }

                if (organizations.Count > 0)
                    request.ExtractOrganization = string.Join(", ", organizations.Distinct());
                if (people.Count > 0)
                    request.ExtractPeople = string.Join(", ", people.Distinct());
                if (dates.Count > 0)
                    request.ExtractDates = string.Join(", ", dates.Distinct());
                if (amounts.Count > 0)
                    request.ExtractFees = string.Join(", ", amounts.Distinct());
                if (references.Count > 0)
                    request.ExtractReference = string.Join(", ", references.Distinct());
            }
        }
        catch (JsonException)
        {
            // If parsing fails, store as raw string
        }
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
}
