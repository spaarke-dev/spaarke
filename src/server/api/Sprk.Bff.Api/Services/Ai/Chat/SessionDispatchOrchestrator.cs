using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.EventRules;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Services.Ai.Chat;

/// <summary>
/// Chat-session boundary for the Click entry path (FR-P1-04,
/// spaarke-ai-architecture-redesign-r1 task 023b / ADR-039). The single entry point
/// (<see cref="DispatchAsync"/>) resolves a Binding row BY ID
/// (<see cref="IConsumerRoutingService.GetBindingByIdAsync"/> — chips carry
/// <c>binding_id</c>; the id IS the routing decision, ADR-039 D4), loads the target
/// <c>sprk_analysisaction</c> row, and executes it via the prompted executor
/// (<see cref="IActionRunner"/> — ActionRunner + PromptSchemaRenderer) with the
/// universal ledger write (<see cref="IOutputRouter"/>) BEFORE the terminal render
/// chunk (ADR-040 render-follows-store).
/// </summary>
/// <remarks>
/// <para>
/// <b>Component Justification (CLAUDE.md §11)</b>:
/// (1) <i>Existing</i> — historically overlapped the summarize-named orchestrator shell
/// (task 020), which executed ONE fixed consumer type (<c>chat-summarize</c>); that shell
/// was deleted by FR-P3-05 (task 044) and /summarize now delegates HERE.
/// (2) <i>Extension</i> — the Click path is capability-agnostic: it executes WHATEVER
/// Binding the chip's id names. Embedding a by-id generic dispatch inside the
/// summarize-named orchestrator would smuggle per-capability branching back into the
/// dispatch seam (the r7 anti-pattern ADR-039 deletes) and force a mid-integration
/// refactor of task 020's convergence contract. Both classes converge on the same
/// executor + ledger seam (ActionRunner → OutputRouter) — no parallel execution stack
/// is introduced. (3) <i>Cost-of-doing-nothing</i> — FR-P1-04 acceptance ("chip click
/// end-to-end") fails concretely: the client <c>dispatchConsumer(bindingId, args)</c>
/// helper (task 023) POSTs to <c>/sessions/{id}/dispatch</c> and gets a 404; every
/// chip emitted by task 022's Event stream is a dead button.
/// </para>
/// <para>
/// <b>Binding-id resolution rule (the Click contract)</b>: <c>bindingId</c> is the
/// <c>sprk_playbookconsumer</c> row GUID. That is what EVERY chip emitter sends —
/// the Event Rules contextual chips (manual-run / summarize-all / M4 confirm) emit
/// <c>Binding.BindingId.ToString()</c>, and the seeded <c>sprk_chiptransitions</c>
/// rows carry the row GUID (task 022 §3). Unknown/disabled ids are rejected with a
/// clean stable error (ADR-039: no fallback, no consumer-type re-detection).
/// </para>
/// <para>
/// <b>Execution envelope</b>: prompted Actions whose disposition <see cref="OutputRouter"/> can
/// route. The disposition gate derives from the ADR-043 §3 <see cref="DispositionRoutability"/>
/// registry (admission = routability — the ONE source; no parallel allow-list), so it admits exactly
/// the routable set and rejects not-yet-routable dispositions PRE-RUN with a stable error code
/// (cheaper and more honest than letting the router's loud post-store stub throw after the LLM spend).
/// The ActionKind gate (non-prompted kinds) is a SEPARATE, orthogonal axis owned by E-30.
/// </para>
/// <para>
/// <b>Args contract</b>: chip <c>args</c> forward verbatim from the client; THIS
/// boundary owns the typed parse (the client never interprets — task 023 contract).
/// P1 vocabulary: <c>fileIds</c> (string array — session-file subset; defaults to
/// the full manifest per FR-08; cap 20 per NFR-02). Unknown members (e.g. the M4
/// confirm chip's <c>confirmedDocType</c>) are accepted and ignored at P1 — the
/// Action's <c>sprk_inputschema</c> owns the future vocabulary.
/// </para>
/// <para>
/// <b>ADR-010</b>: concrete class, no orchestrator-authored interface. Non-sealed to
/// permit the <see cref="NullSessionDispatchOrchestrator"/> kill-switch subclass
/// (ADR-032), registered in <c>AnalysisServicesModule.AddNullObjectsForCompoundOff</c>.
/// </para>
/// <para>
/// <b>ADR-013 placement</b>: lives in <c>Services/Ai/Chat/</c> (in-zone AI territory);
/// in-zone code MAY consume executor internals. External CRUD code remains bound to
/// the <c>PublicContracts</c> facade.
/// </para>
/// </remarks>
public class SessionDispatchOrchestrator
{
    private const string InputsNotResolvedMessage = "The AI action could not resolve its inputs. Please check the request and try again.";

    // CONTRACT strings of the error chunk: the Console chooses its text by them (useConsumerChips.tsx).
    internal const string FilesRequiredErrorCode = "dispatch.files-required";
    internal const string FilesWithoutTextErrorCode = "dispatch.files-without-text";
    internal const string TextRefusedErrorCode = "dispatch.text-refused";
    internal const string TextNotInFullErrorCode = "dispatch.text-not-checked-in-full";
    internal const string TextNotCheckedErrorCode = "dispatch.text-not-checked";

    private readonly ChatSessionManager _sessionManager;
    private readonly IConsumerRoutingService _consumerRouting;
    private readonly IScopeResolverService _scopeResolver;
    private readonly IActionRunner _actionRunner;
    private readonly IContextBinder _contextBinder;
    private readonly ICodedWorkflowRegistry _codedWorkflows;
    private readonly ISessionFileTextSource _sessionFileTextSource;
    private readonly IOutputRouter _outputRouter;
    private readonly PendingPlanManager _pendingPlanManager;
    private readonly SentTextCheck _sentTextCheck;
    private readonly EventRulesOptions _manifestProbeOptions;
    private readonly Sprk.Bff.Api.Telemetry.AiTelemetry _aiTelemetry;
    private readonly ILogger<SessionDispatchOrchestrator> _logger;
    private readonly TimeProvider _timeProvider;
    // Task 013 part 3 (D-013-01): smart pre-seed. OPTIONAL — the real enricher is registered
    // unconditionally in DI (production always has it), but hand-built test constructions of this
    // orchestrator omit it and get null → enrichment is skipped (the launch payload is stored
    // unchanged, exactly the pre-013p3 behavior). Never fails the dispatch (ADR-032).
    private readonly ISurfaceLaunchEnricher? _surfaceLaunchEnricher;
    // ai-advanced-capabilities-agreements-r1 task 021 (FR-08 pack binding): OPTIONAL — registered
    // unconditionally inside the same compound Analysis/DocumentIntelligence gate as task 020's
    // classifier assembler (AnalysisServicesModule), but hand-built test constructions of this
    // orchestrator omit it and get null → the subDomain->KnowledgeSourceIds resolution below is
    // skipped (byte-identical to pre-021 behavior: an unscoped review run). Never fails the dispatch.
    private readonly Sprk.Bff.Api.Services.Ai.Classification.IAgreementTypeRegistryReader? _agreementTypeRegistryReader;
    // FR-01/FR-02 (task 012): OPTIONAL — the advisory grounded-recommend runner. Registered
    // unconditionally in the compound-ON block (production always has it), but hand-built test
    // constructions omit it → null → the dispatch falls back to the linear ActionRunner for EVERY Action
    // (byte-identical to pre-012 behavior). Routing keys off the resolved Action's non-empty
    // GroundedToolAllowList (task 010, the materialized advisory signal); a fact-tier Action (empty
    // allow-list) always runs the ActionRunner. Never fails the dispatch (ADR-032).
    private readonly IAdvisoryCapabilityRunner? _advisoryRunner;
    // #4635 (ADR-039: every AI run is recorded on sprk_playbookrun): OPTIONAL, all registered with this orchestrator; hand-built test
    // constructions omit them and nothing is recorded. The row's starter is the request's signed-in caller, never a request value.
    private readonly PlaybookRunRecordStore? _runRecords;
    private readonly ICallerSystemUserResolver? _callerResolver;
    // The request whose person a referenced draft is decided for. Without one a referenced draft is not used.
    private readonly IHttpContextAccessor? _httpContextAccessor;

