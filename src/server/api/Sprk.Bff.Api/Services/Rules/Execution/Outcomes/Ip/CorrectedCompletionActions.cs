using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>A recorded Action, as the reader that asks has it: what <see cref="CorrectedCompletionActions"/> needs of its row.</summary>
/// <param name="EventId">The Action.</param>
/// <param name="RightId">The right it is about, as the asking reader established it.</param>
/// <param name="TypeCode">Its type code.</param>
/// <param name="IntentKey">Its intent key: for a renewal period's completion Action, <see cref="CompletionActionKey"/>'s.</param>
/// <param name="RuleKey">The rule in its stamp.</param>
/// <param name="RuleVersion">That rule's version.</param>
/// <param name="ReleaseId">The release in its stamp.</param>
internal sealed record RecordedAction(Guid EventId, Guid RightId, string? TypeCode, string? IntentKey, string? RuleKey, int? RuleVersion, string? ReleaseId);

/// <summary>What <see cref="CorrectedCompletionActions"/> says of one Action.</summary>
internal enum ActionCorrectionState
{
    /// <summary>No renewal period's completion Action, or one whose recorded outcome holds.</summary>
    NotCorrected,

    /// <summary>The outcome it records was the mistaken one, and another one is true.</summary>
    Corrected,

    /// <summary>The records do not say it, and reading them again does not change that (<see cref="ActionCorrection.Code"/>).</summary>
    CannotTell,

    /// <summary>A read faulted: another try can answer. Never taken for one of the others.</summary>
    NotRead,
}

/// <summary>The answer about one Action.</summary>
/// <param name="State">What it is.</param>
/// <param name="Period">The renewal period its key names; null for an Action of no renewal period.</param>
/// <param name="Code">Why it cannot be told or was not read (<see cref="ActionCorrectionCodes"/>); null otherwise.</param>
/// <param name="AnsweringTypeCode">For a corrected Action: the type of the Action that records the outcome of the last settlement; null when that outcome
/// plans no next period (Abandoned), so no Action answers.</param>
internal sealed record ActionCorrection(ActionCorrectionState State, int? Period, string? Code = null, string? AnsweringTypeCode = null)
{
    /// <summary>It cannot be told because of a record of the right that does not say which period it is about: the same goes for every period of the right.</summary>
    internal bool EveryPeriod { get; init; }

    internal static readonly ActionCorrection NoPeriod = new(ActionCorrectionState.NotCorrected, null);
}

/// <summary>Which Action answers for the period of a corrected one (<see cref="CorrectedCompletionActions.AnsweringAsync"/>).</summary>
/// <param name="ActionId">The Action; null when none answers, none is recorded yet, or the row that holds its key cannot be used (<paramref name="Code"/>).</param>
/// <param name="Code">Why the row that holds the key cannot be used; null otherwise.</param>
internal sealed record AnsweringAction(Guid? ActionId, string? Code = null);

/// <summary>The stable codes of <see cref="CorrectedCompletionActions"/> (ADR-015).</summary>
internal static class ActionCorrectionCodes
{
    /// <summary>A record about the period, or about the right without a readable period, is not trusted.</summary>
    internal const string RecordNotTrusted = "rules.corrected_action.record_not_trusted";

    /// <summary>The recorded true outcomes of the period do not agree, or a settlement does not say its outcomes.</summary>
    internal const string AnswersDiffer = "rules.corrected_action.answers_differ";

    /// <summary>Which settlement of the period is the last cannot be told.</summary>
    internal const string OrderUnknown = "rules.corrected_action.order_unknown";

    /// <summary>The release in the Action's stamp does not say which Action records an outcome.</summary>
    internal const string ActionUnresolved = "rules.corrected_action.action_unresolved";

    /// <summary>The row that holds the key of the Action that answers is not a verified engine row about the right.</summary>
    internal const string AnswerNotVerified = "rules.corrected_action.answer_not_verified";

    /// <summary>The row of the corrected Action itself is there and is not a verified engine row, while it says that it is the engine's.</summary>
    internal const string SourceNotVerified = "rules.corrected_action.source_not_verified";

    /// <summary>The records or the release could not be read now: retried.</summary>
    internal const string NotRead = "rules.corrected_action.not_read";

