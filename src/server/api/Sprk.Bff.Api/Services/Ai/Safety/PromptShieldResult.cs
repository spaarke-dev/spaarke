namespace Sprk.Bff.Api.Services.Ai.Safety;

/// <summary>
/// Outcome of a Prompt Shields scan.
/// </summary>
/// <param name="IsBlocked">
/// True when an attack was detected and the request MUST be blocked before reaching the LLM.
/// False when safe to proceed, or when the Content Safety service was unavailable (fail-open).
/// </param>
/// <param name="BlockReason">
/// The category of attack detected, or <see cref="PromptShieldBlockReason.None"/> when not blocked.
/// </param>
/// <param name="DetectedAttackType">
/// The raw attack type string returned by the API (e.g. "UserPromptAttack", "DocumentAttack").
/// Null when not blocked or when the service was unavailable.
/// </param>
/// <param name="BlockedDocumentIndexes">
/// Zero-based indexes into <see cref="PromptShieldRequest.Documents"/> that contained an attack.
/// Empty when the block reason is not <see cref="PromptShieldBlockReason.DocumentInjection"/>.
/// </param>
/// <param name="LatencyMs">
/// Wall-clock time (milliseconds) spent calling the Content Safety API, whether or not the request was blocked.
/// Without an answer in full at the time limit it is the time waited, not the time of an answer.
/// </param>
public sealed record PromptShieldResult(
    bool IsBlocked,
    PromptShieldBlockReason BlockReason,
    string? DetectedAttackType,
    IReadOnlyList<int> BlockedDocumentIndexes,
    double LatencyMs)
{
    /// <summary>
    /// True when the Content Safety service did NOT complete the scan (429 / 5xx / timeout /
    /// network / auth / parse failure) or did not accept the text in full (<see cref="InputNotAccepted"/>). The caller decides
    /// whether the request goes on.
    /// Distinguishes fail-open from a genuinely safe scan for the shield-coverage counter
    /// (<c>ai.safety.shield_evaluations</c>, AI-ARCHITECTURE assessment rec 2a) — both have
    /// <see cref="IsBlocked"/> = false.
    /// </summary>
    public bool FailedOpen { get; init; }

    /// <summary>
    /// True when the scan failed open because Content Safety REFUSED the BFF's identity (HTTP 401/403) or the
    /// credential could not produce a token. Always implies <see cref="FailedOpen"/>. Kept distinct from other
    /// fail-open causes because it is not transient: every scan in the environment rides unshielded until the role
    /// assignment or credential is fixed (task 230b — the stamp has no key to fall back to).
    /// </summary>
    public bool AuthRefused { get; init; }

    /// <summary>
    /// True when the cause lies in the text and not in the service. Always implies <see cref="FailedOpen"/>. Kept distinct because the
    /// same text ends the same way again.
    /// </summary>
    public bool InputNotAccepted { get; init; }

    /// <summary>
    /// Convenience factory: safe result (not blocked). Only when every part of the text was answered.
    /// </summary>
    public static PromptShieldResult Safe(double latencyMs) =>
        new(false, PromptShieldBlockReason.None, null, [], latencyMs);

    /// <summary>
    /// Convenience factory: fail-open result when the service is unavailable.
    /// Callers MUST log a warning before returning this result.
    /// </summary>
    public static PromptShieldResult FailOpen(double latencyMs) =>
        new(false, PromptShieldBlockReason.None, null, [], latencyMs) { FailedOpen = true };

    /// <summary>
    /// Fail-open result when Content Safety refused the BFF's identity (HTTP 401/403) or no token could be
    /// acquired. Callers MUST log an error before returning this result.
    /// </summary>
    public static PromptShieldResult FailOpenAuthRefused(double latencyMs) =>
        new(false, PromptShieldBlockReason.None, null, [], latencyMs) { FailedOpen = true, AuthRefused = true };

    /// <summary>Fail-open result when the text was not accepted. Callers MUST log a warning first.</summary>
    public static PromptShieldResult FailOpenInputNotAccepted(double latencyMs) =>
        new(false, PromptShieldBlockReason.None, null, [], latencyMs) { FailedOpen = true, InputNotAccepted = true };
}

/// <summary>
/// Identifies which class of prompt injection attack was detected.
/// </summary>
public enum PromptShieldBlockReason
{
    /// <summary>No attack detected — request is safe to forward to the LLM.</summary>
    None = 0,

    /// <summary>
    /// A direct jailbreak attempt was found in the user's chat message
    /// (maps to <c>userPromptAttack</c> in the Prompt Shields API).
    /// </summary>
    UserInjection = 1,

    /// <summary>
    /// An indirect prompt injection attack was found in one or more retrieved document passages
    /// (maps to <c>documentAttack</c> in the Prompt Shields API).
    /// </summary>
    DocumentInjection = 2,
}
