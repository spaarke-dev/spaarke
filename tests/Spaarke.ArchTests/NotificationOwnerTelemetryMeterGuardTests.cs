using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #4177 (uac-r2 review F3): <c>NotificationOwnerTelemetry.MeterName</c> must stay registered in <c>TelemetryModule</c>
/// (<c>metrics.AddMeter(...)</c>). An unregistered meter is silently dropped from the App Insights export, which would turn
/// <c>notification.owner_refused</c> and <c>notification.recipient_skipped</c> back into the silent loss they exist to end. A source scan, not
/// a boot: the registration is one line and the failure (no export) shows nowhere else.
/// </summary>
/// <remarks>Enforced by this class. Controls: a registration inside a comment, a registration of another meter, and no registration all
/// fire; the real registration does not.</remarks>
public class NotificationOwnerTelemetryMeterGuardTests
{
    private const string TelemetryModulePath = "src/server/api/Sprk.Bff.Api/Infrastructure/DI/TelemetryModule.cs";

    private static readonly Regex Registration = new(
        @"\bAddMeter\s*\(\s*(?:[\w]+\.)*NotificationOwnerTelemetry\.MeterName\s*\)", RegexOptions.Compiled);

    private static bool Registers(IEnumerable<string> lines) => Registration.IsMatch(SourceScan.CodeText(lines));

    [Fact(DisplayName = "#4177: TelemetryModule registers NotificationOwnerTelemetry.MeterName with AddMeter, so its counters reach App Insights")]
    public void TelemetryModule_RegistersTheNotificationOwnerMeter()
    {
        var path = Path.Combine(SourceScan.RepoRoot, TelemetryModulePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"{TelemetryModulePath} not found.");

        Assert.True(Registers(SourceScan.ReadLines(path)),
            $"{TelemetryModulePath} no longer calls metrics.AddMeter(...NotificationOwnerTelemetry.MeterName). An unregistered meter is silently "
            + "dropped from the App Insights export: notification.owner_refused and notification.recipient_skipped would stop being observable (#4177).");
    }

    [Fact(DisplayName = "#4177 controls: a commented-out registration, another meter's registration and no registration all fire; the real shape does not")]
    public void Controls()
    {
        // must fire
        Assert.False(Registers(["// metrics.AddMeter(Sprk.Bff.Api.Telemetry.NotificationOwnerTelemetry.MeterName);"]));
        Assert.False(Registers(["metrics.AddMeter(Sprk.Bff.Api.Telemetry.OntologyWriterTelemetry.MeterName);"]));
        Assert.False(Registers([]));

        // must not fire
        Assert.True(Registers(["    metrics.AddMeter(Sprk.Bff.Api.Telemetry.NotificationOwnerTelemetry.MeterName);"]));
        Assert.True(Registers(["metrics.AddMeter(NotificationOwnerTelemetry.MeterName); // short form"]));
    }
}
