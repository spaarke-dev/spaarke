using System.ComponentModel.DataAnnotations;

namespace Sprk.Bff.Api.Configuration;

/// <summary>
/// Configuration options for the Communication Service.
/// Bound from appsettings.json section "Communication".
/// </summary>
public class CommunicationOptions
{
    public const string SectionName = "Communication";

    /// <summary>
    /// List of approved sender mailbox configurations.
    /// Phase 1: sole source of approved senders.
    /// Phase 2+: merged with Dataverse sprk_approvedsender entity.
    /// </summary>
    [Required]
    [MinLength(1, ErrorMessage = "At least one approved sender must be configured.")]
    public ApprovedSenderConfig[] ApprovedSenders { get; set; } = Array.Empty<ApprovedSenderConfig>();

    /// <summary>
    /// Default mailbox address used when no fromMailbox is specified and no sender is marked IsDefault.
    /// Falls back to first approved sender if not set.
    /// </summary>
    public string? DefaultMailbox { get; set; }

    /// <summary>
    /// SPE container/drive ID used for archiving .eml files.
    /// Required when ArchiveToSpe=true is used in send requests.
    /// </summary>
    public string? ArchiveContainerId { get; set; }

    /// <summary>
    /// word-add-in-r1 task 172: files of an email created on or after this UTC time and filed to a record are stored in that record's
    /// container instead of <see cref="ArchiveContainerId"/>. Written <c>yyyy-MM-ddTHH:mm:ssZ</c>. Unset, or not in that form
    /// (reported once at start): off. Setting it changes where files are stored, so it needs the owner's go per environment.
    /// While it is set, the re-file pass also moves the files of an email filed later into its record's container, and those of an email
    /// that became stricter back to the archive. To stop, set a date in the future: unsetting it also stops the way back.
    /// </summary>
    public string? FiledEmailContainerSince { get; set; }

    /// <summary><see cref="FiledEmailContainerSince"/> as a UTC time; <see langword="null"/> when unset or malformed.</summary>
    internal DateTime? FiledEmailContainerSinceUtc() =>
        DateTime.TryParseExact(
            FiledEmailContainerSince?.Trim(), "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var since)
            ? since
            : null;

    /// <summary>
    /// Public URL that Microsoft Graph calls back to for webhook notifications.
    /// Must be HTTPS and publicly accessible. Environment-specific.
    /// Example: https://{app-service}.azurewebsites.net/api/communications/incoming-webhook
    /// </summary>
    [Required(ErrorMessage = "Communication:WebhookNotificationUrl is required for Graph subscriptions.")]
    public string WebhookNotificationUrl { get; set; } = string.Empty;

    /// <summary>
    /// Shared secret carried inside the Graph notification body's <c>clientState</c> field.
    /// Validated in constant time on every incoming notification. Must be stored in
    /// Key Vault and referenced via <c>@Microsoft.KeyVault(...)</c>.
    /// </summary>
    [Required(ErrorMessage = "Communication:WebhookClientState is required for Graph webhook validation.")]
    public string WebhookClientState { get; set; } = string.Empty;

    /// <summary>
    /// HMAC-SHA256 signing key used by <see cref="Api.Filters.WebhookSignatureFilter"/>
    /// to validate the <c>X-Hub-Signature-256</c> header on incoming webhook requests.
    /// <para>
    /// Microsoft Graph itself does not sign notification bodies, so this key is
    /// applied when a signing relay (Logic App, Function, API Management) sits in
    /// front of the endpoint and adds the signature on Graph's behalf. Together
    /// with the body-level <see cref="WebhookClientState"/> check, this enforces
    /// defense-in-depth: a leaked endpoint URL alone cannot forge notifications.
    /// </para>
    /// <para>
    /// MUST be stored in Key Vault and referenced via <c>@Microsoft.KeyVault(...)</c>.
    /// MUST be rotated on incident or on a calendar cadence (e.g., 90 days).
    /// </para>
    /// </summary>
    [Required(ErrorMessage = "Communication:WebhookSigningKey is required (HMAC-SHA256 webhook validation). See Key Vault secret 'communication-webhook-signing-key'.")]
    public string WebhookSigningKey { get; set; } = string.Empty;

    /// <summary>
    /// Public URL that Microsoft Graph calls back to for subscription <b>lifecycle</b> notifications
    /// (<c>reauthorizationRequired</c>, <c>subscriptionRemoved</c>, <c>missed</c>). Optional: when
    /// null or empty, <see cref="WebhookNotificationUrl"/> is used (the same endpoint handles both
    /// change and lifecycle notifications, distinguished by the <c>lifecycleEvent</c> body field).
    /// Set this only when lifecycle notifications must be routed to a different URL than change
    /// notifications.
    /// </summary>
    public string? LifecycleNotificationUrl { get; set; }

    /// <summary>
    /// Dataverse <c>systemuserid</c>s of the administrators alerted (an in-app <c>appnotification</c> each) when an
    /// inbound email is HELD because its owner cannot be resolved (unified-access-control-r2 task 146, owner round 3
    /// amendment R3: "never create a record nobody can see" — the email is retried, then left unprocessed in the
    /// ingestion queue's dead-letter, and administrators are alerted; nothing is written to Dataverse until it is
    /// resolved). Optional: when empty, the hold is still logged at Critical (the operator log alert), and the
    /// dead-letter keeps the message — no email is lost either way.
    /// </summary>
    public Guid[] OwnershipHoldAlertUserIds { get; set; } = Array.Empty<Guid>();
}

/// <summary>
/// Configuration for an approved email sender.
/// </summary>
public class ApprovedSenderConfig
{
    /// <summary>
    /// Email address of the approved sender (shared mailbox or user mailbox).
    /// </summary>
    [Required]
    public required string Email { get; set; }

    /// <summary>
    /// Display name shown in the "From" field of sent emails.
    /// </summary>
    [Required]
    public required string DisplayName { get; set; }

    /// <summary>
    /// Whether this sender is the default when no fromMailbox is specified in the request.
    /// Only one sender should be marked as default.
    /// </summary>
    public bool IsDefault { get; set; }
}
