using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The Front Door door's Return (spaarke-intake-pipeline-r1 task 021b, FR-13 b/c): on the Return stage of an approved Front Door
/// run, the approved ReturnRoles outputs become visible to the requester on the request, then ONE message is posted regarding the
/// request so the requester's bell fires.
/// </summary>
/// <remarks>
/// <para><b>Order: release (all or nothing), then the one message.</b></para>
/// <list type="number">
/// <item><b>Which documents.</b> Only the run's <see cref="IntakeReturnContext.ReturnDocumentRoles"/>, each a role the NDA harness
/// returns (<see cref="NdaIntakeHarness.ReturnRoles"/>: external and clean, never the internal redline, owner 2026-12-02), each at
/// the harness's deterministic id for the run (<see cref="NdaIntakeHarness.OutputDocumentIdFor"/>), filed on this request, created
/// by the BFF identity (the harness's provenance), approved (an <see cref="IntakeReturnContext.ApprovedVersions"/> entry) and still
/// at its approved SPE version. Anything else holds the run (<see cref="IntakeRunCodes.ReturnReleaseFailed"/>) and releases
/// nothing. Task 021c-3: a run with several subject documents returns those roles for EVERY subject, each at its subject's key
/// (<see cref="IntakeSubjectKeys.Scope"/>) and id (<see cref="NdaIntakeHarness.OutputDocumentIdFor"/> with the subject), in the one
/// release below and under the one message; one subject that fails a check holds them all.</item>
/// <item><b>The release</b> is uac-r2's shape (notes/021b-release-shape-uac-r2.md): the decision is
/// <see cref="CoreAncestorResolver.PlanReturnReleaseAsync"/> (only the until-return hold is lifted, to the parents' floor), and the
/// write is <see cref="CoreAncestorResolver.ExecuteReturnReleaseAsync"/> (one transaction, If-Match on each row). A held plan or a
/// failed write holds the run and releases nothing. A re-run counts rows already released as done. No grant, share or SPE
/// permission is written: the requester sees an output only through their existing access to the request.</item>
/// <item><b>The message</b>, through <see cref="CommunicationService.PostToRecordThreadAsync"/> regarding the request, after the
/// release. Its marker (<see cref="MessageMarker"/>, key <c>intake-return-msg:{runId}</c>) is written BEFORE the post through the
/// delivery's fenced run write, so a redelivered or re-driven Return posts no second message. A post refused with a coded problem
/// (thread unavailable, owner refused, invalid input: nothing visible was written) takes the marker back and holds the run
/// (<see cref="IntakeRunCodes.ReturnMessageFailed"/>); a re-drive finds the release done and posts once. A post whose outcome is
/// unknown (any other fault) keeps the marker and holds the run: at most one message (known limit, notes/021-front-door-door.md).</item>
/// </list>
/// <para><b>Author.</b> The approving attorney: the request's claimer (<c>sprk_assignedtointernal</c>, the contact the approval
/// required to represent exactly the approver, task 017) as the one systemuser it represents (<see cref="ContactUserRepresentation"/>).
/// A systemuser author makes the post Outgoing / Send with the attorney as sender, which the requester's notification feed shows
/// (it excludes only the requester's own posts). No author resolves: the message is held, never posted as someone else.</para>
/// <para><b>Text and logs (ADR-015).</b> A fixed sentence plus the request number; no document or clause text. Logs carry ids and
/// codes only.</para>
/// <para>§11: <i>Existing</i> - the per-door Return slot (<see cref="IIntakeDoorReturn"/>, task 013), the document decision
/// (<see cref="InheritedAccessPermission.DecideDocument"/>) and the thread post. <i>Extension</i> - 013 left the door body to each door;
/// the release decision and writer sit beside <see cref="CoreAncestorResolver"/>'s document decision, not here. <i>Cost of doing
/// nothing</i> - an approved Front Door run is held <c>intake.return_unavailable</c>, and the requester never sees the review or gets a
/// bell (FR-13 b).</para>
/// </remarks>
public class FrontDoorReturn : IIntakeDoorReturn
{
    /// <summary>The run marker of the return message (<c>intake-return-msg:{runId}</c>).</summary>
    public const string MessageMarker = "return-msg";

