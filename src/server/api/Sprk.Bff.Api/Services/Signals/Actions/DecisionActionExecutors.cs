using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Events;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Services.Signals.Actions;

// =====================================================================================================================
// The decision action executors (ontology platform R1 task 044; spec FR-52, FR-61; D-18, D-19, D-27, D-29, D-54, D-55).
//
// One executor per catalog action that the commit route (task 043) calls; send-budget-inquiry adapts task 070's executor and
// assign-work goes through task 046's create (both registered by task 043). They are INTERNAL SERVICES, not routes. Each one:
//   * refuses BEFORE it writes when the signed-in caller lacks the right (the outcome is Refused and nothing was written);
//   * performs exactly its write, through the shipped core for that table, as the caller;
//   * returns the written record ids so the commit route can list them in the Decision Record's steps and follow-ons.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11), for the whole file.
//   Existing: the events complete handler, the child-records create/update cores, CommunicationService.SendAsync and the
//     events due-date/assignee write (DecisionRouteCores), plus OntologyWriterDataverseClient for the one write that has no
//     route (the budget revision).
//   Extension: yes, every executor but ReviseBudget is a thin adapter over one of those (CreateBudget, task 161, over the child-records create). Revise budget has no existing path
//     (#26): nothing creates sprk_budgetrevision, and the writer identity is the only one granted Create on it (task 008).
//   Cost of doing nothing: Path B's own remedy cannot be recorded, the Do lane cannot run inside a decision, and Next steps
//     stay browser-created after a record that can no longer list them (#23).
// =====================================================================================================================

/// <summary>How an executor ended.</summary>
public enum DecisionActionStatus
{
    /// <summary>The write happened. <see cref="DecisionActionOutcome.Written"/> lists what was written.</summary>
    Done,

    /// <summary>NOTHING was written: bad input, a missing right, an unsupported subject, or the core refused first.</summary>
    Refused,

    /// <summary>A write was attempted and did not complete cleanly. <see cref="DecisionActionOutcome.Written"/> lists the
    /// records CONFIRMED to have landed (the budget revision when the amount was refused);
    /// <see cref="DecisionActionOutcome.PossiblyWritten"/> lists those whose write got no clear answer (a 5xx, a timeout or a
    /// transport failure after the request was sent). The commit route reports both; it never retries with another identity.</summary>
    Failed,
}

/// <summary>Ontology task 191 (D-223): what is known about a message a <see cref="DecisionActionStatus.Failed"/> step did not finish
/// sending. Only the budget inquiry reports it (its service request landed before the send).</summary>
public enum DecisionSendFailure
{
    /// <summary>The message provably did not go out: sending it once more cannot deliver it twice.</summary>
    NotSent,

    /// <summary>The message may have gone out (a 5xx, a 408, a timeout, a cancellation or a transport fault after it left).</summary>
    Unknown,
}

/// <summary>Whose identity wrote a record (#4478): a commit answer names a record to a narrowed caller (<see cref="NarrowedCaller"/>) only
/// when that caller's own token wrote it (<see cref="DecisionCommitAnswer"/>). The numbers are stored with a commit's outcome; never reuse one.</summary>
public enum DecisionRefWriter
{
    /// <summary>Not stated: withheld from a narrowed caller, as <see cref="Application"/> is. The default, so a new executor starts here.</summary>
    Unknown = 0,

    /// <summary>The signed-in caller's own token (<c>IDataverseUserClient</c>).</summary>
    Caller = 1,

    /// <summary>The BFF's application identity, whatever was checked as the caller first.</summary>
    Application = 2,
}

/// <summary>A record an executor wrote.</summary>
public sealed record DecisionRecordRef(string Entity, Guid Id)
{
    /// <summary>Who wrote it, stated where the ref is created and never derived from <see cref="Entity"/>. Not serialized: the commit's
    /// stored outcome carries it on <see cref="DecisionCommitRef.Writer"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DecisionRefWriter Writer { get; init; }
}

/// <summary>The core record a Signal groups under, which Next steps are filed under.</summary>
/// <param name="Entity">Its logical name; one of <c>CoreAncestorResolver.CoreRecordEntities</c>.</param>
/// <param name="Id">Its id.</param>
/// <param name="RecordTypeRefId">The <c>sprk_recordtype_ref</c> row the Signal names (<c>sprk_corerecordtype</c>), for the
/// ADR-024 type field.</param>
/// <param name="Name">Its display name, for the ADR-024 name field.</param>
public sealed record DecisionCoreRecord(string Entity, Guid Id, Guid? RecordTypeRefId = null, string? Name = null);

/// <summary>What the commit route hands an executor.</summary>
/// <param name="Http">The request the decision arrived on: every write is authorized and attributed to its caller.</param>
/// <param name="SignalId">The Signal being resolved.</param>
/// <param name="Subject">The Signal's subject, the item a Do action acts on (an event, a To Do, a work assignment).</param>
/// <param name="Core">The core record the Signal groups under; null for a no-core Do item (D-35).</param>
/// <param name="MatterId">The Signal's grouping matter; null when it has none.</param>
/// <param name="Parameters">The wizard's answers, keyed by the catalog's parameter codes.</param>
/// <param name="Landed">Ontology task 191 (D-223): on a resume, the records an earlier attempt of THIS step confirmed (the budget
/// inquiry's service request, from the route's stored step); null on a first attempt. Never from the request body.</param>
/// <param name="ReviewId">spaarke-intake-pipeline-r1 task 016 review: the review id the commit route is carrying out (the same id on a
/// retry of the same review, a new one for a new review), so an executor whose write can land and still time out can tell a retry of
/// ITS OWN step from a second decision. <see cref="Guid.Empty"/> when the caller is not the commit route. Identity only: the route's
/// semantics are unchanged.</param>
public sealed record DecisionActionRequest(
    HttpContext Http,
    Guid SignalId,
    DecisionRecordRef? Subject,
    DecisionCoreRecord? Core,
    Guid? MatterId,
    IReadOnlyDictionary<string, string?> Parameters,
    IReadOnlyList<DecisionRecordRef>? Landed = null,
    Guid ReviewId = default)
{
    public string? Param(string code) =>
        Parameters.TryGetValue(code, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}

/// <summary>An executor's answer.</summary>
/// <param name="SendFailure">Ontology task 191 (D-223): set only on a <see cref="DecisionActionStatus.Failed"/> step whose message did
/// not finish sending: whether it provably did not go out, or may have.</param>
public sealed record DecisionActionOutcome(
    string Code,
    DecisionActionStatus Status,
    IReadOnlyList<DecisionRecordRef> Written,
    string? ReasonCode = null,
    string? Detail = null,
    IReadOnlyList<DecisionRecordRef>? PossiblyWrittenRecords = null,
    string? Warning = null,
    DecisionSendFailure? SendFailure = null)
{
    /// <summary>DI-195 (#3617): further commit warnings of a finished step, after <see cref="Warning"/> (which stays the first). Server-side
    /// only: the step's JSON still carries the one <see cref="Warning"/>; the commit result's flat <c>warnings</c> list carries them all.</summary>
    internal IReadOnlyList<string>? AlsoWarnings { get; init; }

    /// <summary>Records whose write got no clear answer (5xx, timeout, transport failure): they MAY have changed. Empty unless
    /// <see cref="DecisionActionStatus.Failed"/>.</summary>
    public IReadOnlyList<DecisionRecordRef> PossiblyWritten => PossiblyWrittenRecords ?? [];

    /// <summary>Task 240: the exception behind a refusal that could not be answered (<see cref="DecisionExec.CheckFault"/>), carried to the
    /// commit route for its log only. Never mapped to a result: its text can carry record content.</summary>
    internal Exception? Fault { get; init; }

    public static DecisionActionOutcome Done(string code, params DecisionRecordRef[] written) =>
        new(code, DecisionActionStatus.Done, written);

    public static DecisionActionOutcome Refused(string code, string reasonCode, string detail) =>
        new(code, DecisionActionStatus.Refused, [], reasonCode, detail);

    /// <param name="written">Confirmed to have landed.</param>
    /// <param name="possiblyWritten">Sent, but without a clear answer.</param>
    public static DecisionActionOutcome Failed(
        string code, string reasonCode, string detail,
        IReadOnlyList<DecisionRecordRef>? written = null, IReadOnlyList<DecisionRecordRef>? possiblyWritten = null) =>
        new(code, DecisionActionStatus.Failed, written ?? [], reasonCode, detail, possiblyWritten);
}

/// <summary>#5004, #5028: Dataverse did not answer a question about the caller's rights or who the caller is, so the action is refused as "could not be checked", never as a
/// missing right. Carries no id, record content or inner exception: it is logged.</summary>
internal sealed class CallerCheckNotAnsweredException()
    : Exception("Dataverse did not answer a question about the caller.");

/// <summary>Stable reason codes an executor outcome carries.</summary>
public static class DecisionActionReasons
{
    public const string InvalidParameter = "decision.action.invalid_parameter";
    public const string SubjectUnsupported = "decision.action.subject_unsupported";
    public const string NotAuthorized = "decision.action.not_authorized";
    public const string NotFound = "decision.action.not_found";
    public const string InvalidState = "decision.action.invalid_state";
    public const string Conflict = "decision.action.conflict";
    public const string WriteFailed = "decision.action.write_failed";
    public const string RecipientUnresolved = "decision.action.recipient_unresolved";
    public const string BudgetNotOnMatter = "decision.action.budget_not_on_matter";
    public const string CallerUnresolved = "decision.action.caller_unresolved";
    public const string OwnerUnresolved = "decision.action.owner_unresolved";

    /// <summary>The revision was written by the writer but the signed-in user could not write the budget amount (D-55).</summary>
    public const string BudgetAmountNotWritten = "decision.action.budget_amount_not_written";

    /// <summary>spaarke-intake-pipeline-r1 task 017 (ADR-032): the action's kill switch is off (the intake run's harness switch). The commit
    /// route answers 503 and writes nothing.</summary>
    public const string Disabled = "decision.action.disabled";
}

/// <summary>One decision action's executor. Its <see cref="Code"/> is a catalog code.</summary>
public interface IDecisionActionExecutor
{
    string Code { get; }

    /// <summary>
    /// Every refusal <see cref="ExecuteAsync"/> could give BEFORE it writes, with NO write: null means "would proceed"; otherwise
    /// the same <see cref="DecisionActionStatus.Refused"/> outcome <see cref="ExecuteAsync"/> would return. The commit route
    /// runs it for every action of a decision before it executes the first, so a refusal never lands after another action's
    /// write. A write can still fail afterwards (a race, a fault); that is <see cref="DecisionActionStatus.Failed"/>.
    /// </summary>
    Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct);

    /// <summary>Runs <see cref="PreflightAsync"/> first, returning its refusal; otherwise performs the write.</summary>
    Task<DecisionActionOutcome> ExecuteAsync(DecisionActionRequest request, CancellationToken ct);
}

/// <summary>
/// The executors by catalog code. Built from DI; refuses to build when an executor names a code that is not in the closed
/// catalog or two executors claim one code, so a typo cannot silently drop an action.
/// </summary>
public sealed class DecisionActionExecutors
{
    private readonly Dictionary<string, IDecisionActionExecutor> _byCode = new(StringComparer.Ordinal);

    public DecisionActionExecutors(IEnumerable<IDecisionActionExecutor> executors)
    {
        foreach (var executor in executors)
        {
            if (!DecisionActionCatalog.TryGet(executor.Code, out _))
            {
                throw new InvalidOperationException($"Decision executor '{executor.GetType().Name}' names '{executor.Code}', which is not in the action catalog.");
            }

            if (!_byCode.TryAdd(executor.Code, executor))
            {
                throw new InvalidOperationException($"Two decision executors claim the code '{executor.Code}'.");
            }
        }
    }

    public bool TryGet(string? code, out IDecisionActionExecutor executor)
    {
        if (code is not null && _byCode.TryGetValue(code, out var found))
        {
            executor = found;
            return true;
        }

        executor = null!;
        return false;
    }

    /// <summary>Catalog codes with no executor registered: empty when the set is complete. Task 043 registered the last two (the
    /// inquiry adapter and Assign Work), so every catalog action has one.</summary>
    public IReadOnlyList<string> MissingCodes() =>
        DecisionActionCatalog.All.Select(a => a.Code).Where(c => !_byCode.ContainsKey(c)).ToList();
}

/// <summary>Shared parsing and rights helpers; no executor re-implements either.</summary>
internal static class DecisionExec
{
    // Entity SET names, read from live metadata (describe "Collection Name", spaarkedev1, 2026-10-09). Never a pluralized
    // logical name: a wrong set fails closed as a denial indistinguishable from "no access".
    internal const string BudgetSet = "sprk_budgets";
    internal const string EventSet = "sprk_events";
    internal const string TodoSet = "sprk_todos";
    internal const string WorkAssignmentSet = "sprk_workassignments";
    internal const string ContactSet = "contacts";
    internal const string EventTypeRefSet = EventTypeRef.EntitySet;

    /// <summary>Task 240: what a step answers when its own check could not be run (a read faulted or timed out). Step-scoped: when an
    /// earlier step already landed, this text is also the stored failure's detail, so it never says "nothing was done".</summary>
    internal const string CheckFaultDetail = "This action could not be checked right now, so it was not carried out.";

