using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Sprk.Bff.Api.Services;

/// <summary>
/// Singleton service for creating Dataverse appnotification records.
/// Called inline by BFF endpoints after operations like document upload, analysis complete, etc.
/// </summary>
/// <remarks>
/// <para>
/// Uses IGenericEntityService to POST to the native <c>appnotification</c> entity.
/// Registered as a concrete singleton per ADR-010 (DI minimalism).
/// </para>
/// <para>
/// The appnotification entity is a native Dataverse entity supporting in-app notifications.
/// Required fields: title, ownerid. Optional: body, icontype, data, ttl.
/// </para>
/// </remarks>
public sealed class NotificationService
{
    private readonly Spaarke.Dataverse.IGenericEntityService _entityService;
    private readonly ILogger<NotificationService> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Maximum length of <c>appnotification.body</c> on Dataverse. A longer body fails the whole create with a
    /// validation fault (seen on dev 2026-12-04: the held-email administrator alert never arrived), so the body is
    /// shortened to fit instead.
    /// </summary>
    public const int MaxBodyLength = 500;

    /// <summary>Returns <paramref name="body"/> unchanged when it fits, else its start plus an ellipsis, at most <see cref="MaxBodyLength"/> characters.</summary>
    internal static string FitBody(string body)
    {
        if (body.Length <= MaxBodyLength)
            return body;

        var keep = MaxBodyLength - 1;
        if (char.IsHighSurrogate(body[keep - 1]))
            keep--; // never split a surrogate pair
        return string.Concat(body.AsSpan(0, keep), "…");
    }

