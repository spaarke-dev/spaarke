namespace Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

/// <summary>How an office number matched the rights. Mirrors the IP module's <c>IpRightMatchOutcome</c> member for member (IP task 033).</summary>
internal enum OfficeNumberMatchOutcome
{
    /// <summary>No right at the office holds the number.</summary>
    None,

    /// <summary>Exactly one right holds it.</summary>
    Matched,

    /// <summary>Two or more rights hold it. Never resolved by guessing.</summary>
    Ambiguous,
}

/// <summary>
/// The answer of <see cref="IOfficeNumberMatcher"/>. Mirrors the IP module's <c>IpRightMatch(Outcome, RightIds, Code)</c>: one id for
/// <see cref="OfficeNumberMatchOutcome.Matched"/>, every candidate for <see cref="OfficeNumberMatchOutcome.Ambiguous"/>, none for
/// <see cref="OfficeNumberMatchOutcome.None"/>; <see cref="Code"/> is a stable outcome code (logs carry it, never the number).
/// </summary>
internal sealed record OfficeNumberMatch(OfficeNumberMatchOutcome Outcome, IReadOnlyList<Guid> RightIds, string Code)
{
    /// <summary>The matched right; null unless <see cref="Outcome"/> is <see cref="OfficeNumberMatchOutcome.Matched"/>.</summary>
    public Guid? RightId => Outcome == OfficeNumberMatchOutcome.Matched && RightIds.Count == 1 ? RightIds[0] : null;
}

/// <summary>
/// The office number to right match (step 1 of the asset match, spec U-18). The ONE implementation is the IP module's
/// <c>IpRightNumberMatcher.MatchAsync(officeSt3Code, printedNumber, numberKind, ct)</c> (spaarke-ip-module-r1 task 033), which is not on this
/// project's branch yet; this seam has exactly its signature and outcomes, so that the wiring when it arrives is one adapter and one
/// registration (task 505 notes) and nothing here is rewritten. Do not build a second matcher behind it.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md 11, ADR-010).</b> Existing: <c>IpRightNumberMatcher</c> (IP branch only; this task may not take
/// code from it). Extension: not possible before it reaches master. Cost of doing nothing: step 1 cannot be written or tested without
/// compiling against another project's unmerged file. The seam has two implementations the day the adapter lands (the adapter and the
/// fail-closed default) and a fake in every test.
/// </remarks>
internal interface IOfficeNumberMatcher
{
    /// <param name="officeSt3Code">The office (<c>US</c>, <c>EP</c>, <c>WO</c>); null searches every office.</param>
    /// <param name="printedNumber">The number as printed (<c>18/412,345</c>); the implementation normalises it.</param>
    /// <param name="numberKind">Which number it is; null looks at every kind.</param>
    Task<OfficeNumberMatch> MatchAsync(string? officeSt3Code, string? printedNumber, OfficeNumberKind? numberKind, CancellationToken ct);
}

/// <summary>
/// The default <see cref="IOfficeNumberMatcher"/> until the IP matcher is wired (ADR-032 Null Object, fail closed): it matches nothing, so
/// a notice has no right and becomes an unresolved item, never a guessed right. The adapter replaces it by being registered after it.
/// </summary>
internal sealed class UnavailableOfficeNumberMatcher : IOfficeNumberMatcher
{
    internal const string UnavailableCode = "office_number_matcher_unavailable";

    public Task<OfficeNumberMatch> MatchAsync(string? officeSt3Code, string? printedNumber, OfficeNumberKind? numberKind, CancellationToken ct) =>
        Task.FromResult(new OfficeNumberMatch(OfficeNumberMatchOutcome.None, [], UnavailableCode));
}

/// <summary>
/// The last step of the asset match: an AI suggestion of the right a notice is about, when every deterministic step found nothing. A
/// suggestion only: the matcher marks it a weak match, so the candidate is red and a person confirms (FR-33; ADR-013: AI never produces a
/// green result). The right is the one the model names from the right's own context, so the real implementation belongs to the interpreter
/// facade (task 508), which always runs after the right is known or proposed.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md 11, ADR-010, ADR-018, ADR-032).</b> Existing: <c>AiClassificationRung</c> classifies an email and
/// proposes record TYPES; it never names a record. Extension: not possible, it has no target. Cost of doing nothing: the "AI last" step of
/// FR-31 has nowhere to plug in. The default is the Null Object, which is the kill switch: with no real implementation registered no model is
/// called. The implementation that task 508 registers carries its own ADR-018 flag, rate limit (ADR-016) and execution spine (ADR-043).
/// </remarks>
internal interface IOfficeAssetSuggester
{
    /// <summary>The right ids the model suggests (at most a few), best first; empty when it has none or is switched off.</summary>
    Task<IReadOnlyList<Guid>> SuggestAsync(AssetSuggestionRequest request, CancellationToken ct);
}

/// <summary>What the suggester is given: ids and the office only, never the text (the implementation reads the email through its own governed path, ADR-015).</summary>
/// <param name="CommunicationRef">The signal reference of the email (the communication id).</param>
/// <param name="Office">The office the notice came from.</param>
internal sealed record AssetSuggestionRequest(string CommunicationRef, string Office);

/// <summary>The default <see cref="IOfficeAssetSuggester"/> (ADR-032 Null Object): suggests nothing and calls nothing.</summary>
internal sealed class NullOfficeAssetSuggester : IOfficeAssetSuggester
{
    public Task<IReadOnlyList<Guid>> SuggestAsync(AssetSuggestionRequest request, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);
}
