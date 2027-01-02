using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Data;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405l: reads what <see cref="RenewalComparison"/> compares, for a page of rights, as the application. It compares, records and
/// starts nothing, and writes nothing.
/// </summary>
/// <remarks>
/// <para><b>Four calls.</b> <see cref="ReadPageAsync"/> gives the next ids. <see cref="ReadRightsAsync"/> gives each of them either everything the comparison needs but
/// the runs, or "could not check" with a code of <see cref="RenewalReadCodes"/>. <see cref="ReadRunsAsync"/> reads the runs of one right, for a right that differs, has a
/// Task that is not verified or an Action with a failed run; the caller decides when. <see cref="ReadCompletionsAsync"/> reads what is stored of ended periods where something is not
/// there.</para>
/// <para><b>Whole or not at all.</b> A read that faults, that gives no answer or that is not complete is "could not check", never "nothing there". The Tasks of a page come from
/// one query, its Actions from another and which of these have a failed run from a third, so a fault of one is said of every right of the page; everything else is a right's own.</para>
/// <para><b>Tasks.</b> Found by the engine right, a rule key and the member key of a renewal period, and never through the source Action. There is no filter on a row's
/// state or status: whether a Task is open is said by its status, and an inactive one is there like any other. A held item and a claim row are no Tasks.</para>
/// <para><b>The expected period</b> is the planner's (<see cref="RenewalInputsReader.PlanRightAsync"/>), over the release and the caller it is given: a job creates the
/// background caller, not this class.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RenewalInputsReader"/>, <see cref="IpRenewalRowReader"/> and
/// <see cref="RunRecorder"/>, which this asks; <c>RenewalPeriodTaskGuard</c>, which looks one member up before a create. (2) Extension: the guard answers one yes or no about a
/// plan's Task and needs that plan, and none of the others reads a page. (3) Cost of doing nothing: the comparison has no input.</para>
/// <para>Logs hold ids, counts and codes only (ADR-015). Registered in <c>RulesModule.RenewalCheck.cs</c>.</para>
/// </remarks>
internal sealed partial class RenewalCheckReader
{
    /// <summary>Event rows per page of a query.</summary>
    internal const int EventsPerPage = 500;

    /// <summary>The most rights one page holds: one condition of a query names them all.</summary>
    internal const int MaxRights = 200;

    private const string EventIdColumn = "sprk_eventid";
    private const string LifecycleFact = "asset.status.lifecycle";
    private const string ClosedLifecycle = "CLOSED";
    private const string OfficeFact = "asset.office.st3Code";
    private const string FilingTypeFact = "asset.filingType.code";
    private const string LastRecordedFact = "asset.renewal.lastRecordedPeriod";
    private const string ParentPaidFact = "asset.parent.lastPaidPeriod";

    private readonly IGenericEntityService _dataverse;
    private readonly RenewalInputsReader _inputs;
    private readonly RunRecorder _runs;
    private readonly RenewalAttemptSource _attempts;
    private readonly RenewalMistakeStatements _mistakes;
    private readonly IpReinstatementReader _reinstatements;
    private readonly Func<string, CancellationToken, Task<ReleaseContentRead>> _releases;

    /// <summary>The releases that were read, by id: a tick has a reader of its own, and most rows of a page name the same one.</summary>
    private readonly Dictionary<string, ReleaseContentRead> _releasesRead = new(StringComparer.Ordinal);
    private readonly ILogger<RenewalCheckReader> _logger;

    public RenewalCheckReader(
        IGenericEntityService dataverse, RenewalInputsReader inputs, RunRecorder runs, RenewalAttemptSource attempts, RenewalMistakeStatements mistakes, IpReinstatementReader reinstatements,
        ReleaseRulesReader releases, ILogger<RenewalCheckReader> logger)
        : this(dataverse, inputs, runs, attempts, mistakes, reinstatements, (releases ?? throw new ArgumentNullException(nameof(releases))).ReadReleaseContentAsync, logger)
    {
    }