    /// <summary>The message's fixed text (ADR-015: no content). The request number follows it.</summary>
    internal const string MessageText = "Your request has been reviewed; the documents are on the request.";

    private const string RequestNumberColumn = "sprk_servicerequestnumber";
    private const string CreatedByColumn = "createdby";

    private readonly IntakeRunStore _store;
    private readonly ISpeFileOperations _files;
    private readonly CoreAncestorResolver _release;
    private readonly RecordContainerResolver _containers;
    private readonly ContactUserRepresentation _people;
    private readonly CommunicationService _communication;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<FrontDoorReturn> _logger;

    public FrontDoorReturn(
        IntakeRunStore store,
        ISpeFileOperations files,
        CoreAncestorResolver release,
        RecordContainerResolver containers,
        ContactUserRepresentation people,
        CommunicationService communication,
        IGenericEntityService entities,
        ILogger<FrontDoorReturn> logger)
    {
        _store = store;
        _files = files;
        _release = release;
        _containers = containers;
        _people = people;
        _communication = communication;
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public int Channel => IntakeChannels.FrontDoor;

    /// <summary>The message marker's key for <paramref name="runId"/>: <c>intake-return-msg:{runId:N}</c>.</summary>
    internal static string MessageKey(Guid runId) => IntakeRunJobHandler.MarkerKey(MessageMarker, runId);

    /// <inheritdoc />
    public async Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Markers.ContainsKey(MessageMarker))
        {
            // The release landed before this marker was written, and the message was posted (or its outcome is unknown): never again.
            _logger.LogInformation("Front Door return of run {RunId}: the message marker is down; nothing more to do", context.RunId);
            return IntakeDoorReturnOutcome.Returned;
        }

        var selected = await SelectOutputsAsync(context, cancellationToken).ConfigureAwait(false);
        if (selected.Refusal is { } refusal)
        {
            return HoldRelease(context, refusal);
        }

        var plan = await _release.PlanReturnReleaseAsync(selected.DocumentIds, cancellationToken).ConfigureAwait(false);
        if (plan.Held is { } held)
        {
            return HoldRelease(context, held);
        }

        int released;
        try
        {
            released = await _release.ExecuteReturnReleaseAsync(plan, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Front Door return of run {RunId}: the release write failed ({ExceptionType}); nothing was released",
                context.RunId, ex.GetType().Name);
            return HoldRelease(context, "release_write_failed");
        }

        _logger.LogInformation(
            "Front Door return of run {RunId}: {Released} output(s) released, {Done} already released, {Kept} kept narrowed by hand",
            context.RunId, released,
            plan.Rows.Count(r => r.Kind == CoreAncestorResolver.ReturnReleaseKind.AlreadyReleased),
            plan.Rows.Count(r => r.Kind == CoreAncestorResolver.ReturnReleaseKind.KeptByHand));

        return await PostMessageOnceAsync(context, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IntakeDoorReturnOutcome> PostMessageOnceAsync(IntakeReturnContext context, CancellationToken ct)
    {
        Guid? author;
        string? number;
        try
        {
            author = await ResolveAuthorUserAsync(context.RequestId, ct).ConfigureAwait(false);
            number = (await _entities.RetrieveAsync(IntakeRunStore.RequestEntity, context.RequestId, [RequestNumberColumn], ct)
                .ConfigureAwait(false)).GetAttributeValue<string>(RequestNumberColumn);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Front Door return of run {RunId}: the message author or request could not be read ({ExceptionType})",
                context.RunId, ex.GetType().Name);
            return IntakeDoorReturnOutcome.Held(IntakeRunCodes.ReturnMessageFailed, "message_input_unreadable");
        }

        if (author is not { } systemUserId || systemUserId == Guid.Empty)
        {
            _logger.LogWarning("Front Door return of run {RunId}: no single approving attorney resolves as the message author", context.RunId);
            return IntakeDoorReturnOutcome.Held(IntakeRunCodes.ReturnMessageFailed, "author_unavailable");
        }

        var body = string.IsNullOrWhiteSpace(number) ? MessageText : $"{MessageText} Request {number.Trim()}.";
        var principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = Guid.Empty,
            SystemUserId = systemUserId,
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
        };

