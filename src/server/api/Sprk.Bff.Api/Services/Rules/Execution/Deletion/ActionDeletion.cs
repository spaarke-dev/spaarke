using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Execution.Deletion;

/// <summary>
/// spaarke-rules-engine-r1 task 405an: the engine's part of deleting an Action together with its Tasks. One read, "what hangs on this Action"
/// (<see cref="ReadAsync"/>), and the marks "deleted by a person" for the delete's own transaction (<see cref="PrepareAsync"/>).
/// </summary>
/// <remarks>
/// <para><b>What it does not do.</b> It checks no person's rights, writes nothing and deletes nothing: the delete's route does (its owner is the access project). It reads as the
/// application, so its answer may name rows the person cannot see: what is shown of it is the route's to decide.</para>
/// <para><b>What hangs on an Action.</b> Every row whose <c>sprk_sourceaction</c> is the Action, all of them the engine's. An Action among them is a later Action and has rows of its
/// own, and so on. Rows of a person that are only filed under the Action (<c>sprk_regardingevent</c>) are not in the answer: they are not the engine's, and the route files them again.</para>
/// <para><b>Trust.</b> Each row through <see cref="EngineRowSeal"/>, as every reader. One that is not verified makes the whole answer "can't tell". The chosen Action may be one
/// that a person or IP recorded (its right as <see cref="EvaluateActionJobHandler.ActionRightOfAsync"/> reads it), or an engine Action that was kept when its own source Action was
/// deleted (<see cref="SourceDeletedAction"/>).</para>
/// <para><b>Actions kept earlier.</b> A kept Action is filed under its own proven right only (uac-r2 2026-12-27), so nothing leads from the chosen Action to one that was kept
/// before: it is never in the answer. The dialog of the delete says so always, in fixed words, whether or not there is one.</para>
/// <para><b>An evaluation that is running</b> can still make rows, so while one of the chosen Action or of a later one has not ended the answer is "can't tell"
/// (<see cref="ActionDeletionCodes.EvaluationRunning"/>), in <see cref="ReadAsync"/> and again in <see cref="PrepareAsync"/> for the Actions that go. The read asks of each Action
/// before its rows are read, so a run that ends meanwhile is seen, and of all of them after the last row. The record of a close or of a confirmation under the Action is a run of it
/// too and counts the same, for as long: a close that is in progress can still record an Action. A run can stop without an end (the host stops on the last delivery), so one counts
/// for <see cref="IpActionEntry.InProgressStaleAfter"/> after its last write: after that no delivery of it can be live. What is left are the seconds from this read to the delete's
/// transaction: a run that begins and ends whole before the marks are prepared leaves Tasks that were not listed, and one that is still applying its plan when the Action goes finds
/// it gone and ends with a review item that names the right (<see cref="RunDiagnostics.ActionDeletedWhileRunning"/>). So the route reads
/// again after the person's confirmation and deletes at once.</para>
/// <para><b>Placement and cost (CLAUDE.md section 10).</b> In the BFF: it reads and shapes the engine's own rows for a BFF route. No endpoint, no package, no background work.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="UndoService"/> reads the rows of one completion Action to take an evaluation back.
/// (2) Extension: it refuses closed, touched and claim-only rows and stops at one level, where this must list them and walk on. (3) Cost of doing nothing: an Action is
/// deleted without its Tasks, or its later Actions go without a word, and the next evaluation makes it again.</para>
/// </remarks>
internal class ActionDeletion
{
    /// <summary>The most rows one answer holds, later Actions included. One more is "can't tell". Half of what one Dataverse transaction takes, which also holds the marks and the filings.</summary>
    internal const int MaxRows = 500;

    private static readonly string[] Columns = EngineRowSeal.With(
        [EngineEventColumns.ConfirmationState, EngineEventColumns.RunId, CreateTaskHandler.NameColumn, EventStateColumns.StateCode, EventStateColumns.StatusCode, EngineEventColumns.CompletionOutcome,
         EngineEventColumns.FieldProvenance, "versionnumber"]);

    private readonly IGenericEntityService _dataverse;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _time;
    private readonly ILogger<ActionDeletion> _logger;

