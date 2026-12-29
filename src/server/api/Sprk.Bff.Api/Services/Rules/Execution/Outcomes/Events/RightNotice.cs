using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>One notice to make (<see cref="RightNotice.MakeAsync"/>).</summary>
/// <param name="SourceActionId">The Action it comes from: the Task is filed under it, and is owned and walled as it is.</param>
/// <param name="RightId">The right it is about.</param>
/// <param name="Kind">What it is, from <see cref="RightNoticeKinds"/>.</param>
/// <param name="Subject">
/// What it is about within the kind, as an id or a number: letters, digits, dots, hyphens and underscores. The same subject is the same Task. Never a name or
/// a reference.
/// </param>
/// <param name="StillWanted">Asked just before a Task is made, and never when there is one already. False: none is made. A fault is a retry.</param>
internal sealed record RightNoticeRequest(
    Guid SourceActionId, Guid RightId, RightNoticeKind Kind, string Subject, Func<CancellationToken, Task<bool>> StillWanted)
{
    /// <summary>Which time the same subject is asked for: 1, or more for a new Task after an earlier one was closed or deleted.</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>The Task's due date, as the caller decided it. Null: the Task has none. The class never works one out.</summary>
    public DateOnly? DueDate { get; init; }

    /// <summary>The last day on which what the notice is about can still be done, as the caller decided it: the Task's final due date. Null: it has none.</summary>
    public DateOnly? FinalDate { get; init; }

    /// <summary>The dates that were over when the caller decided. Each is one fixed line under the description (<see cref="RightNotice.DatePassedLine"/>).</summary>
    public IReadOnlyList<DateOnly> PassedDates { get; init; } = [];

    /// <summary>The renewal period it is about: there exactly when the kind's name has a place for it (<see cref="RightNoticeKinds.PeriodMark"/>).</summary>
    public int? PeriodNumber { get; init; }

    /// <summary>The office's time zone (IANA), when the caller has one. The Task is made without one too.</summary>
    public string? OfficeTimeZone { get; init; }

    /// <summary>The contacts it is for, in order; the first three who can already read the right get it. Null or empty: the engine's normal order.</summary>
    public IReadOnlyList<Guid>? People { get; init; }

    public string? CorrelationId { get; init; }
}

/// <summary>How making a notice ended.</summary>
internal enum RightNoticeOutcome
{
    /// <summary>The Task was made.</summary>
    Made,

    /// <summary>The same Task is there, open or closed. Nothing was made.</summary>
    AlreadyThere,

    /// <summary>The caller no longer wants it. Nothing was made.</summary>
    NotWanted,

    /// <summary>It could not be decided or made now (<see cref="RightNoticeResult.Code"/>). No Task of this call is left; ask again later.</summary>
    Retry,

    /// <summary>It cannot be made as asked; asking again does not help (<see cref="RightNoticeResult.Code"/>).</summary>
    Refused,
}

/// <summary>The answer: the outcome, the Task when there is one, and a code when there is none.</summary>
internal sealed record RightNoticeResult(RightNoticeOutcome Outcome, Guid? TaskId = null, string? Code = null)
{
    /// <summary>With <see cref="RightNoticeOutcome.AlreadyThere"/>: whether the Task is still open work.</summary>
    public bool IsOpen { get; init; }

    /// <summary>The attempt of the Task that was made or found.</summary>
    public int Attempt { get; init; }

    /// <summary>With <see cref="RightNoticeOutcome.Made"/>: nobody of those it could be for can read the right, so it is assigned to nobody.</summary>
    public bool IsUnassigned { get; init; }
}

