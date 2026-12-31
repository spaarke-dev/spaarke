using Azure.Security.KeyVault.Secrets;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip.Reading;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>What sets one office's connector apart from the others.</summary>
/// <param name="ConnectorId">The stable id (cursor keys and source references carry it).</param>
/// <param name="Name">The name in the log (<c>[RULES-{Name}]</c>).</param>
/// <param name="Code">The start of its reason codes.</param>
/// <param name="KillSwitch">Its switch in the tenant settings' <c>killSwitches</c>.</param>
/// <param name="Office">The office (ST.3).</param>
/// <param name="SignalSource">The signal map's name of the feed.</param>
/// <param name="IpTypes">The <c>sprk_iptype</c> options it watches.</param>
internal sealed record ConnectorFeed(
    string ConnectorId, string Name, string Code, string KillSwitch, string Office, string SignalSource, IReadOnlyDictionary<int, ContentIpType> IpTypes);

/// <summary>One request of a connector's client: the number, the key, the least interval.</summary>
internal delegate Task<ConnectorFetch> ConnectorRequest(string number, string apiKey, TimeSpan minInterval, CancellationToken ct);

/// <summary>What one run did.</summary>
/// <param name="ReasonCode">Why nothing was polled, or null when the poller ran.</param>
/// <param name="Summary">The counts, when the poller ran.</param>
/// <param name="Success">False when something was lost, left unread or misconfigured.</param>
internal sealed record ConnectorPollReport(string? ReasonCode, ConnectorPollSummary? Summary, bool Success)
{
    internal static ConnectorPollReport Off(string code) => new(code, null, true);

    internal static ConnectorPollReport Blocked(string code) => new(code, null, false);
}

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30; design 9.3; shared with TSDR by task 503): one poll of one office feed: the tenant switch, the
/// signal map of the release in force, the watched rights, and <see cref="ConnectorPoller"/> with the feed's client. The deployment flag is
/// checked by <see cref="ConnectorPollJob"/> before this service is even resolved.
/// </summary>
/// <remarks>
/// <para><b>Key.</b> The key belongs to the environment; only its secret NAME is configured. It is read from Key Vault once per run, only when
/// a request is about to be sent, held for that run and never logged.</para>
/// <para><b>Placement</b> (CLAUDE.md section 10, design 16.3; <c>.claude/constraints/bff-extensions.md</c>): the BFF, as ADR-036 scheduled
/// jobs: the candidate intake, the Dataverse identity, the rules store and the scheduler lease live there.</para>
/// </remarks>
internal sealed class ConnectorPollService
{
    private readonly DocketingSettingsStore _settings;
    private readonly OfficeSignalMapSource _maps;
    private readonly OfficeReleaseLoad _load;
    private readonly WatchedRightReader _rights;
    private readonly ConnectorPoller _poller;
    private readonly CoreAncestorRestamper _filing;
    private readonly SecretClient _secrets;
    private readonly ILogger<ConnectorPollService> _logger;

    public ConnectorPollService(
        DocketingSettingsStore settings,
        OfficeSignalMapSource maps,
        OfficeReleaseLoad load,
        WatchedRightReader rights,
        ConnectorPoller poller,
        CoreAncestorRestamper filing,
        SecretClient secrets,
        ILogger<ConnectorPollService> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _maps = maps ?? throw new ArgumentNullException(nameof(maps));
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _rights = rights ?? throw new ArgumentNullException(nameof(rights));
        _poller = poller ?? throw new ArgumentNullException(nameof(poller));
        _filing = filing ?? throw new ArgumentNullException(nameof(filing));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    internal async Task<ConnectorPollReport> RunAsync(ConnectorFeed feed, ConnectorOptions options, ConnectorRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            if (ConnectorSwitch.Of(await _settings.ReadCurrentAsync(ct).ConfigureAwait(false), feed) is { } off)
                return ConnectorPollReport.Off(off);

            // With no signal map nothing could be placed, so nothing is asked.
            if (_maps.Publish(await _load(ct).ConfigureAwait(false)) is not { } resolver)
                return ConnectorPollReport.Blocked(feed.Code + ".no_signal_map");

            var watched = await _rights.ReadAsync(feed.Office, feed.IpTypes, ct).ConfigureAwait(false);
            var interval = options.MinRequestInterval;
            var key = string.Empty;

            var summary = await _poller.RunAsync(
                feed.ConnectorId,
                watched,
                async token =>
                {
                    // Present: an enabled connector with no secret name does not get past the startup check.
                    (key, var problem) = await ReadKeyAsync(feed, options.ApiKeySecretName!.Trim(), token).ConfigureAwait(false);
                    return problem;
                },
                (asset, token) => request(asset.Number, key, interval, token),
                (asset, token) => PermissionCanBeToldAsync(asset.RightId, token),
                (asset, officeEvent, source) => ConnectorSignal.Of(resolver, feed, asset, officeEvent, source),
                options.Limits,
                ct).ConfigureAwait(false);

            return new ConnectorPollReport(null, summary, summary.Success);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Not rethrown: the scheduler host logs a thrown exception in full. The next tick retries; no cursor moved for unfinished work.
            _logger.LogWarning("[RULES-{Feed}] the run faulted ({ExceptionType}).", feed.Name, ex.GetType().Name);
            return ConnectorPollReport.Blocked(feed.Code + ".fault");
        }
    }

    /// <summary>
    /// Whether the Access Permission of a new candidate of the right can be told: the question the candidate's create asks of its parents
    /// (<c>RecordCreationService</c>, step 10), asked before anything of an office's answer is kept. False: the right's filing was read and gives no level.
    /// </summary>
    /// <exception cref="InvalidOperationException">The question could not be asked. The poller counts the right as one that could not be read, so an outage
    /// is not a successful run.</exception>
    private async Task<bool> PermissionCanBeToldAsync(Guid rightId, CancellationToken ct)
    {
        var filed = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            [EngineEventRegardingLock.RightColumn] = new EntityReference(IpRightParents.RightTable, rightId),
        };
        var answer = await _filing.ResolveInheritedAccessPermissionAsync(EngineEventColumns.Table, filed, ct, onlyAsking: true).ConfigureAwait(false);
        if (answer.Faulted)
            throw new InvalidOperationException("What a right's filing gives a new row could not be asked.");
        return answer is { Status: ParentTopsStatus.Found, Unknown: false };
    }

    private async Task<(string Key, string? Problem)> ReadKeyAsync(ConnectorFeed feed, string secretName, CancellationToken ct)
    {
        try
        {
            var secret = await _secrets.GetSecretAsync(secretName, null, ct).ConfigureAwait(false);
            var value = secret.Value.Value?.Trim();

            // Printable ASCII only: anything else would be refused by the HTTP stack with a message that can quote the value.
            return value is { Length: > 0 } && value.All(c => c is > ' ' and <= '~')
                ? (value, null)
                : (string.Empty, feed.Code + ".key_unusable");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-{Feed}] the key secret could not be read ({ExceptionType}).", feed.Name, ex.GetType().Name);
            return (string.Empty, feed.Code + ".key_unavailable");
        }
    }
}
