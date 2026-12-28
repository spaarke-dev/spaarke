using System.Globalization;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Sprk.Onboarding.Job.Tests;

/// <summary>The one test that changes settings of the whole process runs alone.</summary>
[CollectionDefinition(nameof(ProcessSettings), DisableParallelization = true)]
public sealed class ProcessSettings;

/// <summary>
/// The setting the job runs in (task 031): with culture data, which Microsoft.Data.SqlClient needs, and under the invariant culture
/// whatever the machine's is.
/// </summary>
[Collection(nameof(ProcessSettings))]
public sealed class JobSettingTests
{
    private const string InvariantSwitch = "System.Globalization.Invariant";

    [Fact]
    public void Job_RunsWithCultureData()
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sprk.Onboarding.Job.runtimeconfig.json")));

        var properties = settings.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties");

        (properties.TryGetProperty(InvariantSwitch, out var invariant) && invariant.GetBoolean()).Should()
            .BeFalse("Microsoft.Data.SqlClient does not work with invariant globalization");
    }

    [Fact]
    public void Image_DoesNotTurnInvariantGlobalizationOn()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "global.json")))
        {
            folder = folder.Parent!;
        }

        var dockerfile = File.ReadAllLines(Path.Combine(folder.FullName, "src", "server", "services", "Sprk.Onboarding.Job", "Dockerfile"));

        dockerfile.Where(line => !line.TrimStart().StartsWith('#')).Should()
            .NotContain(line => line.Contains("GLOBALIZATION_INVARIANT", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Program_RunsUnderTheInvariantCulture_WhateverTheMachinesIs()
    {
        var machine = CultureInfo.GetCultureInfo("de-DE");
        var before = (Culture: CultureInfo.DefaultThreadCurrentCulture, Ui: CultureInfo.DefaultThreadCurrentUICulture, Console.Error);
        var said = new CultureAtTheUsageLine();
        object? exit = null;
        try
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = machine;
            Console.SetError(said);

            // The program itself, with no argument: it says its usage and ends.
            var thread = new Thread(() =>
            {
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = machine;
                exit = typeof(JobRunner).Assembly.EntryPoint!.Invoke(null, [Array.Empty<string>()]);
            });
            thread.Start();
            thread.Join();

            exit.Should().Be(JobExitCodes.Usage);
            said.Cultures.Should().Equal((CultureInfo.InvariantCulture, CultureInfo.InvariantCulture));
            CultureInfo.DefaultThreadCurrentCulture.Should().Be(CultureInfo.InvariantCulture, "so do the threads the job starts");
            CultureInfo.DefaultThreadCurrentUICulture.Should().Be(CultureInfo.InvariantCulture);
        }
        finally
        {
            Console.SetError(before.Error);
            CultureInfo.DefaultThreadCurrentCulture = before.Culture;
            CultureInfo.DefaultThreadCurrentUICulture = before.Ui;
        }
    }

    private sealed class CultureAtTheUsageLine : TextWriter
    {
        public List<(CultureInfo, CultureInfo)> Cultures { get; } = [];

        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value)
        {
            if (value?.Contains(JobArguments.Usage, StringComparison.Ordinal) == true)
            {
                Cultures.Add((CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture));
            }
        }
    }
}