    /// <summary>
    /// Task 240: an executor's own pre-write check threw (a read timed out or faulted). Nothing was written by this step, so it is a
    /// refusal that could not be answered (<see cref="DecisionCommitReasons.StepFailed"/>, which the commit route answers 503 like a
    /// faulted route preflight), not a Failed step that "may have been applied". The exception rides to the route for its log.
    /// Use ONLY around the check phase of an executor, never around a write.
    /// </summary>
    internal static DecisionActionOutcome CheckFault(string code, Exception ex) =>
        DecisionActionOutcome.Refused(code, DecisionCommitReasons.StepFailed, CheckFaultDetail) with { Fault = ex };

    /// <summary>The Task row of <c>sprk_eventtype_ref</c> (task 159, D-178). Since spaarke-SPA-external-access-platform-r4 task
    /// 008 (uac-r2 review B) this is <see cref="EventTypeRef.TaskId"/>, the ONE definition Signals and the external event create
    /// and lists share; no second literal.</summary>
    internal const string TaskEventTypeId = EventTypeRef.TaskId;

    /// <summary>The longest name a row takes from the first line of a free-text description (<c>sprk_name</c> / <c>sprk_eventname</c>).</summary>
    private const int NameMaxLength = 200;

    /// <summary>The first line of a description, trimmed, as a row name: at most <see cref="NameMaxLength"/> characters, the
    /// last three <c>...</c> when it was cut.</summary>
    internal static string NameFromDescription(string description)
    {
        var firstLine = description.Split('\n', 2)[0].Trim();
        return firstLine.Length > NameMaxLength ? firstLine[..(NameMaxLength - 3)] + "..." : firstLine;
    }

    /// <summary>Create on <c>sprk_todo</c> (live privilege name; the event one is <c>CommunicationRecordAuthorizationFilter.CreateEventPrivilege</c>).</summary>
    internal const string CreateTodoPrivilege = "prvCreatesprk_Todo";

    /// <summary>The <see cref="OperationAccessPolicy"/> key whose right is AppendTo (reused, as the upload route does).</summary>
    internal const string AppendToOperation = "entity.associate_document";

    internal static bool TryDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    internal static bool TryGuid(string? value, out Guid id) => Guid.TryParse(value, out id) && id != Guid.Empty;

    internal static string IsoDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static Guid? CallerObjectId(HttpContext http) =>
        Guid.TryParse(CallerResolution.ResolveObjectId(http.User), out var oid) && oid != Guid.Empty ? oid : null;

    /// <summary>#5028: who the signed-in caller is in Dataverse. Any fault is "not answered", which the caller of this must refuse as "try
    /// again"; only the request's own cancellation is thrown.</summary>
    internal static async Task<CallerIdentityAnswer> CallerIdentityAsync(CallerRecordAccessProbe probe, HttpContext http, CancellationToken ct)
    {
        try
        {
            return await probe.GetCallerIdentityAsync(TokenHelper.ExtractBearerTokenOrNull(http), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return CallerIdentityAnswer.NotAnswered;
        }
    }

    /// <summary>Whether the signed-in caller holds <paramref name="operation"/> (an <see cref="OperationAccessPolicy"/> key)
    /// on the record. False is Dataverse's answer (or a request without a caller token). A question it did not answer throws
    /// <see cref="CallerCheckNotAnsweredException"/> (#5004): the executors ask only in their check phase, before any write, where a throw
    /// is already "could not be checked" (a 503; after an earlier step landed, a resumable failure), so it refuses without telling the person
    /// a right is missing.</summary>
    internal static async Task<bool> CallerHoldsAsync(
        CallerRecordAccessProbe probe, HttpContext http, string entitySet, Guid id, string operation, CancellationToken ct) =>
        await CallerHoldsOrUnknownAsync(probe, http, entitySet, id, operation, ct).ConfigureAwait(false)
        ?? throw new CallerCheckNotAnsweredException();

    /// <summary><see cref="CallerHoldsAsync"/> with "not answered" (a throttle, a 5xx, a failed token exchange, a time-out, any fault) as null,
    /// which the caller must refuse. A record that does not exist is a "no", like a denied one, and so is a request without a caller token
    /// (decided here, before the probe, which would call it unknown): asking those again cannot help.</summary>
    internal static async Task<bool?> CallerHoldsOrUnknownAsync(
        CallerRecordAccessProbe probe, HttpContext http, string entitySet, Guid id, string operation, CancellationToken ct)
    {
        var token = TokenHelper.ExtractBearerTokenOrNull(http);
        if (string.IsNullOrWhiteSpace(token))
            return false;

        AccessRights? rights;
        try
        {
            // ISS-010 C: inside a decision commit's access window, a kept answer (or the probe's, kept when known).
            rights = DecisionAccessWindow.Of(http) is { } window
                ? await window.CallerRightsAsync(probe, http, entitySet, id, ct).ConfigureAwait(false)
                : await probe.GetCallerRightsForAuthorizationGateOrUnknownAsync(token, entitySet, id, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            rights = null;
        }

        return rights is { } known ? OperationAccessPolicy.HasRequiredRights(known, operation) : null;
    }

    /// <summary>Whether the caller holds a Dataverse TABLE privilege (by its live name). Not answered throws, as in
    /// <see cref="CallerHoldsAsync"/>.</summary>
    internal static async Task<bool> CallerHoldsPrivilegeAsync(
        CallerRecordAccessProbe probe, HttpContext http, string privilege, CancellationToken ct)
    {
        var token = TokenHelper.ExtractBearerTokenOrNull(http);
        if (string.IsNullOrWhiteSpace(token))
            return false;

        CallerPrivilegeAnswer answer;
        try
        {
            // ISS-010 C: inside a decision commit's access window, a kept Held/NotHeld (or the probe's answer).
            answer = DecisionAccessWindow.Of(http) is { } window
                ? await window.CallerPrivilegeAsync(probe, http, privilege, ct).ConfigureAwait(false)
                : await probe.CallerPrivilegeAnswerAsync(token, privilege, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            answer = CallerPrivilegeAnswer.Faulted;
        }

        return answer switch
        {
            CallerPrivilegeAnswer.Held => true,
            CallerPrivilegeAnswer.NotHeld => false,
            _ => throw new CallerCheckNotAnsweredException(),
        };
    }

    /// <summary>AppendTo on a record named by logical name, through the shared logical-name to entity-set table (a miss denies).</summary>
    internal static async Task<bool> CallerCanAppendToAsync(
        CallerRecordAccessProbe probe, HttpContext http, string entityLogicalName, Guid id, CancellationToken ct) =>
        EntityAccessFilter.TryResolveEntitySet(entityLogicalName, out var set)
        && await CallerHoldsAsync(probe, http, set, id, AppendToOperation, ct).ConfigureAwait(false);

    internal static JsonElement Json(IDictionary<string, object?> body) =>
        JsonSerializer.SerializeToElement(body);

    /// <summary>Maps a shipped core's answer to an outcome. A 4xx refusal wrote nothing; any other failure (5xx, no answer) MAY
    /// have been applied, so <paramref name="possiblyWritten"/> is listed for the commit route to name.</summary>
    internal static DecisionActionOutcome FromReply(string code, RouteReply reply, params DecisionRecordRef[] possiblyWritten)
    {
        if (reply.IsSuccess)
        {
            return DecisionActionOutcome.Done(code, possiblyWritten);
        }

        var detail = reply.Detail ?? $"The record could not be updated (status {reply.Status}).";
        return reply.Status switch
        {
            400 or 422 => DecisionActionOutcome.Refused(code, reply.ReasonCode ?? DecisionActionReasons.InvalidState, detail),
            401 or 403 => DecisionActionOutcome.Refused(code, DecisionActionReasons.NotAuthorized, detail),
            404 => DecisionActionOutcome.Refused(code, DecisionActionReasons.NotFound, detail),
            409 => DecisionActionOutcome.Refused(code, DecisionActionReasons.Conflict, detail),
            _ => DecisionActionOutcome.Failed(code, DecisionActionReasons.WriteFailed, detail + " It may have been applied.", possiblyWritten: possiblyWritten),
        };
    }

    internal static DecisionActionOutcome FromEventWrite(string code, EventDueAssigneeResult result, DecisionRecordRef subject) =>
        result.Outcome switch
        {
            EventDueAssigneeOutcome.Written => DecisionActionOutcome.Done(code, subject),
            EventDueAssigneeOutcome.NotFound => DecisionActionOutcome.Refused(code, DecisionActionReasons.NotFound, "The event was not found."),
            EventDueAssigneeOutcome.InvalidState => DecisionActionOutcome.Refused(code, DecisionActionReasons.InvalidState, result.Detail ?? "The event is not open work."),
            EventDueAssigneeOutcome.Denied => DecisionActionOutcome.Refused(code, DecisionActionReasons.NotAuthorized, "You do not have the rights this change needs on the event."),
            _ => DecisionActionOutcome.Failed(code, DecisionActionReasons.WriteFailed, "The event could not be updated; it may have been applied.", possiblyWritten: [subject]),
        };

    /// <summary>The outcome of a caller PATCH on a work assignment: Done, a refusal, or Failed with the item possibly written.</summary>
    internal static DecisionActionOutcome FromPatch(string code, DataverseUserResponse patch, DecisionRecordRef subject, string what) =>
        patch.IsSuccess
            ? DecisionActionOutcome.Done(code, subject)
            : patch.StatusCode is 401 or 403
                ? DecisionActionOutcome.Refused(code, DecisionActionReasons.NotAuthorized, "You do not have permission to change this work assignment.")
                : patch.StatusCode == 404
                    ? DecisionActionOutcome.Refused(code, DecisionActionReasons.NotFound, "The work assignment was not found.")
                    : DecisionActionOutcome.Failed(code, DecisionActionReasons.WriteFailed, $"The {what} could not be confirmed; it may have been applied.", possiblyWritten: [subject]);

    /// <summary>The refusal for an event that cannot be read or is not open work, or null. No write.</summary>
    internal static async Task<DecisionActionOutcome?> OpenEventRefusalAsync(
        string code, IDataverseUserClient user, Guid eventId, CancellationToken ct)
    {
        var (refusal, _) = await EventDueAssigneeWrite.ReadStatusAsync(user, eventId, ct).ConfigureAwait(false);
        return refusal is null ? null : refusal.Outcome switch
        {
            EventDueAssigneeOutcome.NotFound => DecisionActionOutcome.Refused(code, DecisionActionReasons.NotFound, "The event was not found."),
            EventDueAssigneeOutcome.InvalidState => DecisionActionOutcome.Refused(code, DecisionActionReasons.InvalidState, refusal.Detail ?? "The event is not open work."),
            _ => DecisionActionOutcome.Refused(code, DecisionActionReasons.NotFound, "The event could not be read."),
        };
    }
}

/// <summary>
/// The shape every executor but <c>approve-variance</c>, <c>revise-budget</c> and the messages shares: <see cref="PreflightAsync"/>
/// holds ALL the refusals (no write), <see cref="WriteAsync"/> only writes, and <see cref="ExecuteAsync"/> is the two in order.
/// An exception during the write (a timeout, a fault) is reported as <see cref="DecisionActionStatus.Failed"/> naming
/// <see cref="PossiblyWritten"/>, never thrown: the commit route needs to say what might have landed. An exception in the
/// re-run of the preflight is before any write, so it is reported as a refusal that could not be checked
/// (<see cref="DecisionCommitReasons.StepFailed"/>, answered 503 like a faulted route preflight), naming nothing as written.
/// </summary>
public abstract class DecisionExecutorBase : IDecisionActionExecutor
{
    public abstract string Code { get; }

    public abstract Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct);

    protected abstract Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct);

    /// <summary>What a write that did not finish cleanly may have changed: the item acted on. A create names nothing (no id yet).</summary>
    protected virtual IReadOnlyList<DecisionRecordRef> PossiblyWritten(DecisionActionRequest request) =>
        request.Subject is null ? [] : [WrittenSubject(request)];

    /// <summary>Whose identity <see cref="WriteAsync"/> writes <paramref name="subject"/> with (#4478). An executor that writes its subject
    /// overrides this with the client it uses; one that does not is <see cref="DecisionRefWriter.Unknown"/>.</summary>
    protected virtual DecisionRefWriter SubjectWriter(DecisionRecordRef subject) => DecisionRefWriter.Unknown;

    /// <summary>The request's subject as a record this executor writes, with its writer stated.</summary>
    protected DecisionRecordRef WrittenSubject(DecisionActionRequest request) =>
        request.Subject! with { Writer = SubjectWriter(request.Subject!) };

    public async Task<DecisionActionOutcome> ExecuteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        DecisionActionOutcome? refusal;
        try
        {
            refusal = await PreflightAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Task 240: no write has happened yet, so nothing "may have been applied": the check could not be answered, and the
            // route answers it as it answers a faulted preflight (503, nothing written, the review id free).
            return DecisionExec.CheckFault(Code, ex);
        }

        if (refusal is not null)
        {
            return refusal;
        }

        try
        {
            return await WriteAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return DecisionActionOutcome.Failed(Code, DecisionActionReasons.WriteFailed,
                "The write did not finish cleanly; it may have been applied.", possiblyWritten: PossiblyWritten(request));
        }
    }

