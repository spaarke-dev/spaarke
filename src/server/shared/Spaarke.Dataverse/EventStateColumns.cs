using System.Globalization;

namespace Spaarke.Dataverse;

/// <summary>
/// The one writer, among the BFF's typed routes, of <c>sprk_event</c>'s status triple (<c>statuscode</c>, <c>statecode</c>,
/// <c>sprk_completeddate</c>) and its due date (<c>sprk_duedate</c>, with the reschedule stamps) on an UPDATE (GitHub #3933, ADR-002:
/// one server-side owner per invariant). The generic pass-through writers (the chat update tool, the UpdateRecord seam, the email
/// proposal apply) are not routed here yet (a known limit, #4007). Every typed route that changes them builds its payload here and
/// keeps its own identity and checks: the complete core
/// (<c>DataverseWebApiService.UpdateEventStatusAsync</c>), the narrow due-date/assignee write (<c>EventDueAssigneeWrite</c>), the
/// External SPA event PATCH, and the communication task apply and undo.
/// </summary>
/// <remarks>
/// <para><b>The invariants it holds.</b> (1) A status is a value of the live option set and is written with the <c>statecode</c> it
/// belongs to (<see cref="EventStatusCode.GetStateCode"/>), except the reassign, which names <c>statuscode</c> alone because a
/// reassignable event is already Active. (2) A completion date is written with a move to Completed, never with another status.
/// (3) Every date is a Date Only value in the one shape the Web API accepts (<see cref="DataverseDateOnly.Format"/>). (4) A due-date
/// change carries its reschedule stamps (<c>sprk_rescheduleddate</c>, and <c>sprk_rescheduledby</c> when the actor's contact is known), so
/// no route moves a due date without recording it. The completion side effects that need the BFF (the caller's local completion date,
/// the Completed event log) are the BFF's <c>EventsCapability.CompletionDateForCallerAsync</c> and <c>EventsCapability.LogCompletionAsync</c>,
/// run by the complete core and the External SPA PATCH alike.</para>
/// <para><b>Not here.</b> A CREATE that sets these columns belongs to the create pipeline (the events create, the task action core, the
/// external and Do-lane creates): a new row has no transition and no reschedule. <c>tests/Spaarke.ArchTests/EventStateWriteOwnerGuardTests</c>
/// fails on a new hand-written writer of these columns outside this file and the reviewed create sites.</para>
/// <para><b>Why in <c>Spaarke.Dataverse</c>.</b> The complete core's PATCH is built in <c>DataverseWebApiService</c>, which cannot
/// reference the BFF; the BFF routes reference this library. Pure: no I/O.</para>
/// <para>§11: <i>Existing</i> — four hand-written builders (<c>DataverseWebApiService.BuildUpdateEventStatusPayload</c>,
/// <c>EventDueAssigneeWrite.BuildPatchJson</c>, <c>ExternalDataService.BuildEventUpdatePayload</c>,
/// <c>CommunicationCreateTaskApplyService.StatusMappings</c>), now callers of this one. <i>Extension</i> — <see cref="EventStatusCode"/>
/// holds the option set and stays the option set; the builders move here rather than into <c>Models.cs</c> so the guard can name one small
/// file as the owner. <i>Cost of doing nothing</i> — a completion or due-date rule added to one route is skipped on the others (#3933).</para>
/// </remarks>
public static class EventStateColumns
{
    /// <summary>The event's status reason, the status of record (D-28).</summary>
    public const string StatusCode = "statuscode";

    /// <summary>The event's state, always written with <see cref="StatusCode"/> (except the reassign).</summary>
    public const string StateCode = "statecode";

    /// <summary>The date the event was completed (Date Only).</summary>
    public const string CompletedDate = "sprk_completeddate";

    /// <summary>The event's due date (Date Only). Never <c>sprk_finalduedate</c> (D-27/D-63).</summary>
    public const string DueDate = "sprk_duedate";

    /// <summary>When the due date last changed (UTC, seconds): a reschedule stamp.</summary>
    public const string RescheduledDate = "sprk_rescheduleddate";

    /// <summary>Who last changed the due date: the contact lookup's NAVIGATION PROPERTY bind (case-sensitive, live 2026-10-09).</summary>
    public const string RescheduledByBind = "sprk_RescheduledBy@odata.bind";

