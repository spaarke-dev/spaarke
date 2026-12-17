using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

/// <summary>Which step of the asset match found the right.</summary>
internal enum AssetMatchMethod
{
    /// <summary>Step 1: the printed office number, through the IP number matcher (spec U-18).</summary>
    OfficeNumber,

    /// <summary>Step 2: <c>IdentifierReverseLookupRung</c>.</summary>
    ExternalIdentifier,

    /// <summary>Step 3: <c>ThreadContinuityRung</c>.</summary>
    ThreadContinuity,

    /// <summary>Step 4: <c>ParticipantCorrelationRung</c>.</summary>
    ParticipantCorrelation,

    /// <summary>Step 5: an AI suggestion. Always a weak match.</summary>
    AiSuggestion,
}

internal enum AssetMatchState
{
    /// <summary>One right.</summary>
    Matched,

    /// <summary>Two or more rights tie at the step that found any: never resolved by guessing.</summary>
    Ambiguous,

    /// <summary>No step found a right.</summary>
    None,
}

/// <summary>The asset match of one notice: the right (or the tied rights), how it was found and how far it can be trusted.</summary>
internal sealed record AssetMatchResult(
    AssetMatchState State,
    Guid? RightId,
    RightMatch Match,
    AssetMatchMethod? Method,
    IReadOnlyList<Guid> RightIds,
    string Code)
{
    internal static AssetMatchResult NoRight(string code) => new(AssetMatchState.None, null, RightMatch.Weak, null, [], code);
}

/// <summary>
/// spaarke-rules-engine-r1 task 505 (FR-31; design 9.1 step 2): finds the right an office notice is about, in this order, stopping at the
/// first step that finds any: (1) the printed office number through <see cref="IOfficeNumberMatcher"/> (the IP module's one matcher, reused,
/// spec U-18); (2) <c>IdentifierReverseLookupRung</c>; (3) <c>ThreadContinuityRung</c>; (4) <c>ParticipantCorrelationRung</c>; (5) an AI
/// suggestion, last and a suggestion only.
/// </summary>
/// <remarks>
/// <para><b>Rights only.</b> A rung answers with a regarding target of any type (a matter, a person, an organisation). A docketing candidate
/// is filed under a RIGHT, so only a <c>sprk_ipright</c> target counts; the other targets are context and are counted, never used. No new
/// rung type is built (the brief's escalation trigger): the existing rungs are asked and filtered.</para>
/// <para><b>Fail closed.</b> Two rights at one step are <see cref="AssetMatchState.Ambiguous"/> and the later steps are not tried (a weaker step
/// must not pick between two stronger candidates). Two different numbers of one notice that match two different rights are ambiguous. A step
/// that faults is a step that found nothing (logged by type, never with content). Numbers in a notice that match nothing, and a matcher that
/// is unavailable, leave the notice without a right; it is never given one it did not earn.</para>
/// <para><b>Trust.</b> The office number and an explicit-reference rung at 0.85 or more are an <see cref="RightMatch.Exact"/> match; thread
/// continuity from an unconfirmed parent, participant correlation and the AI suggestion are <see cref="RightMatch.Weak"/>, which the gate
/// (task 500) turns red. The AI step never produces an exact match.</para>
/// <para>Logs carry outcome codes and counts only (ADR-015).</para>
/// </remarks>
internal sealed class AssetMatcher
{
    /// <summary>The right table a candidate is filed under; the only rung target that counts.</summary>
    internal const string RightTable = "sprk_ipright";

    /// <summary>A rung match at or above this confidence is an exact match (the default auto-file threshold of the association ladder).</summary>
    internal const double ExactConfidence = 0.85;

    internal const string MatchedCode = "rules.office.asset_matched";
    internal const string AmbiguousCode = "rules.office.asset_ambiguous";
    internal const string NoMatchCode = "rules.office.asset_none";

    private readonly IOfficeNumberMatcher _numbers;
    private readonly IReadOnlyList<(AssetMatchMethod Method, IAssociationRung Rung)> _rungs;
    private readonly IOfficeAssetSuggester _suggester;
    private readonly ILogger<AssetMatcher> _logger;

    public AssetMatcher(
        IOfficeNumberMatcher numbers,
        IEnumerable<IAssociationRung> rungs,
        IOfficeAssetSuggester suggester,
        ILogger<AssetMatcher> logger)
        : this(numbers, Select(rungs), suggester, logger)
    {
    }