    public ActionDeletion(IGenericEntityService dataverse, IConfiguration configuration, TimeProvider time, ILogger<ActionDeletion> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>What hangs on <paramref name="actionId"/>. Reads only. Throws for an empty id and for the caller's own cancellation; every fault is "can't tell".</summary>
    internal virtual async Task<ActionDeletionRead> ReadAsync(Guid actionId, CancellationToken ct)
    {
        if (actionId == Guid.Empty)
            throw new ArgumentException("The Action's id is required.", nameof(actionId));

        try
        {
            return await ReadAllAsync(actionId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-DELETE] Action {ActionId}: what hangs on it could not be read ({Code}, {ExceptionType}).",
                actionId, ActionDeletionCodes.Unavailable, ex.GetType().Name);
            return ActionDeletionRead.CannotTell(ActionDeletionCodes.Unavailable);
        }
    }

    /// <summary>
    /// The marks for the delete of what <paramref name="read"/> lists, as <paramref name="choice"/> says. Nothing is written here: each part's requests go into the transaction that
    /// deletes its Action, sent as the application and on behalf of nobody (a mark written otherwise is never found). Without parts nothing may be deleted.
    /// </summary>
    /// <remarks>
    /// A mark that is there already is left as it is and is not in the part, so an Action or a period that is deleted again does not fail for it. One that is there and cannot be
    /// trusted, or cannot be read, stops the delete. The owner is the Secure Record owner team (uac-r2 2026-12-26). An Action the engine recorded also has the two marks of its outcome
    /// (<see cref="ActionDeletionOutcome"/>): the same close, raise or passed date then does not record it again.
    /// </remarks>
    /// <param name="read">An answer of <see cref="ReadAsync"/> that says <see cref="ActionDeletionReadState.Read"/>.</param>
    /// <param name="choice">What the person chose.</param>
    /// <param name="deletedBy">The person, for the record; null leaves it out.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal virtual async Task<ActionDeletionPreparation> PrepareAsync(ActionDeletionRead read, ActionDeletionChoice choice, Guid? deletedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (read is not { State: ActionDeletionReadState.Read, Chosen: { } chosen })
            throw new ArgumentException("Only what was read whole can be deleted.", nameof(read));
        if (!Enum.IsDefined(choice))
            throw new ArgumentOutOfRangeException(nameof(choice));
        if (deletedBy == Guid.Empty)
            throw new ArgumentException("The person's id is empty.", nameof(deletedBy));

        try
        {
            var (team, _) = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(_dataverse, _configuration, ct).ConfigureAwait(false);
            if (team is not { } owner || owner == Guid.Empty)
                return Stopped(chosen.Id, ActionDeletionCodes.OwnerUnresolved, null);

            var all = choice == ActionDeletionChoice.AllActions;
            IReadOnlyList<ActionDeletionNode> gone = all ? [.. read.Later.Reverse(), chosen] : [chosen];
            IReadOnlyList<Guid> kept = all ? [] : [.. read.Later.Select(a => a.Id)];
            if (await IsEvaluationRunningAsync([.. gone.Select(a => a.Id)], ct).ConfigureAwait(false))
                return Stopped(chosen.Id, ActionDeletionCodes.EvaluationRunning, null);

            var marks = await RunRecorder.ReadDeletedActionsAsync(_dataverse, gone.Select(a => a.Id).ToList(), ct).ConfigureAwait(false);
            var at = Instant.FromUnixTimeSeconds(_time.GetUtcNow().ToUnixTimeSeconds());
            var periods = new HashSet<(Guid Right, int Period)>();
            var outcomes = new HashSet<Guid>();
            var parts = new List<ActionDeletionPart>();
            foreach (var action in gone)
            {
                var requests = new List<CreateRequest>();
                var mark = new ActionDeletionMark(action.Id, action.RightId, action.Period, kept, deletedBy, at);
                if (Problem(marks[action.Id], () => requests.Add(RunRecorder.DeletionMarkRequest(mark, ofPeriod: false, owner))) is { } unreadable)
                    return Stopped(action.Id, ActionDeletionCodes.MarkUnreadable, unreadable);

                if (action.Outcome is { } outcome)
                {
                    foreach (var each in new[] { outcome with { RunId = null }, outcome })
                    {
                        // Two Actions can have recorded the same outcome, one of them beside a held key: its marks are written once, in the part that comes first.
                        if (!outcomes.Add(RunRecorder.DeletedOutcomeMarkIdOf(each)))
                            continue;
                        var there = await RunRecorder.ReadDeletedOutcomeAsync(_dataverse, each, ct).ConfigureAwait(false);
                        if (Problem(there, () => requests.Add(RunRecorder.DeletionMarkRequest(mark with { Outcome = each }, ofPeriod: false, owner))) is { } why)
                            return Stopped(action.Id, ActionDeletionCodes.MarkUnreadable, why);
                    }
                }

                foreach (var claim in action.Rows.Where(r => r.Kind == ActionDeletionRowKind.PeriodClaim))
                {
                    // The claim's own right, as the completion intake compares it: a person's Action may have been filed under another right since.
                    if (claim is not { RightId: { } right, Period: { } period } || !periods.Add((right, period)))
                        continue;
                    var there = await RunRecorder.ReadDeletedPeriodAsync(_dataverse, right, period, ct).ConfigureAwait(false);
                    if (Problem(there, () => requests.Add(RunRecorder.DeletionMarkRequest(mark with { RightId = right, Period = period }, ofPeriod: true, owner))) is { } why)
                        return Stopped(action.Id, ActionDeletionCodes.MarkUnreadable, why);
                }

                parts.Add(new ActionDeletionPart(action.Id, requests));
            }

            return new ActionDeletionPreparation(parts, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Stopped(chosen.Id, ActionDeletionCodes.Unavailable, ex.GetType().Name);
        }
    }

