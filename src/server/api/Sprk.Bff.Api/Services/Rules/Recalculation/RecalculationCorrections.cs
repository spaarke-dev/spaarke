using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>An Action a change set leaves out because it could not be told whether it was corrected (task 405ad). An id and a code only.</summary>
/// <param name="ActionId">The Action. Never one that is held as secure: those are counted as waiting only.</param>
/// <param name="Code">Why (<see cref="ActionCorrectionCodes"/>).</param>
internal sealed record OmittedAction(Guid ActionId, string Code)
{
    internal const int CodeMaxLength = 100;

    internal string? Problem() =>
        ActionId == Guid.Empty || string.IsNullOrWhiteSpace(Code) || Code.Length > CodeMaxLength ? "an omitted Action has its id and a code" : null;
}

/// <summary>An Action the job could not evaluate, for good.</summary>
/// <param name="ActionId">The Action.</param>
/// <param name="Code">Why (<see cref="ActionEvaluationCodes.Final"/>).</param>
internal sealed record UnevaluatedAction(Guid ActionId, string Code);

/// <summary>
/// How many Actions the engine recorded a change set does not calculate, for one reason (task 405ad). Either it cannot be told which right they are about: that
/// does not end by itself, and somebody has to look. Or their right is known and their source Action was deleted
/// (<see cref="RecalculationCodes.SourceActionDeleted"/>): nobody has to look, and the dates of their Tasks stay. No error of the run, never waiting, and never "nothing to change". A count and a code only: no reader of the change
/// set has been asked whether he can read the Action.
/// </summary>
/// <param name="Code">One of <see cref="Codes"/>, or <see cref="RecalculationCodes.SourceActionDeleted"/>.</param>
/// <param name="Count">How many, at least one.</param>
internal sealed record NotCalculatedActions(string Code, int Count)
{
    /// <summary>The four reasons why the right cannot be told, each with what a person reads before the number.</summary>
    private static IReadOnlyDictionary<string, string> Reasons => EvaluateActionJobHandler.RightNotToldReasons;

    internal static IReadOnlyCollection<string> Codes => [.. Reasons.Keys];

    internal string? Problem() =>
        Code is null || (Code != RecalculationCodes.SourceActionDeleted && !Reasons.ContainsKey(Code)) || Count < 1 ? "the Actions that are not calculated are counted by one of the known reasons" : null;

    /// <summary>What a person reads beside a change set, and beside its result, for <paramref name="counts"/>; null when there are none.</summary>
    internal static string? TextOf(IReadOnlyList<NotCalculatedActions> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        static string Number(NotCalculatedActions count) => count.Count.ToString(CultureInfo.InvariantCulture);
        var texts = new List<string>();
        var cannotTell = counts.Where(c => c.Code != RecalculationCodes.SourceActionDeleted).ToList();
        if (cannotTell.Count > 0)
        {
            texts.Add("Some Actions were not calculated, because it could not be checked which right they are about. Somebody has to look at them. "
                      + string.Join("; ", cannotTell.Select(c => $"{Reasons[c.Code]}: {Number(c)}")) + ".");
        }

        texts.AddRange(counts.Where(c => c.Code == RecalculationCodes.SourceActionDeleted)
            .Select(c => $"Actions not calculated, because the Action they came from was deleted: {Number(c)}. The dates of their Tasks stay as they are."));
        return texts.Count == 0 ? null : string.Join(" ", texts);
    }
}

/// <summary>A corrected completion Action of a renewal period.</summary>
/// <param name="ActionId">The Action.</param>
/// <param name="Period">The renewal period it completed; its plan's renewal Tasks are of a later one.</param>
/// <param name="AnsweringActionId">The Action whose plan answers for those Tasks; null when none does, or it is not recorded yet.</param>
internal sealed record CorrectedSource(Guid ActionId, int Period, Guid? AnsweringActionId);

/// <summary>Renewal periods nothing is said about.</summary>
/// <param name="RightId">The right.</param>
/// <param name="Period">The period; null: every renewal period of the right, because a record does not say which one it is about.</param>
internal readonly record struct LeftOutPeriod(Guid RightId, int? Period);