        // Marker BEFORE the post (FR-07; one message per run).
        await context.WriteMarkerAsync(MessageMarker, MessageKey(context.RunId), ct).ConfigureAwait(false);
        try
        {
            await PostMessageAsync(context.RequestId, body, principal, ct).ConfigureAwait(false);
        }
        catch (SdapProblemException problem)
        {
            // A coded refusal wrote nothing anyone can see (the thread step's 503 retired its row): take the marker back, so a
            // re-drive posts the one message.
            _logger.LogWarning("Front Door return of run {RunId}: the message was not posted ({ProblemCode}); the run is held",
                context.RunId, problem.Code);
            try
            {
                await context.WriteMarkerAsync(MessageMarker, null, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("Front Door return of run {RunId}: the message marker could not be taken back ({ExceptionType})",
                    context.RunId, ex.GetType().Name);
                return IntakeDoorReturnOutcome.Held(IntakeRunCodes.ReturnMessageFailed, "marker_not_released");
            }

            return IntakeDoorReturnOutcome.Held(IntakeRunCodes.ReturnMessageFailed, "message_not_posted");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The post may have landed: the marker stays (at most one message), and the run is held for an administrator.
            _logger.LogWarning("Front Door return of run {RunId}: the message post faulted ({ExceptionType}); its outcome is unknown",
                context.RunId, ex.GetType().Name);
            return IntakeDoorReturnOutcome.Held(IntakeRunCodes.ReturnMessageFailed, "message_outcome_unknown");
        }

        _logger.LogInformation("Front Door return of run {RunId}: the return message was posted on request {RequestId}",
            context.RunId, context.RequestId);
        return IntakeDoorReturnOutcome.Returned;
    }

    private sealed record Selection(IReadOnlyList<Guid> DocumentIds, string? Refusal);

