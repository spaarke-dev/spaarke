using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping;

/// <summary>
/// The mapping tests again, as the job runs: with invariant globalization, where the runtime has no culture data and compares, folds and
/// normalises text by other rules. The test project itself runs with culture data, which some of its tests need, so a second process runs
/// this assembly's mapping tests in the job's setting, and this class judges its result.
/// </summary>
/// <remarks>
/// Two kinds of test cannot run there, and each says so with the trait <see cref="Needs"/>: one that sets a named culture, and one that uses
/// a named time zone, on Windows only (without culture data Windows does not know IANA names; the job's Linux image does).
/// </remarks>
public sealed class JobSettingTests
{
    public const string Needs = "Needs";
    public const string Cultures = "cultures";
    public const string Zones = "zones";

    private const string InTheJobsSetting = "ONBOARDING_TESTS_IN_JOB_SETTING";
    private const string Secondary = "second process";

    private static readonly string[] Excluded = OperatingSystem.IsWindows() ? [Secondary, Cultures, Zones] : [Secondary, Cultures];

    [Fact]
    public void Job_RunsWithInvariantGlobalization()
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sprk.Onboarding.Job.runtimeconfig.json")));

        settings.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties").GetProperty("System.Globalization.Invariant").GetBoolean()
            .Should().BeTrue("the second process stands for the job only while the job has this setting");
    }

    [Fact]
    public void SecondProcess_HasNoCultureData() =>
        (Environment.GetEnvironmentVariable(InTheJobsSetting) is not null && KnowsACulture()).Should().BeFalse("it must run in the job's setting");

    [Fact]
    [Trait(Needs, Secondary)]
    public async Task MappingTests_InTheJobsSetting_AllRunAndPass()
    {
        Environment.GetEnvironmentVariable(InTheJobsSetting).Should().BeNull("the second process must not start a third");
        var folder = Directory.CreateTempSubdirectory("onboarding-job-setting-").FullName;
        try
        {
            var output = await RunAsync(folder);

            var file = Directory.GetFiles(folder, "*.trx").Should().ContainSingle(output).Subject;
            var results = XDocument.Load(file).Descendants().Where(element => element.Name.LocalName == "UnitTestResult")
                .Select(result => (Name: result.Attribute("testName")!.Value, Outcome: result.Attribute("outcome")!.Value)).ToList();
            results.Where(result => result.Outcome != "Passed").Should().BeEmpty(output);
            results.Select(result => result.Name.Split('(')[0]).Distinct().Should().BeEquivalentTo(Expected(), "every mapping test runs, except those that say why not");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static IEnumerable<string> Expected() =>
        from type in typeof(JobSettingTests).Assembly.GetTypes()
        where type.Namespace == typeof(JobSettingTests).Namespace
        from method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
        where method.IsDefined(typeof(FactAttribute), inherit: true)
            && !method.GetCustomAttributesData().Any(data => data.AttributeType == typeof(TraitAttribute) && Excluded.Contains(data.ConstructorArguments[1].Value))
        select $"{type.FullName}.{method.Name}";

    private static async Task<string> RunAsync(string folder)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                "test", typeof(JobSettingTests).Assembly.Location, "--logger", "trx", "--results-directory", folder,
                "--filter", $"FullyQualifiedName~{typeof(JobSettingTests).Namespace}.&{string.Join('&', Excluded.Select(need => $"{Needs}!={need}"))}",
            },
            Environment = { ["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1", [InTheJobsSetting] = "1" },
        };
        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            return $"the second process said:\n{await output}\n{await errors}";
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static bool KnowsACulture()
    {
        try
        {
            return CultureInfo.GetCultureInfo("tr-TR").Name == "tr-TR";
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }
}
