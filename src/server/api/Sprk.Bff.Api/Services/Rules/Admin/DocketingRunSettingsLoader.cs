using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Services.Rules.Admin;

/// <summary>
/// The docketing settings one evaluation run uses (spaarke-rules-engine-r1 task 418; the 401 and 402 hand-offs): the settings version the
/// run records and keys the compiled index by, and the gate snapshot (<see cref="GateSettings"/>) the executor applies. Scoped: one job
/// delivery (or one request) reads the settings once, and the executor resolved later in the same scope gets that run's gates.
/// </summary>
/// <remarks>
/// <para><b>Version.</b> The id of the <c>DK-SETTINGS</c> version in force (<see cref="SettingsVersionRow.SettingsVersion"/>); no settings
/// policy yet (an environment the seed has not reached) is <see cref="EvaluateActionJobHandler.UnversionedSettings"/>, exactly as before
/// task 418. Rows that exist but cannot be used throw <see cref="DocketingSettingsUnavailableException"/> (fail closed: the run is a fault
/// and retried, never evaluated as if there were no settings).</para>
/// <para><b>Gates.</b> Every <c>gateOverrides</c> entry, as <see cref="GatePolicy"/> reads it: one with no outcome type by rule key, one
/// limited to an outcome type by (rule key, intent kind). <c>CloseEvent</c> and <c>SupersedeEvent</c> are both a close intent
/// (<see cref="IntentKind.CloseTask"/>), so an override of either applies to both; the executor only ever takes the stricter gate, so that
/// can tighten a close and never loosen one. Before the settings are loaded the snapshot is <see cref="GateSettings.None"/> (the rule's own
/// gates: never looser than the rule). A redelivery executes under the version its first delivery recorded
/// (<see cref="LoadGatesForAsync"/>).</para>
/// <para>§11: (1) Existing: <see cref="GateSettings.None"/>, the slot task 402 left (registered by <c>RulesModule.Executor.cs</c>).
/// (2) Extension: this is that slot's source (<c>RulesModule.Admin.cs</c> registers <see cref="GateSettings"/> from it, after the Executor
/// area's <c>TryAdd</c>). (3) Cost of doing nothing: runs record "none" and no gate override is ever applied (FR-26, FR-28).</para>
/// </remarks>
public sealed class DocketingRunSettingsLoader
{
    private readonly DocketingSettingsStore _store;
    private string? _loadedVersion;
    private GateSettings _gates = GateSettings.None;

