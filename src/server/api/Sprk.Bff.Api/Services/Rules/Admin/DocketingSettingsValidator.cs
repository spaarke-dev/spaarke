using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Services.Rules.Admin;

/// <summary>The stable <c>errorCode</c>s of the docketing settings routes (ADR-019). Each one names a refusal an administrator can act on.</summary>
public static class DocketingSettingsErrors
{
    /// <summary>The body is not JSON, is too long, or does not match <c>settings.schema.json</c>.</summary>
    public const string Invalid = "rules.settings.invalid";

    /// <summary>A rule key the settings name is not in the applied rules release.</summary>
    public const string UnknownRule = "rules.settings.unknown_rule";

    /// <summary>The settings switch off a Mandatory rule (FR-26: Mandatory rules cannot be disabled).</summary>
    public const string MandatoryRule = "rules.settings.mandatory_rule";

    /// <summary>The settings suppress a reminder set a Mandatory rule uses (its minimum reminders cannot be suppressed).</summary>
    public const string MandatoryReminders = "rules.settings.mandatory_reminders";

    /// <summary>A gate override is looser than a gate it covers (GatePolicy.Rank: a gate can only be made stricter).</summary>
    public const string GateLooserThanRule = "rules.settings.gate_looser_than_rule";

    /// <summary>A gate override names an outcome type the rule does not have, so it covers nothing.</summary>
    public const string GateScopeEmpty = "rules.settings.gate_scope_empty";

    /// <summary>The settings name rules but no rules release is applied, so they cannot be checked.</summary>
    public const string NoRelease = "rules.settings.no_release";

    /// <summary>A change that can switch a rule off was applied without an impact preview id.</summary>
    public const string PreviewRequired = "rules.settings.preview_required";

    /// <summary>The impact preview id names no completed settings-change preview of this proposal by this caller.</summary>
    public const string PreviewInvalid = "rules.settings.preview_invalid";

    /// <summary>The impact preview finished more than <see cref="DocketingSettingsService.PreviewValidity"/> ago.</summary>
    public const string PreviewExpired = "rules.settings.preview_expired";

    /// <summary>No such settings version of this environment (the uniform answer for an id that is not one: no existence signal).</summary>
    public const string NotFound = "rules.settings.not_found";

    /// <summary>The proposal was already applied, or a later version was applied after it was made: make a new proposal.</summary>
    public const string StaleProposal = "rules.settings.stale_proposal";

    /// <summary>Another request changed the settings between this request's read and its write; nothing was applied.</summary>
    public const string ConcurrentChange = "rules.settings.concurrent_change";

    /// <summary>The settings are in force but their in-force dates were not recorded (uac-r2 pass 2 K-5): retryable, 503; applying again completes them.</summary>
    public const string StampsPending = "rules.settings.stamps_pending";

    /// <summary>The caller has no active Dataverse user (the version's author and the preview's person are required).</summary>
    public const string CallerUnresolved = "rules.settings.caller_unresolved";

    /// <summary>No owner could be resolved for a new settings row; nothing was written.</summary>
    public const string OwnerUnresolved = "rules.settings.owner_unresolved";

    /// <summary>The settings rows cannot be read or used (fail closed).</summary>
    public const string Unavailable = "rules.settings.unavailable";

    /// <summary>Task 421: an assignee override names a Task type no rule of the applied rules release creates, so it covers nothing.</summary>
    public const string UnknownTaskType = "rules.settings.unknown_task_type";

    /// <summary>Task 421: an assignee override names a role outside the closed set of six contact roles (TaskAssigneeRoles).</summary>
    public const string UnknownAssigneeRole = "rules.settings.unknown_assignee_role";

    /// <summary>Task 421: two assignee overrides name the same Task type, or the same rule key.</summary>
    public const string DuplicateAssigneeOverride = "rules.settings.duplicate_assignee_override";

    /// <summary>Task 407c: two notice groups name the same role.</summary>
    public const string DuplicateNoticeGroup = "rules.settings.duplicate_notice_group";