    /// <summary>Null when the delete goes on: a mark that is not there is added, one that is there is left. Otherwise why it does not.</summary>
    private static string? Problem(ActionDeletedAnswer there, Action add)
    {
        switch (there.State)
        {
            case ActionDeletedState.Found:
                return null;
            case ActionDeletedState.NotFound:
                add();
                return null;
            default:
                return there.Reason ?? "-";
        }
    }

    /// <summary>Whether an evaluation of one of <paramref name="actions"/> is running (see the class remarks).</summary>
    private Task<bool> IsEvaluationRunningAsync(IReadOnlyCollection<Guid> actions, CancellationToken ct) =>
        RunRecorder.IsEvaluationRunningAsync(_dataverse, actions, _time.GetUtcNow() - IpActionEntry.InProgressStaleAfter, ct);

    private ActionDeletionPreparation Stopped(Guid actionId, string code, string? reason)
    {
        _logger.LogWarning("[RULES-DELETE] Action {ActionId}: its delete cannot be prepared ({Code}, {Reason}); nothing is deleted.", actionId, code, reason ?? "-");
        return new ActionDeletionPreparation(null, code);
    }

    private async Task<ActionDeletionRead> ReadAllAsync(Guid actionId, CancellationToken ct)
    {
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            throw new InvalidOperationException("The application's own identity is not known.");

        Entity? row;
        try
        {
            row = await _dataverse.RetrieveAsync(EngineEventColumns.Table, actionId, Columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return new ActionDeletionRead(ActionDeletionReadState.NotFound, null, [], null);
        }

        if (row is null || row.Id != actionId)
            throw new InvalidOperationException("The Action's read answered another row or none.");

        var (head, headProblem) = await ChosenAsync(row, app, ct).ConfigureAwait(false);
        if (head is null)
            return headProblem!;

        List<ActionDeletionNode> nodes = [head];
        var rowsOf = new Dictionary<Guid, List<ActionDeletionRow>> { [actionId] = [] };
        var seen = new HashSet<Guid> { actionId };
        IReadOnlyList<Guid> level = [actionId];
        while (level.Count > 0)
        {
            // Before the rows of these Actions are read: a run that makes a row after that read and ends before the last question is running now.
            if (await IsEvaluationRunningAsync(level, ct).ConfigureAwait(false))
                return Unclear(actionId, ActionDeletionCodes.EvaluationRunning, null);

            var room = MaxRows - (seen.Count - 1);
            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(Columns), TopCount = room + 1 };
            query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.In, [.. level.Cast<object>()]);
            var under = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("The read of the rows under an Action answered no result.");
            if (under.MoreRecords || under.Entities.Count > room)
                return Unclear(actionId, ActionDeletionCodes.TooManyRows, null);

            var next = new List<ActionDeletionNode>();
            foreach (var each in under.Entities)
            {
                // A row met twice hangs on itself: no engine row does.
                if (EngineRowSeal.VerifyAndLog(each, app, _logger, "what hangs on an Action").Verified is not { SourceActionId: { } source } verified
                    || !rowsOf.TryGetValue(source, out var rows) || !level.Contains(source) || !seen.Add(each.Id))
                    return Unclear(actionId, ActionDeletionCodes.RowUnproven, each.Id);
                if (!EngineEventWriter.TryRowVersion(each, out var version))
                    throw new InvalidOperationException("A row was read without its version.");

                if (IsAction(verified))
                {
                    if (NodeOf(verified, version, source, hangsOnTheChosen: source == actionId) is not { } node)
                        return Unclear(actionId, ActionDeletionCodes.RowUnproven, each.Id);
                    next.Add(node);
                }
                else
                {
                    var kind = KindOf(verified, source);
                    var period = kind == ActionDeletionRowKind.MistakeToCorrect
                        ? RightNoticeKinds.PeriodOf(RightNoticeKinds.ClosedByMistake, each.GetAttributeValue<string>(CreateTaskHandler.NameColumn))
                        : RenewalTaskMember.AnyPeriodOf(verified.MemberKey);
                    rows.Add(new ActionDeletionRow(each.Id, version, kind, verified.RightId, period, IsOpen(each)));
                }
            }

            next = [.. next.OrderBy(n => n.BaseDate).ThenBy(n => n.Id)];
            foreach (var node in next)
                rowsOf[node.Id] = [];
            nodes.AddRange(next);
            level = [.. next.Select(n => n.Id)];
        }

