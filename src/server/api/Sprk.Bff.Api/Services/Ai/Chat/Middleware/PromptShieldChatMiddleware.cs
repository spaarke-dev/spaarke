using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Ai.Sessions;

using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sprk.Bff.Api.Services.Ai.Chat.Middleware;

/// <summary>
/// Pre-LLM prompt-injection perimeter for the LIVE interactive chat pipeline (audit finding F-8
/// follow-up). Wraps an inner <see cref="ISprkChatAgent"/> and, on every turn BEFORE the inner
/// agent's LLM tool loop runs:
/// <list type="number">
///   <item>Resets the shared per-turn <see cref="SafetyPerimeterSignal"/>.</item>
///   <item>Runs <see cref="IPromptShieldService.ScanAsync"/> over the user message (+ any turn-scoped
///   citation excerpts). The service enforces its own time limits and fails open internally
///   — this middleware adds NO new timeout.</item>
///   <item>If an injection is DETECTED → HARD BLOCK: yields one coherent assistant message through the
///   normal token channel and <c>yield break</c>s, so the inner agent (LLM + tool loop) never runs.</item>
///   <item>If the text was NOT ACCEPTED IN FULL → the attached texts are left out, the longest first, until what is left passes a
///   scan of its own. The person is told which ones, and exactly the scanned message goes on. When the message without any of them is
///   not accepted either, the turn is not answered.</item>
///   <item>Otherwise records THIS turn's <see cref="PromptShieldResult.FailedOpen"/> verdict on the
///   shared signal so the confirmation gate's overlay-2 probe sees a degraded perimeter and gates
///   WRITES to confirm-required (reads/drafts stay fail-open per D-F0(b)).</item>
/// </list>
///
/// <para>
/// <b>§11 Component Justification.</b>
/// (1) <i>Existing</i> — <c>SafetyPipelineMiddleware</c> already contains this pre-LLM scan, but
/// it is a two-phase perimeter that ALSO runs post-LLM groundedness + citation verification + confidence
/// scoring + compliance audit on every turn. F-8 needs ONLY the pre-LLM injection block + the fail-open
/// signal. (2) <i>Extension</i> — that class is sealed and hardcodes the post-LLM phase; adding a
/// "pre-LLM-only" mode would entangle two orthogonal contracts, and activating its post-LLM machinery on
/// the hot path is a broader security-posture change escalated separately (044-signal-flow-trace §8.3).
/// (3) <i>Cost of doing nothing</i> — wiring the full two-phase middleware would emit a new
/// <c>safety_annotation</c> SSE + an audit write on EVERY healthy turn, violating the F-8 "behavior
/// unchanged on a healthy scan" contract and risking the golden-utterance eval gate. This focused
/// component is the minimal surface that closes F-8 while keeping healthy turns byte-identical.
/// </para>
///
/// <para>
/// <b>Captive-dependency discipline.</b> <see cref="IPromptShieldService"/> is registered SCOPED, but the
/// agent-creation scope is disposed long before the LLM streams. This middleware therefore captures only
/// the ROOT provider (a singleton) and resolves the scoped shield from a FRESH scope INSIDE each turn's
/// <see cref="SendMessageAsync"/> — never a captured scoped instance. Same discipline as
/// <see cref="SideEffectGateAIFunction"/> / <c>BindingCapabilityTool</c>. A single agent instance can
/// therefore serve many sequential turns with no <see cref="ObjectDisposedException"/>.
/// </para>
///
/// <para>
/// <b>Wiring.</b> Added OUTERMOST by <see cref="SprkChatAgentFactory.WrapWithMiddleware"/> ONLY when
/// <see cref="IsChatPipelineEnabled"/> is true (config <c>AiSafety:PromptShield:ChatPipelineEnabled</c>,
/// default false). When disabled the middleware is not constructed at all and the gate probe stays null
/// — byte-identical to pre-F-8 behavior.
/// </para>
///
/// <para><b>ADR-015</b>: logs identifiers + outcome flags only — never the user message or document text.</para>
/// </summary>
public sealed class PromptShieldChatMiddleware : ISprkChatAgent
{
    /// <summary>Config key that opts the shield onto the interactive chat pipeline. Default false = feature off.</summary>
    public const string ChatPipelineEnabledConfigKey = "AiSafety:PromptShield:ChatPipelineEnabled";

