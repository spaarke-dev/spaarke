using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Bff.Api.Services.Rules.Admin;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>
/// Whether the tenant's docketing settings let the ODP poller run: <c>killSwitches.engine</c> AND <c>killSwitches.usptoOdpPoller</c> must both
/// be <see langword="true"/>. Settings not seeded, unreadable or without the switches are OFF (fail closed). Returns the code that stops the
/// run, or null.
/// </summary>
/// <remarks>§11: (1) Existing: <c>MissSweepSwitch</c> reads the sweep's switch of the same body. (2) Extension: it names its own switch and is
/// outside this task's area. (3) Cost of doing nothing: the switch the settings schema declares would not stop the poller.</remarks>
internal static class OdpPollerSwitch
{
    internal const string SettingsNotSeededCode = "odp.switch.settings_not_seeded";
    internal const string SettingsUnavailableCode = "odp.switch.settings_unavailable";
    internal const string EngineOffCode = "odp.switch.engine_off";
    internal const string PollerOffCode = "odp.switch.poller_off";

    internal static string? Of(CurrentSettingsRead current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.State == CurrentSettingsState.NotSeeded)
            return SettingsNotSeededCode;
        if (current.State != CurrentSettingsState.Found || string.IsNullOrWhiteSpace(current.Version?.Body))
            return SettingsUnavailableCode;

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(current.Version.Body);
        }
        catch (JsonException)
        {
            return SettingsUnavailableCode;
        }

        if (root is not JsonObject settings || settings["killSwitches"] is not JsonObject switches)
            return SettingsUnavailableCode;
        if (!IsTrue(switches["engine"]))
            return EngineOffCode;
        return IsTrue(switches["usptoOdpPoller"]) ? null : PollerOffCode;
    }

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
}