    /// <summary>The same over the read of a release itself (tests).</summary>
    internal RenewalCheckReader(
        IGenericEntityService dataverse, RenewalInputsReader inputs, RunRecorder runs, RenewalAttemptSource attempts, RenewalMistakeStatements mistakes,
        IpReinstatementReader reinstatements, Func<string, CancellationToken, Task<ReleaseContentRead>> releases, ILogger<RenewalCheckReader> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _attempts = attempts ?? throw new ArgumentNullException(nameof(attempts));
        _mistakes = mistakes ?? throw new ArgumentNullException(nameof(mistakes));
        _reinstatements = reinstatements ?? throw new ArgumentNullException(nameof(reinstatements));
        _releases = releases ?? throw new ArgumentNullException(nameof(releases));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The ids of the next rights after <paramref name="after"/>, by id, active and inactive. Empty: the walk is done. A fault, or no answer, is thrown: it is neither.
    /// </summary>
    /// <param name="after">The last right of the page before; null for the first page.</param>
    /// <param name="pageSize">How many, at most <see cref="MaxRights"/>.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal async Task<IReadOnlyList<Guid>> ReadPageAsync(Guid? after, int pageSize, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaxRights);
        var query = new QueryExpression(IpRenewalPeriodWriter.RightTable) { ColumnSet = new ColumnSet(IpRenewalPeriodWriter.RightIdColumn), TopCount = pageSize };
        if (after is { } last)
            query.Criteria.AddCondition(IpRenewalPeriodWriter.RightIdColumn, ConditionOperator.GreaterThan, last);
        query.AddOrder(IpRenewalPeriodWriter.RightIdColumn, OrderType.Ascending);
        var answer = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The page of rights was not answered.");
        return [.. answer.Entities.Select(r => r.Id)];
    }