    /// <summary>The run's approved ReturnRoles outputs, by deterministic id, with the harness's provenance; or the closed reason why not.</summary>
    private async Task<Selection> SelectOutputsAsync(IntakeReturnContext context, CancellationToken ct)
    {
        if (context.ReturnDocumentRoles.Count == 0)
        {
            return new Selection([], "no_return_outputs");
        }

        var ids = new List<Guid>();
        foreach (var (subject, role) in ReturnSlots(context))
        {
            // Owner 2026-12-02: external + clean only. A role outside the harness's ReturnRoles (the internal redline) is never released.
            if (!NdaIntakeHarness.ReturnRoles.Contains(role, StringComparer.Ordinal))
            {
                return new Selection([], "role_not_returnable");
            }

            if (!context.DocumentIdsByRole.TryGetValue(IntakeSubjectKeys.Scope(role, subject), out var documentId)
                || documentId != NdaIntakeHarness.OutputDocumentIdFor(context.RunId, role, subject))
            {
                _logger.LogWarning("Front Door return of run {RunId}: subject {Subject}'s {Role} output is not at the harness's id",
                    context.RunId, subject, role);
                return new Selection([], "output_id_mismatch");
            }

            if (!context.ApprovedVersions.TryGetValue(documentId, out var approved) || string.IsNullOrWhiteSpace(approved))
            {
                return new Selection([], "output_not_approved");
            }

            try
            {
                var row = await _entities.RetrieveAsync(
                    IntakeRunStore.DocumentEntity, documentId, [IntakeRunStore.DocumentRequest, CreatedByColumn], ct).ConfigureAwait(false);
                if (row.GetAttributeValue<EntityReference>(IntakeRunStore.DocumentRequest)?.Id != context.RequestId
                    || !await IsCreatedByTheBffIdentityAsync(row, ct).ConfigureAwait(false))
                {
                    return new Selection([], "output_provenance");
                }

                var current = await ReadCurrentVersionAsync(documentId, ct).ConfigureAwait(false);
                if (!string.Equals(current, approved, StringComparison.Ordinal))
                {
                    return new Selection([], current is null ? "output_version_unreadable" : "output_version_changed");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("Front Door return of run {RunId}: output {DocumentId} could not be checked ({ExceptionType})",
                    context.RunId, documentId, ex.GetType().Name);
                return new Selection([], "output_unreadable");
            }

            ids.Add(documentId);
        }

        return new Selection(ids, null);
    }

    /// <summary>
    /// Task 021c-3: every (subject, role) the release must cover, subject by subject. The subjects are subject 0 plus every subject a
    /// stored output key names (<see cref="IntakeSubjectKeys.Split"/>), so a subject whose returned output is missing or moved holds the
    /// whole run instead of being skipped; each subject's roles are the run's <see cref="IntakeReturnContext.ReturnDocumentRoles"/>. One
    /// subject: exactly the roles, in order, at today's keys and ids.
    /// </summary>
    private static IEnumerable<(int Subject, string Role)> ReturnSlots(IntakeReturnContext context)
    {
        var subjects = context.DocumentIdsByRole.Keys
            .Select(key => IntakeSubjectKeys.Split(key).Subject)
            .Append(0)
            .Distinct()
            .Order()
            .ToList();
        var roles = context.ReturnDocumentRoles.Distinct(StringComparer.Ordinal).ToList();
        return subjects.SelectMany(subject => roles.Select(role => (subject, role)));
    }

    private IntakeDoorReturnOutcome HoldRelease(IntakeReturnContext context, string reason)
    {
        _logger.LogWarning("Front Door return of run {RunId}: nothing released ({ReasonCode}); the run is held", context.RunId, reason);
        return IntakeDoorReturnOutcome.Held(IntakeRunCodes.ReturnReleaseFailed, reason);
    }

    /// <summary>The output's current SPE version id (the one task 017 recorded at approval), or null when it has none.</summary>
    internal virtual async Task<string?> ReadCurrentVersionAsync(Guid documentId, CancellationToken ct)
    {
        var location = await _store.ReadDocumentLocationAsync(documentId, ct).ConfigureAwait(false);
        return location is { } at ? await _files.GetCurrentVersionIdAsync(at.DriveId, at.ItemId, ct).ConfigureAwait(false) : null;
    }

    /// <summary>The harness's provenance: the row was created by the BFF identity.</summary>
    internal virtual Task<bool> IsCreatedByTheBffIdentityAsync(Entity row, CancellationToken ct) =>
        _containers.IsRowCreatedByTheBffIdentityAsync(row, ct);

    /// <summary>
    /// The approving attorney as a systemuser: the request's claimer contact (task 017 approves only with a claim, by a contact that
    /// represents exactly the approver) and the ONE user it represents. Null when there is no claimer or not exactly one user.
    /// </summary>
    internal virtual async Task<Guid?> ResolveAuthorUserAsync(Guid requestId, CancellationToken ct)
    {
        var request = await _store.ReadApprovalRequestAsync(requestId, ct).ConfigureAwait(false);
        if (request?.ClaimedByContactId is not { } contact)
        {
            return null;
        }

        var represented = await _people.ResolveAsync(contact, rootIsRestricted: null, BindingColumnMissingPolicy.DecideOnLink, ct)
            .ConfigureAwait(false);
        return represented.Status is ContactRepresentationStatus.Read or ContactRepresentationStatus.ColumnMissing
               && represented.Users.Count == 1
            ? represented.Users[0].SystemUserId
            : null;
    }

    /// <summary>The one post regarding the request (a seam so the door tests can name the outcome).</summary>
    internal virtual Task PostMessageAsync(Guid requestId, string body, CallerPrincipal author, CancellationToken ct) =>
        _communication.PostToRecordThreadAsync(IntakeRunStore.RequestEntity, requestId, body, author, ct);
}