    /// <summary>Task 407c: a notice group names a person role (TaskAssigneeRoles), which resolves through its contact column, never a team.</summary>
    public const string NoticeGroupPersonRole = "rules.settings.notice_group_person_role";

    /// <summary>Task 407c (RV074 follow-up): a notice group names a code outside the closed notice team role list (<c>RuleNoticeTeamRole</c>).</summary>
    public const string NoticeGroupUnknownRole = "rules.settings.notice_group_unknown_role";

    /// <summary>Task 407c owner decision 2026-12-13 (save-time check): no team has the notice group's team id. 400.</summary>
    public const string NoticeGroupTeamMissing = "rules.settings.notice_group_team_missing";

    /// <summary>Task 407c owner decision 2026-12-13 (save-time check): the team may not be a notice group (the delivery eligibility rules). 400.</summary>
    public const string NoticeGroupTeamIneligible = "rules.settings.notice_group_team_ineligible";

    /// <summary>Task 407c owner decision 2026-12-13 (save-time check): the team could not be read, so it was not checked; nothing is saved. 503.</summary>
    public const string NoticeGroupTeamUnverified = "rules.settings.notice_group_team_unverified";
}

/// <summary>One problem a settings document has: its stable code, the JSON pointer it is at, and a sentence safe to show (ids and codes only).</summary>
public sealed record SettingsProblem(string Code, string Pointer, string Message);

/// <summary>
/// Checks a proposed docketing settings document (spaarke-rules-engine-r1 task 418, FR-26) before it is saved: the shape against the
/// closed <c>content/docketing/schema/settings.schema.json</c> (embedded, one source with the content CI), then what the schema cannot
/// say, against the applied rules release:
/// <list type="bullet">
/// <item>a Mandatory rule cannot be switched off: an <c>excludedRuleKeys</c> entry naming one is 400 <see cref="DocketingSettingsErrors.MandatoryRule"/>
/// and so is a bulk <c>ruleApplicability</c> entry that disables a scope holding one (<see cref="DisableReaches"/>; uac-r2 pass 1, 418b);</item>
/// <item>a Mandatory rule's minimum reminders cannot be suppressed: a <c>suppressedReminderSets</c> entry naming a reminder set a Mandatory
/// member or watch uses is 400 <see cref="DocketingSettingsErrors.MandatoryReminders"/>;</item>
/// <item>a gate can only be made stricter (owner decision 2026-12-11, <see cref="GatePolicy.Rank"/>: Auto 0, Draft 1, Confirm 2,
/// Manual 3): an override whose rank is lower than the gate of any outcome it covers is 400
/// <see cref="DocketingSettingsErrors.GateLooserThanRule"/>, so Confirm to Auto and Confirm to Draft are both refused;</item>
/// <item>every rule key named must be in the applied rules release (400 <see cref="DocketingSettingsErrors.UnknownRule"/>);</item>
/// <item>task 421: a Task assignee override names only role codes of the closed set (<see cref="TaskAssigneeRoles"/>; 400
/// <see cref="DocketingSettingsErrors.UnknownAssigneeRole"/>, checked here as well as by the schema so the two cannot drift), a Task type a
/// rule of the release creates (400 <see cref="DocketingSettingsErrors.UnknownTaskType"/>) or a rule key of the release, and each Task type
/// or rule key at most once (400 <see cref="DocketingSettingsErrors.DuplicateAssigneeOverride"/>). Settings never name a column or a
/// contact (uac-r2 condition 2).</item>
/// </list>
/// Pure apart from the embedded schema; never throws for any body.
/// </summary>
/// <remarks>
/// <para><b>What an override covers.</b> The gates of every version of the rule key in the release, as the evaluator assigns them: a
/// task-block member, a watch, a watch's lapse Action (Auto) and a cycle schedule are <c>CreateEvent</c>; a closure group's close gate, a
/// block close (Confirm when a member is Mandatory, else Auto) and a watch close (Auto when quick, else Confirm) are <c>CloseEvent</c>;
/// every gated outcome by its type. An override with no <c>outcomeType</c> covers all of them.</para>
/// <para>§11: (1) Existing: <c>PolicyVersionValidator</c> / <c>RuleBodySchemaValidator</c> validate Ontology and Billing bodies (the
/// validate-then-save pattern reused here). (2) Extension: their rule-type switch is closed over Ontology and Billing schemas and their
/// 32 KB cap is below the settings' 100,000 characters; the docketing checks need the release. (3) Cost of doing nothing: an
/// administrator could disable a Mandatory rule or loosen a gate (FR-26).</para>
/// </remarks>
public static class DocketingSettingsValidator
{
    internal const string SettingsSchemaResource = "Sprk.Bff.Api.Rules.Settings.settings.schema.json";
    internal const string RuleSchemaResource = "Sprk.Bff.Api.Rules.Settings.rule.schema.json";
    internal const string DefaultSettingsResource = "Sprk.Bff.Api.Rules.Settings.default-settings.json";