    /// <summary>The Action was corrected and none answers for its period (yet).</summary>
    internal const string NoAnswer = "rules.corrected_action.no_answer";

    internal static readonly IReadOnlyList<string> All = [RecordNotTrusted, AnswersDiffer, OrderUnknown, ActionUnresolved, AnswerNotVerified, SourceNotVerified, NotRead, NoAnswer];
}

/// <summary>
/// spaarke-rules-engine-r1 task 405ad (rules 21, 22a, 22b): THE one place that says whether a completion Action of a renewal period was corrected, and which
/// Action answers for the period instead. Asked by the timeline, by its projection and by the recalculation.
/// </summary>
/// <remarks>
/// <para><b>The rule.</b> The Action's key names the period (<see cref="CompletionActionKey"/>). It is corrected when a trusted settled mistake of that period
/// names the outcome the Action records as the mistaken one, and the last settlement's true outcome is recorded by another Action type. It goes by the
/// settlements in their order, never by what the row holds now, because a row can be corrected more than once. A trusted statement in force has no settlement
/// yet, so it marks nothing.</para>
/// <para><b>A damaged statement that was answered.</b> A trusted true outcome counts also when the statement it answers is not trusted
/// (<see cref="RenewalMistakeStatements.IsAnswered"/>). Nothing is taken from that statement, so which outcome was the mistake is not known: an Action whose type
/// records the last trusted outcome is not corrected, and any other Action of the period is.</para>
/// <para><b>Cannot tell</b> is never "corrected" and never "not corrected": any other settled record of the row that is not trusted, whatever its code; any answers of
/// the row that do not agree, also when an older settlement is trusted; a statement in force that is not trusted, about this row or about no readable row
/// of the right; two settlements of one moment; an outcome whose Action type the release does not say. A read that faults is
/// <see cref="ActionCorrectionState.NotRead"/>, kept apart, because another try can answer it.</para>
/// <para><b>Which outcome an Action records</b> is read from the release in the Action's own stamp: the completion Actions of the due Task type of its rule.
/// Paid and Paid by another channel are one Action type, so a change between them marks nothing.</para>
/// <para><b>Computed, never stored.</b> Nothing is written, and both Actions stay. The caller has decided who may ask: IP's records are read as the application.
/// Logs ids and codes only (ADR-015).</para>
/// <para><b>Limit.</b> The key and the row id are those of a period without a mark; a row that was deleted and created again belongs to task 405ah.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpClosedByMistakeReader"/> gives the settlements and
/// <see cref="CompletionActionKey"/> the key. Extension: the reader knows no Action and the key no settlement. Cost of doing nothing: the timeline shows two
/// outcomes for one period and does not say which one holds, and a recalculation plans the next period from both.</para>
/// </remarks>
public sealed class CorrectedCompletionActions
{
    /// <summary>
    /// How many rights IP is asked about at once. IP answers from ONE page of renewal rows (<c>IpRenewalHistorySource.ReadRowsAsync</c>), a page holds 5,000, and a
    /// right has at most <see cref="IpRenewalRowId.MaxPeriod"/> (200) rows of its own: 20 rights are at most 4,000 of them, which leaves room for the rows of design
    /// items. The query names 200 row ids for each right as well, so it stays at 21 conditions. Measured on 2026-12-26: a query of this size (20 rights, 4,000 row
    /// ids) is answered in about 0.6 seconds. An answer of 4,000 rows has not been measured.
    /// </summary>
    internal const int RightsPerRead = 20;

    private static readonly string[] Outcomes =
    [
        IpRenewalDecisionKey.OutcomePaid, IpRenewalDecisionKey.OutcomePaidOtherChannel, IpRenewalDecisionKey.OutcomeNotPayable, IpRenewalDecisionKey.OutcomeAbandoned,
    ];

    private readonly Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IpMistakeStatements>> _statements;
    private readonly Func<string, CancellationToken, Task<ReleaseContentRead>> _release;
    private readonly IEngineEventCreator _claims;
    private readonly ILogger<CorrectedCompletionActions> _logger;