    protected DecisionActionOutcome Refuse(string reason, string detail) => DecisionActionOutcome.Refused(Code, reason, detail);
}

// ---------------------------------------------------------------------------------------------------------------------
// Decide lane
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>
/// <c>revise-budget</c> (FR-52; D-18, D-55). The caller must be able to WRITE the chosen <c>sprk_budget</c>. Then the
/// WRITER creates the <c>sprk_budgetrevision</c> (budget, matter, prior and new amount, reason, revised-by, revised-on) OWNED
/// by the team the ownership rule names for a child of that budget and matter (the named Secure team under a Secure matter,
/// else the matter's business-unit team), and the new amount is written onto <c>sprk_budget</c> AS THE SIGNED-IN USER (their
/// rights, their audit). The writer never writes <c>sprk_budget</c>.
/// </summary>
/// <remarks>
/// <para><b>Escalation (POML).</b> If the user cannot write the amount after the writer created the revision, the executor
/// STOPS: the outcome is <see cref="DecisionActionStatus.Failed"/> with <see cref="DecisionActionReasons.BudgetAmountNotWritten"/>
/// and the revision id in <see cref="DecisionActionOutcome.Written"/>. It does not retry and never writes the amount with
/// another identity.</para>
/// <para>The budget must belong to the Signal's matter: the user picks among that matter's budgets (D-18), and a revision
/// on a budget of another matter would close another matter's Path B Signal.</para>
/// <para><b>Owner (D-33/D-38).</b> Left to default, the writer would own the revision in the root business unit, outside a
/// Secure matter's wall. The owner is resolved through <see cref="IRecordOwnershipResolver"/> (secure-if-any over the budget and
/// the matter) in the preflight, so an unresolvable owner refuses before anything is written. The writer needs Assign on the
/// table to set it (<c>prvAssignsprk_BudgetRevision</c>).</para>
/// </remarks>
public sealed class ReviseBudgetExecutor : IDecisionActionExecutor
{
    private const string BudgetEntity = "sprk_budget";
    private const string RevisionEntity = "sprk_budgetrevision";

    private readonly CallerRecordAccessProbe _probe;
    private readonly IDataverseUserClient _dataverse;
    private readonly OntologyWriterDataverseClient _writer;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly TimeProvider _clock;
    private readonly ILogger<ReviseBudgetExecutor> _logger;

    public ReviseBudgetExecutor(
        CallerRecordAccessProbe probe,
        IDataverseUserClient user,
        OntologyWriterDataverseClient writer,
        IRecordOwnershipResolver ownership,
        TimeProvider clock,
        ILogger<ReviseBudgetExecutor> logger)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _dataverse = user ?? throw new ArgumentNullException(nameof(user));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string Code => "revise-budget";

    private sealed record Plan(Guid BudgetId, Guid MatterId, decimal Amount, string Reason, decimal? Prior, Guid RevisedBy, RecordOwnerResolution Owner);

