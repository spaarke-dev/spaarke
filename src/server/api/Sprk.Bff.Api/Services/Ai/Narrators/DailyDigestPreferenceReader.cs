using System.Text.Json;
using Sprk.Bff.Api.Services.Communication;

namespace Sprk.Bff.Api.Services.Ai.Narrators;

/// <summary>
/// The caller's Daily Digest preferences as the Spaarke Console reads them (the Console's <c>preferencesService.ts</c> and
/// <c>mergeWithDefaults</c>), reduced to what changes a briefing: the render windows and the channels the user switched off.
/// </summary>
/// <param name="DisabledChannels">Channel category keys the user disabled; empty means every channel is on.</param>
/// <param name="DueWithinDays">Due-soon look-ahead in days, as saved (the render route clamps it, as it does for the Console).</param>
/// <param name="RecencyHours">Recency look-back in hours, from the saved time window (the render route clamps it).</param>
public sealed record DailyDigestPreferences(IReadOnlyList<string> DisabledChannels, int DueWithinDays, int RecencyHours)
{
    /// <summary>The Console's <c>DEFAULT_DAILY_DIGEST_PREFERENCES.dueWithinDays</c>.</summary>
    public const int DefaultDueWithinDays = 5;

    /// <summary>The Console's default time window "7d", in hours.</summary>
    public const int DefaultRecencyHours = 168;

    /// <summary>Recency hours the Console's <c>timeWindowToHours</c> gives a time window it does not know.</summary>
    internal const int UnknownTimeWindowHours = 120;

    /// <summary>The preferences of a user with no saved row (the Console's defaults: every channel on, 5 days, one week).</summary>
    public static DailyDigestPreferences Defaults { get; } = new([], DefaultDueWithinDays, DefaultRecencyHours);
}

/// <summary>
/// Reads the caller's own Daily Digest preference row (<c>sprk_userpreferences</c>, <c>sprk_preferencetype</c> 100000002) as the caller, so the
/// MCP briefing tool shows the briefing the Console shows the same user. The one server-side reader of that row.
/// </summary>
/// <remarks>
/// <para><b>As the caller.</b> The read goes through <see cref="IImpersonatedCommunicationQuery"/> (<c>MSCRMCallerID</c> = the caller), the seam the
/// briefing collector already reads the caller's records through, so Dataverse applies the caller's own security. There is no app-only read.</para>
/// <para><b>Parsing is the Console's.</b> Same property names, same defaults: a value that is not a JSON object, or a property of the wrong type,
/// falls to the default for that property. <c>timeWindow</c> maps to hours as <c>timeWindowToHours</c> does (12h, 24h, 48h, 7d, anything else 120).
/// The saved day count is not clamped here: the render route clamps it (1 to 31, a value of 0 or less is its default), as it does for the Console.
/// A day count that is not a whole number the render could accept falls to the default (the Console would send it and get a 400).</para>
/// <para><b>Never fails the briefing.</b> No row, an empty value, invalid JSON or a failed read all answer <see cref="DailyDigestPreferences.Defaults"/>;
/// the only exception is the caller's own cancellation. The log line carries an outcome code only: no row, ids or preference values.</para>
/// </remarks>
public sealed class DailyDigestPreferenceReader
{
    /// <summary>The <c>sprk_preferencetype</c> option value of "Daily Digest" (the Console's <c>PREFERENCE_TYPE_DAILY_DIGEST</c>).</summary>
    public const int PreferenceTypeDailyDigest = 100000002;

    internal const string EntitySet = "sprk_userpreferences";

    public const string OutcomeRead = "digest_preferences.read";
    public const string OutcomeNoRow = "digest_preferences.no_row";
    public const string OutcomeEmptyValue = "digest_preferences.empty_value";
    public const string OutcomeInvalidJson = "digest_preferences.invalid_json";
    public const string OutcomeReadFailed = "digest_preferences.read_failed";
    public const string OutcomeReadTimedOut = "digest_preferences.read_timed_out";

    /// <summary>The read's own budget; past it the defaults apply and the briefing goes on.</summary>
    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(3);

    private readonly IImpersonatedCommunicationQuery _callerQuery;
    private readonly ILogger<DailyDigestPreferenceReader> _logger;

