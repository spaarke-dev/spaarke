namespace Sprk.Bff.Api.Services.Communication.Models;

/// <summary>
/// Model representing a Dataverse sprk_communicationaccount record.
/// Field names match the actual Dataverse schema exactly.
/// </summary>
public sealed class CommunicationAccount
{
    public Guid Id { get; init; }
    public required string Name { get; init; }
    public required string EmailAddress { get; init; }
    public string? DisplayName { get; init; }
    public AccountType AccountType { get; init; }

    /// <summary>
    /// DI-195 (#3617): true only when Dataverse returned <c>sprk_accounttype</c> for this row. <see cref="AccountType"/> reads as
    /// <see cref="Models.AccountType.SharedAccount"/> when the column is absent, so a check that must know the type is really Shared
    /// reads this first. False for a row cached before this flag existed (it is read again within the cache's TTL).
    /// </summary>
    public bool AccountTypeIsSet { get; init; }

    /// <summary>Maps to Dataverse field sprk_sendenabled.</summary>
    public bool SendEnabled { get; init; }

    public bool IsDefaultSender { get; init; }
    public bool ReceiveEnabled { get; init; }
    public string? MonitorFolder { get; init; }
    public bool AutoCreateRecords { get; init; }

    /// <summary>Maps to Dataverse field sprk_archiveincomingoptin. Defaults to true if not set.</summary>
    public bool? ArchiveIncomingOptIn { get; init; }

    /// <summary>Maps to Dataverse field sprk_archiveoutgoingoptin. Defaults to true if not set.</summary>
    public bool? ArchiveOutgoingOptIn { get; init; }

    /// <summary>Graph subscription ID. Null means no subscription configured.</summary>
    public string? SubscriptionId { get; init; }

    public DateTimeOffset? SubscriptionExpiry { get; init; }
    public string? SecurityGroupId { get; init; }
    public string? SecurityGroupName { get; init; }
    public VerificationStatus? VerificationStatus { get; init; }
    public DateTimeOffset? LastVerified { get; init; }

    /// <summary>Maps to Dataverse field sprk_verificationmessage. Contains last verification result detail.</summary>
    public string? VerificationMessage { get; init; }

    /// <summary>Maps to Dataverse field sprk_sendstoday. Tracks outbound sends in current UTC day.</summary>
    public int SendsToday { get; init; }

    /// <summary>Maps to Dataverse field sprk_dailysendlimit. Null means unlimited.</summary>
    public int? DailySendLimit { get; init; }

    /// <summary>
    /// Derives auth method from account type.
    /// Shared/Service → AppOnly, User → OnBehalfOf.
    /// </summary>
    public AuthMethod DeriveAuthMethod() => AccountType switch
    {
        AccountType.SharedAccount => AuthMethod.AppOnly,
        AccountType.ServiceAccount => AuthMethod.AppOnly,
        AccountType.UserAccount => AuthMethod.OnBehalfOf,
        _ => AuthMethod.AppOnly
    };

    /// <summary>
    /// Decides whether incoming mail for this (receive-enabled / monitored) account is archived
    /// as a full-body <c>.eml</c> to SPE. FR-17 contract: archiving is <b>default-on, forward-only</b>
    /// for monitored accounts. Returns true unless the account has EXPLICITLY opted out
    /// (<see cref="ArchiveIncomingOptIn"/> == <c>false</c>) — an unset flag (<c>null</c>) is the intended
    /// default and archives. This is the single source of truth for the archive gate in
    /// <c>IncomingCommunicationProcessor</c> Step 6; the "monitored" scope is enforced upstream by
    /// <c>CommunicationAccountService.QueryReceiveEnabledAccountsAsync</c>. Forward-only: no historical
    /// mail is backfilled by this decision.
    /// </summary>
    public bool ShouldArchiveIncoming() => ArchiveIncomingOptIn != false;

    /// <summary>
    /// Derives subscription status from SubscriptionId presence and expiry.
    /// </summary>
    public SubscriptionStatus DeriveSubscriptionStatus()
    {
        if (string.IsNullOrEmpty(SubscriptionId))
            return Models.SubscriptionStatus.NotConfigured;

        if (SubscriptionExpiry.HasValue && SubscriptionExpiry.Value < DateTimeOffset.UtcNow)
            return Models.SubscriptionStatus.Expired;

        return Models.SubscriptionStatus.Active;
    }
}
