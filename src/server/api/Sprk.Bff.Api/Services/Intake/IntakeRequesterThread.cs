using System.Net.Mail;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// Who an intake email to the requester goes to, from which mailbox, and which message it replies to. One rule for the status email
/// (task 020) and the email door's return (task 043).
/// </summary>
internal static class IntakeRequesterThread
{
    public const string RequestedByColumn = "sprk_requestedby";
    public const string RequestNumberColumn = "sprk_servicerequestnumber";
    public const string AddressColumn = "emailaddress1";

    private const string ContactEntity = "contact";
    private const string CommunicationEntity = "sprk_communication";
    private const string CommunicationRegardingRequest = "sprk_regardingservicerequest";

    private const string ThreadColumn = "sprk_communicationthread";

    /// <summary>A reply parent: its Internet-Message-Id, and the Spaarke thread it is in (null when it is in none).</summary>
    public sealed record Parent(string MessageId, Guid? ThreadId);

    /// <summary>The most communications of one request read to find its thread parent (a request has a handful).</summary>
    private const int MaxParentCandidates = 50;

    /// <summary>The shared mailbox an intake email goes out from (the default approved sender), or null when none is configured.</summary>
    public static string? ResolveMailbox(ApprovedSenderValidator senders)
    {
        var sender = senders.Resolve(null);
        return sender.IsValid ? sender.Email : null;
    }

    /// <summary>The request's number as an email names it, or a short form of its id.</summary>
    public static string Reference(string? requestNumber, Guid requestId) =>
        string.IsNullOrWhiteSpace(requestNumber) ? requestId.ToString("N")[..8] : requestNumber.Trim();

    /// <summary>
    /// The requester's address: the <c>sprk_requestedby</c> contact's <c>emailaddress1</c>. Null when the request has no such contact or it
    /// has no usable address (no send then, and no marker is used). <c>sprk_servicerequest</c> has no creator-person column, so there is no
    /// second source.
    /// </summary>
    public static async Task<string?> ResolveRecipientAsync(IGenericEntityService entities, Entity request, CancellationToken ct)
    {
        if (request.GetAttributeValue<EntityReference>(RequestedByColumn) is { Id: var contactId } && contactId != Guid.Empty)
        {
            var contact = await entities.RetrieveAsync(ContactEntity, contactId, [AddressColumn], ct).ConfigureAwait(false);
            return Usable(contact.GetAttributeValue<string>(AddressColumn));
        }

        return null;
    }

    /// <summary><paramref name="address"/> when it is one plain email address; otherwise null.</summary>
    public static string? Usable(string? address) =>
        !string.IsNullOrWhiteSpace(address) && MailAddress.TryCreate(address.Trim(), out var parsed) && parsed.Address == address.Trim()
            ? parsed.Address
            : null;