/// <summary>One notice to end without a person (<see cref="RightNotice.EndAsync"/>).</summary>
/// <param name="TaskId">The Task.</param>
/// <param name="RowVersion">Its version as the caller read it when it decided.</param>
/// <param name="RightId">The right it is about.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Outcome">Completed, Not applicable or Abandoned, nothing else.</param>
/// <param name="Reason">Why, as the caller's own stable code (logged; never a text).</param>
/// <param name="EndedOn">The day of the end.</param>
/// <param name="RunId">The caller's run.</param>
internal sealed record RightNoticeEnd(
    Guid TaskId, long RowVersion, Guid RightId, RightNoticeKind Kind, ContentCompletionOutcome Outcome, string Reason, DateOnly EndedOn, Guid RunId);

/// <summary>A notice that is in the docket (<see cref="RightNotice.TasksOfAsync"/>): the Task, what it is about, its attempt, whether it is open work, and the
/// version it was read at.</summary>
internal sealed record RightNoticeTask(Guid TaskId, string Subject, int Attempt, bool IsOpen, long? RowVersion);

/// <summary>
/// A right's notices of one kind. <paramref name="Code"/> is there when they are not all known: with <paramref name="IsFault"/> they could not be read, else a row
/// among them is not verified (<see cref="RightNotice.TaskNotVerifiedCode"/>) and is not one of <paramref name="Tasks"/>.
/// </summary>
internal sealed record RightNoticeTasks(IReadOnlyList<RightNoticeTask> Tasks, string? Code = null, bool IsFault = false);

/// <summary>
/// spaarke-rules-engine-r1 task 405d: makes ONE sealed engine Task on a right from code, not from a rule, and ends it. A caller gives the kind (its fixed
/// texts and close rule), the subject, the date, the people and a "still wanted" check; everything else is decided here, once, for every kind.
/// </summary>
/// <remarks>
/// <para><b>The create</b> is <see cref="IEngineEventCreator"/>'s, as a held field change's: the seal, the right, the claim, the owner and the access come from
/// it. The stamp is the kind's own rule key, version 1 and the release in force; the member key is <c>notice:{kind}:{subject}</c>, with <c>#{n}</c> after it
/// from the second attempt; the intent key is the one every rule Task has (<see cref="IntentId"/>), so <see cref="EngineTaskOrigin"/> ties the Task to its
/// Action. The Task is Confirmed and open.</para>
/// <para><b>One Task.</b> The right's own Tasks of the subject are read first, whatever Action they came from, open or closed. One that is there is the answer.
/// One that is not verified stops it: nobody can say that it is not the Task. The claim keeps one Action to one Task; for two Actions at the same moment the
/// Tasks are read again after the create, and a Task that is not alone is taken back (<see cref="MadeTwiceCode"/>). From the create on the caller's token is not
/// used (<see cref="AfterWriteLimit"/>), as in every close: a caller that stops waiting leaves no two Tasks.</para>
/// <para><b>Release.</b> No release in force, one that cannot be read, or one without the Task type: nothing is made, and the caller asks again.</para>
/// <para><b>People.</b> The caller's, or the engine's normal order (<see cref="EngineEventCreator.DecideAssigneesAsync"/>). Each must be one enabled person who
/// can already read the right, by the check every notice asks (<see cref="NotificationOwnerRefusal.CheckRecipientAccessAsync"/>). An assignment gives nobody
/// access. A check that could not be made is a retry, never an answer.</para>
/// <para><b>Who calls it.</b> The two entries of IP's raises about a renewal period (<c>IpRenewalCorrectionIntake</c>, and <c>IpRenewalCompletionIntake</c> for the
/// end at a lapse); each caller is pinned (ArchTest <c>RightNoticeGuardTests</c>). Logs carry ids and codes only (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="IEngineEventCreator"/>, <see cref="CreateTaskHandler"/> (a rule's
/// Task) and <c>HeldFieldChange</c>. (2) Extension: the first makes no decision about people or repeats, and the others need a plan or a field. (3) Cost of
/// doing nothing: every notice on a right would decide its key, its people and its repeats on its own.</para>
/// </remarks>
internal sealed partial class RightNotice
{
    /// <summary>The rule version of every notice.</summary>
    internal const string RuleVersion = "1";

