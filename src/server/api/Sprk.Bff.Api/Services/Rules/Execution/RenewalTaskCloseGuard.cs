using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405b (uac-r2 ruling 2026-12-22, on #4428): an engine renewal due or grace Task is completed only through the closure
/// route (<c>ClosureService</c>). Every other BFF path that sets a <c>sprk_event</c> to Completed asks this first and refuses such a Task with
/// <see cref="UseClosureRouteCode"/>: those paths write a status and nothing else, so the period's completion Action would never be recorded, IP would
/// never learn the period was paid, and the next period would never be planned.
/// </summary>
/// <remarks>
/// <para><b>Switch (uac-r2, 2026-12-22).</b> <see cref="IpRenewalsOptions"/>, the one <see cref="RaiseRenewalHandler"/> reads. Off: nothing is read and
/// nothing is refused, so completing a Task behaves exactly as before this check. Each caller hands over the options it was given; one that has none asks
/// as if the switch were on, so a path that forgets them is never the path that lets a renewal Task through.</para>
/// <para><b>Notices on a right (task 405d).</b> A Task that <c>RightNotice</c> made is refused too, with a code and words of its own, in both positions of the
/// switch: its close is recorded by the closure route only. While the switch is off, the row is read only once a kind of notice is declared.</para>
/// <para><b>Asked by.</b> The complete core (<c>EventsCapability.CompleteCoreAsync</c>: the REST route and the MCP tool), the External event PATCH,
/// and the generic update writers that can carry a status: the update core (playbook node, action seam), the output-mapping handler, the re-file core
/// (the Assistant's update tool and the browser's child routes) and the field-mapping push.</para>
/// <para><b>Which Task.</b> The stored stamps and member key (<see cref="RenewalTaskMember.IsDueOrGraceTask"/>), read app-only. A row that only looks
/// like a renewal Task is refused too. A person who first edits those columns natively can also complete the Task natively; either way there is no
/// closure record, so nothing counts it as paid.</para>
/// <para><b>After the access check.</b> A caller that has checked access asks <see cref="RefuseCompletionAsync"/>. A writer that leaves the check to
/// Dataverse passes the person's own read of the row: a row they cannot read is not refused here, so the write goes on and Dataverse answers it exactly as
/// before, and the refusal tells nobody that an unreadable Task is a renewal Task.</para>
/// <para><b>Fail closed.</b> A read fault, or no app-only reader, is <see cref="CheckUnavailableCode"/> (503). A missing row is not refused: the path
/// answers its own not-found.</para>
/// <para><b>Not covered</b> (#4428 keeps the general case): a renewal Task or a notice set to another status than Completed, and any other engine Task.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineEventRegardingLock"/> (the same callers, by column name:
/// it never sees a value) and the closure route. (2) Extension: the lock would have to refuse every status change, not only a completion. (3) Cost of
/// doing nothing: #4428, a renewal Task shown Completed whose next period is never planned.</para>
/// </remarks>
internal static class RenewalTaskCloseGuard
{
    /// <summary>The Task is a renewal due or grace Task: complete it on the closure route. HTTP 409.</summary>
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

    /// <summary>Whether the Task is a renewal Task could not be read; nothing was written. HTTP 503.</summary>
    internal const string CheckUnavailableCode = UseClosureRouteCode + ".check_unavailable";

    /// <summary>The title of an HTTP answer with <see cref="UseClosureRouteCode"/>.</summary>
    internal const string UseClosureRouteTitle = "Renewal task";

    /// <summary>The title of an HTTP answer with <see cref="CheckUnavailableCode"/>.</summary>
    internal const string CheckUnavailableTitle = "Renewal task check unavailable";

    private const string UseClosureRouteReason =
        "a renewal task is completed in the docket task list with Close, so that its payment is recorded and its next period is planned";

    /// <summary>
    /// The words for a renewal Task that names no source Action any more (Dataverse empties the lookup when the Action is deleted): the closure route refuses
    /// it too, so this never sends anyone there. The code stays <see cref="UseClosureRouteCode"/>.
    /// </summary>
    private const string ActionGoneReason =
        "this renewal task no longer names the Action it came from (deleted or removed), so it can't be closed any more; someone who may delete records can delete it";

    private const string CheckUnavailableReason = "whether this task may be completed here could not be checked; try again";

    /// <summary>
    /// Null when <paramref name="eventId"/> may be completed by the asking path (always, with nothing read, while <paramref name="renewals"/> is off and there
    /// is no kind of notice);
    /// otherwise the refusal, and nothing may be written. For a path that has already checked the caller's access to the row. The reason says where the Task
    /// is completed, or that it cannot be closed any more (<see cref="ActionIsGone"/>).
    /// </summary>
    /// <param name="notices">Test seam: the kinds of notice (null, production: <see cref="Outcomes.Events.RightNoticeKinds.Declared"/>).</param>
    internal static async Task<RecordOwnerResolution?> RefuseCompletionAsync(
        IGenericEntityService? appOnlyEntities, IOptions<IpRenewalsOptions>? renewals, Guid eventId, ILogger logger, CancellationToken ct,
        Outcomes.Events.RightNoticeKinds? notices = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        var renewalsOff = renewals is { Value.Enabled: false };
        if (renewalsOff && (notices ?? Outcomes.Events.RightNoticeKinds.Declared).IsEmpty)
            return null;

        bool actionGone, isNotice;
        try
        {
            if (appOnlyEntities is null)
                throw new InvalidOperationException("No app-only entity service is available to read the Task's stamps.");

            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet([.. RenewalTaskMember.StampColumns, EngineEventColumns.SourceAction]), TopCount = 1 };
            query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.Equal, eventId);
            var answer = await appOnlyEntities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The read of the Task's stamps gave no answer.");
            if (answer.Entities.FirstOrDefault() is not { } row)
                return null;

            // Task 405d: a notice is refused in both positions of the switch, whatever its kind; a renewal Task only while it is on.
            isNotice = EngineEventColumns.IsEngineStamped(row)
                       && Outcomes.Events.RightNoticeKinds.IsNoticeMember(row.GetAttributeValue<string>(EngineEventColumns.MemberKey));
            if (!isNotice && (renewalsOff || !RenewalTaskMember.IsDueOrGraceTask(row)))
                return null;
            actionGone = (row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id ?? Guid.Empty) == Guid.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(eventId, ex, logger);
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

    /// <summary>
    /// The same check for a generic update writer: null (nothing read) unless <paramref name="fields"/> sets a <c>sprk_event</c> to Completed.
    /// <paramref name="personCanRead"/> is the row read as the person the write runs as, for a writer that leaves the access check to Dataverse: false
    /// passes the write on, and Dataverse answers it. Null for a write that runs as nobody, or whose caller has read the row already.
    /// </summary>
    internal static async Task<RecordOwnerResolution?> RefuseUpdateAsync(
        IGenericEntityService? appOnlyEntities, IOptions<IpRenewalsOptions>? renewals, string? table, Guid recordId, IEnumerable<KeyValuePair<string, object?>> fields,
        Func<CancellationToken, Task<bool>>? personCanRead, ILogger logger, CancellationToken ct, Outcomes.Events.RightNoticeKinds? notices = null)
    {
        if (!SetsCompleted(table, fields)
            || await RefuseCompletionAsync(appOnlyEntities, renewals, recordId, logger, ct, notices).ConfigureAwait(false) is not { } refusal)
        {
            return null;
        }

        try
        {
            return personCanRead is null || await personCanRead(ct).ConfigureAwait(false) ? refusal : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(recordId, ex, logger);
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

    private static RecordOwnerResolution Unavailable(Guid eventId, Exception ex, ILogger logger)
    {
        logger.LogWarning("Completing {Entity} {RecordId} refused: whether it is a renewal Task could not be read ({ExceptionType}, {Code}). Nothing was written.",
            EngineEventColumns.Table, eventId, ex.GetType().Name, CheckUnavailableCode);
        return RecordOwnerResolution.Refused(CheckUnavailableCode, CheckUnavailableReason);
    }
}