    public DocketingRunSettingsLoader(DocketingSettingsStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>The gate snapshot of the settings this scope loaded (<see cref="GateSettings.None"/> before any).</summary>
    internal GateSettings Gates => _gates;

    /// <summary>The version this scope loaded, or null before any.</summary>
    public string? LoadedVersion => _loadedVersion;

    /// <summary>Reads the settings in force, keeps their gates for this scope, and returns their version.</summary>
    /// <exception cref="DocketingSettingsUnavailableException">The settings rows exist but cannot be used.</exception>
    public async Task<string> CurrentVersionAsync(CancellationToken ct)
    {
        var current = await _store.ReadCurrentAsync(ct).ConfigureAwait(false);
        switch (current.State)
        {
            case CurrentSettingsState.NotSeeded:
                Keep(EvaluateActionJobHandler.UnversionedSettings, GateSettings.None);
                break;
            case CurrentSettingsState.Found:
                Keep(current.Version!.SettingsVersion, GatesOf(current.Version.Body));
                break;
            default:
                throw new DocketingSettingsUnavailableException(current.Reason ?? "unavailable");
        }

        return _loadedVersion!;
    }

    /// <summary>
    /// Keeps the gates of the version <paramref name="settingsVersion"/> for this scope (a redelivery executes under the version its first
    /// delivery recorded). Nothing is read when that version is already loaded; <see cref="EvaluateActionJobHandler.UnversionedSettings"/>
    /// is <see cref="GateSettings.None"/>.
    /// </summary>
    /// <exception cref="DocketingSettingsUnavailableException">The version is not a usable version of the settings policy.</exception>
    public async Task LoadGatesForAsync(string settingsVersion, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(settingsVersion);
        if (string.Equals(_loadedVersion, settingsVersion, StringComparison.Ordinal))
        {
            return;
        }

        if (string.Equals(settingsVersion, EvaluateActionJobHandler.UnversionedSettings, StringComparison.Ordinal))
        {
            Keep(settingsVersion, GateSettings.None);
            return;
        }

        if (!Guid.TryParse(settingsVersion, out var versionId))
        {
            throw new DocketingSettingsUnavailableException("version-unreadable");
        }

        var policy = await _store.ReadPolicyAsync(ct).ConfigureAwait(false) ?? throw new DocketingSettingsUnavailableException("no-policy");
        var version = await _store.ReadVersionAsync(versionId, ct).ConfigureAwait(false) ?? throw new DocketingSettingsUnavailableException("version-missing");
        if (DocketingSettingsStore.ProblemOf(version, policy.PolicyId) is { } problem)
        {
            throw new DocketingSettingsUnavailableException(problem);
        }

        Keep(settingsVersion, GatesOf(version.Body));
    }

    /// <summary>
    /// The gate snapshot of a stored settings body: its <c>gateOverrides</c>, and (task 421) its Task assignee overrides (<see cref="AssigneesOf"/>). The body was checked when it was saved; one that does not read
    /// now (changed outside the settings service) throws <see cref="DocketingSettingsUnavailableException"/>, never an empty snapshot.
    /// </summary>
    internal static GateSettings GatesOf(string? body)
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

        if (root is not JsonObject settings || settings["gateOverrides"] is not JsonArray overrides)
        {
            throw new DocketingSettingsUnavailableException("body-unreadable");
        }

        var byRule = new Dictionary<string, ContentGate>(StringComparer.Ordinal);
        var byRuleAndKind = new Dictionary<(string RuleKey, IntentKind Kind), ContentGate>();
        foreach (var node in overrides)
        {
            if (node is not JsonObject entry || DocketingSettingsValidator.Text(entry["ruleKey"]) is not { Length: > 0 } ruleKey
                || !ContentEnumNames.TryParse<ContentGate>(DocketingSettingsValidator.Text(entry["gate"]), out var gate))
            {
                throw new DocketingSettingsUnavailableException("gate-override-unreadable");
            }

            var outcomeType = DocketingSettingsValidator.Text(entry["outcomeType"]);
            if (outcomeType is null)
            {
                byRule[ruleKey] = byRule.TryGetValue(ruleKey, out var held) ? GatePolicy.Stricter(held, gate) : gate;
                continue;
            }

            var kinds = IntentKindsOf(outcomeType);
            if (kinds.Count == 0)
            {
                throw new DocketingSettingsUnavailableException("gate-override-unreadable");
            }

            foreach (var kind in kinds)
            {
                byRuleAndKind[(ruleKey, kind)] = byRuleAndKind.TryGetValue((ruleKey, kind), out var heldForKind) ? GatePolicy.Stricter(heldForKind, gate) : gate;
            }
        }

        var assignees = AssigneesOf(settings);
        var noticeGroups = NoticeGroupsOf(settings);
        return byRule.Count == 0 && byRuleAndKind.Count == 0 && assignees.IsEmpty && noticeGroups.IsEmpty
            ? GateSettings.None
            : new GateSettings { ByRuleKey = byRule, ByRuleKeyAndKind = byRuleAndKind, Assignees = assignees, NoticeGroups = noticeGroups };
    }

    /// <summary>
    /// Task 407c: the notice groups of a stored settings body (<c>noticeGroups.groups</c>; absent: none), a team role code to its notice
    /// group team. An entry that does not read structurally, a role named twice, or a team id that is not a non-empty GUID (changed outside
    /// the settings service) throws <see cref="DocketingSettingsUnavailableException"/>, never an empty snapshot (fail closed, as gates).
    /// Whether the team may be a notice group is not decided here: the Notify handler checks the team at every delivery (<see cref="NoticeGroups"/>).
    /// </summary>
    internal static NoticeGroupSettings NoticeGroupsOf(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.TryGetPropertyValue("noticeGroups", out var section) || section is null)
        {
            return NoticeGroupSettings.None;
        }

        if (section is not JsonObject noticeGroups || noticeGroups["groups"] is not JsonArray groups)
        {
            throw new DocketingSettingsUnavailableException("notice-groups-unreadable");
        }

        // Owner decision 2026-12-13: the cap is a setting (default 50) under the hard maximum (uac-r2 condition). A value that is not a whole
        // number in 1..HardMaxMembers (a body changed outside the settings service, which the schema refuses at save) fails closed.
        var maxMembers = NoticeGroups.DefaultMaxMembers;
        if (noticeGroups.TryGetPropertyValue("maxMembers", out var cap) && cap is not null)
        {
            // A whole number as JSON Schema "integer" reads it (50 and 50.0 alike); a string, a fraction or a value out of range is refused.
            if (cap is not JsonValue capValue || cap.GetValueKind() != JsonValueKind.Number || !capValue.TryGetValue<decimal>(out var number)
                || number != decimal.Truncate(number) || number < 1 || number > NoticeGroups.HardMaxMembers)
            {
                throw new DocketingSettingsUnavailableException("notice-groups-unreadable");
            }

            maxMembers = (int)number;
        }