    internal const string InvalidRequestCode = "rules.notice.invalid_request";
    internal const string KindNotListedCode = "rules.notice.kind_not_listed";
    internal const string NoReleaseCode = "rules.notice.no_release";
    internal const string ReleaseUnreadableCode = "rules.notice.release_unreadable";
    internal const string TypeNotInReleaseCode = "rules.notice.type_not_in_release";
    internal const string TasksUnreadableCode = "rules.notice.tasks_unreadable";
    internal const string TaskNotVerifiedCode = "rules.notice.task_not_verified";
    internal const string AnotherRightCode = "rules.notice.another_right";
    internal const string WantedUnreadableCode = "rules.notice.wanted_unreadable";
    internal const string PeopleUnreadableCode = "rules.notice.people_unreadable";
    internal const string MadeTwiceCode = "rules.notice.made_twice";
    internal const string CreateUnavailableCode = "rules.notice.create_unavailable";

    /// <summary>The line under a description for a date that is over, with the date in it. Fixed; it never says that a date was not met.</summary>
    internal const string DatePassedLine = "Date passed: {0}.";

    /// <summary>The longest member key and intent key.</summary>
    internal const int KeyMaxLength = 200;

    private const char AttemptMark = '#';
    private const string Producer = "rules-right-notice";
    private const string VersionColumn = "versionnumber";

    private readonly IGenericEntityService _dataverse;
    private readonly IEngineEventCreator _creator;
    private readonly EngineEventWriter _writer;
    private readonly ReleaseRulesReader _releases;
    private readonly ContactUserRepresentation _people;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<RightNotice> _logger;

    public RightNotice(
        IGenericEntityService dataverse, IEngineEventCreator creator, EngineEventWriter writer, ReleaseRulesReader releases, ContactUserRepresentation people,
        IServiceScopeFactory scopes, ILogger<RightNotice> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _creator = creator ?? throw new ArgumentNullException(nameof(creator));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _releases = releases ?? throw new ArgumentNullException(nameof(releases));
        _people = people ?? throw new ArgumentNullException(nameof(people));
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Test seam: the kinds (production: <see cref="RightNoticeKinds.Declared"/>).</summary>
    internal RightNoticeKinds Kinds { get; init; } = RightNoticeKinds.Declared;

    /// <summary>Test seam: the release in force (production: <see cref="ReleaseRulesReader.ReadCurrentContentAsync"/>).</summary>
    internal Func<CancellationToken, Task<ReleaseContentRead>>? ReleaseSource { get; init; }

    /// <summary>How long the create, and what follows it, may take: they run on a token of their own.</summary>
    internal TimeSpan AfterWriteLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The member key of <paramref name="subject"/>, or null when it cannot be one: the subject's form, the attempt, or more than <see cref="KeyMaxLength"/> characters.</summary>
    internal static string? MemberKeyOf(RightNoticeKind kind, string? subject, int attempt = 1)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (subject is null || attempt < 1 || !SubjectForm().IsMatch(subject))
            return null;
        var key = BaseKeyOf(kind, subject);
        if (attempt > 1)
            key += AttemptMark + attempt.ToString(CultureInfo.InvariantCulture);
        return key.Length <= KeyMaxLength ? key : null;
    }

    /// <summary>Makes the notice, or says that it is there already, not wanted, or not to be made now (see the class remarks).</summary>
    internal async Task<RightNoticeResult> MakeAsync(EngineRunRoute route, RightNoticeRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(request);
        var result = await DecideAndMakeAsync(route, request, ct).ConfigureAwait(false);
        _logger.Log(result.Outcome is RightNoticeOutcome.Retry or RightNoticeOutcome.Refused ? LogLevel.Warning : LogLevel.Information,
            "[RULES-NOTICE] Notice {RuleKey} on right {RightId}, run {RunId}: {Outcome} ({Code}); Task {TaskId}, attempt {Attempt}, unassigned: {Unassigned}.",
            request.Kind?.RuleKey, request.RightId, route.RunId, result.Outcome, result.Code, result.TaskId, result.Attempt, result.IsUnassigned);
        return result;
    }

