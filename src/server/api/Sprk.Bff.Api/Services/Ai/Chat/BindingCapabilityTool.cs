using Sprk.Bff.Api.Api.Filters;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Services.Ai.Chat;

/// <summary>
/// Projects one catalog Binding row (<c>sprk_playbookconsumer</c>) into the
/// agent-turn loop's tool list as a capability tool (FR-P2-01 /
/// ADR-039 loop-as-dispatcher). The function's name is derived deterministically
/// from the Binding's consumer type; its description is the maker-authored
/// <see cref="Binding.ToolDescription"/> (the §6.2 intent surface); its parameter
/// schema is the target Action's <see cref="Binding.InputSchemaJson"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>ONE dispatch protocol (ADR-039)</b>: invocation delegates to the SAME
/// executor stack as the Click path — <see cref="SessionDispatchOrchestrator"/>
/// resolves the Binding BY ID and executes via ActionRunner with the universal
/// ledger write (<see cref="IOutputRouter"/>) BEFORE the terminal chunk
/// (ADR-040 storage-precedes-rendering). The loop choosing this tool IS the
/// text-path dispatch decision; no second intent mechanism exists here — the
/// model picks from the closed, projected catalog and function-calling
/// validation rejects anything unlisted.
/// </para>
/// <para>
/// <b>Catalog-column gating (ADR-039)</b>: which Bindings project is decided by
/// catalog columns only — <c>sprk_tooldescription</c> non-empty (the maker's
/// explicit opt-in to text-path invocation) and <c>sprk_surfaces</c> ∋ the
/// session's surface (applied by <see cref="AgentToolProjection"/>). No
/// tool-name lists anywhere.
/// </para>
/// <para>
/// <b>Scope discipline (ADR-010)</b>: the tool captures the ROOT
/// <see cref="IServiceProvider"/> and opens a fresh scope per invocation —
/// the factory's creation scope is disposed long before the LLM invokes tools.
/// </para>
/// <para>
/// <b>Gate seam note (W-P2-B integration)</b>: side-effecting capabilities are
/// not executed here ungated — the P1/P2 dispatch envelope rejects non-prompted
/// kinds / non-informational dispositions pre-run, and FR-P2-02 (task 031)
/// generalizes the pending store so write-shaped dispatch suspends through the
/// ONE confirmation gate keyed on <c>side_effect_class</c>. This tool codes
/// against the orchestrator seam; the gate slots in behind it without changing
/// this projection.
/// </para>
/// </remarks>
public sealed class BindingCapabilityTool : AIFunction
{
    /// <summary>Deterministic function-name prefix for projected capability tools.</summary>
    public const string NamePrefix = "capability_";

    /// <summary>Cap on the capability output text handed back to the model as the tool result.</summary>
    internal const int MaxResultChars = 8_000;

    private static readonly JsonElement DefaultSchema = JsonDocument.Parse(
        """
        {"type":"object","properties":{"fileIds":{"type":"array","items":{"type":"string"},"description":"Optional subset of session file ids the capability should operate on. Omit to use all session files."}},"additionalProperties":true}
        """).RootElement.Clone();

    private readonly Binding _binding;
    private readonly IServiceProvider _rootServices;
    private readonly string _tenantId;
    private readonly string _sessionId;
    private readonly ILogger _logger;
    private readonly Func<Api.Ai.ChatSseEvent, CancellationToken, Task>? _sseWriter;
    private readonly AiModelTier? _modelTierOverride;
    private readonly SafetyPerimeterSignal? _safetyPerimeter;
    private readonly string _name;
    private readonly string _description;
    private readonly JsonElement _schema;