    public NotificationService(
        Spaarke.Dataverse.IGenericEntityService entityService,
        ILogger<NotificationService> logger)
    {
        _entityService = entityService ?? throw new ArgumentNullException(nameof(entityService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Creates an in-app notification via the Dataverse appnotification entity.
    /// </summary>
    /// <param name="userId">Dataverse systemuserid of the target user (owner of the notification).</param>
    /// <param name="title">Notification title (required, max 256 chars).</param>
    /// <param name="body">Notification body text (optional). Dataverse allows <see cref="MaxBodyLength"/> characters; a longer body is shortened with an ellipsis and a warning is logged.</param>
    /// <param name="category">Notification category for grouping (e.g., "documents", "analysis", "email").</param>
    /// <param name="priority">Priority option value: <see cref="AppNotificationOptions.Priority.Normal"/> (default) or <see cref="AppNotificationOptions.Priority.High"/>; any other value throws <see cref="ArgumentOutOfRangeException"/>.</param>
    /// <param name="actionUrl">Optional deep-link URL for the notification action.</param>
    /// <param name="regardingId">Optional ID of the related record.</param>
    /// <param name="aiMetadata">Optional AI-generated metadata (stored as JSON in custom field).</param>
    /// <param name="actionTitle">
    /// Optional label of a clickable link on the notification card (task 181). With <paramref name="actionUrl"/>, the
    /// <c>data</c> JSON also carries the platform's <c>actions</c> array — the only part of <c>data</c> the model-driven
    /// app's notification bell turns into a link. Omitted, the card has no link (the earlier behaviour, kept for every
    /// caller that does not pass it); <c>actionUrl</c> itself is read only by Spaarke surfaces such as the Daily Briefing.
    /// </param>
    /// <param name="kind">
    /// Optional bell kind (bff-performance-r1 FR-02), written into the <c>data</c> JSON as <c>kind</c> with its wire value
    /// (<see cref="Notifications.Envelopes.NotificationKindJsonConverter"/>), so a surface can tell the bell apart without
    /// reading its text. Omitted, <c>data</c> carries no kind (every earlier caller).
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The ID of the created appnotification record.</returns>
    /// <exception cref="ArgumentNullException">Thrown when userId is empty or title is null/empty.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the Dataverse create operation fails.</exception>
    public async Task<Guid> CreateNotificationAsync(
        Guid userId,
        string title,
        string? body = null,
        string? category = null,
        int priority = AppNotificationOptions.Priority.Normal,
        string? actionUrl = null,
        Guid? regardingId = null,
        Dictionary<string, object?>? aiMetadata = null,
        string? actionTitle = null,
        Notifications.Envelopes.NotificationKind? kind = null,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
            throw new ArgumentNullException(nameof(userId), "Target user ID is required");
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentNullException(nameof(title), "Notification title is required");
        if (!AppNotificationOptions.IsValidPriority(priority))
            throw new ArgumentOutOfRangeException(
                nameof(priority), priority,
                $"priority {priority} is not an appnotification option (accepted: {AppNotificationOptions.Priority.Normal} Normal, {AppNotificationOptions.Priority.High} High)");

        _logger.LogDebug(
            "Creating appnotification for user {UserId}: {Title} (category={Category}, priority={Priority})",
            userId, title, category ?? "(none)", priority);

        try
        {
            var entity = new Entity("appnotification");

            // Required fields
            entity["title"] = title;
            entity["ownerid"] = new EntityReference("systemuser", userId);

            // Optional body
            if (!string.IsNullOrWhiteSpace(body))
            {
                var fitted = FitBody(body);
                if (fitted.Length != body.Length)
                {
                    _logger.LogWarning(
                        "appnotification body for user {UserId} ({Title}) was {Length} characters; shortened to the column's {Max}",
                        userId, title, body.Length, MaxBodyLength);
                }

                entity["body"] = fitted;
            }

            // Priority (option set): 200000000=Normal, 200000001=High (AppNotificationOptions.Priority)
            entity["priority"] = new OptionSetValue(priority);

            // Icon type based on category for visual distinction
            if (!string.IsNullOrWhiteSpace(category))
            {
                entity["icontype"] = new OptionSetValue(MapCategoryToIconType(category));
            }

            // Action data with deep link
            if (!string.IsNullOrWhiteSpace(actionUrl) || regardingId.HasValue || aiMetadata is not null || kind.HasValue)
            {
                var actionData = BuildActionData(actionUrl, regardingId, category, aiMetadata, actionTitle, kind);
                entity["data"] = JsonSerializer.Serialize(actionData, JsonOptions);
            }

            // TTL in seconds (default: 7 days = 7 * 86400 = 604800).
            // Canonical writable field per Microsoft Learn `appnotification` table reference;
            // matches CreateNotificationNodeExecutor.cs (R3 task 010 — `ttlindays` was non-existent,
            // causing silent fallback to tenant-default 14d TTL).
            entity["ttlinseconds"] = 604800;

            var notificationId = await _entityService.CreateAsync(entity, cancellationToken);

            _logger.LogInformation(
                "Created appnotification {NotificationId} for user {UserId}: {Title} (category={Category})",
                notificationId, userId, title, category ?? "(none)");

            return notificationId;
        }
        catch (Exception ex) when (ex is not ArgumentNullException)
        {
            _logger.LogError(
                ex,
                "Failed to create appnotification for user {UserId}: {Title} — {ErrorMessage}",
                userId, title, ex.Message);

            throw new InvalidOperationException(
                $"Failed to create notification for user {userId}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Maps a notification category string to the appnotification icontype option set value.
    /// </summary>
    /// <remarks>
    /// Icon types: 100000000=Info, 100000001=Success, 100000002=Failure,
    /// 100000003=Warning, 100000004=Mention, 100000005=Custom.
    /// </remarks>
    private static int MapCategoryToIconType(string category)
    {
        return category.ToLowerInvariant() switch
        {
            "documents" or "upload" => AppNotificationOptions.IconType.Success,
            "analysis" or "ai" => AppNotificationOptions.IconType.Info,
            "email" or "communication" => AppNotificationOptions.IconType.Mention,
            "tasks" or "assignment" => AppNotificationOptions.IconType.Warning, // attention needed
            "error" or "failure" => AppNotificationOptions.IconType.Failure,
            _ => AppNotificationOptions.IconType.Info
        };
    }

    /// <summary>
    /// Builds the JSON action data payload for the notification.
    /// </summary>
    private static Dictionary<string, object?> BuildActionData(
        string? actionUrl,
        Guid? regardingId,
        string? category,
        Dictionary<string, object?>? aiMetadata,
        string? actionTitle,
        Notifications.Envelopes.NotificationKind? kind)
    {
        var data = new Dictionary<string, object?>();

        if (kind.HasValue)
        {
            // Boxed enum: System.Text.Json serializes it through NotificationKindJsonConverter (its wire value).
            data["kind"] = kind.Value;
        }

        if (!string.IsNullOrWhiteSpace(actionUrl))
        {
            data["actionUrl"] = actionUrl;

            // The documented in-app notification URL action (Microsoft Learn, "Send in-app notifications within
            // model-driven apps" → Notification actions): { title, data: { url, navigationTarget } }. The URL must be an
            // allowed form — a same-origin path beginning with "/" is; anything else still shows the card but the link
            // does not open.
            if (!string.IsNullOrWhiteSpace(actionTitle))
            {
                data["actions"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["title"] = actionTitle,
                        ["data"] = new Dictionary<string, object?>
                        {
                            ["url"] = actionUrl,
                            ["navigationTarget"] = "inline",
                        },
                    },
                };
            }
        }

        if (regardingId.HasValue)
        {
            data["regardingId"] = regardingId.Value.ToString();
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            data["category"] = category;
        }

        if (aiMetadata is { Count: > 0 })
        {
            data["aiMetadata"] = aiMetadata;
        }

        return data;
    }

    /// <summary>
    /// Resolves a Dataverse systemuserid from an Azure AD Object ID.
    /// </summary>
    /// <param name="azureAdObjectId">The Azure AD oid claim value.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The ACTIVE Dataverse systemuserid, or null if none (a disabled systemuser does not resolve, issue
    /// #1576 — this feeds the AI-memory authorizer and content dedup, so a disabled user must be "nobody").</returns>
    public async Task<Guid?> ResolveSystemUserIdAsync(Guid azureAdObjectId, CancellationToken cancellationToken = default)
    {
        try
        {
            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("systemuserid"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("azureactivedirectoryobjectid", ConditionOperator.Equal, azureAdObjectId.ToString()),
                        new ConditionExpression("isdisabled", ConditionOperator.Equal, false)
                    }
                },
                TopCount = 1
            };

            var result = await _entityService.RetrieveMultipleAsync(query, cancellationToken);

            if (result.Entities.Count == 0)
            {
                _logger.LogWarning("No active Dataverse user found for Azure AD OID {AzureAdOid}", azureAdObjectId);
                return null;
            }

            var systemUserId = result.Entities[0].Id;
            _logger.LogDebug("Mapped Azure AD OID {AzureAdOid} to Dataverse systemuserid {SystemUserId}",
                azureAdObjectId, systemUserId);

            return systemUserId;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resolving Dataverse user for Azure AD OID {AzureAdOid}", azureAdObjectId);
            return null;
        }
    }
}