    private async Task<RightNoticeResult> DecideAndMakeAsync(EngineRunRoute route, RightNoticeRequest request, CancellationToken ct)
    {
        if (request.Kind is null || !Kinds.Contains(request.Kind))
            return Refused(KindNotListedCode);
        if (!route.IsKnown || request.SourceActionId == Guid.Empty || request.RightId == Guid.Empty || request.StillWanted is null
            || request.People?.Contains(Guid.Empty) == true || request.PassedDates is not { Count: <= 2 }
            || request.PeriodNumber is < 1 || request.PeriodNumber is null == request.Kind.Name.Contains(RightNoticeKinds.PeriodMark, StringComparison.Ordinal)
            || MemberKeyOf(request.Kind, request.Subject, request.Attempt) is not { } memberKey)
        {
            return Refused(InvalidRequestCode);
        }

        var found = await FindAsync(request, ct).ConfigureAwait(false);
        if (found.Code is not null)
            return found.IsFault ? Retry(found.Code) : Refused(found.Code);
        if (Answering(found.Tasks, request.Attempt) is { } there)
            return AlreadyThere(there);

        bool wanted;
        try
        {
            wanted = await request.StillWanted(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsFault(ex, ct))
        {
            return Fault(request, WantedUnreadableCode, ex);
        }

        if (!wanted)
            return new RightNoticeResult(RightNoticeOutcome.NotWanted);

        var (stamp, releaseCode) = await StampAsync(request, ct).ConfigureAwait(false);
        if (stamp is null)
            return Retry(releaseCode!);

        var (assignees, faulted) = await AssigneesAsync(request, ct).ConfigureAwait(false);
        if (faulted)
            return Retry(PeopleUnreadableCode);

        var intentKey = IntentId.Compute(request.SourceActionId.ToString("D"), request.Kind.RuleKey, 1, IntentKind.CreateTask, memberKey);
        var create = new EngineEventCreate(
            request.SourceActionId, request.RightId, intentKey, stamp, EngineConfirmationState.Confirmed, EngineConfidenceBand.Green)
        {
            Columns = ColumnsOf(request),
            MemberKey = memberKey,
            IsTask = true,
            Assignees = assignees,
        };
        // From here on the caller's own token is not used: a Task that is written is always followed by the look whether it is alone.
        ct.ThrowIfCancellationRequested();
        return await CreateOnceAsync(route, request, create).ConfigureAwait(false);
    }

    /// <summary>The one create, and what the answer of its claim means: made, there already, or a holder that is not this notice.</summary>
    private async Task<RightNoticeResult> CreateOnceAsync(EngineRunRoute route, RightNoticeRequest request, EngineEventCreate create)
    {
        using var making = new CancellationTokenSource(AfterWriteLimit);
        EngineEventCreateResult created;
        EngineClaimHolder? holder;
        try
        {
            created = await _creator.CreateAsync(route, create, request.CorrelationId, making.Token).ConfigureAwait(false);
            holder = created.Outcome == EngineEventCreateOutcome.ClaimHeld ? await _creator.FindClaimAsync(create.IntentKey, making.Token).ConfigureAwait(false) : null;
        }
        catch (Exception ex)
        {
            return Fault(request, CreateUnavailableCode, ex);
        }

        switch (created.Outcome)
        {
            case EngineEventCreateOutcome.Created when created.EventId is { } taskId:
                return await IsAloneAsync(route, request, taskId, create.IntentKey).ConfigureAwait(false) is { } notAlone
                    ? notAlone
                    : new RightNoticeResult(RightNoticeOutcome.Made, taskId) { IsOpen = true, Attempt = request.Attempt, IsUnassigned = create.Assignees!.Count == 0 };
            case EngineEventCreateOutcome.ClaimHeld when holder is null:
                return Retry(TasksUnreadableCode); // gone since
            case EngineEventCreateOutcome.ClaimHeld when !holder.Verified:
                _logger.LogWarning(RulesExecutionEvents.ClaimHolderUnverified,
                    "[RULES-NOTICE] Notice {RuleKey} on right {RightId}: its claim is held by row {HolderId}, which is not verified ({Code}).",
                    request.Kind.RuleKey, request.RightId, holder.EventId, ExecutorCodes.ClaimHolderUnverified);
                return Refused(ExecutorCodes.ClaimHolderUnverified);
            case EngineEventCreateOutcome.ClaimHeld when holder.RightId != request.RightId:
                return Refused(AnotherRightCode);
            case EngineEventCreateOutcome.ClaimHeld:
                return await MadeMeanwhileAsync(request, making.Token).ConfigureAwait(false);
            case EngineEventCreateOutcome.Refused:
                return Refused(created.Code ?? InvalidRequestCode);
            default:
                return Retry(created.Code ?? CreateUnavailableCode);
        }
    }

    /// <summary>
    /// Ends the notice as the engine, for the caller's reason, on the version the caller read (<see cref="EngineEventWriter.EndNoticeAsync"/>). No completion
    /// Action is recorded. The writer's answer is the caller's.
    /// </summary>
    internal async Task<EngineEventWriteResult> EndAsync(RightNoticeEnd end, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(end);
        if (end.Kind is null || !Kinds.Contains(end.Kind))
            return EngineEventWriteResult.Refused(KindNotListedCode);
        return await _writer.EndNoticeAsync(new EngineRunRoute(EngineRunKind.NoticeEnd, end.RunId),
            new EngineEventNoticeEnd(end.TaskId, end.Kind, end.RightId, end.Outcome, end.Reason, end.EndedOn, end.RowVersion), Kinds, ct).ConfigureAwait(false);
    }

    /// <summary>The right's Tasks of the request's subject (<see cref="TasksOfAsync"/>).</summary>
    /// <param name="ownToken">Whether <paramref name="ct"/> is this class's own, so that its end is a fault and never the caller's cancellation.</param>
    private Task<RightNoticeTasks> FindAsync(RightNoticeRequest request, CancellationToken ct, bool ownToken = false) =>
        ReadTasksAsync(request.RightId, request.Kind, request.Subject, ct, ownToken);

    /// <summary>
    /// The right's Tasks of <paramref name="kind"/>, about <paramref name="subject"/> or, when it is null, about any: of every attempt and Action, open or closed.
    /// A person's copy of one is not the engine's and is left out; a row of this application that is not verified is left out too, and the answer says so.
    /// </summary>
    internal Task<RightNoticeTasks> TasksOfAsync(Guid rightId, RightNoticeKind kind, string? subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return ReadTasksAsync(rightId, kind, subject, ct, ownToken: false);
    }

    private async Task<RightNoticeTasks> ReadTasksAsync(Guid rightId, RightNoticeKind kind, string? subject, CancellationToken ct, bool ownToken)
    {
        try
        {
            var query = new QueryExpression(EngineEventColumns.Table)
            {
                ColumnSet = new ColumnSet(
                    EngineRowSeal.With(EventStateColumns.StatusCode, EventStateColumns.StateCode, EngineEventColumns.ConfirmationState, VersionColumn)),
                NoLock = false,
            };
            query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, rightId);
            query.Criteria.AddCondition(EngineEventColumns.MemberKey, ConditionOperator.Like, BaseKeyOf(kind, subject ?? string.Empty) + "%");
            var answer = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            if (answer.MoreRecords)
                throw new InvalidOperationException("The right has more notices of one subject than one read returns.");

            var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (app == Guid.Empty)
                throw new InvalidOperationException("The application's own systemuser could not be read.");

            var tasks = new List<RightNoticeTask>();
            string? code = null;
            foreach (var row in answer.Entities)
            {
                // LIKE reads an underscore as any character and knows no case: the exact key is asked here.
                if (PartsOf(kind, row.GetAttributeValue<string>(EngineEventColumns.MemberKey)) is not { } key
                    || subject is not null && !string.Equals(key.Subject, subject, StringComparison.Ordinal))
                {
                    continue;
                }

                var verdict = EngineRowSeal.VerifyAndLog(row, app, _logger, "a notice on a right");
                if (verdict.IsSealReason)
                    code = TaskNotVerifiedCode;
                else if (verdict.Verified is { } own && RightNoticeKinds.IsNotice(own) && string.Equals(own.RuleKey, kind.RuleKey, StringComparison.Ordinal))
                    tasks.Add(new RightNoticeTask(own.EventId, key.Subject, key.Attempt, EngineTaskRow.IsOpenWork(row), EngineEventWriter.TryRowVersion(row, out var version) ? version : null));
            }

            return new RightNoticeTasks(tasks, code);
        }
        catch (Exception ex) when (ownToken || IsFault(ex, ct))
        {
            LogFault(kind, rightId, TasksUnreadableCode, ex);
            return new RightNoticeTasks([], TasksUnreadableCode, IsFault: true);
        }
    }