    /// <param name="binding">The projected catalog Binding row.</param>
    /// <param name="rootServices">ROOT service provider (fresh scope per invocation — ADR-010).</param>
    /// <param name="tenantId">Tenant id (ADR-014).</param>
    /// <param name="sessionId">Chat session id.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="sseWriter">
    /// Optional chat-stream SSE writer (FR-P2-03): carries the <c>elicitation_modal</c>
    /// wizard-routing event when the Binding declares <c>capture_mode: modal</c> and
    /// required args are missing. Null on surfaces without a chat SSE stream — modal
    /// capture then degrades to loop elicitation (logged). Does not perturb the
    /// projected name/description/schema (NFR-04 cache stability).
    /// </param>
    /// <param name="modelTierOverride">
    /// ai-advanced-capabilities-nda-r1 task 011: the Assistant's runtime tier-picker selection for THIS
    /// turn (captured at tool-construction time, same as <paramref name="sseWriter"/>). Forwarded verbatim
    /// on <see cref="SessionDispatchRequest.ModelTierOverride"/> at invoke time; null (the default) is a
    /// no-op — the dispatched Binding's own tier composition governs unchanged.
    /// </param>
    /// <param name="safetyPerimeter">
    /// The agent's per-turn answer of the message check, the one that <see cref="SideEffectGateAIFunction"/> reads. It is read when the
    /// tool is called, because it is set after the tools are made. When it says that there is no answer, only a capability of
    /// <see cref="StartsWithoutAnswer"/> starts. Null when the check is switched off: every capability starts.
    /// </param>
    public BindingCapabilityTool(
        Binding binding,
        IServiceProvider rootServices,
        string tenantId,
        string sessionId,
        ILogger logger,
        Func<Api.Ai.ChatSseEvent, CancellationToken, Task>? sseWriter = null,
        AiModelTier? modelTierOverride = null,
        SafetyPerimeterSignal? safetyPerimeter = null)
    {
        _sseWriter = sseWriter;
        _modelTierOverride = modelTierOverride;
        _safetyPerimeter = safetyPerimeter;
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _rootServices = rootServices ?? throw new ArgumentNullException(nameof(rootServices));
        _tenantId = !string.IsNullOrWhiteSpace(tenantId) ? tenantId : throw new ArgumentException("tenantId required", nameof(tenantId));
        _sessionId = !string.IsNullOrWhiteSpace(sessionId) ? sessionId : throw new ArgumentException("sessionId required", nameof(sessionId));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (string.IsNullOrWhiteSpace(binding.ToolDescription))
        {
            throw new ArgumentException(
                $"Binding {binding.BindingId} has no sprk_tooldescription — not text-projectable (ADR-039 catalog opt-in).",
                nameof(binding));
        }

        _name = BuildFunctionName(binding.ConsumerType);
        _description = binding.ToolDescription!;
        _schema = ParseSchema(binding.InputSchemaJson);
    }

    /// <summary>The projected Binding (exposed for pre-filter + tests).</summary>
    public Binding Binding => _binding;

    /// <inheritdoc />
    public override string Name => _name;

    /// <inheritdoc />
    public override string Description => _description;

    /// <inheritdoc />
    public override JsonElement JsonSchema => _schema;

