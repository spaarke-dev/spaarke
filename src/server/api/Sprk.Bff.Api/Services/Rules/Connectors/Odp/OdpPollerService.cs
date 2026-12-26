using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Options;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>What one ODP run did.</summary>
/// <param name="ReasonCode">Why nothing was polled, or null when the poller ran.</param>
/// <param name="Summary">The counts, when the poller ran.</param>
/// <param name="Success">False when something was lost, left unread or misconfigured.</param>
internal sealed record OdpPollReport(string? ReasonCode, ConnectorPollSummary? Summary, bool Success)
{
    internal static OdpPollReport Off(string code) => new(code, null, true);

    internal static OdpPollReport Blocked(string code) => new(code, null, false);
}

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30; design 9.3): one poll of the USPTO Open Data Portal: the tenant switch, the signal map of the
/// release in force, the watched US patent and design rights, and <see cref="ConnectorPoller"/> with the ODP client. The deployment flag is
/// checked by <see cref="OdpPollerJob"/> before this service is even resolved.
/// </summary>
/// <remarks>
/// <para><b>Key.</b> The key belongs to the environment; only its secret NAME is configured. It is read from Key Vault once per run, only when
/// a request is about to be sent, held for that run and never logged.</para>
/// <para><b>Placement</b> (CLAUDE.md section 10, design 16.3; <c>.claude/constraints/bff-extensions.md</c>): the BFF, as an ADR-036 scheduled
/// job: the candidate intake, the Dataverse identity, the rules store and the scheduler lease live there.</para>
/// </remarks>
internal sealed class OdpPollerService
{
    internal const string ConnectorId = "uspto-odp";

    internal const string KeyUnavailableCode = "odp.key_unavailable";
    internal const string KeyUnusableCode = "odp.key_unusable";
    internal const string NoSignalMapCode = "odp.no_signal_map";
    internal const string FaultCode = "odp.fault";

    /// <summary>The <c>sprk_iptype</c> options a US application number is polled for.</summary>
    internal static readonly IReadOnlyDictionary<int, ContentIpType> WatchedIpTypes = new Dictionary<int, ContentIpType>
    {
        [659490000] = ContentIpType.Patent,
        [659490002] = ContentIpType.Design,
    };

    private readonly OdpPollerOptions _options;
    private readonly DocketingSettingsStore _settings;
    private readonly OfficeSignalMapSource _maps;
    private readonly OfficeReleaseLoad _load;
    private readonly WatchedRightReader _rights;
    private readonly ConnectorPoller _poller;
    private readonly OdpClient _client;
    private readonly SecretClient _secrets;
    private readonly ILogger<OdpPollerService> _logger;

    public OdpPollerService(
        IOptions<OdpPollerOptions> options,
        DocketingSettingsStore settings,
        OfficeSignalMapSource maps,
        OfficeReleaseLoad load,
        WatchedRightReader rights,
        ConnectorPoller poller,
        OdpClient client,
        SecretClient secrets,
        ILogger<OdpPollerService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _maps = maps ?? throw new ArgumentNullException(nameof(maps));
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _rights = rights ?? throw new ArgumentNullException(nameof(rights));
        _poller = poller ?? throw new ArgumentNullException(nameof(poller));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    internal async Task<OdpPollReport> RunAsync(CancellationToken ct)
    {
        try
        {
            if (OdpPollerSwitch.Of(await _settings.ReadCurrentAsync(ct).ConfigureAwait(false)) is { } off)
                return OdpPollReport.Off(off);

            // With no signal map nothing could be placed, so nothing is asked.
            if (_maps.Publish(await _load(ct).ConfigureAwait(false)) is not { } resolver)
                return OdpPollReport.Blocked(NoSignalMapCode);

            var watched = await _rights.ReadAsync(OdpEventMapper.Office, WatchedIpTypes, ct).ConfigureAwait(false);
            var interval = _options.MinRequestInterval;
            var key = string.Empty;

            var summary = await _poller.RunAsync(
                ConnectorId,
                watched.Assets,
                async token =>
                {
                    // Present: an enabled connector with no secret name does not get past the startup check.
                    (key, var problem) = await ReadKeyAsync(_options.ApiKeySecretName!.Trim(), token).ConfigureAwait(false);
                    return problem;
                },
                (asset, token) => _client.GetTransactionsAsync(asset.Number, key, interval, token),
                (asset, officeEvent, source) => OdpEventMapper.ToSignal(resolver, asset, officeEvent, source),
                _options.Limits,
                ct).ConfigureAwait(false);

            summary.LeftOut = watched.LeftOut;
            if (watched.CheckFailed)
                summary.RecordCheckFailed();
            return new OdpPollReport(null, summary, summary.Success);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Not rethrown: the scheduler host logs a thrown exception in full. The next tick retries; no cursor moved for unfinished work.
            _logger.LogWarning("[RULES-ODP] the run faulted ({ExceptionType}).", ex.GetType().Name);
            return OdpPollReport.Blocked(FaultCode);
        }
    }

    private async Task<(string Key, string? Problem)> ReadKeyAsync(string secretName, CancellationToken ct)
    {
        try
        {
            var secret = await _secrets.GetSecretAsync(secretName, null, ct).ConfigureAwait(false);
            var value = secret.Value.Value?.Trim();

            // Printable ASCII only: anything else would be refused by the HTTP stack with a message that can quote the value.
            return value is { Length: > 0 } && value.All(c => c is > ' ' and <= '~')
                ? (value, null)
                : (string.Empty, KeyUnusableCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-ODP] the key secret could not be read ({ExceptionType}).", ex.GetType().Name);
            return (string.Empty, KeyUnavailableCode);
        }
    }
}
