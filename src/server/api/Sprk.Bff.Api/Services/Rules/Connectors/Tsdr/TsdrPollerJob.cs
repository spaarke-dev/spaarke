using Microsoft.Extensions.Options;
using Spaarke.Rules.Model;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;

/// <summary>
/// spaarke-rules-engine-r1 task 503 (FR-30): the USPTO Trademark Status and Document Retrieval poll of watched US trademarks, the trademark twin
/// of <c>OdpPollerJob</c> (<see cref="ConnectorPollJob"/>).
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>OdpPollerJob</c> polls patents and designs. (2) Extension: another
/// office system with its own host, key, response, switch and flag; everything they have in common is the shared connector code. (3) Cost of
/// doing nothing: US trademark events are not docketed automatically (FR-30).
/// </remarks>
internal sealed class TsdrPollerJob(
    IServiceScopeFactory scopes, IOptions<TsdrPollerOptions> options, TsdrClient client, TimeProvider time, ILogger<TsdrPollerJob> logger)
    : ConnectorPollJob(scopes, Feed, () => options.Value, client.GetStatusAsync, time, logger)
{
    /// <summary>The stable job id (the scheduler's run history keys off it).</summary>
    public const string JobIdConstant = "rules-uspto-tsdr-poller";

    /// <summary>Every four hours, UTC, half an hour after the ODP poll. The schedule ships disabled (U-12).</summary>
    internal const string DefaultCronSchedule = "45 */4 * * *";

    /// <summary>The start of this connector's reason codes.</summary>
    internal const string Code = "tsdr";

    internal static readonly ConnectorFeed Feed = new(
        ConnectorId: "uspto-tsdr",
        Name: "TSDR",
        Code: Code,
        KillSwitch: "usptoTsdrPoller",
        Office: "US",
        SignalSource: "USPTO_TRADEMARKS",
        IpTypes: new Dictionary<int, ContentIpType> { [659490003] = ContentIpType.Trademark });

    /// <inheritdoc />
    public override string JobId => JobIdConstant;

    /// <inheritdoc />
    public override string DisplayName => "Docketing USPTO TSDR Poller";

    /// <inheritdoc />
    public override string Description =>
        "Reads the USPTO TSDR prosecution history of watched US trademarks and raises docket candidates for a person to confirm " +
        "(spaarke-rules-engine-r1 task 503; FR-30). Runs only when Rules:Connectors:Tsdr:Enabled and the tenant kill switches both allow it.";
}
