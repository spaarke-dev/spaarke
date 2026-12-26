using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Bff.Api.Services.Rules.Admin;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// Whether the tenant's docketing settings let a connector run: <c>killSwitches.engine</c> AND the connector's own kill switch must both be
/// <see langword="true"/>. Settings not seeded, unreadable or without the switches are OFF (fail closed). Returns the code that stops the run,
/// or null.
/// </summary>
/// <remarks>§11: (1) Existing: <c>MissSweepSwitch</c> reads the sweep's switch of the same body. (2) Extension: it names its own switch and is
/// outside this task's area. (3) Cost of doing nothing: the switches the settings schema declares would not stop the pollers.</remarks>
internal static class ConnectorSwitch
{
    internal static string? Of(CurrentSettingsRead current, ConnectorFeed feed)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(feed);
        var unavailable = feed.Code + ".switch.settings_unavailable";
        if (current.State == CurrentSettingsState.NotSeeded)
            return feed.Code + ".switch.settings_not_seeded";
        if (current.State != CurrentSettingsState.Found || string.IsNullOrWhiteSpace(current.Version?.Body))
            return unavailable;

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(current.Version.Body);
        }
        catch (JsonException)
        {
            return unavailable;
        }

        if (root is not JsonObject settings || settings["killSwitches"] is not JsonObject switches)
            return unavailable;
        if (!IsTrue(switches["engine"]))
            return feed.Code + ".switch.engine_off";
        return IsTrue(switches[feed.KillSwitch]) ? null : feed.Code + ".switch.poller_off";
    }

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
}