    public async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct) =>
        (await PlanAsync(request, ct).ConfigureAwait(false)).Refusal;

    public async Task<DecisionActionOutcome> ExecuteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        DecisionActionOutcome? refusal;
        Plan? plan;
        try
        {
            (refusal, plan) = await PlanAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Task 240: the plan is the check phase (reads only); a fault here is before any write.
            return DecisionExec.CheckFault(Code, ex);
        }

        if (refusal is not null || plan is null)
            return refusal ?? DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "The revision could not be planned.");

        // The WRITER creates the revision. Nothing else it does touches sprk_budget.
        var now = _clock.GetUtcNow().UtcDateTime;
        var revision = new Entity(RevisionEntity)
        {
            ["sprk_name"] = $"Budget revision {now:yyyy-MM-dd}",
            ["sprk_budget"] = new EntityReference(BudgetEntity, plan.BudgetId),
            ["sprk_matter"] = new EntityReference("sprk_matter", plan.MatterId),
            ["sprk_newamount"] = new Money(plan.Amount),
            ["sprk_reason"] = plan.Reason,
            ["sprk_revisedby"] = new EntityReference("systemuser", plan.RevisedBy),
            ["sprk_revisedon"] = now,
        };
        if (plan.Prior is { } before)
        {
            revision["sprk_prioramount"] = new Money(before);
        }

        plan.Owner.ApplyTo(revision); // the resolver's own writer of ownerid: the owned team, never the writer's business unit

        // The id is chosen HERE, before the create is sent, so a create that times out after Dataverse committed it can still be
        // named (the SDK honours a supplied primary id).
        var revisionId = Guid.NewGuid();
        revision.Id = revisionId;
        // The writer creates the revision; the signed-in user writes the amount (D-55).
        var revisionRef = new DecisionRecordRef(RevisionEntity, revisionId) { Writer = DecisionRefWriter.Application };
        var budgetRef = new DecisionRecordRef(BudgetEntity, plan.BudgetId) { Writer = DecisionRefWriter.Caller };
        try
        {
            await _writer.CreateAsync(revision, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[decision-action] revise-budget: the writer's create of revision {RevisionId} for budget {BudgetId} did not complete cleanly.", revisionId, plan.BudgetId);
            return IsClearRefusal(ex)
                ? DecisionActionOutcome.Failed(Code, DecisionActionReasons.WriteFailed, "The budget revision could not be recorded; the budget was not changed.")
                : DecisionActionOutcome.Failed(Code, DecisionActionReasons.WriteFailed,
                    $"The budget revision ({revisionId:D}) did not confirm; it may have been recorded. The budget was not changed.",
                    possiblyWritten: [revisionRef]);
        }

        // The new AMOUNT is the signed-in user's write (D-55). If it is refused, STOP and report the revision id.
        DataverseUserResponse patch;
        try
        {
            patch = await _dataverse.PatchAsync(
                $"{DecisionExec.BudgetSet}({plan.BudgetId:D})",
                JsonSerializer.Serialize(new Dictionary<string, object?> { ["sprk_totalbudget"] = plan.Amount }), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // An HttpClient timeout is a TaskCanceledException whose token was NOT cancelled: the revision exists, so its id must survive.
            _logger.LogError(ex, "[decision-action] revise-budget: revision {RevisionId} exists but the amount write for budget {BudgetId} did not answer.", revisionId, plan.BudgetId);
            return DecisionActionOutcome.Failed(Code, DecisionActionReasons.BudgetAmountNotWritten,
                $"The revision was recorded ({revisionId:D}) but the budget amount write did not answer; it may have been applied.",
                written: [revisionRef], possiblyWritten: [budgetRef]);
        }

        if (!patch.IsSuccess)
        {
            _logger.LogError(
                "[decision-action] revise-budget: revision {RevisionId} was created for budget {BudgetId} but the signed-in user could not write the amount (status {Status}). Stopping; no other identity is used.",
                revisionId, plan.BudgetId, patch.StatusCode);
            // 5xx, or 0 (no answer), after the request was sent: the amount may have landed. A 4xx refusal wrote nothing.
            var unanswered = patch.StatusCode is 0 or >= 500;
            return DecisionActionOutcome.Failed(Code, DecisionActionReasons.BudgetAmountNotWritten,
                unanswered
                    ? $"The revision was recorded ({revisionId:D}) but the budget amount write did not answer; it may have been applied."
                    : $"The revision was recorded ({revisionId:D}) but you could not update the budget amount.",
                written: [revisionRef], possiblyWritten: unanswered ? [budgetRef] : null);
        }

        return DecisionActionOutcome.Done(Code, revisionRef, budgetRef);
    }

    /// <summary>True when Dataverse ANSWERED with a refusal (a service fault, or a 4xx): nothing was written. A timeout, a transport
    /// failure or a 5xx is not an answer, so the row may exist.</summary>
    private static bool IsClearRefusal(Exception ex) =>
        ex is System.ServiceModel.FaultException<OrganizationServiceFault>
        || (ex is Microsoft.PowerPlatform.Dataverse.Client.Utils.DataverseOperationException { InnerException: Microsoft.Rest.HttpOperationException { Response.StatusCode: >= System.Net.HttpStatusCode.BadRequest and < System.Net.HttpStatusCode.InternalServerError } });

    /// <summary>Every refusal, no write: parameters, matter, Write on the budget, the budget as the caller on this matter, the
    /// caller's systemuserid, and the owner the revision will have.</summary>
    private async Task<(DecisionActionOutcome? Refusal, Plan? Plan)> PlanAsync(DecisionActionRequest request, CancellationToken ct)
    {
        DecisionActionOutcome? Refuse(string reason, string detail) => DecisionActionOutcome.Refused(Code, reason, detail);

        if (!DecisionExec.TryGuid(request.Param("budget"), out var budgetId))
            return (Refuse(DecisionActionReasons.InvalidParameter, "Pick the budget to revise."), null);
        if (!decimal.TryParse(request.Param("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            return (Refuse(DecisionActionReasons.InvalidParameter, "The new budget must be an amount of zero or more."), null);
        if (request.Param("reason") is not { } reason)
            return (Refuse(DecisionActionReasons.InvalidParameter, "Give a reason for the revision."), null);
        if (request.MatterId is not { } matterId || matterId == Guid.Empty)
            return (Refuse(DecisionActionReasons.BudgetNotOnMatter, "This item has no matter, so it has no budget to revise."), null);

        // The caller's own right on the chosen budget, before anything is read for the write.
        if (!await DecisionExec.CallerHoldsAsync(_probe, request.Http, DecisionExec.BudgetSet, budgetId, "write", ct).ConfigureAwait(false))
            return (Refuse(DecisionActionReasons.NotAuthorized, "You do not have permission to change this budget."), null);

        // The budget, as the caller: its matter and its current amount (the revision's prior amount).
        var budget = await _dataverse.GetAsync(
            $"{DecisionExec.BudgetSet}({budgetId:D})?$select=sprk_totalbudget,_sprk_matter_value", ct).ConfigureAwait(false);
        // Only a 403 or 404 says the budget is not there for this person. Any other failure is no answer: thrown, so it is "could not be checked".
        if (!budget.IsSuccess && budget.StatusCode is not (StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound))
            throw new HttpRequestException($"Dataverse did not answer the read of the budget ({budget.ErrorCode}).");
        if (!budget.IsSuccess || budget.Body is not { ValueKind: JsonValueKind.Object } row)
            return (Refuse(DecisionActionReasons.NotFound, "The budget was not found."), null);

        if (!row.TryGetProperty("_sprk_matter_value", out var matterValue) || matterValue.ValueKind != JsonValueKind.String
            || !Guid.TryParse(matterValue.GetString(), out var budgetMatter) || budgetMatter != matterId)
            return (Refuse(DecisionActionReasons.BudgetNotOnMatter, "That budget does not belong to this matter."), null);

        decimal? prior = row.TryGetProperty("sprk_totalbudget", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetDecimal(out var p)
            ? p
            : null;

        var revisedBy = await DecisionExec.CallerIdentityAsync(_probe, request.Http, ct).ConfigureAwait(false);
        if (revisedBy.State == CallerIdentityState.NotAnswered)
            throw new CallerCheckNotAnsweredException();
        if (revisedBy.SystemUserId is not { } userId)
            return (Refuse(DecisionActionReasons.CallerUnresolved, "You could not be identified, so the revision was not recorded."), null);

        // The revision's owner (D-33/D-38): secure-if-any over the budget and the matter, never the writer's own business unit.
        // UAC task 194b R3b-2: through the one builder, keyed by the two columns the writer stamps on the revision
        // (sprk_budget, sprk_matter) — sprk_budgetrevision's primary order (the budget first), as the reconciler asks it.
        RecordOwnerResolution owner;
        try
        {
            owner = await _ownership.ResolveOwnerAsync(RecordOwnershipContext.ForRow(
                "sprk_budgetrevision",
                new[]
                {
                    KeyValuePair.Create("sprk_budget", (RecordOwnershipParent?)new RecordOwnershipParent(BudgetEntity, budgetId)),
                    KeyValuePair.Create("sprk_matter", (RecordOwnershipParent?)new RecordOwnershipParent("sprk_matter", matterId)),
                },
                callerObjectId: DecisionExec.CallerObjectId(request.Http)) with
            {
                // Task 147 (D-135, #1777): the person who caused the revision, recorded as sprk_createdbyperson by
                // owner.ApplyTo. userId is the acting user's systemuserid (resolved above, else the plan refused).
                RequestedBy = RecordRequester.Of(userId),
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[decision-action] revise-budget: the revision's owner could not be resolved for budget {BudgetId}.", budgetId);
            return (Refuse(DecisionActionReasons.OwnerUnresolved, "The revision's owner could not be determined, so nothing was recorded."), null);
        }

        if (!owner.IsOwned)
            return (Refuse(DecisionActionReasons.OwnerUnresolved, owner.Reason ?? "The revision's owner could not be determined, so nothing was recorded."), null);

        return (null, new Plan(budgetId, matterId, amount, reason, prior, userId, owner));
    }
}

/// <summary>
/// <c>create-budget</c> (task 161, D-180): the matter has NO active budget, so Revise budget becomes Create budget. One active
/// <c>sprk_budget</c> is created UNDER THE MATTER as the caller, through the child-records create core (the secure ribbon's
/// "New Budget" path: Create on the table, AppendTo on the matter, secure parents included, owned by the team the ownership rule
/// names). No writer identity and no second create path. <c>sprk_totalbudget</c> is the amount; the reason is recorded on the
/// Decision Record (the budget has no column for it). Budgets are filed through <c>sprk_matter</c> (no <c>sprk_regarding*</c>
/// lookup), so a core record that is not a matter is refused before anything is written.
/// </summary>
public sealed class CreateBudgetExecutor : ChildCreateExecutorBase
{
    /// <summary>Create on <c>sprk_budget</c> (schema name <c>sprk_Budget</c>, as <c>prvReadsprk_Budget</c>).</summary>
    internal const string CreateBudgetPrivilege = "prvCreatesprk_Budget";

    /// <summary>The MaxLength of <c>sprk_budget.sprk_budgetyear</c> (live metadata, spaarkedev1 2026-10-28).</summary>
    internal const int BudgetYearMaxLength = 4;

    private readonly TimeProvider _clock;
    private readonly DecisionParameterSources _sources;

    public CreateBudgetExecutor(
        CallerRecordAccessProbe probe, DecisionRouteCores cores, IGenericEntityService entities, TimeProvider clock, DecisionParameterSources sources)
        : base(probe, cores, entities)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
    }

    public override string Code => ResolvedDecisionPlan.CreateBudgetCode;

    protected override string Table => "sprk_budget";

    protected override string CreatePrivilege => CreateBudgetPrivilege;

    protected override DecisionActionOutcome? BuildColumns(DecisionActionRequest request, IDictionary<string, object?> payload)
    {
        if (request.Core is not { Entity: "sprk_matter" })
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.BudgetNotOnMatter, "A budget can only be created under a matter.");
        if (!decimal.TryParse(request.Param("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "The budget must be an amount of zero or more.");
        if (request.Param("reason") is null)
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Give a reason for the budget.");

        payload["sprk_name"] = $"Budget {_clock.GetUtcNow():yyyy-MM-dd}";
        payload["sprk_totalbudget"] = amount;

        // Task 167 (D-193): the optional fields. Shape only here (no I/O); a value in a live option set is checked in ExtendColumnsAsync.
        // sprk_budgetnumber is never set: the platform autonumber (BUD-{SEQNUM:6}) fills it.
        foreach (var (parameter, column, label) in OptionColumns)
        {
            if (request.Param(parameter) is not { } raw)
                continue;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var option))
                return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, $"Choose one of the {label} options.");
            payload[column] = option;
        }

        if (request.Param("year") is { } year)
        {
            if (year.Length > BudgetYearMaxLength)
                return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, $"The year can be at most {BudgetYearMaxLength} characters.");
            payload["sprk_budgetyear"] = year;
        }

        DateOnly start = default, end = default;
        var hasStart = false;
        var hasEnd = false;
        if (request.Param("startDate") is { } startText)
        {
            if (!DecisionExec.TryDate(startText, out start))
                return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Give the start date as yyyy-MM-dd.");
            hasStart = true;
            payload["sprk_budgetstartdate"] = DecisionExec.IsoDate(start);
        }

        if (request.Param("endDate") is { } endText)
        {
            if (!DecisionExec.TryDate(endText, out end))
                return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Give the end date as yyyy-MM-dd.");
            hasEnd = true;
            payload["sprk_budgetenddate"] = DecisionExec.IsoDate(end);
        }

        if (hasStart && hasEnd && end < start)
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "The end date cannot be before the start date.");

        return null;
    }

    /// <summary>Choice parameter, the column it writes, and the noun a refusal uses.</summary>
    private static readonly (string Parameter, string Column, string Label)[] OptionColumns =
    [
        ("category", "sprk_budgetcategory", "category"),
        ("period", "sprk_budgetperiod", "period"),
    ];

    /// <summary>
    /// Task 167 (D-193): a Category or Period must be in the column's LIVE option set (the same list the plan route offered), and the
    /// currency is the user's choice or, when omitted, the matter's business-unit default; it must be an existing, active currency.
    /// The budget gets <c>transactioncurrencyid</c> and <c>sprk_currency</c> (that currency's ISO code); a currency that cannot be
    /// determined refuses, never a blank. A list that cannot be read throws, so the commit answers 503 and nothing is written.
    /// </summary>
    protected override async Task<DecisionActionOutcome?> ExtendColumnsAsync(
        DecisionActionRequest request, IDictionary<string, object?> payload, CancellationToken ct)
    {
        if (request.Core is not { Entity: "sprk_matter" } core)
            return null; // BuildColumns refused it

        DecisionActionCatalog.TryGet(Code, out var definition);
        foreach (var (parameter, _, label) in OptionColumns)
        {
            if (request.Param(parameter) is not { } chosen)
                continue;
            var source = definition.Parameters.Single(p => p.Code == parameter).OptionsSource!;
            var options = await _sources.OptionsAsync(request.Http, source, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The {label} options of the budget could not be read.");
            if (options.All(o => !string.Equals(o.Value, chosen, StringComparison.Ordinal)))
                return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, $"'{chosen}' is not one of the {label} options.");
        }

        var currency = await _sources.ResolveBudgetCurrencyAsync(core.Id, request.Param("currency"), ct).ConfigureAwait(false);
        if (!currency.IsResolved)
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, currency.Refusal ?? "The budget's currency could not be determined.");

        payload["transactioncurrencyid@odata.bind"] = $"/transactioncurrencies({currency.Id!.Value:D})";
        payload["sprk_currency"] = currency.IsoCode;
        return null;
    }

    protected override async Task<DecisionActionOutcome?> FileUnderAsync(DecisionCoreRecord core, IDictionary<string, object?> payload, CancellationToken ct)
    {
        string set;
        try
        {
            set = await Entities.GetEntitySetNameAsync(core.Entity, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Task 240: a read before the create: nothing was written, so a check that could not be run, not a failed write.
            return DecisionExec.CheckFault(Code, ex);
        }

        payload["sprk_matter@odata.bind"] = $"/{set}({core.Id:D})";
        return null;
    }
}

/// <summary>
/// <c>approve-variance</c> (D-19): record-only. The Decision Record (outcome Authorized) IS the approval; nothing else is
/// written. The class takes NO collaborators on purpose: it has nothing it could write with, and nothing it could refuse.
/// </summary>
public sealed class ApproveVarianceExecutor : IDecisionActionExecutor
{
    public string Code => "approve-variance";

    public Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct) =>
        Task.FromResult<DecisionActionOutcome?>(null);

    public Task<DecisionActionOutcome> ExecuteAsync(DecisionActionRequest request, CancellationToken ct) =>
        Task.FromResult(DecisionActionOutcome.Done(Code));
}

/// <summary>
/// spaarke-intake-pipeline-r1 task 017: <c>approve-intake</c> and <c>reject-intake</c>, thin adapters over
/// <see cref="IntakeApprovalService"/> (which owns the checks and the transitions). The preflight runs the service's whole chain
/// (record, team, the caller's own contact and claim, the harness switch, the state) and writes nothing; the execute runs it again
/// (a claim or a membership can change in between) and then transitions. The subject must be the intake request
/// (<c>sprk_servicerequest</c>).
/// </summary>
/// <remarks>Mapping: a failed record check or team, contact or claim check is <see cref="DecisionActionReasons.NotAuthorized"/>
/// (the commit route has already proven the caller reads the Signal and its core); the switch off is
/// <see cref="DecisionActionReasons.Disabled"/>; any state refusal (not waiting, decided the other way, not claimed, a race) is
/// <see cref="DecisionActionReasons.InvalidState"/>.</remarks>
public abstract class IntakeApprovalExecutorBase : DecisionExecutorBase
{
    private readonly IntakeApprovalService _approvals;

    protected IntakeApprovalExecutorBase(IntakeApprovalService approvals) =>
        _approvals = approvals ?? throw new ArgumentNullException(nameof(approvals));

    protected abstract IntakeApprovalAction Action { get; }

    protected abstract Task<IntakeApprovalResult> TransitionAsync(IntakeApprovalService approvals, DecisionActionRequest request, Guid requestId, CancellationToken ct);

    public override async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct)
    {
        if (request.Subject is not { Entity: IntakeRunStore.RequestEntity } subject || subject.Id == Guid.Empty)
        {
            return Refuse(DecisionActionReasons.SubjectUnsupported, "This action applies to an intake request only.");
        }

        // The review id lets complete-triage tell a retry of its own step whose write landed from a second completion (task 016 review).
        var check = await _approvals.CheckAsync(request.Http, subject.Id, Action, request.ReviewId, ct).ConfigureAwait(false);
        if (check.Outcome == IntakeApprovalOutcome.Unavailable)
        {
            // A read could not be answered: the commit route turns a preflight that throws into 503 StepFailed, nothing written (a
            // refusal would be a 4xx that tells the caller not to retry). The message is fixed text, no record content.
            throw new IntakeApprovalUnavailableException();
        }

        return check.IsDone ? null : Map(check, subject);
    }

    protected override async Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        var subject = WrittenSubject(request);
        var result = await TransitionAsync(_approvals, request, subject.Id, ct).ConfigureAwait(false);
        // The subject is the step's landed write: the commit route's follow-ups key complete-triage's re-evaluation on it (task 016 review).
        return result.IsDone ? DecisionActionOutcome.Done(Code, subject) : Map(result, subject);
    }

    // IntakeRunStore writes the request with the application identity, for every one of these actions.
    protected override DecisionRefWriter SubjectWriter(DecisionRecordRef subject) => DecisionRefWriter.Application;

    private DecisionActionOutcome Map(IntakeApprovalResult result, DecisionRecordRef subject) => result.Outcome switch
    {
        IntakeApprovalOutcome.NotFound or IntakeApprovalOutcome.Forbidden =>
            Refuse(DecisionActionReasons.NotAuthorized, "You cannot decide this request."),
        IntakeApprovalOutcome.Disabled => Refuse(DecisionActionReasons.Disabled, result.Detail ?? "Approval is switched off right now."),
        // Task 240: the service's own re-check (or its read of the approved versions) faulted before it wrote anything: not a write
        // fault. A refusal that could not be answered, like a faulted preflight (503, the review id free); the service logged the fault.
        IntakeApprovalOutcome.Unavailable when result.NothingWritten => Refuse(DecisionCommitReasons.StepFailed, DecisionExec.CheckFaultDetail),
        // At write time a fault (a timeout included) may have landed after the commit: the request is named as possibly written, and a
        // retry of the review re-reads and finds the decision recorded, or records it.
        IntakeApprovalOutcome.Unavailable => DecisionActionOutcome.Failed(Code, DecisionActionReasons.WriteFailed,
            (result.Detail ?? "The decision could not be saved.") + " It may have been applied.", possiblyWritten: [subject]),
        _ => Refuse(DecisionActionReasons.InvalidState, result.Detail ?? "The request is not waiting for approval."),
    };
}

/// <summary>The intake approval preflight could not be answered (a read faulted after authorization); fixed text only.</summary>
public sealed class IntakeApprovalUnavailableException : Exception
{
    public IntakeApprovalUnavailableException()
        : base("The intake request could not be read right now; nothing was done.")
    {
    }
}

/// <summary><c>approve-intake</c>: records the output versions, moves the run to Approved and continues it (the door's Return).</summary>
public sealed class ApproveIntakeExecutor(IntakeApprovalService approvals) : IntakeApprovalExecutorBase(approvals)
{
    public override string Code => DecisionActionCatalog.ApproveIntakeCode;

    protected override IntakeApprovalAction Action => IntakeApprovalAction.Approve;

    protected override Task<IntakeApprovalResult> TransitionAsync(IntakeApprovalService approvals, DecisionActionRequest request, Guid requestId, CancellationToken ct) =>
        approvals.ApproveAsync(request.Http, requestId, ct);
}

/// <summary><c>reject-intake</c>: ends the run (Cancelled, never Failed) and moves the request back to In review. The reason is the
/// Decision Record's; this executor never reads or logs it.</summary>
public sealed class RejectIntakeExecutor(IntakeApprovalService approvals) : IntakeApprovalExecutorBase(approvals)
{
    public override string Code => DecisionActionCatalog.RejectIntakeCode;

    protected override IntakeApprovalAction Action => IntakeApprovalAction.Reject;

    protected override Task<IntakeApprovalResult> TransitionAsync(IntakeApprovalService approvals, DecisionActionRequest request, Guid requestId, CancellationToken ct) =>
        approvals.RejectAsync(request.Http, requestId, ct);
}

/// <summary>
/// spaarke-intake-pipeline-r1 task 016: <c>complete-triage</c>, the intake triage Work Item's action. The same checks as approve (the record as
/// the caller, the request's owning team, the caller's own existing claim), run at preflight and again at execute; the preflight also checks the
/// stage is Needs triage, so a second completion (the item is still listed until its re-evaluation closes it) is a clean 422, never an
/// execute-time failure. The write moves the request to In review, conditional on the row version the checks read, and stamps the review
/// id on the run. It ONLY writes (task 016 review finding 2): the re-evaluation that closes the item ConditionCleared is queued by the
/// commit route's follow-ups AFTER the record and the Signal's link (<see cref="DecisionCommitFollowUps"/>), never before them (the catalog's
/// <c>ResolvesSignal</c> is false: the commit route leaves the Signal Acknowledged). A retry of the SAME review whose write landed (a
/// timeout after the commit) is Done with nothing written again; a second completion is still a clean preflight refusal.
/// </summary>
public sealed class CompleteTriageExecutor(IntakeApprovalService approvals) : IntakeApprovalExecutorBase(approvals)
{
    public override string Code => DecisionActionCatalog.CompleteTriageCode;

