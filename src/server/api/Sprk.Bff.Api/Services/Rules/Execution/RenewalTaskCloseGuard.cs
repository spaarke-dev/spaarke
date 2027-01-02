using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405b (uac-r2 ruling 2026-12-22, on #4428): an engine renewal due or grace Task is completed only through the closure
/// route (<c>ClosureService</c>). Every other BFF path that sets a <c>sprk_event</c> to Completed asks this first and refuses such a Task with
/// <see cref="UseClosureRouteCode"/>: those paths write a status and nothing else, so the period's completion Action would never be recorded, IP would
/// never learn the period was paid, and the next period would never be planned. Any other engine Task whose type records an Action when it is completed is refused alike.
/// </summary>
/// <remarks>
/// <para><b>Switch (uac-r2, 2026-12-22).</b> <see cref="IpRenewalsOptions"/>, the one <see cref="RaiseRenewalHandler"/> reads. Off: no renewal due or grace
/// Task is refused, whatever its type records. Each caller hands over the options it was given; one that has none asks
/// as if the switch were on, so a path that forgets them is never the path that lets a renewal Task through.</para>
/// <para><b>Notices on a right (task 405d).</b> A Task that <c>RightNotice</c> made is refused too, with a code and words of its own, in both positions of the
/// switch: its close is recorded by the closure route only.</para>
/// <para><b>Any other engine Task (#4428).</b> Refused, in both positions of the switch, when its Task type records an Action on completion in the release in force. Read as the
/// closure route reads it: the same release (<see cref="ClosureReleaseInForce"/>) and the same decision (<see cref="CompletionActionEnqueuer.RecordsAnAction"/>), for the outcome Completed,
/// the only one whose status is the one these paths write (<see cref="EngineEventWriter.ClosureStatusFor"/>). A type that records none, or that the release does not know, is not
/// refused. A Task without a type is refused and no release in force is <see cref="CheckUnavailableCode"/>: the closure route completes neither. The release is read for a row that
/// carries the engine's stamps only, whether or not its seal holds (<see cref="EngineRowSeal"/>): a person's Task costs the one row read. The Task type is taken as the row has it.</para>
/// <para><b>Held items.</b> A row without a Task type whose <see cref="EngineEventColumns.ConfirmationState"/> is <see cref="EngineConfirmationState.Pending"/> is an item held for a person
/// (<c>PlanExecutor.HeldItemColumns</c>), not a Task: it is not refused, and the release is not read for it. With a Task type it is judged by the type. A renewal due or grace member key
/// and a notice member key are answered as above, whatever the confirmation state.</para>
/// <para><b>Asked by.</b> The complete core (<c>EventsCapability.CompleteCoreAsync</c>: the REST route and the MCP tool), the External event PATCH,
/// and the generic update writers that can carry a status: the update core (playbook node, action seam), the output-mapping handler, the re-file core
/// (the Assistant's update tool and the browser's child routes) and the field-mapping push.</para>
/// <para><b>Which Task.</b> The stored stamps and member key (<see cref="RenewalTaskMember.IsDueOrGraceTask"/>), read app-only. A row that only looks
/// like a renewal Task is refused too. A person who first edits those columns natively can also complete the Task natively; either way there is no
/// closure record, so nothing counts it as paid.</para>
/// <para><b>After the access check.</b> A caller that has checked access asks <see cref="RefuseCompletionAsync"/>. A writer that leaves the check to
/// Dataverse passes the person's own read of the row: a row they cannot read is not refused here, so the write goes on and Dataverse answers it exactly as
/// before, and the refusal tells nobody that an unreadable Task is a renewal Task.</para>
/// <para><b>Fail closed.</b> A fault of the row's or the release's read, no app-only reader, or no release reader is <see cref="CheckUnavailableCode"/> (503). A missing row is
/// not refused: the path answers its own not-found.</para>
/// <para><b>Not asked by.</b> The closure route, what finishes an interrupted close (<c>TaskCloseFinisher</c>) and the engine's own writes: they write through
/// <see cref="EngineEventWriter"/>.</para>
/// <para><b>Not covered.</b> A Task set to another status than Completed; a close made directly in Dataverse; the other open Tasks of its closure group, when the type records no Action
/// and the Task is completed on one of these paths.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineEventRegardingLock"/> (the same callers, by column name:
/// it never sees a value) and the closure route. (2) Extension: the lock would have to refuse every status change, not only a completion. (3) Cost of
/// doing nothing: #4428 requires that the completion of such a Task starts its next steps.</para>
/// </remarks>
internal static class RenewalTaskCloseGuard
{
    /// <summary>The Task is a renewal due or grace Task, or an engine Task whose type records an Action when it is completed: complete it on the closure route. HTTP 409.</summary>
    internal const string UseClosureRouteCode = "rules.close.use_closure_route";

    /// <summary>
    /// Task 405d: the Task is a notice on a right (<see cref="Outcomes.Events.RightNotice"/>): complete it on the closure route, whose close is recorded. HTTP
    /// 409. It starts with <see cref="UseClosureRouteCode"/>, so a caller that sorts refusals by that code sorts this one with them.
    /// </summary>
    internal const string UseClosureRouteNoticeCode = UseClosureRouteCode + ".notice";

    /// <summary>The title of an HTTP answer with <see cref="UseClosureRouteNoticeCode"/>.</summary>
    internal const string UseClosureRouteNoticeTitle = "Task closed in the docket";

    private const string NoticeReason = "this task is completed in the docket task list with Close, so that its close is recorded";

    private const string NoticeActionGoneReason =
        "this task no longer names the Action it came from (deleted or removed), so it can't be closed any more; someone who may delete records can delete it";

    /// <summary>Whether the Task must be completed on the closure route could not be read; nothing was written. HTTP 503.</summary>
    internal const string CheckUnavailableCode = UseClosureRouteCode + ".check_unavailable";

    /// <summary>The title of an HTTP answer with <see cref="UseClosureRouteCode"/> for a renewal Task.</summary>
    internal const string UseClosureRouteTitle = "Renewal task";

    /// <summary>The title of an HTTP answer with <see cref="UseClosureRouteCode"/> for any other engine Task (#4428).</summary>
    internal const string UseClosureRouteTaskTitle = "Task can't be completed here";

    /// <summary>The title of an HTTP answer with <see cref="CheckUnavailableCode"/>.</summary>
    internal const string CheckUnavailableTitle = "Task check unavailable";

    private const string UseClosureRouteReason =
        "a renewal task is completed in the docket task list with Close, so that its payment is recorded and its next period is planned";

    /// <summary>
    /// The words for a renewal Task that names no source Action any more (Dataverse empties the lookup when the Action is deleted): the closure route refuses
    /// it too, so this never sends anyone there. The code stays <see cref="UseClosureRouteCode"/>.
    /// </summary>
    private const string ActionGoneReason =
        "this renewal task no longer names the Action it came from (deleted or removed), so it can't be closed any more; someone who may delete records can delete it";

    /// <summary>#4428: the words for an engine Task whose type records an Action when it is completed. They name neither the Action nor the rule nor the release.</summary>
    private const string TaskReason = "this task is completed in the docket task list with Close, so that its next steps are started";

    /// <summary>#4428: the words for an engine Task without a Task type: the closure route refuses it too, so this never sends anyone there.</summary>
    private const string NoTaskTypeReason = "this task has no task type, so it can't be completed";

    private const string CheckUnavailableReason = "whether this task may be completed here could not be checked; try again";

    /// <summary>
    /// Null when <paramref name="eventId"/> may be completed by the asking path;
    /// otherwise the refusal, and nothing may be written. For a path that has already checked the caller's access to the row. The reason says where the Task
    /// is completed, or that it cannot be closed any more (<see cref="ActionIsGone"/>).
    /// </summary>
    /// <param name="releases">The release in force, as the closure route reads it. Null: an engine Task that needs it is <see cref="CheckUnavailableCode"/>.</param>
    internal static async Task<RecordOwnerResolution?> RefuseCompletionAsync(
        IGenericEntityService? appOnlyEntities, IOptions<IpRenewalsOptions>? renewals, ClosureReleaseInForce? releases, Guid eventId, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(logger);
        bool actionGone, isNotice, isRenewal;
        try
        {
            if (appOnlyEntities is null)
                throw new InvalidOperationException("No app-only entity service is available to read the Task's stamps.");

            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet([.. RenewalTaskMember.StampColumns, EngineEventColumns.SourceAction, EngineEventColumns.ConfirmationState, EngineEventRegardingLock.TypeCodeColumn]), TopCount = 1 };
            query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.Equal, eventId);
            var answer = await appOnlyEntities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The read of the Task's stamps gave no answer.");
            if (answer.Entities.FirstOrDefault() is not { } row)
                return null;

            // #4428: only a row with the engine's stamps goes on, so a person's Task costs no read of the release. Whether the seal holds is not asked: a Task whose seal
            // holds and one whose seal cannot be verified are answered alike.
            if (!EngineEventColumns.IsEngineStamped(row))
                return null;

            // Task 405d: a notice is refused in both positions of the switch, whatever its kind; a renewal Task only while it is on.
            isNotice = RightNoticeKinds.IsNoticeMember(row.GetAttributeValue<string>(EngineEventColumns.MemberKey));
            isRenewal = !isNotice && RenewalTaskMember.IsDueOrGraceTask(row);
            if (isRenewal && renewals is { Value.Enabled: false })
                return null;
            actionGone = (row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id ?? Guid.Empty) == Guid.Empty;

            if (!isNotice && !isRenewal)
            {
                var typeCode = row.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn);

                // A row without a Task type that awaits a person's confirmation is a held item (PlanExecutor.HeldItemColumns), not a Task: it is not refused, and no release is read for it.
                if (string.IsNullOrWhiteSpace(typeCode)
                    && row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value == (int)EngineConfirmationState.Pending)
                    return null;

                // As the closure route answers it: no release in force first, then a Task without a Task type.
                if (releases is null)
                    throw new InvalidOperationException("No reader of the release in force is available.");
                if (await releases.ReadAsync(ct).ConfigureAwait(false) is not { } release)
                    return Unavailable(eventId, "no release in force", logger);
                if (string.IsNullOrWhiteSpace(typeCode))
                    return TaskRefused(eventId, actionGone ? NoticeActionGoneReason : NoTaskTypeReason, logger);
                return CompletionActionEnqueuer.RecordsAnAction(eventId, typeCode, ContentCompletionOutcome.Completed, release.Catalog)
                    ? TaskRefused(eventId, actionGone ? NoticeActionGoneReason : TaskReason, logger)
                    : null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(eventId, ex.GetType().Name, logger);
        }

        if (isNotice)
        {
            logger.LogInformation("Completing {Entity} {RecordId} refused: a notice on a right is completed on the closure route ({Code}). Nothing was written.",
                EngineEventColumns.Table, eventId, UseClosureRouteNoticeCode);
            return RecordOwnerResolution.Refused(UseClosureRouteNoticeCode, actionGone ? NoticeActionGoneReason : NoticeReason);
        }

        logger.LogInformation("Completing {Entity} {RecordId} refused: a renewal due or grace Task is completed on the closure route ({Code}). Nothing was written.",
            EngineEventColumns.Table, eventId, UseClosureRouteCode);
        return RecordOwnerResolution.Refused(UseClosureRouteCode, actionGone ? ActionGoneReason : UseClosureRouteReason);
    }

    /// <summary>Whether <paramref name="refusal"/> says that the Task cannot be closed any more, for a path that words its own answer.</summary>
    internal static bool ActionIsGone(RecordOwnerResolution refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal.Reason is ActionGoneReason or NoticeActionGoneReason;
    }

    /// <summary>Whether <paramref name="refusal"/> says that the Task has no Task type, for a path that words its own answer.</summary>
    internal static bool HasNoTaskType(RecordOwnerResolution refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal.Reason == NoTaskTypeReason;
    }

    /// <summary>
    /// #4428: whether a refusal with <paramref name="code"/> and <paramref name="reason"/> is about an engine Task that is neither a renewal due or grace Task nor a notice, whose title and
    /// words do not speak of a renewal. The code alone does not tell: both carry <see cref="UseClosureRouteCode"/>.
    /// </summary>
    internal static bool IsAnotherTask(string? code, string? reason) =>
        code == UseClosureRouteCode && (reason is TaskReason or NoTaskTypeReason or NoticeActionGoneReason);

    /// <summary>
    /// The same check for a generic update writer: null (nothing read) unless <paramref name="fields"/> sets a <c>sprk_event</c> to Completed.
    /// <paramref name="personCanRead"/> is the row read as the person the write runs as, for a writer that leaves the access check to Dataverse: false
    /// passes the write on, and Dataverse answers it. Null for a write that runs as nobody, or whose caller has read the row already.
    /// </summary>
    internal static async Task<RecordOwnerResolution?> RefuseUpdateAsync(
        IGenericEntityService? appOnlyEntities, IOptions<IpRenewalsOptions>? renewals, ClosureReleaseInForce? releases, string? table, Guid recordId,
        IEnumerable<KeyValuePair<string, object?>> fields, Func<CancellationToken, Task<bool>>? personCanRead, ILogger logger, CancellationToken ct)
    {
        if (!SetsCompleted(table, fields)
            || await RefuseCompletionAsync(appOnlyEntities, renewals, releases, recordId, logger, ct).ConfigureAwait(false) is not { } refusal)
        {
            return null;
        }

        try
        {
            return personCanRead is null || await personCanRead(ct).ConfigureAwait(false) ? refusal : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(recordId, ex.GetType().Name, logger);
        }
    }

    /// <summary>
    /// The row read as <paramref name="person"/>, for <see cref="RefuseUpdateAsync"/>: false when Dataverse says they cannot read it or it is not there; a
    /// fault throws. Null when the write runs as nobody.
    /// </summary>
    internal static Func<CancellationToken, Task<bool>>? AsPerson(
        Communication.IImpersonatedCommunicationQuery? query, IGenericEntityService? entities, Guid? person, string table, Guid recordId)
    {
        if (OwnedChildWrite.PersonStoredRowReader(query, entities, person, table, recordId) is not { } read)
            return null;

        return async ct =>
        {
            var row = await read(ct).ConfigureAwait(false);
            return CanRead(row.Value is not null ? StatusCodes.Status200OK : row.Status);
        };
    }

    /// <summary>What a read as the person answered: true for a row, false for 403 or 404; any other status throws (unknown, so the write is refused).</summary>
    internal static bool CanRead(int status) => status switch
    {
        StatusCodes.Status200OK => true,
        StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound => false,
        _ => throw new InvalidOperationException("The row could not be read as the person."),
    };

    /// <summary>What a throwing writer throws for <paramref name="refusal"/> (its existing contract): the code, and words that name no record.</summary>
    internal static RecordOwnerUnresolvedException UpdateRefused(string table, RecordOwnerResolution refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return new RecordOwnerUnresolvedException(table, refusal.RefusalCode!, $"The {table} was not updated: {refusal.Reason} ({refusal.RefusalCode}).");
    }

    /// <summary>Whether <paramref name="fields"/> sets a <c>sprk_event</c>'s <c>statuscode</c>, in any key form, to Completed. Pure.</summary>
    internal static bool SetsCompleted(string? table, IEnumerable<KeyValuePair<string, object?>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return string.Equals(table?.Trim(), EngineEventColumns.Table, StringComparison.OrdinalIgnoreCase)
               && fields.Any(f => !string.IsNullOrWhiteSpace(f.Key)
                                  && string.Equals(SecureRootInheritance.NormalizeColumn(f.Key).Trim(), EventStateColumns.StatusCode, StringComparison.OrdinalIgnoreCase)
                                  && IsCompleted(f.Value));
    }

    /// <summary>The members of a JSON update body, for <see cref="RefuseUpdateAsync"/>. Reads the body only when it can matter.</summary>
    internal static IReadOnlyList<KeyValuePair<string, object?>> FieldsOf(string? table, string jsonBody)
    {
        if (!string.Equals(table?.Trim(), EngineEventColumns.Table, StringComparison.OrdinalIgnoreCase))
            return [];
        using var body = JsonDocument.Parse(jsonBody);
        return body.RootElement.EnumerateObject().Select(p => new KeyValuePair<string, object?>(p.Name, p.Value.Clone())).ToList();
    }

    /// <summary>Null (a clear) and another number are not Completed; a value of a kind no status is written as counts as Completed (fail closed).</summary>
    private static bool IsCompleted(object? value) => value switch
    {
        null => false,
        OptionSetValue option => option.Value == EventStatusCode.Completed,
        JsonElement { ValueKind: JsonValueKind.Null } => false,
        JsonElement { ValueKind: JsonValueKind.Number or JsonValueKind.String } element => IsCompleted(element.ToString()),
        int or long or short or byte or decimal or double => Convert.ToDecimal(value, CultureInfo.InvariantCulture) == EventStatusCode.Completed,
        string text => !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) || number == EventStatusCode.Completed,
        _ => true,
    };

    private static RecordOwnerResolution TaskRefused(Guid eventId, string reason, ILogger logger)
    {
        logger.LogInformation("Completing {Entity} {RecordId} refused: an engine Task that only the closure route completes ({Code}). Nothing was written.",
            EngineEventColumns.Table, eventId, UseClosureRouteCode);
        return RecordOwnerResolution.Refused(UseClosureRouteCode, reason);
    }

    private static RecordOwnerResolution Unavailable(Guid eventId, string why, ILogger logger)
    {
        logger.LogWarning("Completing {Entity} {RecordId} refused: whether only the closure route completes it could not be read ({Why}, {Code}). Nothing was written.",
            EngineEventColumns.Table, eventId, why, CheckUnavailableCode);
        return RecordOwnerResolution.Refused(CheckUnavailableCode, CheckUnavailableReason);
    }
}
