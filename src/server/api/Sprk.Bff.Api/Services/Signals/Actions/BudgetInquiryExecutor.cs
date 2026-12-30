using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Signals.Actions;

/// <summary>What the decision commit route (task 043) hands the Inquiry executor. The body arrives as text from the
/// wizard (ADR-013: the executor makes no AI call).</summary>
/// <param name="MatterId">The matter the inquiry is filed under (<c>sprk_regardingmatter</c>).</param>
/// <param name="To">Recipient addresses (at least one).</param>
/// <param name="Subject">Email subject; also the service request's name.</param>
/// <param name="Body">Email body, as the human edited and confirmed it in the wizard.</param>
/// <param name="Confirmed">True only when the wizard's Confirm step ran (D-52). Anything else makes the executor do nothing.</param>
/// <param name="OutsideFirmId">The outside firm (<c>sprk_organization</c>) the inquiry is to. Only the caller knows which of the matter's two firm slots it is; it is written to <c>sprk_regardingorganization</c> so the disposition is queryable per outside firm.</param>
/// <param name="Cc">Task 190 (D-222): copied recipients, optional. Sent on the email's Cc line and recorded on <c>sprk_communication.sprk_cc</c>.</param>
/// <param name="Bcc">Task 190 (D-222): blind-copied recipients, optional. Sent as Bcc only (never in To, Cc, the subject, the body or a link line) and recorded on <c>sprk_communication.sprk_bcc</c>.</param>
public sealed record BudgetInquiryRequest(
    Guid MatterId, IReadOnlyList<string> To, string Subject, string Body, bool Confirmed, Guid? OutsideFirmId = null,
    IReadOnlyList<string>? Cc = null, IReadOnlyList<string>? Bcc = null);

/// <summary>How an Inquiry execution ended. The commit route records this in the Decision Record's step list.</summary>
public enum BudgetInquiryOutcome
{
    /// <summary>The service request exists and the email was sent.</summary>
    Sent,
    /// <summary>Nothing was written or sent: the wizard did not confirm.</summary>
    NotConfirmed,
    /// <summary>Nothing was written or sent: the request is malformed.</summary>
    Invalid,
    /// <summary>Nothing was written or sent: the caller lacks Create on the service request or AppendTo on the matter.</summary>
    Refused,
    /// <summary>DI-183 (#3356): the create was refused BEFORE anything was written (the service's check or owner decision faulted:
    /// <see cref="RecordCreationRefusalKind.Unavailable"/>, or no request or service to create with), so no row exists and nothing was
    /// sent. The action executor answers it as a check that could not be run (<see cref="DecisionExec.CheckFault"/>), not as a failed write.</summary>
    CreateFailed,

    /// <summary>DI-183 (#3356): the create FAULTED after it may have landed (a 5xx, a timeout, a transport fault), so the service request
    /// MAY exist. <see cref="BudgetInquiryResult.ServiceRequestId"/> is the id the create was sent with; nothing was sent. Never resumable:
    /// the person checks for the row first.</summary>
    CreateOutcomeUnknown,
    /// <summary>The service request WAS created but the email was not sent; <see cref="BudgetInquiryResult.ServiceRequestId"/> says which.
    /// Ontology task 191 (D-223): DEFINITELY not sent (<see cref="BudgetInquiryExecutor.DefinitelyNotSent"/>), so sending it once more
    /// cannot deliver it twice.</summary>
    SendFailed,

    /// <summary>Ontology task 191 (D-223): the service request WAS created and the email MAY have gone out (a 5xx, a 408, a timeout, a
    /// cancellation or a transport fault after the request left, or any failure that cannot be placed before the send). Only the
    /// person decides whether it is sent again.</summary>
    SendOutcomeUnknown,
}

/// <summary>The executor's answer. <see cref="ServiceRequestId"/> is set whenever a row was written, even when the send failed.</summary>
/// <param name="ArchivalWarning">Ontology task 176 (D-216): set on a <see cref="BudgetInquiryOutcome.Sent"/> inquiry whose email was sent
/// but NOT archived as .eml (the communication core's <c>ArchivalWarning</c>, for example the matter's container could not be
/// resolved). Server-side text: it can carry an exception message, so it is logged by id and never shown to the caller.</param>
/// <param name="RepliesNotTracked">DI-195 (#3617): true on a <see cref="BudgetInquiryOutcome.Sent"/> inquiry whose reply cannot be filed:
/// the sender's own mailbox is not one Spaarke polls and no single intake mailbox exists to copy the reply to.</param>
/// <param name="ReplyRoutingNotChecked">DI-195 (#3617): true on a <see cref="BudgetInquiryOutcome.Sent"/> inquiry whose reply routing could not
/// be checked (the account or caller reads faulted or timed out), so whether the reply will be filed is not known.</param>
public sealed record BudgetInquiryResult(
    BudgetInquiryOutcome Outcome,
    Guid? ServiceRequestId = null,
    Guid? CommunicationId = null,
    string? Error = null,
    string? ArchivalWarning = null,
    bool RepliesNotTracked = false,
    bool ReplyRoutingNotChecked = false)
{
    public bool Succeeded => Outcome == BudgetInquiryOutcome.Sent;
}

/// <summary>What <see cref="InquiryEmailSender.SendAsync"/> hands back: the tracked communication and the core's archival warning.</summary>
/// <param name="CommunicationId">The <c>sprk_communication</c> id when the core tracked one.</param>
/// <param name="ArchivalWarning">The core's <c>ArchivalWarning</c>: the email went out but the .eml was not archived (D-216).</param>
/// <param name="RepliesNotTracked">DI-195 (#3617): the email went out, but no mailbox Spaarke reads will receive a reply to it.</param>
/// <param name="ReplyRoutingNotChecked">DI-195 (#3617): the email went out, but the check of where a reply goes faulted or timed out.</param>
public sealed record InquirySendResult(
    Guid? CommunicationId, string? ArchivalWarning = null, bool RepliesNotTracked = false, bool ReplyRoutingNotChecked = false);

/// <summary>DI-195 (#3617): where a reply to the inquiry goes. <paramref name="ReplyTo"/> is null for no Reply-To header.</summary>
/// <param name="ReplyTo">The Reply-To addresses (the sender's mailbox, then the intake), or null for none.</param>
/// <param name="RepliesNotTracked">No mailbox Spaarke reads will receive the reply.</param>
/// <param name="NotChecked">The check faulted or timed out; the send proceeds unchanged.</param>
internal sealed record InquiryReplyRouting(IReadOnlyList<string>? ReplyTo, bool RepliesNotTracked, bool NotChecked = false)
{
    /// <summary>No Reply-To and nothing to say: the sender's mailbox is collected, or the check does not apply.</summary>
    internal static readonly InquiryReplyRouting Unchanged = new(null, false);
}

