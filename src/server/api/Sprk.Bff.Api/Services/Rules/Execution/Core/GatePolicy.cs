using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>
/// The gate settings snapshot a run applies (task 402; FR-28; the settings themselves are task 418's): a gate per rule key and per intent
/// kind. A setting can only TIGHTEN the rule's gate (Auto to Confirm, say); a looser setting is ignored. Task 418 builds it from the settings
/// in force (<c>DocketingRunSettingsLoader</c>); a run that loaded no settings applies <see cref="None"/>.
/// </summary>
internal sealed record GateSettings
{
    /// <summary>No settings: every intent runs at its rule's gate.</summary>
    public static GateSettings None { get; } = new();

    /// <summary>A gate per rule key (ordinal).</summary>
    public IReadOnlyDictionary<string, ContentGate> ByRuleKey { get; init; } = new Dictionary<string, ContentGate>(StringComparer.Ordinal);

    /// <summary>A gate per intent kind.</summary>
    public IReadOnlyDictionary<IntentKind, ContentGate> ByKind { get; init; } = new Dictionary<IntentKind, ContentGate>();

    /// <summary>A gate per rule key and intent kind (task 418: a settings gate override limited to one outcome type of the rule).</summary>
    public IReadOnlyDictionary<(string RuleKey, IntentKind Kind), ContentGate> ByRuleKeyAndKind { get; init; } =
        new Dictionary<(string RuleKey, IntentKind Kind), ContentGate>();

    /// <summary>
    /// Task 421: the settings' Task assignee overrides (<c>taskAssignment.overrides</c>), which the executor passes to the creator with a
    /// Task's rule map (<see cref="TaskAssigneeRoles.Effective"/>). Not a gate: it rides on this record because this is the one per-run
    /// settings snapshot the executor already receives. Never consulted by <see cref="GatePolicy"/>.
    /// </summary>
    public TaskAssigneeSettings Assignees { get; init; } = TaskAssigneeSettings.None;

    /// <summary>
    /// Task 407c: the settings' notice groups (<c>noticeGroups.groups</c>), a team role code to its notice group team, which the Notify
    /// handler reads. Not a gate: it rides on this record as <see cref="Assignees"/> does. Never consulted by <see cref="GatePolicy"/>.
    /// </summary>
    public NoticeGroupSettings NoticeGroups { get; init; } = NoticeGroupSettings.None;
}

/// <summary>
/// The gate rule (task 402; FR-28, design D-DK-08): the effective gate of an intent is the STRICTEST of the rule's gate, the settings
/// snapshot's and the one a caller asks for. Strictness: Auto, then Draft (a person sends what the engine drafted), then Confirm (nothing
/// happens until a person confirms), then Manual (a person does it). Neither the settings nor a caller can loosen a rule's gate. Pure.
/// </summary>
internal static class GatePolicy
{
    /// <summary>The strictness rank of a gate; an undefined value ranks strictest (fail closed).</summary>
    internal static int Rank(ContentGate gate) => gate switch
    {
        ContentGate.Auto => 0,
        ContentGate.Draft => 1,
        ContentGate.Confirm => 2,
        _ => 3,
    };

    /// <summary>The effective gate of <paramref name="intent"/> under <paramref name="settings"/> and the gate a caller asked for.</summary>
    internal static ContentGate Effective(PlanIntent intent, GateSettings settings, ContentGate? requested = null)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(settings);
        var gate = Defined(intent.Gate);
        if (settings.ByRuleKey.TryGetValue(intent.Rule.RuleKey, out var byRule))
            gate = Stricter(gate, byRule);
        if (settings.ByKind.TryGetValue(intent.Kind, out var byKind))
            gate = Stricter(gate, byKind);
        if (settings.ByRuleKeyAndKind.TryGetValue((intent.Rule.RuleKey, intent.Kind), out var byRuleAndKind))
            gate = Stricter(gate, byRuleAndKind);
        if (requested is { } asked)
            gate = Stricter(gate, asked);
        return gate;
    }

    /// <summary>The stricter of two gates.</summary>
    internal static ContentGate Stricter(ContentGate a, ContentGate b) => Rank(Defined(b)) > Rank(Defined(a)) ? Defined(b) : Defined(a);

    private static ContentGate Defined(ContentGate gate) => Enum.IsDefined(gate) ? gate : ContentGate.Manual;
}