    protected override IntakeApprovalAction Action => IntakeApprovalAction.CompleteTriage;

    protected override Task<IntakeApprovalResult> TransitionAsync(IntakeApprovalService approvals, DecisionActionRequest request, Guid requestId, CancellationToken ct) =>
        approvals.CompleteTriageAsync(request.Http, requestId, request.ReviewId, ct);
}

// ---------------------------------------------------------------------------------------------------------------------
// Do lane
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>The Do-lane executors that act on the Signal's subject: the same collaborators and the same subject checks.</summary>
public abstract class DoLaneExecutor : DecisionExecutorBase
{
    protected DoLaneExecutor(CallerRecordAccessProbe probe, IDataverseUserClient user, DecisionRouteCores cores)
    {
        Probe = probe ?? throw new ArgumentNullException(nameof(probe));
        Dataverse = user ?? throw new ArgumentNullException(nameof(user));
        Cores = cores ?? throw new ArgumentNullException(nameof(cores));
    }

    /// <summary>For an executor that writes through the caller-identity client alone and calls no shipped route core.</summary>
    protected DoLaneExecutor(CallerRecordAccessProbe probe, IDataverseUserClient user)
    {
        Probe = probe ?? throw new ArgumentNullException(nameof(probe));
        Dataverse = user ?? throw new ArgumentNullException(nameof(user));
        Cores = null!; // never read by such an executor
    }

    protected CallerRecordAccessProbe Probe { get; }

    protected IDataverseUserClient Dataverse { get; }

    protected DecisionRouteCores Cores { get; }

    /// <summary>The subject must be one of the allowed tables and the caller must hold Write on it; for an event the open-work
    /// gate is applied too. Null when all hold.</summary>
    protected async Task<DecisionActionOutcome?> CheckSubjectAsync(
        DecisionActionRequest request, string verb, bool gateOpenEvents, CancellationToken ct)
    {
        if (request.Subject is not { } subject || subject.Entity is not ("sprk_event" or "sprk_todo"))
            return Refuse(DecisionActionReasons.SubjectUnsupported, $"Only an event or a To Do can be {verb} here.");

        var set = subject.Entity == "sprk_event" ? DecisionExec.EventSet : DecisionExec.TodoSet;
        if (!await DecisionExec.CallerHoldsAsync(Probe, request.Http, set, subject.Id, "write", ct).ConfigureAwait(false))
            return Refuse(DecisionActionReasons.NotAuthorized, $"You do not have permission to change this {(subject.Entity == "sprk_event" ? "event" : "To Do")}.");

        return gateOpenEvents && subject.Entity == "sprk_event"
            ? await DecisionExec.OpenEventRefusalAsync(Code, Dataverse, subject.Id, ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>The subject must be a work assignment the caller can Write. Null when both hold.</summary>
    protected async Task<DecisionActionOutcome?> CheckWorkAssignmentAsync(DecisionActionRequest request, string reason, CancellationToken ct)
    {
        if (request.Subject is not { Entity: "sprk_workassignment" } subject)
            return Refuse(DecisionActionReasons.SubjectUnsupported, reason);
        return await DecisionExec.CallerHoldsAsync(Probe, request.Http, DecisionExec.WorkAssignmentSet, subject.Id, "write", ct).ConfigureAwait(false)
            ? null
            : Refuse(DecisionActionReasons.NotAuthorized, "You do not have permission to change this work assignment.");
    }
}

/// <summary>
/// <c>mark-complete</c>: an event through the events complete core; a To Do through the child-records update core
/// (<c>statecode</c> 1, <c>statuscode</c> Completed, <c>sprk_completedon</c>, the same write the To Do detail makes).
/// </summary>
public sealed class MarkCompleteExecutor : DoLaneExecutor
{
    private readonly TimeProvider _clock;

    public MarkCompleteExecutor(CallerRecordAccessProbe probe, IDataverseUserClient user, DecisionRouteCores cores, TimeProvider clock)
        : base(probe, user, cores) =>
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public override string Code => "mark-complete";

    public override Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct) =>
        CheckSubjectAsync(request, "completed", gateOpenEvents: true, ct);

    // The events complete core writes the event with the application identity; a To Do is the caller's own PATCH.
    protected override DecisionRefWriter SubjectWriter(DecisionRecordRef subject) => subject.Entity switch
    {
        "sprk_event" => DecisionRefWriter.Application,
        "sprk_todo" => DecisionRefWriter.Caller,
        _ => DecisionRefWriter.Unknown,
    };

    protected override async Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        var subject = WrittenSubject(request);
        if (subject.Entity == "sprk_event")
            return DecisionExec.FromReply(Code, await Cores.CompleteEventAsync(request.Http, subject.Id, ct).ConfigureAwait(false), subject);

        var body = DecisionExec.Json(new Dictionary<string, object?>
        {
            ["statecode"] = 1,
            ["statuscode"] = 2,
            ["sprk_completedon"] = _clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        });
        return DecisionExec.FromReply(Code, await Cores.UpdateChildAsync(request.Http, "sprk_todo", subject.Id, body, ct).ConfigureAwait(false), subject);
    }
}

/// <summary>
/// <c>reschedule</c> (D-27): writes <c>sprk_duedate</c> — never <c>sprk_finalduedate</c>. An event through the narrow events
/// write; a To Do through the child-records update core.
/// </summary>
public sealed class RescheduleExecutor : DoLaneExecutor
{
    public RescheduleExecutor(CallerRecordAccessProbe probe, IDataverseUserClient user, DecisionRouteCores cores)
        : base(probe, user, cores)
    {
    }

    public override string Code => "reschedule";

    // An event (EventDueAssigneeWrite) and a To Do (the child-records update core) are both the caller's own PATCH.
    protected override DecisionRefWriter SubjectWriter(DecisionRecordRef subject) => DecisionRefWriter.Caller;

    public override async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct)
    {
        if (!DecisionExec.TryDate(request.Param("dueDate"), out _))
            return Refuse(DecisionActionReasons.InvalidParameter, "Give the new due date as yyyy-MM-dd.");
        return await CheckSubjectAsync(request, "rescheduled", gateOpenEvents: true, ct).ConfigureAwait(false);
    }

    protected override async Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        DecisionExec.TryDate(request.Param("dueDate"), out var due);
        var subject = WrittenSubject(request);
        if (subject.Entity == "sprk_event")
            return DecisionExec.FromEventWrite(Code,
                await Cores.WriteEventDueAssigneeAsync(request.Http, subject.Id, new UpdateEventDueAssigneeRequest(due, null), ct).ConfigureAwait(false),
                subject);

        var body = DecisionExec.Json(new Dictionary<string, object?> { ["sprk_duedate"] = DecisionExec.IsoDate(due) });
        return DecisionExec.FromReply(Code, await Cores.UpdateChildAsync(request.Http, "sprk_todo", subject.Id, body, ct).ConfigureAwait(false), subject);
    }
}

/// <summary>
/// <c>reassign</c>: the assignee is a CONTACT (<c>sprk_assignedto</c>), and the caller needs AppendTo on it. An event also
/// becomes <c>Reassigned</c> with <c>sprk_reassignedby</c> (the narrow events write); a To Do has no such status, so only the
/// lookup changes.
/// </summary>
public sealed class ReassignExecutor : DoLaneExecutor
{
    public ReassignExecutor(CallerRecordAccessProbe probe, IDataverseUserClient user, DecisionRouteCores cores)
        : base(probe, user, cores)
    {
    }

    public override string Code => "reassign";

    // An event (EventDueAssigneeWrite) and a To Do (the child-records update core) are both the caller's own PATCH.
    protected override DecisionRefWriter SubjectWriter(DecisionRecordRef subject) => DecisionRefWriter.Caller;

    public override async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct)
    {
        if (!DecisionExec.TryGuid(request.Param("assignee"), out var contactId))
            return Refuse(DecisionActionReasons.InvalidParameter, "Pick the person to reassign to.");
        if (await CheckSubjectAsync(request, "reassigned", gateOpenEvents: true, ct).ConfigureAwait(false) is { } refusal)
            return refusal;
        return await DecisionExec.CallerHoldsAsync(Probe, request.Http, DecisionExec.ContactSet, contactId, DecisionExec.AppendToOperation, ct).ConfigureAwait(false)
            ? null
            : Refuse(DecisionActionReasons.NotAuthorized, "You do not have permission to assign work to that person.");
    }

    protected override async Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        DecisionExec.TryGuid(request.Param("assignee"), out var contactId);
        var subject = WrittenSubject(request);
        if (subject.Entity == "sprk_event")
            return DecisionExec.FromEventWrite(Code,
                await Cores.WriteEventDueAssigneeAsync(request.Http, subject.Id, new UpdateEventDueAssigneeRequest(null, contactId), ct).ConfigureAwait(false),
                subject);

        var body = DecisionExec.Json(new Dictionary<string, object?> { ["sprk_assignedto@odata.bind"] = $"/contacts({contactId:D})" });
        return DecisionExec.FromReply(Code, await Cores.UpdateChildAsync(request.Http, "sprk_todo", subject.Id, body, ct).ConfigureAwait(false), subject);
    }
}

/// <summary>
/// <c>extend-response-date</c> (D-54): writes <c>sprk_workassignment.sprk_responseduedate</c> as the caller. Work assignments
/// are not in the child-records update list, so this is the caller's own PATCH after their Write check.
/// </summary>
public sealed class ExtendResponseDateExecutor : DoLaneExecutor
{
    public ExtendResponseDateExecutor(CallerRecordAccessProbe probe, IDataverseUserClient user)
        : base(probe, user)
    {
    }

    public override string Code => "extend-response-date";

    // Dataverse is the caller-identity client.
    protected override DecisionRefWriter SubjectWriter(DecisionRecordRef subject) => DecisionRefWriter.Caller;

    public override async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct)
    {
        if (!DecisionExec.TryDate(request.Param("responseDate"), out _))
            return Refuse(DecisionActionReasons.InvalidParameter, "Give the new response date as yyyy-MM-dd.");
        return await CheckWorkAssignmentAsync(request, "Only a work assignment has a response date.", ct).ConfigureAwait(false);
    }

    protected override async Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        DecisionExec.TryDate(request.Param("responseDate"), out var date);
        var subject = WrittenSubject(request);
        var patch = await Dataverse.PatchAsync(
            $"{DecisionExec.WorkAssignmentSet}({subject.Id:D})",
            JsonSerializer.Serialize(new Dictionary<string, object?> { ["sprk_responseduedate"] = DecisionExec.IsoDate(date) }),
            ct).ConfigureAwait(false);
        return DecisionExec.FromPatch(Code, patch, subject, "response date");
    }
}

/// <summary>
/// <c>record-the-response</c> (D-54, D-58): writes <c>sprk_respondedon</c> (today in the caller's time zone) and
/// <c>sprk_responseoutcome</c> on the work assignment as the caller. There is no note column; notes go in the Decision Record.
/// </summary>
public sealed class RecordTheResponseExecutor : DoLaneExecutor
{
    // D-58: the live values of sprk_workassignment.sprk_responseoutcome (task 047), keyed by the catalog's option codes.
    internal static readonly IReadOnlyDictionary<string, int> OutcomeValues = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["received-outside-spaarke"] = 100000000,
        ["delivered-on-the-matter"] = 100000001,
        ["no-longer-needed"] = 100000002,
    };

    public RecordTheResponseExecutor(CallerRecordAccessProbe probe, IDataverseUserClient user, DecisionRouteCores cores)
        : base(probe, user, cores)
    {
    }

    public override string Code => "record-the-response";

    // Dataverse is the caller-identity client.
    protected override DecisionRefWriter SubjectWriter(DecisionRecordRef subject) => DecisionRefWriter.Caller;

    public override async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct)
    {
        if (request.Param("response") is not { } response || !OutcomeValues.ContainsKey(response))
            return Refuse(DecisionActionReasons.InvalidParameter, "Pick how the response was received.");
        return await CheckWorkAssignmentAsync(request, "Only a work assignment records a response.", ct).ConfigureAwait(false);
    }

    protected override async Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        var outcome = OutcomeValues[request.Param("response")!];
        var subject = WrittenSubject(request);
        DateOnly today;
        try
        {
            today = await Cores.TodayForCallerAsync(request.Http, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Task 240: a read of the caller's time zone, before the PATCH: nothing is written, so a check that could not be run.
            return DecisionExec.CheckFault(Code, ex);
        }

        var patch = await Dataverse.PatchAsync(
            $"{DecisionExec.WorkAssignmentSet}({subject.Id:D})",
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["sprk_respondedon"] = DecisionExec.IsoDate(today),
                ["sprk_responseoutcome"] = outcome,
            }),
            ct).ConfigureAwait(false);
        return DecisionExec.FromPatch(Code, patch, subject, "response");
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// Messages: send-reminder (Do lane) and send-email (Next step) share one send path
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>
/// The recipient and send logic both message actions share (#30). Recipients are email addresses, or ids of a contact or of
/// a law firm (<c>sprk_organization</c>). A law firm is resolved to its primary contact with an email address; a recipient that
/// cannot be resolved to an address REFUSES the whole send (nothing is sent to the others). Every read runs as the caller.
/// The preflight is the whole preparation (parameters, every recipient, AppendTo on the core record); only the send is left.
/// </summary>
public abstract class MessageExecutorBase : IDecisionActionExecutor
{
    private static readonly Regex Address = OutsideFirmContactResolver.Address;