    public DailyDigestPreferenceReader(IImpersonatedCommunicationQuery callerQuery, ILogger<DailyDigestPreferenceReader> logger)
    {
        _callerQuery = callerQuery ?? throw new ArgumentNullException(nameof(callerQuery));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The caller's saved Daily Digest preferences, or <see cref="DailyDigestPreferences.Defaults"/> when there are none to apply.</summary>
    /// <param name="callerSystemUserId">The caller's systemuserid (the row's owner and the impersonated identity).</param>
    public async Task<DailyDigestPreferences> ReadAsync(Guid callerSystemUserId, CancellationToken cancellationToken)
    {
        if (callerSystemUserId == Guid.Empty)
        {
            _logger.LogWarning("Daily digest preferences {Outcome}", OutcomeReadFailed);
            return DailyDigestPreferences.Defaults;
        }

        string? raw;
        // The read has its own short budget: a stalled preference read falls back to the defaults instead of spending the briefing's
        // whole budget and failing it (review K2, #3232).
        using var readBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        readBudget.CancelAfter(ReadTimeout);
        try
        {
            var rows = await _callerQuery.QueryAsync(
                EntitySet,
                $"$select=sprk_preferencevalue&$filter=_sprk_userid_value eq {callerSystemUserId:D} and sprk_preferencetype eq {PreferenceTypeDailyDigest}&$top=1",
                callerSystemUserId,
                readBudget.Token).ConfigureAwait(false);
            if (rows.Count == 0)
            {
                _logger.LogDebug("Daily digest preferences {Outcome}", OutcomeNoRow);
                return DailyDigestPreferences.Defaults;
            }

            raw = rows[0].TryGetValue("sprk_preferencevalue", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Daily digest preferences {Outcome}", OutcomeReadTimedOut);
            return DailyDigestPreferences.Defaults;
        }
        catch (Exception ex)
        {
            // The exception type only (no message: a Dataverse message can echo request text), so a refused read (missing privilege)
            // can be told apart from a network fault (review K2, #3232).
            _logger.LogWarning("Daily digest preferences {Outcome} {ExceptionType}", OutcomeReadFailed, ex.GetType().Name);
            return DailyDigestPreferences.Defaults;
        }

        var parsed = Parse(raw, out var outcome);
        _logger.LogDebug("Daily digest preferences {Outcome}", outcome);
        return parsed;
    }

    /// <summary>The Console's <c>mergeWithDefaults</c> over the stored JSON; <paramref name="outcome"/> is the log code.</summary>
    internal static DailyDigestPreferences Parse(string? raw, out string outcome)
    {
        if (string.IsNullOrEmpty(raw))
        {
            outcome = OutcomeEmptyValue;
            return DailyDigestPreferences.Defaults;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                outcome = OutcomeInvalidJson;
                return DailyDigestPreferences.Defaults;
            }

            var disabled = root.TryGetProperty("disabledChannels", out var channels) && channels.ValueKind == JsonValueKind.Array
                ? channels.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToArray()
                : [];

            var dueWithinDays = root.TryGetProperty("dueWithinDays", out var days) && days.ValueKind == JsonValueKind.Number && days.TryGetInt32(out var d)
                ? d
                : DailyDigestPreferences.DefaultDueWithinDays;

            var recencyHours = root.TryGetProperty("timeWindow", out var window) && window.ValueKind == JsonValueKind.String
                ? TimeWindowToHours(window.GetString())
                : DailyDigestPreferences.DefaultRecencyHours;

            outcome = OutcomeRead;
            return new DailyDigestPreferences(disabled, dueWithinDays, recencyHours);
        }
        catch (JsonException)
        {
            outcome = OutcomeInvalidJson;
            return DailyDigestPreferences.Defaults;
        }
    }

    /// <summary>The Console's <c>timeWindowToHours</c>.</summary>
    internal static int TimeWindowToHours(string? window) => window switch
    {
        "12h" => 12,
        "24h" => 24,
        "48h" => 48,
        "7d" => 168,
        _ => DailyDigestPreferences.UnknownTimeWindowHours,
    };
}