    /// <summary>The Task that answers the request: an open one, else the latest of the asked attempt or a later one. Null: none, so one may be made.</summary>
    private static RightNoticeTask? Answering(IReadOnlyList<RightNoticeTask> tasks, int attempt) =>
        tasks.Where(t => t.IsOpen || t.Attempt >= attempt)
            .OrderByDescending(t => t.IsOpen).ThenByDescending(t => t.Attempt).ThenBy(t => t.TaskId).FirstOrDefault();

    /// <summary>
    /// Null when the Task just made is the subject's only open one. Otherwise another Action made one at the same moment: this one is taken back, and the caller
    /// asks again and finds the other. Both may be taken back; two never stay. The look and the taking back each have a token of their own, so a look that ended
    /// without an answer still takes the Task back.
    /// </summary>
    private async Task<RightNoticeResult?> IsAloneAsync(EngineRunRoute route, RightNoticeRequest request, Guid taskId, string intentKey)
    {
        using var looking = new CancellationTokenSource(AfterWriteLimit);
        var again = await FindAsync(request, looking.Token, ownToken: true).ConfigureAwait(false);
        if (again.Code is null && !again.Tasks.Any(t => t.TaskId != taskId && (t.IsOpen || t.Attempt >= request.Attempt)))
            return null;

        var code = again.Code ?? MadeTwiceCode;
        using var releasing = new CancellationTokenSource(AfterWriteLimit);
        try
        {
            if (!await _creator.ReleaseClaimAsync(route, taskId, intentKey, releasing.Token).ConfigureAwait(false))
                _logger.LogError("[RULES-NOTICE] Task {TaskId} on right {RightId}, run {RunId}: not taken back ({Code}); a person must look.", taskId, request.RightId, route.RunId, code);
        }
        catch (Exception ex)
        {
            _logger.LogError("[RULES-NOTICE] Task {TaskId} on right {RightId}, run {RunId}: could not be taken back ({Code}, {ExceptionType}); a person must look.",
                taskId, request.RightId, route.RunId, code, ex.GetType().Name);
        }

        return Retry(code);
    }