    private readonly CallerRecordAccessProbe _probe;
    private readonly IDataverseUserClient _dataverse;
    private readonly DecisionRouteCores _cores;

    protected MessageExecutorBase(CallerRecordAccessProbe probe, IDataverseUserClient user, DecisionRouteCores cores)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _dataverse = user ?? throw new ArgumentNullException(nameof(user));
        _cores = cores ?? throw new ArgumentNullException(nameof(cores));
    }

    public abstract string Code { get; }

    /// <summary>True for the reminder, which may fall back to the subject's law-firm assignee when no recipient is typed.</summary>
    protected virtual bool FallsBackToLawFirm => false;

    public async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct) =>
        (await PrepareAsync(request, ct).ConfigureAwait(false)).Refusal;

    public async Task<DecisionActionOutcome> ExecuteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        DecisionActionOutcome? refusal;
        SendCommunicationRequest? send;
        try
        {
            (refusal, send) = await PrepareAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Task 240: the preparation is the check phase (reads only, before the send); a fault here sent nothing.
            return DecisionExec.CheckFault(Code, ex);
        }

        if (refusal is not null || send is null)
            return refusal ?? DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "The message could not be prepared.");

        try
        {
            var (reply, communicationId) = await _cores.SendCommunicationAsync(request.Http, send, ct).ConfigureAwait(false);
            if (!reply.IsSuccess)
                return DecisionExec.FromReply(Code, reply);

            // The communication core writes its row with the application identity.
            return communicationId is { } sent
                ? DecisionActionOutcome.Done(Code, new DecisionRecordRef("sprk_communication", sent) { Writer = DecisionRefWriter.Application })
                : DecisionActionOutcome.Done(Code);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A send that did not answer may have gone out; there is no id to name.
            return DecisionActionOutcome.Failed(Code, DecisionActionReasons.WriteFailed, "The message did not confirm; it may have been sent.");
        }
    }

    private async Task<(DecisionActionOutcome? Refusal, SendCommunicationRequest? Send)> PrepareAsync(DecisionActionRequest request, CancellationToken ct)
    {
        (DecisionActionOutcome?, SendCommunicationRequest?) Refuse(string reason, string detail) =>
            (DecisionActionOutcome.Refused(Code, reason, detail), null);

        if (request.Param("subject") is not { } subjectLine)
            return Refuse(DecisionActionReasons.InvalidParameter, "Give the message a subject.");
        if (request.Param("body") is not { } body)
            return Refuse(DecisionActionReasons.InvalidParameter, "Write the message.");

        var tokens = (request.Param("to") ?? string.Empty)
            .Split([';', ',', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (tokens.Count == 0 && FallsBackToLawFirm && request.Subject is { } item)
        {
            var firm = await ReadLawFirmAsync(item, ct).ConfigureAwait(false);
            if (firm is { } firmId)
                tokens.Add(firmId.ToString("D"));
        }

        if (tokens.Count == 0)
            return Refuse(DecisionActionReasons.RecipientUnresolved, "There is no recipient to send to.");

        var addresses = new List<string>();
        foreach (var token in tokens)
        {
            if (Address.IsMatch(token))
            {
                addresses.Add(token);
                continue;
            }

            var resolved = DecisionExec.TryGuid(token, out var id) ? await ResolveAddressAsync(id, ct).ConfigureAwait(false) : null;
            if (resolved is null)
                return Refuse(DecisionActionReasons.RecipientUnresolved,
                    "A recipient could not be resolved to a contact with an email address, so nothing was sent.");
            addresses.Add(resolved);
        }

        // The message is filed against the core record when there is one: the caller needs AppendTo on it (the same right the
        // send route asks of every association). A caller without it gets no send at all.
        CommunicationAssociation[]? associations = null;
        if (request.Core is { } core)
        {
            if (!await DecisionExec.CallerCanAppendToAsync(_probe, request.Http, core.Entity, core.Id, ct).ConfigureAwait(false))
                return Refuse(DecisionActionReasons.NotAuthorized, "You do not have permission to file a message against this record.");
            associations = [new CommunicationAssociation { EntityType = core.Entity, EntityId = core.Id, EntityName = core.Name }];
        }

        return (null, new SendCommunicationRequest
        {
            To = addresses.ToArray(),
            Subject = subjectLine,
            Body = body,
            BodyFormat = BodyFormat.PlainText,
            Associations = associations,
            // ISS-010 part E (#3184, ontology-r1 Q1): the post-send work runs in the CommunicationPostSend job.
            DeferPostSend = true,
        });
    }

    /// <summary>The subject's <c>sprk_assignedlawfirm1</c> (events and work assignments carry it), read as the caller.</summary>
    private async Task<Guid?> ReadLawFirmAsync(DecisionRecordRef item, CancellationToken ct)
    {
        var set = item.Entity switch
        {
            "sprk_workassignment" => DecisionExec.WorkAssignmentSet,
            "sprk_event" => DecisionExec.EventSet,
            _ => null,
        };
        if (set is null) return null;

        var row = await _dataverse.GetAsync($"{set}({item.Id:D})?$select=_sprk_assignedlawfirm1_value", ct).ConfigureAwait(false);
        return row.IsSuccess && ReadGuid(row.Body, "_sprk_assignedlawfirm1_value") is { } firm ? firm : null;
    }

    /// <summary>An email address for a contact id, or for a law firm id (its primary contacts, in order); null when neither has one.</summary>
    private async Task<string?> ResolveAddressAsync(Guid id, CancellationToken ct) =>
        (await OutsideFirmContactResolver.ContactAsync(_dataverse, id, ct).ConfigureAwait(false)
         ?? await OutsideFirmContactResolver.FirmPrimaryContactAsync(_dataverse, id, ct).ConfigureAwait(false))?.Email;

    private static Guid? ReadGuid(JsonElement? body, string property) =>
        body is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String
        && Guid.TryParse(v.GetString(), out var id) && id != Guid.Empty
            ? id
            : null;
}

/// <summary>An outside firm's contact as the caller reads it: the contact, its name and an email address. <paramref name="FirmId"/> and
/// <paramref name="FirmName"/> are set only when the contact was found through its firm (<see cref="OutsideFirmContactResolver.FirmPrimaryContactAsync"/>),
/// and the name only when the firm's primary name is readable and not blank.</summary>
public sealed record OutsideFirmContact(Guid ContactId, string? Name, string Email, Guid? FirmId = null, string? FirmName = null);

/// <summary>
/// The outside-firm contact resolver <c>send-reminder</c> uses (a firm's primary contact 1, then 2, with an email address), shared with
/// the plan route's budget-inquiry To pre-fill (task 160, D-179) so both name the same person. Every read is AS THE CALLER, so a firm or
/// contact the caller cannot read resolves to nothing.
/// </summary>
internal static class OutsideFirmContactResolver
{
    /// <summary>The address shape the message executors accept.</summary>
    internal static readonly Regex Address = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The firm's primary contacts, in order, the first with an email address; null when neither has one or the firm is unreadable.</summary>
    internal static async Task<OutsideFirmContact?> FirmPrimaryContactAsync(IDataverseUserClient user, Guid firmId, CancellationToken ct)
    {
        var firm = await user.GetAsync(
            $"sprk_organizations({firmId:D})?$select=sprk_organizationname,_sprk_primarycontact1_value,_sprk_primarycontact2_value", ct).ConfigureAwait(false);
        if (!firm.IsSuccess)
            return null;

        var firmName = firm.Body is { ValueKind: JsonValueKind.Object } row
            && row.TryGetProperty("sprk_organizationname", out var nameValue) && nameValue.ValueKind == JsonValueKind.String
            && nameValue.GetString()?.Trim() is { Length: > 0 } trimmed
                ? trimmed
                : null;

        foreach (var column in new[] { "_sprk_primarycontact1_value", "_sprk_primarycontact2_value" })
        {
            if (ReadGuid(firm.Body, column) is { } contact && await ContactAsync(user, contact, ct).ConfigureAwait(false) is { } found)
                return found with { FirmId = firmId, FirmName = firmName };
        }

        return null;
    }

    /// <summary>The contact with its email address; null when it has none or cannot be read.</summary>
    internal static async Task<OutsideFirmContact?> ContactAsync(IDataverseUserClient user, Guid contactId, CancellationToken ct)
    {
        var contact = await user.GetAsync($"contacts({contactId:D})?$select=emailaddress1,fullname", ct).ConfigureAwait(false);
        if (contact.IsSuccess && contact.Body is { ValueKind: JsonValueKind.Object } row
            && row.TryGetProperty("emailaddress1", out var email) && email.ValueKind == JsonValueKind.String
            && email.GetString() is { } text && Address.IsMatch(text.Trim()))
        {
            var name = row.TryGetProperty("fullname", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()?.Trim() : null;
            return new OutsideFirmContact(contactId, string.IsNullOrEmpty(name) ? null : name, text.Trim());
        }

        return null;
    }

    internal static Guid? ReadGuid(JsonElement? body, string property) =>
        body is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String
        && Guid.TryParse(v.GetString(), out var id) && id != Guid.Empty
            ? id
            : null;
}

/// <summary><c>send-reminder</c> (Do lane; FR-52): the communications send core, to the typed recipient or, when none is
/// typed, to the subject's law-firm assignee resolved to a contact with an email address (#30).</summary>
public sealed class SendReminderExecutor : MessageExecutorBase
{
    public SendReminderExecutor(CallerRecordAccessProbe probe, IDataverseUserClient user, DecisionRouteCores cores)
        : base(probe, user, cores)
    {
    }

    public override string Code => "send-reminder";

    protected override bool FallsBackToLawFirm => true;
}

/// <summary><c>send-email</c> (Next step; #23): the same send core, run inside the commit; returns the communication id for
/// <c>sprk_followons</c>.</summary>
public sealed class SendEmailExecutor : MessageExecutorBase
{
    public SendEmailExecutor(CallerRecordAccessProbe probe, IDataverseUserClient user, DecisionRouteCores cores)
        : base(probe, user, cores)
    {
    }

    public override string Code => "send-email";
}

// ---------------------------------------------------------------------------------------------------------------------
// Next-step creators
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>
/// The child-records create the two record-creating Next steps share. The preflight asks, AS THE CALLER, what the core would
/// ask first: Create on the table, AppendTo on the core record the row is filed under and on the assignee contact. The core then
/// repeats its own check before the application creates the row. The executor builds the payload the browser would have sent
/// (the typed regarding lookup for the core record, and the ADR-024 id/name/type fields) and returns the created id.
/// </summary>
public abstract class ChildCreateExecutorBase : DecisionExecutorBase
{
    private readonly CallerRecordAccessProbe _probe;
    private readonly DecisionRouteCores _cores;
    private readonly IGenericEntityService _entities;

    protected ChildCreateExecutorBase(CallerRecordAccessProbe probe, DecisionRouteCores cores, IGenericEntityService entities)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _cores = cores ?? throw new ArgumentNullException(nameof(cores));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
    }

    protected abstract string Table { get; }

    /// <summary>Create on the table, by its live privilege name.</summary>
    protected abstract string CreatePrivilege { get; }

    /// <summary>The contact the row is for, when the action names one (the caller needs AppendTo on it).</summary>
    protected virtual Guid? AssigneeContact(DecisionActionRequest request) => null;

    /// <summary>The table-specific columns, or a refusal when a parameter is missing or malformed.</summary>
    protected abstract DecisionActionOutcome? BuildColumns(DecisionActionRequest request, IDictionary<string, object?> payload);

    /// <summary>Columns that need a READ: a value checked against live metadata, a lookup resolved (task 167, Create budget). Null when
    /// they are fine, a refusal otherwise; a fault in Dataverse throws (the commit route answers 503 from its preflight, before any write).
    /// Run in the preflight on a throwaway payload and again before the write. The default adds nothing.</summary>
    protected virtual Task<DecisionActionOutcome?> ExtendColumnsAsync(
        DecisionActionRequest request, IDictionary<string, object?> payload, CancellationToken ct) =>
        Task.FromResult<DecisionActionOutcome?>(null);

    protected override IReadOnlyList<DecisionRecordRef> PossiblyWritten(DecisionActionRequest request) => [];

    public override async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct)
    {
        var preview = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (BuildColumns(request, preview) is { } invalid)
            return invalid;

        if (!await DecisionExec.CallerHoldsPrivilegeAsync(_probe, request.Http, CreatePrivilege, ct).ConfigureAwait(false))
            return Refuse(DecisionActionReasons.NotAuthorized, "You do not have permission to create this.");

        if (request.Core is { } core
            && !await DecisionExec.CallerCanAppendToAsync(_probe, request.Http, core.Entity, core.Id, ct).ConfigureAwait(false))
            return Refuse(DecisionActionReasons.NotAuthorized, "You do not have permission to file this under that record.");

        if (AssigneeContact(request) is { } contact
            && !await DecisionExec.CallerHoldsAsync(_probe, request.Http, DecisionExec.ContactSet, contact, DecisionExec.AppendToOperation, ct).ConfigureAwait(false))
            return Refuse(DecisionActionReasons.NotAuthorized, "You do not have permission to assign this to that person.");

        return await ExtendColumnsAsync(request, preview, ct).ConfigureAwait(false);
    }

    /// <summary>Files the new row under the Signal's core record: the typed <c>sprk_regarding{type}</c> lookup and the ADR-024 pair,
    /// as a To Do, event or work assignment carries them. A table whose filing lookup is named differently overrides this (a budget
    /// is filed through <c>sprk_matter</c>). Returns a check-fault outcome (task 240) when the core's entity set cannot be resolved, else null.</summary>
    protected virtual async Task<DecisionActionOutcome?> FileUnderAsync(DecisionCoreRecord core, IDictionary<string, object?> payload, CancellationToken ct)
    {
        // The typed lookup is named sprk_regarding{type}, for every core type, on To Dos and events alike.
        var suffix = core.Entity.StartsWith("sprk_", StringComparison.Ordinal) ? core.Entity["sprk_".Length..] : core.Entity;
        string set;
        try
        {
            set = await Entities.GetEntitySetNameAsync(core.Entity, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Task 240: a read before the create: nothing was written, so a check that could not be run, not a failed write.
            return DecisionExec.CheckFault(Code, ex);
        }

        payload[$"sprk_regarding{suffix}@odata.bind"] = $"/{set}({core.Id:D})";
        payload["sprk_regardingrecordid"] = core.Id.ToString("D");
        if (core.Name is { } name) payload["sprk_regardingrecordname"] = name;
        if (core.RecordTypeRefId is { } typeRef) payload[$"{OwnedChildWrite.RegardingRecordTypeNavigationPropertyOf(Table)}@odata.bind"] = $"/sprk_recordtype_refs({typeRef:D})";
        return null;
    }

    protected IGenericEntityService Entities => _entities;

    /// <remarks>Sealed (ISS-010 C): the decision commit's access window serves this step only because all its asks come before
    /// its ONE write (<c>CreateChildAsync</c>), so no subclass may add a second write.</remarks>
    protected sealed override async Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        try
        {
            if (BuildColumns(request, payload) is { } refusal)
                return refusal;

            if (await ExtendColumnsAsync(request, payload, ct).ConfigureAwait(false) is { } extended)
                return extended;

            if (request.Core is { } core && await FileUnderAsync(core, payload, ct).ConfigureAwait(false) is { } failed)
                return failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Task 240: everything above only reads (the columns' live option sets, the entity set): nothing is written until the
            // create below, so a fault here is a check that could not be run, not "may have been applied". The create itself is
            // outside this try (the base's write catch still covers it).
            return DecisionExec.CheckFault(Code, ex);
        }

        var reply = await _cores.CreateChildAsync(request.Http, Table, DecisionExec.Json(payload), ct).ConfigureAwait(false);
        if (!reply.IsSuccess)
            return DecisionExec.FromReply(Code, reply);

        // The create core checks as the caller and creates with the application identity.
        return reply.CreatedId is { } created
            ? DecisionActionOutcome.Done(Code, new DecisionRecordRef(Table, created) { Writer = DecisionRefWriter.Application })
            : DecisionActionOutcome.Failed(Code, DecisionActionReasons.WriteFailed, "The record was created but its id was not returned.");
    }
}

/// <summary><c>add-todo</c> (Next step): a <c>sprk_todo</c> through the child-records create core.</summary>
public sealed class AddTodoExecutor : ChildCreateExecutorBase
{
    public AddTodoExecutor(CallerRecordAccessProbe probe, DecisionRouteCores cores, IGenericEntityService entities)
        : base(probe, cores, entities)
    {
    }

    public override string Code => "add-todo";

    protected override string Table => "sprk_todo";

    protected override string CreatePrivilege => DecisionExec.CreateTodoPrivilege;

    protected override Guid? AssigneeContact(DecisionActionRequest request) =>
        DecisionExec.TryGuid(request.Param("assignee"), out var id) ? id : null;

    protected override DecisionActionOutcome? BuildColumns(DecisionActionRequest request, IDictionary<string, object?> payload)
    {
        if (request.Param("title") is not { } title)
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Name the To Do.");
        if (!DecisionExec.TryGuid(request.Param("assignee"), out var assignee))
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Pick who the To Do is for.");
        if (!DecisionExec.TryDate(request.Param("dueDate"), out var due))
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Give the due date as yyyy-MM-dd.");

        payload["sprk_name"] = title;
        payload["sprk_duedate"] = DecisionExec.IsoDate(due);
        payload["sprk_assignedto@odata.bind"] = $"/contacts({assignee:D})";
        return null;
    }
}

/// <summary><c>create-event</c> (Next step): a <c>sprk_event</c> through the child-records create core. The date is the due
/// date (<c>sprk_duedate</c>, D-27); attendees, which the table has no column for, go in the description.</summary>
public sealed class CreateEventExecutor : ChildCreateExecutorBase
{
    public CreateEventExecutor(CallerRecordAccessProbe probe, DecisionRouteCores cores, IGenericEntityService entities)
        : base(probe, cores, entities)
    {
    }

    public override string Code => "create-event";

    protected override string Table => "sprk_event";

    protected override string CreatePrivilege => CommunicationRecordAuthorizationFilter.CreateEventPrivilege;

    protected override DecisionActionOutcome? BuildColumns(DecisionActionRequest request, IDictionary<string, object?> payload)
    {
        if (request.Param("title") is not { } title)
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Name the event.");
        if (!DecisionExec.TryDate(request.Param("date"), out var date))
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Give the date as yyyy-MM-dd.");

        payload["sprk_eventname"] = title;
        payload["sprk_duedate"] = DecisionExec.IsoDate(date);
        payload["statuscode"] = EventStatusCode.Open;
        if (request.Param("attendees") is { } attendees)
            payload["sprk_description"] = $"Attendees: {attendees}";
        return null;
    }
}

/// <summary>
/// <c>assign-work</c> (task 043; D-21, D-51, D-113): a <c>sprk_workassignment</c> through the ONE work-assignment create, the
/// child-records create core task 046 proved for the wizard. uac-r2's pair rule (#1616/#1628, <c>CallerWriteAuthorization.PairTargetAsync</c>):
/// on a work assignment a typed pair naming a matter or project counts only when the typed regarding lookup repeats it, so the
/// shared base binds both (<c>sprk_regardingmatter</c> / <c>sprk_regardingproject</c> and the typed pair). A work assignment has
/// no typed lookup to a work assignment or a service request, so under any other core record it is refused before anything is
/// written rather than sent to a 400.
/// </summary>
/// <remarks>Not the wizard's whole payload: the wizard's business-unit search-index cascade is client-side (046 note, defer
/// F-60), so a decision-created work assignment carries the columns below and the regarding filing only.</remarks>
public sealed class AssignWorkExecutor : ChildCreateExecutorBase
{
    /// <summary>Create on <c>sprk_workassignment</c> (live privilege name, spaarkedev1 2026-10-11).</summary>
    internal const string CreateWorkAssignmentPrivilege = "prvCreatesprk_WorkAssignment";

    public AssignWorkExecutor(CallerRecordAccessProbe probe, DecisionRouteCores cores, IGenericEntityService entities)
        : base(probe, cores, entities)
    {
    }

    public override string Code => "assign-work";

    protected override string Table => "sprk_workassignment";

    protected override string CreatePrivilege => CreateWorkAssignmentPrivilege;

    protected override Guid? AssigneeContact(DecisionActionRequest request) =>
        DecisionExec.TryGuid(request.Param("assignee"), out var id) ? id : null;

    protected override DecisionActionOutcome? BuildColumns(DecisionActionRequest request, IDictionary<string, object?> payload)
    {
        if (request.Core is not { Entity: "sprk_matter" or "sprk_project" })
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.SubjectUnsupported,
                "Work can only be assigned under a matter or a project.");
        if (!DecisionExec.TryGuid(request.Param("assignee"), out var assignee))
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Pick who the work is for.");
        if (request.Param("description") is not { } description)
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Say what is to be done.");

        payload["sprk_name"] = DecisionExec.NameFromDescription(description);
        payload["sprk_description"] = description;
        payload["sprk_assignedtointernal@odata.bind"] = $"/contacts({assignee:D})";
        return null;
    }
}

