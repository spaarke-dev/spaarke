using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Bff.Api.Services.Rules.Admin;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411b, section <c>Rules:MissSweep</c>. The deployment flag (ADR-018) defaults to OFF: the sweep reads and
/// writes nothing until the owner turns it on for an environment. It also needs the tenant kill switches to allow it
/// (<see cref="MissSweepSwitch"/>): a part runs only when both allow it (settings schema <c>killSwitches</c>).
/// </summary>
internal sealed class MissSweepOptions
{
    public const string SectionName = "Rules:MissSweep";

    /// <summary>The smallest and largest page a run asks for (the M6 query's bounded page).</summary>
    internal const int MinPageSize = 1;

    internal const int MaxPageSize = 1000;

    /// <summary>The deployment flag. False (the default): a run returns at once and reads nothing.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Task 411c-2 (uac-r2 pass 1): whether a passed deadline also records its TaskMissed Action. False (the default): the sweep marks and
    /// notices as before and counts <see cref="MissSweepService.TaskMissedOffCode"/> per row. Stays off until the evaluation job reads the
    /// Action's member key and block (hand-off H-1), because an evaluation runs once per run id.
    /// </summary>
    public bool RecordTaskMissed { get; set; }

    /// <summary>Rows per page of the M6 query (clamped to <see cref="MinPageSize"/>..<see cref="MaxPageSize"/>).</summary>
    public int PageSize { get; set; } = 250;

    /// <summary>Pages per run; the rest wait for the next run (every 15 minutes). Clamped to 1..1000.</summary>
    public int MaxPagesPerRun { get; set; } = 40;

    internal int EffectivePageSize => Math.Clamp(PageSize, MinPageSize, MaxPageSize);

    internal int EffectiveMaxPages => Math.Clamp(MaxPagesPerRun, 1, 1000);
}

/// <summary>Whether the tenant's docketing settings let the miss sweep run, and if not, why (a stable code).</summary>
internal sealed record MissSweepSwitchState(bool Allowed, string? ReasonCode);

/// <summary>
/// The tenant half of the miss sweep's switch (task 411b; settings schema <c>killSwitches</c>): the settings in force must say
/// <c>killSwitches.engine</c> = true (the master switch) AND <c>killSwitches.missSweep</c> = true. Anything else is OFF, failing closed:
/// settings not seeded, unreadable, a body without the switch, a value that is not <see langword="true"/>.
/// </summary>
/// <remarks>§11: (1) Existing: <see cref="DocketingSettingsStore.ReadCurrentAsync"/> (the settings in force) and
/// <see cref="DocketingRunSettingsLoader.GatesOf"/> (reads another section of the same body). (2) Extension: the store is called unchanged; no
/// reader of <c>killSwitches</c> exists, and the loader's snapshot is the executor's gates. (3) Cost of doing nothing: the tenant switch the
/// schema declares would not stop the sweep (the owner's 2026-12-14 condition: both must allow).</remarks>
internal static class MissSweepSwitch
{
    internal const string DeploymentOffCode = "miss.switch.deployment_off";
    internal const string SettingsNotSeededCode = "miss.switch.settings_not_seeded";
    internal const string SettingsUnavailableCode = "miss.switch.settings_unavailable";
    internal const string EngineOffCode = "miss.switch.engine_off";
    internal const string MissSweepOffCode = "miss.switch.miss_sweep_off";

    /// <summary>The tenant switch, from the settings in force.</summary>
    internal static MissSweepSwitchState Of(CurrentSettingsRead current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return current.State switch
        {
            CurrentSettingsState.Found => OfBody(current.Version?.Body),
            CurrentSettingsState.NotSeeded => new MissSweepSwitchState(false, SettingsNotSeededCode),
            _ => new MissSweepSwitchState(false, SettingsUnavailableCode),
        };
    }

    /// <summary>The tenant switch of one stored settings body.</summary>
    internal static MissSweepSwitchState OfBody(string? body)
    {
        JsonNode? root;
        try
        {
            root = string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            root = null;
        }

        if (root is not JsonObject settings || settings["killSwitches"] is not JsonObject switches)
            return new MissSweepSwitchState(false, SettingsUnavailableCode);
        if (!IsTrue(switches["engine"]))
            return new MissSweepSwitchState(false, EngineOffCode);
        return IsTrue(switches["missSweep"]) ? new MissSweepSwitchState(true, null) : new MissSweepSwitchState(false, MissSweepOffCode);
    }

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
}