    /// <summary>The steps 2-4 given explicitly (tests give fakes of the rung interface; the rung classes are sealed).</summary>
    internal AssetMatcher(
        IOfficeNumberMatcher numbers,
        IReadOnlyList<(AssetMatchMethod Method, IAssociationRung Rung)> rungs,
        IOfficeAssetSuggester suggester,
        ILogger<AssetMatcher> logger)
    {
        _numbers = numbers ?? throw new ArgumentNullException(nameof(numbers));
        _rungs = rungs ?? throw new ArgumentNullException(nameof(rungs));
        _suggester = suggester ?? throw new ArgumentNullException(nameof(suggester));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private static IReadOnlyList<(AssetMatchMethod, IAssociationRung)> Select(IEnumerable<IAssociationRung> rungs)
    {
        ArgumentNullException.ThrowIfNull(rungs);
        var all = rungs.ToList();
        var steps = new List<(AssetMatchMethod, IAssociationRung)>();
        void Add(AssetMatchMethod method, Type type)
        {
            // A rung that is not registered is a step that finds nothing (an environment without the rung); the match still runs.
            if (all.FirstOrDefault(r => r.GetType() == type) is { } rung)
            {
                steps.Add((method, rung));
            }
        }

        Add(AssetMatchMethod.ExternalIdentifier, typeof(IdentifierReverseLookupRung));
        Add(AssetMatchMethod.ThreadContinuity, typeof(ThreadContinuityRung));
        Add(AssetMatchMethod.ParticipantCorrelation, typeof(ParticipantCorrelationRung));
        return steps;
    }

    /// <summary>Finds the right of one notice.</summary>
    /// <param name="message">The email (the rungs read it; this class does not log it).</param>
    /// <param name="numbers">The numbers the notice prints for its own asset (<see cref="OfficeNoticeReader.Numbers"/>).</param>
    /// <param name="office">The office the notice came from.</param>
    /// <param name="communicationRef">The signal reference of the email, for the AI suggester.</param>
    internal async Task<AssetMatchResult> MatchAsync(
        NormalizedMessage message, IReadOnlyList<OfficeNumberRef> numbers, string office, string communicationRef, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(numbers);

        // Step 1: the printed office numbers.
        var (byNumber, numberAmbiguous) = await MatchNumbersAsync(numbers, ct).ConfigureAwait(false);
        if (byNumber.Count > 0 || numberAmbiguous)
        {
            return Decide(byNumber.ToHashSet(), AssetMatchMethod.OfficeNumber, RightMatch.Exact, numberAmbiguous);
        }

        // Steps 2-4: the existing association rungs, asked as they are and filtered to rights.
        var context = new AssociationContext();
        foreach (var (method, rung) in _rungs)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<RungMatch> matches;
            try
            {
                matches = await rung.EvaluateAsync(message, context, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("[RULES-OFFICE] asset step {Method} faulted ({ExceptionType}); it found nothing.", method, ex.GetType().Name);
                continue;
            }

            var rights = matches.Where(m => string.Equals(m.Target?.LogicalName, RightTable, StringComparison.Ordinal)).ToList();
            if (rights.Count == 0)
            {
                if (matches.Count > 0)
                {
                    _logger.LogDebug("[RULES-OFFICE] asset step {Method}: {Other} match(es) on records that are not rights (context only).", method, matches.Count);
                }

                continue;
            }

            var ids = rights.Select(m => m.Target!.Id).ToHashSet();
            var exact = ids.Count == 1 && rights.All(m => m.Confidence >= ExactConfidence) && method != AssetMatchMethod.ParticipantCorrelation;
            return Decide(ids, method, exact ? RightMatch.Exact : RightMatch.Weak);
        }

        // Step 5: AI last, a suggestion only.
        IReadOnlyList<Guid> suggested;
        try
        {
            suggested = await _suggester.SuggestAsync(new AssetSuggestionRequest(communicationRef, office), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("[RULES-OFFICE] the asset suggester faulted ({ExceptionType}); it suggested nothing.", ex.GetType().Name);
            suggested = [];
        }

        var suggestions = suggested.Where(id => id != Guid.Empty).ToHashSet();
        return suggestions.Count > 0
            ? Decide(suggestions, AssetMatchMethod.AiSuggestion, RightMatch.Weak)
            : AssetMatchResult.NoRight(NoMatchCode);
    }

    /// <summary>Every right the numbers name, and whether one number alone named two rights.</summary>
    private async Task<(List<Guid> Ids, bool Ambiguous)> MatchNumbersAsync(IReadOnlyList<OfficeNumberRef> numbers, CancellationToken ct)
    {
        var ambiguous = false;
        var ids = new List<Guid>();
        foreach (var number in numbers)
        {
            ct.ThrowIfCancellationRequested();
            OfficeNumberMatch match;
            try
            {
                match = await _numbers.MatchAsync(number.Office, number.PrintedNumber, number.Kind, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("[RULES-OFFICE] the office number matcher faulted ({ExceptionType}); that number found nothing.", ex.GetType().Name);
                continue;
            }

            _logger.LogDebug("[RULES-OFFICE] office number step: {OutcomeCode}, {Count} right(s).", match.Code, match.RightIds.Count);
            ambiguous |= match.Outcome == OfficeNumberMatchOutcome.Ambiguous;

            if (match.Outcome != OfficeNumberMatchOutcome.None)
            {
                ids.AddRange(match.RightIds.Where(id => id != Guid.Empty));
            }
        }

        return (ids, ambiguous);
    }

    private AssetMatchResult Decide(HashSet<Guid> ids, AssetMatchMethod method, RightMatch match, bool ambiguousAlready = false)
    {
        if (ids.Count == 1 && !ambiguousAlready)
        {
            var id = ids.First();
            _logger.LogInformation("[RULES-OFFICE] asset matched at step {Method} ({Match}).", method, match);
            return new AssetMatchResult(AssetMatchState.Matched, id, match, method, [id], MatchedCode);
        }

        var tied = ids.Order().ToList();
        _logger.LogInformation("[RULES-OFFICE] asset ambiguous at step {Method}: {Count} rights.", method, tied.Count);
        return new AssetMatchResult(AssetMatchState.Ambiguous, null, RightMatch.Weak, method, tied, AmbiguousCode);
    }
}
