using System.Text.Encodings.Web;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs.Handlers;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The email door's Return (spaarke-intake-pipeline-r1 task 043, FR-20): the approved ReturnRoles outputs are released on the request
/// (<see cref="IntakeDoorReturnBase"/>), then ONE email replies to the requester's own message from the shared mailbox, app-only, with
/// the approved versions attached, To the requester and Cc the approving attorney.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> Everything that can be known to fail is read BEFORE the release (requester, attorney, mailbox, message to reply
/// to, attachment sizes, an output a person kept restricted), so such a hold releases and sends nothing. Then the release, the marker
/// (<c>intake-return-email:{runId}</c>), and the send.</para>
/// <para><b>At most one email per run.</b> The marker is written before the send and taken back only when the email provably did not go
/// out (<see cref="EbillingNotificationJobHandler.SendProvablyDidNotGoOut"/>), so a re-drive then sends it. Any other fault keeps the
/// marker and holds the run.</para>
/// <para><b>Text and logs (ADR-015).</b> Fixed text, the request number and the attorney's name; no document or clause text. Logs carry
/// ids and codes only.</para>
/// <para>§11: <i>Existing</i> - the per-door Return slot (task 013), the shared release, and <see cref="CommunicationService.SendAsync"/>.
/// <i>Extension</i> - none of them knows who an email request is returned to or with which files. <i>Cost of doing nothing</i> - a
/// request that came in by email is held at Return and the requester never gets the reviewed documents (FR-20).</para>
/// </remarks>
public class EmailReturn : IntakeDoorReturnBase
{
    /// <summary>The run marker of the return email (<c>intake-return-email:{runId}</c>).</summary>
    public const string EmailMarker = "return-email";

    /// <summary>The email's fixed text (ADR-015: no content).</summary>
    internal const string EmailText = "Your request has been reviewed. The reviewed documents are attached.";

    /// <summary>The closed sub-codes of this door's holds, for the run's admin-attention text.</summary>
    internal static class Holds
    {
        public const string DoorOff = "email_door_off";
        public const string InputUnreadable = "message_input_unreadable";
        public const string NoRequester = "requester_unavailable";
        public const string NoAttorney = "attorney_unavailable";
        public const string NoMailbox = "mailbox_unavailable";
        public const string NoThreadParent = "thread_parent_unavailable";
        public const string OutputKeptRestricted = "output_kept_restricted";
        public const string SizeUnreadable = "output_size_unreadable";
        public const string TooLarge = "outputs exceed the 35 MB email limit";
        public const string FileTooLargeForReply = "an output exceeds the 3 MB limit of a threaded reply attachment";
        public const string NotSent = "message_not_sent";
        public const string OutcomeUnknown = "message_outcome_unknown";
        public const string MarkerNotReleased = "marker_not_released";
    }

    private const string ContactEntity = "contact";

    private readonly IntakeRunStore _store;
    private readonly ISpeFileOperations _files;
    private readonly CommunicationService _communication;
    private readonly ApprovedSenderValidator _senders;
    private readonly IGenericEntityService _entities;
    private readonly IOptionsMonitor<IntakePipelineOptions> _options;
    private readonly ILogger<EmailReturn> _logger;

    public EmailReturn(
        IntakeRunStore store,
        ISpeFileOperations files,
        CoreAncestorResolver release,
        RecordContainerResolver containers,
        CommunicationService communication,
        ApprovedSenderValidator senders,
        IGenericEntityService entities,
        IOptionsMonitor<IntakePipelineOptions> options,
        ILogger<EmailReturn> logger)
        : base("Email", store, files, release, containers, entities, logger)
    {
        _store = store;
        _files = files;
        _communication = communication;
        _senders = senders;
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public override int Channel => IntakeChannels.Email;

    /// <summary>The email marker's key for <paramref name="runId"/>: <c>intake-return-email:{runId:N}</c>.</summary>
    internal static string EmailKey(Guid runId) => IntakeRunJobHandler.MarkerKey(EmailMarker, runId);

    /// <summary>Who the email goes to, who is Cc'd and named, where it goes from and what it replies to.</summary>
    private sealed record Addressing(
        string Requester, string AttorneyAddress, string AttorneyName, string Mailbox, string Parent, string Reference);

    /// <inheritdoc />
    public override async Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Markers.ContainsKey(EmailMarker))
        {
            // The email was sent, or its outcome is unknown: never again.
            _logger.LogInformation("Email return of run {RunId}: the email marker is down; nothing more to do", context.RunId);
            return IntakeDoorReturnOutcome.Returned;
        }

