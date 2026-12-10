using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake.Engine;

namespace Sprk.Bff.Api.Services.Intake.Harnesses.Nda;

/// <summary>
/// The NDA intake harness (spaarke-intake-pipeline-r1 task 015, FR-09): the submitted draft is segmented by the engine, the edit plan is
/// written through <see cref="IAgreementAi"/> against the pinned "Spaarke NDA – Mutual" standard, the engine applies it in
/// skip-and-report mode and checks its own outputs, and Persist files the redline, external redline and clean copy as
/// <c>sprk_document</c>s on the request plus a <c>sprk_analysis</c> with the clause table.
/// </summary>
/// <remarks>
/// <para><b>Steps</b> (<see cref="Steps"/>; each result is stored on the run before the next runs, and a stored step never runs again):</para>
/// <list type="number">
/// <item><c>target</c>: the submitted draft (the run's first content document, the one Classify read) is located and its SPE pointer
/// verified, and the container the outputs go to is decided. Held when there is no usable .docx or the container is refused. The
/// result (draft id, output drive, where the container came from) is the step's own stored reference: BFF-owned target state, never
/// a staging blob.</item>
/// <item><c>segment</c> (external): the engine's clause list. The step name IS the engine operation: the completion handler (task 014)
/// records the result under it.</item>
/// <item><c>edit-plan</c>: one <see cref="IAgreementAi.BuildEditPlanAsync"/> call; the plan, its standard and the pre-check refusals are
/// written to staging under a name that carries the plan's SHA-256, and the step's stored reference records that hash. Every later
/// read verifies it; a plan blob with no recorded hash is never used (the step runs again, through the facade).</item>
/// <item><c>redline</c> (external): the engine applies the plan to the original draft and runs <c>check_outputs</c>; only a passed
/// check stores a result (task 014), so a failed check holds the run and nothing reaches Persist or approval (FR-09c).</item>
/// <item><c>repair-plan</c> (task 015b): the one AI rewrite of the refused edits; a content-addressed repair plan, or a token when no
/// repair pass is needed.</item>
/// <item><c>redline.repair</c> (external, operation <c>redline</c>, the next attempt): the one repair pass on the original draft, or
/// completed without a dispatch when the repair plan is a token.</item>
/// <item><c>outputs</c>: the final pass's check report and refused-edit report are read back and checked against the plan it ran, the output
/// container is decided again, every output row's owner is resolved, and any row already at one of the run's deterministic ids is
/// checked for provenance. Anything that does not hold up holds the run (Persist cannot hold).</item>
/// </list>
/// <para><b>Every read</b> of the stored target re-checks that its draft is still the request's first content item, re-locates the
/// draft by that id (pointer verified) and holds when it is gone or has moved. The draft's bytes are only ever read from that
/// BFF-recorded source.</para>
/// <para><b>The output container</b> (owner decisions 2026-12-01, fail-closed for r1): the draft's own decision and the request's are
/// both resolved through <see cref="RecordContainerResolver"/>. A secure draft, a refused or fail-closed decision, or a decided
/// container that is not the one the draft's file is in holds the run before anything is filed; the outputs go to the draft's own
/// (verified) drive. Task 022 adds the same check at submit.</para>
/// <para><b>Persist</b> writes with deterministic ids derived from the run (owner decision 2026-12-01, replacing "one transaction"):
/// each record is looked up by its id first and created only when absent; a row found there is adopted only when its provenance
/// holds (created by the BFF identity, filed on this request, on the decided drive, its item this run's upload for that role; the
/// analysis regarding this request and of this draft; the clause table under this run's analysis). Documents go through the canonical
/// app-only writer, as <c>UploadFinalizationWorker</c> does it: <see cref="ISpeFileOperations"/> (SpeFileStore) upload, then
/// <see cref="IDocumentDataverseService.CreateDocumentAsync"/> with the owner, creator, pointer, request link, standard stamp and the
/// document's own Restricted narrowing in the create, then the file metadata update. The analysis and its clause table go through
/// <see cref="IAnalysisDataverseService"/>.</para>
/// <para><b>Outputs are restricted until return</b>: each output is created with its own Access Permission = Restricted and its
/// own-narrowing record in the same write, so the external requester's document list shows none of them before approval. Lifting
/// it for <see cref="ReturnRoles"/> at Return belongs to the door tasks (021, 043).</para>
/// <para><b>Prior markup and the .docx</b> (ADR-049 Path C): the harness never opens, edits or post-processes a .docx. It copies the
/// engine's outputs byte for byte; preserving prior revisions and comments is the engine's contract, checked by its
/// <c>check_outputs</c>.</para>
/// <para><b>Refused edits</b> (owner 2026-11-26 "A, with B as backup"; tasks 015a, 015b): the engine runs in skip-and-report mode with
/// <c>--comment-refused</c>, so a single refused edit never fails the run; the edits that fit are applied. A pre-check refusal whose
/// <c>para</c> is a key of the closed list travels as a comment-only note from the first pass. <c>repair-plan</c> gives every refused edit
/// (engine and pre-check) exactly ONE AI rewrite in one call; when at least one rewrite passes the pre-check, <c>redline.repair</c> runs
/// exactly ONE more engine pass on the ORIGINAL draft with the rewrites merged into the plan, and an edit still refused is a by-hand comment
/// on its paragraph in the internal redline only (the engine's own; the external and clean copies never carry it) plus a manual row. The
/// final pass's outputs are filed; every refusal is stamped on the run and in the clause table as index, code and topic only.</para>
/// <para><b>Logging</b> (ADR-015): ids, codes and counts only — never clause text, plan text, file names or report details. The SPE
/// upload path is the run and the role only; the display name is written to the row alone.</para>
/// <para>§11: <i>Existing</i> - the task 012 harness contract, the task 014 dispatcher and staging, <see cref="IAgreementAi"/> (task 004),
/// the app-only document and analysis writers and <see cref="RecordContainerResolver"/>. <i>Extension</i> - none of them turns an NDA
/// into engine-produced outputs; this class composes them. <i>Cost of doing nothing</i> - a submitted NDA never produces a marked-up
/// output for attorney approval (FR-09).</para>
/// </remarks>
public class NdaIntakeHarness : IIntakeHarness
{
    /// <summary>The harness key: the <c>sprk_consumercode</c> of the <c>intake-harness</c> Binding row (task 012).</summary>
    public const string HarnessKey = "nda";

    internal const string TargetStep = "target";
    internal const string EditPlanStep = "edit-plan";
    internal const string RepairPlanStep = "repair-plan";

    /// <summary>The repair pass: a step that names its engine operation (task 015b-3a), so it runs <c>redline</c> under the next attempt.</summary>
    internal const string RepairStep = IntakeEngineOperations.Redline + ".repair";
    internal const string OutputsStep = "outputs";

    internal const string TargetKind = "nda-target";
    internal const string EditPlanKind = "nda-edit-plan";
    internal const string RepairPlanKind = "nda-repair-plan";

    /// <summary>The <see cref="RepairStep"/> result when no repair pass runs (its reference is the repair-plan token); nothing was dispatched.</summary>
    internal const string RepairNotNeededKind = "nda-repair-not-needed";
    internal const string OutputsKind = "nda-outputs-verified";

    /// <summary>Document roles (keys of <see cref="IntakeHarnessPersistResult.DocumentIdsByRole"/>).</summary>
    public const string RedlineRole = "redline";
    public const string ExternalRole = "external";
    public const string CleanRole = "clean";

    /// <summary>Result kinds (keys of <see cref="IntakeHarnessPersistResult.ResultIdsByKind"/>).</summary>
    public const string AnalysisKind = "analysis";
    public const string ClauseTableKind = "clause-table";

    internal const string ClausesFile = "clauses.json";
    internal const string CheckReportFile = "check-report.json";
    internal const string RefusedReportFile = "refused-report.json";

    private const string DocxContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string ClauseTableSchema = "spaarke.intake.nda.clause-table/1";

    // sprk_analysis / sprk_analysisoutput columns (logical names). sprk_sourcestandard: scripts/Add-IntakeSourceStandardColumns.ps1.
    internal const string AnalysisEntity = "sprk_analysis";
    internal const string AnalysisOutputEntity = "sprk_analysisoutput";
    internal const string AnalysisRegardingRequest = "sprk_regardingservicerequest";
    internal const string AnalysisDocument = "sprk_documentid";
    internal const string AnalysisOutputAnalysis = "sprk_analysisid";

    /// <summary>
    /// The ownership resolver's secure-only slot for a document derived from another (<c>RecordOwnershipResolver.SecureOnlyLookups</c>):
    /// the draft joins the outputs' owner question there, so it counts for secure-if-any and never decides an ordinary output's business
    /// unit. The create does not write it; a secure draft holds the run before anything is filed, so the row as written and the question
    /// asked here give the same answer.
    /// </summary>
    private const string DraftSecureOnlyLookup = "sprk_canonicaldocument";

    private const string CreatedByColumn = "createdby";
    private const string GraphDriveColumn = "sprk_graphdriveid";
    private const string GraphItemColumn = "sprk_graphitemid";
    private const string HasFileColumn = "sprk_hasfile";

    private static readonly string[] DocumentProvenanceColumns =
        [CreatedByColumn, IntakeRunStore.DocumentRequest, GraphDriveColumn, GraphItemColumn, HasFileColumn,
         InheritedAccessPermission.Column, Sprk.Bff.Api.Services.Access.AccessInheritance.Column];

    private static readonly string[] AnalysisProvenanceColumns = [CreatedByColumn, AnalysisRegardingRequest, AnalysisDocument];

    private static readonly string[] ClauseTableProvenanceColumns = [CreatedByColumn, AnalysisOutputAnalysis];

    /// <summary>The outputs Persist files, in order: role, engine output name, label in the file name.</summary>
    internal static readonly IReadOnlyList<(string Role, string File, string Label)> Outputs =
    [
        (RedlineRole, "redline-internal.docx", "Redline"),
        (ExternalRole, "redline-external.docx", "External Redline"),
        (CleanRole, "clean.docx", "Clean"),
    ];

    /// <summary>
    /// The roles returned through the door once approved: the copies made to be shared (the internal redline carries the reviewer's
    /// comments and the summary table). Owner question recorded in notes/015-nda-harness.md.
    /// </summary>
    internal static readonly IReadOnlyList<string> ReturnRoles = [ExternalRole, CleanRole];

    /// <summary>The engine's closed refusal codes (<c>ooxml_redline.py</c> <c>EDIT_REFUSAL_CODES</c>).</summary>
    internal static readonly IReadOnlySet<string> EngineRefusalCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "para_not_found", "para_not_unique", "not_found", "not_unique", "in_existing_markup", "word_boundary", "old_not_in_find",
        "crosses_markup", "crosses_field_or_drawing", "in_field_result", "nothing_after_heading",
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IntakeContentTextReader _content;
    private readonly RecordContainerResolver _containers;
    private readonly ISpeFileOperations _spe;
    private readonly IntakeEngineDispatcher _dispatcher;
    private readonly IntakeEngineStaging _staging;
    private readonly IAgreementAi _ai;
    private readonly IDocumentDataverseService _documents;
    private readonly IAnalysisDataverseService _analyses;
    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly TimeProvider _time;
    private readonly ILogger<NdaIntakeHarness> _logger;

    public NdaIntakeHarness(
        IntakeContentTextReader content,
        RecordContainerResolver containers,
        ISpeFileOperations spe,
        IntakeEngineDispatcher dispatcher,
        IntakeEngineStaging staging,
        IAgreementAi ai,
        IDocumentDataverseService documents,
        IAnalysisDataverseService analyses,
        IGenericEntityService entities,
        IRecordOwnershipResolver ownership,
        TimeProvider time,
        ILogger<NdaIntakeHarness> logger)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _spe = spe ?? throw new ArgumentNullException(nameof(spe));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        _documents = documents ?? throw new ArgumentNullException(nameof(documents));
        _analyses = analyses ?? throw new ArgumentNullException(nameof(analyses));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string Key => HarnessKey;