    /// <summary>
    /// Deterministic capability-tool name for a consumer type:
    /// <c>capability_{consumerType}</c> with non-identifier characters mapped to
    /// <c>_</c> (LLM function-name charset: <c>[a-zA-Z0-9_-]</c>). Pure — same
    /// input always yields the same name (NFR-04 cache stability).
    /// </summary>
    public static string BuildFunctionName(string consumerType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerType);
        var sanitized = new string(consumerType
            .Trim()
            .ToLowerInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')
            .ToArray());
        return NamePrefix + sanitized;
    }

    private static JsonElement ParseSchema(string? inputSchemaJson)
    {
        if (string.IsNullOrWhiteSpace(inputSchemaJson))
        {
            return DefaultSchema;
        }

        try
        {
            using var doc = JsonDocument.Parse(inputSchemaJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return DefaultSchema;
            }

            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Maker-authored schema is malformed — degrade to the permissive default
            // (routing/projection never throws on maker data; same tolerance as
            // ConsumerRoutingService JSON parsing).
            return DefaultSchema;
        }
    }

    /// <summary>
    /// R4 UAT 2026-08-18 (Bug B): extracts the advisory grounded narration from a surface-launch
    /// payload, if present. An ADVISORY READ capability (list-tasks / FR-01) that also surface-launches
    /// stores its cited summary + recommendation as <c>{ "acknowledgement": &lt;narration&gt; }</c>
    /// (<see cref="AdvisoryCapabilityRunner.AcknowledgementField"/>). Returns that string so the
    /// text/agent path can RELAY it instead of discarding it behind the generic "surface opening"
    /// message. CREATE-capability payloads (draftValues/resolvedLookups/…) carry no acknowledgement
    /// field → returns null → the generic surface-launch message is kept (structural discriminator,
    /// not a consumerType hardcode — ADR-039).
    /// </summary>
    internal static string? TryExtractAdvisoryNarration(JsonElement? payload)
    {
        if (payload is not JsonElement element || element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (element.TryGetProperty(AdvisoryCapabilityRunner.AcknowledgementField, out var ack)
            && ack.ValueKind == JsonValueKind.String)
        {
            var text = ack.GetString();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        return null;
    }

    /// <summary>
    /// spaarkeai-compose-r2 — Model Y redirect target: the whole-document revise capability that
    /// edits a document already open in Compose. When invoked from the TEXT/agent path its
    /// full-document payload cannot render as an inline redline (that materialization is wired only
    /// to the client Click-path apply-leg), so it would be narrated as a rewrite in chat (the #2
    /// defect). Owner decision: editing lives in the EDITOR (highlight-to-edit) — the agent redirects.
    /// Aliases the canonical <see cref="ConsumerTypes.ComposeReviseDocument"/> to avoid drift.
    /// </summary>
    internal const string ComposeReviseDocumentConsumerType = ConsumerTypes.ComposeReviseDocument;

    /// <summary>
    /// Whether a capability starts in a turn whose message check gave no answer: only when everything that it does is known to write
    /// nothing. That holds for its disposition, for its workflow when its Action is coded, and for its target: a Binding that names a
    /// playbook does not start. Whatever is not known does not start. A prompted Action can run a nested turn with tools of its own
    /// (<see cref="AdvisoryCapabilityRunner"/>): that turn has no answer either, and its tools follow the same rule.
    /// </summary>
    /// <param name="binding">The Binding.</param>
    /// <param name="workflow">The registered workflow of its <see cref="Binding.WorkflowClass"/>, or null when there is none.</param>
    internal static bool StartsWithoutAnswer(Binding binding, ICodedWorkflow? workflow) =>
        binding.HasKnownDisposition
        && DispositionRoutability.WritesNothing(binding.Disposition)
        && binding.PlaybookId is null
        && binding.ActionKind switch
        {
            ActionKind.Prompted => true,
            ActionKind.Coded => workflow is { OnlyReads: true },
            _ => false,
        };

    /// <summary>What the model is told of a capability that did not start; the person gets <see cref="PromptShieldChatMiddleware.NotStartedMessage"/>.</summary>
    internal const string NotStarted =
        "The capability was not run, and the user is told so. Do not try it again in this turn, also not with another tool, and do not "
        + "say that it was started or done.";

    /// <inheritdoc />
    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments,
        CancellationToken cancellationToken)
    {
        // ── Model Y (spaarkeai-compose-r2 #2 defect) compose-edit redirect ──────────────────────
        // Deterministic backstop to the SprkChatAgentFactory.ComposeEditRedirectDirective prompt
        // rule: if the model INVOKES compose-revise-document (whole-document revise of the open
        // document) from the agent turn anyway, do NOT dispatch — that path can't render an inline
        // redline, so its rewritten text would be narrated in chat. Return an honest redirect to the
        // editor's highlight-to-edit options instead. Scoped to compose-revise-document ONLY, so the
        // DEF-08 compose-draft-document (drafts a NEW reviewable document) and the DEF-09
        // compose-draft-alternative (a single-selection edit, workspace surface) — the desired flows —
        // are untouched. The client Click-path named-intent revise (SessionDispatchOrchestrator via
        // dispatchConsumer) never reaches THIS tool, so that round-5 flow is unaffected.
        if (string.Equals(_binding.ConsumerType, ComposeReviseDocumentConsumerType, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation(
                "[agent-turn.capability] compose-revise-document redirected to editor (Model Y) — binding={BindingId} session={SessionId}",
                _binding.BindingId, _sessionId);
            return "To edit the document open in Compose, ask the user to highlight the text they want " +
                   "to change in the Compose editor and choose an editing option (for example, Draft " +
                   "alternative or Improve clarity). Do NOT rewrite the document in chat.";
        }
        // ── End Model Y redirect ────────────────────────────────────────────────────────────────

        // Fresh scope per invocation: the orchestrator + its dependencies are Scoped,
        // and the agent-creation scope is long gone by the time the LLM calls tools.
        await using var scope = _rootServices.CreateAsyncScope();
        var orchestrator = scope.ServiceProvider.GetService<SessionDispatchOrchestrator>();
        if (orchestrator is null)
        {
            return "This capability is not available in the current environment (dispatch service disabled).";
        }

        // Before anything is dispatched, stored or left waiting.
        if (_safetyPerimeter is { Degraded: true } perimeter
            && !StartsWithoutAnswer(_binding, RegisteredWorkflow(scope.ServiceProvider)))
        {
            perimeter.MarkNotStarted();
            _logger.LogInformation(
                "[agent-turn.capability] not started, the message check gave no answer — binding={BindingId} disposition={Disposition} session={SessionId}",
                _binding.BindingId, _binding.Disposition, _sessionId);
            return NotStarted;
        }

        // ── FR-P2-03 loop-native elicitation ─────────────────────────────────────
        // Validate the model's arguments against the Binding's DECLARED input schema
        // BEFORE dispatch. Missing required args suspend the invocation into the ONE
        // pending store (ledger Gate marker first — ADR-040) and yield a clarifying
        // turn (or the wizard escape when capture_mode: modal) instead of executing
        // with absent/guessed values. This elicitation-triggering call still consumed
        // one budget unit and is recorded on the ToolChain (NFR-09: elicitation turns
        // count within the per-turn tool budget).
        var missing = BindingInputSchemaValidator.FindMissingRequired(_binding.InputSchemaJson, arguments);
        JsonElement? args = null;
        if (arguments is { Count: > 0 })
        {
            args = JsonSerializer.SerializeToElement(
                arguments.ToDictionary(a => a.Key, a => a.Value));
        }

        if (missing.Count > 0)
        {
            // A call that waits for more arguments is stored before there is a dispatch, with its arguments as they are.
            var use = await orchestrator.CheckStoredTextsAsync(args, cancellationToken).ConfigureAwait(false);
            if (use != SentTextUse.Allowed)
            {
                return NotRun(SentTextCheck.DetailOf(use));
            }

            return await SuspendForElicitationAsync(
                scope.ServiceProvider, missing, arguments, cancellationToken).ConfigureAwait(false);
        }
        // ── End FR-P2-03 validation ──────────────────────────────────────────────

        // ── DEF-11 (spaarkeai-compose-r2) document-session routing ──────────────────────────────
        // A `compose`-disposition capability invoked from the TEXT/agent path still runs inside the
        // CHAT session's tool-call loop, but its ledger output must land where the Compose editor
        // reads pending redlines/comments from — the DOCUMENT session (DEF-09 precedent: "a Compose
        // edit belongs to the document session", two sessions deliberately kept separate, never
        // unified). ChatSession.ActiveDocument.DocumentSessionId (task 113 bridge, DEF-11 additive
        // field) is the pointer the compose-direct/upload registration writes; when it is present we
        // dispatch into THAT session instead of the chat session. Fail-soft by construction: any
        // missing service, missing session, or missing/blank pointer leaves dispatchSessionId at its
        // _sessionId default — the pre-DEF-11 chat-session behavior — so a non-Compose binding (the
        // overwhelming majority of capability tools) or a session with no registered document is
        // completely unaffected.
        var dispatchSessionId = _sessionId;
        if (_binding.Disposition == BindingDisposition.Compose)
        {
            var sessionManager = scope.ServiceProvider.GetService<ChatSessionManager>();
            if (sessionManager is not null)
            {
                var currentSession = await ResolveCurrentSessionAsync(sessionManager, cancellationToken).ConfigureAwait(false);
                var documentSessionId = currentSession?.ActiveDocument?.DocumentSessionId;
                ChatSession? documentSession = null;
                if (!string.IsNullOrWhiteSpace(documentSessionId))
                {
                    documentSession = await ReadDocumentSessionAsync(sessionManager, documentSessionId, cancellationToken).ConfigureAwait(false);
                    if (documentSession is null)
                    {
                        return DocumentNotAvailable;
                    }
                }

                if (documentSession is not null && !string.Equals(documentSession.OwnerOid, currentSession!.OwnerOid, StringComparison.Ordinal))
                {
                    // The id is the browser's. Only a document session of the same owner is used.
                    _logger.LogWarning(
                        "[agent-turn.capability] the document session belongs to another owner; the dispatch stays in the chat session — " +
                        "binding={BindingId} chatSession={ChatSessionId}",
                        _binding.BindingId, _sessionId);
                }
                else if (documentSession?.HostContext is { } record && !IsSameRecord(record, currentSession!.HostContext))
                {
                    // The dispatch reads what is stored on the record of the session it runs in. The caller was asked about the
                    // record of this conversation, so a document session about another one is not used.
                    _logger.LogWarning(
                        "[agent-turn.capability] the document session is about another record; nothing was dispatched — " +
                        "binding={BindingId} chatSession={ChatSessionId}",
                        _binding.BindingId, _sessionId);
                    return DocumentOfAnotherRecord;
                }
                else if (documentSession is not null
                    && await AiAuthorizationFilter.DecideDispatchContextAsync(
                        scope.ServiceProvider.GetService<IHttpContextAccessor>()?.HttpContext, documentSession).ConfigureAwait(false) != FinanceCheckVerdict.Allowed)
                {
                    _logger.LogWarning(
                        "[agent-turn.capability] the context of the document session was not confirmed; nothing was dispatched — " +
                        "binding={BindingId} chatSession={ChatSessionId}",
                        _binding.BindingId, _sessionId);
                    return DocumentNotAvailable;
                }
                else if (documentSession is not null)
                {
                    dispatchSessionId = documentSessionId!;
                    _logger.LogInformation(
                        "[agent-turn.capability] compose-disposition dispatch routed to document session — " +
                        "binding={BindingId} chatSession={ChatSessionId} documentSession={DocumentSessionId}",
                        _binding.BindingId, _sessionId, dispatchSessionId);
                }
            }
        }
        // ── End DEF-11 routing ───────────────────────────────────────────────────────────────────

        // Task 022 (FR-D2) routing-confidence producer, text/agent path: a capability tool-call that
        // reaches here is a COMMITTED selection by the one probabilistic decider (ADR-039). Genuine
        // capability ambiguity is resolved UPSTREAM — the agent turn asks a clarifying question (layer 1)
        // instead of dispatching — so a dispatch reaching this seam is confident by construction:
        // DispatchUncertain = false (its record default). This is the honest single-turn-derived signal;
        // no second scorer/classifier exists (a firing numeric/multi-call producer is a documented
        // follow-on that sets this flag without any dispatch-spine change).
        var request = new SessionDispatchRequest(
            _tenantId, dispatchSessionId, _binding.BindingId, args, ModelTierOverride: _modelTierOverride, SafetyPerimeter: _safetyPerimeter);

        try
        {
            string? summary = null;
            string? error = null;
            string? errorCode = null;
            string? disposition = null;
            JsonElement? launchPayload = null;
            var files = string.Empty;
            var ended = false;
            var hasChips = false;
            await foreach (var chunk in orchestrator.DispatchAsync(request, cancellationToken).ConfigureAwait(false))
            {
                hasChips |= chunk.Chips is { Count: > 0 };
                if (!chunk.Done)
                {
                    continue;
                }

                ended = true;
                error = chunk.Error;
                errorCode = chunk.ErrorCode;
                summary = chunk.Summary ?? chunk.Content;
                disposition = chunk.Disposition;
                files = DescribeFiles(chunk.SourceFiles, chunk.FileNotes);
                if (chunk.Result is JsonElement resultElement)
                {
                    launchPayload = resultElement.Clone();
                }
            }

            // Chips follow the result of a capability that ran. Chips without a result are the confirmation that the dispatch waits for.
            if (hasChips && !ended)
            {
                _logger.LogInformation(
                    "[agent-turn.capability] not run, the dispatch waits for a confirmation — binding={BindingId} session={SessionId}",
                    _binding.BindingId, _sessionId);
                return NotRun(WaitsForConfirmation);
            }

            if (error is not null)
            {
                _logger.LogWarning(
                    "[agent-turn.capability] dispatch error — binding={BindingId} consumerType={ConsumerType} session={SessionId}",
                    _binding.BindingId, _binding.ConsumerType, _sessionId);
                if (SessionDispatchOrchestrator.IsTextErrorCode(errorCode))
                {
                    return NotRun(error);
                }

                return $"The '{_binding.ConsumerType}' capability failed: {error}. Tell the user honestly; do not fabricate its output.";
            }

            // ── P0(b) (spaarkeai-assistant-enhancements-r1 UAT 2026-07-17) TEXT-path surface launch ──────
            // A capability whose Binding routes to a client-owned SURFACE LAUNCH (create-matter/-event/-task,
            // list-tasks grid, …) must open the pre-seeded surface on the CLIENT. The Click path already
            // branches on chunk.Disposition == "surface_launch" (task 013), but on the TEXT/agent path the
            // terminal chunk is consumed INSIDE this loop and never reaches the client. Mirror the shipped
            // elicitation_modal escape: emit a surface_launch SSE event carrying the enriched draft payload
            // (draftValues + resolvedLookups + fileIds, already ledger-written — ADR-040) so the SpaarkeAi
            // chat client calls launchSurface() with the same registry the chip path uses, and return an
            // agent message that STOPS the write-tool call — the surface owns the create; dispatching a raw
            // create_record here was the P0 hallucinated-GUID failure this project targets. Scoped strictly
            // to the surface_launch disposition, so every other capability keeps the generate-then-write
            // message below.
            if (string.Equals(
                    disposition,
                    DispositionRoutability.ToLedgerValue(BindingDisposition.SurfaceLaunch),
                    StringComparison.Ordinal))
            {
                // Route on the Binding's sprk_consumertype (e.g. "create-matter") — the key the client
                // launch registry (surfaceLaunchRegistry.ts) resolves. NOT the chunk's consumerType, which
                // is sourced upstream from the ledger UcId (sprk_ucid, e.g. "UC-B-6") and would miss the
                // registry (assistant-enhancements-r1 UAT 2026-07-17 root cause). _binding.ConsumerType is
                // unambiguous here — this tool IS the dispatched Binding.
                var launchConsumerType = _binding.ConsumerType;

                if (_sseWriter is not null)
                {
                    await _sseWriter(
                        new Api.Ai.ChatSseEvent(
                            "surface_launch",
                            null,
                            new Api.Ai.ChatSseSurfaceLaunchData(
                                BindingId: _binding.BindingId.ToString(),
                                ConsumerType: launchConsumerType,
                                Payload: launchPayload)),
                        cancellationToken).ConfigureAwait(false);

                    _logger.LogInformation(
                        "[agent-turn.capability] surface_launch emitted — binding={BindingId} consumerType={ConsumerType} " +
                        "session={SessionId} hasPayload={HasPayload}",
                        _binding.BindingId, launchConsumerType, _sessionId, launchPayload is not null);

                    // ── R4 UAT 2026-08-18 (Bug B): an ADVISORY READ capability (e.g. list-tasks, FR-01) ALSO
                    // surface-launches, but its whole point is a GROUNDED, CITED summary + prioritized
                    // recommendation that the AdvisoryCapabilityRunner assembled into the terminal payload
                    // ({ "acknowledgement": <narration> }, ADR-040 store-before-render). The generic
                    // "draft only" string below is for CREATE capabilities and would DISCARD that narration —
                    // the P1 defect where the agent relayed "I opened your task list" instead of the grounded
                    // answer. If the launch payload carries an acknowledgement narration, relay it so the agent
                    // conveys the grounded summary faithfully; the Tasks tab still opens via the SSE above.
                    // CREATE capabilities have no acknowledgement field → they keep the generic message
                    // (structural discriminator, not a consumerType hardcode — ADR-039).
                    var advisoryNarration = TryExtractAdvisoryNarration(launchPayload);
                    if (!string.IsNullOrWhiteSpace(advisoryNarration))
                    {
                        var narration = advisoryNarration!;
                        if (narration.Length > MaxResultChars)
                        {
                            narration = narration[..MaxResultChars] + "…[truncated]";
                        }
                        return $"The '{launchConsumerType}' capability produced this GROUNDED, cited answer for the user — " +
                               "relay it faithfully and do NOT add, drop, or invent any fact, count, name, or date:\n\n" +
                               narration +
                               $"\n\nThe user's {launchConsumerType} view is ALSO opening in a workspace tab. This was a " +
                               "READ-ONLY capability: do NOT invoke any write tool and do NOT claim you created or changed anything." + files;
                    }

                    return $"A pre-seeded {launchConsumerType} surface is now opening for the user to review and " +
                           "complete. This capability produced a DRAFT only — it did NOT create, save, or modify any " +
                           "record. Do NOT invoke any write tool (for example create_record / update_record) and do NOT " +
                           "ask the user to confirm creation in chat: the surface that just opened owns the create/save " +
                           $"step. Briefly tell the user their {launchConsumerType} is opening with the details pre-filled." + files;
                }

                // Degraded: no chat SSE surface on this invocation (e.g. a non-chat host). The surface cannot be
                // opened client-side from here — be honest rather than falling through to the write-tool message.
                _logger.LogWarning(
                    "[agent-turn.capability] surface_launch but no SSE surface on this invocation — cannot launch. " +
                    "binding={BindingId} consumerType={ConsumerType} session={SessionId}",
                    _binding.BindingId, launchConsumerType, _sessionId);

                return $"The {launchConsumerType} surface could not be opened automatically in this context. Tell the " +
                       "user to open it from the assistant's create menu; do NOT attempt to create the record via a write tool.";
            }
            // ── End P0(b) surface launch ─────────────────────────────────────────────────────────────────

            var text = summary ?? string.Empty;
            if (text.Length > MaxResultChars)
            {
                text = text[..MaxResultChars] + "…[truncated]";
            }

            // The capability output was ledger-written by the dispatch stack BEFORE this
            // return (ADR-040) — the model composes over an already-grounded output.
            //
            // G-P3 UAT round-2 R2-B (2026-07-07): the previous framing ("Capability
            // 'create-task' completed.") read as an EXECUTED side effect to the model —
            // every fabricated "has now been created" turn in the round-2 transcript
            // correlated with a capability_create-task DRAFTING call (App Insights
            // 14:50/15:02/15:05/15:07Z, session 5329…). Capability tools GENERATE
            // content only; the result text now states that explicitly so the model
            // cannot conflate generation success with record creation.
            //
            // G-P3 UAT round-3 R3-1 (2026-07-07): after the round-2 reframe the model
            // RE-INVOKED this drafting capability on every user confirmation (4× in
            // App Insights 16:40:34–16:41:36Z) and never invoked the write tool —
            // the result text now closes that loop explicitly: user already confirmed
            // → invoke the write tool NOW; never re-draft; never re-ask in chat.
            return $"Capability '{_binding.ConsumerType}' finished GENERATING its output " +
                   "(a draft stored to the session ledger — shown below). This tool call did NOT create, " +
                   "save, send, or modify any record, task, email, or tab. If the user asked to create/save/" +
                   "send this content, you must still invoke the corresponding write tool (it will ask the " +
                   "user to confirm before executing). If the user has ALREADY confirmed, invoke the write " +
                   "tool NOW — do NOT invoke this capability again for the same request, and do NOT ask the " +
                   $"user to confirm again in chat: the write tool's confirmation dialog IS the approval step.{files}\nOutput:\n{text}";
        }
        catch (DispatchRejectedException ex)
        {
            // Clean catalog-boundary refusal (unsupported kind/disposition at this phase,
            // disabled row) — relay honestly, never fabricate (ADR-039 grounded outputs).
            _logger.LogInformation(
                "[agent-turn.capability] dispatch rejected — binding={BindingId} errorCode={ErrorCode}",
                _binding.BindingId, ex.ErrorCode);
            return $"The '{_binding.ConsumerType}' capability cannot run right now ({ex.ErrorCode}). Tell the user honestly and suggest an alternative.";
        }
    }

    /// <summary>What the model is told of the files of a run, to pass on; empty for a run without session files.</summary>
    private static string DescribeFiles(IReadOnlyList<string>? sourceFiles, IReadOnlyList<string>? fileNotes)
    {
        var told = string.Empty;
        if (sourceFiles is { Count: > 0 })
        {
            told += $" It was made from the file(s) {string.Join(", ", sourceFiles.Select(name => $"\"{ModelFileName.Of(name)}\""))}. " +
                    "Name them to the user.";
        }

        if (fileNotes is { Count: > 0 })
        {
            told += $" Also tell the user: {string.Join(" ", fileNotes)}";
        }

        return told;
    }

    private static string NotRun(string sentence) => $"The capability was not run. {sentence}";

    /// <summary>What the model is told of a dispatch that waits for a confirmation: the chip that gives it is not shown in a turn.</summary>
    internal const string WaitsForConfirmation =
        "It is waiting for a confirmation that this conversation can't show, and nothing was made. Tell the user both, and do not try it "
        + "again in this turn.";

    /// <summary>The registered workflow of a coded Binding; null for every other Binding, and for a class that is not registered.</summary>
    private ICodedWorkflow? RegisteredWorkflow(IServiceProvider services) =>
        _binding is { ActionKind: ActionKind.Coded, WorkflowClass: { Length: > 0 } workflowClass }
            ? services.GetService<ICodedWorkflowRegistry>()?.GetWorkflow(workflowClass)
            : null;

    /// <summary>
    /// FR-P2-03: suspends a missing-required-args invocation — pending Gate marker to the
    /// ledger FIRST (ADR-040 storage-precedes-rendering; via the unified store), resumable
    /// partial-args payload second, THEN the grounded turn instruction (loop clarify or
    /// modal escape). A re-suspension mid-elicitation (partial answer) reuses the pending
    /// gate id: the fresh pending marker carries the REMAINING fields (append-only
    /// correlation) and the payload overwrite merges what the model re-supplied.
    /// </summary>
    private async Task<object?> SuspendForElicitationAsync(
        IServiceProvider services,
        IReadOnlyList<ElicitationField> missing,
        AIFunctionArguments arguments,
        CancellationToken cancellationToken)
    {
        var pendingManager = services.GetService<PendingPlanManager>();
        var sessionManager = services.GetService<ChatSessionManager>();
        if (pendingManager is null || sessionManager is null)
        {
            // Degraded environment (no unified store in this DI graph). Still refuse to
            // execute with missing args — the clarifying turn stays grounded; only the
            // cross-turn marker is unavailable. Loud log so the gap is visible.
            _logger.LogWarning(
                "[agent-turn.elicitation] pending store unavailable — clarifying without ledger marker. " +
                "binding={BindingId} session={SessionId}",
                _binding.BindingId, _sessionId);
            return ElicitationTurnRouter.BuildClarifyInstruction(_binding.ConsumerType, Name, missing);
        }

        // Reuse the gate id of an already-pending elicitation for this Binding (the
        // partial-answer walk stays ONE logical invocation across turns).
        var session = await sessionManager.GetSessionAsync(_tenantId, _sessionId, cancellationToken).ConfigureAwait(false);
        var existing = PendingPlanManager.FindPendingGate(
            session?.Gates, PendingPlanManager.GateKindElicitation, _binding.BindingId.ToString());
        var gateId = existing?.GateId ?? $"elicitation-{Guid.NewGuid():N}";

        var providedArgsJson = arguments is { Count: > 0 }
            ? JsonSerializer.Serialize(arguments.ToDictionary(a => a.Key, a => a.Value))
            : "{}";

        var suspended = await pendingManager.SuspendInvocationAsync(
            new PendingInvocation
            {
                GateId = gateId,
                Kind = PendingPlanManager.GateKindElicitation,
                SessionId = _sessionId,
                TenantId = _tenantId,
                ToolId = Name,
                BindingId = _binding.BindingId.ToString(),
                MissingFields = missing.Select(f => f.Name).ToList(),
                Risk = MapRisk(_binding.Risk),
                ArgsJson = providedArgsJson,
                DocumentRef = SessionContentRestore.UsedSourcesOf(_rootServices.GetService<IHttpContextAccessor>()?.HttpContext),
                Title = _binding.ConsumerType,
                Turn = existing?.Turn ?? 0,
            },
            cancellationToken).ConfigureAwait(false);

        var wantsModal = _binding.CaptureMode == BindingCaptureMode.Modal;
        if (wantsModal && _sseWriter is not null)
        {
            // Marker already written above — the wizard-routing event renders AFTER storage
            // (ADR-040). The client dispatch helper (task 023 dispatchConsumer) closes the
            // loop: wizard completion POSTs the completed args by Binding id; the dispatch
            // seam resolves this gate (PendingPlanManager.ResolveElicitationOnDispatchAsync).
            await _sseWriter(
                new Api.Ai.ChatSseEvent(
                    "elicitation_modal",
                    null,
                    new Api.Ai.ChatSseElicitationModalData(
                        GateId: suspended.GateId,
                        BindingId: _binding.BindingId.ToString(),
                        ConsumerType: _binding.ConsumerType,
                        Title: _binding.ToolDescription,
                        MissingFields: missing
                            .Select(f => new Api.Ai.ChatSseElicitationFieldData(f.Name, f.Prompt, f.Type))
                            .ToArray(),
                        ProvidedArgs: arguments is { Count: > 0 }
                            ? JsonSerializer.SerializeToElement(arguments.ToDictionary(a => a.Key, a => a.Value))
                            : null)),
                cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "[agent-turn.elicitation] modal escape — gateId={GateId} binding={BindingId} " +
                "missingFieldCount={MissingFieldCount} session={SessionId}",
                suspended.GateId, _binding.BindingId, missing.Count, _sessionId);

            return ElicitationTurnRouter.BuildModalNotice(_binding.ConsumerType, missing);
        }

        if (wantsModal)
        {
            _logger.LogWarning(
                "[agent-turn.elicitation] capture_mode=modal but no SSE surface on this invocation — " +
                "degrading to loop elicitation. binding={BindingId} session={SessionId}",
                _binding.BindingId, _sessionId);
        }

        _logger.LogInformation(
            "[agent-turn.elicitation] suspended — gateId={GateId} binding={BindingId} " +
            "missingFieldCount={MissingFieldCount} captureMode={CaptureMode} session={SessionId}",
            suspended.GateId, _binding.BindingId, missing.Count, _binding.CaptureMode, _sessionId);

        return ElicitationTurnRouter.BuildClarifyInstruction(_binding.ConsumerType, Name, missing);
    }

    /// <summary>
    /// DEF-11: resolves the CURRENT chat session for its <see cref="ChatSession.ActiveDocument"/>
    /// pointer, probing <see cref="_sessionId"/>'s "N"/"D" GUID-string forms the same way
    /// <c>ComposeEndpoints.ResolveSessionAsync</c> does — a client may have registered the active
    /// document under a different GUID spelling than the one this tool call carries. Returns null
    /// (fail-soft) rather than throwing when no candidate resolves.
    /// </summary>
    private async Task<ChatSession?> ResolveCurrentSessionAsync(
        ChatSessionManager sessionManager, CancellationToken cancellationToken)
    {
        foreach (var candidate in EnumerateSessionIdForms(_sessionId))
        {
            var session = await sessionManager.GetSessionAsync(_tenantId, candidate, cancellationToken).ConfigureAwait(false);
            if (session is not null)
            {
                return session;
            }
        }

        return null;
    }

    /// <summary>What the model is told when the open document belongs to a conversation about another record.</summary>
    internal const string DocumentOfAnotherRecord =
        "Nothing was done: the document that is open was opened for another record than the one this conversation is about now. "
        + "Tell the user this, and that closing the tab of the document and then opening it again in this conversation makes it available here.";

    /// <summary>What the model is told when the open document cannot be used now, whatever the cause.</summary>
    internal const string DocumentNotAvailable =
        "Nothing was done: the document that is open is not available to this conversation right now. "
        + "Tell the user this, and that they can try again, or close the tab of the document and open it again.";

    /// <summary>The document session, or null when there is none under the id or it could not be read.</summary>
    private async Task<ChatSession?> ReadDocumentSessionAsync(
        ChatSessionManager sessionManager, string documentSessionId, CancellationToken cancellationToken)
    {
        try
        {
            var session = await sessionManager.GetSessionReportingFaultsAsync(_tenantId, documentSessionId, cancellationToken).ConfigureAwait(false);
            if (session is null)
            {
                _logger.LogWarning(
                    "[agent-turn.capability] no document session under the registered id; nothing was dispatched — binding={BindingId} chatSession={ChatSessionId}",
                    _binding.BindingId, _sessionId);
            }

            return session;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[agent-turn.capability] the document session could not be read; nothing was dispatched — binding={BindingId} chatSession={ChatSessionId}",
                _binding.BindingId, _sessionId);
            return null;
        }
    }

    /// <summary>The same record as the authorization filter reads the two: it knows the spellings of one type.</summary>
    private static bool IsSameRecord(ChatHostContext record, ChatHostContext? other)
    {
        var (a, b) = (AiAuthorizationFilter.Classify(record), AiAuthorizationFilter.Classify(other));
        return a.RecordId != Guid.Empty && a == b;
    }

    /// <summary>Yields <paramref name="sessionId"/> then its GUID "N"/"D" normalizations (when parseable).</summary>
    private static IEnumerable<string> EnumerateSessionIdForms(string sessionId)
    {
        yield return sessionId;
        if (Guid.TryParse(sessionId, out var g))
        {
            var n = g.ToString("N");
            var d = g.ToString("D");
            if (!string.Equals(n, sessionId, StringComparison.Ordinal))
            {
                yield return n;
            }

            if (!string.Equals(d, sessionId, StringComparison.Ordinal))
            {
                yield return d;
            }
        }
    }

    /// <summary>Ledger/audit vocabulary for the Binding risk posture (mirrors sprk_risk labels).</summary>
    private static string MapRisk(BindingRisk risk) => risk switch
    {
        BindingRisk.AlwaysConfirm => "always-confirm",
        BindingRisk.ConfirmWhenUncertain => "confirm-when-uncertain",
        _ => "none",
    };
}