    /// <summary>
    /// The next open engine Tasks after <paramref name="after"/>, by row id, each with what its seal says. Whatever their type, right or due date: every row this application created for
    /// nobody that is open work and has a rule key or a member key. A docket candidate has neither. Empty: the walk is done. A fault, or no answer, is thrown.
    /// </summary>
    /// <param name="after">The last Task of the page before; null for the first page.</param>
    /// <param name="pageSize">How many.</param>
    /// <param name="identity">The tick's answer about this application's identity; only "not changed" is accepted.</param>
    /// <param name="seal">The tick's seal check.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal async Task<IReadOnlyList<RenewalOpenTask>> ReadOpenTasksAsync(
        Guid? after, int pageSize, RenewalIdentityAnswer identity, RenewalTaskSealCheck seal, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentNullException.ThrowIfNull(seal);
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet([.. RenewalTaskSealCheck.Columns]), TopCount = pageSize };
        query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, identity.Confirmed());
        query.Criteria.AddCondition(RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
        query.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null);
        query.Criteria.AddCondition(EventStateColumns.StatusCode, ConditionOperator.In, EventStatusCode.Draft, EventStatusCode.Open, EventStatusCode.OnHold, EventStatusCode.Reassigned);
        var stamped = new FilterExpression(LogicalOperator.Or);
        stamped.AddCondition(EngineEventColumns.RuleKey, ConditionOperator.NotNull);
        stamped.AddCondition(EngineEventColumns.MemberKey, ConditionOperator.NotNull);
        query.Criteria.AddFilter(stamped);
        if (after is { } last)
            query.Criteria.AddCondition(EventIdColumn, ConditionOperator.GreaterThan, last);
        query.AddOrder(EventIdColumn, OrderType.Ascending);
        var answer = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The page of Tasks was not answered.");
        return [.. answer.Entities.Select(r => new RenewalOpenTask(r.Id, seal.Ask(r).State))];
    }

    /// <summary>One answer for each of <paramref name="rightIds"/>, in their order. Only the caller's own cancellation, and a call that is wrong in itself, is thrown.</summary>
    /// <param name="rightIds">The rights of the page.</param>
    /// <param name="release">The running release, the same for the whole pass.</param>
    /// <param name="seal">The tick's seal check.</param>
    /// <param name="caller">The background run to read the facts as.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal async Task<IReadOnlyList<RenewalRightRead>> ReadRightsAsync(
        IReadOnlyCollection<Guid> rightIds, CompiledRuleIndex release, RenewalTaskSealCheck seal, FactCaller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(seal);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rightIds.Count, MaxRights);
        if (caller.Kind != FactCallerKind.BackgroundSystem)
            throw new ArgumentException("The check reads as a background run.", nameof(caller));
        if (rightIds.Count == 0)
            return [];

        ILookup<Guid, Entity> events;
        PageActions actions;
        var ofPage = RenewalReadCodes.TasksUnavailable;
        try
        {
            events = (await ReadEventsAsync(TasksOf(rightIds), ct).ConfigureAwait(false)).ToLookup(NamedRight);
            ofPage = RenewalReadCodes.ActionsUnavailable;
            var stored = await ReadEventsAsync(ActionsOf(rightIds, release), ct).ConfigureAwait(false);
            ofPage = RenewalReadCodes.RunsUnavailable;
            actions = await PageActionsAsync(rightIds, stored, events, release, seal, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCancelled(ex, ct))
        {
            _logger.LogWarning(RenewalCheckEvents.NotRead, "[RENEWAL-CHECK] The Tasks, Actions or runs of {Count} rights could not be read ({Code}, {ExceptionType}).",
                rightIds.Count, ofPage, ex.GetType().Name);
            return [.. rightIds.Select(id => new RenewalRightRead(id, ofPage, null))];
        }

        var slots = SlotsOf(release);
        var answers = new List<RenewalRightRead>(rightIds.Count);
        foreach (var right in rightIds)
        {
            var (code, read, fault, withoutFamily) = await ReadRightAsync(right, [.. events[right]], actions, release, slots, seal, caller, ct).ConfigureAwait(false);
            if (code is not null)
            {
                _logger.LogWarning(RenewalCheckEvents.NotRead, "[RENEWAL-CHECK] Right {RightId} could not be checked ({Code}, {ExceptionType}).", right, code, fault?.GetType().Name);
            }
            else if (read!.HasUnverifiedTask)
            {
                _logger.LogWarning(RenewalCheckEvents.UnverifiedTasks, "[RENEWAL-CHECK] Right {RightId} has Tasks whose seal is not verified: {Tasks}.",
                    right, string.Join(", ", read.Tasks.Where(t => t.IsUnverified).Select(t => $"{t.Row.Id:D}={t.Row.Seal}")));
            }

            answers.Add(new RenewalRightRead(right, code, read) { WithoutFamily = withoutFamily });
        }

        return answers;
    }

    private async Task<(string? Code, RenewalCheckRight? Right, Exception? Fault, RenewalRightWithoutFamily? WithoutFamily)> ReadRightAsync(
        Guid rightId, IReadOnlyList<Entity> events, PageActions actions, CompiledRuleIndex release, IReadOnlyDictionary<string, string> slots, RenewalTaskSealCheck seal, FactCaller caller,
        CancellationToken ct)
    {
        var stage = RenewalReadCodes.TasksUnavailable;
        try
        {
            var tasks = new List<RenewalCheckTask>();
            var held = new List<RenewalHeldItem>();
            var keysOfClosedItems = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in events.OrderBy(r => r.Id))
            {
                if (seal.Ask(row).State == RenewalSealState.NotAvailable && MemberOf(row.GetAttributeValue<string>(EngineEventColumns.MemberKey)) is not null)
                    return (RenewalReadCodes.SealUnavailable, null, null, null);
                if (TaskOf(row, seal, slots, named: null) is { } task)
                    tasks.Add(task);
                else if (HeldItemOf(row, seal, slots) is { } item)
                    held.Add(item);
                else if (seal.Ask(row).Verified is { IntentKey: { } key, TypeCode: null or "" } && StateOf(row).State != RenewalTaskState.Open)
                    keysOfClosedItems.Add(key);
            }

            // The rows before the facts, so that a row written in between shows as a difference and is not missed.
            stage = RenewalReadCodes.RowsUnavailable;
            var rows = await IpRenewalRowReader.ReadForCheckAsync(_dataverse, rightId, ct).ConfigureAwait(false);

            stage = RenewalReadCodes.FactsUnavailable;
            var plan = await _inputs.PlanRightAsync(rightId, rows.Own, release, caller, ct).ConfigureAwait(false);
            if (plan.State == RenewalRightPlanState.FamilyNotFound)
                return (RenewalReadCodes.FamilyNotFound, null, null, await WithoutFamilyAsync(rightId, events, tasks, held, rows, actions, seal, ct).ConfigureAwait(false));
            if (CodeOf(plan.State) is { } notAsked)
                return (notAsked, null, null, null);

            stage = RenewalReadCodes.AttemptsUnavailable;
            var planned = new List<RenewalCheckSlot>();
            foreach (var slot in plan.Slots)
            {
                planned.Add(new RenewalCheckSlot(slot, slot.Expected.Slot is { } name
                    ? await _attempts.ReadAsync(rightId, name, ct).ConfigureAwait(false)
                    : new Dictionary<int, RenewalAttempt>()));
            }

            var facts = plan.Facts!;
            rows = IpRenewalRowReader.WithKept(rows, RenewalInputsRead.SkippedThroughPeriodIn(facts), plan.AskedWith!.CalendarKnownAt);
            var unavailable = RenewalInputsRead.UnavailableIn(facts);
            var verified = events.Select(r => seal.Ask(r).Verified).OfType<VerifiedEngineRow>().ToList(); // each names this right, by the column its seal covers
            return (null, new RenewalCheckRight
            {
                RightId = rightId,
                Closed = facts.TryGet(LifecycleFact, out var lifecycle) && string.Equals(lifecycle.Text, ClosedLifecycle, StringComparison.Ordinal),
                FamilyIsUnknown = !plan.FamilyIsKnown,
                Slots = planned,
                OfAbandoned = plan.OfAbandoned,
                AskedWith = plan.AskedWith,
                Tasks = tasks,
                HeldItems = held,
                KeysOfClosedItems = keysOfClosedItems,
                Rows = StatesOf(rows),
                PeriodRows = rows.AtPeriods,
                Claims = ClaimsIn(events, seal, rightId),
                Completions = [.. actions.Completions[rightId]],
                ActionsWithRows = verified.Where(MadeByARun).Select(r => r.SourceActionId!.Value).ToHashSet(),
                ActionsWithFailedRun = actions.ActionsWithFailedRun(rightId),
                DesignItemRowsNotCompared = rows.OfDesignItems,
                HistoryUnreadable = unavailable.Contains("renewal", StringComparer.Ordinal),
                ParentHistoryUnreadable = unavailable.Contains("parent.lastPaidPeriod", StringComparer.Ordinal),
                LastRecordedPeriod = facts.TryGet(LastRecordedFact, out var recorded) ? (int?)recorded.Integer : null,
                ParentLastPaidPeriod = facts.TryGet(ParentPaidFact, out var parentPaid) ? (int?)parentPaid.Integer : null,
                SkippedThroughPeriod = RenewalInputsRead.SkippedThroughPeriodIn(facts),
                OfficeCode = facts.TryGet(OfficeFact, out var office) ? office.Text : null,
                FilingTypeCode = facts.TryGet(FilingTypeFact, out var filingType) ? filingType.Text : null,
            }, null, null);
        }
        catch (Exception ex) when (!IsCancelled(ex, ct))
        {
            return (stage, null, ex, null);
        }
    }

    /// <summary>What there is of a right whose family's row is not found. Its lifecycle and its own renewal scope are read here, because there are no facts that say them; a fault is thrown.</summary>
    private async Task<RenewalRightWithoutFamily> WithoutFamilyAsync(
        Guid rightId, IReadOnlyList<Entity> events, IReadOnlyList<RenewalCheckTask> tasks, IReadOnlyList<RenewalHeldItem> held, IpRenewalRightRows rows, PageActions actions,
        RenewalTaskSealCheck seal, CancellationToken ct)
    {
        var row = await _dataverse.RetrieveAsync(IpRenewalPeriodWriter.RightTable, rightId, [IpStatusRules.LifecycleColumn, IpRenewalDecisionWriter.ScopeColumn], ct).ConfigureAwait(false);
        var isClosed = row.GetAttributeValue<OptionSetValue>(IpStatusRules.LifecycleColumn)?.Value == IpStatusRules.ClosedLifecycle;
        return new RenewalRightWithoutFamily(
            new RenewalCheckRight
            {
                RightId = rightId,
                Closed = isClosed,
                FamilyIsUnknown = true,
                Slots = [],
                Tasks = tasks,
                HeldItems = held,
                Rows = StatesOf(rows),
                PeriodRows = rows.AtPeriods,
                Claims = ClaimsIn(events, seal, rightId),
                Completions = [.. actions.Completions[rightId]],
                ActionsWithFailedRun = actions.ActionsWithFailedRun(rightId),
                DesignItemRowsNotCompared = rows.OfDesignItems,
                HistoryUnreadable = false,
                ParentHistoryUnreadable = false,
                LastRecordedPeriod = null,
                ParentLastPaidPeriod = null,
                SkippedThroughPeriod = null,
            },
            IsManaged: !isClosed && row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionWriter.ScopeColumn)?.Value != IpFactCodes.RenewalScopeOff);
    }

    /// <summary>Of <paramref name="periods"/>, those that a person abandoned with a Decision Record of that decision (<see cref="IpRenewalRowReader.ReadWithRecordAsync"/>).</summary>
    private Task<IReadOnlySet<int>> WithPersonsRecordAsync(RenewalCheckRight right, HashSet<int> periods, CancellationToken ct) =>
        IpRenewalRowReader.ReadWithRecordAsync(_dataverse, _reinstatements, right.RightId, right.OwnRows.Where(r => periods.Contains(r.Period)), ct);

    private static IReadOnlyList<RenewalRowState> StatesOf(IpRenewalRightRows rows) =>
    [
        .. rows.AtPeriods.Select(r => new RenewalRowState
        {
            Id = r.Id,
            Period = r.Period,
            PeriodsCovered = r.PeriodsCovered,
            Trusted = r.Trusted,
            Outcome = r.Outcome,
            DueDate = r.DueDate is { } due ? LocalDate.FromDateOnly(due) : null,
        }),
    ];

    private static string? CodeOf(RenewalRightPlanState state) => state switch
    {
        RenewalRightPlanState.Planned => null,
        RenewalRightPlanState.FactsNotFound => RenewalReadCodes.FactsNotFound,
        RenewalRightPlanState.FactsNotLive => RenewalReadCodes.FactsNotLive,
        RenewalRightPlanState.LinksPending => RenewalReadCodes.LinksPending,
        RenewalRightPlanState.RowsDiffer => RenewalReadCodes.RowsDiffer,
        _ => RenewalReadCodes.FactsUnavailable,
    };

    /// <summary>The slot of each rule key of <paramref name="release"/>; a key that is in more than one slot is left out.</summary>
    internal static IReadOnlyDictionary<string, string> SlotsOf(CompiledRuleIndex release) => release.Content.Rules
        .GroupBy(r => r.Document.RuleKey, r => r.Document.Slot, StringComparer.Ordinal)
        .Select(g => (Rule: g.Key, Slots: g.Distinct(StringComparer.Ordinal).ToList())).Where(r => r.Slots.Count == 1)
        .ToDictionary(r => r.Rule, r => r.Slots[0], StringComparer.Ordinal);

    // ── Tasks ──

    /// <summary>The engine rows of <paramref name="rightIds"/> with a rule key and a member of a renewal period, in any state.</summary>
    private static FilterExpression TasksOf(IReadOnlyCollection<Guid> rightIds)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.In, [.. rightIds.Cast<object>()]);
        filter.AddCondition(EngineEventColumns.RuleKey, ConditionOperator.NotNull);
        filter.AddCondition(EngineEventColumns.MemberKey, ConditionOperator.Like, RenewalTaskMember.AnyPeriodPattern);
        return filter;
    }

    /// <summary>Every event row of <paramref name="criteria"/>, with the columns of the seal check, over as many pages as there are. A fault, no answer, and a page that cannot be
    /// followed are thrown.</summary>
    private async Task<IReadOnlyList<Entity>> ReadEventsAsync(FilterExpression criteria, CancellationToken ct)
    {
        var rows = new Dictionary<Guid, Entity>();
        string? cookie = null;
        for (var page = 1; ; page++)
        {
            var query = new QueryExpression(EngineEventColumns.Table)
            {
                ColumnSet = new ColumnSet([.. RenewalTaskSealCheck.Columns]),
                Criteria = criteria,
                PageInfo = new PagingInfo { Count = EventsPerPage, PageNumber = page, PagingCookie = cookie },
            };
            query.AddOrder(EventIdColumn, OrderType.Ascending);
            var answer = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The event rows were not answered.");
            foreach (var row in answer.Entities)
                rows[row.Id] = row;
            if (!answer.MoreRecords)
                return [.. rows.Values];
            if (answer.Entities.Count == 0 || string.IsNullOrEmpty(answer.PagingCookie))
                throw new InvalidOperationException("The event rows have a page that cannot be read.");
            cookie = answer.PagingCookie;
        }
    }

    private static Guid NamedRight(Entity row) => row.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight)?.Id ?? Guid.Empty;

    /// <summary>The period and the member a key names, for the four members that have a Task; null for any other key, a period's claim row included.</summary>
    private static (int Period, string Member)? MemberOf(string? memberKey) =>
        RenewalTaskMember.GuardedTaskPeriodOf(memberKey) is { } period && CycleMemberKeys.Read(memberKey) is { Part: { } part } ? (period, part) : null;

    /// <summary>
    /// The Task of <paramref name="row"/>; null when it is none: another member, or a held item, which has no Task type yet. The stamps of a verified row are its sealed ones; those
    /// of any other row are what it says now, and decide nothing but which period it is shown under. <paramref name="named"/>, when a trusted run says what the Task is, comes first.
    /// </summary>
    private static RenewalCheckTask? TaskOf(Entity row, RenewalTaskSealCheck seal, IReadOnlyDictionary<string, string> slots, RenewalPlannedTask? named)
    {
        var answer = seal.Ask(row);
        var own = answer.Verified;
        var what = named is null ? MemberOf(own is null ? row.GetAttributeValue<string>(EngineEventColumns.MemberKey) : own.MemberKey) : (named.Period, named.Member);
        if (what is not { } member)
            return null;

        // A row with a seal that does not match had its type sealed too, so its missing type is one of the changes.
        var typeCode = own is null ? row.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn) : own.TypeCode;
        if (answer.AppCreated && string.IsNullOrWhiteSpace(typeCode) && answer.State != RenewalSealState.Mismatch)
            return null;

        var ruleKey = named?.RuleKey ?? (own is null ? row.GetAttributeValue<string>(EngineEventColumns.RuleKey) : own.RuleKey);
        var source = own is null ? row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id : own.SourceActionId;
        var stored = row.GetAttributeValue<DateTime?>(EventStateColumns.DueDate);
        var (state, outcome) = StateOf(row);
        return new RenewalCheckTask(
            new RenewalTaskRow
            {
                Id = row.Id,
                Slot = named?.Slot ?? (ruleKey is not null ? slots.GetValueOrDefault(ruleKey) : null) ?? RenewalCheckTask.NoSlot,
                Period = member.Period,
                Member = member.Member,
                // Of a verified row the key is asked too, under its own Action. Of any other row its creator alone is known: its key and what it is made from are stamps.
                AppCreated = answer.AppCreated && (own is not { SourceActionId: { } action } || EngineTaskRow.CreatingVersionOf(own, action) is not null),
                Seal = answer.ForComparison,
                State = state,
                Outcome = outcome,
                DueDate = stored is { } day ? LocalDate.FromDateTime(day) : null,
                DueDateSetByPerson = FieldProvenance.Of(row, EventStateColumns.DueDate, stored).EffectiveSource == FieldValueSource.Human,
                RuleKey = ruleKey,
            },
            row.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight)?.Id, source,
            Guid.TryParseExact(row.GetAttributeValue<string>(EngineEventColumns.RunId), "D", out var run) ? run : null,
            row.GetAttributeValue<string>(EngineEventColumns.IntentKey))
        {
            StatusIsUnknown = !EventStatusCode.IsDefined(row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)!.Value),
        };
    }

    /// <summary>The pending held item of a period that <paramref name="row"/> is, by its sealed stamps; null for every other row.</summary>
    private static RenewalHeldItem? HeldItemOf(Entity row, RenewalTaskSealCheck seal, IReadOnlyDictionary<string, string> slots) =>
        seal.Ask(row).Verified is { } own && string.IsNullOrWhiteSpace(own.TypeCode) && MemberOf(own.MemberKey) is { } member && slots.GetValueOrDefault(own.RuleKey) is { } slot
        && StateOf(row).State == RenewalTaskState.Open
            ? new RenewalHeldItem(row.Id, slot, member.Period)
            : null;

    /// <summary>Open or closed by the status alone, with the engine outcome of a closed one. An outcome this build does not know is closed with none.</summary>
    private static (RenewalTaskState State, ContentCompletionOutcome? Outcome) StateOf(Entity row)
    {
        if (row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value is not { } status)
            throw new InvalidOperationException("A Task was answered without its status.");
        if (EventStatusCode.IsOpenWork(status))
            return (RenewalTaskState.Open, null);
        if (row.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value is not { } stored)
            return (status == EventStatusCode.Completed ? RenewalTaskState.CompletedNatively : RenewalTaskState.Closed, null);
        ContentCompletionOutcome? outcome = Enum.GetValues<ContentCompletionOutcome>().Where(o => CompletionOutcomeChoice.Of(o) == stored).Select(o => (ContentCompletionOutcome?)o).FirstOrDefault();
        return (RenewalTaskState.Closed, outcome);
    }

    private static bool IsCancelled(Exception fault, CancellationToken ct) => fault is OperationCanceledException && ct.IsCancellationRequested;
}