/// <summary>DI-195 (#3617): the send request as it goes to the communication core, with the routing it carries.</summary>
internal sealed record PreparedInquirySend(SendCommunicationRequest Send, InquiryReplyRouting Routing);

/// <summary>
/// The inquiry email send: <see cref="CommunicationService.SendAsync"/> as the signed-in user (OBO), the same core
/// <c>POST /api/communications/send</c> uses. Concrete (ADR-010); <see cref="SendAsync"/> is virtual only as the test seam
/// for the Graph boundary, the <see cref="CommunicationService"/> precedent.
/// </summary>
/// <remarks>Task 160 (D-181): <paramref name="facts"/> adds, at send time, the record link chosen by recipient and the record's name for the
/// footer. Optional so the test seams that build a sender without it keep working; DI always supplies it.
/// <para>DI-195 (#3617): <paramref name="accounts"/> and <paramref name="user"/> add, at send time, the check that a reply will reach a
/// mailbox Spaarke polls (<see cref="ResolveReplyRoutingAsync"/>): the caller's own mailbox address is read as the caller, the receive-enabled
/// accounts as the BFF. Optional like <paramref name="facts"/>: without either, the send is exactly what it was.</para></remarks>
public class InquiryEmailSender(
    CommunicationService communication, IHttpContextAccessor http, InquiryRecordFacts? facts = null,
    CommunicationAccountService? accounts = null, ILogger<InquiryEmailSender>? logger = null, IDataverseUserClient? user = null)
{
    /// <summary>Sends the inquiry email, associated with the matter and the service request. Throws on failure.</summary>
    /// <returns>The <c>sprk_communication</c> id when the core tracked one, and the core's archival warning (D-216: the send is
    /// archived as .eml, and an archive that failed must not vanish).</returns>
    /// <remarks>Ontology task 191 (D-223): a failure before the communication core is called (no request, the record facts, the
    /// send request itself) throws <see cref="InquiryEmailNotSentException"/>: nothing was handed to the core, so nothing was sent.</remarks>
    public virtual async Task<InquirySendResult> SendAsync(BudgetInquiryRequest request, Guid serviceRequestId, CancellationToken ct)
    {
        HttpContext context;
        PreparedInquirySend prepared;
        try
        {
            context = http.HttpContext
                ?? throw new InvalidOperationException("The inquiry email is sent as the signed-in user and needs an HTTP request.");
            prepared = await PrepareAndRouteAsync(request, serviceRequestId, context.User, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new InquiryEmailNotSentException(ex);
        }

        var response = await communication.SendAsync(prepared.Send, context, ct).ConfigureAwait(false);
        return ResultOf(response, prepared.Routing);
    }

    /// <summary>DI-195 (#3617): what the sender hands back: the core's answer and the routing the send went out with.</summary>
    internal static InquirySendResult ResultOf(SendCommunicationResponse response, InquiryReplyRouting routing) =>
        new(response.CommunicationId, response.ArchivalWarning, routing.RepliesNotTracked, routing.NotChecked);

    /// <summary>
    /// DI-195 (#3617): <see cref="PrepareAsync"/> plus the reply routing, exactly as <see cref="SendAsync"/> hands them to the communication
    /// core: the returned request carries the Reply-To the routing chose (none when it chose none). Its own method so a test reaches the real
    /// wiring without a Graph send.
    /// </summary>
    internal async Task<PreparedInquirySend> PrepareAndRouteAsync(
        BudgetInquiryRequest request, Guid serviceRequestId, System.Security.Claims.ClaimsPrincipal caller, CancellationToken ct)
    {
        var send = await PrepareAsync(request, serviceRequestId, ct).ConfigureAwait(false);
        var routing = await ResolveReplyRoutingAsync(caller, request.MatterId, serviceRequestId, ct).ConfigureAwait(false);
        if (routing.ReplyTo is not null)
            send = send with { ReplyTo = routing.ReplyTo };
        return new PreparedInquirySend(send, routing);
    }

    /// <summary>The longest the routing reads (accounts, then the caller's own mailbox address) may take before the check counts as not run.</summary>
    internal static readonly TimeSpan RoutingReadTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// DI-195 (#3617): the inquiry is sent as the signed-in user, so the firm's reply lands in THAT user's mailbox, and inbound capture
    /// reads only the receive-enabled communication accounts. When none of the caller's addresses (the sign-in claims, then their own
    /// <c>systemuser.internalemailaddress</c>) is one of them, the reply is never filed and the inquiry never resolves. Then the reply
    /// also goes to the intake: the ONE receive-enabled account that is the default sender, is really a Shared account (the column was
    /// set, not defaulted) and monitors the Inbox. Reply-To is then the caller's <c>internalemailaddress</c> and the intake. With none,
    /// or more than one, nothing is guessed: no Reply-To and <see cref="InquiryReplyRouting.RepliesNotTracked"/>. Never blocks or fails
    /// the send: a fault or timeout (<see cref="RoutingReadTimeout"/>) leaves it as it was and is flagged
    /// <see cref="InquiryReplyRouting.NotChecked"/>; only the caller's own cancellation propagates. Logs ids only, never an address.
    /// </summary>
    internal async Task<InquiryReplyRouting> ResolveReplyRoutingAsync(
        System.Security.Claims.ClaimsPrincipal principal, Guid matterId, Guid serviceRequestId, CancellationToken ct, TimeSpan? timeout = null)
    {
        // The core refuses a caller with no resolvable address itself (USER_EMAIL_NOT_FOUND); without the services this is the old send.
        if (accounts is null || user is null || string.IsNullOrWhiteSpace(CommunicationService.ResolveUserEmail(principal)))
            return InquiryReplyRouting.Unchanged;

        ct.ThrowIfCancellationRequested();
        // Unlinked from the caller's token on purpose: a timeout is a fault of the check (flagged), never a cancellation.
        using var limit = new CancellationTokenSource(timeout ?? RoutingReadTimeout);
        try
        {
            var receiving = await accounts.QueryReceiveEnabledAccountsStrictAsync(limit.Token).ConfigureAwait(false);
            // Collected = read at its Inbox, where a reply lands: an account monitoring another folder does not capture the reply (Codex P2 on #3625).
            var collected = receiving.Where(MonitorsInbox)
                .Select(a => ApExportDeliveryService.MailboxKey(a.EmailAddress)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            bool IsCollected(string? address) => ApExportDeliveryService.MailboxKey(address) is { } key && collected.Contains(key);

            if (ClaimedAddresses(principal).Any(IsCollected))
                return InquiryReplyRouting.Unchanged;

            // The caller's real mailbox: the sign-in name may not be deliverable, so Reply-To never takes it from a claim.
            var mailbox = await ReadOwnMailboxAsync(principal, limit.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(mailbox))
            {
                logger?.LogWarning(
                    "Budget inquiry reply routing not checked (the caller's mailbox address could not be read); sending without a Reply-To | ServiceRequestId: {ServiceRequestId}, MatterId: {MatterId}",
                    serviceRequestId, matterId);
                return new InquiryReplyRouting(null, false, NotChecked: true);
            }

            mailbox = mailbox.Trim();
            if (IsCollected(mailbox))
                return InquiryReplyRouting.Unchanged;

            var defaultSenders = (await accounts.QuerySendEnabledAccountsStrictAsync(limit.Token).ConfigureAwait(false))
                .Where(a => a.IsDefaultSender)
                .Select(a => a.Id)
                .ToHashSet();
            var intakes = receiving
                .Where(a => defaultSenders.Contains(a.Id)
                    && a.AccountTypeIsSet && a.AccountType == AccountType.SharedAccount
                    && MonitorsInbox(a)
                    && !string.IsNullOrWhiteSpace(a.EmailAddress))
                .ToList();

            if (intakes.Count != 1)
            {
                logger?.LogWarning(
                    "Budget inquiry replies will not be tracked: the sender's mailbox is not monitored and {Candidates} intake mailbox(es) qualify | ServiceRequestId: {ServiceRequestId}, MatterId: {MatterId}",
                    intakes.Count, serviceRequestId, matterId);
                return new InquiryReplyRouting(null, true);
            }

            logger?.LogInformation(
                "Budget inquiry Reply-To set to the sender and the intake mailbox; the sender's mailbox is not monitored | ServiceRequestId: {ServiceRequestId}, MatterId: {MatterId}",
                serviceRequestId, matterId);
            return new InquiryReplyRouting([mailbox, intakes[0].EmailAddress.Trim()], false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger?.LogWarning(ex,
                "Budget inquiry reply routing not checked (a read faulted or timed out); sending without a Reply-To | ServiceRequestId: {ServiceRequestId}, MatterId: {MatterId}",
                serviceRequestId, matterId);
            return new InquiryReplyRouting(null, false, NotChecked: true);
        }
    }

    /// <summary>The addresses the sign-in token carries for the caller: the email claim and the sign-in name.</summary>
    private static IEnumerable<string> ClaimedAddresses(System.Security.Claims.ClaimsPrincipal principal) =>
        new[]
        {
            principal.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value,
            principal.FindFirst("email")?.Value,
            principal.FindFirst("preferred_username")?.Value,
        }.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a!);

    /// <summary>
    /// Whether the account's mailbox is read at its Inbox: the rule inbound capture reads it by (<c>GraphSubscriptionManager</c>,
    /// <c>InboundPollingBackupService</c>): a null folder is "Inbox", anything else is used as the folder name as given.
    /// </summary>
    private static bool MonitorsInbox(CommunicationAccount account) =>
        string.Equals(account.MonitorFolder ?? "Inbox", "Inbox", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The caller's own <c>systemuser.internalemailaddress</c>, read AS THE CALLER and filtered on their Entra object id (enabled users only, issue #1576): one row with a
    /// non-blank address, or null (no oid, a refused read, no row, several rows, a blank address).
    /// </summary>
    private async Task<string?> ReadOwnMailboxAsync(System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        if (CallerResolution.ResolveObjectIdGuid(principal) is not { } oid || oid == Guid.Empty)
            return null;

        var response = await user!.GetAsync(
            $"systemusers?$select=internalemailaddress&$filter=azureactivedirectoryobjectid eq {oid:D} and isdisabled eq false&$top=2", ct).ConfigureAwait(false);
        if (!response.IsSuccess
            || response.Body is not { } body
            || !body.TryGetProperty("value", out var rows)
            || rows.ValueKind != JsonValueKind.Array
            || rows.GetArrayLength() != 1
            || !rows[0].TryGetProperty("internalemailaddress", out var address)
            || address.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return address.GetString();
    }

    /// <summary>
    /// The send request as <see cref="SendAsync"/> hands it to the communication core: the record facts (label and link lines, read
    /// at send time) folded into <see cref="Build"/>. Its own method so the test reaches the real wiring without a Graph send.
    /// </summary>
    internal async Task<SendCommunicationRequest> PrepareAsync(BudgetInquiryRequest request, Guid serviceRequestId, CancellationToken ct)
    {
        // The commit route sets MatterId only for a matter core, so the inquiry's core record is always that matter.
        // Task 190 (D-222): the record link is chosen on To only (a Bcc must not add an "External recipients" line that reveals a hidden
        // recipient), but the record's NAME goes to every recipient, so the label is decided over To, Cc and Bcc.
        var everyone = (request.To ?? []).Concat(request.Cc ?? []).Concat(request.Bcc ?? []).ToArray();
        var extras = facts is null
            ? null
            : await facts.ResolveAsync(BudgetInquiryExecutor.MatterTable, request.MatterId, request.To ?? [], everyone, ct).ConfigureAwait(false);
        return Build(request, serviceRequestId, extras);
    }

    /// <summary>
    /// The send request. The service request is the FIRST (primary) association because
    /// <c>CommunicationService</c> maps only <c>associations[0]</c> to <c>sprk_regarding*</c>: that sets
    /// <c>sprk_communication.sprk_regardingservicerequest</c>, so a reply links to the inquiry through the association
    /// ladder and the footer names the inquiry. Chosen over a follow-up PATCH of
    /// <c>sprk_servicerequest.sprk_regardingcommunication</c> because that is a second write that could fail AFTER the
    /// email went out. Ontology task 176 (D-216): the matter is the second association AND is written as
    /// <c>sprk_regardingmatter</c> (<see cref="CommunicationAssociation.AlsoRegarding"/>), so the email sits in the matter's thread
    /// and takes its access; it is internal-only and archived as .eml. Plain text: the wizard's body is plain text.
    /// <para>Task 160 (D-181; owner 2026-10-23): the service request's <c>EntityName</c> names the RECORD, "{core name} ({core number})"
    /// with no "Budget inquiry:" prefix (the subject already says so), because it is both the footer's record reference and
    /// <c>sprk_communication.sprk_regardingrecordname</c>. When the record's name could not be read it is the inquiry's own name (its
    /// subject), never a logical name and GUID. The link lines follow the body.</para>
    /// </summary>
    internal static SendCommunicationRequest Build(BudgetInquiryRequest request, Guid serviceRequestId, InquiryEmailExtras? extras = null)
    {
        var to = request.To?.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).ToArray() ?? [];
        if (to.Length == 0)
            throw new ArgumentException("An inquiry email needs at least one recipient.", nameof(request));

        // Task 190 (D-222): Cc and Bcc are optional. An address already in To is not repeated in Cc or Bcc, and one in Cc is not repeated in
        // Bcc (any case), so a recipient gets one copy. Empty means null, so a To-only inquiry builds exactly the request it always did.
        var cc = CleanCopies(request.Cc, to);
        var bcc = CleanCopies(request.Bcc, [.. to, .. cc]);

        var lines = extras?.LinkLines ?? [];
        return new SendCommunicationRequest
        {
            To = to,
            Cc = cc.Length > 0 ? cc : null,
            Bcc = bcc.Length > 0 ? bcc : null,
            Subject = request.Subject,
            Body = lines.Count > 0 ? $"{request.Body}\n\n{string.Join("\n", lines)}" : request.Body,
            BodyFormat = BodyFormat.PlainText,
            SendMode = SendMode.User,
            // Ontology task 176 (D-216): archived as .eml and internal-only.
            ArchiveToSpe = true,
            IsInternalOnly = true,
            // Review round 2, item 7: the new matter thread is created Private, so a follow-up posted into it stays internal.
            CreateThreadPrivate = true,
            // ISS-010 part E (#3184): the thread, archive, enrichment, participant index and arrived steps run in the CommunicationPostSend job.
            DeferPostSend = true,
            Associations =
            [
                new CommunicationAssociation
                {
                    EntityType = "sprk_servicerequest",
                    EntityId = serviceRequestId,
                    EntityName = extras?.RecordLabel ?? InquiryRecordFacts.RecordLabel(request.Subject, null),
                },
                // D-216: filed under the matter too (its thread, its access), not only counted.
                new CommunicationAssociation { EntityType = "sprk_matter", EntityId = request.MatterId, AlsoRegarding = true },
            ],
        };
    }

    /// <summary>Trimmed, de-duplicated (any case) addresses of a copy line, without any address in <paramref name="already"/>.</summary>
    private static string[] CleanCopies(IReadOnlyList<string>? addresses, IReadOnlyCollection<string> already) =>
        (addresses ?? [])
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(a => !already.Contains(a, StringComparer.OrdinalIgnoreCase))
            .ToArray();
}

/// <summary>Ontology task 191 (D-223): the inquiry email failed BEFORE it was handed to the communication core, so it was not sent.
/// <see cref="BudgetInquiryExecutor.DefinitelyNotSent"/> reads this marker; the cause is the inner exception.</summary>
internal sealed class InquiryEmailNotSentException(Exception inner)
    : Exception("The inquiry email was not handed to the communication core.", inner);

/// <summary>Task 240: the inquiry's read of the matter's record type threw in <see cref="BudgetInquiryExecutor.ExecuteAsync"/>, before the
/// service request was created, so nothing was written. <see cref="DecisionActionExecutors"/>' inquiry executor answers it as a check that
/// could not be run; the cause is the inner exception.</summary>
internal sealed class InquiryCheckFaultException(Exception inner)
    : Exception("The inquiry could not be checked before it was created.", inner);

/// <summary>
/// The Inquiry (spec FR-36; task 070): creates a <c>sprk_servicerequest</c> with direction Outbound AS THE CALLER and
/// sends the inquiry email. Called by the decision commit route as its LAST external step; it writes no Decision Record
/// and closes no Signal (D-17), opens no chat session (D-52), sets no response-due date (D-56) and has no SLA (D-20).
/// </summary>
/// <remarks>
/// The create is the ONE server create (<see cref="RecordCreationService"/>, as the caller; field-mapping-server-write-path-r1
/// task 017): Create on the table and AppendTo on the matter (NFR-10) are asked AS THE CALLER, then the application writes the
/// row owned by the team <see cref="IRecordOwnershipResolver"/> names, so the row is never left owned by the caller in an
/// ordinary business unit; it carries its I-1 stamp (<c>sprk_regardingmatter</c>) at create.
/// Every refusal precedes any write or send. A send failure after the row exists is reported with the row id, never hidden.
/// </remarks>
public sealed class BudgetInquiryExecutor(
    IDataverseUserClient user,
    InquiryEmailSender email,
    IHttpContextAccessor http,
    ILogger<BudgetInquiryExecutor> logger)
{
    public const string ActionCode = "send-budget-inquiry";

    /// <summary>Commit warning (D-216): the inquiry email went out but was not archived as .eml. A fixed code; the client words it.</summary>
    internal const string EmailNotArchivedWarning = "inquiry_email_not_archived";

    /// <summary>Commit warning (DI-195, #3617): the inquiry email went out, but no mailbox Spaarke reads will receive the reply. A fixed code; the client words it.</summary>
    internal const string RepliesNotTrackedWarning = "inquiry_replies_not_tracked";

    /// <summary>Commit warning (DI-195, #3617): the inquiry email went out, but the check of where its reply goes faulted or timed out. A fixed code; the client words it.</summary>
    internal const string ReplyRoutingNotCheckedWarning = "inquiry_reply_routing_not_checked";
    internal const string Table = "sprk_servicerequest";
    /// <summary>sprk_servicerequest.sprk_direction: Outbound (task 001).</summary>
    internal const int DirectionOutbound = 100000001;
    private const int NameMax = 850;

    private static readonly string[] BaseColumns =
        ["sprk_name", "sprk_direction", "sprk_regardingmatter", "sprk_regardingrecordid", "sprk_regardingrecordtype", "sprk_regardingrecordtypelogicalname"];

    private const string RecordTypeSet = "sprk_recordtype_refs";
    internal const string MatterTable = "sprk_matter";

    /// <summary>
    /// Everything that can refuse the inquiry, WITHOUT writing or sending: confirmation, shape, the matter's record type, and
    /// then the create's own decision (<see cref="RecordCreationService.DecideOnlyAsync"/>: WhoAmI, column policy, Create and
    /// AppendTo as the caller, the pre-write rules, the owner and the secure-matter refusal, the I-1 stamp) on the request
    /// <see cref="ExecuteAsync"/> sends. Returns the refusal (<see cref="BudgetInquiryOutcome.NotConfirmed"/>,
    /// <see cref="BudgetInquiryOutcome.Invalid"/>, <see cref="BudgetInquiryOutcome.Refused"/>, or
    /// <see cref="BudgetInquiryOutcome.CreateFailed"/> for a check that faulted, could not run or met a temporary Dataverse
    /// failure), with the same outcome and words <see cref="ExecuteAsync"/> gives for it on a FIRST send, or <c>null</c> when
    /// the inquiry would proceed. The commit route calls it before its first write so a refusal leaves nothing behind.
    /// </summary>
    /// <remarks>DI-010 (#2484): this used to repeat the create's checks by hand (WhoAmI, Create/AppendTo, an owner question, a
    /// secure-matter refusal), more loosely than the create, so a refusal at the create's steps 2–10 recorded the decision with
    /// no service request and no email. There is no copy now: the preflight asks the create's own steps 1–10. A fault reading
    /// the matter's record type still propagates (the commit route answers it as a preflight that could not run).
    /// <para>This is the FIRST send's preflight only. A resume whose service request already landed creates nothing (it calls
    /// <see cref="SendOnlyAsync"/>), so its preflight is <see cref="SendOnlyPreflightAsync"/>: what send-only checks and the
    /// caller's AppendTo on the records the communication is filed under, never the create's decision, which would refuse an
    /// inquiry whose service request exists (the matter made secure since, the caller's Create removed).</para></remarks>
    public async Task<BudgetInquiryResult?> PreflightAsync(BudgetInquiryRequest request, CancellationToken ct)
    {
        if (Validate(request) is { } invalid)
            return invalid;

        var typed = await ResolveMatterTypeAsync(ct).ConfigureAwait(false);
        if (typed.Refusal is not null)
            return typed.Refusal;

        var item = BuildItem(request, typed.TypeId);
        if (ResolveCreator(request, preflight: true) is not { } resolved)
            return CreatorUnavailable;

        var (context, creator) = resolved;
        var refusal = await creator.DecideOnlyAsync(CreationRequest(item, context), CreationPrincipal(), ct).ConfigureAwait(false);
        if (refusal is null)
            return null;

        logger.LogInformation(
            "Budget inquiry refused by its preflight | MatterId: {MatterId} {Kind} {Code} correlationId={CorrelationId}",
            request.MatterId, refusal.Kind, refusal.Code, context.TraceIdentifier);
        return RefusalResult(refusal, context.TraceIdentifier);
    }

    /// <summary>No request (or no service) to create in: nothing is created, and nothing passes (NFR-01, no fallback).</summary>
    private static BudgetInquiryResult CreatorUnavailable => new(BudgetInquiryOutcome.CreateFailed, Error: "The service request could not be created.");

    /// <summary>
    /// The ONE server create, resolved from the request's services as <c>DecisionRouteCores.CreateChildAsync</c> does (the service
    /// is internal and this executor's constructor is public), or <see langword="null"/> when there is no request or no service
    /// (logged). DI-010: the preflight and the create resolve it the same way; the log says which one could not run.
    /// </summary>
    private (HttpContext Context, RecordCreationService Creator)? ResolveCreator(BudgetInquiryRequest request, bool preflight = false)
    {
        try
        {
            var context = http.HttpContext
                ?? throw new InvalidOperationException("The service request is created as the signed-in user and needs an HTTP request.");
            return (context, context.RequestServices.GetRequiredService<RecordCreationService>());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Before the create is sent: no row exists.
            if (preflight)
                logger.LogWarning(ex, "Budget inquiry check could not run (preflight) | MatterId: {MatterId}", request.MatterId);
            else
                logger.LogWarning(ex, "Budget inquiry service request not created | MatterId: {MatterId}", request.MatterId);
            return null;
        }
    }

    /// <summary>DI-010 (#2484): the create request, the same for the preflight's decision and the create (which adds its id).</summary>
    private static RecordCreationRequest CreationRequest(DataverseWriteItemMapper.MappedItem item, HttpContext context) =>
        new(Table, new RecordCreationPayload.Mapped(item)) { CorrelationId = context.TraceIdentifier };

    /// <summary>The caller, as the create is asked: under their own token, with their Entra object id.</summary>
    private RecordCreationPrincipal CreationPrincipal() => RecordCreationPrincipal.ForCaller(user, CallerObjectId());

    private static BudgetInquiryResult? Validate(BudgetInquiryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!request.Confirmed)
            return new(BudgetInquiryOutcome.NotConfirmed, Error: "The inquiry was not confirmed; nothing was created or sent.");

        if (request.MatterId == Guid.Empty || request.OutsideFirmId == Guid.Empty
            || request.To is not { Count: > 0 } || request.To.Any(string.IsNullOrWhiteSpace)
            || string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.Body))
            return new(BudgetInquiryOutcome.Invalid, Error: "An inquiry needs a matter, at least one recipient, a subject and a message.");

        return null;
    }

    /// <summary>
    /// The <c>sprk_recordtype_ref</c> catalog row for <c>sprk_matter</c>, read AS THE CALLER (the same read the pair rule makes
    /// of the type row). A <c>sprk_servicerequest</c> is a core table with no pair agreement column, so the ADR-024 pair
    /// (<c>sprk_regardingrecordid</c>) is accepted only TYPED (<see cref="CallerWriteAuthorization.PairTargetAsync"/>); an untyped pair
    /// is refused 400 Invalid, however the lookup beside it agrees.
    /// </summary>
    private async Task<(Guid TypeId, BudgetInquiryResult? Refusal)> ResolveMatterTypeAsync(CancellationToken ct)
    {
        var rows = await user.GetAsync(
            $"{RecordTypeSet}?$select=sprk_recordtype_refid&$filter=sprk_recordlogicalname eq '{MatterTable}' and statecode eq 0&$top=2", ct)
            .ConfigureAwait(false);
        if (!rows.IsSuccess)
            return (Guid.Empty, new(BudgetInquiryOutcome.Refused, Error: rows.ErrorMessage ?? "The matter's record type could not be read."));

        if (rows.Body is { } body && body.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
            && value.GetArrayLength() == 1
            && value[0].TryGetProperty("sprk_recordtype_refid", out var id) && id.TryGetGuid(out var typeId) && typeId != Guid.Empty)
            return (typeId, null);

        return (Guid.Empty, new(BudgetInquiryOutcome.Refused, Error: "The matter's record type is not cataloged, so the inquiry cannot be filed. It was NOT created."));
    }

    private static DataverseWriteItemMapper.MappedItem BuildItem(BudgetInquiryRequest request, Guid matterTypeId)
    {
        var lookups = new List<DataverseWriteItemMapper.MappedLookup>
        {
            new("sprk_regardingmatter", MatterTable, "sprk_matters", request.MatterId),
            new("sprk_regardingrecordtype", "sprk_recordtype_ref", RecordTypeSet, matterTypeId),
        };
        var columns = BaseColumns.ToList();
        if (request.OutsideFirmId is { } firm)
        {
            lookups.Add(new("sprk_regardingorganization", "sprk_organization", "sprk_organizations", firm));
            columns.Add("sprk_regardingorganization");
        }

        return new DataverseWriteItemMapper.MappedItem(BuildBody(request, matterTypeId), columns) { Lookups = lookups };
    }

    public async Task<BudgetInquiryResult> ExecuteAsync(BudgetInquiryRequest request, CancellationToken ct)
    {
        if (Validate(request) is { } invalid)
            return invalid;

        (Guid TypeId, BudgetInquiryResult? Refusal) typed;
        try
        {
            typed = await ResolveMatterTypeAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Task 240: a read, before the create: nothing is written. Marked so the action executor can tell it from a fault in the create.
            throw new InquiryCheckFaultException(ex);
        }

        if (typed.Refusal is not null)
            return typed.Refusal;

        var item = BuildItem(request, typed.TypeId);

        // Field-mapping-server-write-path-r1 task 017 (2d-3): the ONE server create, as the caller (ADR-028: WhoAmI, every
        // check, the owner, the I-1 stamp and the post-create steps are the service's). Resolved from the request's services,
        // as DecisionRouteCores.CreateChildAsync does: the service is internal and this executor's constructor is public.
        // No request (or no service) creates nothing (NFR-01, no fallback); the email below needs the request too.
        // DI-183 (#3356): the id is chosen HERE, before the create is sent (as revise-budget chooses its revision id), so a create that
        // faults or times out after Dataverse committed it can still be named.
        var chosenId = FreshRecordId.Create(); // one per create: the create is an upsert by id

        if (ResolveCreator(request) is not { } resolved)
            return CreatorUnavailable;

        var (context, creator) = resolved;
        RecordCreationOutcome created;
        try
        {
            created = await creator.CreateAsync(
                    CreationRequest(item, context) with { PreChosenId = chosenId },
                    CreationPrincipal(),
                    ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The create (step 11) faults and propagates: it may have landed (NFR-03), and an HttpClient timeout is an
            // OperationCanceledException whose token (the caller's) was NOT cancelled. Name the row; only the caller's own
            // cancellation propagates. A fault before the create propagates the same way (a rare argument error), and is named
            // "may have been created", which stays true.
            logger.LogWarning(ex,
                "Budget inquiry service request create did not answer; it may exist | MatterId: {MatterId}, ServiceRequestId: {ServiceRequestId}",
                request.MatterId, chosenId.Value);
            return new(BudgetInquiryOutcome.CreateOutcomeUnknown, chosenId.Value,
                Error: "The service request create did not answer; it may have been created.");
        }

        if (created.Refusal is { } refusal)
        {
            logger.LogInformation(
                "Budget inquiry refused before any send | MatterId: {MatterId} {Kind} {Code} correlationId={CorrelationId}",
                request.MatterId, refusal.Kind, refusal.Code, created.CorrelationId);
            return RefusalResult(refusal, created.CorrelationId);
        }

        if (created.CreatedId is not { } serviceRequestId)
        {
            // Neither a row nor a refusal: nothing is sent (fail closed).
            logger.LogInformation("Budget inquiry refused before any send | MatterId: {MatterId}", request.MatterId);
            return new(BudgetInquiryOutcome.Refused, Error: "The inquiry was not sent.");
        }

        return await SendEmailAsync(request, serviceRequestId).ConfigureAwait(false);
    }

    /// <summary>
    /// Ontology task 191 (D-223): the inquiry email ALONE, for an inquiry whose service request <paramref name="serviceRequestId"/> an
    /// earlier attempt of the same decision already created (the commit route passes the id it stored, never a client value). No
    /// create and no second row: the email is associated with that service request exactly as a first send is.
    /// </summary>
    public async Task<BudgetInquiryResult> SendOnlyAsync(BudgetInquiryRequest request, Guid serviceRequestId, CancellationToken ct)
    {
        if (SendOnlyRefusal(request, serviceRequestId) is { } invalid)
            return invalid;

        ct.ThrowIfCancellationRequested();
        return await SendEmailAsync(request, serviceRequestId).ConfigureAwait(false);
    }

    /// <summary>
    /// DI-010 (#2484): a RESUME's preflight, for an inquiry whose service request <paramref name="serviceRequestId"/> an earlier
    /// attempt created; the commit route asks it before any write or send, and <see cref="SendOnlyAsync"/> then only sends. First
    /// what send-only checks (<see cref="SendOnlyRefusal"/>), then, AS THE CALLER, AppendTo on every record the send files the
    /// <c>sprk_communication</c> under (<see cref="CommunicationAnchors"/>: the matter and the service request). The send writes that
    /// row app-only, so a caller who lost the right to file under either since the first attempt is refused here, not written for.
    /// Never the create's decision: a resume creates nothing, and the first send asked no Create on the communication.
    /// Returns <c>null</c> when it would send. A record that is missing, unreadable or not appendable answers alike: the create's
    /// uniform not-found (<see cref="RefusalResult"/>, <see cref="BudgetInquiryOutcome.Refused"/>). A check that faulted, or the
    /// caller's Dataverse answering with a status a retry may clear, is <see cref="BudgetInquiryOutcome.CreateFailed"/> (a check
    /// that could not run); only the caller's own cancellation propagates.
    /// </summary>
    /// <remarks>DI-010 review K1: until this, the resume asked only <see cref="SendOnlyRefusal"/>, so the app-only communication
    /// write ran without the caller's current AppendTo on the matter.</remarks>
    public async Task<BudgetInquiryResult?> SendOnlyPreflightAsync(BudgetInquiryRequest request, Guid serviceRequestId, CancellationToken ct)
    {
        if (SendOnlyRefusal(request, serviceRequestId) is { } invalid)
            return invalid;

        RecordCreationRefusal? refusal;
        try
        {
            refusal = await CallerMayFileCommunicationUnderAsync(request.MatterId, serviceRequestId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Fail closed: a check that could not be answered never passes. Nothing is sent or written.
            logger.LogWarning(ex,
                "Budget inquiry resume check could not run | MatterId: {MatterId}, ServiceRequestId: {ServiceRequestId}",
                request.MatterId, serviceRequestId);
            return new(BudgetInquiryOutcome.CreateFailed, Error: "The inquiry could not be checked, so it was not sent.");
        }

        if (refusal is null)
            return null;

        var correlationId = http.HttpContext?.TraceIdentifier ?? string.Empty;
        logger.LogInformation(
            "Budget inquiry resume refused before the send | MatterId: {MatterId}, ServiceRequestId: {ServiceRequestId} {Kind} {Code} correlationId={CorrelationId}",
            request.MatterId, serviceRequestId, refusal.Kind, refusal.Code, correlationId);
        return RefusalResult(refusal, correlationId);
    }

    /// <summary>
    /// The records the inquiry's <c>sprk_communication</c> is filed under (<see cref="InquiryEmailSender.Build"/>'s associations): the
    /// service request (<c>sprk_regardingservicerequest</c>, the primary association) and the matter (<c>sprk_regardingmatter</c>,
    /// D-216). The core-ancestor stamp derives the same matter. The outside firm is written on the service request only, never on
    /// the communication. The matter is first, so its refusal answers when both refuse.
    /// </summary>
    internal static DataverseWriteItemMapper.MappedLookup[] CommunicationAnchors(Guid matterId, Guid serviceRequestId) =>
    [
        new("sprk_regardingmatter", MatterTable, "sprk_matters", matterId),
        new("sprk_regardingservicerequest", Table, "sprk_servicerequests", serviceRequestId),
    ];

    /// <summary>
    /// AS THE CALLER (WhoAmI, then <see cref="CallerWriteAuthorization.CheckCallerMayAppendToAsync"/> under their own token): whether
    /// they may file the communication under <see cref="CommunicationAnchors"/>. <c>null</c> when they may; otherwise the refusal, in
    /// the create's own shapes (RecordCreationService's step 1 and step 5 answers), so <see cref="RefusalResult"/> words it as the
    /// first send would. A fault propagates (the caller fails closed).
    /// </summary>
    private async Task<RecordCreationRefusal?> CallerMayFileCommunicationUnderAsync(Guid matterId, Guid serviceRequestId, CancellationToken ct)
    {
        var me = await CallerWriteAuthorization.WhoAmIAsync(user, ct).ConfigureAwait(false);
        if (me.Failure is { } whoFailure)
        {
            return Sprk.Bff.Api.Api.ChildRecordEndpoints.IsUnresolvedCaller(whoFailure)
                ? new RecordCreationRefusal(RecordCreationRefusalKind.PrincipalUnresolved,
                    Sprk.Bff.Api.Api.ChildRecordEndpoints.CallerUnresolvedReasonCode,
                    "You could not be identified in Dataverse, so the inquiry was not sent.")
                { ClientFailure = whoFailure }
                : UpstreamCheckFailed(whoFailure);
        }

        var appendTo = await CallerWriteAuthorization.CheckCallerMayAppendToAsync(
                user, me.SystemUserId, CommunicationAnchors(matterId, serviceRequestId), ct)
            .ConfigureAwait(false);
        if (appendTo.Succeeded)
            return null;
        if (appendTo.ClientFailure is { } failure)
            return UpstreamCheckFailed(failure);

        // Anything else refuses (fail closed) with the uniform not-found: missing, unreadable and unappendable look alike.
        return new RecordCreationRefusal(RecordCreationRefusalKind.NotFoundOrDenied, RecordCreationRefusal.NotFoundCode,
            appendTo.Denied ?? "You do not have permission to file this inquiry under the records it names.")
        { RefusedColumn = appendTo.RefusedColumn };
    }

    /// <summary>A question asked as the caller failed at Dataverse: the create's own upstream shape (its status decides temporary).</summary>
    private static RecordCreationRefusal UpstreamCheckFailed(DataverseUserResponse failure) =>
        new(RecordCreationRefusalKind.Upstream, failure.ErrorCode ?? RecordCreationRefusal.UpstreamCode,
            $"Dataverse refused or failed a check made as you (HTTP {failure.StatusCode}), so the inquiry was not sent.")
        {
            ClientFailure = failure,
        };

    /// <summary>
    /// DI-010 (#2484): everything <see cref="SendOnlyAsync"/> checks before it sends, WITHOUT reading, writing or sending
    /// (confirmation, shape, a known service request), or <c>null</c> when it would send. The first step of a resume's preflight
    /// (<see cref="SendOnlyPreflightAsync"/>), never the create's decision: a resume creates nothing.
    /// </summary>
    internal static BudgetInquiryResult? SendOnlyRefusal(BudgetInquiryRequest request, Guid serviceRequestId)
    {
        if (Validate(request) is { } invalid)
            return invalid;
        return serviceRequestId == Guid.Empty
            ? new(BudgetInquiryOutcome.Invalid, Error: "The earlier attempt's service request is not known.")
            : null;
    }

    /// <summary>The email, last: the row exists, so the outcome from here on ALWAYS carries its id. The send is deliberately not
    /// cancellable: a cancelled caller must not leave an email that may or may not have gone out and no id to list.</summary>
    private async Task<BudgetInquiryResult> SendEmailAsync(BudgetInquiryRequest request, Guid serviceRequestId)
    {
        try
        {
            var sent = await email.SendAsync(request, serviceRequestId, CancellationToken.None).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(sent.ArchivalWarning))
            {
                // D-216: the email is meant to be archived as .eml. The send stands (it is out), but a missing archive is never silent.
                // Ids only: the warning text can carry an exception message, and the core already logged the exception itself.
                logger.LogWarning(
                    "Budget inquiry email sent but not archived | ServiceRequestId: {ServiceRequestId}, CommunicationId: {CommunicationId}",
                    serviceRequestId, sent.CommunicationId);
            }

            return new(BudgetInquiryOutcome.Sent, serviceRequestId, sent.CommunicationId,
                ArchivalWarning: string.IsNullOrWhiteSpace(sent.ArchivalWarning) ? null : sent.ArchivalWarning,
                RepliesNotTracked: sent.RepliesNotTracked,
                ReplyRoutingNotChecked: sent.ReplyRoutingNotChecked);
        }
        catch (Exception ex)
        {
            if (DefinitelyNotSent(ex))
            {
                logger.LogWarning(ex, "Budget inquiry email not sent | ServiceRequestId: {ServiceRequestId}", serviceRequestId);
                return new(BudgetInquiryOutcome.SendFailed, serviceRequestId, Error: "The service request was created but the email was not sent.");
            }

            logger.LogWarning(ex, "Budget inquiry email may have been sent (outcome unknown) | ServiceRequestId: {ServiceRequestId}", serviceRequestId);
            return new(BudgetInquiryOutcome.SendOutcomeUnknown, serviceRequestId,
                Error: "The service request was created; whether the email went out is not known.");
        }
    }

    /// <summary>
    /// Ontology task 191 (D-223): true only when a failed inquiry send PROVABLY did not go out, so sending it once more cannot deliver
    /// it twice. Anything else (a 5xx, a 408, a timeout, a cancellation, a transport fault, or a failure that cannot be placed before
    /// the send) is false: the email may have been sent, and the person chooses.
    /// <list type="bullet">
    /// <item>A failure before the communication core was called (<see cref="InquiryEmailNotSentException"/>).</item>
    /// <item><c>GRAPH_SEND_FAILED</c> whose <see cref="EmailChannelSender.SendOutcomeExtension"/> is
    /// <see cref="EmailChannelSender.SendOutcomeNotSent"/> (the channel's reading of the Graph handler's record, #2779). Without the
    /// extension (the core's catch-all, which also wraps a fault AFTER a send) it is unknown.</item>
    /// <item>Any other <see cref="SdapProblemException"/> with a 4xx status: the communication core's own refusals (validation, the
    /// sender, the record it prepares), all thrown before the send; its steps after the send are best-effort and do not throw.</item>
    /// </list>
    /// </summary>
    internal static bool DefinitelyNotSent(Exception ex) => ex switch
    {
        InquiryEmailNotSentException => true,
        SdapProblemException { Code: GraphSendFailedCode } graph =>
            graph.Extensions is { } extensions
            && extensions.TryGetValue(EmailChannelSender.SendOutcomeExtension, out var outcome)
            && outcome is string text
            && string.Equals(text, EmailChannelSender.SendOutcomeNotSent, StringComparison.Ordinal),
        SdapProblemException refusal => refusal.StatusCode is >= 400 and < 500,
        _ => false,
    };

    /// <summary>The communication core's code for a provider send failure (<see cref="EmailChannelSender"/>).</summary>
    private const string GraphSendFailedCode = "GRAPH_SEND_FAILED";

    /// <summary>
    /// Task 017 (2d-3; ADR-019, NFR-07): a <see cref="RecordCreationService"/> refusal in this executor's EXISTING outcome
    /// contract, by kind (the Office precedent, <c>OfficeService.MapQuickCreateRefusal</c>). A check or owner decision that
    /// faulted (<see cref="RecordCreationRefusalKind.Unavailable"/>, the I-1 stamp's <c>stamp_unavailable</c> included) is
    /// <see cref="BudgetInquiryOutcome.CreateFailed"/>, as the old core's throw was; so is a temporary Dataverse failure of a
    /// question asked as the caller (DI-010: an <see cref="RecordCreationRefusalKind.Upstream"/> refusal whose status,
    /// <see cref="RecordCreationProblemMap.StatusOf"/>, is 429, 503 or 504 — the Office To Do route's reading,
    /// <c>OfficeService.MapTodoRefusal</c>), which a retry may clear. Every other refusal is
    /// <see cref="BudgetInquiryOutcome.Refused"/>, as the old core's refusals were. The text is the shared map's
    /// (<see cref="RecordCreationProblemMap"/>): the uniform not-found, and fixed words for a fault — never Dataverse's.
    /// Used by the preflight and the create alike.
    /// </summary>
    internal static BudgetInquiryResult RefusalResult(RecordCreationRefusal refusal, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        var detail = RecordCreationProblemMap.ToProblemDetails(
            refusal, Table, string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString("N") : correlationId).Detail;
        return new(IsTemporary(refusal) ? BudgetInquiryOutcome.CreateFailed : BudgetInquiryOutcome.Refused, Error: detail);
    }

    /// <summary>A refusal a retry may clear: a check that faulted (<see cref="RecordCreationRefusalKind.Unavailable"/>), or an
    /// <see cref="RecordCreationRefusalKind.Upstream"/> one the shared map reads as 429, 503 or 504. By the caller's own Dataverse
    /// status that is 429, 408, 504, and every status the map does not name (it names only 400, 401, 403, 404, 408, 429 and 504):
    /// any 5xx, another 4xx (409, 412, 422 …), and no status at all (a request that never left the BFF). Only 400, 401, 403 and 404
    /// are not temporary.</summary>
    private static bool IsTemporary(RecordCreationRefusal refusal) => refusal.Kind switch
    {
        RecordCreationRefusalKind.Unavailable => true,
        RecordCreationRefusalKind.Upstream => RecordCreationProblemMap.StatusOf(refusal)
            is StatusCodes.Status429TooManyRequests or StatusCodes.Status503ServiceUnavailable or StatusCodes.Status504GatewayTimeout,
        _ => false,
    };

    /// <summary>The service request body. Deliberately has no <c>sprk_responseduedate</c> (D-56) and no disposition.</summary>
    internal static string BuildBody(BudgetInquiryRequest request, Guid matterTypeId)
    {
        var subject = request.Subject.Trim();
        var fields = new Dictionary<string, object>
        {
            ["sprk_name"] = subject.Length > NameMax ? subject[..NameMax] : subject,
            ["sprk_direction"] = DirectionOutbound,
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({request.MatterId:D})",
            ["sprk_regardingrecordid"] = request.MatterId.ToString("D"),
            ["sprk_RegardingRecordType@odata.bind"] = $"/{RecordTypeSet}({matterTypeId:D})",
            ["sprk_regardingrecordtypelogicalname"] = "sprk_matter",
        };
        if (request.OutsideFirmId is { } firm)
            fields["sprk_RegardingOrganization@odata.bind"] = $"/sprk_organizations({firm:D})";
        return JsonSerializer.Serialize(fields);
    }

    private Guid? CallerObjectId() =>
        http.HttpContext is { } context
        && Guid.TryParse(CallerResolution.ResolveObjectId(context.User), out var oid) && oid != Guid.Empty
            ? oid
            : null;
}