/// <summary>
/// <c>assign-task</c> (task 159; D-178): a Task, which is a <c>sprk_event</c> whose <c>sprk_eventtype_ref</c> is the Task row, NOT a
/// <c>sprk_todo</c> and NOT a <c>sprk_workassignment</c> (a work assignment is for creating a matter or a project). The owner's
/// no-budget decision creates one, assigned to the chosen contact (<c>sprk_assignedto</c>, a contact lookup on spaarkedev1,
/// 2026-10-22), Open, filed under the core record, through the same child-records create core as the other record-creating actions
/// (as the caller; no app-only write). The create privilege is the event one <see cref="CreateEventExecutor"/> checks.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11). Existing: <see cref="CreateEventExecutor"/> (a Next step with no
/// assignee or type) and <c>TaskActionCore</c> (AI-pipeline internal, which the Signals path must not call). Extension: one more
/// <see cref="ChildCreateExecutorBase"/> subclass. Cost of doing nothing: the no-budget decision keeps creating a Work Assignment,
/// which the owner rejected as the wrong record type.</remarks>
public sealed class AssignTaskExecutor : ChildCreateExecutorBase
{
    private readonly CallerRecordAccessProbe _probe;

    public AssignTaskExecutor(CallerRecordAccessProbe probe, DecisionRouteCores cores, IGenericEntityService entities)
        : base(probe, cores, entities)
    {
        _probe = probe;
    }

    public override string Code => "assign-task";

    /// <summary>The MaxLength of <c>sprk_event.sprk_description</c> (SpaarkeMaster <c>Entities/sprk_Event/Entity.xml</c>). Longer text
    /// makes the app-only create throw, which the route reports as an uncertain write although nothing was written, so it is refused
    /// here first.</summary>
    internal const int DescriptionMaxLength = 2000;

    protected override string Table => "sprk_event";

    protected override string CreatePrivilege => CommunicationRecordAuthorizationFilter.CreateEventPrivilege;

    protected override Guid? AssigneeContact(DecisionActionRequest request) =>
        DecisionExec.TryGuid(request.Param("assignee"), out var id) ? id : null;

    /// <remarks>The child-records core asks AppendTo, AS THE CALLER, on every record the row binds, and the Task type row is one
    /// (<c>sprk_eventtype_ref</c> is user-owned on spaarkedev1). Asked here too so a caller who lacks it is refused before anything
    /// is written, not by the core after an earlier action of the decision has landed.</remarks>
    public override async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct)
    {
        if (await base.PreflightAsync(request, ct).ConfigureAwait(false) is { } refused)
            return refused;

        return await DecisionExec.CallerHoldsAsync(
                _probe, request.Http, DecisionExec.EventTypeRefSet, new Guid(DecisionExec.TaskEventTypeId), DecisionExec.AppendToOperation, ct).ConfigureAwait(false)
            ? null
            : Refuse(DecisionActionReasons.NotAuthorized, "You do not have permission to create a task.");
    }

    protected override DecisionActionOutcome? BuildColumns(DecisionActionRequest request, IDictionary<string, object?> payload)
    {
        if (!DecisionExec.TryGuid(request.Param("assignee"), out var assignee))
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Pick who the task is for.");
        if (request.Param("description") is not { } description)
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Say what is to be done.");
        if (description.Length > DescriptionMaxLength)
            return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Keep 'What to do' under 2,000 characters.");

        // The due date is optional; one that is given must be a date.
        DateOnly? due = null;
        if (request.Param("dueDate") is { } dueText)
        {
            if (!DecisionExec.TryDate(dueText, out var parsed))
                return DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "Give the due date as yyyy-MM-dd.");
            due = parsed;
        }

        payload["sprk_eventname"] = DecisionExec.NameFromDescription(description);
        payload["sprk_description"] = description;
        if (due is { } date) payload["sprk_duedate"] = DecisionExec.IsoDate(date);
        payload["statuscode"] = EventStatusCode.Open;
        payload["sprk_eventtype_ref@odata.bind"] = $"/sprk_eventtype_refs({DecisionExec.TaskEventTypeId})";
        payload["sprk_assignedto@odata.bind"] = $"/contacts({assignee:D})";
        return null;
    }
}

