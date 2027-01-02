using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using CompletionCodes = Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalCompletionCodes;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

internal sealed partial class RenewalCheckReader
{
    // ── The Actions of a page ──

    /// <summary>What a page's Actions say, by right.</summary>
    /// <param name="Completions">The verified completion Actions of renewal periods.</param>
    /// <param name="ToRights">The Actions whose runs may be a renewal's: each is of a type that a renewal rule answers, a period's completion Action, or one a Task of the right names.</param>
    /// <param name="Failed">Those that have a run recorded as failed.</param>
    private sealed record PageActions(ILookup<Guid, RenewalCompletionAction> Completions, ILookup<Guid, Guid> ToRights, IReadOnlySet<Guid> Failed)
    {
        internal IReadOnlySet<Guid> ActionsWithFailedRun(Guid rightId) => ToRights[rightId].Where(Failed.Contains).ToHashSet();
    }

    /// <summary>
    /// The Actions about <paramref name="rightIds"/>: by either link, of a type that a renewal rule of <paramref name="release"/> answers; and the engine's own, which have a key and a rule
    /// and are no member of a plan. A filter only: what an Action is, its seal and its key say.
    /// </summary>
    private static FilterExpression ActionsOf(IReadOnlyCollection<Guid> rightIds, CompiledRuleIndex release)
    {
        object[] rights = [.. rightIds.Cast<object>()];
        var filter = new FilterExpression(LogicalOperator.Or);
        if (AnsweredTypes(release) is { Count: > 0 } types)
        {
            var answered = filter.AddFilter(LogicalOperator.And);
            answered.AddCondition(EngineEventRegardingLock.TypeCodeColumn, ConditionOperator.In, [.. types]);
            var about = answered.AddFilter(LogicalOperator.Or);
            about.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.In, rights);
            about.AddCondition(EngineEventRegardingLock.RightColumn, ConditionOperator.In, rights);
        }

