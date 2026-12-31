using System.Globalization;
using System.Text.Encodings.Web;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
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
/// to, the approved files, attachment sizes, the outputs' levels, the filing), so such a hold releases and sends nothing. Then the release, the marker
/// (<c>intake-return-email:{runId}</c>), and the send.</para>
/// <para><b>The approval is for these files and this recipient.</b> The files (<see cref="IntakeReturnContext.ApprovedFiles"/>) and the
/// requester with its address (<see cref="IntakeReturnContext.ApprovedRecipient"/>) must be the approved ones. A run whose approval stored
/// neither is held. The email replies to an email that was received, never to one the mailbox sent.</para>
/// <para><b>The filing is checked again</b> on every attempt that can send, last before the release. The request must not have ended. The run's emails and the request must
/// be filed under ordinary records only (<see cref="IntakeMailboxStep.ReadOrdinaryFilingAsync"/>), every output must have the ordinary
/// level after the release, and no No Access entry may keep the requester from the request or a record above it
/// (<see cref="IAccessibleRecordSetService.CheckGranteeNoAccessAsync"/>). A no and a "cannot be told" each hold the run.</para>
/// <para><b>The attorney</b> is the contact who approved the run, stored with the approval, whoever the request is assigned to now.</para>
/// <para><b>At most one email per run.</b> The marker is written before the send and taken back only when the email provably did not go
/// out (<see cref="SendProvablyDidNotGoOut"/>), so a re-drive then sends it. Otherwise the marker stays, and its value is the send's
/// state: <see cref="EmailKey"/> (started), <see cref="SentKey"/>, or <see cref="UnknownKey"/>. A delivery that finds it started holds
/// the run. One that finds it sent answers Returned. One that finds it unknown answers Returned only when an administrator re-drove the
/// run since (the marker keeps the run's re-drive count of that moment); any other delivery holds the run again. None of them sends. The
/// unknown state is written only with its hold (<see cref="IntakeDoorReturnOutcome.Marker"/>), so a re-drive settles the run only after an
/// administrator could read what to check.</para>
/// <para><b>Text and logs (ADR-015).</b> Fixed text, the request number and the attorney's name; no document or clause text. Logs carry
/// ids and codes only.</para>
/// <para>§11: <i>Existing</i> - the per-door Return slot (task 013), the shared release, and <see cref="CommunicationService.SendAsync"/>.
/// <i>Extension</i> - none of them knows who an email request is returned to or with which files. <i>Cost of doing nothing</i> - a
/// request that came in by email is held at Return and the requester never gets the reviewed documents (FR-20).</para>
/// </remarks>
public class EmailReturn : IntakeDoorReturnBase
{
    /// <summary>The run marker of the return email; its value is the state of the send.</summary>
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

        /// <summary>The requester or its address is not the one the run was approved for, or the approval stored none.</summary>
        public const string RequesterChanged = "requester_changed";

        /// <summary>The approval did not store which files it was for.</summary>
        public const string ApprovedFilesUnknown = "approved_files_unknown";

        /// <summary>The request is closed, returned or inactive.</summary>
        public const string RequestEnded = "request_ended";

        /// <summary>The request did not come in by email: it is never answered by email.</summary>
        public const string NotAnEmailRequest = "not_an_email_request";

        /// <summary>An output does not have the ordinary level after the release: a person, a parent or a subject document narrowed it.</summary>
        public const string OutputKeptRestricted = "output_kept_restricted";

        /// <summary>An email of the run or the request is under a secure record, or restricted itself or through a record above it.</summary>
        public const string FilingNotOrdinary = "filing_not_ordinary";
        public const string FilingUnknown = "filing_unknown";

