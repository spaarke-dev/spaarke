using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Tsdr;

/// <summary>spaarke-rules-engine-r1 task 503: the TSDR poller's <see cref="FeedWorld"/> and its responses. Wordings are those of the US trademark signal map.</summary>
internal sealed class TsdrWorld(
    bool enabled = true,
    bool engineOn = true,
    bool pollerOn = true,
    ICandidateStore? candidates = null,
    ITenantCache? cache = null,
    InstantTime? time = null,
    IDictionary<string, string?>? settings = null)
    : FeedWorld(
        new FeedUnderTest("Rules:Connectors:Tsdr", "usptoTsdrPoller", TsdrClient.HttpClientName, typeof(TsdrPollerJob), Trademark),
        enabled, engineOn, pollerOn, candidates, cache, time, settings)
{
    internal const int Trademark = 659490003;
    internal const string OfficeAction = "NON-FINAL ACTION E-MAILED";

    internal static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(OfficeNoticeTestSupport.Root, "tests/fixtures/docketing/signals/tsdr", name));

    internal static string Status(string number, params (string Code, string Date, string Wording)[] entries) =>
        $$"""
        {"trademarks":[{"status":{"serialNumber":{{number}}},"prosecutionHistory":[{{string.Join(",",
            entries.Select(e => $$"""{"entryCode":"{{e.Code}}","entryDate":"{{e.Date}}T04:00:00.000+0000","entryDesc":"{{e.Wording}}"}"""))}}]}]}
        """;
}