    /// <param name="mistakes">IP's reader of the statements and settlements.</param>
    /// <param name="releases">Reads the release in an Action's stamp.</param>
    /// <param name="claims">Finds the row that holds the key of the Action that answers.</param>
    /// <param name="logger">Ids and codes only.</param>
    internal CorrectedCompletionActions(
        IpClosedByMistakeReader mistakes, ReleaseRulesReader releases, IEngineEventCreator claims, ILogger<CorrectedCompletionActions> logger)
        : this(StatementsOf(mistakes), (releases ?? throw new ArgumentNullException(nameof(releases))).ReadReleaseContentAsync, claims, logger)
    {
    }

    /// <summary>The same over the two reads themselves (tests).</summary>
    internal CorrectedCompletionActions(
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IpMistakeStatements>> statements,
        Func<string, CancellationToken, Task<ReleaseContentRead>> release,
        IEngineEventCreator claims,
        ILogger<CorrectedCompletionActions> logger)
    {
        _statements = statements ?? throw new ArgumentNullException(nameof(statements));
        _release = release ?? throw new ArgumentNullException(nameof(release));
        _claims = claims ?? throw new ArgumentNullException(nameof(claims));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private static Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IpMistakeStatements>> StatementsOf(IpClosedByMistakeReader mistakes) =>
        (mistakes ?? throw new ArgumentNullException(nameof(mistakes))).ReadAsync;

    /// <summary>The renewal period whose completion Action <paramref name="action"/> is; null when its key is no renewal period's.</summary>
    internal static int? PeriodOf(RecordedAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (action.RightId == Guid.Empty || string.IsNullOrWhiteSpace(action.TypeCode) || string.IsNullOrWhiteSpace(action.IntentKey))
            return null;
        for (var period = 1; period <= IpRenewalRowId.MaxPeriod; period++)
        {
            if (string.Equals(CompletionActionKey.For(action.RightId, action.TypeCode, period), action.IntentKey, StringComparison.Ordinal))
                return period;
        }

        return null;
    }

    /// <summary>
    /// What each of <paramref name="actions"/> is, by its id. IP is asked about their rights, <see cref="RightsPerRead"/> at a time, and only when one of them is a
    /// renewal period's completion Action. A read that faults is <see cref="ActionCorrectionState.NotRead"/> for the Actions of its own rights. Only the caller's own
    /// cancellation is thrown.
    /// </summary>
    internal async Task<IReadOnlyDictionary<Guid, ActionCorrection>> JudgeAsync(IReadOnlyCollection<RecordedAction> actions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var answers = new Dictionary<Guid, ActionCorrection>();
        var ofPeriods = new List<(RecordedAction Action, int Period)>();
        foreach (var action in actions)
        {
            if (PeriodOf(action) is { } period)
                ofPeriods.Add((action, period));
            else
                answers[action.EventId] = ActionCorrection.NoPeriod;
        }

        if (ofPeriods.Count == 0)
            return answers;

        var statements = await StatementsAsync(ofPeriods.Select(p => p.Action.RightId), ct).ConfigureAwait(false);
        foreach (var (action, period) in ofPeriods)
        {
            var answer = statements[action.RightId] is { } ofRight
                ? await JudgeOneAsync(action, period, ofRight, ct).ConfigureAwait(false)
                : new ActionCorrection(ActionCorrectionState.NotRead, period, ActionCorrectionCodes.NotRead);
            answers[action.EventId] = answer;
        }

        // Counts only: whether an Action may be named is the caller's to know.
        foreach (var undecided in answers.Values.Where(a => a.State == ActionCorrectionState.CannotTell).GroupBy(a => a.Code))
            _logger.LogWarning("[RULES-CORRECTED] {Count} Action(s): whether they were corrected cannot be told ({Code})", undecided.Count(), undecided.Key);

        return answers;
    }

    /// <summary>
    /// Those of <paramref name="rights"/> with a statement in force that is not trusted and does not say which period it is about: nothing is said about any renewal
    /// period of such a right, whichever Action planned it. What cannot be read now is <see cref="RenewalGuardUnavailableException"/>.
    /// </summary>
    internal async Task<IReadOnlySet<Guid>> RightsWithoutAPeriodAsync(IEnumerable<Guid> rights, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rights);
        var read = await StatementsAsync(rights, ct).ConfigureAwait(false);
        if (read.Values.Any(s => s is null))
            throw new RenewalGuardUnavailableException(ActionCorrectionCodes.NotRead);
        var found = read.Where(r => NamesNoPeriod(r.Value!, r.Key)).Select(r => r.Key).ToHashSet();
        if (found.Count > 0)
        {
            _logger.LogWarning("[RULES-CORRECTED] {Count} right(s) have a record that is not trusted and does not say its period ({Code})",
                found.Count, ActionCorrectionCodes.RecordNotTrusted);
        }

        return found;
    }