    /// <summary>
    /// User-facing message emitted when an injection is detected. ADR-015: must not disclose which
    /// document / pattern triggered the block. Mirrors <c>SafetyPipelineMiddleware</c>'s copy.
    /// </summary>
    internal const string InjectionBlockedMessage =
        "Your message could not be processed due to a security policy violation. " +
        "Please rephrase and try again.";

    /// <summary>What is said when the message without any attached text could not be scanned in full.</summary>
    internal const string MessageTooLongMessage =
        "Your message is too long to be checked, so it was not answered. Please send a shorter message.";

    /// <summary>What is said when the message has a length that can be checked and was not accepted for the check.</summary>
    internal const string MessageNotCheckedMessage =
        "Your message could not be checked, so it was not answered. Please change it or try again.";

    /// <summary>What is said when a capability was not started, because the check of the message gave no answer.</summary>
    internal const string NotStartedMessage =
        "I couldn't check your message just now, so I haven't started this. Please send it again.";

    /// <summary>What is said of an attached text that can be checked by itself, but not in one message with the others.</summary>
    internal static string LeftOutTogetherNote(string fileName) =>
        $"\"{ModelFileName.Of(fileName)}\" is too long to go into one message together with the rest, so this answer does not use it. Ask about it in a message of its own.";

    /// <summary>Marks the update that ends a turn without an answer (<see cref="IsUnansweredTurn"/>).</summary>
    private const string UnansweredTurnKey = "spaarke.turn.unanswered";

    /// <summary>
    /// Whether <paramref name="update"/> ends a turn that is not answered. The caller runs no model step after such a turn:
    /// no follow-up suggestions and no title made by a model.
    /// </summary>
    internal static bool IsUnansweredTurn(ChatResponseUpdate update) =>
        update.AdditionalProperties?.ContainsKey(UnansweredTurnKey) == true;

    /// <summary>Marks an update whose text the page shows as plain words.</summary>
    private const string PlainWordsKey = "spaarke.turn.plain-words";

    /// <summary>Whether the page shows the text of <paramref name="update"/> as plain words. The text itself is as written.</summary>
    internal static bool IsPlainWords(ChatResponseUpdate update) =>
        update.AdditionalProperties?.ContainsKey(PlainWordsKey) == true;

    private readonly ISprkChatAgent _inner;
    private readonly IServiceProvider _rootServices;
    private readonly SafetyPerimeterSignal _signal;
    private readonly string _sessionId;
    private readonly ILogger _logger;
    private readonly ChatTurnScanInput? _turnInput;

    /// <param name="inner">The wrapped agent (rest of the middleware pipeline + core agent).</param>
    /// <param name="rootServices">ROOT provider — a fresh scope is created per turn (never a captured Scoped dep).</param>
    /// <param name="signal">Shared per-turn holder written here and read by the gate's overlay-2 probe.</param>
    /// <param name="sessionId">Opaque session id (logging correlation only).</param>
    /// <param name="logger">Logger (ADR-015: identifiers + outcome only, never content).</param>
    public PromptShieldChatMiddleware(
        ISprkChatAgent inner,
        IServiceProvider rootServices,
        SafetyPerimeterSignal signal,
        string sessionId,
        ILogger logger,
        ChatTurnScanInput? turnInput = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _rootServices = rootServices ?? throw new ArgumentNullException(nameof(rootServices));
        _signal = signal ?? throw new ArgumentNullException(nameof(signal));
        _sessionId = sessionId ?? throw new ArgumentNullException(nameof(sessionId));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _turnInput = turnInput;
    }

    /// <summary>
    /// Whether the shield is wired onto the interactive chat pipeline. True only when
    /// <see cref="ChatPipelineEnabledConfigKey"/> parses to <c>true</c>. Absent / unparseable / "false"
    /// ⇒ false (feature off = byte-identical to pre-F-8: no scan, no block, gate probe unfed). DEGRADED
    /// (configured-but-failing) is a RUNTIME outcome of an enabled shield, NOT this switch.
    /// </summary>
    public static bool IsChatPipelineEnabled(IConfiguration? configuration)
    {
        var raw = configuration?[ChatPipelineEnabledConfigKey];
        return bool.TryParse(raw, out var enabled) && enabled;
    }

