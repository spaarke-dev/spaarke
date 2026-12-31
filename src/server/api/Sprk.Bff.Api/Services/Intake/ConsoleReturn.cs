using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The Console door's Return (spaarke-intake-pipeline-r1 task 022, FR-14): on the Return stage of an approved Console run, the approved
/// ReturnRoles outputs are released on the request, exactly as the Front Door releases them (<see cref="IntakeDoorReturnBase"/>), then
/// the submitter gets ONE in-app notification (the Dataverse <c>appnotification</c> bell) that the review came back.
/// </summary>
/// <remarks>
/// <para><b>Order: release (all or nothing), then the one bell.</b> A release that fails holds the run as before, and no bell is sent.
/// After the release lands, the bell's marker (<see cref="BellMarker"/>, key <c>intake-return-bell:{runId}</c>) is written through the
/// delivery's fenced run write BEFORE the notification, so a redelivered or re-driven Return sends no second bell (the pattern of
/// <see cref="FrontDoorReturn.MessageMarker"/>).</para>
/// <para><b>The bell is a courtesy, never a gate</b> (owner 2026-12-10). The submitter watches the request in the Console; the bell only
/// tells them the review came back. So the bell's reads and the notification create never hold the run: no submitter systemuser, an unreadable run or
/// request row, or a notification write that fails each logs a code (<see cref="BellCodes"/>) and the return completes. The marker
/// write is a run write and fails like any run write: a retryable delivery failure (on the last delivery the run ends exhausted). Known limit: the marker stays
/// down when the write fails (its outcome may be unknown), so a failed bell is not retried: at most one bell per run, possibly none.</para>
/// <para><b>Recipient.</b> The run's <c>sprk_initiatedby</c> (<see cref="IntakeRunStore.RunInitiatedBy"/>), a <c>systemuser</c> lookup
/// that <see cref="IntakeRequestSubmitService"/> sets from the acting person when the Console submits. The request row has no systemuser
/// requester (its owner is the owning team). A run with no initiator gets no bell.</para>
/// <para><b>Text and logs (ADR-015).</b> A fixed title and sentence plus the request number (<c>sprk_servicerequestnumber</c>); no document
/// or clause text. The bell links to the request record. Logs carry ids and codes only.</para>
/// <para>§11: <i>Existing</i> - <see cref="FrontDoorReturn"/>'s release, now <see cref="IntakeDoorReturnBase"/>; the internal-user bell
/// writer <see cref="NotificationService"/>; <see cref="FrontDoorReturn"/>'s marker-before-send pattern. <i>Extension</i> - a door
/// registers one <see cref="IIntakeDoorReturn"/> per channel (task 013), so the Console needs its own slot, and it adds the bell by calling
/// <see cref="NotificationService"/> (no new service). <i>Cost of doing nothing</i> - every Console run is held at Return
/// (<c>intake.return_unavailable</c>) and FR-14's "the outputs come back on the request" fails; without the bell an internal submitter gets
/// no signal that the review came back (the record-thread post the Front Door uses reaches only the External SPA's feed).</para>
/// </remarks>
public class ConsoleReturn : IntakeDoorReturnBase
{
    /// <summary>The run marker of the return bell (<c>intake-return-bell:{runId}</c>).</summary>
    public const string BellMarker = "return-bell";

    /// <summary>The bell's fixed title (ADR-015: no content).</summary>
    internal const string BellTitle = "Your request has been reviewed";

    /// <summary>The bell's fixed title when the run had nothing to return: nobody reviewed it yet.</summary>
    internal const string NothingToReturnTitle = "Your report was sent to docketing";

    /// <summary>The bell's fixed body without a request number.</summary>
    internal const string BellBodyWithoutNumber = "The documents are on the request.";

    /// <summary>The bell's fixed body without a request number, when not every output was returned.</summary>
    internal const string SomeReturnedBodyWithoutNumber = "The result is on the request.";

    /// <summary>The bell's fixed body without a request number, when the run finishes without documents.</summary>
    internal const string WithoutDocumentsBodyWithoutNumber = "No documents are returned with it.";

    /// <summary>The bell's category (the Info icon; <see cref="NotificationService"/>).</summary>
    internal const string BellCategory = "intake";

    private const string RequestNumberColumn = "sprk_servicerequestnumber";

    /// <summary>The closed codes logged when no bell is sent; none of them holds the run.</summary>
    internal static class BellCodes
    {
        /// <summary>The run names no submitter systemuser.</summary>
        public const string SubmitterUnavailable = "submitter_unavailable";

        /// <summary>The run's submitter or the request's number could not be read.</summary>
        public const string InputUnreadable = "bell_input_unreadable";

        /// <summary>The notification write failed (its outcome may be unknown; the marker stays).</summary>
        public const string NotCreated = "bell_not_created";
    }

    private readonly IGenericEntityService _entities;
    private readonly NotificationService _notifications;
    private readonly ILogger<ConsoleReturn> _logger;

