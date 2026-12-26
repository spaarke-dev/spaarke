using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>spaarke-rules-engine-r1 task 502: the ODP poller's <see cref="FeedWorld"/> and its responses.</summary>
internal sealed class OdpWorld(
    bool enabled = true,
    bool engineOn = true,
    bool pollerOn = true,
    ICandidateStore? candidates = null,
    ITenantCache? cache = null,
    InstantTime? time = null,
    IDictionary<string, string?>? settings = null)
    : FeedWorld(
        new FeedUnderTest("Rules:Connectors:Odp", "usptoOdpPoller", OdpClient.HttpClientName, typeof(OdpPollerJob), 659490000),
        enabled, engineOn, pollerOn, candidates, cache, time, settings)
{
    internal static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(OfficeNoticeTestSupport.Root, "tests/fixtures/docketing/signals/odp", name));

    internal static string Transactions(string number, params (string Code, string Date)[] events) =>
        $$"""
        {"count":1,"patentFileWrapperDataBag":[{"applicationNumberText":"{{number}}","eventDataBag":[{{string.Join(",",
            events.Select(e => $$"""{"eventCode":"{{e.Code}}","eventDate":"{{e.Date}}"}"""))}}]}]}
        """;
}
