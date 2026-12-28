using System.Text.Json;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ip;
using Xunit;
using Xunit.Abstractions;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a: the code the reinstatement compares a right's stage with (<see cref="IpStageChange.WillLapseStageCode"/>) is
/// the code of the seeded will-lapse stage. While the stage seed holds no such stage the test says so and passes; from the day it holds one, the two
/// must be equal.
/// </summary>
/// <remarks>A row is a will-lapse stage when its name or its code reads "will lapse" once case, spaces and punctuation are dropped.
/// <b>Controls</b>: <see cref="Detector_MustFireAndMustNotFire"/>.</remarks>
public sealed class IpWillLapseStageSeedGuardTests(ITestOutputHelper output)
{
    private static readonly string SeedPath = Path.Combine(SourceScan.RepoRoot, "scripts", "seed-data", "reference", "sprk_ipstage_ref.json");

    [Fact(DisplayName = "064 R1a: the seeded will-lapse stage has the code the reinstatement compares with")]
    public void TheSeededWillLapseStage_HasTheConstantsCode()
    {
        var (stages, willLapse) = Read(File.ReadAllText(SeedPath));

        Assert.True(stages > 10, "the stage seed was not read");
        if (willLapse.Count == 0)
            output.WriteLine($"The stage seed holds no will-lapse stage today ({stages} stages read); its code must be {IpStageChange.WillLapseStageCode} when it is added.");
        Assert.Empty(Problems(willLapse));
    }

    [Theory(DisplayName = "064 R1a controls: another code for the will-lapse stage fires; the constant's code and other stages do not")]
    [InlineData("WILL_LAPSE", "Will lapse", 1, 0)]
    [InlineData("GRANTED", "Granted", 0, 0)]
    [InlineData("LAPSED", "Lapsed", 0, 0)]
    [InlineData("WILLLAPSE", "Will lapse", 1, 1)]
    [InlineData("will_lapse", "Will lapse", 1, 1)]
    [InlineData("TO_LAPSE", "Will Lapse", 1, 1)]
    [InlineData("WILL-LAPSE", "To be abandoned", 1, 1)]
    [InlineData("WILL_LAPSE_SOON", "Ending", 1, 1)]
    public void Detector_MustFireAndMustNotFire(string code, string name, int found, int problems)
    {
        var (stages, willLapse) = Read(JsonSerializer.Serialize(new { rows = new[] { new { sprk_code = code, sprk_name = name } } }));

        Assert.Equal((1, found, problems), (stages, willLapse.Count, Problems(willLapse).Count));
    }

    private static (int Stages, List<string?> WillLapseCodes) Read(string json)
    {
        using var seed = JsonDocument.Parse(json);
        var rows = seed.RootElement.GetProperty("rows").EnumerateArray()
            .Select(r => (Code: r.GetProperty("sprk_code").GetString(), Name: r.GetProperty("sprk_name").GetString())).ToList();
        return (rows.Count, rows.Where(r => ReadsWillLapse(r.Code) || ReadsWillLapse(r.Name)).Select(r => r.Code).ToList());
    }

    private static bool ReadsWillLapse(string? text) =>
        Regex.Replace(text ?? "", "[^A-Za-z]", "").Contains("willlapse", StringComparison.OrdinalIgnoreCase);

    private static List<string> Problems(IEnumerable<string?> codes) => codes
        .Where(c => !string.Equals(c, IpStageChange.WillLapseStageCode, StringComparison.Ordinal))
        .Select(c => $"the seeded will-lapse stage has the code '{c}'; IpStageChange.WillLapseStageCode is '{IpStageChange.WillLapseStageCode}'").ToList();
}