        var byRole = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var node in groups)
        {
            if (node is not JsonObject entry || DocketingSettingsValidator.Text(entry["role"]) is not { Length: > 0 } role
                || !Guid.TryParse(DocketingSettingsValidator.Text(entry["teamId"]), out var teamId) || teamId == Guid.Empty
                || DocketingSettingsValidator.UpperCasePersonRoleCodes.Contains(role)
                || !ContentEnumNames.TryParse<RuleNoticeTeamRole>(role, out _)
                || !byRole.TryAdd(role, teamId))
            {
                // uac-r2 407c pass 2 condition 1, the runtime twin of K5c: an upper-case code that names one person is never a notice group
                // key, even in a body that did not come through the settings service (which refuses it at save). RV074 follow-up: nor is any code
                // outside the closed notice team role list (RuleNoticeTeamRole).
                throw new DocketingSettingsUnavailableException("notice-groups-unreadable");
            }
        }

        return byRole.Count == 0 ? NoticeGroupSettings.None : new NoticeGroupSettings { TeamByRole = byRole, MaxMembers = maxMembers };
    }

    /// <summary>
    /// Task 421: the Task assignee overrides of a stored settings body (<c>taskAssignment.overrides</c>; absent: none). Each entry names
    /// exactly one of a Task type or a rule key and a slot map of role CODES. The codes are kept as text: one the closed map does not know
    /// leaves its slot blank with a warning at create time (uac-r2 condition 2). An entry that does not read structurally (changed outside
    /// the settings service) throws <see cref="DocketingSettingsUnavailableException"/>, never an empty snapshot (fail closed, as gates).
    /// </summary>
    internal static TaskAssigneeSettings AssigneesOf(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.TryGetPropertyValue("taskAssignment", out var section) || section is null)
        {
            return TaskAssigneeSettings.None;
        }

        if (section is not JsonObject assignment || assignment["overrides"] is not JsonArray overrides)
        {
            throw new DocketingSettingsUnavailableException("task-assignment-unreadable");
        }

        var byType = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal);
        var byRule = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal);
        foreach (var node in overrides)
        {
            if (node is not JsonObject entry || entry["assignees"] is not JsonObject map
                || !SlotsOnly(map) || CodesOf(map) is not { } codes)
            {
                throw new DocketingSettingsUnavailableException("task-assignment-unreadable");
            }

            var taskType = DocketingSettingsValidator.Text(entry["taskType"]);
            var ruleKey = DocketingSettingsValidator.Text(entry["ruleKey"]);
            var target = (taskType, ruleKey) switch
            {
                ({ Length: > 0 }, null) => byType,
                (null, { Length: > 0 }) => byRule,
                _ => throw new DocketingSettingsUnavailableException("task-assignment-unreadable"),
            };

            // The validator refuses a repeated key at save; a body that repeats one anyway is not guessed between.
            if (!target.TryAdd(taskType ?? ruleKey!, codes))
            {
                throw new DocketingSettingsUnavailableException("task-assignment-unreadable");
            }
        }

        return byType.Count == 0 && byRule.Count == 0
            ? TaskAssigneeSettings.None
            : new TaskAssigneeSettings { ByTaskType = byType, ByRuleKey = byRule };
    }

    /// <summary>The settings slot names (rule schema <c>$defs/taskAssignees</c>).</summary>
    private static readonly string[] SlotNames = ["assignedTo", "assignedTo1", "assignedTo2"];

    private static bool SlotsOnly(JsonObject map) => map.Count > 0 && map.All(p => SlotNames.Contains(p.Key, StringComparer.Ordinal) && p.Value is JsonValue);

    private static TaskAssigneeCodes? CodesOf(JsonObject map)
    {
        string? Slot(string name) => map.TryGetPropertyValue(name, out var value) ? DocketingSettingsValidator.Text(value) ?? "" : null;
        var codes = new TaskAssigneeCodes(Slot("assignedTo"), Slot("assignedTo1"), Slot("assignedTo2"));
        return codes is { AssignedTo: "" } or { AssignedTo1: "" } or { AssignedTo2: "" } ? null : codes;
    }

    /// <summary>
    /// The intent kinds a settings <c>outcomeType</c> governs, or none when it names no outcome type. <c>CreateEvent</c> is every event the
    /// rule creates: a Task or a system Action (a block member, a watch, a watch's lapse Action: all <see cref="IntentKind.CreateTask"/>), and a
    /// cycle schedule's renewal, whose <see cref="IntentKind.RaiseRenewal"/> intent carries the same <c>Cycle.Gate</c> as its Task (uac-r2
    /// pass 1 item 4). CloseEvent and SupersedeEvent are both a close intent.
    /// </summary>
    internal static IReadOnlyList<IntentKind> IntentKindsOf(string outcomeType) => outcomeType switch
    {
        "CreateEvent" => [IntentKind.CreateTask, IntentKind.RaiseRenewal],
        "CloseEvent" or "SupersedeEvent" => [IntentKind.CloseTask],
        "UpdateField" => [IntentKind.UpdateField],
        "CreateRecord" => [IntentKind.CreateRecord],
        "CreateFamilyMembers" => [IntentKind.CreateFamilyMembers],
        "Notify" => [IntentKind.Notify],
        "Email" => [IntentKind.EmailDraft],
        _ => [],
    };

    private void Keep(string version, GateSettings gates)
    {
        _loadedVersion = version;
        _gates = gates;
    }
}