    private static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false, MaxDepth = 32 };

    private static readonly Lazy<(JsonSchema Settings, JsonSchema Rule)> Schemas = new(() =>
        (JsonSchema.FromText(ReadResource(SettingsSchemaResource)), JsonSchema.FromText(ReadResource(RuleSchemaResource))));

    /// <summary>One schema evaluation at a time (the library's shared schema objects are not safe for concurrent evaluation; see RuleBodySchemaValidator).</summary>
    private static readonly object EvaluationGate = new();

    /// <summary>The default settings (<c>content/docketing/settings/default-settings.json</c>, embedded): the seed of version 1.</summary>
    public static string DefaultSettingsText { get; } = ReadResource(DefaultSettingsResource);

    /// <summary>
    /// Parses <paramref name="text"/> strictly (no duplicate key, at most <see cref="DocketingSettingsStore.RuleBodyMaxLength"/> characters)
    /// and checks it against the settings schema. Null problems and a node: the shape is valid.
    /// </summary>
    public static IReadOnlyList<SettingsProblem> CheckShape(string? text, out JsonObject? settings)
    {
        settings = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return [new(DocketingSettingsErrors.Invalid, "", "The settings document is required.")];
        }

        if (text.Length > DocketingSettingsStore.RuleBodyMaxLength)
        {
            return [new(DocketingSettingsErrors.Invalid, "", "The settings document is longer than " +
                DocketingSettingsStore.RuleBodyMaxLength.ToString(CultureInfo.InvariantCulture) + " characters.")];
        }

        JsonNode? node;
        try
        {
            using var strict = JsonDocument.Parse(text, StrictJson);
            node = JsonSerializer.SerializeToNode(strict.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            // The library's text can quote the body: it is not echoed.
            return [new(DocketingSettingsErrors.Invalid, "", "The settings document is not valid JSON (or repeats a property name).")];
        }

        if (node is not JsonObject root)
        {
            return [new(DocketingSettingsErrors.Invalid, "", "The settings document must be a JSON object.")];
        }

        EvaluationResults results;
        try
        {
            var (settingsSchema, ruleSchema) = Schemas.Value;
            var options = new EvaluationOptions { OutputFormat = OutputFormat.List };
            options.SchemaRegistry.Register(ruleSchema);
            lock (EvaluationGate)
            {
                results = settingsSchema.Evaluate(root, options);
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or IndexOutOfRangeException or JsonException)
        {
            return [new(DocketingSettingsErrors.Invalid, "", "The settings document could not be checked against the settings schema.")];
        }

        if (!results.IsValid)
        {
            // Instance locations and keyword names only: the library's messages can quote values.
            var problems = (results.Details ?? [])
                .Where(d => d.HasErrors && d.Errors is not null)
                .Select(d => new SettingsProblem(
                    DocketingSettingsErrors.Invalid,
                    d.InstanceLocation.ToString(),
                    "The value does not match the settings schema (" + string.Join(", ", d.Errors!.Keys.OrderBy(k => k, StringComparer.Ordinal)) + ")."))
                .DistinctBy(p => (p.Pointer, p.Message))
                .Take(50)
                .ToList();
            return problems.Count > 0 ? problems : [new(DocketingSettingsErrors.Invalid, "", "The settings document does not match the settings schema.")];
        }

        settings = root;
        return [];
    }

    /// <summary>
    /// The checks the schema cannot make, against the applied release's <paramref name="rules"/> (null: no release is applied). The
    /// document is assumed to have passed <see cref="CheckShape"/>.
    /// </summary>
    public static IReadOnlyList<SettingsProblem> CheckAgainstRelease(JsonObject settings, IReadOnlyList<CompiledRule>? rules)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var excluded = Strings(settings["ruleApplicability"]?["excludedRuleKeys"]);
        var overrides = settings["gateOverrides"] as JsonArray ?? [];
        var suppressed = Strings(settings["reminders"]?["suppressedReminderSets"]);
        var entries = settings["ruleApplicability"]?["entries"] as JsonArray ?? [];
        var disables = entries.Count(e => e is JsonObject entry && entry["enabled"] is JsonValue enabled && enabled.TryGetValue<bool>(out var on) && !on);
        var assignment = settings["taskAssignment"]?["overrides"] as JsonArray ?? [];
        var assignmentProblems = CheckAssigneeOverrides(assignment);
        var noticeGroupProblems = CheckNoticeGroups(settings["noticeGroups"]?["groups"] as JsonArray ?? []);
        if (rules is null)
        {
            return excluded.Count + overrides.Count + suppressed.Count + disables + assignment.Count > 0
                ? [.. assignmentProblems, .. noticeGroupProblems, new(DocketingSettingsErrors.NoRelease, "", "No rules release is applied, so rule keys, Task types and reminder sets cannot be checked. Apply a rules release first.")]
                : noticeGroupProblems;
        }

        var byKey = rules.GroupBy(r => r.Document.RuleKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Document).ToList(), StringComparer.Ordinal);
        var problems = new List<SettingsProblem>();

        for (var i = 0; i < excluded.Count; i++)
        {
            var pointer = "/ruleApplicability/excludedRuleKeys/" + i.ToString(CultureInfo.InvariantCulture);
            if (!byKey.TryGetValue(excluded[i], out var versions))
            {
                problems.Add(new(DocketingSettingsErrors.UnknownRule, pointer, "The rule " + excluded[i] + " is not in the applied rules release."));
            }
            else if (versions.Any(IsMandatory))
            {
                problems.Add(new(DocketingSettingsErrors.MandatoryRule, pointer, "The rule " + excluded[i] + " is Mandatory and cannot be switched off."));
            }
        }

        // A bulk disable that reaches a Mandatory rule is refused whole (uac-r2 pass 1, 418b): the schema's "never reaches a Mandatory rule".
        var mandatory = rules.Select(r => r.Document).Where(IsMandatory).ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i] is not JsonObject entry || entry["enabled"] is not JsonValue enabled || !enabled.TryGetValue<bool>(out var on) || on)
            {
                continue;
            }

            var scopeKind = Text(entry["scopeKind"]);
            var values = Strings(entry["values"]).ToHashSet(StringComparer.Ordinal);
            var reached = mandatory.Where(rule => DisableReaches(scopeKind, values, rule)).Select(rule => rule.RuleKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (reached.Count > 0)
            {
                problems.Add(new(DocketingSettingsErrors.MandatoryRule, "/ruleApplicability/entries/" + i.ToString(CultureInfo.InvariantCulture),
                    "The entry switches off Mandatory rules (" + string.Join(", ", reached.Take(10)) + (reached.Count > 10 ? ", ..." : "")
                    + "), which cannot be switched off. Narrow the entry or exclude the rules one by one."));
            }
        }

        var mandatorySets = mandatory.SelectMany(MandatoryReminderSets).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < suppressed.Count; i++)
        {
            if (mandatorySets.Contains(suppressed[i]))
            {
                problems.Add(new(DocketingSettingsErrors.MandatoryReminders, "/reminders/suppressedReminderSets/" + i.ToString(CultureInfo.InvariantCulture),
                    "The reminder set " + suppressed[i] + " is the minimum reminders of a Mandatory rule and cannot be suppressed."));
            }
        }

        for (var i = 0; i < overrides.Count; i++)
        {
            var pointer = "/gateOverrides/" + i.ToString(CultureInfo.InvariantCulture);
            if (overrides[i] is not JsonObject entry || Text(entry["ruleKey"]) is not { } ruleKey
                || !ContentEnumNames.TryParse<ContentGate>(Text(entry["gate"]), out var gate))
            {
                problems.Add(new(DocketingSettingsErrors.Invalid, pointer, "The gate override is not readable."));
                continue;
            }

            if (!byKey.TryGetValue(ruleKey, out var versions))
            {
                problems.Add(new(DocketingSettingsErrors.UnknownRule, pointer + "/ruleKey", "The rule " + ruleKey + " is not in the applied rules release."));
                continue;
            }

            var outcomeType = Text(entry["outcomeType"]);
            var covered = versions.SelectMany(GatesOf).Where(g => outcomeType is null || g.OutcomeType == outcomeType).Select(g => g.Gate).ToList();
            if (covered.Count == 0)
            {
                problems.Add(new(DocketingSettingsErrors.GateScopeEmpty, pointer + "/outcomeType",
                    "The rule " + ruleKey + " has no " + outcomeType + " outcome, so the override covers nothing."));
                continue;
            }

            var strictest = covered.MaxBy(GatePolicy.Rank);
            if (GatePolicy.Rank(gate) < GatePolicy.Rank(strictest))
            {
                problems.Add(new(DocketingSettingsErrors.GateLooserThanRule, pointer + "/gate",
                    "The gate " + ContentEnumNames.ToSchemaName(gate) + " is looser than the rule's " + ContentEnumNames.ToSchemaName(strictest)
                    + " gate. A gate can only be made stricter (Auto, Draft, Confirm, Manual)."));
            }
        }

        problems.AddRange(assignmentProblems);
        problems.AddRange(noticeGroupProblems);
        var taskTypes = rules.SelectMany(r => TaskTypesOf(r.Document)).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < assignment.Count; i++)
        {
            var pointer = "/taskAssignment/overrides/" + i.ToString(CultureInfo.InvariantCulture);
            if (assignment[i] is not JsonObject entry)
            {
                continue;
            }

            if (Text(entry["ruleKey"]) is { } ruleKey && !byKey.ContainsKey(ruleKey))
            {
                problems.Add(new(DocketingSettingsErrors.UnknownRule, pointer + "/ruleKey", "The rule " + ruleKey + " is not in the applied rules release."));
            }

            if (Text(entry["taskType"]) is { } taskType && !taskTypes.Contains(taskType))
            {
                problems.Add(new(DocketingSettingsErrors.UnknownTaskType, pointer + "/taskType",
                    "No rule of the applied rules release creates a Task of type " + taskType + ", so the override covers nothing."));
            }
        }

        return problems;
    }

    /// <summary>
    /// Task 421: the checks of the assignee overrides that need no release. Every role code is one of the closed set's (the C# map, so a
    /// schema that grew a code the server does not map is refused, never saved), and a Task type or a rule key is overridden at most once.
    /// </summary>
    internal static List<SettingsProblem> CheckAssigneeOverrides(JsonArray overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        var problems = new List<SettingsProblem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < overrides.Count; i++)
        {
            var pointer = "/taskAssignment/overrides/" + i.ToString(CultureInfo.InvariantCulture);
            if (overrides[i] is not JsonObject entry || entry["assignees"] is not JsonObject map)
            {
                problems.Add(new(DocketingSettingsErrors.Invalid, pointer, "The assignee override is not readable."));
                continue;
            }

            foreach (var (slot, value) in map)
            {
                var code = Text(value);
                if (!TaskAssigneeRoles.TryColumnOf(code, out _))
                {
                    problems.Add(new(DocketingSettingsErrors.UnknownAssigneeRole, pointer + "/assignees/" + slot,
                        "The value is not one of the assignee roles (" + string.Join(", ", TaskAssigneeRoles.ColumnByRole.Keys) + ")."));
                }
            }

            var key = Text(entry["taskType"]) is { } taskType ? "taskType:" + taskType : Text(entry["ruleKey"]) is { } ruleKey ? "ruleKey:" + ruleKey : null;
            if (key is not null && !seen.Add(key))
            {
                problems.Add(new(DocketingSettingsErrors.DuplicateAssigneeOverride, pointer,
                    "Another assignee override already names the same " + (key.StartsWith("taskType:", StringComparison.Ordinal) ? "Task type" : "rule") + "."));
            }
        }

        return problems;
    }

    /// <summary>
    /// uac-r2 407c pass 1 K5c: the upper-case recipient role codes that name one person, never a team: the content's
    /// <c>RESPONSIBLE_ATTORNEY</c> (8 Notify outcomes) and <c>CLIENT_CONTACT</c> (2), and the upper-case spelling of each person role of
    /// <see cref="TaskAssigneeRoles.ColumnByRole"/>. A notice group may name none of them. Ordinal (codes are upper-case by schema).
    /// </summary>
    internal static readonly IReadOnlySet<string> UpperCasePersonRoleCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "RESPONSIBLE_ATTORNEY", "CLIENT_CONTACT",
        "ASSIGNED_ATTORNEY_1", "ASSIGNED_ATTORNEY_2", "ASSIGNED_PARALEGAL_1", "ASSIGNED_PARALEGAL_2", "ASSIGNED_TO_INTERNAL", "ASSIGNED_TO_EXTERNAL",
    };

    /// <summary>
    /// Task 407c owner decision 2026-12-13: the save-time team check. Each mapped team is read app-only through
    /// <see cref="NoticeGroups.ResolveAsync"/>, the same reads and the same eligibility rules as delivery: no team is
    /// <see cref="DocketingSettingsErrors.NoticeGroupTeamMissing"/>, a team that may not be a notice group is
    /// <see cref="DocketingSettingsErrors.NoticeGroupTeamIneligible"/>, and a team that could not be read is
    /// <see cref="DocketingSettingsErrors.NoticeGroupTeamUnverified"/> (the save is refused, never passed unchecked). An empty or over-cap group
    /// is saved: membership changes without a settings save, and delivery falls back for both.
    /// ADVISORY ONLY (uac-r2 condition): a team can gain a role, a share or members after the save, so the Notify handler re-checks everything at
    /// every delivery; nothing at run time trusts this check.
    /// </summary>
    internal static async Task<IReadOnlyList<SettingsProblem>> CheckNoticeGroupTeamsAsync(
        IGenericEntityService entities, IConfiguration configuration, JsonObject settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(settings);
        var problems = new List<SettingsProblem>();
        if (settings["noticeGroups"] is not JsonObject section || section["groups"] is not JsonArray groups)
        {
            return problems;
        }

        var cap = section["maxMembers"] is JsonValue value && value.TryGetValue<int>(out var max) ? max : NoticeGroups.DefaultMaxMembers;
        for (var i = 0; i < groups.Count; i++)
        {
            if (groups[i] is not JsonObject entry || !Guid.TryParse(Text(entry["teamId"]), out var teamId) || teamId == Guid.Empty)
            {
                continue; // the shape check refused it already
            }

            var pointer = "/noticeGroups/groups/" + i.ToString(CultureInfo.InvariantCulture) + "/teamId";
            var group = await NoticeGroups.ResolveAsync(entities, configuration, teamId, cap, ct).ConfigureAwait(false);
            switch (group.Status)
            {
                case NoticeGroupStatus.Missing:
                    problems.Add(new(DocketingSettingsErrors.NoticeGroupTeamMissing, pointer, "No team has this id."));
                    break;
                case NoticeGroupStatus.Ineligible:
                    problems.Add(new(DocketingSettingsErrors.NoticeGroupTeamIneligible, pointer,
                        "The team may not be a notice group (" + group.Outcome + "): use a user-created Access team that holds no role and no share, and is not a security team."));
                    break;
                case NoticeGroupStatus.Unreadable:
                    problems.Add(new(DocketingSettingsErrors.NoticeGroupTeamUnverified, pointer,
                        "The team could not be read, so it could not be checked; nothing was saved. Try again."));
                    break;
            }
        }

        return problems;
    }

    /// <summary>
    /// Task 407c: the checks of the notice groups that need no release. A role is named at most once (one role, one team), and a role is
    /// never one of the closed person role codes (TaskAssigneeRoles: a person role resolves through its contact column, never a team).
    /// Whether the team may be a notice group (an Access team that grants nothing, never a uac-r2 security team) is checked at save by
    /// <see cref="CheckNoticeGroupTeamsAsync"/> (advisory), at every delivery by the Notify handler, and by <c>scripts/Test-NoticeGroups.ps1 -Verify</c>.
    /// uac-r2 407c pass 1 K5c: the upper-case content codes that name ONE PERSON (<see cref="UpperCasePersonRoleCodes"/>) are refused the
    /// same way, so a person notice is never fanned out to a team.
    /// </summary>
    internal static List<SettingsProblem> CheckNoticeGroups(JsonArray groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var problems = new List<SettingsProblem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < groups.Count; i++)
        {
            var pointer = "/noticeGroups/groups/" + i.ToString(CultureInfo.InvariantCulture);
            if (groups[i] is not JsonObject entry || Text(entry["role"]) is not { Length: > 0 } role)
            {
                problems.Add(new(DocketingSettingsErrors.Invalid, pointer, "The notice group is not readable."));
                continue;
            }

            if (TaskAssigneeRoles.TryColumnOf(role, out _) || UpperCasePersonRoleCodes.Contains(role))
            {
                problems.Add(new(DocketingSettingsErrors.NoticeGroupPersonRole, pointer + "/role",
                    "The role names one person (" + string.Join(", ", TaskAssigneeRoles.ColumnByRole.Keys.Concat(UpperCasePersonRoleCodes)) + "); a notice group names a team role."));
            }
            else if (!ContentEnumNames.TryParse<RuleNoticeTeamRole>(role, out _))
            {
                // RV074 follow-up: the keys are the same closed list the content may name (rule.schema.json teamRole); no free text.
                problems.Add(new(DocketingSettingsErrors.NoticeGroupUnknownRole, pointer + "/role",
                    "The role is not a notice team role code; use one of: " + string.Join(", ", ContentEnumNames.AllNames<RuleNoticeTeamRole>()) + "."));
            }

            if (!seen.Add(role))
            {
                problems.Add(new(DocketingSettingsErrors.DuplicateNoticeGroup, pointer + "/role", "Another notice group already names the same role."));
            }
        }

        return problems;
    }

    /// <summary>Task 421: the Task types <paramref name="rule"/> creates (its members, its watch, its cycle's due and instruction Tasks).</summary>
    internal static IEnumerable<string> TaskTypesOf(RuleDocument rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        foreach (var member in rule.Members ?? [])
        {
            yield return member.TaskType;
        }

        if (rule.Watch is { } watch)
        {
            yield return watch.TaskType;
        }

        if (rule.Cycle is { } cycle)
        {
            yield return cycle.DueTaskType;
            if (cycle.InstructionTaskType is { } instruction)
            {
                yield return instruction;
            }
        }
    }

    /// <summary>
    /// Whether a bulk disable of <paramref name="scopeKind"/> <paramref name="values"/> reaches <paramref name="rule"/>: a jurisdiction the rule's
    /// offices name, an IP type it covers, or its rule type. A practice group is not a property of a rule (it is the matter's), so a practice
    /// group disable can reach any rule on that group's matters, Mandatory ones included: it reaches every rule (fail closed).
    /// </summary>
    internal static bool DisableReaches(string? scopeKind, IReadOnlySet<string> values, RuleDocument rule) => scopeKind switch
    {
        "jurisdiction" => rule.Scope.Offices.Any(values.Contains),
        "ipType" => rule.Scope.IpTypes.Any(t => values.Contains(ContentEnumNames.ToSchemaName(t))),
        "ruleType" => values.Contains(rule.RuleType.ToString()),
        _ => true,
    };

    /// <summary>True when the rule has a Mandatory task-block member or a Mandatory watch (the classification is the official pack's, D-DK-05).</summary>
    public static bool IsMandatory(RuleDocument rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return (rule.Members?.Any(m => m.Class == ContentTaskClass.Mandatory) ?? false) || rule.Watch?.Class == ContentTaskClass.Mandatory;
    }

    /// <summary>The reminder sets the Mandatory members and the Mandatory watch of <paramref name="rule"/> use.</summary>
    internal static IEnumerable<string> MandatoryReminderSets(RuleDocument rule)
    {
        foreach (var member in rule.Members ?? [])
        {
            if (member.Class == ContentTaskClass.Mandatory && !string.IsNullOrEmpty(member.Reminders))
            {
                yield return member.Reminders;
            }
        }

        if (rule.Watch is { Class: ContentTaskClass.Mandatory, Reminders: { Length: > 0 } watchSet })
        {
            yield return watchSet;
        }
    }

    /// <summary>Every gate of <paramref name="rule"/> with the settings outcome type it falls under (see the remarks).</summary>
    internal static IEnumerable<(string OutcomeType, ContentGate Gate)> GatesOf(RuleDocument rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var members = rule.Members ?? [];
        foreach (var member in members)
        {
            yield return ("CreateEvent", member.Gate);
        }

        foreach (var group in rule.ClosureGroups ?? [])
        {
            yield return ("CloseEvent", group.CloseGate);
        }

        if (members.Count > 0 && (rule.BlockClosingActions?.Count ?? 0) > 0)
        {
            yield return ("CloseEvent", members.Any(m => m.Class == ContentTaskClass.Mandatory) ? ContentGate.Confirm : ContentGate.Auto);
        }

        if (rule.Watch is { } watch)
        {
            yield return ("CreateEvent", watch.Gate);
            yield return ("CloseEvent", watch.CloseMode == ContentCloseMode.Quick ? ContentGate.Auto : ContentGate.Confirm);
            if (watch.LapseAction is not null)
            {
                yield return ("CreateEvent", ContentGate.Auto);
            }
        }

        if (rule.Cycle is { } cycle)
        {
            yield return ("CreateEvent", cycle.Gate);
        }

        foreach (var outcome in rule.Outcomes ?? [])
        {
            if (outcome is RuleGatedOutcome gated && OutcomeTypeOf(gated) is { } type)
            {
                yield return (type, gated.Gate);
            }
        }
    }

    /// <summary>The settings schema's <c>outcomeType</c> spelling of an outcome.</summary>
    internal static string? OutcomeTypeOf(RuleGatedOutcome outcome) => outcome switch
    {
        CreateEventOutcome => "CreateEvent",
        CloseEventOutcome => "CloseEvent",
        SupersedeEventOutcome => "SupersedeEvent",
        UpdateFieldOutcome => "UpdateField",
        CreateRecordOutcome => "CreateRecord",
        CreateFamilyMembersOutcome => "CreateFamilyMembers",
        NotifyOutcome => "Notify",
        EmailOutcome => "Email",
        _ => null,
    };

    internal static IReadOnlyList<string> Strings(JsonNode? node) =>
        node is JsonArray array ? array.Select(Text).OfType<string>().ToList() : [];

    internal static string? Text(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string ReadResource(string name)
    {
        using var stream = typeof(DocketingSettingsValidator).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource '{name}' is missing (Sprk.Bff.Api.csproj, the rules settings item group).");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