    /// <summary>The answer when a verified row of the same right held the claim: the same Task, made meanwhile.</summary>
    private async Task<RightNoticeResult> MadeMeanwhileAsync(RightNoticeRequest request, CancellationToken ct)
    {
        var again = await FindAsync(request, ct, ownToken: true).ConfigureAwait(false);
        if (again.Code is not null)
            return again.IsFault ? Retry(again.Code) : Refused(again.Code);
        return Answering(again.Tasks, request.Attempt) is { } there ? AlreadyThere(there) : Retry(TasksUnreadableCode);
    }

    /// <summary>The stamp of a notice: the kind's key, version 1 and the release in force, which must have the Task type; or the code of why there is none.</summary>
    private async Task<(EngineEventStamp? Stamp, string? Code)> StampAsync(RightNoticeRequest request, CancellationToken ct)
    {
        ReleaseContentRead read;
        try
        {
            read = await (ReleaseSource ?? _releases.ReadCurrentContentAsync)(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsFault(ex, ct))
        {
            LogFault(request, ReleaseUnreadableCode, ex);
            return (null, ReleaseUnreadableCode);
        }

        if (read.State == ReleaseContentState.NotFound)
            return (null, NoReleaseCode);
        if (read.State != ReleaseContentState.Found || read.Content is null || read.Release is not { ReleaseId: { } releaseId, ContentHash: { } contentHash })
            return (null, ReleaseUnreadableCode);
        if (!read.Content.Catalog.TaskTypes.Any(t => string.Equals(t.Code, RightNoticeKinds.TypeCode, StringComparison.Ordinal)))
            return (null, TypeNotInReleaseCode);

        var stamp = new EngineEventStamp(request.Kind.RuleKey, RuleVersion, releaseId, contentHash) { OfficeTimeZone = request.OfficeTimeZone };
        return stamp.Problem() is null ? (stamp, null) : (null, ReleaseUnreadableCode);
    }

    /// <summary>
    /// The slots: of the caller's people, or of the engine's normal order when there are none, those who are one enabled person who can already read the right.
    /// </summary>
    private async Task<(IReadOnlyDictionary<TaskAssigneeSlot, Guid> Assignees, bool Faulted)> AssigneesAsync(RightNoticeRequest request, CancellationToken ct)
    {
        var assignees = new Dictionary<TaskAssigneeSlot, Guid>();
        try
        {
            var candidates = request.People is { Count: > 0 } given
                ? given
                : [.. (await EngineEventCreator.DecideAssigneesAsync(_dataverse, request.SourceActionId, roles: null, _logger, ct).ConfigureAwait(false)).Values];
            using var lease = new NotificationRecipientAccessLease(_scopes);
            foreach (var contact in candidates.Distinct())
            {
                if (assignees.Count == TaskAssigneeRoles.Slots.Count)
                    break;
                if (await MayReadAsync(lease, contact, request.RightId, ct).ConfigureAwait(false) is not { } mayRead)
                    return (assignees, true);
                if (mayRead)
                    assignees[TaskAssigneeRoles.Slots[assignees.Count].Slot] = contact;
            }

            return (assignees, false);
        }
        catch (Exception ex) when (IsFault(ex, ct))
        {
            LogFault(request, PeopleUnreadableCode, ex);
            return (assignees, true);
        }
    }

    /// <summary>Whether <paramref name="contact"/> is one enabled person who can read the right. Null: it could not be checked.</summary>
    private async Task<bool?> MayReadAsync(NotificationRecipientAccessLease lease, Guid contact, Guid right, CancellationToken ct)
    {
        var (user, outcome, fault) = await NotifyRecipients.SingleEnabledUserAsync(_people, contact, ct).ConfigureAwait(false);
        if (user is not { } person)
        {
            var unreadable = outcome == NotifyRecipients.Outcomes.Unreadable;
            _logger.LogInformation("[RULES-NOTICE] Contact {ContactId} is not given a notice on right {RightId} ({Outcome}, {ExceptionType}).",
                contact, right, outcome, fault?.GetType().Name ?? "none");
            return unreadable ? null : false;
        }

        switch (await NotificationOwnerRefusal.CheckRecipientAccessAsync(lease, _logger, Producer, person, EngineEventColumns.EngineRightTable, right, ct).ConfigureAwait(false))
        {
            case NotificationRecipientDecision.Allowed:
                return true;
            case NotificationRecipientDecision.Refused:
                _logger.LogInformation("[RULES-NOTICE] Contact {ContactId} is not given a notice on right {RightId}: they cannot read the right.", contact, right);
                return false;
            default:
                return null;
        }
    }

    private static Dictionary<string, object?> ColumnsOf(RightNoticeRequest request)
    {
        var columns = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [CreateTaskHandler.NameColumn] = NameOf(request.Kind, request.PeriodNumber),
            [CreateTaskHandler.TypeCodeColumn] = RightNoticeKinds.TypeCode,
            [PlanExecutor.DescriptionColumn] = DescriptionOf(request.Kind, request.PassedDates),
        };
        if (request.DueDate is { } due)
            columns[EventStateColumns.DueDate] = DataverseDateOnly.Format(due);
        if (request.FinalDate is { } final)
            columns[EngineEventColumns.FinalDueDate] = DataverseDateOnly.Format(final);
        return columns;
    }

