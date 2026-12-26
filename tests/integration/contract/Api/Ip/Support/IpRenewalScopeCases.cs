using System.Text.Json;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1 (fact contract 1.8.0, 1.12): the shared cases of <c>tests/fixtures/ip-renewal-scope/cases.json</c>, which the rules
/// engine's tests read too (its README holds the format).
/// </summary>
internal static class IpRenewalScopeCases
{
    internal sealed record Case(string Id, string? Right, string? Family, string Code, string Source)
    {
        internal long? StoredRight => Stored(Right);

        internal long? StoredFamily => Stored(Family);
    }

    internal static IReadOnlyList<Case> All { get; } = Load();

    /// <summary>The option value Dataverse holds for a level's code; <c>UNKNOWN</c> is a value that is none of the three.</summary>
    private static long? Stored(string? code) => code switch
    {
        null => null,
        "ENGINE_MANAGED" => IpFactCodes.RenewalScopeEngineManaged,
        "MONITOR_ONLY" => IpFactCodes.RenewalScopeMonitorOnly,
        "OFF" => IpFactCodes.RenewalScopeOff,
        "UNKNOWN" => 659490999,
        _ => throw new InvalidOperationException($"No stored value for scope '{code}'."),
    };

    private static List<Case> Load()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "src", "server", "api", "Sprk.Bff.Api", "Program.cs")))
                continue;
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "tests", "fixtures", "ip-renewal-scope", "cases.json")));
            return json.RootElement.GetProperty("cases").EnumerateArray().Select(c => new Case(
                c.GetProperty("id").GetString()!, c.GetProperty("right").GetString(), c.GetProperty("family").GetString(),
                c.GetProperty("expected").GetProperty("code").GetString()!, c.GetProperty("expected").GetProperty("source").GetString()!)).ToList();
        }

        throw new InvalidOperationException($"No repository root above '{AppContext.BaseDirectory}'.");
    }
}