        var own = filter.AddFilter(LogicalOperator.And);
        own.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.In, rights);
        own.AddCondition(EngineEventColumns.MemberKey, ConditionOperator.Null);
        own.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.NotNull);
        own.AddCondition(EngineEventColumns.RuleKey, ConditionOperator.NotNull);
        return filter;
    }

    /// <summary>Sorts what <see cref="ActionsOf(IReadOnlyCollection{Guid}, CompiledRuleIndex)"/> gave and asks which Actions have a failed run.</summary>
    private async Task<PageActions> PageActionsAsync(
        IReadOnlyCollection<Guid> rightIds, IReadOnlyList<Entity> stored, ILookup<Guid, Entity> events, CompiledRuleIndex release, RenewalTaskSealCheck seal, CancellationToken ct)
    {
        var types = AnsweredTypes(release);
        var completions = stored.Select(r => (Right: NamedRight(r), Row: seal.Ask(r).Verified)).Where(r => r.Row is not null)
            .Select(r => (r.Right, Action: CompletionOf(r.Row!, r.Right))).Where(a => a.Action is not null).ToLookup(a => a.Right, a => a.Action!);
        var toRights = stored.Where(r => r.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn) is { } type && types.Contains(type))
            .SelectMany(r => new[] { NamedRight(r), r.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn)?.Id ?? Guid.Empty }.Select(right => (Right: right, Action: r.Id)))
            .Concat(completions.SelectMany(g => g.Select(a => (Right: g.Key, Action: a.Id))))
            .Concat(events.SelectMany(g => g.Select(r => (Right: g.Key, Action: r.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id ?? Guid.Empty))))
            .Where(a => a.Action != Guid.Empty && rightIds.Contains(a.Right)).Distinct().ToLookup(a => a.Right, a => a.Action);
        return new PageActions(completions, toRights, await _runs.FindActionsWithFailedRunAsync([.. toRights.SelectMany(g => g)], ct).ConfigureAwait(false));
    }

    /// <summary>
    /// The completion Action of a renewal period that a verified row is; null when its key is no period's of its type and of <paramref name="rightId"/>, the right it names by the column
    /// its seal covers.
    /// </summary>
    private static RenewalCompletionAction? CompletionOf(VerifiedEngineRow row, Guid rightId) =>
        row is { TypeCode: { } type, IntentKey: { } key, MemberKey: null }
        && CorrectedCompletionActions.PeriodOf(new RecordedAction(row.EventId, rightId, type, key, null, null, null)) is { } period
            ? new RenewalCompletionAction(row.EventId, period, type, key, row.Stamp, row.Row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value)
            : null;

    /// <summary>The verified claims among <paramref name="rows"/>, by period; of several of one period the latest.</summary>
    private static Dictionary<int, IpRenewalCompletionIntake.PeriodClaim> ClaimsIn(IEnumerable<Entity> rows, RenewalTaskSealCheck seal, Guid rightId)
    {
        var claims = new Dictionary<int, IpRenewalCompletionIntake.PeriodClaim>();
        foreach (var row in rows.OrderByDescending(r => r.GetAttributeValue<DateTime?>(EngineRowSeal.CreatedOnColumn) ?? DateTime.MinValue).ThenBy(r => r.Id))
        {
            if (seal.Ask(row).Verified is { } own && RenewalTaskMember.ClaimPeriodOf(own.MemberKey) is { } period
                && IpRenewalCompletionIntake.ClaimIn(own, rightId) is { } claim)
                claims.TryAdd(period, claim);
        }

        return claims;
    }

    /// <summary>A run made the row from the Action it names: its key is that Action's, as a Task or as a period's claim.</summary>
    private static bool MadeByARun(VerifiedEngineRow row) => row.SourceActionId is { } action && action != Guid.Empty
        && (EngineTaskRow.CreatingVersionOf(row, action) is not null || EngineTaskRow.CreatingVersionOf(row, action, IntentKind.RaiseRenewal) is not null);

    // ── What an ended period does not have ──

    /// <summary>
    /// What is stored of the right's ended periods where a claim, a completion Action, a recorded outcome or a run is not there (task 405l), and the answers to
    /// <paramref name="asked"/>. A right with all of them and nothing asked costs no read.
    /// </summary>
    /// <remarks>
    /// <para><b>One implementation.</b> Whether a person's Decision Record belongs to an abandonment is <see cref="IpRenewalRowReader.ReadWithRecordAsync"/>'s answer. Whether a period was raised is <see cref="IpRenewalCompletionIntake"/>'s answer, whether its outcome is stated as a mistake is
    /// <see cref="RenewalMistakeStatements"/>', and which Action an outcome records is <see cref="CorrectedCompletionActions"/>'. An abandonment under the client's standing instruction
    /// records no Action: its do-not-pay Task is the record.</para>
    /// <para><b>Limits.</b> A completion Action whose source Action was deleted is not verified by its seal: it counts as the period's Action, and is not asked for a run or beside an open
    /// row. The keys are those of a period without a mark (task 405ah).</para>
    /// </remarks>
    /// <param name="right">The right, as <see cref="ReadRightsAsync"/> gave it.</param>
    /// <param name="runs">Its runs, when they were read.</param>
    /// <param name="asked">What would be said of periods that only a read settles.</param>
    /// <param name="seal">The tick's seal check.</param>
    /// <param name="ct">The caller's cancellation, which is thrown. Every other fault is an answer with a code.</param>
    internal async Task<RenewalCheckCompletions> ReadCompletionsAsync(
        RenewalCheckRight right, RenewalCheckRuns? runs, RenewalPeriodQuestions asked, RenewalTaskSealCheck seal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(right);
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(seal);
        if (!right.IsJudged)
            return new RenewalCheckCompletions();
        try
        {
            // The right's period rows, read once when something asks for them.
            List<Entity>? read = null;
            async Task<List<Entity>> PeriodRowsAsync() => read
                ??= await IpRenewalCompletionIntake.ReadPeriodRowsAsync(_dataverse, right.RightId, [.. RenewalTaskSealCheck.Columns], ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException(CompletionCodes.TooManyRows);

            var neverRaised = await NeverRaisedAsync(right, asked.AbandonedWithoutRecord, PeriodRowsAsync).ConfigureAwait(false);
            return new RenewalCheckCompletions
            {
                NeverRaised = neverRaised,
                WithPersonsRecord = await WithPersonsRecordAsync(right, asked.AbandonedWithoutRecord.Where(p => !neverRaised.Contains(p)).ToHashSet(), ct).ConfigureAwait(false),
                NeedsZone = await NeedsZoneAsync(right, asked.RuleNotRunning, ct).ConfigureAwait(false),
                WithoutClaim = await WithoutClaimAsync(right, PeriodRowsAsync, seal, ct).ConfigureAwait(false),
                WithoutAction = await WithoutActionAsync(right, seal, ct).ConfigureAwait(false),
                BesideAnOpenRow = await BesideAnOpenRowAsync(right, ct).ConfigureAwait(false),
                WithoutRun = await WithoutRunAsync(right, runs, ct).ConfigureAwait(false),
            };
        }
        catch (Exception ex) when (!IsCancelled(ex, ct))
        {
            _logger.LogWarning(RenewalCheckEvents.NotRead, "[RENEWAL-CHECK] What is stored of the ended periods of right {RightId} could not be read ({Code}, {ExceptionType}).",
                right.RightId, RenewalReadCodes.CompletionsUnavailable, ex.GetType().Name);
            return new RenewalCheckCompletions { Code = RenewalReadCodes.CompletionsUnavailable };
        }
    }

    /// <summary>The periods of <paramref name="periods"/> that the engine never raised (<see cref="IpRenewalCompletionIntake.WasNeverRaised"/>).</summary>
    private static async Task<IReadOnlySet<int>> NeverRaisedAsync(RenewalCheckRight right, IReadOnlyCollection<int> periods, Func<Task<List<Entity>>> periodRows)
    {
        // A row that names its rule was raised by it, which costs no read.
        var unnamed = right.OwnRows.Where(r => r.RuleKey is null && periods.Contains(r.Period)).Select(r => r.Period).ToList();
        if (unnamed.Count == 0)
            return new HashSet<int>();

        var rows = await periodRows().ConfigureAwait(false);
        return unnamed.Where(p => IpRenewalCompletionIntake.WasNeverRaised(rows, p, hasRuleKey: false)).ToHashSet();
    }

    /// <summary>
    /// The periods of <paramref name="rows"/>, whose rule the running release does not hold, that need an office zone: the rule names a calendar in the release that the period's
    /// verified claim is stamped with. Not one with no such claim, or whose release does not hold the rule.
    /// </summary>
    private async Task<IReadOnlySet<int>> NeedsZoneAsync(RenewalCheckRight right, IReadOnlyList<IpRenewalPeriodRow> rows, CancellationToken ct)
    {
        var found = new HashSet<int>();
        foreach (var row in rows)
        {
            if (!right.Claims.TryGetValue(row.Period, out var claim))
                continue;
            var release = await ReleaseAsync(claim.Stamp.ReleaseId, ct).ConfigureAwait(false);
            if (release.Content?.Rules.FirstOrDefault(r => IsRuleOf(r, row)) is { } rule && RenewalInputsReader.NamesACalendar(rule))
                found.Add(row.Period);
        }

        return found;
    }

    /// <summary>The rule is the one the row says it was raised by, in that version.</summary>
    internal static bool IsRuleOf(CompiledRule rule, IpRenewalPeriodRow row) =>
        rule.Document.RuleKey == row.RuleKey && IpRenewalPeriodRules.RuleVersionText(rule.Document.Version) == row.RuleVersion;

    /// <summary>
    /// The ended periods that the engine raised, or may have raised, and that have no verified claim. Not one after which another period stands; not a paid or not payable one of a series
    /// that is complete; not one whose completion Action was kept.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, string?>> WithoutClaimAsync(
        RenewalCheckRight right, Func<Task<List<Entity>>> periodRows, RenewalTaskSealCheck seal, CancellationToken ct)
    {
        var found = new Dictionary<int, string?>();
        var asked = right.EndedPeriods.Where(r => !right.Claims.ContainsKey(r.Period) && !right.StandsAfter(r.Period)
            && (!right.SeriesIsComplete || RenewalCheckRight.EndOf(r) is not (RenewalPeriodEnd.Paid or RenewalPeriodEnd.NotPayable))).ToList();
        if (asked.Count == 0)
            return found;

        var rows = await periodRows().ConfigureAwait(false);
        var claims = ClaimsIn(rows, seal, right.RightId);
        foreach (var row in asked.Where(r => !claims.ContainsKey(r.Period)))
        {
            var (ends, kept) = await IpRenewalCompletionIntake.DeletedProblemAsync(_dataverse, rows, right.RightId, row.Period, settlesMistake: false, _logger, ct).ConfigureAwait(false);
            if (ends is not null)
                found[row.Period] = ends.Code == CompletionCodes.DeletedByPerson ? RenewalCompletionReasons.DeletedByPerson : throw new InvalidOperationException(ends.Code);
            else if (kept.Count == 0 && !IpRenewalCompletionIntake.WasNeverRaised(rows, row.Period, row.RuleKey is not null))
                found[row.Period] = rows.Exists(r => RenewalTaskMember.ClaimPeriodOf(r.GetAttributeValue<string>(EngineEventColumns.MemberKey)) == row.Period) ? RenewalCompletionReasons.ClaimNotVerified : null;
        }

        return found;
    }

    /// <summary>The ended periods with a verified claim whose outcome records an Action that is not there, and that nobody states as closed by mistake.</summary>
    private async Task<IReadOnlyDictionary<int, string?>> WithoutActionAsync(RenewalCheckRight right, RenewalTaskSealCheck seal, CancellationToken ct)
    {
        var asked = new List<(IpRenewalPeriodRow Row, IpRenewalCompletionIntake.PeriodClaim Claim, string? Type, string? Key)>();
        foreach (var row in right.EndedPeriods)
        {
            var outcome = RenewalCheckRight.EndOf(row) switch
            {
                RenewalPeriodEnd.Paid => IpRenewalDecisionKey.OutcomePaid,
                RenewalPeriodEnd.NotPayable => IpRenewalDecisionKey.OutcomeNotPayable,
                RenewalPeriodEnd.Abandoned => IpRenewalDecisionKey.OutcomeAbandoned,
                _ => null,
            };
            if (outcome is null || !right.Claims.TryGetValue(row.Period, out var claim))
                continue;
            var taskType = await DueTaskTypeAsync(claim.Stamp, claim.Version, ct).ConfigureAwait(false);
            var type = taskType is null ? null : CorrectedCompletionActions.TypeOf(taskType, outcome);
            // Abandoned plans nothing next, so a Task type may have no Action for it.
            if (taskType is not null && string.IsNullOrWhiteSpace(type) && outcome == IpRenewalDecisionKey.OutcomeAbandoned)
                continue;
            var key = string.IsNullOrWhiteSpace(type) ? null : CompletionActionKey.For(right.RightId, type, row.Period);
            if (key is null || right.Completions.All(a => !string.Equals(a.Key, key, StringComparison.Ordinal)))
                asked.Add((row, claim, type, key));
        }

        var holders = await HoldersAsync([.. asked.Select(a => a.Key).OfType<string>()], ct).ConfigureAwait(false);
        var found = new Dictionary<int, string?>();
        foreach (var (row, claim, type, key) in asked)
        {
            var held = key is null ? [] : holders[key].ToList();
            if (held.Exists(h => NamedRight(h) == right.RightId && seal.Ask(h).Verified is not null) || (held.Count > 0 && await IsKeptAsync(right.RightId, row.Period, type!, ct).ConfigureAwait(false)))
                continue;
            switch (await _mistakes.OfPeriodAsync(right.RightId, row.Period, ct).ConfigureAwait(false))
            {
                case RenewalMistake.NotStated:
                    break;
                case RenewalMistake.Stated:
                    continue;
                default:
                    throw new InvalidOperationException(CompletionCodes.MistakeUnavailable);
            }

            found[row.Period] = right.StandsAfter(row.Period) ? RenewalCompletionReasons.LaterPeriodStands
                : key is null ? RenewalCompletionReasons.ActionUnresolved
                : held.Count > 0 ? RenewalCompletionReasons.ActionNotVerified
                : await IsDeletedAsync(new ActionDeletionOutcome(key, claim.SourceAction, RunId: null), ct).ConfigureAwait(false) ? RenewalCompletionReasons.DeletedByPerson
                : null;
        }

        return found;
    }

    /// <summary>The completion Actions that say an open period of an active right is paid or not payable. One that says it is abandoned is not among them.</summary>
    private async Task<IReadOnlyList<(RenewalCompletionAction Action, string? Reason)>> BesideAnOpenRowAsync(RenewalCheckRight right, CancellationToken ct)
    {
        var found = new List<(RenewalCompletionAction, string?)>();
        if (right.Closed)
            return found;
        var open = right.OwnRows.Where(r => RenewalCheckRight.EndOf(r) == RenewalPeriodEnd.None && !right.IsInAnEndedBlock(r.Period)).Select(r => r.Period).ToHashSet();
        foreach (var action in right.Completions.Where(a => open.Contains(a.Period)).OrderBy(a => a.Period).ThenBy(a => a.Id))
        {
            var taskType = int.TryParse(action.Stamp.RuleVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version)
                ? await DueTaskTypeAsync(action.Stamp, version, ct).ConfigureAwait(false)
                : null;
            if (taskType is null)
                found.Add((action, RenewalCompletionReasons.ActionUnresolved));
            else if (CorrectedCompletionActions.IsType(taskType, IpRenewalDecisionKey.OutcomePaid, action.TypeCode) || CorrectedCompletionActions.IsType(taskType, IpRenewalDecisionKey.OutcomeNotPayable, action.TypeCode))
                found.Add((action, null));
        }

        return found;
    }

    /// <summary>The completion Actions of an active right of which no trusted evaluation is stored, whatever became of it. A verified row a run made from the Action proves one.</summary>
    private async Task<IReadOnlyList<RenewalCompletionAction>> WithoutRunAsync(RenewalCheckRight right, RenewalCheckRuns? runs, CancellationToken ct)
    {
        var found = new List<RenewalCompletionAction>();
        if (right.Closed)
            return found;
        foreach (var action in right.Completions.Where(a => !right.ActionsWithRows.Contains(a.Id) && runs?.Known.Any(r => r.ActionId == a.Id) != true).OrderBy(a => a.Period).ThenBy(a => a.Id))
        {
            if (!(await RunsOfAsync(action.Id, ct).ConfigureAwait(false)).Any(r =>
                    IsEvaluation(r.RowId, r.Run) && r.Run.State!.ActionEventId == action.Id && r.Run.State.RightId == right.RightId))
                found.Add(action);
        }

        return found;
    }

    /// <summary>The due Task type of a rule in the release it is stamped with; null when that release does not say it.</summary>
    private async Task<CatalogTaskType?> DueTaskTypeAsync(EngineEventStamp stamp, int version, CancellationToken ct) =>
        CorrectedCompletionActions.DueTaskTypeOf(await ReleaseAsync(stamp.ReleaseId, ct).ConfigureAwait(false), stamp.RuleKey, version);

    /// <summary>A release as it was read, once for the life of this reader. One that cannot be read now is thrown.</summary>
    private async Task<ReleaseContentRead> ReleaseAsync(string releaseId, CancellationToken ct)
    {
        if (!_releasesRead.TryGetValue(releaseId, out var read))
        {
            read = await _releases(releaseId, ct).ConfigureAwait(false);
            if (read.State == ReleaseContentState.Pending)
                throw new InvalidOperationException(RenewalPeriodCodes.ReleaseUnavailable);
            _releasesRead[releaseId] = read;
        }

        return read;
    }

    /// <summary>The event rows that hold <paramref name="keys"/>, whoever made them and whatever right they name.</summary>
    private async Task<ILookup<string, Entity>> HoldersAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.In, [.. keys.Cast<object>()]);
        var rows = keys.Count == 0 ? [] : await ReadEventsAsync(filter, ct).ConfigureAwait(false);
        return rows.ToLookup(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) ?? string.Empty, StringComparer.Ordinal);
    }

    /// <summary>The period's completion Action of this type is one that was kept when its source Action was deleted.</summary>
    private async Task<bool> IsKeptAsync(Guid rightId, int period, string type, CancellationToken ct)
    {
        var (kept, unclear) = await IpRenewalCompletionIntake.KeptAsync(_dataverse, rightId, period, _logger, ct).ConfigureAwait(false);
        return unclear is null ? kept.Any(k => string.Equals(k.TypeCode, type, StringComparison.Ordinal)) : throw new InvalidOperationException(unclear.Code);
    }

    private async Task<bool> IsDeletedAsync(ActionDeletionOutcome outcome, CancellationToken ct) =>
        (await RunRecorder.ReadDeletedOutcomeAsync(_dataverse, outcome, ct).ConfigureAwait(false)).State switch
        {
            ActionDeletedState.Found => true,
            ActionDeletedState.NotFound => false,
            _ => throw new InvalidOperationException(CompletionCodes.DeletedUnreadable),
        };
}
