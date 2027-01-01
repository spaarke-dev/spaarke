namespace Sprk.Bff.Api.Services.Ai.Chat.Middleware;

/// <summary>
/// Per-agent, per-turn holder for the safety-perimeter degraded signal (audit finding F-8 follow-up).
///
/// The PRODUCER is <see cref="PromptShieldChatMiddleware"/>: at the start of every turn it resets this
/// holder, runs the PromptShield scan, and writes THIS turn's fail-open verdict
/// (<see cref="Safety.PromptShieldResult.FailedOpen"/>) here. The CONSUMER is
/// <see cref="SideEffectGateAIFunction"/> — Policy v2 overlay 2: when the perimeter fails open, a tool of Tier 2 or higher asks for a
/// confirmation, and a tool that would run without asking runs only when it only reads (<see cref="ChatToolHandlerReads"/>).
/// <see cref="BindingCapabilityTool"/> and <see cref="UnansweredCheckAIFunction"/> read it too. Each reads it when it is called, and
/// reports here that it did not start something; the producer then tells the person.
///
/// <para>
/// <b>Why a shared mutable holder is correct (not a global static):</b> exactly ONE instance is
/// created per <see cref="SprkChatAgentFactory.CreateAgentAsync"/> call and shared between that agent's
/// gate wrap-sites and its shield middleware. Chat turns on a session are SEQUENTIAL, so the middleware
/// resetting-then-setting the value at the top of each <c>SendMessageAsync</c> — before the LLM tool
/// loop that invokes the gate — guarantees the gate reads the current turn's verdict. It is never a
/// process-global; distinct agents (and distinct sessions) get distinct holders.
/// </para>
///
/// <para>
/// <b>A nested turn</b> (<see cref="AdvisoryCapabilityRunner"/>) has a holder of its own over the one of the turn that it runs in. When
/// the outer turn has no answer, the nested one has none either, whatever its own check says. What it does not start is reported to the
/// outer holder, so the person is told by the outer turn, once.
/// </para>
/// </summary>
/// <param name="outer">The holder of the turn that this one runs in; null for a turn of its own.</param>
public sealed class SafetyPerimeterSignal(SafetyPerimeterSignal? outer = null)
{
    private volatile bool _degraded;
    private volatile bool _notStarted;

    /// <summary>True when the PromptShield scan of the current turn, or of the turn that it runs in, FAILED OPEN (timeout / 429 / 5xx / auth / parse).</summary>
    public bool Degraded => _degraded || outer is { Degraded: true };

    /// <summary>
    /// True when a capability that the current turn asked for was not started (<see cref="MarkNotStarted"/>). Never true for a nested
    /// turn: the outer one says it.
    /// </summary>
    public bool NotStarted => _notStarted;

    /// <summary>
    /// Sets the current turn's degraded verdict (idempotent; called by the shield producer before the tools of the turn run).
    /// Clears <see cref="NotStarted"/>.
    /// </summary>
    public void Set(bool degraded)
    {
        _degraded = degraded;
        _notStarted = false;
    }

    /// <summary>Reports that a capability was not started in the current turn; a nested turn reports it to the outer one.</summary>
    public void MarkNotStarted()
    {
        if (outer is not null)
        {
            outer.MarkNotStarted();
        }
        else
        {
            _notStarted = true;
        }
    }
}