    /// <inheritdoc />
    /// <remarks>An unclassified request is accepted (the Binding matched its request type); a classified one must be an NDA.</remarks>
    public bool CanHandle(IntakeHarnessRoute route) =>
        route.DocumentType is null || string.Equals(route.DocumentType, AgreementSubDomains.Nda, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<IntakeHarnessStep> Steps { get; } =
    [
        new(TargetStep, IntakeHarnessStage.Analyse),
        new(IntakeEngineOperations.Segment, IntakeHarnessStage.Analyse, External: true),
        new(EditPlanStep, IntakeHarnessStage.Analyse),
        new(IntakeEngineOperations.Redline, IntakeHarnessStage.Build, External: true),
        new(RepairPlanStep, IntakeHarnessStage.Build),
        new(RepairStep, IntakeHarnessStage.Build, External: true),
        new(OutputsStep, IntakeHarnessStage.Build),
    ];

    public Task<IntakeHarnessStepOutcome> RunStepAsync(
        IntakeHarnessStep step,
        IntakeHarnessRequest request,
        IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(completedSteps);
        return step.Name switch
        {
            TargetStep => TargetAsync(request, cancellationToken),
            IntakeEngineOperations.Segment => SegmentAsync(request, completedSteps, cancellationToken),
            EditPlanStep => EditPlanAsync(request, completedSteps, cancellationToken),
            IntakeEngineOperations.Redline => RedlineAsync(request, completedSteps, cancellationToken),
            RepairPlanStep => RepairPlanAsync(request, completedSteps, cancellationToken),
            RepairStep => RepairRedlineAsync(request, completedSteps, cancellationToken),
            OutputsStep => VerifyOutputsAsync(request, completedSteps, cancellationToken),
            _ => Task.FromResult(IntakeHarnessStepOutcome.Held(IntakeRunCodes.HarnessContract)),
        };
    }

    // ── target ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<IntakeHarnessStepOutcome> TargetAsync(IntakeHarnessRequest request, CancellationToken ct)
    {
        if (!_staging.IsConfigured)
        {
            return Hold(request, TargetStep, IntakeEngineCodes.NotConfigured);
        }

        // The draft is the run's first content document: the one the Classify stage read (FR-07 stage 3).
        if (DraftIdOf(request) is not { } documentId)
        {
            return Hold(request, TargetStep, NdaIntakeCodes.SourceUnavailable);
        }

        var source = await _content.LocateSourceAsync(documentId, ct).ConfigureAwait(false);
        if (source is null)
        {
            return Hold(request, TargetStep, NdaIntakeCodes.SourceUnavailable);
        }

        if (!IsDocx(source))
        {
            // The engines read .docx only; anything else would end the run input_invalid after a dispatch.
            return Hold(request, TargetStep, NdaIntakeCodes.SourceNotDocx);
        }

        var (driveId, from, refusal) = await DecideOutputDriveAsync(request, source, ct).ConfigureAwait(false);
        if (driveId is null)
        {
            return Hold(request, TargetStep, refusal!);
        }

        // The target is the step's own stored result, which only the BFF writes: never read back from a blob the engine can reach.
        var target = new NdaTarget(source.DocumentId, driveId, from);
        _logger.LogInformation(
            "Intake run {RunId}: NDA draft {DocumentId} located; outputs go to the container decided by {ContainerFrom}",
            request.RunId, source.DocumentId, from);
        return IntakeHarnessStepOutcome.Completed(new IntakeHarnessResultReference { Kind = TargetKind, Reference = target.ToReference() });
    }

    /// <summary>
    /// The output drive (owner decisions 2026-12-01, fail-closed for r1): always the drive the submitted draft's file is in (its
    /// pointer verified by <see cref="IntakeContentTextReader.LocateSourceAsync"/>), and only when every container decision agrees with
    /// it. The draft's own decision must not be secure, fail-closed or refused. The request's decision may be Unresolved, or refused
    /// with <c>container_ancestor_unverifiable</c> (a service request whose filing the resolver cannot verify: no container is decided
    /// for it); every other refusal or a fail-closed decision holds. Any container either decision does resolve must be the draft's
    /// drive. A transient fault (5xx) throws so the delivery retries.
    /// <para><b>A draft filed on this run's own request.</b> A Front Door draft is a <c>sprk_document</c> filed on the run's service
    /// request through <c>sprk_relatedservicerequest</c> (the requester-content gate requires it), and the resolver HOLDS a document
    /// filed under a service request (<c>container_ancestor_unverifiable</c>): it carries no copy of the request's root to compare. That
    /// refusal is excused for the DRAFT's decision only, and only when the draft's stored row, read here, shows (1) its
    /// <c>sprk_relatedservicerequest</c> is this run's request, (2) no other link of the document is set (every column of the
    /// resolver's own document entry and of the shared <see cref="DocumentLinkFields"/> vocabulary, the pair and the parent and
    /// canonical documents included), and (3) the document's own secure flag, as the resolver honours it, is not set. The request's
    /// own decision is then the authority, and it must be a positive one: a request whose container is unverifiable, refused or
    /// unresolved holds the run (the excuse skips only the draft's duplicate decision). Any other refusal of the draft, an unreadable
    /// row (a 5xx throws, so the delivery retries) or a row that fails any test above keeps the hold.</para>
    /// </summary>
    private async Task<(string? DriveId, string From, string? Refusal)> DecideOutputDriveAsync(
        IntakeHarnessRequest request, IntakeSourceFile source, CancellationToken ct)
    {
        const string refused = NdaIntakeCodes.OutputContainerRefused;

        ContainerDecision? draft = null;
        var draftExcused = false;
        try
        {
            draft = await ResolveDraftContainerAsync(source.DocumentId, ct).ConfigureAwait(false);
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500
            && string.Equals(problem.Code, RecordContainerResolver.AncestorUnverifiableCode, StringComparison.Ordinal))
        {
            if (!await IsHeldOnlyByThisRunsRequestAsync(request, source.DocumentId, ct).ConfigureAwait(false))
            {
                _logger.LogWarning("Intake run {RunId}: the draft's container was refused ({Code})", request.RunId, problem.Code);
                return (null, string.Empty, refused);
            }

            _logger.LogInformation(
                "Intake run {RunId}: the draft is held only by this run's request ({Code}); the request's decision stands for it",
                request.RunId, problem.Code);
            draftExcused = true;
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            _logger.LogWarning("Intake run {RunId}: the draft's container was refused ({Code})", request.RunId, problem.Code);
            return (null, string.Empty, refused);
        }

        string? draftContainer = null;
        if (draft is not null)
        {
            switch (draft.Outcome)
            {
                case ContainerDecisionOutcome.ResolvedFallback:
                    draftContainer = draft.ContainerId;
                    break;
                case ContainerDecisionOutcome.Unresolved:
                    break;
                default:
                    // A secure draft (or one whose decision fails closed) is never processed in r1: its outputs' container and owner
                    // would have to follow the draft, and task 022 refuses it at submit.
                    _logger.LogWarning("Intake run {RunId}: the draft's container decision is {Outcome}", request.RunId, draft.Outcome);
                    return (null, string.Empty, refused);
            }
        }

        string? requestContainer = null;
        try
        {
            var decision = await ResolveRequestContainerAsync(request.RequestId, ct).ConfigureAwait(false);
            switch (decision.Outcome)
            {
                case ContainerDecisionOutcome.ResolvedSecure:
                case ContainerDecisionOutcome.ResolvedFallback:
                    requestContainer = decision.ContainerId;
                    break;
                case ContainerDecisionOutcome.Unresolved when !draftExcused:
                    break;
                default:
                    _logger.LogWarning("Intake run {RunId}: the request's container decision is {Outcome}", request.RunId, decision.Outcome);
                    return (null, string.Empty, refused);
            }
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500 && !draftExcused
            && string.Equals(problem.Code, RecordContainerResolver.AncestorUnverifiableCode, StringComparison.Ordinal))
        {
            // Tolerated only where the draft's own decision succeeded: with the draft excused, the request is the only authority.
            _logger.LogInformation("Intake run {RunId}: the request's container cannot be verified ({Code})", request.RunId, problem.Code);
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            _logger.LogWarning("Intake run {RunId}: the request's container was refused ({Code})", request.RunId, problem.Code);
            return (null, string.Empty, refused);
        }

        foreach (var container in new[] { draftContainer, requestContainer })
        {
            if (string.IsNullOrWhiteSpace(container))
            {
                continue;
            }

            var drive = await _spe.ResolveDriveIdAsync(container, ct).ConfigureAwait(false);
            if (!string.Equals(drive, source.DriveId, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "Intake run {RunId}: a decided container is not the one the draft is in; nothing is filed", request.RunId);
                return (null, string.Empty, refused);
            }
        }

        return (source.DriveId, requestContainer is null ? NdaContainerSources.SourceDocument : NdaContainerSources.Request, null);
    }

    /// <summary>The container decision for the request (a seam: <see cref="RecordContainerResolver"/> is sealed).</summary>
    protected internal virtual Task<ContainerDecision> ResolveRequestContainerAsync(Guid requestId, CancellationToken ct) =>
        _containers.ResolveForRecordAsync(IntakeRunStore.RequestEntity, requestId, ct);

    /// <summary>The submitted draft's own container decision (a seam, as <see cref="ResolveRequestContainerAsync"/>).</summary>
    protected internal virtual Task<ContainerDecision> ResolveDraftContainerAsync(Guid documentId, CancellationToken ct) =>
        _containers.ResolveForRecordAsync(IntakeRunStore.DocumentEntity, documentId, ct);

    /// <summary>
    /// Every column a document can link a record through: the resolver's own document entry (typed links, carriers, the polymorphic pair,
    /// the parent and canonical documents) joined with the shared <see cref="DocumentLinkFields"/> vocabulary (its party links too).
    /// Derived, never a hand list, so a link added to either is covered.
    /// </summary>
    private static readonly string[] DraftLinkColumns =
    [
        .. (RecordContainerResolver.ChildAncestorLinks.For(IntakeRunStore.DocumentEntity)?.AllColumns ?? [])
            .Concat(DocumentLinkFields.LogicalNames)
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// True only when the draft's STORED row (read now, never taken from the run's inputs) is filed on this run's request and on nothing
    /// else, and the document's own secure flag, as the resolver honours it, is not set. A missing row, any other link set (an unexpected
    /// shape counts as set), another request, or a secure or undecidable own flag is false. A fault other than not-found propagates.
    /// </summary>
    private async Task<bool> IsHeldOnlyByThisRunsRequestAsync(IntakeHarnessRequest request, Guid documentId, CancellationToken ct)
    {
        var row = await RetrieveOrNullAsync(IntakeRunStore.DocumentEntity, documentId, DraftLinkColumns, ct).ConfigureAwait(false);
        if (row is null)
        {
            _logger.LogWarning("Intake run {RunId}: the draft's row could not be read to check its filing", request.RunId);
            return false;
        }

        if (row.GetAttributeValue<EntityReference>(IntakeRunStore.DocumentRequest) is not { } filed
            || filed.Id != request.RequestId
            || !string.Equals(filed.LogicalName, IntakeRunStore.RequestEntity, StringComparison.Ordinal))
        {
            _logger.LogWarning("Intake run {RunId}: the draft is not filed on this run's request", request.RunId);
            return false;
        }

        var other = DraftLinkColumns
            .Where(c => !string.Equals(c, IntakeRunStore.DocumentRequest, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(c => row.Attributes.TryGetValue(c, out var value) && value switch
            {
                null => false,
                EntityReference reference => reference.Id != Guid.Empty,
                string text => !string.IsNullOrWhiteSpace(text),
                _ => true, // an unexpected shape is not proven empty
            });
        if (other is not null)
        {
            _logger.LogWarning("Intake run {RunId}: the draft is also linked through {Column}", request.RunId, other);
            return false;
        }

        try
        {
            if ((await _containers.ResolveOwnContainerAsync(IntakeRunStore.DocumentEntity, documentId, ct).ConfigureAwait(false)).Outcome
                != ContainerDecisionOutcome.Unresolved)
            {
                _logger.LogWarning("Intake run {RunId}: the draft's own container decision is not the plain one", request.RunId);
                return false;
            }
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            _logger.LogWarning("Intake run {RunId}: the draft's own container was refused ({Code})", request.RunId, problem.Code);
            return false;
        }

        return true;
    }

    // ── segment ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<IntakeHarnessStepOutcome> SegmentAsync(
        IntakeHarnessRequest request, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        var (target, _, code) = await ReadTargetAsync(request, completedSteps, ct).ConfigureAwait(false);
        if (target is null)
        {
            return Hold(request, IntakeEngineOperations.Segment, code!);
        }

        return await _dispatcher.DispatchAsync(new IntakeEngineDispatchRequest
        {
            RunId = request.RunId,
            Operation = IntakeEngineOperations.Segment,
            DispatchAttempt = request.DispatchAttempt,
            Subject = request.Subject,
            CorrelationId = request.CorrelationId,
            OpenSource = t => OpenDraftAsync(target, t),
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The draft's bytes, from the BFF-recorded source only: located again by the stored id, its pointer verified at read and its
    /// drive still the recorded one (called only when the run's <c>source.docx</c> is not staged).
    /// </summary>
    private async Task<Stream> OpenDraftAsync(NdaTarget target, CancellationToken ct)
    {
        var source = await _content.LocateSourceAsync(target.SourceDocumentId, ct).ConfigureAwait(false);
        if (source is null || !string.Equals(source.DriveId, target.OutputDriveId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Intake content {target.SourceDocumentId} is no longer readable where it was located.");
        }

        return await _content.OpenSourceAsync(source, ct).ConfigureAwait(false);
    }

    // ── edit-plan ───────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<IntakeHarnessStepOutcome> EditPlanAsync(
        IntakeHarnessRequest request, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        // No shortcut: a plan blob whose hash the run has not recorded is not trusted, so this step always asks the facade.
        var (target, source, code) = await ReadTargetAsync(request, completedSteps, ct).ConfigureAwait(false);
        if (target is null)
        {
            return Hold(request, EditPlanStep, code!);
        }

        var segment = EngineDispatch(request.RunId, completedSteps, IntakeEngineOperations.Segment, IntakeEngineResultKinds.Segment);
        if (segment is null)
        {
            return Hold(request, EditPlanStep, IntakeRunCodes.HarnessContract);
        }

        var clauses = await _staging.ReadOutputAsync(segment.Value, ClausesFile, ct).ConfigureAwait(false);
        if (clauses is null)
        {
            return Hold(request, EditPlanStep, IntakeEngineCodes.ContractError);
        }

        AgreementEditPlan plan;
        try
        {
            plan = await _ai.BuildEditPlanAsync(new AgreementEditPlanRequest
            {
                SegmentationJson = clauses.ToString(),
                SubjectId = request.RunId,
                FileName = source!.FileName,
                ReviewedAt = _time.GetUtcNow(),
            }, ct).ConfigureAwait(false);
        }
        catch (Sprk.Bff.Api.Configuration.FeatureDisabledException)
        {
            return Hold(request, EditPlanStep, IntakeRunCodes.AiDisabled);
        }
        catch (AgreementAiException ai) when (ai.ReasonCode is AgreementAiException.BindingMissing or AgreementAiException.PlanInvalid)
        {
            // Neither answer changes on a retry: hold with the facade's own closed code instead of repeating the full AI call.
            return Hold(request, EditPlanStep, ai.ReasonCode);
        }

        if (string.IsNullOrWhiteSpace(plan.StandardName) || string.IsNullOrWhiteSpace(plan.StandardVersion))
        {
            return Hold(request, EditPlanStep, NdaIntakeCodes.StandardMissing);
        }

        // Task 015b: an edit the pre-check refused whose para is a key of the closed list travels to the engine from this first pass as a
        // comment-only note (exact para match by the engine; never an edit), so the first-pass internal redline already marks its
        // paragraph. Its content is kept in this blob only, so the repair step can hand it to the one rewrite.
        var paraKeys = ParaKeys(clauses);
        var staged = new NdaEditPlan(
            1,
            plan.StandardName,
            plan.StandardVersion,
            plan.EditCount,
            plan.RefusedEdits.Select(r => new NdaPrecheckRefusal(r.Index, r.Code, r.TopicId)).ToList(),
            plan.UnplaceableFindings.Select(f => new NdaUnplaceable(f.TopicId, f.SectionIndex)).ToList(),
            plan.PlanJson,
            NotesFor(plan.RefusedEdits, paraKeys),
            plan.RefusedEdits.Where(r => r.Content is not null)
                .Select(r => new NdaPrecheckContent(r.Index, r.Content!.Para, r.Content.EditJson)).ToList());
        var blob = await StagePlanBlobAsync(request.RunId, IntakeSubjectKeys.Scope(EditPlanBlobName, request.Subject), staged, ct).ConfigureAwait(false);
        if (blob is null)
        {
            return Hold(request, EditPlanStep, NdaIntakeCodes.PlanIntegrity);
        }

        _logger.LogInformation(
            "Intake run {RunId}: edit plan staged ({EditCount} edits, {PrecheckRefused} refused by the pre-check, {Notes} by-hand notes, {Unplaceable} unplaceable findings)",
            request.RunId, plan.EditCount, plan.RefusedEdits.Count, staged.Notes!.Count, plan.UnplaceableFindings.Count);
        return IntakeHarnessStepOutcome.Completed(new IntakeHarnessResultReference { Kind = EditPlanKind, Reference = blob });
    }

    /// <summary>
    /// Writes a plan blob content-addressed (its name carries the SHA-256 of its exact bytes) and returns the name; null when a blob already
    /// at that name is not these bytes (a write that lost a race leaves the same bytes; anything else was planted there).
    /// </summary>
    private async Task<string?> StagePlanBlobAsync<T>(Guid runId, string name, T content, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(content, Json);
        var sha = Sha256Hex(bytes);
        var blob = PlanBlob(runId, name, sha);
        if (!await _staging.CreateIfAbsentAsync(blob, BinaryData.FromBytes(bytes), IntakeEngineStaging.JsonContentType, ct).ConfigureAwait(false)
            && await _staging.ReadInputAsync(runId, blob, ct).ConfigureAwait(false) is var existing
            && (existing is null || Sha256Hex(existing.ToArray()) != sha))
        {
            return null;
        }

        return blob;
    }

    /// <summary>
    /// The by-hand notes for refused edits that are not in the plan the engine runs: one per edit whose kept content names a <c>para</c> of
    /// the closed <c>para_key</c> list (exact, ordinal). The engine anchors it by the same exact match; an edit with no content or a
    /// <c>para</c> outside the list gets the manual row only. Note text is the edit's own comment, else a fixed line; it goes to the staged
    /// plan blob and the engine only.
    /// </summary>
    internal static IReadOnlyList<NdaNote> NotesFor(IEnumerable<AgreementRefusedEdit> refused, IReadOnlySet<string> paraKeys) =>
        refused
            .Where(r => r.Content is { } content && paraKeys.Contains(content.Para))
            .Select(r => new NdaNote(r.Content!.Para, NoteComment(r.Content.EditJson), string.IsNullOrEmpty(r.TopicId) ? null : r.TopicId))
            .ToList();

    private static string NoteComment(string editJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(editJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("comment", out var comment) && comment.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(comment.GetString()))
            {
                return comment.GetString()!;
            }
        }
        catch (JsonException)
        {
            // Falls back to the fixed line below.
        }

        return DefaultNoteComment;
    }

    internal const string DefaultNoteComment = "A change the review asked for in this paragraph could not be placed automatically.";

    /// <summary>The closed <c>para_key</c> list of the engine's segmentation (non-null keys only).</summary>
    internal static IReadOnlySet<string> ParaKeys(BinaryData clauses)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(clauses);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("sections", out var sections) && sections.ValueKind == JsonValueKind.Array)
            {
                foreach (var section in sections.EnumerateArray())
                {
                    if (section.ValueKind == JsonValueKind.Object && section.TryGetProperty("para_key", out var key)
                        && key.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(key.GetString()))
                    {
                        keys.Add(key.GetString()!);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // No keys: every refused edit gets the manual row only.
        }

        return keys;
    }

    /// <summary>
    /// The bytes the engine runs: the plan, plus its <c>notes</c> when there are any (the engine job always runs skip mode with
    /// <c>--comment-refused</c>, which accepts them). With no notes the plan is sent exactly as written.
    /// </summary>
    internal static string EnginePlanJson(string planJson, IReadOnlyList<NdaNote>? notes)
    {
        if (notes is not { Count: > 0 })
        {
            return planJson;
        }

        var root = JsonNode.Parse(planJson)!.AsObject();
        var array = new JsonArray();
        foreach (var note in notes)
        {
            var item = new JsonObject { ["para"] = note.Para, ["comment"] = note.Comment };
            if (!string.IsNullOrEmpty(note.Topic))
            {
                item["topic"] = note.Topic;
            }

            array.Add(item);
        }

        root["notes"] = array;
        return root.ToJsonString(PlanWrite);
    }

    private static readonly JsonSerializerOptions PlanWrite = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ── redline ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<IntakeHarnessStepOutcome> RedlineAsync(
        IntakeHarnessRequest request, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        var (target, _, targetCode) = await ReadTargetAsync(request, completedSteps, ct).ConfigureAwait(false);
        if (target is null)
        {
            return Hold(request, IntakeEngineOperations.Redline, targetCode!);
        }

        var (plan, planCode) = await ReadEditPlanAsync(request.RunId, request.Subject, completedSteps, ct).ConfigureAwait(false);
        if (plan is null)
        {
            return Hold(request, IntakeEngineOperations.Redline, planCode!);
        }

        var planBytes = Encoding.UTF8.GetBytes(EnginePlanJson(plan.PlanJson, plan.Notes));
        return await _dispatcher.DispatchAsync(new IntakeEngineDispatchRequest
        {
            RunId = request.RunId,
            Operation = IntakeEngineOperations.Redline,
            DispatchAttempt = request.DispatchAttempt,
            Subject = request.Subject,
            CorrelationId = request.CorrelationId,
            OpenSource = t => OpenDraftAsync(target, t),
            OpenPlan = _ => Task.FromResult<Stream>(new MemoryStream(planBytes, writable: false)),
        }, ct).ConfigureAwait(false);
    }

    // ── repair-plan (task 015b) ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The one AI rewrite of every refused edit (owner rule 2026-11-26, "A, with B as backup"): the edits the first-pass engine refused and
    /// the ones the pre-check refused go to ONE <see cref="IAgreementAi.ReplanRefusedEditsAsync"/> call, in one index space (an engine
    /// refusal keeps its plan index; the j-th pre-check refusal is N1 + j, N1 = the first plan's edit count). The result is stored and never
    /// computed again (a stored step never runs again; the orchestrator skips it on a resume or a redelivery): a content-addressed repair
    /// plan blob (the merged plan, the notes for the edits still refused, the still-refused list by code and topic) whose hash is the
    /// recorded reference, or a token: <see cref="NdaRepairTokens.None"/> (nothing refused: no AI call), <see cref="NdaRepairTokens.NoRewrite"/>
    /// (no rewrite passed the pre-check: no repair pass), <c>repair_skipped:{code}</c> (an AI answer a retry cannot change, an answer that
    /// does not meet its contract (<c>output_invalid</c>), or a transient fault on the LAST delivery (<c>completion_failed</c>): the
    /// first-pass outputs stand). A transient AI fault before the last delivery throws, so the delivery retries as any step does.
    /// Refused edits never hold the run.
    /// </summary>
    private async Task<IntakeHarnessStepOutcome> RepairPlanAsync(
        IntakeHarnessRequest request, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        var (plan, planCode) = await ReadEditPlanAsync(request.RunId, request.Subject, completedSteps, ct).ConfigureAwait(false);
        if (plan is null)
        {
            return Hold(request, RepairPlanStep, planCode!);
        }

        var redline = EngineDispatch(request.RunId, completedSteps, IntakeEngineOperations.Redline, IntakeEngineResultKinds.RedlinePassed);
        if (redline is null)
        {
            return Hold(request, RepairPlanStep, IntakeRunCodes.HarnessContract);
        }

        var engineRefused = ReadRefusedReport(await _staging.ReadOutputAsync(redline.Value, RefusedReportFile, ct).ConfigureAwait(false), plan);
        if (engineRefused is null)
        {
            return Hold(request, RepairPlanStep, IntakeEngineCodes.ContractError);
        }

        var refused = RefusedForRewrite(plan, engineRefused);
        if (refused.Count == 0)
        {
            return RepairToken(request, NdaRepairTokens.None);
        }

        var segment = EngineDispatch(request.RunId, completedSteps, IntakeEngineOperations.Segment, IntakeEngineResultKinds.Segment);
        var clauses = segment is null ? null : await _staging.ReadOutputAsync(segment.Value, ClausesFile, ct).ConfigureAwait(false);
        if (clauses is null)
        {
            return Hold(request, RepairPlanStep, IntakeEngineCodes.ContractError);
        }

        AgreementReplanResult result;
        try
        {
            result = await _ai.ReplanRefusedEditsAsync(new AgreementReplanRequest
            {
                SegmentationJson = clauses.ToString(),
                KeptPlanJson = WithoutEdits(plan.PlanJson, engineRefused.Keys),
                RefusedEdits = refused,
                SubjectId = request.RunId,
            }, ct).ConfigureAwait(false);
        }
        catch (Sprk.Bff.Api.Configuration.FeatureDisabledException)
        {
            return RepairToken(request, NdaRepairTokens.Skipped(NdaRepairTokens.Disabled));
        }
        catch (AgreementAiException ai) when (ai.ReasonCode is AgreementAiException.BindingMissing or AgreementAiException.PlanInvalid)
        {
            return RepairToken(request, NdaRepairTokens.Skipped(ai.ReasonCode));
        }
        catch (ArgumentException)
        {
            // The facade refused the request before any model call (a harness bug); a retry would refuse it again. The message is not
            // logged (it names an edit index and a code only, but nothing here needs it).
            return RepairToken(request, NdaRepairTokens.Skipped(NdaRepairTokens.RequestInvalid));
        }
        catch (AgreementAiException ai) when (ai.ReasonCode == AgreementAiException.OutputInvalid)
        {
            // The model ANSWERED, and the answer does not meet its contract: a retry is another call that is never made (one rewrite per
            // run), and the first-pass outputs are valid as they are.
            return RepairToken(request, NdaRepairTokens.Skipped(NdaRepairTokens.OutputInvalid));
        }
        catch (AgreementAiException ai) when (ai.ReasonCode == AgreementAiException.CompletionFailed && request.IsFinalDelivery)
        {
            // No answer. Until the last delivery the fault is thrown and the step retried (below: it propagates); the last delivery has no
            // retry left, and a fault in an optional repair must not hold the run (owner rule 2026-12-01).
            return RepairToken(request, NdaRepairTokens.Skipped(NdaRepairTokens.CompletionFailed));
        }

        if (result.Replacements.Count == 0)
        {
            return RepairToken(request, NdaRepairTokens.NoRewrite);
        }

        if (!ReplanResultHoldsUp(result, refused, PlanEditTopics(plan).Count - engineRefused.Count))
        {
            return RepairToken(request, NdaRepairTokens.Skipped(NdaRepairTokens.ResultInvalid));
        }

        var repair = new NdaRepairPlan(
            1,
            result.PlanJson,
            NotesFor(result.StillRefused, ParaKeys(clauses)),
            result.StillRefused.Select(r => new NdaPrecheckRefusal(r.Index, r.Code, r.TopicId)).OrderBy(r => r.Index).ToList(),
            result.Replacements.Select(r => r.RefusedIndex).Order().ToList());
        var blob = await StagePlanBlobAsync(request.RunId, IntakeSubjectKeys.Scope(RepairPlanBlobName, request.Subject), repair, ct).ConfigureAwait(false);
        if (blob is null)
        {
            return Hold(request, RepairPlanStep, NdaIntakeCodes.PlanIntegrity);
        }

        _logger.LogInformation(
            "Intake run {RunId}: repair plan staged ({Refused} refused edits, {Rewritten} rewritten, {StillRefused} still refused, {Notes} by-hand notes)",
            request.RunId, refused.Count, repair.Replaced.Count, repair.StillRefused.Count, repair.Notes.Count);
        return IntakeHarnessStepOutcome.Completed(new IntakeHarnessResultReference { Kind = RepairPlanKind, Reference = blob });
    }

    private IntakeHarnessStepOutcome RepairToken(IntakeHarnessRequest request, string token)
    {
        _logger.LogInformation("Intake run {RunId}: no repair plan ({Token})", request.RunId, token);
        return IntakeHarnessStepOutcome.Completed(new IntakeHarnessResultReference { Kind = RepairPlanKind, Reference = token });
    }

    /// <summary>
    /// The refused edits handed to the one rewrite, in one index space: every edit the first-pass engine refused (its plan index; content
    /// from the plan edit), then every pre-check refusal (N1 + its position; content from the blob when the facade kept it).
    /// </summary>
    internal static IReadOnlyList<AgreementRefusedEdit> RefusedForRewrite(NdaEditPlan plan, IReadOnlyDictionary<int, string> engineRefused)
    {
        var list = new List<AgreementRefusedEdit>();
        using (var doc = JsonDocument.Parse(plan.PlanJson))
        {
            var edits = doc.RootElement.GetProperty("edits");
            foreach (var (index, code) in engineRefused.OrderBy(r => r.Key))
            {
                var edit = edits[index];
                AgreementEditContent? content;
                try
                {
                    content = AgreementEditContent.FromPlanEdit(edit);
                }
                catch (ArgumentException)
                {
                    content = null;
                }

                var topic = edit.TryGetProperty("topic", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty;
                list.Add(new AgreementRefusedEdit(index, code, topic) { Content = content });
            }
        }

        var first = PlanEditTopics(plan).Count;
        var contents = (plan.PrecheckContent ?? []).GroupBy(c => c.Index).ToDictionary(g => g.Key, g => g.First());
        for (var j = 0; j < plan.PrecheckRefused.Count; j++)
        {
            var r = plan.PrecheckRefused[j];
            list.Add(new AgreementRefusedEdit(first + j, r.Code, r.TopicId ?? string.Empty)
            {
                Content = contents.TryGetValue(r.Index, out var c) ? new AgreementEditContent(c.Para, c.EditJson) : null,
            });
        }

        return list;
    }

    /// <summary>The plan with the edits at <paramref name="indexes"/> removed (the kept plan the rewrite is checked against).</summary>
    internal static string WithoutEdits(string planJson, IEnumerable<int> indexes)
    {
        var drop = indexes.ToHashSet();
        if (drop.Count == 0)
        {
            return planJson;
        }

        var root = JsonNode.Parse(planJson)!.AsObject();
        var edits = root["edits"]!.AsArray();
        var kept = new JsonArray();
        for (var i = 0; i < edits.Count; i++)
        {
            if (!drop.Contains(i))
            {
                kept.Add(edits[i]?.DeepClone());
            }
        }

        root["edits"] = kept;
        return root.ToJsonString(PlanWrite);
    }

    /// <summary>
    /// The facade's answer is used only when it is the shape its contract states: every refused index answered exactly once (rewritten or
    /// still refused), and the merged plan holds the kept edits plus one edit per rewrite.
    /// </summary>
    private static bool ReplanResultHoldsUp(AgreementReplanResult result, IReadOnlyList<AgreementRefusedEdit> refused, int kept)
    {
        var asked = refused.Select(r => r.Index).ToHashSet();
        var answered = result.Replacements.Select(r => r.RefusedIndex).Concat(result.StillRefused.Select(r => r.Index)).ToList();
        if (answered.Count != asked.Count || !answered.ToHashSet().SetEquals(asked))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(result.PlanJson);
            return doc.RootElement.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array
                && edits.GetArrayLength() == kept + result.Replacements.Count && result.EditCount == edits.GetArrayLength();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // ── redline.repair (task 015b) ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The one repair pass: when the stored repair plan is a blob (at least one rewrite passed the pre-check), ONE <c>redline</c> dispatch of
    /// the merged plan plus its notes on the ORIGINAL draft (the BFF-recorded source, never a previous output), under the attempt the
    /// orchestrator reserved for this step (the operation's highest + 1). When the repair plan is a token, the step completes without a
    /// dispatch. A stored step never runs again and a dispatched one is waited on, so a redelivery or a resume never dispatches twice.
    /// </summary>
    private async Task<IntakeHarnessStepOutcome> RepairRedlineAsync(
        IntakeHarnessRequest request, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        var (repair, token, code) = await ReadRepairPlanAsync(request.RunId, request.Subject, completedSteps, ct).ConfigureAwait(false);
        if (code is not null)
        {
            return Hold(request, RepairStep, code);
        }

        if (repair is null)
        {
            return IntakeHarnessStepOutcome.Completed(new IntakeHarnessResultReference { Kind = RepairNotNeededKind, Reference = token! });
        }

        var (target, _, targetCode) = await ReadTargetAsync(request, completedSteps, ct).ConfigureAwait(false);
        if (target is null)
        {
            return Hold(request, RepairStep, targetCode!);
        }

        var planBytes = Encoding.UTF8.GetBytes(EnginePlanJson(repair.PlanJson, repair.Notes));
        return await _dispatcher.DispatchAsync(new IntakeEngineDispatchRequest
        {
            RunId = request.RunId,
            Operation = IntakeEngineOperations.Redline,
            DispatchAttempt = request.DispatchAttempt,
            Subject = request.Subject,
            CorrelationId = request.CorrelationId,
            OpenSource = t => OpenDraftAsync(target, t),
            OpenPlan = _ => Task.FromResult<Stream>(new MemoryStream(planBytes, writable: false)),
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The stored repair plan: a token (no repair pass; <c>Plan</c> null), or this run's content-addressed repair plan blob whose bytes hash
    /// to the recorded SHA-256. Anything else is a contract break or <see cref="NdaIntakeCodes.PlanIntegrity"/>.
    /// </summary>
    private async Task<(NdaRepairPlan? Plan, string? Token, string? Code)> ReadRepairPlanAsync(
        Guid runId, int subject, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        if (!completedSteps.TryGetValue(RepairPlanStep, out var stored) || stored.Kind != RepairPlanKind)
        {
            return (null, null, IntakeRunCodes.HarnessContract);
        }

        if (NdaRepairTokens.IsToken(stored.Reference))
        {
            return (null, stored.Reference, null);
        }

        if (RecordedPlanHash(runId, IntakeSubjectKeys.Scope(RepairPlanBlobName, subject), stored.Reference) is not { } sha)
        {
            return (null, null, IntakeRunCodes.HarnessContract);
        }

        var bytes = await _staging.ReadInputAsync(runId, stored.Reference, ct).ConfigureAwait(false);
        if (bytes is null || Sha256Hex(bytes.ToArray()) != sha)
        {
            return (null, null, NdaIntakeCodes.PlanIntegrity);
        }

        var plan = Deserialize<NdaRepairPlan>(bytes);
        return plan is { Version: 1, Notes: not null, StillRefused: not null, Replaced: not null } && !string.IsNullOrWhiteSpace(plan.PlanJson)
            ? (plan, null, null)
            : (null, null, NdaIntakeCodes.PlanIntegrity);
    }

    /// <summary>
    /// The run's final state, the one both <c>outputs</c> and Persist read: the outputs of the repair pass when it ran (and the merged plan
    /// and notes it was sent), else the first pass's; and the edits outside that final plan (pre-check refusals, and refused edits with no
    /// accepted rewrite), in rewrite-index order, by code and topic.
    /// </summary>
    private async Task<(NdaFinalState? Final, string? Code)> ReadFinalStateAsync(
        Guid runId, int subject, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        var (plan, planCode) = await ReadEditPlanAsync(runId, subject, completedSteps, ct).ConfigureAwait(false);
        if (plan is null)
        {
            return (null, planCode);
        }

        var (repair, token, repairCode) = await ReadRepairPlanAsync(runId, subject, completedSteps, ct).ConfigureAwait(false);
        if (repairCode is not null)
        {
            return (null, repairCode);
        }

        if (!completedSteps.TryGetValue(RepairStep, out var pass))
        {
            return (null, IntakeRunCodes.HarnessContract);
        }

        var first = EngineDispatch(runId, completedSteps, IntakeEngineOperations.Redline, IntakeEngineResultKinds.RedlinePassed);
        if (repair is null)
        {
            // No repair pass: the step must say so with the same token, and the first pass's outputs are final.
            return pass.Kind == RepairNotNeededKind && pass.Reference == token && first is not null
                ? (FirstPassFinal(plan, first.Value, token!), null)
                : (null, IntakeRunCodes.HarnessContract);
        }

        if (pass.Kind == IntakeEngineResultKinds.RepairSkipped)
        {
            // The repair pass ended without a passed check (a failed check, a plan that does not fit, a timeout, a broken contract):
            // the engine plumbing stored the closed skip token, and the first pass's outputs stand.
            return IntakeEngineRepairSkips.IsToken(pass.Reference) && first is not null
                ? (FirstPassFinal(plan, first.Value, pass.Reference), null)
                : (null, IntakeRunCodes.HarnessContract);
        }

        var repaired = EngineDispatch(runId, completedSteps, RepairStep, IntakeEngineResultKinds.RedlinePassed, IntakeEngineOperations.Redline);
        if (repaired is null)
        {
            return (null, IntakeRunCodes.HarnessContract);
        }

        // The outputs step may have found the repair pass's outputs unusable and stored the first pass's prefix instead
        // (VerifyOutputsAsync): then the first pass is final, for the outputs step's checks and for Persist alike.
        if (first is not null && completedSteps.TryGetValue(OutputsStep, out var verified) && verified.Kind == OutputsKind
            && verified.Reference == first.Value.OutPrefix && verified.Reference != repaired.Value.OutPrefix)
        {
            return (FirstPassFinal(plan, first.Value, NdaRepairTokens.Skipped(NdaRepairTokens.OutputInvalid)), null);
        }

        return (new NdaFinalState(plan, repair.PlanJson, repair.Notes.Count, repaired.Value, NdaFinalState.RepairPass, repair.StillRefused), null);
    }

    /// <summary>The first pass as the final state: its plan and notes, its outputs, the refusals of the pre-check, and why no repair stands.</summary>
    private static NdaFinalState FirstPassFinal(NdaEditPlan plan, IntakeEngineDispatchId first, string repair) =>
        new(plan, plan.PlanJson, plan.Notes?.Count ?? 0, first, repair, plan.PrecheckRefused);

    // ── outputs ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<IntakeHarnessStepOutcome> VerifyOutputsAsync(
        IntakeHarnessRequest request, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        // Task 015b: the final pass's outputs (the repair pass when it ran, else the first), checked against the plan that pass was sent.
        var (final, finalCode) = await ReadFinalStateAsync(request.RunId, request.Subject, completedSteps, ct).ConfigureAwait(false);
        if (final is null)
        {
            return Hold(request, OutputsStep, finalCode!);
        }

        var unusable = await CheckPassOutputsAsync(final, ct).ConfigureAwait(false);
        if (unusable is not null && final.Repair == NdaFinalState.RepairPass
            && await ReadFirstPassFinalAsync(request.RunId, request.Subject, completedSteps, ct).ConfigureAwait(false) is { } first)
        {
            // The repair pass's outputs do not hold up as untrusted input (task 015b): never accepted, and no hold. The first pass's outputs
            // (checked when they were recorded, and checked again here) stand; the stored `outputs` reference says so for Persist.
            _logger.LogWarning(
                "Intake run {RunId}: the repair pass's outputs are not usable ({Code}); the first pass's outputs stand", request.RunId, unusable);
            final = first;
            unusable = await CheckPassOutputsAsync(final, ct).ConfigureAwait(false);
        }

        if (unusable is not null)
        {
            return Hold(request, OutputsStep, unusable);
        }

        var redline = final.Outputs;

        // Persist cannot hold, so everything it would refuse is checked here, before anything is filed: the draft, the container
        // (decided again: it may have changed since the target step), the owners, and the rows already at the run's ids.
        var (target, source, targetCode) = await ReadTargetAsync(request, completedSteps, ct).ConfigureAwait(false);
        if (target is null)
        {
            return Hold(request, OutputsStep, targetCode!);
        }

        var (driveId, _, refusal) = await DecideOutputDriveAsync(request, source!, ct).ConfigureAwait(false);
        if (driveId is null || !string.Equals(driveId, target.OutputDriveId, StringComparison.Ordinal))
        {
            return Hold(request, OutputsStep, refusal ?? NdaIntakeCodes.OutputContainerRefused);
        }

        // The rows are resolved in the same shape Persist creates them (the documents: the request, and the draft secure-if-any; the
        // analysis: the request and the draft).
        var questions = new[]
        {
            (Entity: IntakeRunStore.DocumentEntity, Context: OutputDocumentOwnership(request, target)),
            (Entity: AnalysisEntity, Context: AnalysisOwnership(request, target)),
        };
        foreach (var (entity, context) in questions)
        {
            var owner = await _ownership.ResolveOwnerAsync(context, ct).ConfigureAwait(false);
            if (!owner.IsOwned)
            {
                _logger.LogWarning(
                    "Intake run {RunId}: no owner resolves for the {Entity} ({ReasonCode})", request.RunId, entity, owner.RefusalCode);
                return Hold(request, OutputsStep, NdaIntakeCodes.OwnerUnresolved);
            }
        }

        if (await FirstForeignRowAsync(request, target, ct).ConfigureAwait(false) is { } foreign)
        {
            _logger.LogWarning(
                "Intake run {RunId}: a {Entity} already at one of the run's ids was not written by this run; nothing is filed",
                request.RunId, foreign);
            return Hold(request, OutputsStep, NdaIntakeCodes.ExistingRecordRefused);
        }

        return IntakeHarnessStepOutcome.Completed(new IntakeHarnessResultReference { Kind = OutputsKind, Reference = redline.OutPrefix });
    }

    /// <summary>
    /// What the pass of <paramref name="final"/> left, checked as untrusted input: the check report must show a pass (the completion stored
    /// a result only for a passed check (task 014); the report is read back so a pass rests on the report the outputs came with, not on one
    /// field of the engine's message), the refused-edit report must be the one the engine wrote for the plan it was sent, and the three
    /// files must exist. Null when they do; else the closed code.
    /// </summary>
    private async Task<string?> CheckPassOutputsAsync(NdaFinalState final, CancellationToken ct)
    {
        var redline = final.Outputs;
        if (!ChecksPassed(await _staging.ReadOutputAsync(redline, CheckReportFile, ct).ConfigureAwait(false)))
        {
            return IntakeEngineCodes.CheckFailed;
        }

        if (ReadRefusedReport(await _staging.ReadOutputAsync(redline, RefusedReportFile, ct).ConfigureAwait(false), final.EditCount, final.NoteCount) is null)
        {
            return IntakeEngineCodes.ContractError;
        }

        foreach (var (_, file, _) in Outputs)
        {
            if (!await _staging.ExistsAsync(redline.Output(file), ct).ConfigureAwait(false))
            {
                return IntakeEngineCodes.ContractError;
            }
        }

        return null;
    }

    /// <summary>The first pass as the final state (its outputs are the ones the <c>redline</c> step recorded), or null when that is not recorded.</summary>
    private async Task<NdaFinalState?> ReadFirstPassFinalAsync(
        Guid runId, int subject, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        var (plan, _) = await ReadEditPlanAsync(runId, subject, completedSteps, ct).ConfigureAwait(false);
        var first = EngineDispatch(runId, completedSteps, IntakeEngineOperations.Redline, IntakeEngineResultKinds.RedlinePassed);
        return plan is null || first is null ? null : FirstPassFinal(plan, first.Value, NdaRepairTokens.Skipped(NdaRepairTokens.OutputInvalid));
    }

    /// <summary>The table of the first row at one of the run's deterministic ids whose provenance does not hold, or null.</summary>
    private async Task<string?> FirstForeignRowAsync(IntakeHarnessRequest request, NdaTarget target, CancellationToken ct)
    {
        foreach (var (role, _, _) in Outputs)
        {
            var row = await RetrieveOrNullAsync(
                IntakeRunStore.DocumentEntity, OutputDocumentIdFor(request.RunId, role, request.Subject), DocumentProvenanceColumns, ct).ConfigureAwait(false);
            if (row is not null && !await IsOurDocumentAsync(row, request, target, role, ct).ConfigureAwait(false))
            {
                return IntakeRunStore.DocumentEntity;
            }
        }

        var analysisId = DeterministicId(request.RunId, IntakeSubjectKeys.Scope("analysis", request.Subject));
        var analysis = await RetrieveOrNullAsync(AnalysisEntity, analysisId, AnalysisProvenanceColumns, ct).ConfigureAwait(false);
        if (analysis is not null && !await IsOurAnalysisAsync(analysis, request, target, ct).ConfigureAwait(false))
        {
            return AnalysisEntity;
        }

        var clauseTable = await RetrieveOrNullAsync(
            AnalysisOutputEntity, DeterministicId(request.RunId, IntakeSubjectKeys.Scope("clause-table", request.Subject)), ClauseTableProvenanceColumns, ct).ConfigureAwait(false);
        return clauseTable is not null && !await IsOurClauseTableAsync(clauseTable, analysisId, ct).ConfigureAwait(false)
            ? AnalysisOutputEntity
            : null;
    }

    /// <summary>True only when the check report is a JSON object whose <c>ok</c> is true and every one of its (one or more) checks is ok.</summary>
    internal static bool ChecksPassed(BinaryData? report)
    {
        if (report is null)
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(report);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True
                && root.TryGetProperty("checks", out var checks) && checks.ValueKind == JsonValueKind.Array && checks.GetArrayLength() > 0
                && checks.EnumerateArray().All(c => c.ValueKind == JsonValueKind.Object
                    && c.TryGetProperty("ok", out var each) && each.ValueKind == JsonValueKind.True);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The engine's refused edits for the first-pass plan (its edits and its notes); see the overload.</summary>
    internal static IReadOnlyDictionary<int, string>? ReadRefusedReport(BinaryData? report, NdaEditPlan plan) =>
        ReadRefusedReport(report, PlanEditTopics(plan.PlanJson).Count, plan.Notes?.Count ?? 0);

    /// <summary>
    /// The engine's refused edits ({plan index → code}), or null when the report is not one <c>ooxml_redline.py</c> wrote for the plan sent
    /// (the engine's own <c>read_refusals</c> / <c>read_note_refusals</c> rules: engine and version, totals against the plan, each index in
    /// range and listed once, each code in the closed set, applied = total − refused; <c>notes_total</c> equal to the notes sent and every
    /// <c>notes_refused</c> entry a note index in range, listed once, with a no-paragraph code). The engine job always runs with
    /// <c>--comment-refused</c>, so a report without the note keys is not one it wrote.
    /// </summary>
    internal static IReadOnlyDictionary<int, string>? ReadRefusedReport(BinaryData? report, int total, int notes)
    {
        if (report is null)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(report);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !NoteRefusalsHoldUp(root, notes))
            {
                return null;
            }

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("engine", out var engine) || engine.ValueKind != JsonValueKind.String || engine.GetString() != "ooxml_redline"
                || !TryInt(root, "report_version", out var version) || version != 1
                || !TryInt(root, "edits_total", out var editsTotal) || editsTotal != total
                || !TryInt(root, "edits_applied", out var applied)
                || !root.TryGetProperty("refused", out var refused) || refused.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("bookmarks_refused", out var bookmarks) || bookmarks.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var result = new SortedDictionary<int, string>();
            foreach (var item in refused.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !TryInt(item, "edit", out var edit)
                    || !item.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String
                    || edit < 0 || edit >= total || result.ContainsKey(edit) || !EngineRefusalCodes.Contains(code.GetString()!))
                {
                    return null;
                }

                result[edit] = code.GetString()!;
            }

            return applied == total - result.Count ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The engine's codes for a note it could not anchor (<c>ooxml_redline.py</c>: a note's <c>para</c> found no or several paragraphs).</summary>
    private static readonly IReadOnlySet<string> NoteRefusalCodes = new HashSet<string>(StringComparer.Ordinal) { "para_not_found", "para_not_unique" };

    private static bool NoteRefusalsHoldUp(JsonElement root, int notes)
    {
        if (!TryInt(root, "notes_total", out var total) || total != notes
            || !root.TryGetProperty("notes_refused", out var refused) || refused.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var seen = new HashSet<int>();
        foreach (var item in refused.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !TryInt(item, "note", out var note) || note < 0 || note >= notes || !seen.Add(note)
                || !item.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String || !NoteRefusalCodes.Contains(code.GetString()!))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryInt(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value);
    }

    // ── persist ─────────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<IntakeHarnessPersistResult> PersistAsync(
        IntakeHarnessRequest request,
        IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(completedSteps);
        var ct = cancellationToken;

        // Every input was checked by a step that could hold; a miss here is a harness bug or a change since the outputs step, so it
        // throws (retried, then held).
        var (target, source, targetCode) = await ReadTargetAsync(request, completedSteps, ct).ConfigureAwait(false);
        if (target is null)
        {
            throw new InvalidOperationException($"Intake run {request.RunId}: the NDA target does not hold up ({targetCode}).");
        }

        var (final, finalCode) = await ReadFinalStateAsync(request.RunId, request.Subject, completedSteps, ct).ConfigureAwait(false);
        if (final is null)
        {
            throw new InvalidOperationException($"Intake run {request.RunId}: the NDA edit plan does not hold up ({finalCode}).");
        }

        var plan = final.FirstPlan;
        var outputs = EngineDispatch(request.RunId, completedSteps, OutputsStep, OutputsKind, IntakeEngineOperations.Redline)
            ?? throw new InvalidOperationException($"Intake run {request.RunId}: the verified NDA outputs are not stored.");
        if (outputs != final.Outputs)
        {
            throw new InvalidOperationException($"Intake run {request.RunId}: the verified NDA outputs are not the final pass's.");
        }

        var engineRefused = ReadRefusedReport(await _staging.ReadOutputAsync(outputs, RefusedReportFile, ct).ConfigureAwait(false), final.EditCount, final.NoteCount)
            ?? throw new InvalidOperationException($"Intake run {request.RunId}: the refused-edit report no longer matches the plan.");

        // The container is decided again here, as it is filed: it must still be the one the target step recorded.
        var (driveId, _, refusal) = await DecideOutputDriveAsync(request, source!, ct).ConfigureAwait(false);
        if (driveId is null || !string.Equals(driveId, target.OutputDriveId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Intake run {request.RunId}: the output container no longer holds ({refusal ?? "changed"}).");
        }

        var stamp = plan.Stamp;
        var owner = await _ownership.ResolveOwnerAsync(OutputDocumentOwnership(request, target), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
        {
            throw new RecordOwnerUnresolvedException(IntakeRunStore.DocumentEntity, owner);
        }

        var documentIds = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var output in Outputs)
        {
            documentIds[output.Role] = await FileOutputAsync(request, target, source!, outputs, output, stamp, owner, ct).ConfigureAwait(false);
        }

        // Task 015b: one index space for the final state. An edit of the final plan keeps its index there (the engine's refusals of the final
        // pass); an edit outside it (refused by the pre-check, or with no accepted rewrite) is numbered after them: Nf + i.
        var topics = PlanEditTopics(final.FinalPlanJson);
        var outside = OutsideRows(final, topics.Count);
        var refusedEdits = engineRefused.OrderBy(r => r.Key)
            .Select(r => new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, r.Key, r.Value, topics[r.Key]))
            .Concat(outside.Select(r => new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, r.Index, r.Code, r.TopicId ?? string.Empty)))
            .ToList();

        var (analysisId, clauseTableId) = await RecordAnalysisAsync(request, target, plan, topics, engineRefused, outside, final.Repair, documentIds, ct)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "Intake run {RunId}: NDA outputs filed ({Documents} documents, analysis {AnalysisId}); {Applied} of {Planned} edits applied, {Refused} left to make by hand",
            request.RunId, documentIds.Count, analysisId, topics.Count - engineRefused.Count, topics.Count, refusedEdits.Count);

        return new IntakeHarnessPersistResult
        {
            DocumentIdsByRole = documentIds,
            ResultIdsByKind = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase)
            {
                [AnalysisKind] = analysisId,
                [ClauseTableKind] = clauseTableId,
            },
            OutputDocumentId = documentIds[RedlineRole],
            ApprovalRequired = true,
            ReturnPayload = new IntakeHarnessReturnPayload { DocumentRoles = ReturnRoles },
            SourceStandard = stamp,
            RefusedEdits = refusedEdits,
        };
    }

    /// <summary>
    /// One output: looked up by its deterministic id. When absent, uploaded (replace, at the run-and-role path) and created through
    /// the canonical writer with everything that decides access in the create, Restricted until return included; then the file
    /// metadata, unless the row already has it. A row found at the id is used only when its provenance holds; otherwise this throws.
    /// </summary>
    private async Task<Guid> FileOutputAsync(
        IntakeHarnessRequest request,
        NdaTarget target,
        IntakeSourceFile source,
        IntakeEngineDispatchId outputs,
        (string Role, string File, string Label) output,
        string stamp,
        RecordOwnerResolution owner,
        CancellationToken ct)
    {
        var documentId = OutputDocumentIdFor(request.RunId, output.Role, request.Subject);
        var fileName = SpeUploadPath.SanitizeFileName($"{Path.GetFileNameWithoutExtension(source.FileName)} - {output.Label}.docx");
        var existing = await RetrieveOrNullAsync(IntakeRunStore.DocumentEntity, documentId, DocumentProvenanceColumns, ct).ConfigureAwait(false);
        if (existing is not null && !await IsOurDocumentAsync(existing, request, target, output.Role, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"Intake run {request.RunId}: the document at the {output.Role} id was not written by this run; it is not adopted.");
        }

        long? size = null;
        if (existing is null)
        {
            var bytes = await _staging.ReadOutputAsync(outputs, output.File, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Intake run {request.RunId}: the engine output for role {output.Role} is missing.");
            size = bytes.ToMemory().Length;

            // A flat path keyed by the run and the role only (no file name reaches the path or the logs): a redelivery replaces the
            // same item, never adds a second one. The display name is written to the row alone.
            var uploadPath = SpeUploadPath.SanitizeFileName(UploadName(request.RunId, output.Role, request.Subject));
            FileHandleDto handle;
            using (var stream = bytes.ToStream())
            {
                handle = await _spe.UploadSmallAsync(target.OutputDriveId, uploadPath, stream, ConflictBehavior.Replace, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"Intake run {request.RunId}: the upload for role {output.Role} returned no item.");
            }

            var create = new CreateDocumentRequest
            {
                Id = documentId,
                Name = fileName,
                ContainerId = target.OutputDriveId,
                OwningTeamId = owner.OwningTeamId,
                CreatedByPersonId = owner.CreatedByPerson,
                FilePointer = new DocumentFilePointer(target.OutputDriveId, handle.Id, handle.WebUrl),
                RelatedServiceRequestId = request.RequestId,
                SourceStandard = stamp,
            };
            RestrictUntilReturn(create);
            await _documents.CreateDocumentAsync(create, ct).ConfigureAwait(false);
        }
        else if (existing.GetAttributeValue<bool?>(HasFileColumn) == true)
        {
            return documentId;
        }

        if (size is null)
        {
            var bytes = await _staging.ReadOutputAsync(outputs, output.File, ct).ConfigureAwait(false);
            size = bytes?.ToMemory().Length;
        }

        await _documents.UpdateDocumentAsync(documentId.ToString(), new UpdateDocumentRequest
        {
            FileName = fileName,
            FileSize = size,
            MimeType = DocxContentType,
            FileType = "docx",
            HasFile = true,
        }, ct).ConfigureAwait(false);
        return documentId;
    }

    /// <summary>
    /// Outputs are restricted until return: every output is created with its own Access Permission = Restricted and its (not
    /// provisional) own-narrowing record, in the one create, as <c>OfficeDocumentPersistence.ApplyEmailCommunicationOutcome</c> does
    /// for a submission. The external plane hides an own-Restricted document without a read (<c>ExternalDocumentNarrowing</c>,
    /// <c>own_restricted</c>), so the requester's documents list shows no output before approval; the request's owner team (the
    /// approvers) owns them, which Restricted does not narrow. Lifting it for <see cref="ReturnRoles"/> at Return is the door tasks'
    /// (021, 043). Task 021b (uac-r2's release shape, point 1): the record carries the until-return marker
    /// (<see cref="Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowingUntilReturn"/>, whose ONE caller this is), so the
    /// Return release can tell this system hold from a narrowing a person set. Everywhere else it is a plain own Restricted.
    /// </summary>
    internal static void RestrictUntilReturn(CreateDocumentRequest create)
    {
        ArgumentNullException.ThrowIfNull(create);
        const int restricted = InheritedAccessPermission.Restricted;
        create.AccessPermission = restricted;
        create.AccessInheritanceRecord = Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowingUntilReturn(restricted).Serialize();
    }

    /// <summary>
    /// Task 021b: the deterministic id of the output document this harness files for <paramref name="role"/> in run
    /// <paramref name="runId"/> (the id <see cref="FileOutputAsync"/> creates at). The Front Door's Return release accepts a document
    /// only at this id (uac-r2's release shape, point 3). Task 021c-2: per subject, keyed <c>IntakeSubjectKeys.Scope("document:" + role,
    /// subject)</c>, so subject 0 keeps the id of a run with one subject and no two subjects of a run share an id.
    /// </summary>
    internal static Guid OutputDocumentIdFor(Guid runId, string role, int subject = 0) =>
        DeterministicId(runId, IntakeSubjectKeys.Scope("document:" + role, subject));

    /// <summary>
    /// The <c>sprk_analysis</c> (regarding the request, of the submitted draft, stamped) and its clause-table
    /// <c>sprk_analysisoutput</c>, through the canonical analysis writer, each created only when its deterministic id is absent; a row
    /// found there is used only when its provenance holds. The output is owned like its analysis.
    /// </summary>
    private async Task<(Guid AnalysisId, Guid ClauseTableId)> RecordAnalysisAsync(
        IntakeHarnessRequest request,
        NdaTarget target,
        NdaEditPlan plan,
        IReadOnlyList<string> topics,
        IReadOnlyDictionary<int, string> engineRefused,
        IReadOnlyList<NdaPrecheckRefusal> outside,
        string repair,
        IReadOnlyDictionary<string, Guid> documentIds,
        CancellationToken ct)
    {
        var owner = await _ownership.ResolveOwnerAsync(AnalysisOwnership(request, target), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
        {
            throw new RecordOwnerUnresolvedException(AnalysisEntity, owner);
        }

        var analysisId = DeterministicId(request.RunId, IntakeSubjectKeys.Scope("analysis", request.Subject));
        await CreateOnceAsync(
            AnalysisEntity, analysisId, AnalysisProvenanceColumns,
            row => IsOurAnalysisAsync(row, request, target, ct),
            () => _analyses.CreateAnalysisAsync(new AnalysisCreateRequest
            {
                Id = analysisId,
                DocumentId = target.SourceDocumentId,
                RegardingServiceRequestId = request.RequestId,
                Name = $"NDA review - {plan.Stamp}",
                OwningTeamId = owner.OwningTeamId,
                CreatedByPersonId = owner.CreatedByPerson,
                SourceStandard = plan.Stamp,
            }, ct),
            ct).ConfigureAwait(false);

        var clauseTableId = DeterministicId(request.RunId, IntakeSubjectKeys.Scope("clause-table", request.Subject));
        await CreateOnceAsync(
            AnalysisOutputEntity, clauseTableId, ClauseTableProvenanceColumns,
            row => IsOurClauseTableAsync(row, analysisId, ct),
            () => _analyses.CreateAnalysisOutputAsync(new AnalysisOutputEntity
            {
                FixedId = clauseTableId,
                Name = "NDA clause table",
                Value = ClauseTableJson(plan, topics, engineRefused, outside, repair, documentIds),
                AnalysisId = analysisId,
                OwningTeamId = owner.OwningTeamId,
                CreatedByPersonId = owner.CreatedByPerson,
            }, ct),
            ct).ConfigureAwait(false);
        return (analysisId, clauseTableId);
    }

    /// <summary>
    /// The edits outside the final plan, numbered after its <paramref name="finalCount"/> edits (Nf + i, in rewrite-index order): the
    /// unambiguous index the run list, the clause table and the approval item share.
    /// </summary>
    internal static IReadOnlyList<NdaPrecheckRefusal> OutsideRows(NdaFinalState final, int finalCount) =>
        final.Outside.OrderBy(r => r.Index)
            .Select((r, i) => new NdaPrecheckRefusal(finalCount + i, r.Code, r.TopicId))
            .ToList();

    /// <summary>
    /// The clause table as stored: the standard, one row per edit of the plan the final engine pass ran (applied, or "manual" with the
    /// engine's code), the edits outside that plan as "manual" rows (<c>precheckRefused</c>: refused by the pre-check, or refused with no
    /// accepted rewrite; numbered Nf + i), the repair outcome (<c>repair_pass</c> or the repair-plan token) and the unplaceable findings by
    /// topic. Codes, ids and counts only (ADR-015).
    /// </summary>
    internal static string ClauseTableJson(
        NdaEditPlan plan,
        IReadOnlyList<string> topics,
        IReadOnlyDictionary<int, string> engineRefused,
        IReadOnlyList<NdaPrecheckRefusal> outside,
        string repair,
        IReadOnlyDictionary<string, Guid> documentIds) =>
        JsonSerializer.Serialize(new
        {
            schema = ClauseTableSchema,
            standard = new { name = plan.StandardName, version = plan.StandardVersion, stamp = plan.Stamp },
            editsPlanned = topics.Count,
            editsApplied = topics.Count - engineRefused.Count,
            repair,
            rows = topics.Select((topic, index) => new
            {
                edit = index,
                topic,
                status = engineRefused.ContainsKey(index) ? "manual" : "applied",
                code = engineRefused.TryGetValue(index, out var code) ? code : null,
            }),
            precheckRefused = outside.Select(r => new { edit = r.Index, topic = r.TopicId, status = "manual", code = r.Code }),
            unplaceable = plan.Unplaceable.Select(u => new { topic = u.TopicId, section = u.SectionIndex }),
            documents = documentIds,
        }, Json);

    // ── stored results ──────────────────────────────────────────────────────────────────────────────────────────────

    internal const string EditPlanBlobName = "edit-plan";
    internal const string RepairPlanBlobName = "repair-plan";

    /// <summary>The edit plan's staging blob: named by the run and the SHA-256 (lower-case hex) of its exact bytes.</summary>
    internal static string EditPlanBlob(Guid runId, string sha256) => PlanBlob(runId, EditPlanBlobName, sha256);

    /// <summary>
    /// A plan blob (<see cref="EditPlanBlobName"/> or <see cref="RepairPlanBlobName"/>, scoped per subject by the caller with
    /// <c>IntakeSubjectKeys.Scope</c>, task 021c-2): named by the run, the kind and the SHA-256 of its exact bytes.
    /// </summary>
    internal static string PlanBlob(Guid runId, string name, string sha256) => $"{runId:D}/in/nda/{name}-{sha256}.json";

    /// <summary>
    /// The SPE upload name of one output: the run and the role, scoped per subject (task 021c-2; subject 0 unchanged), never the
    /// requester's file name.
    /// </summary>
    internal static string UploadName(Guid runId, string role, int subject = 0) => $"{runId:N}_{IntakeSubjectKeys.Scope(role, subject)}.docx";

    /// <summary>
    /// The stored target, re-checked at every read: its reference must parse, its draft must still be the request's first content
    /// item, and the draft must still be located (pointer verified), a .docx, in the recorded drive. Returns the target and the draft,
    /// or the closed code to hold with.
    /// </summary>
    private async Task<(NdaTarget? Target, IntakeSourceFile? Source, string? Code)> ReadTargetAsync(
        IntakeHarnessRequest request, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        if (!completedSteps.TryGetValue(TargetStep, out var stored) || stored.Kind != TargetKind
            || NdaTarget.TryParse(stored.Reference) is not { } target || DraftIdOf(request) != target.SourceDocumentId)
        {
            return (null, null, IntakeRunCodes.HarnessContract);
        }

        var source = await _content.LocateSourceAsync(target.SourceDocumentId, ct).ConfigureAwait(false);
        if (source is null || source.DocumentId != target.SourceDocumentId)
        {
            return (null, null, NdaIntakeCodes.SourceUnavailable);
        }

        if (!IsDocx(source))
        {
            return (null, null, NdaIntakeCodes.SourceNotDocx);
        }

        return string.Equals(source.DriveId, target.OutputDriveId, StringComparison.Ordinal)
            ? (target, source, null)
            : (null, null, NdaIntakeCodes.OutputContainerRefused);
    }

    /// <summary>
    /// The stored edit plan: the step's reference must be this run's content-addressed plan blob, and the blob's bytes must hash to the
    /// recorded SHA-256. A missing or changed blob is <see cref="NdaIntakeCodes.PlanIntegrity"/>.
    /// </summary>
    private async Task<(NdaEditPlan? Plan, string? Code)> ReadEditPlanAsync(
        Guid runId, int subject, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        if (!completedSteps.TryGetValue(EditPlanStep, out var stored) || stored.Kind != EditPlanKind
            || RecordedPlanHash(runId, IntakeSubjectKeys.Scope(EditPlanBlobName, subject), stored.Reference) is not { } sha)
        {
            return (null, IntakeRunCodes.HarnessContract);
        }

        var bytes = await _staging.ReadInputAsync(runId, stored.Reference, ct).ConfigureAwait(false);
        if (bytes is null || Sha256Hex(bytes.ToArray()) != sha)
        {
            return (null, NdaIntakeCodes.PlanIntegrity);
        }

        var plan = Deserialize<NdaEditPlan>(bytes);
        return plan is { Version: 1 } && !string.IsNullOrWhiteSpace(plan.PlanJson) && !string.IsNullOrWhiteSpace(plan.StandardName)
            ? (plan, null)
            : (null, NdaIntakeCodes.PlanIntegrity);
    }

    /// <summary>The SHA-256 a stored plan reference records, when it is exactly this run's edit plan blob name; otherwise null.</summary>
    internal static string? RecordedPlanHash(Guid runId, string reference) => RecordedPlanHash(runId, EditPlanBlobName, reference);

    /// <summary>The SHA-256 a stored reference records, when it is exactly this run's <paramref name="name"/> plan blob name; otherwise null.</summary>
    internal static string? RecordedPlanHash(Guid runId, string name, string reference)
    {
        var prefix = $"{runId:D}/in/nda/{name}-";
        if (!reference.StartsWith(prefix, StringComparison.Ordinal) || !reference.EndsWith(".json", StringComparison.Ordinal))
        {
            return null;
        }

        var sha = reference[prefix.Length..^".json".Length];
        return sha.Length == 64 && sha.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ? sha : null;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static T? Deserialize<T>(BinaryData? data) where T : class
    {
        if (data is null)
        {
            return null;
        }

        try
        {
            return data.ToObjectFromJson<T>(Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Guid? DraftIdOf(IntakeHarnessRequest request) =>
        request.Content.FirstOrDefault()?.DocumentId is { } id && id != Guid.Empty ? id : null;

    private static bool IsDocx(IntakeSourceFile source) => IsReviewableFileName(source.FileName);

    /// <summary>
    /// The one file rule of the NDA harness (the engines read .docx only): the harness holds a subject whose draft fails it
    /// (<see cref="NdaIntakeCodes.SourceNotDocx"/>), and the Front Door's picker and submit refuse such a file before a run starts
    /// (<see cref="IntakeSubjectClassifier.IsReviewableAsync"/>, task 021 review).
    /// </summary>
    internal static bool IsReviewableFileName(string? fileName) =>
        string.Equals(Path.GetExtension(fileName), ".docx", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The engine dispatch a stored step result points at: its kind must be <paramref name="kind"/> and its reference exactly the output
    /// prefix of one of this run's dispatches of <paramref name="operation"/> (the reference is never used as a path itself).
    /// </summary>
    internal static IntakeEngineDispatchId? EngineDispatch(
        Guid runId,
        IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps,
        string step,
        string kind,
        string? operation = null)
    {
        operation ??= step;
        if (!completedSteps.TryGetValue(step, out var stored) || stored.Kind != kind)
        {
            return null;
        }

        var parts = stored.Reference.Split('/');
        if (parts.Length != 5 || parts[1] != "out" || parts[2] != operation || parts[4].Length != 0
            || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var attempt))
        {
            return null;
        }

        var dispatch = new IntakeEngineDispatchId(runId, operation, attempt);
        return dispatch.IsValid && dispatch.OutPrefix == stored.Reference ? dispatch : null;
    }

    /// <summary>The topic id of every edit of the plan the engine ran, by index (empty when an edit names none).</summary>
    internal static IReadOnlyList<string> PlanEditTopics(NdaEditPlan plan) => PlanEditTopics(plan.PlanJson);

    /// <summary>The topic id of every edit of a plan, by index (empty when an edit names none).</summary>
    internal static IReadOnlyList<string> PlanEditTopics(string planJson)
    {
        using var doc = JsonDocument.Parse(planJson);
        if (!doc.RootElement.TryGetProperty("edits", out var edits) || edits.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return edits.EnumerateArray()
            .Select(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("topic", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString() ?? string.Empty
                : string.Empty)
            .ToList();
    }

    // ── Dataverse ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The ownership question for an output document: filed on the request (as the create writes it), with the submitted draft in the
    /// secure-if-any set (<see cref="DraftSecureOnlyLookup"/>), so an output is never owned more widely than the draft it was made from.
    /// </summary>
    private static RecordOwnershipContext OutputDocumentOwnership(IntakeHarnessRequest request, NdaTarget target) =>
        RecordOwnershipContext.ForRow(IntakeRunStore.DocumentEntity,
        [
            new(IntakeRunStore.DocumentRequest, new RecordOwnershipParent(IntakeRunStore.RequestEntity, request.RequestId)),
            new(DraftSecureOnlyLookup, new RecordOwnershipParent(IntakeRunStore.DocumentEntity, target.SourceDocumentId)),
        ]);

    /// <summary>
    /// The analysis's ownership question, keyed by the columns the analysis writer sets: regarding the request, of the draft. The one
    /// question both the outputs step's owner pre-check and the create ask.
    /// </summary>
    private static RecordOwnershipContext AnalysisOwnership(IntakeHarnessRequest request, NdaTarget target) =>
        RecordOwnershipContext.ForRow(AnalysisEntity,
        [
            new(AnalysisRegardingRequest, new RecordOwnershipParent(IntakeRunStore.RequestEntity, request.RequestId)),
            new(AnalysisDocument, new RecordOwnershipParent(IntakeRunStore.DocumentEntity, target.SourceDocumentId)),
        ]);

    /// <summary>
    /// Provenance of a document found at an output's id: created by the BFF identity, filed on this request, on the decided drive, and
    /// its item this run's upload for <paramref name="role"/> (named <see cref="UploadName"/>, uploaded app-only by the BFF identity),
    /// and still as this harness created it: Restricted with its own, non-provisional narrowing record (<see cref="RestrictUntilReturn"/>).
    /// </summary>
    private async Task<bool> IsOurDocumentAsync(Entity row, IntakeHarnessRequest request, NdaTarget target, string role, CancellationToken ct)
    {
        if (row.GetAttributeValue<EntityReference>(IntakeRunStore.DocumentRequest)?.Id != request.RequestId
            || !string.Equals(row.GetAttributeValue<string>(GraphDriveColumn), target.OutputDriveId, StringComparison.Ordinal)
            || row.GetAttributeValue<string>(GraphItemColumn) is not { Length: > 0 } itemId
            || !IsRestrictedOwnNarrowing(row)
            || !await _containers.IsRowCreatedByTheBffIdentityAsync(row, ct).ConfigureAwait(false))
        {
            return false;
        }

        var item = await _spe.GetItemCreatorAsync(target.OutputDriveId, itemId, ct).ConfigureAwait(false);
        return item is not null
            && string.Equals(item.Name, UploadName(request.RunId, role, request.Subject), StringComparison.Ordinal)
            && _containers.IsUploadedByTheBffIdentity(item);
    }

    /// <summary>
    /// True when the row's Access Permission is Restricted and its record holds a non-provisional own narrowing of Restricted marked
    /// until return (task 021b): the one
    /// shape <see cref="RestrictUntilReturn"/> writes. A row at an output's id in any other state is not adopted.
    /// </summary>
    private static bool IsRestrictedOwnNarrowing(Entity row)
    {
        if (row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value != InheritedAccessPermission.Restricted)
        {
            return false;
        }

        var (record, unreadable) = Sprk.Bff.Api.Services.Access.AccessInheritance.Parse(
            row.GetAttributeValue<string>(Sprk.Bff.Api.Services.Access.AccessInheritance.Column));
        return !unreadable && record is { OwnPermission: InheritedAccessPermission.Restricted, OwnProvisional: false, OwnUntilReturn: true };
    }

    /// <summary>Provenance of an analysis found at the run's id: created by the BFF identity, regarding this request, of this draft.</summary>
    private async Task<bool> IsOurAnalysisAsync(Entity row, IntakeHarnessRequest request, NdaTarget target, CancellationToken ct) =>
        row.GetAttributeValue<EntityReference>(AnalysisRegardingRequest)?.Id == request.RequestId
        && row.GetAttributeValue<EntityReference>(AnalysisDocument)?.Id == target.SourceDocumentId
        && await _containers.IsRowCreatedByTheBffIdentityAsync(row, ct).ConfigureAwait(false);

    /// <summary>Provenance of a clause table found at the run's id: created by the BFF identity, under this run's analysis.</summary>
    private async Task<bool> IsOurClauseTableAsync(Entity row, Guid analysisId, CancellationToken ct) =>
        row.GetAttributeValue<EntityReference>(AnalysisOutputAnalysis)?.Id == analysisId
        && await _containers.IsRowCreatedByTheBffIdentityAsync(row, ct).ConfigureAwait(false);

    /// <summary>
    /// Creates a row at <paramref name="id"/> unless one is there. A row found there (before the create, or after a create that lost
    /// to another) is used only when <paramref name="isOurs"/> holds; otherwise this throws and nothing is adopted.
    /// </summary>
    private async Task CreateOnceAsync(
        string entity, Guid id, string[] columns, Func<Entity, Task<bool>> isOurs, Func<Task<Guid>> create, CancellationToken ct)
    {
        var existing = await RetrieveOrNullAsync(entity, id, columns, ct).ConfigureAwait(false);
        if (existing is null)
        {
            try
            {
                await create().ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                existing = await RetrieveOrNullAsync(entity, id, columns, ct).ConfigureAwait(false);
                if (existing is null)
                {
                    throw;
                }
            }
        }

        if (!await isOurs(existing).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"The {entity} at an intake run's id was not written by that run; it is not adopted.");
        }
    }

    private async Task<Entity?> RetrieveOrNullAsync(string entity, Guid id, string[] columns, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(entity, id, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }

    /// <summary>A name-based id (SHA-256, version 5 bits) for one record of one run: the same run and role always give the same id.</summary>
    internal static Guid DeterministicId(Guid runId, string role)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"intake-nda|{runId:N}|{role}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private IntakeHarnessStepOutcome Hold(IntakeHarnessRequest request, string step, string code)
    {
        _logger.LogWarning("Intake run {RunId}: NDA step {Step} held ({Code})", request.RunId, step, code);
        return IntakeHarnessStepOutcome.Held(code);
    }
}

/// <summary>The closed codes the NDA harness holds a run with (admin-attention text; never content).</summary>
public static class NdaIntakeCodes
{
    /// <summary>The run has no content document, its file is missing or its pointer refused, or it is no longer the request's.</summary>
    public const string SourceUnavailable = "intake.nda.source_unavailable";

    /// <summary>The submitted file is not a .docx (the engines read .docx only).</summary>
    public const string SourceNotDocx = "intake.nda.source_not_docx";

    /// <summary>
    /// The output container was refused: the draft is secure, a decision failed closed or was refused (other than the request's
    /// "cannot verify"), a decided container is not the one the draft is in, or the decision changed since the target step. Nothing
    /// is filed.
    /// </summary>
    public const string OutputContainerRefused = "intake.nda.output_container_refused";

    /// <summary>No owner team resolves for a document filed on the request.</summary>
    public const string OwnerUnresolved = "intake.nda.owner_unresolved";

    /// <summary>The edit plan came back without the standard name or version it was written against (NFR-09).</summary>
    public const string StandardMissing = "intake.nda.standard_missing";

    /// <summary>The staged edit plan is missing or its bytes do not match the SHA-256 the run recorded.</summary>
    public const string PlanIntegrity = "intake.nda.plan_integrity";

    /// <summary>A row already at one of the run's deterministic ids was not written by this run (provenance check); it is never adopted.</summary>
    public const string ExistingRecordRefused = "intake.nda.existing_record_refused";
}

/// <summary>Where the output container decision came from (stored on the target step result and logged).</summary>
internal static class NdaContainerSources
{
    /// <summary><see cref="RecordContainerResolver"/> resolved the request's container (and it is the draft's).</summary>
    public const string Request = "request";

    /// <summary>The resolver decided no container for the request; the submitted draft's own (verified) drive is used.</summary>
    public const string SourceDocument = "source-document";
}

/// <summary>
/// The <c>target</c> step's result, stored on the run (which only the BFF writes) as its reference: the draft's id, the output drive and
/// where the container decision came from. Ids and a closed token only; the draft's file name is read again when it is needed.
/// </summary>
internal sealed record NdaTarget(Guid SourceDocumentId, string OutputDriveId, string ContainerFrom)
{
    private const string DocPart = "doc=";
    private const string FromPart = "from=";
    private const string DrivePart = "drive=";

    /// <summary><c>doc={id};from={source};drive={escaped drive id}</c>.</summary>
    public string ToReference() =>
        $"{DocPart}{SourceDocumentId:D};{FromPart}{ContainerFrom};{DrivePart}{Uri.EscapeDataString(OutputDriveId)}";

    /// <summary>The target a stored reference names, or null when it is not exactly one <see cref="ToReference"/> wrote.</summary>
    public static NdaTarget? TryParse(string? reference)
    {
        var parts = reference?.Split(';');
        if (parts is not { Length: 3 }
            || !parts[0].StartsWith(DocPart, StringComparison.Ordinal)
            || !Guid.TryParseExact(parts[0][DocPart.Length..], "D", out var documentId) || documentId == Guid.Empty
            || !parts[1].StartsWith(FromPart, StringComparison.Ordinal)
            || parts[1][FromPart.Length..] is not (NdaContainerSources.Request or NdaContainerSources.SourceDocument)
            || !parts[2].StartsWith(DrivePart, StringComparison.Ordinal))
        {
            return null;
        }

        var drive = Uri.UnescapeDataString(parts[2][DrivePart.Length..]);
        var target = new NdaTarget(documentId, drive, parts[1][FromPart.Length..]);
        return !string.IsNullOrWhiteSpace(drive) && target.ToReference() == reference ? target : null;
    }
}

/// <summary>
/// The staged <c>edit-plan</c> result: the plan the engine runs, its standard, and what the pre-check refused (codes only). Task 015b:
/// <see cref="Notes"/> (the by-hand notes for pre-check refusals, sent to the engine with the plan; <see cref="PlanJson"/> stays notes-free)
/// and <see cref="PrecheckContent"/> (the refused edits' own text, kept for the one rewrite). Both are document text: this blob only.
/// </summary>
internal sealed record NdaEditPlan(
    int Version,
    string StandardName,
    string StandardVersion,
    int EditCount,
    IReadOnlyList<NdaPrecheckRefusal> PrecheckRefused,
    IReadOnlyList<NdaUnplaceable> Unplaceable,
    string PlanJson,
    IReadOnlyList<NdaNote>? Notes = null,
    IReadOnlyList<NdaPrecheckContent>? PrecheckContent = null)
{
    /// <summary>The stamp written on the run and every output (NFR-09), e.g. "Spaarke NDA – Mutual v1.3".</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Stamp => $"{StandardName} v{StandardVersion}";
}

internal sealed record NdaPrecheckRefusal(int Index, string Code, string? TopicId);

internal sealed record NdaUnplaceable(string TopicId, int SectionIndex);

/// <summary>A comment-only by-hand note for the engine (<c>notes</c> plan key, <c>--comment-refused</c>): anchored by the exact <c>para</c> match.</summary>
internal sealed record NdaNote(string Para, string Comment, string? Topic);

/// <summary>A pre-check-refused edit's own text (by the model's index), kept for the one rewrite.</summary>
internal sealed record NdaPrecheckContent(int Index, string Para, string EditJson);

/// <summary>
/// The staged <c>repair-plan</c> result (task 015b): the merged plan the repair pass runs (the first plan without the edits the engine
/// refused, plus every accepted rewrite; notes-free), the notes for the edits still refused, the still-refused edits by their rewrite
/// index (code and topic only) and the indexes that got a rewrite.
/// </summary>
internal sealed record NdaRepairPlan(
    int Version,
    string PlanJson,
    IReadOnlyList<NdaNote> Notes,
    IReadOnlyList<NdaPrecheckRefusal> StillRefused,
    IReadOnlyList<int> Replaced);

/// <summary>
/// The final state of an NDA run (task 015b): the first plan (standard, unplaceable findings), the plan and note count the final engine pass
/// was sent, that pass's outputs, the repair outcome, and the edits outside the final plan by their rewrite index (code and topic only).
/// </summary>
internal sealed record NdaFinalState(
    NdaEditPlan FirstPlan,
    string FinalPlanJson,
    int NoteCount,
    IntakeEngineDispatchId Outputs,
    string Repair,
    IReadOnlyList<NdaPrecheckRefusal> Outside)
{
    /// <summary>The clause table's <c>repair</c> value when the repair pass ran.</summary>
    public const string RepairPass = "repair_pass";

    public int EditCount => NdaIntakeHarness.PlanEditTopics(FinalPlanJson).Count;
}

/// <summary>The <c>repair-plan</c> step's references when no repair pass runs (a stored token; never recomputed).</summary>
internal static class NdaRepairTokens
{
    /// <summary>Nothing was refused: no AI call, no repair pass.</summary>
    public const string None = "none";

    /// <summary>No rewrite passed the pre-check: no repair pass; the first-pass outputs stand.</summary>
    public const string NoRewrite = "no_rewrite";

    /// <summary>The prefix of a skipped rewrite: <c>repair_skipped:{code}</c>.</summary>
    public const string SkippedPrefix = "repair_skipped:";

    /// <summary>The AI kill switch was on.</summary>
    public const string Disabled = "disabled";

    /// <summary>The model's answer did not meet its output contract (a retry would be a second call).</summary>
    public const string OutputInvalid = "output_invalid";

    /// <summary>The model call failed on every delivery up to the last (no answer; the retries are spent).</summary>
    public const string CompletionFailed = "completion_failed";

    /// <summary>The facade refused the request before any model call.</summary>
    public const string RequestInvalid = "request_invalid";

    /// <summary>The facade's answer did not have the shape its contract states.</summary>
    public const string ResultInvalid = "result_invalid";

    public static string Skipped(string code) => SkippedPrefix + code;

    /// <summary>True when <paramref name="reference"/> is one of the tokens (no repair plan blob).</summary>
    public static bool IsToken(string reference) =>
        reference is None or NoRewrite
        || (reference.StartsWith(SkippedPrefix, StringComparison.Ordinal)
            && reference[SkippedPrefix.Length..] is Disabled or RequestInvalid or ResultInvalid or OutputInvalid or CompletionFailed
                or AgreementAiException.BindingMissing or AgreementAiException.PlanInvalid);
}