/// <summary>
/// <c>send-budget-inquiry</c> as a decision action (task 043): 070's <see cref="BudgetInquiryExecutor"/> ADAPTED, not re-shaped
/// (#1512/#1515 reviews). Its preflight is the inquiry's own (<see cref="BudgetInquiryExecutor.PreflightAsync"/>: DI-010 (#2484), the
/// service request create's own steps 1–10, decide-only; no write; on a resume, <see cref="BudgetInquiryExecutor.SendOnlyPreflightAsync"/>:
/// what send-only checks and the caller's AppendTo on the records the communication is filed under). Outcomes: Sent is Done (the service request and the
/// communication); NotConfirmed, Invalid and Refused are Refused; CreateFailed is Failed with nothing written; SendFailed is
/// Failed with the service request written.
/// <para>Ontology task 191 (D-223): SendFailed (the email provably did not go out) carries <see cref="DecisionSendFailure.NotSent"/>
/// and SendOutcomeUnknown (it may have) <see cref="DecisionSendFailure.Unknown"/>, both with the service request written. A resume
/// hands the stored service request back in <see cref="DecisionActionRequest.Landed"/>, and the inquiry then only SENDS
/// (<see cref="BudgetInquiryExecutor.SendOnlyAsync"/>): no second service request.</para>
/// </summary>
public sealed class BudgetInquiryActionExecutor : IDecisionActionExecutor
{
    private static readonly char[] RecipientSeparators = [';', ',', ' ', '\n', '\r', '\t'];

    private readonly BudgetInquiryExecutor _inquiry;
    private readonly ILogger? _logger;

    public BudgetInquiryActionExecutor(BudgetInquiryExecutor inquiry, ILogger<BudgetInquiryActionExecutor>? logger = null)
    {
        _inquiry = inquiry ?? throw new ArgumentNullException(nameof(inquiry));
        _logger = logger;
    }

    public string Code => BudgetInquiryExecutor.ActionCode;

    public async Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct)
    {
        var (inquiry, refusal) = Map(request);
        if (refusal is not null || inquiry is null)
            return refusal;

        // DI-010 (#2484): a resume whose service request already landed only SENDS (ExecuteAsync → SendOnlyAsync), so its preflight
        // checks what send-only checks and, as the caller, AppendTo on the matter and the service request the communication is
        // filed under (review K1: the send writes it app-only). The create's decision is asked only for the create that will run:
        // asked here, it could refuse an inquiry whose service request exists.
        if (LandedServiceRequest(request) is { } landed)
            return await _inquiry.SendOnlyPreflightAsync(inquiry, landed, ct).ConfigureAwait(false) is { } refusedResume ? ToResumeOutcome(refusedResume, _logger) : null;

        return await _inquiry.PreflightAsync(inquiry, ct).ConfigureAwait(false) is { } refused ? ToOutcome(refused, _logger) : null;
    }

    public async Task<DecisionActionOutcome> ExecuteAsync(DecisionActionRequest request, CancellationToken ct)
    {
        var (inquiry, refusal) = Map(request);
        if (refusal is not null || inquiry is null)
            return refusal ?? DecisionActionOutcome.Refused(Code, DecisionActionReasons.InvalidParameter, "The inquiry could not be prepared.");

        // D-223: a resume of an inquiry whose service request already landed SENDS ONLY, with that row; it never creates a second.
        if (LandedServiceRequest(request) is { } landed)
            return ToOutcome(await _inquiry.SendOnlyAsync(inquiry, landed, ct).ConfigureAwait(false), _logger);

        try
        {
            return ToOutcome(await _inquiry.ExecuteAsync(inquiry, ct).ConfigureAwait(false), _logger);
        }
        catch (InquiryCheckFaultException ex)
        {
            // Task 240: only the inquiry's read of the matter's record type, before the service request is created, throws this.
            return DecisionExec.CheckFault(Code, ex.InnerException ?? ex);
        }
    }

    /// <summary>D-223: the service request an earlier attempt of this step created, from the route's stored step; null otherwise.</summary>
    internal static Guid? LandedServiceRequest(DecisionActionRequest request) =>
        request.Landed?.FirstOrDefault(r => string.Equals(r.Entity, BudgetInquiryExecutor.Table, StringComparison.OrdinalIgnoreCase) && r.Id != Guid.Empty)?.Id;

    /// <summary>The inquiry request for a decision action. <c>Confirmed</c> is true because the commit route runs an executor only
    /// for a review the wizard's Confirm step confirmed (D-52); the route refuses an unconfirmed review before any executor runs.</summary>
    internal static (BudgetInquiryRequest? Request, DecisionActionOutcome? Refusal) Map(DecisionActionRequest request)
    {
        const string code = BudgetInquiryExecutor.ActionCode;
        if (request.MatterId is not { } matterId || matterId == Guid.Empty)
            return (null, DecisionActionOutcome.Refused(code, DecisionActionReasons.SubjectUnsupported, "This item has no matter to send a budget inquiry about."));

        var to = (request.Param("to") ?? string.Empty)
            .Split(RecipientSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (to.Count == 0)
            return (null, DecisionActionOutcome.Refused(code, DecisionActionReasons.RecipientUnresolved, "There is no recipient to send the inquiry to."));
        // The composer commits ADDRESSES. A token that is not one (`lead@firm`) is refused here, before the preflight and before the
        // service request is written: Graph would reject it after the row exists and leave an orphan (fix round 1).
        if (to.Any(address => !OutsideFirmContactResolver.Address.IsMatch(address)))
            return (null, DecisionActionOutcome.Refused(code, DecisionActionReasons.RecipientUnresolved,
                "A recipient is not a valid email address. Check the To field."));
        // Task 190 (D-222): Cc and Bcc are optional and validated exactly as To, before the preflight and before any write. An address
        // already in To is not repeated in Cc or Bcc, and one in Cc is not repeated in Bcc, so a recipient gets one copy.
        var cc = SplitRecipients(request.Param("cc"));
        if (cc.Any(address => !OutsideFirmContactResolver.Address.IsMatch(address)))
            return (null, DecisionActionOutcome.Refused(code, DecisionActionReasons.RecipientUnresolved,
                "A recipient is not a valid email address. Check the Cc field."));
        var bcc = SplitRecipients(request.Param("bcc"));
        if (bcc.Any(address => !OutsideFirmContactResolver.Address.IsMatch(address)))
            return (null, DecisionActionOutcome.Refused(code, DecisionActionReasons.RecipientUnresolved,
                "A recipient is not a valid email address. Check the Bcc field."));
        cc = cc.Where(a => !to.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
        bcc = bcc.Where(a => !to.Contains(a, StringComparer.OrdinalIgnoreCase) && !cc.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();

        if (request.Param("subject") is not { } subject)
            return (null, DecisionActionOutcome.Refused(code, DecisionActionReasons.InvalidParameter, "Give the inquiry a subject."));
        if (request.Param("body") is not { } body)
            return (null, DecisionActionOutcome.Refused(code, DecisionActionReasons.InvalidParameter, "Write the inquiry."));

        Guid? firm = null;
        if (request.Param("outsideFirm") is { } firmText)
        {
            if (!DecisionExec.TryGuid(firmText, out var firmId))
                return (null, DecisionActionOutcome.Refused(code, DecisionActionReasons.InvalidParameter, "Pick the addressee firm the inquiry is to."));
            firm = firmId;
        }

        return (new BudgetInquiryRequest(matterId, to, subject, body, Confirmed: true, firm, cc.Count > 0 ? cc : null, bcc.Count > 0 ? bcc : null), null);
    }

    /// <summary>The distinct (any case) addresses of a recipient field, split on the composer's separators.</summary>
    private static List<string> SplitRecipients(string? text) =>
        (text ?? string.Empty)
            .Split(RecipientSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>070's outcome as a decision-action outcome (the mapping the #1512/#1515 reviews fixed).</summary>
    /// <remarks>uac-r2 K4 on #1665: 070's <see cref="BudgetInquiryResult.Error"/> can carry Dataverse's own error text (a client
    /// failure, an ownership or plan refusal). It is logged here, server-side only; the caller gets a fixed message per outcome
    /// with the refusal code.</remarks>
    internal static DecisionActionOutcome ToOutcome(BudgetInquiryResult result, ILogger? logger = null)
        => ToOutcome(result, logger, resume: false);

    /// <summary>A resume's preflight refusal (DI-010 K1). The service request already exists, so the words must not say "nothing was
    /// created"; they are still one text for a record that is missing, unreadable or may not be appended to (no oracle), and they name
    /// the way out (record the decision without sending). Every other outcome is <see cref="ToOutcome(BudgetInquiryResult, ILogger?)"/>.</summary>
    internal static DecisionActionOutcome ToResumeOutcome(BudgetInquiryResult result, ILogger? logger = null)
        => ToOutcome(result, logger, resume: true);

    internal const string ResumeRefusedMessage =
        "The inquiry email cannot be sent from here. The service request was already created; you can record the decision without sending.";

    internal const string ResumeInvalidMessage = "The inquiry is not complete; the email was not sent.";

    private static DecisionActionOutcome ToOutcome(BudgetInquiryResult result, ILogger? logger, bool resume)
    {
        const string code = BudgetInquiryExecutor.ActionCode;
        if (result.Outcome != BudgetInquiryOutcome.Sent && !string.IsNullOrEmpty(result.Error))
            logger?.LogWarning("Decision commit: the budget inquiry ended {Outcome}: {InquiryError}", result.Outcome, result.Error);
        switch (result.Outcome)
        {
            case BudgetInquiryOutcome.Sent:
                var written = new List<DecisionRecordRef>();
                if (result.ServiceRequestId is { } request) written.Add(InquiryRequest(request));
                if (result.CommunicationId is { } communication) written.Add(new DecisionRecordRef("sprk_communication", communication) { Writer = DecisionRefWriter.Application });
                // D-216: a sent inquiry whose .eml was not archived is still Done (the email is out), with a commit warning.
                var done = DecisionActionOutcome.Done(code, [.. written]);
                // DI-195 (#3617): every warning that applies, in this order; the first stays the step's Warning (so a step with only the
                // archival warning is exactly what it was), the rest ride as AlsoWarnings into the commit result's warnings list.
                var warnings = new List<string>(3);
                if (!string.IsNullOrWhiteSpace(result.ArchivalWarning)) warnings.Add(BudgetInquiryExecutor.EmailNotArchivedWarning);
                if (result.RepliesNotTracked) warnings.Add(BudgetInquiryExecutor.RepliesNotTrackedWarning);
                if (result.ReplyRoutingNotChecked) warnings.Add(BudgetInquiryExecutor.ReplyRoutingNotCheckedWarning);
                return warnings.Count == 0
                    ? done
                    : done with { Warning = warnings[0], AlsoWarnings = warnings.Count > 1 ? warnings.Skip(1).ToList() : null };
            case BudgetInquiryOutcome.NotConfirmed or BudgetInquiryOutcome.Invalid:
                return DecisionActionOutcome.Refused(code, DecisionActionReasons.InvalidParameter,
                    Fixed(resume ? ResumeInvalidMessage : "The inquiry is not complete; nothing was created or sent.", DecisionActionReasons.InvalidParameter));
            case BudgetInquiryOutcome.Refused:
                return DecisionActionOutcome.Refused(code, DecisionActionReasons.InvalidState,
                    Fixed(resume ? ResumeRefusedMessage : "The inquiry cannot be sent from here; nothing was created or sent.", DecisionActionReasons.InvalidState));
            case BudgetInquiryOutcome.SendFailed:
                return DecisionActionOutcome.Failed(code, DecisionActionReasons.WriteFailed,
                    Fixed("The service request was created but the email was not sent.", DecisionActionReasons.WriteFailed),
                    written: result.ServiceRequestId is { } created ? [InquiryRequest(created)] : null)
                    with
                { SendFailure = DecisionSendFailure.NotSent };
            case BudgetInquiryOutcome.SendOutcomeUnknown:
                // D-223: the email MAY have gone out. The person chooses (send again, or record without sending); never automatic.
                return DecisionActionOutcome.Failed(code, DecisionActionReasons.WriteFailed,
                    Fixed("The service request was created; the email may have been sent.", DecisionActionReasons.WriteFailed),
                    written: result.ServiceRequestId is { } maybe ? [InquiryRequest(maybe)] : null)
                    with
                { SendFailure = DecisionSendFailure.Unknown };
            case BudgetInquiryOutcome.CreateFailed:
                // DI-183 (#3356): the create was refused before anything was written (the service's check or owner decision faulted), so
                // it is a check that could not be run, answered as every executor answers one: Refused(step_failed), nothing written,
                // the review id free (task 240).
                return DecisionExec.CheckFault(code, new InvalidOperationException("The inquiry's create was refused before anything was written."));
            default:
                // CreateOutcomeUnknown, and any outcome added later and not mapped above: the create may have landed, so say so, never
                // "not created". Named by the id the create was sent with. Failed with no SendFailure, so the route does not resume it
                // (a retry could create a second row).
                return DecisionActionOutcome.Failed(code, DecisionActionReasons.WriteFailed,
                    Fixed("The service request may have been created; check before trying again. Nothing was sent.", DecisionActionReasons.WriteFailed),
                    possiblyWritten: result.ServiceRequestId is { } unknown ? [InquiryRequest(unknown)] : null);
        }

        static string Fixed(string message, string reasonCode) => $"{message} ({reasonCode})";

        // The one server create (RecordCreationService) creates the service request with the application identity.
        static DecisionRecordRef InquiryRequest(Guid id) => new(BudgetInquiryExecutor.Table, id) { Writer = DecisionRefWriter.Application };
    }
}
