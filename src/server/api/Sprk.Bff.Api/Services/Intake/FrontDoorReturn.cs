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
/// <see cref="CoreAncestorResolver.PlanReturnReleaseAsync"/> (only the until-return hold is lifted, never below the run's subject documents), and the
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
/// <para><b>Task 022:</b> steps 1 and 2 (which documents, the release) are <see cref="IntakeDoorReturnBase"/>'s, shared with <see cref="ConsoleReturn"/>; this door adds the message.</para>
/// <para>§11: <i>Existing</i> - the per-door Return slot (<see cref="IIntakeDoorReturn"/>, task 013), the document decision
/// (<see cref="InheritedAccessPermission.DecideDocument"/>) and the thread post. <i>Extension</i> - 013 left the door body to each door;
/// the release decision and writer sit beside <see cref="CoreAncestorResolver"/>'s document decision, not here. <i>Cost of doing
/// nothing</i> - an approved Front Door run is held <c>intake.return_unavailable</c>, and the requester never sees the review or gets a
/// bell (FR-13 b).</para>
/// </remarks>
public class FrontDoorReturn : IntakeDoorReturnBase
{
    /// <summary>The run marker of the return message (<c>intake-return-msg:{runId}</c>).</summary>
    public const string MessageMarker = "return-msg";

    /// <summary>The message's fixed text (ADR-015: no content). The request number follows it.</summary>
    internal const string MessageText = "Your request has been reviewed; the documents are on the request.";

    /// <summary>The message's fixed text when not every output was returned.</summary>
    internal const string SomeReturnedText = "Your request has been reviewed; the result is on the request.";

    private const string RequestNumberColumn = "sprk_servicerequestnumber";

    private readonly IntakeRunStore _store;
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
        : base("Front Door", store, files, release, containers, entities, logger)
    {
        _store = store;
        _people = people;
        _communication = communication;
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public override int Channel => IntakeChannels.FrontDoor;

    /// <summary>The message marker's key for <paramref name="runId"/>: <c>intake-return-msg:{runId:N}</c>.</summary>
    internal static string MessageKey(Guid runId) => IntakeRunJobHandler.MarkerKey(MessageMarker, runId);

    /// <inheritdoc />
    public override async Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.NothingToReturn)
        {
            // The message is written in the approving attorney's name and this run has none. The status email tells the requester.
            _logger.LogInformation("Front Door return of run {RunId}: the run has nothing to return; no message is posted", context.RunId);
            return IntakeDoorReturnOutcome.Returned;
        }

        if (context.Markers.ContainsKey(MessageMarker))
        {
            // The release landed before this marker was written, and the message was posted (or its outcome is unknown): never again.
            _logger.LogInformation("Front Door return of run {RunId}: the message marker is down; nothing more to do", context.RunId);
            return IntakeDoorReturnOutcome.Returned;
        }

        // Task 022: the release (all or nothing) is shared with the Console door (IntakeDoorReturnBase).
        var (held, documents) = await ReleaseOutputsAsync(context, cancellationToken).ConfigureAwait(false);
        if (held is not null)
        {
            return held;
        }

        var text = documents switch
        {
            Returned.None => WithoutDocumentsText,
            Returned.Some => SomeReturnedText,
            _ => MessageText,
        };
        return await PostMessageOnceAsync(context, text, released: documents != Returned.None, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IntakeDoorReturnOutcome> PostMessageOnceAsync(IntakeReturnContext context, string text, bool released, CancellationToken ct)
    {
        IntakeDoorReturnOutcome HoldMessage(string detail) =>
            IntakeDoorReturnOutcome.Held(IntakeRunCodes.ReturnMessageFailed, detail, released ? (ReleasedMarker, "1") : null);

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
            return HoldMessage("message_input_unreadable");
        }

        if (author is not { } systemUserId || systemUserId == Guid.Empty)
        {
            _logger.LogWarning("Front Door return of run {RunId}: no single approving attorney resolves as the message author", context.RunId);
            return HoldMessage("author_unavailable");
        }

        var body = string.IsNullOrWhiteSpace(number) ? text : $"{text} Request {number.Trim()}.";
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
                return HoldMessage("marker_not_released");
            }

            return HoldMessage("message_not_posted");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The post may have landed: the marker stays (at most one message), and the run is held for an administrator.
            _logger.LogWarning("Front Door return of run {RunId}: the message post faulted ({ExceptionType}); its outcome is unknown",
                context.RunId, ex.GetType().Name);
            return HoldMessage("message_outcome_unknown");
        }

        _logger.LogInformation("Front Door return of run {RunId}: the return message was posted on request {RequestId}",
            context.RunId, context.RequestId);
        return IntakeDoorReturnOutcome.Returned;
    }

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