        // ADR-032: the email door's switch, as the mailbox step reads it.
        if (!IntakeMailboxStep.IsSwitchedOn(_options))
        {
            return Hold(context, IntakeRunCodes.ReturnUnavailable, Holds.DoorOff);
        }

        Addressing? addressing;
        string missing;
        try
        {
            (addressing, missing) = await ResolveAddressingAsync(context.RequestId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Email return of run {RunId}: the request, a contact or the thread could not be read ({ExceptionType})",
                context.RunId, ex.GetType().Name);
            return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.InputUnreadable);
        }

        if (addressing is null)
        {
            return Hold(context, IntakeRunCodes.ReturnMessageFailed, missing);
        }

        IReadOnlyList<CommunicationPostSendAttachment> attachments = [];
        var held = await ReleaseOutputsAsync(context, cancellationToken, async (outputs, keptByHand) =>
        {
            // An output a person kept restricted is not emailed, and the email is never a part of the outputs.
            if (keptByHand > 0)
            {
                return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.OutputKeptRestricted);
            }

            var (pins, refusal) = await PinOutputsAsync(context, outputs, cancellationToken).ConfigureAwait(false);
            attachments = pins;
            return refusal is null ? null : Hold(context, IntakeRunCodes.ReturnMessageFailed, refusal);
        }).ConfigureAwait(false);
        if (held is not null)
        {
            return held;
        }

        return await SendOnceAsync(context, addressing, attachments, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Everything the email needs besides its files; or null with the sub-code of what is missing.</summary>
    private async Task<(Addressing? Addressing, string Missing)> ResolveAddressingAsync(Guid requestId, CancellationToken ct)
    {
        var request = await _entities.RetrieveAsync(
            IntakeRunStore.RequestEntity, requestId,
            [
                IntakeRequesterThread.RequestedByColumn, IntakeRequesterThread.RequestNumberColumn,
                IntakeRequestSubmitService.RequestCommunication, IntakeRunStore.RequestClaimedBy,
            ],
            ct).ConfigureAwait(false);

        var requester = await IntakeRequesterThread.ResolveRecipientAsync(_entities, request, ct).ConfigureAwait(false);
        if (requester is null)
        {
            return (null, Holds.NoRequester);
        }

        // The approving attorney: the request's claimer (task 017 approves only with a claim).
        if (request.GetAttributeValue<EntityReference>(IntakeRunStore.RequestClaimedBy) is not { Id: var claimer } || claimer == Guid.Empty)
        {
            return (null, Holds.NoAttorney);
        }

        var attorney = await _entities.RetrieveAsync(ContactEntity, claimer, ["fullname", "emailaddress1"], ct).ConfigureAwait(false);
        var attorneyAddress = IntakeRequesterThread.Usable(attorney.GetAttributeValue<string>("emailaddress1"));
        var attorneyName = attorney.GetAttributeValue<string>("fullname")?.Trim();
        if (attorneyAddress is null || string.IsNullOrEmpty(attorneyName))
        {
            return (null, Holds.NoAttorney);
        }

        var mailbox = IntakeRequesterThread.ResolveMailbox(_senders);
        if (mailbox is null)
        {
            return (null, Holds.NoMailbox);
        }

        var parent = await IntakeRequesterThread.ResolveThreadParentAsync(
            _entities, requestId, request.GetAttributeValue<EntityReference>(IntakeRequestSubmitService.RequestCommunication)?.Id,
            mailbox, requester, ct).ConfigureAwait(false);
        if (parent is null)
        {
            return (null, Holds.NoThreadParent);
        }

        var reference = IntakeRequesterThread.Reference(
            request.GetAttributeValue<string>(IntakeRequesterThread.RequestNumberColumn), requestId);
        return (new Addressing(requester, attorneyAddress, attorneyName, mailbox, parent, reference), string.Empty);
    }

    /// <summary>The approved version of each output to attach; or the sub-code of why they cannot be emailed.</summary>
    private async Task<(IReadOnlyList<CommunicationPostSendAttachment> Pins, string? Refusal)> PinOutputsAsync(
        IntakeReturnContext context, IReadOnlyList<Guid> outputs, CancellationToken ct)
    {
        var pins = new List<CommunicationPostSendAttachment>(outputs.Count);
        long total = 0;
        long largest = 0;
        try
        {
            foreach (var documentId in outputs)
            {
                // The selection just checked that the file is at its approved version, so its size is that version's.
                if (await ReadOutputFileAsync(documentId, ct).ConfigureAwait(false) is not { } file)
                {
                    return ([], Holds.SizeUnreadable);
                }

                total += file.Size;
                largest = Math.Max(largest, file.Size);
                pins.Add(new CommunicationPostSendAttachment(documentId.ToString("D"), context.ApprovedVersions[documentId], file.ItemId));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Email return of run {RunId}: an output's size could not be read ({ExceptionType})",
                context.RunId, ex.GetType().Name);
            return ([], Holds.SizeUnreadable);
        }

        if (total > CommunicationService.MaxTotalAttachmentSizeBytes)
        {
            return ([], Holds.TooLarge);
        }

        // The reply is threaded, and a threaded reply has its own limit per file: a larger one would be refused after the release.
        return largest > EmailChannelSender.MaxReplyAttachmentBytes ? ([], Holds.FileTooLargeForReply) : (pins, null);
    }

    private async Task<IntakeDoorReturnOutcome> SendOnceAsync(
        IntakeReturnContext context, Addressing to, IReadOnlyList<CommunicationPostSendAttachment> attachments, CancellationToken ct)
    {
        var email = new SendCommunicationRequest
        {
            To = [to.Requester],
            Cc = [to.AttorneyAddress],
            Subject = $"Request {to.Reference}: reviewed documents",
            Body = BuildBody(to.Reference, to.AttorneyName),
            BodyFormat = BodyFormat.HTML,
            SendMode = SendMode.SharedMailbox,
            FromMailbox = to.Mailbox,
            CommunicationType = CommunicationType.Email,
            CorrelationId = context.CorrelationId,
            Associations = [new CommunicationAssociation { EntityType = IntakeRunStore.RequestEntity, EntityId = context.RequestId }],
            InReplyToMessageId = to.Parent,
            ReplyParentSetByServer = true,
            AttachmentDocumentIds = attachments.Select(a => a.DocumentId).ToArray(),
            PinnedAttachments = attachments,
        };

        // Marker BEFORE the send (FR-07; one email per run).
        await context.WriteMarkerAsync(EmailMarker, EmailKey(context.RunId), ct).ConfigureAwait(false);
        try
        {
            await SendEmailAsync(email, ct).ConfigureAwait(false);
        }
        catch (SdapProblemException problem) when (EbillingNotificationJobHandler.SendProvablyDidNotGoOut(problem))
        {
            _logger.LogWarning("Email return of run {RunId}: the email was not sent ({ProblemCode}); the run is held",
                context.RunId, problem.Code);
            try
            {
                await context.WriteMarkerAsync(EmailMarker, null, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("Email return of run {RunId}: the email marker could not be taken back ({ExceptionType})",
                    context.RunId, ex.GetType().Name);
                return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.MarkerNotReleased);
            }

            return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.NotSent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The email may have gone out: the marker stays, and the run is held for an administrator.
            _logger.LogWarning("Email return of run {RunId}: the send faulted ({ProblemCode}, {ExceptionType}); its outcome is unknown",
                context.RunId, (ex as SdapProblemException)?.Code ?? "none", ex.GetType().Name);
            return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.OutcomeUnknown);
        }

        _logger.LogInformation("Email return of run {RunId}: the return email was sent for request {RequestId} ({Count} attachments)",
            context.RunId, context.RequestId, attachments.Count);
        return IntakeDoorReturnOutcome.Returned;
    }

    /// <summary>The body: the fixed sentence, the request number and the attorney's name, each encoded.</summary>
    internal static string BuildBody(string reference, string attorneyName)
    {
        var encoder = HtmlEncoder.Default;
        return $"<p>{encoder.Encode(EmailText)}</p><p>Request: {encoder.Encode(reference)}</p>"
               + $"<p>Reviewed by {encoder.Encode(attorneyName)}</p>";
    }

    private IntakeDoorReturnOutcome Hold(IntakeReturnContext context, string code, string detail)
    {
        _logger.LogWarning("Email return of run {RunId}: no email is sent ({ReasonCode}); the run is held", context.RunId, detail);
        return IntakeDoorReturnOutcome.Held(code, detail);
    }

    /// <summary>An output's drive item id and size, or null when either cannot be told.</summary>
    internal virtual async Task<(string ItemId, long Size)?> ReadOutputFileAsync(Guid documentId, CancellationToken ct)
    {
        if (await _store.ReadDocumentLocationAsync(documentId, ct).ConfigureAwait(false) is not { } at)
        {
            return null;
        }

        var file = await _files.GetFileMetadataAsync(at.DriveId, at.ItemId, ct).ConfigureAwait(false);
        return file?.Size is { } size ? (at.ItemId, size) : null;
    }

    /// <summary>The one send, app-only from the shared mailbox (a seam so the door tests can name the outcome).</summary>
    internal virtual Task SendEmailAsync(SendCommunicationRequest email, CancellationToken ct) =>
        _communication.SendAsync(email, httpContext: null, ct);
}