        /// <summary>A No Access entry keeps the requester from the request or from a record it is filed under.</summary>
        public const string RequesterNoAccess = "requester_no_access";
        public const string RequesterAccessUnknown = "requester_access_unknown";
        public const string SizeUnreadable = "output_size_unreadable";
        public const string TooLarge = "outputs exceed the 35 MB email limit";
        public const string FileTooLargeForReply = "an output exceeds the 3 MB limit of a threaded reply attachment";
        public const string NotSent = "message_not_sent";
        public const string OutcomeUnknown = "email_outcome_unknown";
        public const string MarkerNotReleased = "marker_not_released";
    }

    /// <summary>
    /// This door's refusals that are raised only before the channel's send request, on top of the shared rule
    /// (<see cref="EbillingNotificationJobHandler.SendProvablyDidNotGoOut"/>). A code belongs here only when every throw of it on the
    /// send this door makes is before that request; the task note lists them.
    /// </summary>
    internal static readonly IReadOnlySet<string> PreSendRefusalCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        // The attachments.
        "ATTACHMENT_LIMIT_EXCEEDED", "ATTACHMENT_LOOKUP_FAILED", "ATTACHMENT_NOT_FOUND", "ATTACHMENT_MISSING_SPE_REF",
        "ATTACHMENT_DOWNLOAD_FAILED", CommunicationService.AttachmentVersionUnavailableCode,
        // The storage checks.
        RecordContainerResolver.DocumentStorageUnverifiedCode, SpeContainerOwnershipGuard.NotOwnedErrorCode,
        // The owner of the email's record.
        RecordOwnerRefusal.ParentUnresolved, RecordOwnerRefusal.ParentUndetermined, RecordOwnerRefusal.SecureParentNotIsolated,
        RecordOwnerRefusal.SecureOwnerTeamUnresolved, RecordOwnerRefusal.SecureBusinessUnitAmbiguous,
        RecordOwnerRefusal.NoDefaultOwnerTeam, RecordOwnerRefusal.ActingUserUnresolved, RecordOwnerRefusal.NoOwnerSource,
        RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved, RecordOwnerRefusal.IpOwnerTeamUnresolved,
        // The threaded reply.
        EmailChannelSender.ReplyParentNotFoundCode, EmailChannelSender.ReplyAttachmentTooLargeCode,
    };

    private const string ContactEntity = "contact";
    private const string StateColumn = "statecode";

    private readonly IntakeRunStore _store;
    private readonly ISpeFileOperations _files;
    private readonly CommunicationService _communication;
    private readonly ApprovedSenderValidator _senders;
    private readonly IGenericEntityService _entities;
    private readonly IntakeMailboxStep _mail;
    private readonly IAccessibleRecordSetService _access;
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
        IntakeMailboxStep mail,
        IAccessibleRecordSetService access,
        IOptionsMonitor<IntakePipelineOptions> options,
        ILogger<EmailReturn> logger)
        : base("Email", store, files, release, containers, entities, logger)
    {
        _store = store;
        _files = files;
        _communication = communication;
        _senders = senders;
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _mail = mail ?? throw new ArgumentNullException(nameof(mail));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public override int Channel => IntakeChannels.Email;

    /// <summary>The email marker's key for <paramref name="runId"/>: <c>intake-return-email:{runId:N}</c>.</summary>
    internal static string EmailKey(Guid runId) => IntakeRunJobHandler.MarkerKey(EmailMarker, runId);

    /// <summary>The marker's value once the email was sent.</summary>
    internal static string SentKey(Guid runId) => EmailKey(runId) + ":sent";

    /// <summary>
    /// The marker's value once the send's outcome is not known: it ends in the run's re-drive count of that moment, which only an
    /// administrator's re-drive raises (<see cref="IntakeRunStore.RecordRedriveAsync"/>), never a retry or a redelivery.
    /// </summary>
    internal static string UnknownKey(Guid runId, int redriveCount) =>
        UnknownPrefix(runId) + redriveCount.ToString(CultureInfo.InvariantCulture);

    private static string UnknownPrefix(Guid runId) => EmailKey(runId) + ":unknown:";

    /// <summary>True when this door's send is KNOWN to have failed before the email left.</summary>
    internal static bool SendProvablyDidNotGoOut(SdapProblemException problem) =>
        EbillingNotificationJobHandler.SendProvablyDidNotGoOut(problem) || PreSendRefusalCodes.Contains(problem.Code);

    /// <summary>Who the email goes to, who is Cc'd and named, where it goes from and what it replies to.</summary>
    private sealed record Addressing(
        Guid RequesterContactId, string Requester, string AttorneyAddress, string AttorneyName, string Mailbox, string Parent, string Reference);

    /// <inheritdoc />
    public override async Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.NothingToReturn)
        {
            // The reply names the approving attorney and this run has none. The status email tells the requester.
            _logger.LogInformation("Email return of run {RunId}: the run has nothing to return; no reply is sent", context.RunId);
            return IntakeDoorReturnOutcome.Returned;
        }

        if (context.Markers.TryGetValue(EmailMarker, out var state))
        {
            return await SettleAsync(context, state, cancellationToken).ConfigureAwait(false);
        }

        // ADR-032: the email door's switch, as the mailbox step reads it.
        if (!IntakeMailboxStep.IsSwitchedOn(_options))
        {
            return Hold(context, IntakeRunCodes.ReturnUnavailable, Holds.DoorOff);
        }

        if (string.IsNullOrEmpty(context.ApprovedFiles))
        {
            return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.ApprovedFilesUnknown);
        }

        Addressing? addressing;
        string missing;
        try
        {
            (addressing, missing) = await ResolveAddressingAsync(context, cancellationToken).ConfigureAwait(false);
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
        var (held, documents) = await ReleaseOutputsAsync(context, cancellationToken, async (outputs, narrowed) =>
        {
            // A narrowed output is not emailed, and the email is never a part of the outputs.
            if (narrowed > 0)
            {
                return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.OutputKeptRestricted);
            }

            var (pins, refusal) = await PinOutputsAsync(context, outputs, cancellationToken).ConfigureAwait(false);
            attachments = pins;
            refusal ??= await CheckFilingAsync(context, addressing.RequesterContactId, cancellationToken).ConfigureAwait(false);
            return refusal is null ? null : Hold(context, IntakeRunCodes.ReturnMessageFailed, refusal);
        }).ConfigureAwait(false);
        if (held is not null)
        {
            return held;
        }

        // Without documents nothing is released, and the requester is written to only where the request may be answered now, as always.
        if (documents == Returned.None
            && await CheckFilingAsync(context, addressing.RequesterContactId, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return Hold(context, IntakeRunCodes.ReturnMessageFailed, refused);
        }

        return await SendOnceAsync(context, addressing, attachments, documents, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The sub-code of why the outputs may not be returned where the request is filed now, or null when they may. The request's own No
    /// Access entries and those of every record above it count, for the requester and the organizations the requester belongs to.
    /// </summary>
    private async Task<string?> CheckFilingAsync(IntakeReturnContext context, Guid requesterContactId, CancellationToken ct)
    {
        IReadOnlyList<(string Table, Guid Id)>? above;
        try
        {
            if (await _store.ReadRequestAsync(context.RequestId, ct).ConfigureAwait(false) is not { } request)
            {
                return Holds.FilingUnknown;
            }

            // Only a request that came in by email is answered by email, whatever its run's correlation says.
            if (request.Channel != IntakeChannels.Email)
            {
                return Holds.NotAnEmailRequest;
            }

            if (request.IsEnded)
            {
                return Holds.RequestEnded;
            }

            var run = await _store.ReadRunAdminAsync(context.RunId, ct).ConfigureAwait(false);
            if (IntakeMailboxStep.EmailOfRun(context.RequestId, context.RunId, run?.CorrelationId) is not { } email)
            {
                return Holds.FilingUnknown;
            }

            above = await _mail.ReadOrdinaryFilingAsync(email, context.RequestId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Email return of run {RunId}: where the request is filed could not be told ({ExceptionType})",
                context.RunId, ex.GetType().Name);
            return Holds.FilingUnknown;
        }

        if (above is null)
        {
            return Holds.FilingNotOrdinary;
        }

        foreach (var (table, id) in above.Prepend((IntakeRunStore.RequestEntity, context.RequestId)))
        {
            // The check reads the contact's own organizations itself.
            var answer = await _access.CheckGranteeNoAccessAsync(table, id, requesterContactId, [], ct).ConfigureAwait(false);
            if (answer != NoAccessCheckAnswer.Allowed)
            {
                return answer == NoAccessCheckAnswer.Denied ? Holds.RequesterNoAccess : Holds.RequesterAccessUnknown;
            }
        }

        return null;
    }

    /// <summary>Everything the email needs besides its files; or null with the sub-code of what is missing.</summary>
    private async Task<(Addressing? Addressing, string Missing)> ResolveAddressingAsync(IntakeReturnContext context, CancellationToken ct)
    {
        var requestId = context.RequestId;
        var request = await _entities.RetrieveAsync(
            IntakeRunStore.RequestEntity, requestId,
            [
                IntakeRequesterThread.RequestedByColumn, IntakeRequesterThread.RequestNumberColumn,
                IntakeRequestSubmitService.RequestCommunication,
            ],
            ct).ConfigureAwait(false);

        if (request.GetAttributeValue<EntityReference>(IntakeRequesterThread.RequestedByColumn) is not { Id: var requesterContactId }
            || requesterContactId == Guid.Empty)
        {
            return (null, Holds.NoRequester);
        }

        // Read once: the address that is compared with the approval is the address the email goes to.
        var contact = await _entities.RetrieveAsync(
            ContactEntity, requesterContactId, [IntakeRequesterThread.AddressColumn, StateColumn], ct).ConfigureAwait(false);
        var address = contact.GetAttributeValue<string>(IntakeRequesterThread.AddressColumn);
        if (IsInactive(contact) || IntakeRequesterThread.Usable(address) is not { } requester)
        {
            return (null, Holds.NoRequester);
        }

        if (!string.Equals(IntakeApprovalFingerprint.OfRecipient(requesterContactId, address), context.ApprovedRecipient, StringComparison.Ordinal))
        {
            return (null, Holds.RequesterChanged);
        }

        // The approving attorney, stored with the approval: a later change of the assignment does not change who approved.
        if (context.ApprovedByContactId is not { } approver || approver == Guid.Empty)
        {
            return (null, Holds.NoAttorney);
        }

        var attorney = await _entities.RetrieveAsync(
            ContactEntity, approver, ["fullname", IntakeRequesterThread.AddressColumn, StateColumn], ct).ConfigureAwait(false);
        var attorneyAddress = IntakeRequesterThread.Usable(attorney.GetAttributeValue<string>(IntakeRequesterThread.AddressColumn));
        var attorneyName = attorney.GetAttributeValue<string>("fullname")?.Trim();
        if (IsInactive(attorney) || attorneyAddress is null || string.IsNullOrEmpty(attorneyName))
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
            mailbox, requester, ct, receivedOnly: true).ConfigureAwait(false);
        if (parent is null)
        {
            return (null, Holds.NoThreadParent);
        }

        var reference = IntakeRequesterThread.Reference(
            request.GetAttributeValue<string>(IntakeRequesterThread.RequestNumberColumn), requestId);
        return (new Addressing(requesterContactId, requester, attorneyAddress, attorneyName, mailbox, parent.MessageId, reference), string.Empty);
    }

    private static bool IsInactive(Entity contact) => contact.GetAttributeValue<OptionSetValue>(StateColumn) is { Value: not 0 };

    /// <summary>The approved version of each output to attach; or the sub-code of why they cannot be emailed.</summary>
    private async Task<(IReadOnlyList<CommunicationPostSendAttachment> Pins, string? Refusal)> PinOutputsAsync(
        IntakeReturnContext context, IReadOnlyList<ApprovedOutput> outputs, CancellationToken ct)
    {
        var pins = new List<CommunicationPostSendAttachment>(outputs.Count);
        long total = 0;
        long largest = 0;
        try
        {
            foreach (var output in outputs)
            {
                // The selection just checked that this file is the approved one at its approved version, so its size is that version's.
                if ((await _files.GetFileMetadataAsync(output.DriveId, output.ItemId, ct).ConfigureAwait(false))?.Size is not { } size)
                {
                    return ([], Holds.SizeUnreadable);
                }

                total += size;
                largest = Math.Max(largest, size);
                pins.Add(new CommunicationPostSendAttachment(
                    output.DocumentId.ToString("D"), context.ApprovedVersions[output.DocumentId], output.ItemId));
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
        IntakeReturnContext context, Addressing to, IReadOnlyList<CommunicationPostSendAttachment> attachments, Returned documents,
        CancellationToken ct)
    {
        var none = documents == Returned.None;
        var email = new SendCommunicationRequest
        {
            To = [to.Requester],
            Cc = [to.AttorneyAddress],
            Subject = none ? $"Request {to.Reference}: reviewed" : $"Request {to.Reference}: reviewed documents",
            Body = BuildBody(to.Reference, to.AttorneyName, none ? WithoutDocumentsText : EmailText),
            BodyFormat = BodyFormat.HTML,
            SendMode = SendMode.SharedMailbox,
            FromMailbox = to.Mailbox,
            CommunicationType = CommunicationType.Email,
            CorrelationId = context.CorrelationId,
            Associations = [new CommunicationAssociation { EntityType = IntakeRunStore.RequestEntity, EntityId = context.RequestId }],
            InReplyToMessageId = to.Parent,
            ReplyParentSetByServer = true,
            AttachmentDocumentIds = none ? null : attachments.Select(a => a.DocumentId).ToArray(),
            PinnedAttachments = none ? null : attachments,
        };

        // Marker BEFORE the send (FR-07; one email per run).
        await context.WriteMarkerAsync(EmailMarker, EmailKey(context.RunId), ct).ConfigureAwait(false);
        try
        {
            await SendEmailAsync(email, ct).ConfigureAwait(false);
        }
        catch (SdapProblemException problem) when (SendProvablyDidNotGoOut(problem))
        {
            _logger.LogWarning("Email return of run {RunId}: the email was not sent ({ProblemCode}); the run is held",
                context.RunId, problem.Code);
            try
            {
                // Nothing was sent: taken back even when the delivery is being stopped, so the next one can send.
                await context.WriteMarkerAsync(EmailMarker, null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Email return of run {RunId}: the email marker could not be taken back ({ExceptionType})",
                    context.RunId, ex.GetType().Name);
                return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.MarkerNotReleased);
            }

            return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.NotSent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // An interrupted delivery leaves the marker as started (the send reports a cancellation as its own failure), so the
            // next delivery holds the run.
            ct.ThrowIfCancellationRequested();

            // The email may have gone out: the marker stays, and the run is held for an administrator.
            _logger.LogWarning("Email return of run {RunId}: the send faulted ({ProblemCode}, {ExceptionType}); its outcome is unknown",
                context.RunId, (ex as SdapProblemException)?.Code ?? "none", ex.GetType().Name);
            return await HoldUnknownAsync(context, ct).ConfigureAwait(false);
        }

        await MarkSentAsync(context).ConfigureAwait(false);
        _logger.LogInformation("Email return of run {RunId}: the return email was sent for request {RequestId} ({Count} attachments)",
            context.RunId, context.RequestId, attachments.Count);
        return IntakeDoorReturnOutcome.Returned;
    }

    /// <summary>
    /// The answer of a delivery that finds the email marker down; it never sends. Sent, or re-driven by an administrator after an unknown
    /// outcome was held: returned. Unknown without that (a retry or a redelivery): held again, the count on the marker unchanged. Started
    /// (a delivery stopped before the send's answer, or its hold was not stored): held as unknown for the first time.
    /// </summary>
    private async Task<IntakeDoorReturnOutcome> SettleAsync(IntakeReturnContext context, string state, CancellationToken ct)
    {
        var prefix = UnknownPrefix(context.RunId);
        if (state != SentKey(context.RunId))
        {
            if (!state.StartsWith(prefix, StringComparison.Ordinal))
            {
                return await HoldUnknownAsync(context, ct).ConfigureAwait(false);
            }

            if (!int.TryParse(state.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var recorded)
                || await ReadRedriveCountAsync(context, ct).ConfigureAwait(false) is not { } count
                || count <= recorded)
            {
                return Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.OutcomeUnknown);
            }
        }

        _logger.LogInformation("Email return of run {RunId}: the email marker is settled; nothing more to do", context.RunId);
        return IntakeDoorReturnOutcome.Returned;
    }

    /// <summary>
    /// Holds the run for an unknown outcome; the hold sets the marker to unknown at the run's re-drive count. When the count cannot be read
    /// the marker stays as started, because nothing could tell a re-drive from a retry, and the next delivery asks again.
    /// </summary>
    private async Task<IntakeDoorReturnOutcome> HoldUnknownAsync(IntakeReturnContext context, CancellationToken ct) =>
        Hold(context, IntakeRunCodes.ReturnMessageFailed, Holds.OutcomeUnknown,
            await ReadRedriveCountAsync(context, ct).ConfigureAwait(false) is { } count ? UnknownKey(context.RunId, count) : null);

    /// <summary>The run's re-drive count, or null when it cannot be read.</summary>
    private async Task<int?> ReadRedriveCountAsync(IntakeReturnContext context, CancellationToken ct)
    {
        try
        {
            return (await _store.ReadRunAdminAsync(context.RunId, ct).ConfigureAwait(false))?.RedriveCount;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Email return of run {RunId}: the run's re-drive count could not be read ({ExceptionType})",
                context.RunId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Records on the marker that the email was sent. Never throws: the email has gone out.</summary>
    private async Task MarkSentAsync(IntakeReturnContext context)
    {
        try
        {
            await context.WriteMarkerAsync(EmailMarker, SentKey(context.RunId), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Email return of run {RunId}: the sent email could not be recorded on the marker ({ExceptionType})",
                context.RunId, ex.GetType().Name);
        }
    }

    /// <summary>The body: the fixed sentence, the request number and the attorney's name, each encoded.</summary>
    internal static string BuildBody(string reference, string attorneyName, string text = EmailText)
    {
        var encoder = HtmlEncoder.Default;
        return $"<p>{encoder.Encode(text)}</p><p>Request: {encoder.Encode(reference)}</p>"
               + $"<p>Reviewed by {encoder.Encode(attorneyName)}</p>";
    }

    private IntakeDoorReturnOutcome Hold(IntakeReturnContext context, string code, string detail, string? marker = null)
    {
        _logger.LogWarning("Email return of run {RunId}: no email is sent ({ReasonCode}); the run is held", context.RunId, detail);
        return IntakeDoorReturnOutcome.Held(code, detail, marker is null ? null : (EmailMarker, marker));
    }

    /// <summary>The one send, app-only from the shared mailbox (a seam so the door tests can name the outcome).</summary>
    internal virtual Task SendEmailAsync(SendCommunicationRequest email, CancellationToken ct) =>
        _communication.SendAsync(email, httpContext: null, ct);
}