    /// <inheritdoc />
    public ChatContext Context => _inner.Context;

    /// <inheritdoc />
    public CitationContext? Citations => _inner.Citations;

    /// <inheritdoc />
    public AgentTurnContract? TurnContract => _inner.TurnContract;

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> SendMessageAsync(
        string message,
        IReadOnlyList<AiChatMessage> history,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Per-turn reset FIRST so the gate always reads THIS turn's verdict, never a stale one from a
        // prior turn on the same (reused) agent instance.
        _signal.Set(false);

        // Scan happens in a helper (no yield in its try/catch). ScanAsync fails open internally, so a
        // null result here means "no scan available" (service missing) — treated as not-blocked, not-degraded.
        // The parts belong to one composed message. For any other message the whole text is the prompt: never less is scanned.
        var turn = _turnInput?.ComposedMessage == message ? _turnInput : new ChatTurnScanInput(message, message, []);
        var shieldResult = await ScanAsync(turn, cancellationToken).ConfigureAwait(false);

        var fitsOneScan = ChatTurnScanInput.FitsOneScan(turn.TypedMessage, turn.Documents);
        if (shieldResult is { InputNotAccepted: true })
        {
            // Attached text that was not scanned in full is not used. What is left has to pass a scan of its own.
            foreach (var less in turn.WithFewerFiles())
            {
                turn = less;
                shieldResult = await ScanAsync(turn, cancellationToken).ConfigureAwait(false);
                if (shieldResult is not { InputNotAccepted: true })
                {
                    break;
                }
            }
        }

        if (shieldResult is { IsBlocked: true })
        {
            _logger.LogWarning(
                "[F-8][prompt-shield] injection BLOCKED (hard block) — session={SessionId} reason={Reason} attackType={AttackType} latencyMs={LatencyMs:F1}",
                _sessionId, shieldResult.BlockReason, shieldResult.DetectedAttackType, shieldResult.LatencyMs);

            // Coherent user-facing response via the NORMAL token channel: the endpoint's stream loop
            // renders update.Text as a `token` SSE event, so the user sees an ordinary assistant message
            // — never a protocol-level error frame or a silent hang. The inner LLM/tool loop is skipped.
            yield return UnansweredUpdate(InjectionBlockedMessage);
            yield break;
        }

        if (shieldResult is { InputNotAccepted: true })
        {
            _logger.LogWarning(
                "[F-8][prompt-shield] message not scanned in full — turn not answered, session={SessionId}", _sessionId);
            yield return UnansweredUpdate(
                ChatTurnScanInput.FitsOneScan(turn.TypedMessage, turn.Documents) ? MessageNotCheckedMessage : MessageTooLongMessage);
            yield break;
        }

        var degraded = shieldResult?.FailedOpen ?? false;
        _signal.Set(degraded);

        if (degraded)
        {
            _logger.LogWarning(
                "[F-8][prompt-shield] perimeter DEGRADED (fail-open) — session={SessionId}; gated WRITES will require confirmation this turn (overlay 2).",
                _sessionId);
        }
        else if (shieldResult is not null)
        {
            _logger.LogInformation(
                "[F-8][prompt-shield] scan PASSED — session={SessionId} latencyMs={LatencyMs:F1}",
                _sessionId, shieldResult.LatencyMs);
        }

        if (turn.LeftOutFiles.Count > 0)
        {
            _logger.LogInformation(
                "[F-8][prompt-shield] attached text left out — session={SessionId} files={FileCount} leftOut={LeftOutCount}",
                _sessionId, turn.FileNames.Count + turn.LeftOutFiles.Count, turn.LeftOutFiles.Count);

            // Said here and not left to the model.
            var note = TextUpdate(string.Join(" ", turn.LeftOutFiles.Select(f => f.FitsAlone && !fitsOneScan ? LeftOutTogetherNote(f.Name) : SessionFileTextCheck.NotInFullNote(f.Name))) + "\n\n");
            note.AdditionalProperties = new AdditionalPropertiesDictionary { [PlainWordsKey] = true };
            yield return note;
        }

        // Pass every token through UNCHANGED (the middleware never mutates the inner stream). When a capability was not started, the
        // person is told here and not by the model: once in a turn, before what the model says next.
        var notStartedSaid = false;
        var afterText = false;
        await foreach (var update in _inner.SendMessageAsync(turn.ComposedMessage, history, cancellationToken).ConfigureAwait(false))
        {
            if (_signal.NotStarted && !notStartedSaid)
            {
                notStartedSaid = true;
                yield return NotStartedUpdate(afterText);
            }

            afterText |= !string.IsNullOrEmpty(update.Text);
            yield return update;
        }

        if (_signal.NotStarted && !notStartedSaid)
        {
            yield return NotStartedUpdate(afterText);
        }
    }