    public SessionDispatchOrchestrator(
        ChatSessionManager sessionManager,
        IConsumerRoutingService consumerRouting,
        IScopeResolverService scopeResolver,
        IActionRunner actionRunner,
        IContextBinder contextBinder,
        ICodedWorkflowRegistry codedWorkflows,
        ISessionFileTextSource sessionFileTextSource,
        IOutputRouter outputRouter,
        PendingPlanManager pendingPlanManager,
        SentTextCheck sentTextCheck,
        IOptions<EventRulesOptions> manifestProbeOptions,
        Sprk.Bff.Api.Telemetry.AiTelemetry aiTelemetry,
        ILogger<SessionDispatchOrchestrator> logger,
        TimeProvider? timeProvider = null,
        ISurfaceLaunchEnricher? surfaceLaunchEnricher = null,
        Sprk.Bff.Api.Services.Ai.Classification.IAgreementTypeRegistryReader? agreementTypeRegistryReader = null,
        IAdvisoryCapabilityRunner? advisoryRunner = null,
        PlaybookRunRecordStore? runRecords = null,
        ICallerSystemUserResolver? callerResolver = null,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _consumerRouting = consumerRouting ?? throw new ArgumentNullException(nameof(consumerRouting));
        _scopeResolver = scopeResolver ?? throw new ArgumentNullException(nameof(scopeResolver));
        _actionRunner = actionRunner ?? throw new ArgumentNullException(nameof(actionRunner));
        _contextBinder = contextBinder ?? throw new ArgumentNullException(nameof(contextBinder));
        _codedWorkflows = codedWorkflows ?? throw new ArgumentNullException(nameof(codedWorkflows));
        _sessionFileTextSource = sessionFileTextSource ?? throw new ArgumentNullException(nameof(sessionFileTextSource));
        _outputRouter = outputRouter ?? throw new ArgumentNullException(nameof(outputRouter));
        _pendingPlanManager = pendingPlanManager ?? throw new ArgumentNullException(nameof(pendingPlanManager));
        _sentTextCheck = sentTextCheck ?? throw new ArgumentNullException(nameof(sentTextCheck));
        // G-P2 UAT round-1 finding 4 (§11 reuse): the manifest readiness probe settings
        // are the SAME wait-briefly-or-degrade policy the Event path applies to the SAME
        // upload → manifest-write → cache-propagation race (G-P1 Defect 3) — reusing
        // EventRulesOptions keeps ONE probe policy instead of a second config surface.
        _manifestProbeOptions = manifestProbeOptions?.Value ?? throw new ArgumentNullException(nameof(manifestProbeOptions));
        _aiTelemetry = aiTelemetry ?? throw new ArgumentNullException(nameof(aiTelemetry));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // Track-B hygiene sweep (R9, task 073): clock for the manifest readiness probe's
        // Task.Delay — optional, defaults to TimeProvider.System (production/DI); tests
        // inject a FakeTimeProvider for deterministic probe-delay assertions instead of
        // relying on a real (or zeroed) wall-clock wait.
        _timeProvider = timeProvider ?? TimeProvider.System;
        // Optional (may be null in hand-built test constructions); see field doc.
        _surfaceLaunchEnricher = surfaceLaunchEnricher;
        // Optional (may be null in hand-built test constructions or when the compound AI gate is
        // off); see field doc — task 021.
        _agreementTypeRegistryReader = agreementTypeRegistryReader;
        // Optional (task 012); see field doc. Null in hand-built tests → linear ActionRunner fallback.
        _advisoryRunner = advisoryRunner;
        _runRecords = runRecords;
        _callerResolver = callerResolver;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>
    /// Protected ctor used only by <see cref="NullSessionDispatchOrchestrator"/> so the
    /// kill-switch subclass can be constructed when the compound AI gate is OFF and the
    /// AI dependencies are absent (ADR-030 P3 / ADR-032 — mirrors
    /// the canonical Null-subclass siblings). The Null override never reads the
    /// nulled fields — it throws <see cref="Configuration.FeatureDisabledException"/>
    /// before they are dereferenced.
    /// </summary>
    protected SessionDispatchOrchestrator(ILogger<SessionDispatchOrchestrator> logger)
    {
        _sessionManager = null!;
        _consumerRouting = null!;
        _scopeResolver = null!;
        _actionRunner = null!;
        _contextBinder = null!;
        _codedWorkflows = null!;
        _sessionFileTextSource = null!;
        _outputRouter = null!;
        _pendingPlanManager = null!;
        _sentTextCheck = null!;
        _manifestProbeOptions = null!;
        _aiTelemetry = null!;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = null!;
        _agreementTypeRegistryReader = null;
        _advisoryRunner = null;
    }

    /// <summary>
    /// THE Click-path convergence method. <c>DispatchSessionEndpoint</c> delegates to
    /// THIS method — no other entry point is exposed.
    /// </summary>
    /// <returns>
    /// SSE-shaped chunks: a terminal <see cref="AnalysisChunk"/> <c>complete</c> chunk
    /// rendered FROM the stored ledger entry (or <see cref="AnalysisChunk.FromError"/>
    /// for runtime failures once the stream has begun). Resolution failures throw
    /// BEFORE the first chunk so the endpoint's pre-stream probe maps them to
    /// ProblemDetails: <see cref="DispatchRejectedException"/> (unknown binding /
    /// unsupported kind / unsupported disposition), <see cref="InvalidOperationException"/>
    /// containing "not found" (session), <see cref="ArgumentException"/> (input caps).
    /// </returns>
    public virtual async IAsyncEnumerable<AnalysisChunk> DispatchAsync(
        SessionDispatchRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var run = new DispatchRun();
        try
        {
            await foreach (var chunk in DispatchCoreAsync(request, run, cancellationToken).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }
        finally
        {
            // Also reached when the client leaves and the stream is disposed early. On the two streaming routes it runs
            // after the answer was sent. A caller that reads the stream to its end (BindingCapabilityTool, the confirm route) waits for it,
            // and so does an error thrown before the first chunk; that is why it is bounded.
            await RecordRunAsync(run, cancellationToken.IsCancellationRequested).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The check that <see cref="DispatchAsync"/> makes of the argument texts, for a caller that takes the arguments from the store
    /// before it dispatches. A Binding or Action that cannot be dispatched is left to the dispatch, which answers for it.
    /// </summary>
    /// <param name="bindingId">The Binding the arguments are for.</param>
    /// <param name="args">The dispatch arguments.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public virtual async Task<SentTextUse> CheckTextsAsync(Guid bindingId, JsonElement? args, CancellationToken cancellationToken)
    {
        var binding = await _consumerRouting.GetBindingByIdAsync(bindingId, cancellationToken).ConfigureAwait(false);
        var action = binding?.ActionId is { } actionId && actionId != Guid.Empty
            ? await _scopeResolver.GetActionAsync(actionId, cancellationToken).ConfigureAwait(false)
            : null;

        return action is null
            ? SentTextUse.Allowed
            : await CheckTextsAsync(binding!, action, args, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The check of arguments that are stored as they are, to be used later: every text in them, as one, in the order of the
    /// arguments.
    /// </summary>
    /// <param name="args">The arguments, as they are stored.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public virtual Task<SentTextUse> CheckStoredTextsAsync(JsonElement? args, CancellationToken cancellationToken) =>
        _sentTextCheck.CheckAsync(SentTextRoute.Dispatch, args is { } raw ? SentTextCheck.TextsOf(raw) : [], cancellationToken);

    /// <summary>The error code of the check's answer; a contract string of the error chunk.</summary>
    internal static string TextErrorCodeOf(SentTextUse use) => use switch
    {
        SentTextUse.Refused => TextRefusedErrorCode,
        SentTextUse.NotInFull => TextNotInFullErrorCode,
        SentTextUse.NoAnswer => TextNotCheckedErrorCode,
        _ => throw new ArgumentOutOfRangeException(nameof(use), use, null),
    };

    /// <summary>Whether the code is one of <see cref="TextErrorCodeOf"/>: the capability was not run.</summary>
    internal static bool IsTextErrorCode(string? code) =>
        code is TextRefusedErrorCode or TextNotInFullErrorCode or TextNotCheckedErrorCode;

    private Task<SentTextUse> CheckTextsAsync(Binding binding, AnalysisAction action, JsonElement? args, CancellationToken cancellationToken) =>
        _sentTextCheck.CheckAsync(SentTextRoute.Dispatch, TextsForModel(binding, action, args), cancellationToken);

    /// <summary>
    /// The texts of the arguments that go into the prompt when this Binding runs, in the order in which the model gets them.
    /// </summary>
    private IEnumerable<string?> TextsForModel(Binding binding, AnalysisAction action, JsonElement? args)
    {
        if (binding.ActionKind == ActionKind.Coded)
        {
            var workflow = binding.WorkflowClass is { Length: > 0 } workflowClass ? _codedWorkflows.GetWorkflow(workflowClass) : null;
            return workflow is { PutsArgumentsInPrompt: true } && args is { } raw ? SentTextCheck.TextsOf(raw) : [];
        }

        if (_advisoryRunner is not null && action.GroundedToolAllowList.Count > 0)
        {
            return [AdvisoryCapabilityRunner.ExtractOperandText(args)];
        }

        var input = ContextBinder.ReadArgumentInput(binding.InputSchemaJson, args);
        return input.HasOperand ? input.Members.Values.SelectMany(SentTextCheck.TextsOf) : [];
    }

    private async IAsyncEnumerable<AnalysisChunk> DispatchCoreAsync(
        SessionDispatchRequest request,
        DispatchRun run,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.TenantId, $"{nameof(request)}.{nameof(request.TenantId)}");
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SessionId, $"{nameof(request)}.{nameof(request.SessionId)}");
        if (request.BindingId == Guid.Empty)
        {
            throw new ArgumentException("BindingId is required.", nameof(request));
        }

        // ── Args parse (this boundary owns the typed parse — client forwards verbatim).
        var requestedFileIds = TryReadFileIds(request.Args);

        // NFR-02 — hard cap (same defense-in-depth as the summarize boundary).
        if (requestedFileIds is { Count: > ChatSession.MaxUploadedFiles })
        {
            throw new ArgumentException(
                $"Dispatch args exceed the {ChatSession.MaxUploadedFiles}-file per-session cap " +
                $"(spec NFR-02). Received {requestedFileIds.Count} file IDs.",
                nameof(request));
        }

        // Session load — not-found surfaces as InvalidOperationException("... not found ...")
        // which the endpoint maps to 404 (same contract as the sibling orchestrators).
        ChatSession? session = await _sessionManager
            .GetSessionAsync(request.TenantId, request.SessionId, cancellationToken)
            .ConfigureAwait(false);
        if (session is null)
        {
            throw SessionNotFound(request);
        }

        // ── ADR-039: resolve the Binding BY ID — the chip's binding_id IS the routing
        // decision. Unknown/disabled ids reject with a clean stable error (no fallback,
        // no consumer-type re-detection, no second intent mechanism).
        var binding = await _consumerRouting
            .GetBindingByIdAsync(request.BindingId, cancellationToken)
            .ConfigureAwait(false);
        if (binding is null)
        {
            throw new DispatchRejectedException(
                DispatchRejectedException.BindingNotFound,
                StatusCodes.Status404NotFound,
                "The requested capability binding does not exist or is disabled.");
        }

        if (binding.ActionId is null || binding.ActionId.Value == Guid.Empty)
        {
            // Pure-engine legacy row (playbook-only target) — the Click path executes
            // catalog Actions only at P1; engine-target chips are a catalog authoring error.
            throw new DispatchRejectedException(
                DispatchRejectedException.ActionKindUnsupported,
                StatusCodes.Status422UnprocessableEntity,
                "The requested binding has no Action target; the dispatch path executes catalog Actions only.");
        }

        // ── ADR-043 §4 (E-30): the ActionKind decision is a deterministic total function over the
        // closed kind vocabulary — Prompted → the prompted executor (ActionRunner), Coded → the
        // registered ICodedWorkflow via ICodedWorkflowRegistry (the reserved Action-Engine front door;
        // engine internals stay behind ICodedWorkflow.ExecuteAsync), and ANY other/undefined kind →
        // the same loud 422 as before (no silent fallback, no second dispatch protocol — ADR-039).
        // The kind decision lives ONLY here; the two executor legs below join the SAME
        // store-before-render tail (OutputRouter.RouteToStoredSessionAsync), so there is one ledger write and one
        // render boundary regardless of kind.
        if (binding.ActionKind is not (ActionKind.Prompted or ActionKind.Coded))
        {
            throw new DispatchRejectedException(
                DispatchRejectedException.ActionKindUnsupported,
                StatusCodes.Status422UnprocessableEntity,
                $"The requested binding targets an Action of kind '{binding.ActionKind}'; " +
                "the dispatch path executes prompted or coded Actions only.");
        }

        // ── ADR-043 §3 single-source disposition admission: the dispatch seam admits EXACTLY the
        // dispositions OutputRouter can route (DispositionRoutability — the ONE registry). There is
        // NO separate hardcoded allow-list here: admission DERIVES from routability, so the admit-gate,
        // the OutputRouter switch, and ToLedgerValue can never disagree. This is precisely the drift
        // that half-landed compose's routing promotion (router case added, admit-gate un-widened) →
        // a live 422. Rejecting a not-yet-routable disposition PRE-RUN is cheaper and more honest than
        // letting the router's loud post-store stub throw after the LLM spend. Realizing a disposition
        // is now ONE change in DispositionRoutability, and the admit-gate follows automatically.
        if (!DispositionRoutability.IsAdmissible(binding.Disposition))
        {
            throw new DispatchRejectedException(
                DispatchRejectedException.DispositionUnsupported,
                StatusCodes.Status422UnprocessableEntity,
                $"The requested binding declares disposition '{binding.Disposition}', whose OutputRouter " +
                $"routing leg is not yet implemented ({DispositionRoutability.NotRoutableReason(binding.Disposition)}). " +
                "Only dispositions the router can route are admitted on the dispatch path.");
        }

        // The router sends an email from the output of a coded Action only. Asked here too, so that no Action runs for an
        // output that is not sent.
        if (!DispositionRoutability.TakesOutputOf(binding.Disposition, binding.ActionKind))
        {
            throw new DispatchRejectedException(
                DispatchRejectedException.DispositionUnsupported,
                StatusCodes.Status422UnprocessableEntity,
                $"The requested binding declares disposition '{binding.Disposition}' and targets an Action of kind " +
                $"'{binding.ActionKind}'. Only a coded Action's output is sent as an email.");
        }

        var action = await _scopeResolver
            .GetActionAsync(binding.ActionId.Value, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Binding {binding.BindingId} references Action {binding.ActionId.Value}, " +
                "but that sprk_analysisaction row could not be loaded from Dataverse. Fix the Binding's " +
                "sprk_action lookup.");

        _logger.LogDebug(
            "FR-P1-04: Click dispatch resolved via catalog (bindingId={BindingId} ucid={Ucid} " +
            "consumerType={ConsumerType} actionId={ActionId} actionName={ActionName} disposition={Disposition}) " +
            "tenant={TenantId} session={SessionId} argFileCount={ArgFileCount}",
            binding.BindingId, binding.Ucid, binding.ConsumerType, action.Id, action.Name,
            binding.Disposition, request.TenantId, request.SessionId, requestedFileIds?.Count ?? 0);

        // Before anything is stored, waits or is taken from the store. A dispatch that waited comes through here again.
        var textUse = await CheckTextsAsync(binding, action, request.Args, cancellationToken).ConfigureAwait(false);
        if (textUse != SentTextUse.Allowed)
        {
            _logger.LogInformation(
                "SessionDispatchOrchestrator: the texts of the arguments do not go on (outcome={Outcome}); binding {BindingId} action {ActionId} not run. TenantId={TenantId} SessionId={SessionId}",
                textUse, binding.BindingId, action.Id, request.TenantId, request.SessionId);
            yield return AnalysisChunk.FromError(SentTextCheck.DetailOf(textUse), TextErrorCodeOf(textUse));
            yield break;
        }

        // The arguments can complete a call of this Binding that waits for them, and then they hold what that call already had.
        if (PendingPlanManager.FindPendingGate(session.Gates, PendingPlanManager.GateKindElicitation, binding.BindingId.ToString()) is { } waiting
            && await _pendingPlanManager.GetInvocationAsync(request.TenantId, request.SessionId, waiting.GateId, cancellationToken).ConfigureAwait(false)
                is { DocumentRef: { } madeFrom })
        {
            SessionContentRestore.UseSources(_httpContextAccessor?.HttpContext, [madeFrom]);
        }

        // ── Task 021 (FR-D1) — sprk_risk confirmation gate ══════════════════════════════════════
        // The resolved Binding's DECLARED risk posture (sprk_risk) feeds the ONE metadata-driven gate
        // decision (PendingPlanManager.RequiresConfirmation — ADR-041 tier × risk × origin, the
        // Binding-risk axis). Before executing the Action:
        //   • AlwaysConfirm → SUSPEND: write the pending Gate marker BEFORE any render (ADR-040
        //     store-precedes-presentation) and emit a "suggestion-that-launches" confirmation chip
        //     INSTEAD of executing — the Action never runs, so there is NO LLM spend and NO side effect
        //     until the user explicitly confirms. The confirm chip re-dispatches THIS binding carrying
        //     the gate token (+ the original args verbatim); that re-dispatch consumes the pending gate
        //     (writes the CONFIRMED marker) and executes. This is NOT a second gate — it reuses the ONE
        //     PendingPlanManager suspend/resume mechanism (ADR-039).
        //   • None → no gate (the shipped behavior; every R1 create binding is None).
        // Task 022 (FR-D2): the ConfirmWhenUncertain tier reads the routing-confidence signal
        // (request.DispatchUncertain) DERIVED FROM THE SINGLE AGENT TURN — never a second scorer
        // (ADR-039). Both R1 entry paths pass false (Click = explicit selection; text-path tool-call =
        // committed selection — ambiguity is resolved upstream by a layer-1 clarifying question), so
        // ConfirmWhenUncertain does not fire in R1 but is architecturally live + seam-tested.
        var confirmGateId = TryReadConfirmGateId(request.Args);
        var gateAlreadyConfirmed = false;
        if (confirmGateId is not null)
        {
            // A confirm-click re-dispatch: consume the pending gate (get-then-delete + CONFIRMED marker,
            // ADR-040). A valid, still-pending token FOR THIS binding lets execution proceed this pass;
            // an expired / already-consumed / foreign token resolves to null and falls through to re-gate
            // (fail-closed — a stale confirm can never execute a gated capability).
            var resumed = await _pendingPlanManager
                .ResumeInvocationAsync(request.TenantId, request.SessionId, confirmGateId, cancellationToken)
                .ConfigureAwait(false);
            gateAlreadyConfirmed = resumed is not null
                && string.Equals(resumed.BindingId, binding.BindingId.ToString(), StringComparison.OrdinalIgnoreCase);
            if (resumed?.DocumentRef is { } confirmedRef)
            {
                SessionContentRestore.UseSources(_httpContextAccessor?.HttpContext, [confirmedRef]);
            }
        }

        if (!gateAlreadyConfirmed
            && PendingPlanManager.RequiresConfirmation(sideEffectClass: null, risk: binding.Risk, dispatchUncertain: request.DispatchUncertain))
        {
            // The waiting state and the confirm chip hold the arguments as they are.
            var storedUse = await CheckStoredTextsAsync(request.Args, cancellationToken).ConfigureAwait(false);
            if (storedUse != SentTextUse.Allowed)
            {
                _logger.LogInformation(
                    "SessionDispatchOrchestrator: the texts of the arguments are not stored (outcome={Outcome}); binding {BindingId} action {ActionId} does not wait. TenantId={TenantId} SessionId={SessionId}",
                    storedUse, binding.BindingId, action.Id, request.TenantId, request.SessionId);
                yield return AnalysisChunk.FromError(SentTextCheck.DetailOf(storedUse), TextErrorCodeOf(storedUse));
                yield break;
            }

            var gateId = $"dispatch-confirm-{Guid.NewGuid():N}";

            // LEDGER FIRST (ADR-040): the pending marker must exist before the confirmation renders. A
            // session that vanished mid-turn throws here (pre-first-chunk) → mapped to a clean error by
            // the endpoint; the Action is NEVER executed on a failed suspend (fail-closed, NFR-03).
            await _pendingPlanManager
                .SuspendInvocationAsync(
                    new PendingInvocation
                    {
                        GateId = gateId,
                        Kind = PendingPlanManager.GateKindConfirmation,
                        SessionId = request.SessionId,
                        TenantId = request.TenantId,
                        ToolId = binding.Ucid ?? binding.ConsumerType,
                        BindingId = binding.BindingId.ToString(),
                        // Gate fired on Binding risk alone (no tool side-effect class on the dispatch path).
                        SideEffectClass = null,
                        Risk = RiskToLedgerValue(binding.Risk),
                        // Preserve the original args so the confirmed re-dispatch reproduces the request.
                        ArgsJson = request.Args is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } a
                            ? a.GetRawText()
                            : "{}",
                        DocumentRef = SessionContentRestore.UsedSourcesOf(_httpContextAccessor?.HttpContext),
                        Title = binding.Ucid ?? binding.ConsumerType,
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            _logger.LogInformation(
                "FR-D1: dispatch suspended for confirmation (sprk_risk={Risk}) — gateId={GateId} bindingId={BindingId} " +
                "consumerType={ConsumerType} tenant={TenantId} session={SessionId}. Action NOT executed.",
                binding.Risk, gateId, binding.BindingId, binding.ConsumerType, request.TenantId, request.SessionId);

            // Present the suggestion-that-launches: a chip that re-dispatches THIS binding carrying the
            // original args verbatim + the confirm token. The user's explicit click IS the confirmation.
            yield return AnalysisChunk.FromChips(new[] { BuildConfirmChip(binding, gateId, request.Args) });
            yield break;
        }

        // Both executor legs (prompted / coded) produce the output JsonElement + its grounding source
        // refs, then join the SAME store-before-render tail (OutputRouter.RouteToStoredSessionAsync) below — one ledger
        // write, one render boundary, regardless of ActionKind (ADR-039 / ADR-040).
        JsonElement output;
        IReadOnlyList<string> sourceRefs = Array.Empty<string>();
        // Set for a run over the text of session files only.
        IReadOnlyList<string>? sourceFiles = null;
        IReadOnlyList<string>? fileNotes = null;

        if (binding.ActionKind == ActionKind.Coded)
        {
            // ── Coded leg (E-30 / ADR-043 §4): a registered ICodedWorkflow fulfils the coded Action —
            // the reserved front door the future Action Engine plugs into (engine internals stay behind
            // ICodedWorkflow.ExecuteAsync). Resolution is closed-catalog: the Action's sprk_workflowclass
            // MUST name a registered workflow — unknown/missing refs reject loud (ADR-039, no fallback).
            // Self-contained workflows read their inputs from the operand args (CodedWorkflowContext.
            // ArgumentsJson = the dispatch args verbatim); they do NOT use the prompted ContextBinder
            // grounding. The workflow's result serializes to the output JsonElement the router stores.
            var workflowClassRef = binding.WorkflowClass;
            if (string.IsNullOrWhiteSpace(workflowClassRef))
            {
                throw new DispatchRejectedException(
                    DispatchRejectedException.ActionKindUnsupported,
                    StatusCodes.Status422UnprocessableEntity,
                    $"Binding {binding.BindingId} targets a coded Action but declares no sprk_workflowclass; " +
                    "a coded dispatch requires a registered workflow class ref (ADR-039 closed catalog).");
            }

            var workflow = _codedWorkflows.GetWorkflow(workflowClassRef)
                ?? throw new DispatchRejectedException(
                    DispatchRejectedException.ActionKindUnsupported,
                    StatusCodes.Status422UnprocessableEntity,
                    $"Binding {binding.BindingId} names coded workflow class '{workflowClassRef}', which is not " +
                    $"in the coded-workflow registry (registered: {string.Join(", ", _codedWorkflows.GetRegisteredWorkflowClassRefs())}). " +
                    "Fix the Action row or the registration — there is no fallback (ADR-039).");

            string? codedError = null;
            JsonElement codedOutput = default;
            run.Begin(PlaybookRunKind.Coded, binding, action.Id, session.HostContext, request.CorrelationId, _timeProvider.GetUtcNow());
            try
            {
                var result = await workflow
                    .ExecuteAsync(
                        new CodedWorkflowContext
                        {
                            ArgumentsJson = request.Args is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } a
                                ? a.GetRawText()
                                : "{}",
                            UserId = null,
                            ActingUserEmail = request.ActingUserEmail,
                            // Task 032b: the host record comes from the session the server holds, never from the
                            // dispatch args, so a workflow cannot be pointed at another record by its caller or the model.
                            HostRecord = ToCodedHostRecord(session.HostContext),
                        },
                        cancellationToken)
                    .ConfigureAwait(false);

                codedOutput = SerializeWorkflowResult(result, workflowClassRef);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "SessionDispatchOrchestrator: coded workflow '{WorkflowClass}' failed for binding {BindingId} action {ActionId}. TenantId={TenantId} SessionId={SessionId}",
                    workflowClassRef, binding.BindingId, action.Id, request.TenantId, request.SessionId);
                codedError = "The action failed. Please try again.";
                run.Fail(_timeProvider.GetUtcNow());
            }

            _aiTelemetry.RecordCapabilityInvocation(
                request.TenantId,
                userId: null,
                entryPath: Sprk.Bff.Api.Telemetry.AiMeteringContext.EntryPathCoded,
                capability: binding.Ucid ?? binding.ConsumerType,
                outcome: codedError is null ? "success" : "failed");

            if (codedError is not null)
            {
                yield return AnalysisChunk.FromError(codedError);
                yield break;
            }

            output = codedOutput;
        }
        else
        {
            // ── ADR-043 (E-10) input resolution: ContextBinder resolves the Action's DECLARED inputs into
            // grounding context (ContextEnvelope) + the typed operand, and writes the ContextEnvelope
            // fingerprint (task-038's dark seam, now live; ADR-040 store-before-render; NFR-07 ids/counts).
            // The operand branch is deterministic over the declared schema (ADR-039): an Action declaring a
            // structured operand (selectionText/changesText/documentText arg, or a ledger_resolution
            // reference — e.g. the compose actions) resolves from the dispatch args WITHOUT session files;
            // otherwise the shipped file/`## Document` path runs unchanged (non-regression).
            // ai-advanced-capabilities-agreements-r1 task 021 (FR-08 pack binding): when the dispatch
            // args carry a `subDomain` (the interactive orientation gate's classified/confirmed
            // sprk_agreementtype.sprk_key), resolve its sprk_knowledgepackref via the SAME registry
            // reader task 020 built for the classifier, and scope THIS run's reference grounding to
            // that pack (LinearRunContext.KnowledgeSourceIds) — fixing the task-003 finding that
            // ActionRunner searched the whole spaarke-rag-references corpus regardless of the
            // classified type. Additive + fail-open: no `subDomain` arg, no reader registered (compound
            // AI gate off), no matching row, or a registry read failure all degrade to the pre-021
            // unscoped behavior — never blocks or fails the dispatch.
            IReadOnlyList<string>? knowledgeSourceIds = null;
            var requestedSubDomain = TryReadSubDomain(request.Args);
            if (!string.IsNullOrWhiteSpace(requestedSubDomain) && _agreementTypeRegistryReader is not null)
            {
                try
                {
                    var registryRows = await _agreementTypeRegistryReader
                        .GetRowsAsync(cancellationToken)
                        .ConfigureAwait(false);
                    var matchedRow = registryRows.FirstOrDefault(r =>
                        string.Equals(r.Key, requestedSubDomain, StringComparison.OrdinalIgnoreCase));
                    if (matchedRow is not null && !string.IsNullOrWhiteSpace(matchedRow.KnowledgePackRef))
                    {
                        knowledgeSourceIds = new[] { matchedRow.KnowledgePackRef! };
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "SessionDispatchOrchestrator: sprk_agreementtype registry lookup failed for " +
                        "subDomain={SubDomain}; running unscoped (whole-corpus grounding). binding={BindingId}",
                        requestedSubDomain, binding.BindingId);
                }
            }

            var runContext = new LinearRunContext
            {
                ConsumerType = binding.ConsumerType,
                CorrelationId = request.CorrelationId,
                TenantId = request.TenantId,
                KnowledgeSourceIds = knowledgeSourceIds,
            };

            // The context fingerprint + the output entry share the turn ordinal (max prior output turn + 1),
            // so the "context selected" leg is anchored to the turn it grounds. The ordinal of the SessionOutput below is
            // allocated when it is stored.
            var contextTurn = (session.Outputs is { Count: > 0 } ? session.Outputs.Max(o => o.Turn) : 0) + 1;
            var conversationTail = ConversationContextProducer.BuildConversationTail(session);

            BoundInputs boundInputs;

            if (_contextBinder.HasStructuredOperand(binding.InputSchemaJson, request.Args))
            {
                // ── Structured-operand path (args-text / ledger_resolution — the compose-B2 shape). No
                // session files are required; the no-file hard stop is relaxed. ContextBinder resolves the
                // declared operand (and, for ledger_resolution, a prior SessionOutput by reference — ADR-040).
                if (await IsReferencedRowHeldBackAsync(session, request.Args, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogInformation(
                        "SessionDispatchOrchestrator: the referenced output is held back; binding {BindingId} action {ActionId} not run. TenantId={TenantId} SessionId={SessionId}",
                        binding.BindingId, action.Id, request.TenantId, request.SessionId);
                    yield return AnalysisChunk.FromError(InputsNotResolvedMessage);
                    yield break;
                }

                BoundInputs? bound = null;
                string? bindError = null;
                try
                {
                    bound = await _contextBinder
                        .BindAsync(
                            new ContextBindingRequest
                            {
                                InputSchemaJson = binding.InputSchemaJson,
                                Args = request.Args,
                                LedgerOutputs = session.Outputs,
                                ConversationTail = conversationTail,
                                // Task 053 (FR-B-04): the host record makes the envelope feature-complete
                                // (Business host-identity + Record memory refs). Id-only shape — no lazy
                                // name fetch here; deterministic + pinned. Prompts are UNCHANGED (the
                                // executor renders the operand only; the envelope feeds fingerprint/counts).
                                HostEntityType = session.HostContext?.EntityType,
                                HostEntityId = session.HostContext?.EntityId,
                                HostEntityName = session.HostContext?.EntityName,
                                TenantId = request.TenantId,
                                SessionId = request.SessionId,
                                Turn = contextTurn,
                            },
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // A dangling / truncated ledger_resolution reference (ADR-040) or a malformed operand
                    // surfaces here — loud, never a silent fallback. Identifiers only (NFR-07).
                    _logger.LogError(ex,
                        "SessionDispatchOrchestrator: input resolution failed for binding {BindingId} action {ActionId}. TenantId={TenantId} SessionId={SessionId}",
                        binding.BindingId, action.Id, request.TenantId, request.SessionId);
                    bindError = InputsNotResolvedMessage;
                }

                if (bindError is not null)
                {
                    yield return AnalysisChunk.FromError(bindError);
                    yield break;
                }

                boundInputs = bound!;
            }
            else
            {
                // ── File-operand path: the shipped summarize behavior, unchanged. Resolve session files,
                // probe for manifest readiness, fetch text, then bind the file as a `## Document` operand.
                boundInputs = default!;
                var fileBind = await ResolveFileOperandAsync(
                    request, session, binding, requestedFileIds, conversationTail, contextTurn, cancellationToken)
                    .ConfigureAwait(false);

                if (fileBind.Error is not null)
                {
                    yield return AnalysisChunk.FromError(fileBind.Error, fileBind.ErrorCode);
                    yield break;
                }

                boundInputs = fileBind.Inputs!;
                // The manifest readiness probe may have refreshed the session: the run is made from the one its files were
                // resolved in. The result belongs to the session it started from too.
                SessionContentRestore.UseSources(_httpContextAccessor?.HttpContext, [SessionLedger.DocumentRefOf(session)]);
                session = fileBind.Session;
                sourceRefs = fileBind.SourceRefs;
                (sourceFiles, fileNotes) = (fileBind.SourceFiles, fileBind.FileNotes);
            }

            // ai-advanced-capabilities-nda-r1 task 011 (corrected by the task-011 quality-gate fix bundle):
            // compose the per-request tier override (if any) OVER the resolved Binding's STORED override,
            // falling back to the freshly-fetched `action.ModelTier` (from `_scopeResolver.GetActionAsync`
            // just above) rather than the Binding's own `EffectiveModelTier`/`ActionModelTier`. The Binding
            // comes from ConsumerRoutingService, which caches with a TTL (up to 5 min) — its `ActionModelTier`
            // snapshot can go stale relative to the Action row fetched fresh on THIS request. Using
            // `binding.ModelTierOverride` (the Binding's own maker-set override, not derived from the
            // Action) avoids that staleness while preserving the same precedence: request override, then
            // Binding override, then the Action's own (fresh) default tier. Substituting onto a COPY of
            // `action` keeps ModelTierDeploymentResolver (inside ActionRunner) the ONE resolver — no second
            // routing mechanism (ADR-039). When both overrides are unset this is a no-op (`effectiveAction`
            // reference-equals `action`'s values) — byte-identical to pre-task-011 behavior.
            //
            // ai-advanced-capabilities-agreements-r1 task 070 (UAT2 review-depth selector): a per-run
            // "review depth" choice carried in dispatch args (`slots.reviewDepth: 'quick'|'thorough'` — a
            // CLOSED, client-authored INTENT, never a model/deployment name — ADR-039) resolves to its OWN
            // tier override, composed into the SAME precedence chain ABOVE the maker-set Binding override
            // and the Action's own catalog default (this is a genuine per-run user choice made on the
            // review kick-off UI, so it wins over static config) but BELOW `request.ModelTierOverride` (the
            // Assistant's separate global runtime picker, task 011 — a different UI surface that in
            // practice never fires alongside a `reviewDepth` arg, but stays the outermost override if it
            // ever does). `ModelTierDeploymentResolver` (inside ActionRunner) remains the ONE tier ->
            // deployment resolver — this only decides WHICH tier intent applies for this run. A dispatch
            // that never carries `reviewDepth` (every non-review Binding, and every pre-070 caller) computes
            // null here and is byte-identical to pre-070 behavior.
            var reviewDepthModelTier = ResolveReviewDepthModelTierOverride(TryReadReviewDepth(request.Args));
            var effectiveModelTier = request.ModelTierOverride ?? reviewDepthModelTier ?? binding.ModelTierOverride ?? action.ModelTier;
            var effectiveAction = effectiveModelTier != action.ModelTier
                ? action with { ModelTier = effectiveModelTier }
                : action;

            output = default;
            string? llmError = null;
            run.Begin(PlaybookRunKind.Prompted, binding, action.Id, session.HostContext, request.CorrelationId, _timeProvider.GetUtcNow());
            try
            {
                if (_advisoryRunner is not null && effectiveAction.GroundedToolAllowList.Count > 0)
                {
                    // ── FR-01/FR-02 (task 012): ADVISORY grounded-recommend tier ─────────────────────
                    // The resolved Action opts in via a non-empty groundedToolAllowList (task 010, the
                    // materialized advisory routing signal) → run a NESTED bounded agent turn that mounts
                    // ONLY those grounded READ tools (task-011 PreFilter) over the caller's OBO identity
                    // and assembles the drained, cited narration into the stored payload (ADR-040
                    // store-before-render). The Action was already selected by binding id — deterministic;
                    // the ONE probabilistic decider stays the top-level Text-path turn (ADR-039). A null
                    // runner (hand-built test orchestrator) falls through to the linear ActionRunner below.
                    output = await _advisoryRunner
                        .RunAsync(effectiveAction, session, request, cancellationToken)
                        .ConfigureAwait(false);
                    // This runner is not given the file text.
                    (sourceFiles, fileNotes) = (null, null);
                }
                else
                {
                    output = await _actionRunner
                        .RunAsync(effectiveAction, boundInputs, runContext, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "SessionDispatchOrchestrator: prompted executor failed for binding {BindingId} action {ActionId}. TenantId={TenantId} SessionId={SessionId}",
                    binding.BindingId, action.Id, request.TenantId, request.SessionId);
                llmError = "The AI action failed. Please try again.";
                run.Fail(_timeProvider.GetUtcNow());
            }

            // FR-P4-05 per-tenant metering (task 054): one capability-invocation increment at THE dispatch
            // seam — covers chip clicks, the loop's BindingCapabilityTool, gate resolution, and /summarize.
            _aiTelemetry.RecordCapabilityInvocation(
                request.TenantId,
                userId: null,     // ambient scope
                entryPath: null,  // ambient scope (default "click")
                capability: binding.Ucid ?? binding.ConsumerType,
                outcome: llmError is null ? "success" : "failed");

            if (llmError is not null)
            {
                yield return AnalysisChunk.FromError(llmError);
                yield break;
            }
        }

        run.Produced(_timeProvider.GetUtcNow());

        // ── Task 013 part 3 (D-013-01): smart pre-seed. When the resolved Binding routes to a client-owned
        // surface launch, resolve the drafted closed-set LABELS (practice_area / matter_type) to record ids
        // via the deterministic resolver (010) and merge them into the payload as `resolvedLookups` BEFORE
        // the ledger write — the router stores an opaque payload it never parses (ADR-040), and the launched
        // wizard pre-selects dropdowns from the enriched slot (ADR-039: the LLM never authored the closed-set
        // value; the resolver did). Optional dependency + quiet no-op (ADR-032): null enricher, a non-launch
        // disposition, an unmapped consumer-type, or any resolve failure leaves `output` unchanged.
        if (_surfaceLaunchEnricher is not null && binding.Disposition == BindingDisposition.SurfaceLaunch)
        {
            output = await _surfaceLaunchEnricher
                .EnrichAsync(binding, output, cancellationToken)
                .ConfigureAwait(false);
        }

        // ── ADR-040 SEAM (FR-P1-02): the universal ledger write BEFORE render. The OutputRouter writes
        // the addressable SessionOutput ({bindingId}@t{n}) through the session store FIRST, then routes
        // by disposition; the terminal chunk below renders FROM the stored entry's payload (render
        // follows store). SourceRefs carry the grounding file ids (identifiers only, NFR-07).
        // `session` is the one the run was made from: the entry belongs to what that session is about, and is added to the
        // session as it is stored now.
        RoutedOutput routed;
        try
        {
            routed = await _outputRouter
                .RouteToStoredSessionAsync(
                    session,
                    binding,
                    output,
                    sourceRefs: sourceRefs,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (DeletedSessionMarker.IsSessionDeleted(ex))
        {
            throw SessionNotFound(request, ex);
        }

        run.Stored(_timeProvider.GetUtcNow());

        // ── FR-P2-03: a successful dispatch of this Binding resolves any pending elicitation gate
        // awaiting it. ONE resolution point at the ONE dispatch seam (ADR-039); marker written BEFORE
        // the terminal chunk renders (ADR-040).
        await _pendingPlanManager
            .ResolveElicitationOnDispatchAsync(
                request.TenantId, request.SessionId, binding.BindingId, cancellationToken)
            .ConfigureAwait(false);

        // ── FR-A1-10 / D-F5 (task 039): explicit render-boundary assertion — the terminal chunk is built
        // EXCLUSIVELY from the entry ProgressiveRenderGuard confirms was actually written to the ledger
        // (ADR-040 storage-precedes-rendering), never from the pre-store `output` local above.
        var storedEntry = ProgressiveRenderGuard.EnsureStored(routed.Entry);
        // Task 013: surface the dispatch metadata (disposition + consumertype) on the terminal chunk so a
        // surface_launch dispatch is actionable client-side. The disposition is the ledger value; the
        // consumertype MUST be the Binding's sprk_consumertype (e.g. "create-matter") — the key the CLIENT
        // launch registry (surfaceLaunchRegistry.ts, keyed by sprk_consumertype) resolves to a surface.
        // BUGFIX (assistant-enhancements-r1 UAT 2026-07-17): this previously emitted storedEntry.UcId
        // (= sprk_ucid ?? sprk_consumertype). The original comment assumed UcId == ConsumerType, but a
        // Binding with a distinct sprk_ucid (e.g. create-matter's "UC-B-6") made the client receive
        // "UC-B-6", which has no registry entry → resolveSurfaceLaunch() returned undefined → the wizard
        // never opened (silent launched:false). Emit binding.ConsumerType so BOTH the text/agent path
        // (BindingCapabilityTool → surface_launch SSE) and the chip/Click path (dispatchConsumer) route.
        yield return DeserializeResultChunk(
            storedEntry.Payload.GetRawText(),
            disposition: storedEntry.Disposition,
            consumerType: binding.ConsumerType) with
        {
            SourceFiles = sourceFiles,
            FileNotes = fileNotes,
        };

        // ── Next-step chips: the dispatched Binding's curated sprk_chiptransitions follow the terminal
        // complete chunk so the conversation surface always shows the CURRENT next steps.
        var transitionChips = BuildTransitionChips(binding);
        if (transitionChips.Count > 0)
        {
            yield return AnalysisChunk.FromChips(transitionChips);
        }
    }

    /// <summary>The session is not there, at the start or when the result is saved: the endpoints answer it with 404.</summary>
    private static InvalidOperationException SessionNotFound(SessionDispatchRequest request, Exception? inner = null) =>
        new($"Chat session '{request.SessionId}' not found for tenant '{request.TenantId}'.", inner);

    /// <summary>
    /// Whether <paramref name="args"/> name an output of the session ledger that the person may not have now, by the same
    /// decision as the turn's prompt and <c>GET /compose-outputs</c>. Only the named row is checked.
    /// </summary>
    private async Task<bool> IsReferencedRowHeldBackAsync(ChatSession session, JsonElement? args, CancellationToken cancellationToken)
    {
        if (args is not { ValueKind: JsonValueKind.Object } members
            || !ContextBinder.TryReadLedgerResolutionKey(members, out var key)
            || session.Outputs?.FirstOrDefault(output => string.Equals(output.Key, key, StringComparison.Ordinal)) is not { } row)
        {
            return false;
        }

        var heldBack = await SessionContentRestore
            .HeldBackRowsAsync(_httpContextAccessor?.HttpContext, session, [row], _logger, cancellationToken)
            .ConfigureAwait(false);
        return heldBack.Count > 0;
    }

    /// <summary>
    /// #4635: writes the run's one <c>sprk_playbookrun</c> row, when it ended. Written once (no row at the start): a chat run lives inside
    /// its request, so a second write would only add volume (#3179); a process that dies mid-run leaves no row. Nothing is written for a
    /// dispatch that never reached an executor (rejected, waiting for confirmation, inputs not resolved). Ids, kind, state, times and a
    /// reason code only: never the arguments, which can carry document text (ADR-015). Never throws and never changes the dispatch's
    /// outcome; each of its two calls is bounded by <see cref="PlaybookRunRecordStore.WriteBudget"/>.
    /// </summary>
    private async Task RecordRunAsync(DispatchRun run, bool cancelled)
    {
        if (_runRecords is null || run.Record is not { } started)
        {
            return;
        }

        var (state, errorCode) = run.Outcome(cancelled);
        var record = started with
        {
            State = state,
            ErrorCode = errorCode,
            // Two callers (BindingCapabilityTool, the confirm route) send no correlation id; the trace id is what the other two send.
            CorrelationId = started.CorrelationId ?? _httpContextAccessor?.HttpContext?.TraceIdentifier,
            CompletedAt = run.EndedAt ?? _timeProvider.GetUtcNow(),
            TriggeredBy = await ResolveStarterAsync(started.RunId).ConfigureAwait(false),
        };
        await _runRecords.TryWriteRunAsync(record, "chat-dispatch", _logger).ConfigureAwait(false);
    }

    /// <summary>The signed-in caller's Dataverse user, or null when it does not resolve (the row is still written, with no starter).
    /// The dispatch's own token is not used: it may be the cancelled one.</summary>
    private async Task<Guid?> ResolveStarterAsync(Guid runId)
    {
        if (_callerResolver is null)
        {
            return null;
        }

        try
        {
            using var bound = new CancellationTokenSource(PlaybookRunRecordStore.WriteBudget);
            var starter = await _callerResolver
                .ResolveAsync(_httpContextAccessor?.HttpContext?.User, bound.Token)
                .WaitAsync(PlaybookRunRecordStore.WriteBudget)
                .ConfigureAwait(false);
            return starter.IsResolved && Guid.TryParse(starter.SystemUserId, out var id) ? id : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Chat dispatch run recorded without its starter - RunId: {RunId}, ErrorType: {ErrorType}",
                runId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>#4635: what one dispatch's run row will say. Empty until an executor starts.</summary>
    private sealed class DispatchRun
    {
        private bool _failed;
        private bool _produced;
        private bool _stored;

        public PlaybookRunRecord? Record { get; private set; }

        public DateTimeOffset? EndedAt { get; private set; }

        public void Begin(
            PlaybookRunKind kind, Binding binding, Guid actionId, ChatHostContext? host, string? correlationId, DateTimeOffset now) =>
            Record = new PlaybookRunRecord
            {
                RunId = Guid.NewGuid(),
                Kind = kind,
                TriggerSource = PlaybookRunTriggerSource.Person,
                State = PlaybookRunState.Running,
                StartedAt = now,
                CorrelationId = correlationId,
                // The session carries the short entity form ("matter"); the row holds the table's logical name.
                Regarding = ToCodedHostRecord(host) is { } record
                    ? new PlaybookRunRegarding(DataverseSearchDataHandler.ToTableLogicalName(record.EntityType), record.RecordId)
                    : null,
                ActionId = actionId,
                BindingId = binding.BindingId,
            };

        public void Fail(DateTimeOffset now) => (_failed, EndedAt) = (true, now);

        public void Produced(DateTimeOffset now) => (_produced, EndedAt) = (true, now);

        public void Stored(DateTimeOffset now) => (_stored, EndedAt) = (true, now);

        /// <summary>The codes <c>DetachedPlaybookRunner</c> writes for a Binding run, so both starts of a Binding read alike.</summary>
        public (PlaybookRunState State, string? ErrorCode) Outcome(bool cancelled) => this switch
        {
            { _stored: true } => (PlaybookRunState.Completed, null),
            { _failed: true } => (PlaybookRunState.Failed, PlaybookRunReasonCodes.Failed),
            _ when cancelled => (PlaybookRunState.Cancelled, PlaybookRunReasonCodes.Cancelled),
            { _produced: true } => (PlaybookRunState.Completed, PlaybookRunReasonCodes.SaveFailed),
            _ => (PlaybookRunState.Failed, PlaybookRunReasonCodes.Failed),
        };
    }

    private static readonly JsonSerializerOptions WorkflowResultSerializerOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Serialize a coded workflow's result into the <see cref="JsonElement"/> the
    /// <see cref="OutputRouter"/> stores as the <c>SessionOutput</c> payload (ADR-040 store-before-render).
    /// A result that is already a <see cref="JsonElement"/> is cloned (detached from any caller-owned
    /// <c>JsonDocument</c> lifetime); anything else is serialized with the shared web options. A null
    /// result is a coded-contract violation — fail loud, never store null. Internal (task 032c): the detached Binding run
    /// (<c>DetachedPlaybookRunner.StartBindingRunAsCallerAsync</c>) serializes its coded result the same way.
    /// </summary>
    internal static JsonElement SerializeWorkflowResult(object? result, string workflowClassRef)
    {
        if (result is null)
        {
            throw new InvalidOperationException(
                $"Coded workflow '{workflowClassRef}' returned null; a coded dispatch must return a " +
                "serializable result object (the SessionOutput payload — ADR-040 stores it before render).");
        }

        if (result is JsonElement element)
        {
            return element.Clone();
        }

        var json = JsonSerializer.Serialize(result, WorkflowResultSerializerOptions);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// Task 032b: the coded leg's <see cref="CodedWorkflowContext.HostRecord"/>, from the session's server-held
    /// <see cref="ChatHostContext"/>. Null when the session has no host, no entity type, or an id that is not a non-empty
    /// GUID (a workflow that needs a host then refuses; one that does not is unaffected). The entity type is passed as the
    /// session carries it (normalized); <see cref="CodedWorkflowHostRecord.IsEntityType"/> compares either form.
    /// </summary>
    internal static CodedWorkflowHostRecord? ToCodedHostRecord(ChatHostContext? hostContext) =>
        hostContext is not null
        && !string.IsNullOrWhiteSpace(hostContext.EntityType)
        && Guid.TryParse(hostContext.EntityId, out var recordId)
        && recordId != Guid.Empty
            ? new CodedWorkflowHostRecord(hostContext.EntityType, recordId)
            : null;

    /// <summary>
    /// Resolve the FILE-operand path (the shipped summarize behavior): the target-file resolution
    /// (explicit fileIds subset → else the session's ACTIVE document → else all files per FR-08;
    /// see <see cref="ResolveTargetFiles"/>), the G-P2
    /// manifest readiness probe, the session-file text fetch, then a <see cref="ContextBinder"/> bind of
    /// the resolved <see cref="DocumentText"/> as a <see cref="OperandChannel.Document"/> operand (writing
    /// the context fingerprint). Extracted from the iterator so it can use try/catch + early returns; the
    /// caller yields <see cref="FileOperandResult.Error"/> as a stream error chunk when present.
    /// </summary>
    private async Task<FileOperandResult> ResolveFileOperandAsync(
        SessionDispatchRequest request,
        ChatSession session,
        Binding binding,
        IReadOnlyList<string>? requestedFileIds,
        IReadOnlyList<LedgerEntryReference> conversationTail,
        int contextTurn,
        CancellationToken cancellationToken)
    {
        // ── File resolution (spaarkeai-compose-r2 "summarize this document" scoping fix):
        // explicit args subset always wins; else scope to the session's ACTIVE document when
        // one is registered; else the full session manifest (FR-08 default-all). Every Compose
        // open-path registers session.ActiveDocument (most-recent-wins), so "summarize this
        // document" with no explicit fileIds targets the tab the user is looking at, not every
        // file in the session.
        var uploadedFiles = session.UploadedFiles ?? Array.Empty<ChatSessionFile>();
        var activeSessionFileId = session.ActiveDocument?.SessionFileId;
        var targetFiles = ResolveTargetFiles(requestedFileIds, uploadedFiles, activeSessionFileId);

        // ── G-P2 UAT round-1 finding 4 (2026-07-06): manifest readiness probe at the
        // ONE dispatch seam (covers the loop's BindingCapabilityTool, chip clicks, and
        // gate-resolve — every caller of DispatchAsync). A fresh upload's manifest write
        // can lag the user's immediate "summarize this document" (upload 202 → manifest
        // write → cache propagation), so requested ids (or the default-all manifest)
        // resolve empty and the capability honestly reports the file as missing.
        // Wait-briefly-or-degrade, IDENTICAL policy + bounds to the Event path's G-P1
        // Defect 3 probe (EventRulesOptions.ReadinessProbe*, ~5s default): re-read the
        // session until requested ids all resolve (explicit subset) or the manifest is
        // non-empty (default-all), then degrade to whatever resolved. Track-B hygiene
        // sweep (R9, task 073): the probe now delays via TimeProvider (per ADR-038 §5 /
        // docs/standards/TEST-ARCHITECTURE.md §4) instead of raw Task.Delay, so tests can
        // deterministically drive the probe with a FakeTimeProvider instead of relying on
        // a zeroed real-world delay.
        if (IsResolutionIncomplete(requestedFileIds, targetFiles))
        {
            for (var attempt = 1; attempt <= _manifestProbeOptions.ReadinessProbeAttempts; attempt++)
            {
                await Task.Delay(
                        TimeSpan.FromMilliseconds(Math.Max(0, _manifestProbeOptions.ReadinessProbeDelayMs)),
                        _timeProvider,
                        cancellationToken)
                    .ConfigureAwait(false);
                var refreshed = await _sessionManager
                    .GetSessionAsync(request.TenantId, request.SessionId, cancellationToken)
                    .ConfigureAwait(false);
                if (refreshed is null)
                {
                    break;
                }
                session = refreshed;
                uploadedFiles = session.UploadedFiles ?? Array.Empty<ChatSessionFile>();
                // Re-read the active-document pointer off the refreshed session — a compose open
                // registration can land in the same window the manifest write does.
                activeSessionFileId = session.ActiveDocument?.SessionFileId;
                targetFiles = ResolveTargetFiles(requestedFileIds, uploadedFiles, activeSessionFileId);
                if (!IsResolutionIncomplete(requestedFileIds, targetFiles))
                {
                    break;
                }
            }

            _logger.LogInformation(
                "SessionDispatchOrchestrator: manifest readiness probe finished — resolved {ResolvedCount} file(s) " +
                "(requested {RequestedCount}, manifest {ManifestCount}). tenant={TenantId} session={SessionId} binding={BindingId}",
                targetFiles.Count, requestedFileIds?.Count ?? 0, uploadedFiles.Count,
                request.TenantId, request.SessionId, binding.BindingId);
        }

        if (targetFiles.Count == 0)
        {
            return new FileOperandResult
            {
                Session = session,
                Error = "No session files were available for this action. Upload a file first, or pass a valid fileId subset.",
                ErrorCode = FilesRequiredErrorCode,
            };
        }

        // ── Session-scoped text fetch — transport failures surface as a stream error chunk.
        SessionFileText textResult = default!;
        string? fetchError = null;
        try
        {
            textResult = await _sessionFileTextSource
                .FetchAsync(request.TenantId, request.SessionId, targetFiles, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "SessionDispatchOrchestrator: session-file text retrieval failed. TenantId={TenantId} SessionId={SessionId} BindingId={BindingId}",
                request.TenantId, request.SessionId, binding.BindingId);
            fetchError = "Failed to retrieve session file content. Please try again.";
        }

        if (fetchError is not null)
        {
            return new FileOperandResult { Session = session, Error = fetchError };
        }

        if (textResult.LeftOutNote is { } leftOutNote)
        {
            return new FileOperandResult { Session = session, Error = leftOutNote };
        }

        if (string.IsNullOrWhiteSpace(textResult.ExtractedText))
        {
            return new FileOperandResult
            {
                Session = session,
                Error = "Session files contained no text to analyze. The RAG index may still be catching up — try again in a few seconds.",
                ErrorCode = FilesWithoutTextErrorCode,
            };
        }

        // ── The resolved file is a `## Document`-channel operand (the shipped path). ContextBinder
        // wraps it + assembles the (context-only) envelope + writes the fingerprint (store-before-render).
        var documentText = new DocumentText
        {
            DocumentId = null,
            FileName = textResult.DisplayName,
            ExtractedText = textResult.ExtractedText,
        };

        var bound = await _contextBinder
            .BindAsync(
                new ContextBindingRequest
                {
                    FileDocument = documentText,
                    ConversationTail = conversationTail,
                    // Task 053 (FR-B-04): feature-complete envelope on the file-operand path too — Business
                    // host-identity + Record memory refs from the host record. Prompts UNCHANGED (the
                    // executor renders the `## Document` operand only).
                    HostEntityType = session.HostContext?.EntityType,
                    HostEntityId = session.HostContext?.EntityId,
                    HostEntityName = session.HostContext?.EntityName,
                    TenantId = request.TenantId,
                    SessionId = request.SessionId,
                    Turn = contextTurn,
                },
                cancellationToken)
            .ConfigureAwait(false);

        var (sourceFiles, fileNotes) = DescribeFiles(targetFiles, textResult.UnusedFiles, uploadedFiles);

        return new FileOperandResult
        {
            Session = session,
            Inputs = bound,
            SourceRefs = targetFiles.Select(f => f.FileId).ToList(),
            SourceFiles = sourceFiles,
            FileNotes = fileNotes,
        };
    }

    /// <summary>
    /// The names of the files whose text is used, and the notes of the files uploaded after the newest of them that the
    /// assistant does not use: going by what the text source found of them in this run, else by the results the session's
    /// entries hold. Starts no check.
    /// </summary>
    private static (IReadOnlyList<string>? SourceFiles, IReadOnlyList<string>? FileNotes) DescribeFiles(
        IReadOnlyList<ChatSessionFile> targetFiles,
        IReadOnlyDictionary<string, SessionFileUse> unusedFiles,
        IReadOnlyList<ChatSessionFile> uploadedFiles)
    {
        var used = targetFiles.Where(f => !unusedFiles.ContainsKey(f.FileId)).ToList();
        if (used.Count == 0)
        {
            return (null, null);
        }

        var newestUsed = used.Max(f => f.UploadedAt);
        var notes = uploadedFiles
            .Where(f => f.UploadedAt > newestUsed)
            .OrderBy(f => f.UploadedAt)
            .Select(f => (f.FileName, Use: unusedFiles.TryGetValue(f.FileId, out var found) ? found : SessionFileTextCheck.UseOf(f)))
            .Where(f => f.Use != SessionFileUse.Allowed)
            .Select(f => SessionFileTextCheck.LeftOutNote(f.FileName, f.Use))
            .ToList();

        return (used.Select(f => f.FileName).ToList(), notes.Count > 0 ? notes : null);
    }

    // Task 053 (FR-B-04): the conversation-tail reference projection moved to
    // ContextSliceProducers.ConversationContextProducer.BuildConversationTail so tail production is
    // single-home (this orchestrator + the interactive ChatEndpoints path both call it).

    /// <summary>Outcome of <see cref="ResolveFileOperandAsync"/>: either resolved <see cref="Inputs"/> or an <see cref="Error"/> to stream.</summary>
    private sealed record FileOperandResult
    {
        /// <summary>The session as (possibly) refreshed by the manifest readiness probe — used for the ledger write.</summary>
        public required ChatSession Session { get; init; }

        /// <summary>The bound inputs when resolution succeeded; null when <see cref="Error"/> is set.</summary>
        public BoundInputs? Inputs { get; init; }

        /// <summary>A user-facing error to stream as an <c>AnalysisChunk.FromError</c>; null on success.</summary>
        public string? Error { get; init; }

        /// <summary>The code of <see cref="Error"/>, when the person can do something about it.</summary>
        public string? ErrorCode { get; init; }

        /// <summary>Grounding file ids for the ledger <c>SourceRefs</c> (identifiers only, NFR-07).</summary>
        public IReadOnlyList<string> SourceRefs { get; init; } = Array.Empty<string>();

        /// <summary>The names of the files whose text is used, for the terminal chunk.</summary>
        public IReadOnlyList<string>? SourceFiles { get; init; }

        /// <summary>The notes of newer files that are not used, for the terminal chunk; null when there is none.</summary>
        public IReadOnlyList<string>? FileNotes { get; init; }
    }

    /// <summary>
    /// Map the Binding's valid <c>sprk_chiptransitions</c> to the unified chip wire shape.
    /// Authored <c>prefill_slots</c> forward verbatim; otherwise NO args are attached so a
    /// follow-up click resolves the file set AT DISPATCH TIME (FR-08 default = the full
    /// CURRENT session manifest). G-P1 UAT round-2 fix (2026-07-06): pre-filling the
    /// dispatched batch's fileIds froze "Summarize again" to the ORIGINAL files — a file
    /// uploaded after the first dispatch was silently excluded.
    /// </summary>
    private static IReadOnlyList<AnalysisChunkChip> BuildTransitionChips(Binding binding)
    {
        var chips = new List<AnalysisChunkChip>();
        foreach (var transition in binding.ChipTransitions)
        {
            if (string.IsNullOrWhiteSpace(transition.TargetBindingId) ||
                string.IsNullOrWhiteSpace(transition.ChipLabel))
            {
                continue;
            }
            chips.Add(new AnalysisChunkChip(
                TargetBindingId: transition.TargetBindingId!,
                Label: transition.ChipLabel!,
                Args: transition.PrefillSlots is { } slots ? (object)slots : null,
                RequiresAttachments: transition.RequiresAttachments == true));
        }
        return chips;
    }

    /// <summary>
    /// Deserialize the STORED ledger payload into the terminal chunk. The discriminator is
    /// summarize-preserving AND compose-lossless (spaarkeai-compose-r2 UAT wire-loss fix):
    /// <list type="bullet">
    ///   <item>A JSON object carrying the <see cref="DocumentAnalysisResult"/> SIGNATURE
    ///     (<c>tldr</c> / <c>entities</c> / <c>keywords</c> — fields present in NO compose
    ///     output schema) is the summarize / document-analysis case: it is coerced to the
    ///     typed <see cref="DocumentAnalysisResult"/> via
    ///     <see cref="AnalysisChunk.Completed(DocumentAnalysisResult)"/> so the wire shape is
    ///     BYTE-IDENTICAL to the shipped summarize contract (DAR defaults + top-level
    ///     <c>summary</c>). The section-keyed client bridge (dispatchConsumer.ts) is unchanged.</item>
    ///   <item>ANY OTHER JSON object (compose actions — <c>explanation</c>/<c>keyConcepts</c>,
    ///     <c>matches</c>/<c>overallRisk</c>, <c>changes</c>, ... — or any future non-DAR
    ///     disposition) is passed THROUGH verbatim via <see cref="AnalysisChunk.CompletedRaw"/>,
    ///     so its fields survive on the wire at <c>result</c> for the client's shape-detecting
    ///     formatter (composeResultFormat.ts). BEFORE this fix every such payload was coerced to
    ///     DocumentAnalysisResult, and System.Text.Json silently dropped its unknown properties →
    ///     the client received an EMPTY DAR blob instead of prose.</item>
    ///   <item>A non-object payload (array/scalar) or unparseable content degrades to a text
    ///     completion — the client always sees a terminal <c>complete</c> chunk, never a silent EOF.</item>
    /// </list>
    /// </summary>
    private static AnalysisChunk DeserializeResultChunk(
        string jsonContent,
        string? disposition = null,
        string? consumerType = null)
    {
        var chunk = BuildResultChunk(jsonContent);

        // ── Task 013: attach the dispatch metadata to the terminal `complete` chunk. Additive +
        // JsonIgnore-when-null (email-r4 / daily-update-r5 unaffected). The disposition IS the server's
        // routing decision (ADR-039); the client branches `surface_launch` → the pre-seeded launch
        // (task 012 launchSurface) with NO second intent mechanism — it only reads what the server decided.
        return (disposition is null && consumerType is null)
            ? chunk
            : chunk with { Disposition = disposition, ConsumerType = consumerType };
    }

    /// <summary>Builds the terminal chunk from the stored payload (disposition metadata is applied by the caller).</summary>
    private static AnalysisChunk BuildResultChunk(string jsonContent)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonContent);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (IsDocumentAnalysisShape(root))
                {
                    // Summarize / document-analysis consumer: coerce to the typed DAR so the wire
                    // shape (incl. DAR defaults + the top-level `summary`) is unchanged. The payload
                    // already IS the DAR shape, so this round-trips losslessly (non-regression).
                    var dar = JsonSerializer.Deserialize<DocumentAnalysisResult>(jsonContent);
                    if (dar is not null)
                    {
                        dar.ParsedSuccessfully = true;
                        return AnalysisChunk.Completed(dar);
                    }
                }

                // Compose / other capability output: pass the payload THROUGH verbatim (clone so it
                // outlives this JsonDocument's using-scope). The compose fields reach the client at
                // `result` intact — the coercion that stripped them is gone.
                return AnalysisChunk.CompletedRaw(root.Clone());
            }
        }
        catch (JsonException)
        {
            // Graceful degrade — schema-constrained output should parse; drift falls back
            // to a text completion rather than a dead stream.
        }
        return AnalysisChunk.Completed(jsonContent);
    }

    /// <summary>
    /// Whether a terminal ledger payload object carries the <see cref="DocumentAnalysisResult"/>
    /// SIGNATURE — i.e. at least one of <c>tldr</c> / <c>entities</c> / <c>keywords</c>. These three
    /// fields are unique to the summarize / document-analysis output schema and appear in NONE of the
    /// five compose output schemas (compose-explain-clause, compose-compare-to-playbook,
    /// compose-draft-alternative, compose-summarize-word-changes, compose-defined-terms), so this is
    /// an unambiguous discriminator. Deliberately does NOT key on <c>summary</c> alone: the
    /// compose-summarize-word-changes schema also has a <c>summary</c> field, and treating that as DAR
    /// would strip its <c>changes[]</c> — the very wire-loss this fix removes.
    /// </summary>
    private static bool IsDocumentAnalysisShape(JsonElement root) =>
        root.TryGetProperty("tldr", out _)
        || root.TryGetProperty("entities", out _)
        || root.TryGetProperty("keywords", out _);

    /// <summary>
    /// The dispatch-args member carrying the sprk_risk confirmation-gate token on a confirm-click
    /// re-dispatch (task 021). Kept as a constant so the suspend-side chip author and the resume-side
    /// reader cannot drift. THIS boundary owns the parse; the client forwards it verbatim (ADR-039).
    /// </summary>
    internal const string ConfirmGateArgKey = "confirmGateId";

    /// <summary>
    /// Tolerant extraction of the task-021 confirmation-gate token (<c>confirmGateId</c> string) from
    /// the dispatch args. Absent / null / non-string degrades to null (no confirm in flight) — arg
    /// parsing never throws for shape drift.
    /// </summary>
    internal static string? TryReadConfirmGateId(JsonElement? args)
    {
        if (args is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }
        if (!obj.TryGetProperty(ConfirmGateArgKey, out var el) || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        var value = el.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// ai-advanced-capabilities-agreements-r1 task 021 (FR-08 pack binding): reads an optional
    /// <c>subDomain</c> arg (the classified/confirmed <c>sprk_agreementtype.sprk_key</c>, e.g.
    /// <c>"nda"</c>) forwarded by the interactive orientation gate's review dispatch. Mirrors
    /// <see cref="TryReadConfirmGateId"/>'s shape exactly. Absent/malformed → null (every dispatch
    /// that does not carry this key, i.e. every pre-021 caller, is unaffected).
    /// </summary>
    internal static string? TryReadSubDomain(JsonElement? args)
    {
        if (args is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }
        if (!obj.TryGetProperty("subDomain", out var el) || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        var value = el.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// ai-advanced-capabilities-agreements-r1 task 070 (UAT2 review-depth selector): reads an optional
    /// <c>reviewDepth</c> arg (the closed client intent <c>"quick"|"thorough"</c>) forwarded by the
    /// review kick-off UI's depth choice. Mirrors <see cref="TryReadSubDomain"/>'s shape exactly.
    /// Absent/malformed → null (every dispatch that does not carry this key, i.e. every non-review
    /// Binding and every pre-070 caller, is unaffected) — the CALLER (<see cref="ResolveReviewDepthModelTierOverride"/>)
    /// owns the closed-set validation; this boundary only extracts the raw string, never throws.
    /// </summary>
    internal static string? TryReadReviewDepth(JsonElement? args)
    {
        if (args is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }
        if (!obj.TryGetProperty("reviewDepth", out var el) || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        var value = el.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// ai-advanced-capabilities-agreements-r1 task 070: maps the closed <c>reviewDepth</c> client intent
    /// to an <see cref="AiModelTier"/> override for THIS dispatch. <c>"quick"</c> (case-insensitive,
    /// whitespace-tolerant) maps to <see cref="AiModelTier.Standard"/> (the fast/cheap tier);
    /// <c>"thorough"</c> maps EXPLICITLY to <see cref="AiModelTier.Reasoning"/> so the mapping is
    /// self-contained (it does not merely rely on the catalog's own default happening to match) and
    /// reads correctly regardless of how the Action/Binding catalog is configured. Any other value —
    /// absent, malformed, or unrecognized (e.g. a legacy/future client sending something else) —
    /// returns <c>null</c>: server-side "reject/default", never a client-named model or deployment
    /// (ADR-039). A <c>null</c> return here means "no override" — the dispatch falls through to the
    /// existing Binding/Action tier precedence, the safe default.
    /// </summary>
    internal static AiModelTier? ResolveReviewDepthModelTierOverride(string? reviewDepth) =>
        reviewDepth?.Trim().ToLowerInvariant() switch
        {
            "quick" => AiModelTier.Standard,
            "thorough" => AiModelTier.Reasoning,
            _ => null,
        };

    /// <summary>
    /// Maps the Binding's <see cref="BindingRisk"/> to the ledger/audit wire vocabulary
    /// (<c>none | confirm-when-uncertain | always-confirm</c>) recorded on the suspended
    /// <see cref="PendingInvocation.Risk"/> + its <c>SessionGate</c> marker (NFR-07 identifiers only).
    /// </summary>
    private static string RiskToLedgerValue(BindingRisk risk) => risk switch
    {
        BindingRisk.AlwaysConfirm => "always-confirm",
        BindingRisk.ConfirmWhenUncertain => "confirm-when-uncertain",
        _ => "none",
    };

    /// <summary>
    /// Builds the task-021 "suggestion-that-launches" confirmation chip: it re-dispatches THIS Binding
    /// carrying the ORIGINAL args verbatim PLUS the confirm token (<see cref="ConfirmGateArgKey"/>). The
    /// client forwards chip args verbatim as the next dispatch's args (ADR-039 — it never interprets
    /// them); THIS boundary reads the token back on the re-dispatch to consume the pending gate.
    /// </summary>
    private static AnalysisChunkChip BuildConfirmChip(Binding binding, string gateId, JsonElement? originalArgs)
    {
        var chipArgs = originalArgs is { ValueKind: JsonValueKind.Object } obj
            ? JsonNode.Parse(obj.GetRawText())!.AsObject()
            : new JsonObject();
        chipArgs[ConfirmGateArgKey] = gateId;

        return new AnalysisChunkChip(
            TargetBindingId: binding.BindingId.ToString(),
            Label: $"Confirm: {binding.ConsumerType}",
            Args: chipArgs,
            RequiresAttachments: false);
    }

    /// <summary>
    /// Tolerant extraction of the P1 <c>fileIds</c> arg (string array). Missing /
    /// null / wrong-shape members degrade to "no explicit subset" (FR-08 default-all)
    /// — arg parsing must never throw for shape drift; only the NFR-02 cap throws.
    /// </summary>
    internal static IReadOnlyList<string>? TryReadFileIds(JsonElement? args)
    {
        if (args is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }
        if (!obj.TryGetProperty("fileIds", out var fileIdsEl) || fileIdsEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var ids = new List<string>();
        foreach (var item in fileIdsEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var id = item.GetString();
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id!);
                }
            }
        }
        return ids.Count > 0 ? ids : null;
    }

    /// <summary>
    /// Whether file resolution is INCOMPLETE for readiness-probe purposes (finding 4):
    /// an explicit subset that did not fully resolve against the manifest, or a
    /// default-all request against an empty manifest (a just-uploaded file may not be
    /// visible yet). Pure predicate — same completeness rule the Event path applies.
    /// </summary>
    private static bool IsResolutionIncomplete(
        IReadOnlyList<string>? requestedFileIds,
        IReadOnlyList<ChatSessionFile> targetFiles)
        => requestedFileIds is { Count: > 0 }
            ? targetFiles.Count < requestedFileIds.Count
            : targetFiles.Count == 0;

    /// <summary>
    /// Resolve the effective target files. The default targets the session's ACTIVE document
    /// when one is set; it falls back to all files only when no active document is registered
    /// (FR-08); explicit fileIds are always honored. Three-way rule:
    /// <list type="number">
    ///   <item>Explicit <paramref name="requestedFileIds"/> (Count &gt; 0) → the subset filtered
    ///     against the session manifest (unknown ids ignored). UNCHANGED.</item>
    ///   <item>No explicit ids AND <paramref name="activeSessionFileId"/> non-empty → scope to
    ///     THAT single file: the manifest entry whose <see cref="ChatSessionFile.FileId"/> equals
    ///     it (a 1-element list), or an EMPTY list when it is not in the manifest yet (so the
    ///     G-P2 readiness probe <see cref="IsResolutionIncomplete"/> waits for the manifest write).
    ///     This is the "summarize this document" scoping fix — the default no longer summarizes
    ///     every file in the session.</item>
    ///   <item>No explicit ids AND no active document → the full manifest (FR-08 default-all).
    ///     UNCHANGED.</item>
    /// </list>
    /// </summary>
    private static IReadOnlyList<ChatSessionFile> ResolveTargetFiles(
        IReadOnlyList<string>? requestedFileIds,
        IReadOnlyList<ChatSessionFile> uploadedFiles,
        string? activeSessionFileId)
    {
        // (1) Explicit subset — filter against the manifest (unknown ids ignored). UNCHANGED.
        if (requestedFileIds is { Count: > 0 })
        {
            return uploadedFiles
                .Where(f => requestedFileIds.Contains(f.FileId, StringComparer.Ordinal))
                .ToList();
        }

        // (2) No explicit subset but an ACTIVE document is set — scope to that single file.
        //     A one-element list when it is already in the manifest, else an empty list (the
        //     probe treats empty as incomplete for the default case and waits for the write).
        if (!string.IsNullOrEmpty(activeSessionFileId))
        {
            return uploadedFiles
                .Where(f => string.Equals(f.FileId, activeSessionFileId, StringComparison.Ordinal))
                .ToList();
        }

        // (3) No explicit subset AND no active document — full manifest (FR-08 default-all).
        return uploadedFiles;
    }
}

/// <summary>
/// Request shape consumed by <see cref="SessionDispatchOrchestrator.DispatchAsync"/>.
/// </summary>
/// <param name="TenantId">Tenant ID (ADR-014). Required.</param>
/// <param name="SessionId">Chat session ID (task 004 manifest key). Required.</param>
/// <param name="BindingId">
/// The <c>sprk_playbookconsumer</c> row GUID carried by the clicked chip — the ONLY
/// routing datum (ADR-039 D4). Required (non-empty).
/// </param>
/// <param name="Args">
/// The chip's <c>args</c> forwarded verbatim from the client. P1 vocabulary:
/// <c>fileIds</c> (string array). Unknown members are ignored (the Action's
/// <c>sprk_inputschema</c> owns the future vocabulary). Null = no args.
/// </param>
/// <param name="CorrelationId">Optional correlation ID propagated to the run context (NFR-17).</param>
/// <param name="ActingUserEmail">
/// The acting user's email, resolved from the caller's auth claims at the dispatch endpoint
/// (E-30). Flows to <c>CodedWorkflowContext.ActingUserEmail</c> so a coded workflow can address a
/// NOTIFICATION email to the user server-side (never a client-supplied recipient). Null for the
/// prompted path and for callers that do not resolve it (backward-compatible default).
/// </param>
/// <param name="DispatchUncertain">
/// Task 022 (FR-D2) — the routing-confidence signal for the <c>sprk_risk = Confirm When Uncertain</c>
/// tier, DERIVED FROM THE SINGLE AGENT TURN (never a second scorer/classifier — ADR-039). The CALLER
/// sets it from structural turn context; the gate reads it (a <c>ConfirmWhenUncertain</c> Binding gates
/// ONLY when this is true — see <see cref="PendingPlanManager.RequiresConfirmation"/>). Both R1 entry
/// paths set it <c>false</c> honestly: the Click path is an EXPLICIT user selection of a binding id
/// (maximally confident), and a text-path capability tool-call is a COMMITTED selection by the one
/// decider (genuine ambiguity is resolved UPSTREAM by the agent asking a clarifying question — layer 1,
/// ADR-039's sanctioned decider — and never reaches this dispatch). This is the accurate, shipped
/// uncertainty handling; a firing numeric/multi-call producer is a documented follow-on that drops in
/// behind this seam without a spine change. Default <c>false</c> = confident (backward-compatible).
/// </param>
/// <param name="ModelTierOverride">
/// ai-advanced-capabilities-nda-r1 task 011: per-run tier override selected by the Assistant's runtime
/// model-tier picker. Composes with (does not replace) the ONE tier→deployment resolver
/// (<see cref="Sprk.Bff.Api.Services.Ai.LinearConsumers.ModelTierDeploymentResolver"/>, task 010; single
/// dispatch surface, no second routing mechanism — ADR-039): when set, it wins over the resolved Binding's
/// own <see cref="Binding.ModelTierOverride"/>, which in turn wins over the freshly-fetched Action's
/// default tier (NOT the Binding's cached <see cref="Binding.EffectiveModelTier"/>/<see cref="Binding.ActionModelTier"/>
/// snapshot — ConsumerRoutingService caches the Binding with a TTL, so falling back to the Action row
/// fetched on this request avoids a stale-tier substitution; corrected by the task-011 quality-gate fix
/// bundle). This ephemeral per-request value is never persisted to the <c>sprk_playbookconsumer</c> row.
/// Default <c>null</c> = no override; behavior is byte-identical to pre-task-011 (the Action's own tier
/// governs).
/// </param>
/// <param name="SafetyPerimeter">
/// The answer of the message check of the chat turn that starts this dispatch. A nested turn of the dispatch
/// (<see cref="AdvisoryCapabilityRunner"/>) takes it over. Null when no chat turn starts it, or when the check is switched off.
/// </param>
public sealed record SessionDispatchRequest(
    string TenantId,
    string SessionId,
    Guid BindingId,
    JsonElement? Args,
    string? CorrelationId = null,
    string? ActingUserEmail = null,
    bool DispatchUncertain = false,
    AiModelTier? ModelTierOverride = null,
    SafetyPerimeterSignal? SafetyPerimeter = null);

/// <summary>
/// A Click dispatch that was refused at the catalog-resolution boundary (ADR-039:
/// reject unknown ids with a clean error — no fallback). Thrown BEFORE the first
/// stream chunk; <c>DispatchSessionEndpoint</c> maps it to a ProblemDetails with the
/// stable <see cref="ErrorCode"/> and <see cref="StatusCode"/>.
/// </summary>
public sealed class DispatchRejectedException : Exception
{
    /// <summary>No enabled <c>sprk_playbookconsumer</c> row has the requested id (404).</summary>
    public const string BindingNotFound = "dispatch.binding-not-found";

    /// <summary>The Binding targets a kind the P1 dispatch path cannot execute (422).</summary>
    public const string ActionKindUnsupported = "dispatch.action-kind-unsupported";

    /// <summary>The Binding declares a disposition whose routing leg the dispatch path cannot execute yet (422).</summary>
    public const string DispositionUnsupported = "dispatch.disposition-not-supported";

    /// <summary>Stable machine error code (ADR-019 ProblemDetails extension).</summary>
    public string ErrorCode { get; }

    /// <summary>HTTP status the endpoint maps this rejection to.</summary>
    public int StatusCode { get; }

    public DispatchRejectedException(string errorCode, int statusCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
        StatusCode = statusCode;
    }
}
