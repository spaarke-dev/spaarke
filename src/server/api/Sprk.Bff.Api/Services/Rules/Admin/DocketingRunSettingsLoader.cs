using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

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
    /// The gate snapshot of a stored settings body: its <c>gateOverrides</c>. The body was checked when it was saved; one that does not read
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

        return byRule.Count == 0 && byRuleAndKind.Count == 0
            ? GateSettings.None
            : new GateSettings { ByRuleKey = byRule, ByRuleKeyAndKind = byRuleAndKind };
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
