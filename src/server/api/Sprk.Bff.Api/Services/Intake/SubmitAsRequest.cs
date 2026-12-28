using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// What makes an email a "Submit as request" suggestion (spaarke-intake-pipeline-r1 task 041, FR-18), and the names its proposal row carries.
/// The enrichment step <c>email-submit-request</c> writes the row; the queue feed reads it. Nothing here creates a request.
/// </summary>
/// <remarks>
/// <para>§11: <i>Existing</i> - <see cref="IntakeMailboxStep.IsIntakeMailboxAsync"/> answers for the one mailbox a delivery came to, by its
/// id; an enriched email carries only the addresses of every mailbox that received it. <i>Extension</i> - that step belongs to the email door
/// and is not built while the door is off, but this suggestion has its own switch; the constants and the address split are its and
/// <see cref="IntakeRequesterThread"/>'s. <i>Cost of doing nothing</i> - a request emailed to an ordinary mailbox reaches the pipeline only
/// when its sender sends it again to an intake mailbox (FR-18).</para>
/// </remarks>
internal static class SubmitAsRequest
{
    /// <summary>
    /// The switch in <c>IntakePipelineOptions.Doors</c>. Off unless a stamp turns it on. It stops new suggestions only.
    /// </summary>
    public const string Door = "JobBSuggest";

    /// <summary>The triage category (<c>sprk_triagecategory.sprk_name</c>) that signals a request. Compared exactly.</summary>
    public const string TriageCategory = "Request for legal review";

    private const string DismissOutcome = "Dismiss";

    /// <summary>The table an accepted suggestion creates its row in.</summary>
    public const string TargetEntity = IntakeRunStore.RequestEntity;

    /// <summary>
    /// The <c>sprk_emailreviewlog.sprk_targetfield</c> value of the suggestion: a marker, never a column name. One per email.
    /// </summary>
    public const string TargetField = "__submit_request__:email";

    /// <summary>Whether the triage result asks for a legal review and does not say the email needs nothing.</summary>
    public static bool IsSignal(CommunicationTriageResult? triage) =>
        triage is not null
        && string.Equals(triage.Category, TriageCategory, StringComparison.Ordinal)
        && !string.Equals(triage.ReviewOutcome?.Trim(), DismissOutcome, StringComparison.OrdinalIgnoreCase);

    /// <summary>The id of the email's one suggestion row, so that two enrichments of the same email name the same row.</summary>
    public static Guid ProposalIdFor(Guid communicationId) => IntakeRunStore.NameGuid($"submit-as-request|{communicationId:N}");

    /// <summary>
    /// True only when every mailbox that received the email is a known mailbox account and none of them is an intake mailbox (an unset flag
    /// means it is not one). False when the email names no receiving mailbox. A fault is the caller's: it makes no suggestion.
    /// </summary>
    /// <remarks>
    /// The flag is read by this query alone and never through <c>CommunicationAccountService</c>: a stamp without the column
    /// (<c>scripts/Add-IntakeMailboxColumns.ps1</c>) must keep its other account reads. An account counts in any state, because it received
    /// the email.
    /// </remarks>
    public static async Task<bool> CameToOrdinaryMailboxesOnlyAsync(IGenericEntityService entities, Guid communicationId, CancellationToken ct)
    {
        var email = await entities.RetrieveAsync(
            IntakeMailboxStep.CommunicationEntity, communicationId, [DeliveryContextMerge.DeliveredMailboxesAttribute], ct).ConfigureAwait(false);
        var receivedBy = IntakeRequesterThread.Addresses(email?.GetAttributeValue<string>(DeliveryContextMerge.DeliveredMailboxesAttribute))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (receivedBy.Count == 0)
        {
            return false;
        }

        var query = new QueryExpression(IntakeMailboxStep.MailboxEntity)
        {
            ColumnSet = new ColumnSet(IntakeMailboxStep.MailboxAddress, IntakeMailboxStep.IsIntakeMailbox),
        };
        query.Criteria.AddCondition(IntakeMailboxStep.MailboxAddress, ConditionOperator.In, receivedBy.Cast<object>().ToArray());
        var accounts = (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;

        return accounts.All(account => account.GetAttributeValue<bool?>(IntakeMailboxStep.IsIntakeMailbox) != true)
            && receivedBy.IsSubsetOf(accounts.Select(account => account.GetAttributeValue<string>(IntakeMailboxStep.MailboxAddress)?.Trim() ?? string.Empty));
    }
}