    /// <summary>
    /// The columns this class is the only update writer of (#3933). The ArchTest guard reads this list; another set of owned
    /// <c>sprk_event</c> columns (the rules engine's stamps) is added to the guard as one more row, not here.
    /// </summary>
    public static IReadOnlyList<string> Owned { get; } = [StatusCode, StateCode, CompletedDate, DueDate];

    /// <summary>
    /// A status change: <see cref="StatusCode"/> and its paired <see cref="StateCode"/>, and <see cref="CompletedDate"/> when
    /// <paramref name="completedDate"/> is given (only with Completed).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The status is not in the live option set, or a completion date is given with a
    /// status other than Completed.</exception>
    public static void AddStatus(IDictionary<string, object?> body, int statusCode, DateOnly? completedDate = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        var state = EventStatusCode.GetStateCode(statusCode); // throws for a value outside the live option set
        if (completedDate.HasValue && statusCode != EventStatusCode.Completed)
            throw new ArgumentOutOfRangeException(nameof(completedDate), completedDate,
                "A completion date is written only with the Completed status.");

        body[StatusCode] = statusCode;
        body[StateCode] = state;
        if (completedDate is { } date)
            body[CompletedDate] = DataverseDateOnly.Format(date);
    }

    /// <summary>The status-change payload on its own (<see cref="AddStatus"/>): what the complete core PATCHes.</summary>
    public static Dictionary<string, object?> Status(int statusCode, DateOnly? completedDate = null)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal);
        AddStatus(body, statusCode, completedDate);
        return body;
    }

    /// <summary>
    /// Opens an event again: <see cref="StatusCode"/> Open with its <see cref="StateCode"/>, <see cref="CompletedDate"/> cleared, and
    /// <see cref="DueDate"/> = <paramref name="dueDate"/> with its reschedule stamps: the time, and no person. One caller: the daily renewal check, for the Task it made itself
    /// (<c>RenewalFindingTaskGuardTests</c>).
    /// </summary>
    /// <remarks>§11: (1) Existing: <see cref="AddStatus"/> and <see cref="AddDueDate"/>, both called here. (2) Extension: neither clears the
    /// completion date, which only a move back to open work does. (3) Cost of doing nothing: an event opened again would keep the day it was
    /// completed.</remarks>
    public static void AddOpenedAgain(IDictionary<string, object?> body, DateOnly dueDate, DateTimeOffset now)
    {
        AddStatus(body, EventStatusCode.Open);
        body[CompletedDate] = null;
        AddDueDate(body, dueDate, rescheduledByContactId: null, now);
        body[RescheduledByBind] = null; // no person moved it
    }

    /// <summary>
    /// The reassign's status: <see cref="StatusCode"/> = Reassigned alone. <see cref="StateCode"/> is not named: only open work is
    /// reassigned, and open work is Active, as Reassigned is.
    /// </summary>
    public static void AddReassignedStatus(IDictionary<string, object?> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        body[StatusCode] = EventStatusCode.Reassigned;
    }

    /// <summary>
    /// The completion date a person picked when a task was created already complete (the communication task apply, FR-E5). An
    /// update that MOVES an event to Completed uses <see cref="AddStatus"/>, which writes the date with the status.
    /// </summary>
    public static void AddCompletedDate(IDictionary<string, object?> body, DateOnly completedDate)
    {
        ArgumentNullException.ThrowIfNull(body);
        body[CompletedDate] = DataverseDateOnly.Format(completedDate);
    }

    /// <summary>
    /// A due-date change: <see cref="DueDate"/> (<see langword="null"/> clears it) with its reschedule stamps —
    /// <see cref="RescheduledDate"/> = <paramref name="now"/> in UTC, and <see cref="RescheduledByBind"/> when
    /// <paramref name="rescheduledByContactId"/> is a contact.
    /// </summary>
    public static void AddDueDate(IDictionary<string, object?> body, DateOnly? dueDate, Guid? rescheduledByContactId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);
        body[DueDate] = dueDate is { } due ? DataverseDateOnly.Format(due) : null;
        body[RescheduledDate] = now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        if (rescheduledByContactId is { } contact && contact != Guid.Empty)
            body[RescheduledByBind] = $"/contacts({contact:D})";
    }
}
