using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

/// <summary>
/// Deployment options of the reminder sweep (<see cref="SectionName"/>; ADR-018). <see cref="Enabled"/> is false unless set: turning it on is
/// an owner decision, and needs the live <c>sprk_docketreminder</c> table (task 700).
/// </summary>
internal sealed class ReminderSweepOptions
{
    public const string SectionName = "Rules:ReminderSweep";

    internal const int MinPageSize = 1;

    /// <summary>Also the number of Task ids in one read of the reminder rows.</summary>
    internal const int MaxPageSize = 500;

    public bool Enabled { get; set; }

    public int PageSize { get; set; } = 250;

    /// <summary>A run reads at most this many pages; the cursor carries the rest to the next run.</summary>
    public int MaxPagesPerRun { get; set; } = 40;

    internal int EffectivePageSize => Math.Clamp(PageSize, MinPageSize, MaxPageSize);

    internal int EffectiveMaxPages => Math.Clamp(MaxPagesPerRun, 1, 1000);
}

/// <summary>The tenant's reminder settings (settings schema <c>reminders</c>) and its notice groups.</summary>
internal sealed record ReminderSettings(
    ParametersPeriod Horizon, bool DigestLowUrgency, ParametersDelivery DefaultDelivery, IReadOnlySet<string> SuppressedSets, NoticeGroupSettings NoticeGroups,
    TaskAssigneeSettings? Assignees = null)
{
    /// <summary>
    /// Whether a reminder can be addressed to this role: an assignee role, or a role mapped to a notice group. Never the external assignee, whom
    /// no rule notice is sent to (<see cref="NotifyRecipients.ExternalRoleCode"/>).
    /// </summary>
    internal bool CanNotify(string role) =>
        role != NotifyRecipients.ExternalRoleCode && (TaskAssigneeRoles.TryColumnOf(role, out _) || NoticeGroups.TryTeamOf(role, out _));
}

/// <summary>Whether reminders may be sent now: the settings when they may, else the code of the switch that stopped them.</summary>
internal sealed record ReminderSwitchState(ReminderSettings? Settings, string? ReasonCode);

/// <summary>The tenant side of the switch, failing closed: settings that cannot be read, or do not read structurally, send nothing.</summary>
internal static class ReminderSwitch
{
    internal const string DeploymentOffCode = "reminder.switch.deployment_off";
    internal const string SettingsNotSeededCode = "reminder.switch.settings_not_seeded";
    internal const string SettingsUnavailableCode = "reminder.switch.settings_unavailable";
    internal const string EngineOffCode = "reminder.switch.engine_off";
    internal const string ReminderSweepOffCode = "reminder.switch.reminder_sweep_off";

    internal static ReminderSwitchState Of(CurrentSettingsRead current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return current.State switch
        {
            CurrentSettingsState.Found => OfBody(current.Version?.Body),
            CurrentSettingsState.NotSeeded => new ReminderSwitchState(null, SettingsNotSeededCode),
            _ => new ReminderSwitchState(null, SettingsUnavailableCode),
        };
    }

    internal static ReminderSwitchState OfBody(string? body)
    {
        var unavailable = new ReminderSwitchState(null, SettingsUnavailableCode);
        JsonNode? root;
        try
        {
            root = string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return unavailable;
        }

        if (root is not JsonObject settings || settings["killSwitches"] is not JsonObject switches)
            return unavailable;
        if (Flag(switches["engine"]) is not true)
            return new ReminderSwitchState(null, EngineOffCode);
        if (Flag(switches["reminderSweep"]) is not true)
            return new ReminderSwitchState(null, ReminderSweepOffCode);

        if (settings["reminders"] is not JsonObject reminders
            || !ParametersPeriod.TryParse(DocketingSettingsValidator.Text(reminders["dispatchHorizon"]), out var horizon)
            || Flag(reminders["digestLowUrgency"]) is not { } digest
            || !ContentEnumNames.TryParse<ParametersDelivery>(DocketingSettingsValidator.Text(reminders["defaultDelivery"]), out var delivery)
            || reminders["suppressedReminderSets"] is not JsonArray sets)
        {
            return unavailable;
        }

        var suppressed = sets.Select(DocketingSettingsValidator.Text).ToList();
        if (suppressed.Any(string.IsNullOrEmpty))
            return unavailable;

        try
        {
            return new ReminderSwitchState(
                new ReminderSettings(horizon, digest, delivery, suppressed.ToHashSet(StringComparer.Ordinal)!, DocketingRunSettingsLoader.NoticeGroupsOf(settings),
                    DocketingRunSettingsLoader.AssigneesOf(settings)), null);
        }
        catch (DocketingSettingsUnavailableException)
        {
            return unavailable;
        }
    }

    private static bool? Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
}