    /// <summary>What IP's reader says of each of <paramref name="rights"/>, asked <see cref="RightsPerRead"/> at a time; null for a right whose read faulted.</summary>
    private async Task<Dictionary<Guid, IpMistakeStatements?>> StatementsAsync(IEnumerable<Guid> rights, CancellationToken ct)
    {
        var byRight = new Dictionary<Guid, IpMistakeStatements?>();
        foreach (var some in rights.Distinct().Order().Chunk(RightsPerRead))
        {
            IpMistakeStatements? statements = null;
            try
            {
                statements = await _statements(some, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The settled mistakes' read answered nothing.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-CORRECTED] the settled mistakes of {Rights} right(s) could not be read ({Code}, {ExceptionType})",
                    some.Length, ActionCorrectionCodes.NotRead, ex.GetType().Name);
            }

            foreach (var right in some)
                byRight[right] = statements;
        }

        return byRight;
    }

    private static bool NamesNoPeriod(IpMistakeStatements statements, Guid rightId) =>
        statements.InForce.Any(s => !s.Trusted && s.RenewalId is null && s.RightId == rightId);

    /// <summary>
    /// The Action that answers for the period of <paramref name="corrected"/>, an Action <see cref="JudgeAsync"/> called corrected: the one row that holds the
    /// key of the last settlement's Action type, verified and about the same right. A read that faults throws.
    /// </summary>
    internal async Task<AnsweringAction> AnsweringAsync(RecordedAction corrected, ActionCorrection correction, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(corrected);
        ArgumentNullException.ThrowIfNull(correction);
        if (correction is not { State: ActionCorrectionState.Corrected, Period: { } period })
            throw new ArgumentException("Only a corrected Action has another one that answers for its period.", nameof(correction));
        if (correction.AnsweringTypeCode is not { } type)
            return new AnsweringAction(null);

        var holder = await _claims.FindClaimAsync(CompletionActionKey.For(corrected.RightId, type, period), ct).ConfigureAwait(false);
        if (holder is null)
            return new AnsweringAction(null);
        return holder.Verified && holder.RightId == corrected.RightId && holder.EventId != corrected.EventId
            ? new AnsweringAction(holder.EventId)
            : new AnsweringAction(null, ActionCorrectionCodes.AnswerNotVerified);
    }

    private async Task<ActionCorrection> JudgeOneAsync(RecordedAction action, int period, IpMistakeStatements statements, CancellationToken ct)
    {
        var row = IpRenewalRowId.RowIdOf(action.RightId, null, period);
        if (NamesNoPeriod(statements, action.RightId))
            return CannotTell(period, ActionCorrectionCodes.RecordNotTrusted) with { EveryPeriod = true };
        var damaged = statements.SettledNotTrusted.Where(s => s.RenewalId == row).ToList();
        if (!damaged.TrueForAll(RenewalMistakeStatements.IsAnswered) || statements.InForce.Any(s => !s.Trusted && s.RenewalId == row))
            return CannotTell(period, ActionCorrectionCodes.RecordNotTrusted);

        if (statements.Clashes.Any(c => c.RenewalId == row))
            return CannotTell(period, ActionCorrectionCodes.AnswersDiffer);

        // An answered statement that is not trusted has its true outcome, from the answer, and no mistaken one.
        var settled = statements.Settled.Where(s => s.RenewalId == row).Concat(damaged).ToList();
        if (settled.Count == 0)
            return new ActionCorrection(ActionCorrectionState.NotCorrected, period);
        if (settled.Any(s => !Outcomes.Contains(s.TrueOutcome, StringComparer.Ordinal))
            || settled.Except(damaged).Any(s => !Outcomes.Contains(s.MistakenOutcome, StringComparer.Ordinal)))
            return CannotTell(period, ActionCorrectionCodes.AnswersDiffer);
        if (settled.Any(s => s.SettledOn is null) || settled.Select(s => s.SettledOn).Distinct().Count() != settled.Count)
            return CannotTell(period, ActionCorrectionCodes.OrderUnknown);

        ReleaseContentRead read;
        try
        {
            if (string.IsNullOrWhiteSpace(action.ReleaseId) || string.IsNullOrWhiteSpace(action.RuleKey) || action.RuleVersion is null)
                return CannotTell(period, ActionCorrectionCodes.ActionUnresolved);
            read = await _release(action.ReleaseId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CORRECTED] the release in an Action's stamp could not be read ({Code}, {ExceptionType})",
                ActionCorrectionCodes.NotRead, ex.GetType().Name);
            return new ActionCorrection(ActionCorrectionState.NotRead, period, ActionCorrectionCodes.NotRead);
        }