    /// <summary>
    /// The message an intake email replies to: the Internet-Message-Id (and the Spaarke thread) of the earliest communication regarding the request that is a USABLE
    /// parent, else null (the email is then sent unthreaded). Usable means all of: an Email; explicitly not internal-only (a reply quotes its
    /// parent to the requester, so a parent that is internal-only, or whose flag is unknown, is never one); sent or received by
    /// <paramref name="mailbox"/> (the shared mailbox the email goes out from, so the reply is a message that mailbox holds); the
    /// requester (<paramref name="recipient"/>) sent it or received it (From, To or Cc), so the requester already holds the conversation the
    /// reply joins and its topic (an email between the mailbox and a third party is never a parent: the email would thread under it
    /// and carry its conversation topic to the requester; an earlier status email qualifies, since it went To the requester); and it has
    /// an Internet-Message-Id. The Graph id is never used: a BFF send stores its correlation id there, not a message id.
    /// With <paramref name="receivedOnly"/> (the email door's return) the parent is also a RECEIVED email: incoming, and not from
    /// <paramref name="mailbox"/> itself.
    /// </summary>
    public static async Task<Parent?> ResolveThreadParentAsync(
        IGenericEntityService entities, Guid requestId, Guid? cameInBy, string mailbox, string recipient, CancellationToken ct,
        bool receivedOnly = false)
    {
        string[] columns =
        [
            "sprk_internetmessageid", "sprk_communicationtype", "sprk_isinternalonly", "sprk_direction", "sprk_from", "sprk_to",
            "sprk_cc", "sprk_deliveredmailboxes", "createdon", ThreadColumn,
        ];
        var query = new QueryExpression(CommunicationEntity)
        {
            ColumnSet = new ColumnSet(columns),
            TopCount = MaxParentCandidates,
        };
        query.Criteria.AddCondition(CommunicationRegardingRequest, ConditionOperator.Equal, requestId);
        query.Orders.Add(new OrderExpression("createdon", OrderType.Ascending));
        var found = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var candidates = found.Entities.ToList();
        if (cameInBy is { } email && candidates.All(row => row.Id != email))
        {
            // Task 040: an email that started its request is not filed on it; the request names it. The same rules decide whether it may
            // be the parent. Asked first: it is the oldest message of the conversation.
            // Read by query: an email deleted since is no candidate, not a fault that stops the email.
            var origin = new QueryExpression(CommunicationEntity) { ColumnSet = new ColumnSet(columns), TopCount = 1 };
            origin.Criteria.AddCondition("sprk_communicationid", ConditionOperator.Equal, email);
            candidates.InsertRange(0, (await entities.RetrieveMultipleAsync(origin, ct).ConfigureAwait(false)).Entities);
        }

        foreach (var row in candidates)
        {
            if (row.GetAttributeValue<OptionSetValue>("sprk_communicationtype")?.Value == (int)CommunicationType.Email
                && row.GetAttributeValue<bool?>("sprk_isinternalonly") == false
                && !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("sprk_internetmessageid"))
                && IsOfMailbox(row, mailbox)
                && InvolvesRequester(row, recipient)
                && (!receivedOnly || IsReceived(row, mailbox)))
            {
                return new Parent(
                    row.GetAttributeValue<string>("sprk_internetmessageid")!.Trim(), row.GetAttributeValue<EntityReference>(ThreadColumn)?.Id);
            }
        }

        return null;
    }

    /// <summary>The addresses of a stored list (<c>;</c> or <c>,</c> between them), trimmed.</summary>
    internal static IEnumerable<string> Addresses(string? list) =>
        (list ?? string.Empty).Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>True when the row was sent by <paramref name="mailbox"/>, or sent to it, or delivered to it (a received copy).</summary>
    private static bool IsOfMailbox(Entity row, string mailbox)
    {
        bool Is(string address) => string.Equals(address, mailbox, StringComparison.OrdinalIgnoreCase);
        return Addresses(row.GetAttributeValue<string>("sprk_from")).Any(Is)
            || Addresses(row.GetAttributeValue<string>("sprk_to")).Any(Is)
            || Addresses(row.GetAttributeValue<string>("sprk_deliveredmailboxes")).Any(Is);
    }

    /// <summary>True when the row is an email that came in from someone other than <paramref name="mailbox"/>.</summary>
    private static bool IsReceived(Entity row, string mailbox) =>
        row.GetAttributeValue<OptionSetValue>("sprk_direction")?.Value == (int)CommunicationDirection.Incoming
        && !Addresses(row.GetAttributeValue<string>("sprk_from")).Any(a => string.Equals(a, mailbox, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when <paramref name="requester"/> sent the row or received it openly (From, To or Cc).</summary>
    private static bool InvolvesRequester(Entity row, string requester)
    {
        bool Is(string address) => string.Equals(address, requester, StringComparison.OrdinalIgnoreCase);
        return Addresses(row.GetAttributeValue<string>("sprk_from")).Any(Is)
            || Addresses(row.GetAttributeValue<string>("sprk_to")).Any(Is)
            || Addresses(row.GetAttributeValue<string>("sprk_cc")).Any(Is);
    }
}
