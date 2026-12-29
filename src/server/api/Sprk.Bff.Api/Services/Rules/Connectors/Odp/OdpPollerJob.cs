using Microsoft.Extensions.Options;
using Spaarke.Rules.Model;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30): the USPTO Open Data Portal poll of watched US patent and design applications
/// (<see cref="ConnectorPollJob"/>).
/// </summary>
internal sealed class OdpPollerJob(
    IServiceScopeFactory scopes, IOptions<OdpPollerOptions> options, OdpClient client, TimeProvider time, ILogger<OdpPollerJob> logger)
    : ConnectorPollJob(scopes, Feed, () => options.Value, client.GetTransactionsAsync, time, logger)
{
    /// <summary>The stable job id (the scheduler's run history keys off it).</summary>
    public const string JobIdConstant = "rules-uspto-odp-poller";

    /// <summary>Every four hours, UTC. The schedule ships disabled (U-12).</summary>
    internal const string DefaultCronSchedule = "15 */4 * * *";

    /// <summary>The start of this connector's reason codes.</summary>
    internal const string Code = "odp";

    internal static readonly ConnectorFeed Feed = new(
        ConnectorId: "uspto-odp",
        Name: "ODP",
        Code: Code,
        KillSwitch: "usptoOdpPoller",
        Office: "US",
        SignalSource: "USPTO_PATENTS",
        IpTypes: new Dictionary<int, ContentIpType>
        {
            [659490000] = ContentIpType.Patent,
            [659490002] = ContentIpType.Design,
        });

    /// <inheritdoc />
    public override string JobId => JobIdConstant;

    /// <inheritdoc />
    public override string DisplayName => "Docketing USPTO ODP Poller";

    /// <inheritdoc />
    public override string Description =>
        "Reads the USPTO Open Data Portal transaction history of watched US patent and design applications and raises docket candidates for a " +
        "person to confirm (spaarke-rules-engine-r1 task 502; FR-30). Runs only when Rules:Connectors:Odp:Enabled and the tenant kill switches " +
        "both allow it.";
}