        if (read.State == ReleaseContentState.Pending)
            return new ActionCorrection(ActionCorrectionState.NotRead, period, ActionCorrectionCodes.NotRead);

        var taskType = DueTaskTypeOf(read, action.RuleKey, action.RuleVersion.Value);

        // Abandoned plans nothing next, so it may have no Action; every other outcome that is asked about has one, or it cannot be told.
        var named = settled.SelectMany(s => new[] { s.MistakenOutcome, s.TrueOutcome }).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (taskType is null || !Outcomes.Any(o => IsType(taskType, o, action.TypeCode))
            || named.Any(o => o != IpRenewalDecisionKey.OutcomeAbandoned && string.IsNullOrWhiteSpace(TypeOf(taskType, o))))
        {
            return CannotTell(period, ActionCorrectionCodes.ActionUnresolved);
        }

        var last = settled.MaxBy(s => s.SettledOn)!.TrueOutcome!;
        if (IsType(taskType, last, action.TypeCode)
            || (damaged.Count == 0 && !settled.Any(s => IsType(taskType, s.MistakenOutcome!, action.TypeCode))))
            return new ActionCorrection(ActionCorrectionState.NotCorrected, period);
        return new ActionCorrection(ActionCorrectionState.Corrected, period,
            AnsweringTypeCode: last == IpRenewalDecisionKey.OutcomeAbandoned ? null : TypeOf(taskType, last));
    }

    /// <summary>The due Task type of a rule's cycle, in the release that holds the rule; null when that release does not say it.</summary>
    internal static CatalogTaskType? DueTaskTypeOf(ReleaseContentRead read, string ruleKey, int ruleVersion) =>
        read is { State: ReleaseContentState.Found, Content: { } content }
            ? content.Catalog.FindTaskType(content.Rules
                .FirstOrDefault(r => string.Equals(r.Document.RuleKey, ruleKey, StringComparison.Ordinal) && r.Document.Version == ruleVersion)
                ?.Document.Cycle?.DueTaskType)
            : null;

    internal static bool IsType(CatalogTaskType taskType, string outcome, string? typeCode) => string.Equals(TypeOf(taskType, outcome), typeCode, StringComparison.Ordinal);

    /// <summary>The Action type the Task type records for an outcome of IP's row, as <see cref="CompletionActionEnqueuer"/> resolves it for a period.</summary>
    internal static string? TypeOf(CatalogTaskType taskType, string outcome) => outcome switch
    {
        IpRenewalDecisionKey.OutcomePaid or IpRenewalDecisionKey.OutcomePaidOtherChannel => taskType.FindOutcome(ContentCompletionOutcome.Completed)?.CompletionActionCode,
        IpRenewalDecisionKey.OutcomeNotPayable => taskType.NotPayableActionCode,
        IpRenewalDecisionKey.OutcomeAbandoned => taskType.FindOutcome(ContentCompletionOutcome.Abandoned)?.CompletionActionCode,
        _ => null,
    };

    private static ActionCorrection CannotTell(int period, string code) => new(ActionCorrectionState.CannotTell, period, code);
}