/// <summary>
/// spaarke-rules-engine-r1 task 405ad (rule 22a): which of the Actions a recalculation is about were corrected, which Action answers for each instead, and which
/// Actions are left out because it cannot be told. <see cref="CorrectedCompletionActions"/> decides; this reads the Actions and groups its answers.
/// </summary>
/// <remarks>
/// <para><b>A read that faults</b> has no value here: <see cref="ReadAsync"/> answers null, or throws. The caller tries again and stores nothing.</para>
/// <para><b>Both Actions of a period.</b> When it cannot be told for one Action of a right's period, every Action asked about of that period is left out, and so is
/// the period that follows, whichever Action's plan names it.</para>
/// <para><b>A record without a period.</b> One that is not trusted and does not say its period stops every renewal period of its right, also when none of the Actions
/// asked about is a completion Action (<see cref="WithoutRightsAsync"/>, asked by the calculation itself: only it knows what is planned for a right).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="CorrectedCompletionActions"/> judges Actions a reader has already read. Extension:
/// it reads no Action and knows no change set. Cost of doing nothing: the job, the apply and the rollback would each read and group the Actions their own way.</para>
/// </remarks>
internal sealed record RecalculationCorrections(
    IReadOnlyList<CorrectedSource> Corrected, IReadOnlyList<OmittedAction> Omitted, IReadOnlyList<LeftOutPeriod> LeftOut)
{
    private const int PageSize = 200;

    internal static readonly RecalculationCorrections None = new([], [], []);

    /// <summary>The Actions of <paramref name="actions"/> to evaluate, in id order: without those left out and those corrected, with the ones that answer.</summary>
    internal IReadOnlyList<Guid> ToEvaluate(IReadOnlyList<Guid> actions) =>
        actions.Except(Omitted.Select(o => o.ActionId)).Except(Corrected.Select(c => c.ActionId))
            .Concat(Corrected.Select(c => c.AnsweringActionId).OfType<Guid>()).Distinct().Order().ToList();

    /// <summary>Whether nothing is said about the Task of <paramref name="memberKey"/> of <paramref name="rightId"/>.</summary>
    internal bool LeavesOut(Guid rightId, string memberKey) =>
        LeftOut.Count > 0 && RenewalTaskMember.AnyPeriodOf(memberKey) is { } period
        && LeftOut.Any(l => l.RightId == rightId && (l.Period is null || l.Period == period));

    /// <summary>
    /// These corrections, and with them each right of <paramref name="planned"/> (the Actions that are calculated and have to do with a renewal period, and their right)
    /// that has a record that is not trusted and does not say its period: every renewal period of the right is left out, and the Actions are named. What cannot be
    /// read now is <see cref="RenewalGuardUnavailableException"/>.
    /// </summary>
    internal async Task<RecalculationCorrections> WithoutRightsAsync(
        CorrectedCompletionActions corrected, IReadOnlyList<(Guid ActionId, Guid RightId)> planned, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(corrected);
        var asked = planned.Where(p => !LeftOut.Any(l => l.RightId == p.RightId && l.Period is null)).ToList();
        if (asked.Count == 0)
            return this;
        var stopped = await corrected.RightsWithoutAPeriodAsync(asked.Select(p => p.RightId), ct).ConfigureAwait(false);
        return stopped.Count == 0 ? this : this with
        {
            Omitted = [.. Omitted, .. asked.Where(p => stopped.Contains(p.RightId)).Select(p => new OmittedAction(p.ActionId, ActionCorrectionCodes.RecordNotTrusted))],
            LeftOut = [.. LeftOut, .. stopped.Select(r => new LeftOutPeriod(r, null))],
        };
    }

    /// <summary>What <paramref name="actions"/> are; null when a read faulted, so that another try can answer.</summary>
    internal static async Task<RecalculationCorrections?> ReadAsync(
        IGenericEntityService dataverse, Func<CorrectedCompletionActions> corrected, IReadOnlyList<Guid> actions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(corrected);
        var recorded = await RecordedAsync(dataverse, actions, notVerified: null, ct).ConfigureAwait(false);
        if (recorded.Count == 0)
            return None;

        var judge = corrected();
        var answers = await judge.JudgeAsync(recorded, ct).ConfigureAwait(false);
        if (answers.Values.Any(a => a.State == ActionCorrectionState.NotRead))
            return null;

        var sources = new List<CorrectedSource>();
        var omitted = new List<OmittedAction>();
        var leftOut = new List<LeftOutPeriod>();
        foreach (var ofPeriod in recorded.GroupBy(r => (r.RightId, Period: answers[r.EventId].Period!.Value)))
        {
            var pairs = new List<CorrectedSource>();
            var codes = new Dictionary<Guid, string>();
            foreach (var action in ofPeriod)
            {
                var answer = answers[action.EventId];
                if (answer.State == ActionCorrectionState.CannotTell)
                    codes[action.EventId] = answer.Code!;
                if (answer.State != ActionCorrectionState.Corrected)
                    continue;

                var answering = await judge.AnsweringAsync(action, answer, ct).ConfigureAwait(false);
                if (answering.Code is { } unusable)
                    codes[action.EventId] = unusable;
                else
                    pairs.Add(new CorrectedSource(action.EventId, ofPeriod.Key.Period, answering.ActionId));
            }

            if (codes.Count == 0)
            {
                sources.AddRange(pairs);
                continue;
            }

            omitted.AddRange(ofPeriod.Select(a => new OmittedAction(a.EventId, codes.GetValueOrDefault(a.EventId) ?? codes.Values.Order(StringComparer.Ordinal).First())));
            leftOut.Add(new LeftOutPeriod(ofPeriod.Key.RightId, ofPeriod.Any(a => answers[a.EventId].EveryPeriod) ? null : ofPeriod.Key.Period + 1));
        }

        return new RecalculationCorrections(sources, omitted, leftOut);
    }

    /// <summary>
    /// Those of <paramref name="actions"/> that are verified completion Actions of a renewal period, as they are now. A read that faults throws. Into
    /// <paramref name="notVerified"/> go the ids of the rows that are there, say that they are the engine's and are not verified; a person's Action is neither.
    /// </summary>
    internal static async Task<IReadOnlyList<RecordedAction>> RecordedAsync(
        IGenericEntityService dataverse, IReadOnlyList<Guid> actions, ICollection<Guid>? notVerified, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(actions);
        if (actions.Count == 0)
            return [];

        var app = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var recorded = new List<RecordedAction>();
        foreach (var page in actions.Distinct().Order().Chunk(PageSize))
        {
            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EngineRowSeal.ReadColumns), TopCount = PageSize };
            query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.In, page.Cast<object>().ToArray());
            foreach (var row in (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities)
            {
                var verified = EngineRowSeal.Verify(row, app).Verified;
                if (verified is null && EvaluateActionJobHandler.ClaimsEngine(row))
                    notVerified?.Add(row.Id);
                if (verified is not { RightId: { } right } own)
                    continue;
                var action = new RecordedAction(own.EventId, right, own.TypeCode, own.IntentKey, own.RuleKey,
                    int.TryParse(own.RuleVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null, own.ReleaseId);
                if (CorrectedCompletionActions.PeriodOf(action) is not null)
                    recorded.Add(action);
            }
        }

        return recorded;
    }
}