    public ConsoleReturn(
        IntakeRunStore store,
        ISpeFileOperations files,
        CoreAncestorResolver release,
        RecordContainerResolver containers,
        IGenericEntityService entities,
        NotificationService notifications,
        ILogger<ConsoleReturn> logger)
        : base("Console", store, files, release, containers, entities, logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public override int Channel => IntakeChannels.Console;

    /// <summary>The bell marker's key for <paramref name="runId"/>: <c>intake-return-bell:{runId:N}</c>.</summary>
    internal static string BellKey(Guid runId) => IntakeRunJobHandler.MarkerKey(BellMarker, runId);

    /// <summary>The bell's body for a request number (none: the fixed sentence without it).</summary>
    private static string BellBody(Returned documents, string? requestNumber)
    {
        var number = string.IsNullOrWhiteSpace(requestNumber) ? null : requestNumber.Trim();
        return documents switch
        {
            Returned.None => number is null ? WithoutDocumentsBodyWithoutNumber : $"No documents are returned with request {number}.",
            Returned.Nothing => number is null ? NothingToReturnText : $"{NothingToReturnText} Request {number}.",
            Returned.Some => number is null ? SomeReturnedBodyWithoutNumber : $"The result is on request {number}.",
            _ => number is null ? BellBodyWithoutNumber : $"The documents are on request {number}.",
        };
    }

    /// <inheritdoc />
    public override async Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Markers.ContainsKey(BellMarker))
        {
            // The release landed before this marker was written, and the bell was sent (or its outcome is unknown): never again.
            _logger.LogInformation("Console return of run {RunId}: the bell marker is down; nothing more to do", context.RunId);
            return IntakeDoorReturnOutcome.Returned;
        }

        // Task 022: the release (all or nothing) is shared with the Front Door (IntakeDoorReturnBase). A held release sends no bell.
        var (held, documents) = await ReleaseOutputsAsync(context, cancellationToken).ConfigureAwait(false);
        if (held is not null)
        {
            return held;
        }

        await SendBellOnceAsync(context, documents, cancellationToken).ConfigureAwait(false);
        return IntakeDoorReturnOutcome.Returned;
    }

    /// <summary>The one bell to the submitter, after the release. Never holds the run: every failure logs a code and returns.</summary>
    private async Task SendBellOnceAsync(IntakeReturnContext context, Returned documents, CancellationToken ct)
    {
        Guid? submitter;
        string? number;
        try
        {
            submitter = await ResolveSubmitterUserAsync(context.RunId, ct).ConfigureAwait(false);
            if (submitter is not { } user || user == Guid.Empty)
            {
                _logger.LogWarning("Console return of run {RunId}: no bell ({Code}); the return stands",
                    context.RunId, BellCodes.SubmitterUnavailable);
                return;
            }

            number = (await _entities.RetrieveAsync(IntakeRunStore.RequestEntity, context.RequestId, [RequestNumberColumn], ct)
                .ConfigureAwait(false)).GetAttributeValue<string>(RequestNumberColumn);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Console return of run {RunId}: no bell ({Code}, {ExceptionType}); the return stands",
                context.RunId, BellCodes.InputUnreadable, ex.GetType().Name);
            return;
        }

        // Marker BEFORE the bell (FR-07; one bell per run). A marker write that fails is the delivery's fenced write failing: it
        // propagates as a retryable delivery failure, as in FrontDoorReturn, and the re-drive counts the release as done.
        await context.WriteMarkerAsync(BellMarker, BellKey(context.RunId), ct).ConfigureAwait(false);
        try
        {
            await CreateBellAsync(submitter.Value, context.RequestId,
                documents == Returned.Nothing ? NothingToReturnTitle : BellTitle, BellBody(documents, number), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Known limit: the write may have landed, so the marker stays (at most one bell); the bell is a courtesy, so the run is not held.
            _logger.LogWarning("Console return of run {RunId}: no bell ({Code}, {ExceptionType}); the return stands",
                context.RunId, BellCodes.NotCreated, ex.GetType().Name);
            return;
        }

        _logger.LogInformation("Console return of run {RunId}: the return bell was sent to user {UserId} for request {RequestId}",
            context.RunId, submitter.Value, context.RequestId);
    }

    /// <summary>
    /// The submitter as a systemuser: the run's <c>sprk_initiatedby</c> lookup (set from the acting person when the Console submitted).
    /// Null when the run names none.
    /// </summary>
    internal virtual async Task<Guid?> ResolveSubmitterUserAsync(Guid runId, CancellationToken ct)
    {
        var run = await _entities.RetrieveAsync(IntakeRunStore.RunEntity, runId, [IntakeRunStore.RunInitiatedBy], ct).ConfigureAwait(false);
        return run?.GetAttributeValue<EntityReference>(IntakeRunStore.RunInitiatedBy) is { LogicalName: "systemuser", Id: var id } && id != Guid.Empty
            ? id
            : null;
    }

    /// <summary>The one notification, linked to the request record (the pattern of <c>GrantAccessNotifier</c>).</summary>
    private Task<Guid> CreateBellAsync(Guid userId, Guid requestId, string title, string body, CancellationToken ct) =>
        _notifications.CreateNotificationAsync(
            userId: userId,
            title: title,
            body: body,
            category: BellCategory,
            actionUrl: $"/main.aspx?etn={IntakeRunStore.RequestEntity}&id={requestId:D}&pagetype=entityrecord",
            regardingId: requestId,
            actionTitle: "Open request",
            cancellationToken: ct);
}