    /// <summary>
    /// <see cref="NotStartedMessage"/> as a paragraph of its own. It is not marked as plain words: the page counts those from the
    /// start of the answer, and this can come after text of the model.
    /// </summary>
    private static ChatResponseUpdate NotStartedUpdate(bool afterText) =>
        TextUpdate((afterText ? "\n\n" : string.Empty) + NotStartedMessage + "\n\n");

    private static ChatResponseUpdate TextUpdate(string text) => new(ChatRole.Assistant, text);

    private static ChatResponseUpdate UnansweredUpdate(string text)
    {
        var update = TextUpdate(text);
        update.AdditionalProperties = new AdditionalPropertiesDictionary { [UnansweredTurnKey] = true };
        return update;
    }

    /// <summary>
    /// Runs the shield in a FRESH per-turn DI scope (captive-dependency-safe). Returns the scan result,
    /// or <c>null</c> when no <see cref="IPromptShieldService"/> is registered (treated as no-scan /
    /// not-degraded). Any scope/resolution fault fails OPEN (returns a FailedOpen result) so a shield
    /// infrastructure error can never silently drop the turn.
    /// </summary>
    private async Task<PromptShieldResult?> ScanAsync(ChatTurnScanInput turn, CancellationToken ct)
    {
        try
        {
            // Fresh scope, disposed as soon as the scan completes — the shield is never held across the
            // (long) inner streaming phase, and the agent-creation scope is not touched.
            using var scope = _rootServices.CreateScope();
            var shield = scope.ServiceProvider.GetService<IPromptShieldService>();
            if (shield is null)
            {
                _logger.LogWarning(
                    "[F-8][prompt-shield] IPromptShieldService not registered — scan skipped (fail-open), session={SessionId}",
                    _sessionId);
                return null;
            }

            var docs = new List<string>(turn.Documents);
            docs.AddRange(ExtractSourceDocuments());
            var request = new PromptShieldRequest(turn.TypedMessage, docs.Count > 0 ? docs : null);
            return await shield.ScanAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // ScanAsync already fails open on API errors; this guards scope/resolution faults.
            _logger.LogWarning(ex,
                "[F-8][prompt-shield] scan threw unexpectedly — failing OPEN (perimeter degraded), session={SessionId}",
                _sessionId);
            return PromptShieldResult.FailOpen(0);
        }
    }

    /// <summary>
    /// Turn-scoped document passages available on the inner agent's <see cref="CitationContext"/>.
    /// On the loop-based agent these are populated by search handlers DURING the turn, so at pre-LLM time
    /// the list is typically empty and the scan covers the USER MESSAGE (the primary F-8 concern —
    /// direct injection in the user turn). ADR-015: excerpts go to the Content Safety API, never to logs.
    /// </summary>
    private IReadOnlyList<string> ExtractSourceDocuments()
    {
        var citations = _inner.Citations;
        if (citations is null)
        {
            return [];
        }

        return citations.GetCitations()
            .Select(c => c.Excerpt)
            .Where(excerpt => !string.IsNullOrWhiteSpace(excerpt))
            .Select(excerpt => excerpt!)
            .ToList()
            .AsReadOnly();
    }
}