/// <summary>
/// spaarke-rules-engine-r1 task 405ad: whether a renewal date is still the business of the Action it was planned by, asked again just before the date is written:
/// the Task's source Action, its last trusted settlement and the Action that answers, as they are now.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11). Existing: <see cref="RenewalRightGuard"/> proves one Action, the one its request names. Extension: it knows
/// no settlement and no second Action. Cost of doing nothing: a date is written for an outcome that was changed between the calculation and the write.</remarks>
internal sealed class AnsweringPair(IGenericEntityService dataverse, CorrectedCompletionActions corrected)
{
    private readonly IGenericEntityService _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
    private readonly CorrectedCompletionActions _corrected = corrected ?? throw new ArgumentNullException(nameof(corrected));

    /// <summary>
    /// Why no date planned by <paramref name="answeringActionId"/> (null: by <paramref name="sourceActionId"/> itself) is written on a renewal Task that
    /// <paramref name="sourceActionId"/> made; null when it may be. A source Action whose row is there and is not verified refuses it, whoever planned the date; so does
    /// a record of the right that is not trusted and does not say its period, whatever the source Action is. What cannot be read now is <see cref="RenewalGuardUnavailableException"/>.
    /// </summary>
    internal async Task<string?> RefusalOfAsync(Guid sourceActionId, Guid? answeringActionId, Guid rightId, CancellationToken ct)
    {
        try
        {
            var changed = answeringActionId is null ? null : RecalculationCodes.AnsweringActionChanged;
            var notVerified = new List<Guid>();
            var source = (await RecalculationCorrections.RecordedAsync(_dataverse, [sourceActionId], notVerified, ct).ConfigureAwait(false)).FirstOrDefault();
            if (notVerified.Count > 0)
                return ActionCorrectionCodes.SourceNotVerified;
            if (source is null || source.RightId != rightId)
            {
                // No completion Action of a period of this right, so none answers for it. A record of the right that does not say its period stops its dates too.
                return changed ?? ((await _corrected.RightsWithoutAPeriodAsync([rightId], ct).ConfigureAwait(false)).Count > 0 ? ActionCorrectionCodes.RecordNotTrusted : null);
            }

            var answer = (await _corrected.JudgeAsync([source], ct).ConfigureAwait(false))[source.EventId];
            switch (answer.State)
            {
                case ActionCorrectionState.NotCorrected:
                    return changed;
                case ActionCorrectionState.Corrected when answeringActionId is not null:
                    var now = await _corrected.AnsweringAsync(source, answer, ct).ConfigureAwait(false);
                    return now.ActionId == answeringActionId ? null : now.Code ?? RecalculationCodes.AnsweringActionChanged;
                case ActionCorrectionState.Corrected:
                    return RecalculationCodes.AnsweringActionChanged;
                case ActionCorrectionState.CannotTell:
                    return answer.Code;
                default:
                    throw new RenewalGuardUnavailableException(ActionCorrectionCodes.NotRead);
            }
        }
        catch (Exception ex) when (ex is not RenewalGuardUnavailableException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            throw new RenewalGuardUnavailableException(ActionCorrectionCodes.NotRead);
        }
    }
}