        // And after the last row: a run that began since its Action was asked about, and is still running.
        if (await IsEvaluationRunningAsync([.. nodes.Select(n => n.Id)], ct).ConfigureAwait(false))
            return Unclear(actionId, ActionDeletionCodes.EvaluationRunning, null);

        var whole = nodes.Select(n => n with { Rows = [.. rowsOf[n.Id].OrderBy(r => r.Id)] }).ToList();
        return new ActionDeletionRead(ActionDeletionReadState.Read, whole[0], whole[1..], null);
    }

    private ActionDeletionRead Unclear(Guid actionId, string code, Guid? eventId)
    {
        _logger.LogWarning("[RULES-DELETE] Action {ActionId}: what hangs on it cannot be told ({Code}, row {EventId}).", actionId, code, eventId);
        return ActionDeletionRead.CannotTell(code);
    }

    /// <summary>The chosen Action, or the answer that ends the read.</summary>
    private async Task<(ActionDeletionNode? Node, ActionDeletionRead? Ends)> ChosenAsync(Entity row, Guid app, CancellationToken ct)
    {
        if (!EngineEventWriter.TryRowVersion(row, out var version))
            throw new InvalidOperationException("The Action was read without its version.");

        if (!EvaluateActionJobHandler.ClaimsEngine(row))
        {
            // A person's Action, or IP's: no stamps. Its right is its own link, as its evaluation reads it; one that names none has none.
            var right = await EvaluateActionJobHandler.ActionRightOfAsync(_dataverse, row, ct).ConfigureAwait(false);
            var read = await EvaluateActionJobHandler.ReadActionAsync(_dataverse, row.Id, ct).ConfigureAwait(false)
                       ?? throw new InvalidOperationException("The Action went while it was read.");
            return (new ActionDeletionNode(row.Id, version, null, right.RightId, read.TypeCode, null, read.BaseDate?.ToDateOnly(), ActionWhenKept.GoesOn, []), null);
        }

        if (EngineRowSeal.VerifyAndLog(row, app, _logger, "an Action to delete").Verified is { } verified)
        {
            return !IsAction(verified) ? (null, new ActionDeletionRead(ActionDeletionReadState.NotAnAction, null, [], null))
                : NodeOf(verified, version, null, hangsOnTheChosen: false) is { } node ? (node, null)
                : (null, Unclear(row.Id, ActionDeletionCodes.RowUnproven, row.Id));
        }

        // An Action that was kept when its own source Action was deleted. Only its proven right, key, source and date are taken; its type is one of the values the proof covers.
        var answer = await SourceDeletedAction.AskToCompareRightsAsync(_dataverse, row, ct).ConfigureAwait(false);
        if (answer.Reason == SourceDeletedAction.Unreadable)
            throw new InvalidOperationException("Whether the Action's source Action exists cannot be read.");
        if (answer.Action is not { RightId: { } own } kept || OutcomeOf(kept.IntentKey, kept.SourceActionId, row) is not { } outcome)
            return (null, Unclear(row.Id, ActionDeletionCodes.RowUnproven, row.Id));
        var type = row.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn);
        return (new ActionDeletionNode(row.Id, version, null, own, type, PeriodOf(own, type, kept.IntentKey), kept.BaseDate, ActionWhenKept.GoesOn, []) { Outcome = outcome }, null);
    }

    /// <summary>Whether a verified row is an Action the engine recorded: a type, a date and a key, and no part of a plan.</summary>
    private static bool IsAction(VerifiedEngineRow row) =>
        row is { IntentKey: { } key, TypeCode: { } type, BaseDate: not null } && !string.IsNullOrWhiteSpace(type) && !string.IsNullOrWhiteSpace(key)
        && row.Values is { MemberKey: null, BlockId: null };

    /// <summary>The Action of a verified row; null when it does not say what it recorded, which the engine's own always does.</summary>
    private static ActionDeletionNode? NodeOf(VerifiedEngineRow row, long version, Guid? source, bool hangsOnTheChosen) =>
        OutcomeOf(row.IntentKey, row.SourceActionId, row.Row) is { } outcome
            ? new(row.EventId, version, source, row.RightId, row.TypeCode, PeriodOf(row.RightId, row.TypeCode, row.IntentKey), row.BaseDate,
                hangsOnTheChosen ? WhenKeptOf(row) : ActionWhenKept.GoesOn, [])
            { Outcome = outcome }
            : null;

    /// <summary>What an Action the engine recorded says of its outcome: its proven key, as a recorder asks for it, its proven source Action, and its run.</summary>
    private static ActionDeletionOutcome? OutcomeOf(string? key, Guid? source, Entity row) =>
        key is not null && CompletionActionEnqueuer.AskedKeyOf(key) is var asked && !string.IsNullOrWhiteSpace(asked) && source is { } from && from != Guid.Empty
        && Guid.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RunId), out var run) && run != Guid.Empty
            ? new ActionDeletionOutcome(asked, from, run)
            : null;

    /// <summary>
    /// What <see cref="SourceDeletedAction"/> will answer of <paramref name="row"/> once its source Action is gone, told before: its two questions ask the same of the same values
    /// (test <c>ActionDeletionReadTests</c> holds both side by side). It grants nothing.
    /// </summary>
    private static ActionWhenKept WhenKeptOf(VerifiedEngineRow row)
    {
        if (row is not { RightId: { } right, TypeCode: { } type, IntentKey: { } key, SourceActionId: { } source }
            || FieldProvenance.SourceActionIdOf(row.Row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance)) != source)
            return ActionWhenKept.CannotGoOn;
        return CompletionRegarding.IsPeriodKey(key, right, type) ? ActionWhenKept.GoesOn : ActionWhenKept.PlansNothingMore;
    }

    /// <summary>The renewal period whose end an Action records, from its key; null for another Action, and for a period with a mark.</summary>
    private static int? PeriodOf(Guid? rightId, string? typeCode, string? key) =>
        rightId is { } right && right != Guid.Empty && !string.IsNullOrWhiteSpace(typeCode) && key is not null
            ? Enumerable.Range(1, IpRenewalRowId.MaxPeriod).Cast<int?>()
                .FirstOrDefault(period => string.Equals(CompletionActionKey.For(right, typeCode, period!.Value), key, StringComparison.Ordinal))
            : null;

    private static ActionDeletionRowKind KindOf(VerifiedEngineRow row, Guid source)
    {
        if (RightNoticeKinds.IsNotice(row))
        {
            return IsOpen(row.Row) && RightNoticeKinds.Declared.KindOf(row) == RightNoticeKinds.ClosedByMistake
                ? ActionDeletionRowKind.MistakeToCorrect
                : ActionDeletionRowKind.Notice;
        }

        if (EngineTaskRow.IsDoNotPayRecord(row, source))
            return ActionDeletionRowKind.DoNotRenewRecord;
        if (RenewalTaskMember.ClaimPeriodOf(row.MemberKey) is not null && EngineTaskRow.CreatingVersionOf(row, source, IntentKind.RaiseRenewal) is not null)
            return ActionDeletionRowKind.PeriodClaim;
        if (row.TypeCode is HeldFieldChange.TypeCode || row.Row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value == (int)EngineConfirmationState.Pending)
            return ActionDeletionRowKind.HeldItem;
        if (!EngineTaskRow.IsCreateTaskRowOf(row, source))
            return ActionDeletionRowKind.Claim;
        if (IsOpen(row.Row))
            return ActionDeletionRowKind.OpenTask;
        return RenewalTaskMember.DueOrGracePeriodOf(row.MemberKey) is not null
               && row.Row.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value == CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed)
            ? ActionDeletionRowKind.PaidTask
            : ActionDeletionRowKind.ClosedTask;
    }

    private static bool IsOpen(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value == EventStatusCode.StateActive
        && row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is { } status && EventStatusCode.IsOpenWork(status.Value);
}