    private static string NameOf(RightNoticeKind kind, int? period) =>
        kind.Name.Replace(RightNoticeKinds.PeriodMark, period?.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static string DescriptionOf(RightNoticeKind kind, IReadOnlyList<DateOnly> passed) =>
        string.Join(Environment.NewLine, passed.Distinct().Order().Select(d => string.Format(CultureInfo.InvariantCulture, DatePassedLine, HeldItemDates.Text(d))).Prepend(kind.Description));

    private static string BaseKeyOf(RightNoticeKind kind, string subject) => $"{RightNoticeKinds.MemberPrefix}{kind.Kind}:{subject}";

    /// <summary>What a notice of <paramref name="kind"/> is about, from its member key, or null when the key is not one of that kind.</summary>
    internal static string? SubjectOf(RightNoticeKind kind, string? memberKey)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return PartsOf(kind, memberKey)?.Subject;
    }

    /// <summary>The subject and the attempt <paramref name="memberKey"/> names, or null when it is not exactly a key of <paramref name="kind"/>.</summary>
    private static (string Subject, int Attempt)? PartsOf(RightNoticeKind kind, string? memberKey)
    {
        var start = BaseKeyOf(kind, string.Empty);
        if (memberKey is null || !memberKey.StartsWith(start, StringComparison.Ordinal))
            return null;
        var rest = memberKey[start.Length..];
        var mark = rest.IndexOf(AttemptMark, StringComparison.Ordinal);
        var subject = mark < 0 ? rest : rest[..mark];
        if (!SubjectForm().IsMatch(subject))
            return null;
        if (mark < 0)
            return (subject, 1);
        var number = rest.AsSpan(mark + 1);
        return number.Length > 0 && number[0] != '0' && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var attempt) && attempt > 1
            ? (subject, attempt)
            : null;
    }

    private static RightNoticeResult AlreadyThere(RightNoticeTask task) =>
        new(RightNoticeOutcome.AlreadyThere, task.TaskId) { IsOpen = task.IsOpen, Attempt = task.Attempt };

    private static RightNoticeResult Refused(string code) => new(RightNoticeOutcome.Refused, Code: code);

    private static RightNoticeResult Retry(string code) => new(RightNoticeOutcome.Retry, Code: code);

    private RightNoticeResult Fault(RightNoticeRequest request, string code, Exception ex)
    {
        LogFault(request, code, ex);
        return Retry(code);
    }

    private void LogFault(RightNoticeRequest request, string code, Exception ex) => LogFault(request.Kind, request.RightId, code, ex);

    private void LogFault(RightNoticeKind kind, Guid rightId, string code, Exception ex) =>
        _logger.LogWarning("[RULES-NOTICE] Notice {RuleKey} on right {RightId} not decided ({Code}, {ExceptionType}).", kind.RuleKey, rightId, code, ex.GetType().Name);

    private static bool IsFault(Exception ex, CancellationToken ct) => ex is not OperationCanceledException || !ct.IsCancellationRequested;

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SubjectForm();
}
