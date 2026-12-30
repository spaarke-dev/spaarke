using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Taxonomy;

namespace Spaarke.Rules.Migration.Emit;

/// <summary>
/// Every Action type and Task type code the migrated drafts use, with the offices, IP types and legacy rules behind it, rendered as
/// the draft catalog (task 203). Codes are unique across the release (design 6.7), so one entry serves every office that uses a code:
/// its scope is the union (ANY above 200 offices). The first registration of a code fixes its kind or category; a later registration
/// that disagrees is listed for review, never silently changed. Catalog files: <c>catalog/GENERIC.json</c> (the system Action) and
/// <c>catalog/MIGRATED-{AREA}[-n].json</c> by the area of the code's first IP type, at most 2,000 entries per array.
/// </summary>
public sealed class CodeRegistry
{
    public const string CatalogFolder = "catalog/";
    public const string MissedAction = "SYS.TASK.MISSED";
    public const int MaxEntries = 2000;
    public const int MaxMigratedFrom = 200;

    private readonly SortedDictionary<string, ActionEntry> _actions = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, TaskEntry> _tasks = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _conflicts = new(StringComparer.Ordinal);

    private sealed class ActionEntry(string code, string label, string kind, string? recordsFact)
    {
        public string Code { get; } = code;

        public string Label { get; } = label;

        public string Kind { get; } = kind;

        public string? RecordsFact { get; } = recordsFact;

        public SortedSet<string> Offices { get; } = new(StringComparer.Ordinal);

        public HashSet<string> IpTypes { get; } = new(StringComparer.Ordinal);

        public SortedSet<long> From { get; } = [];
    }

    private sealed class TaskEntry(string code, string label, string category, string area)
    {
        public string Code { get; } = code;

        public string Label { get; } = label;

        public string Category { get; set; } = category;

        public string Area { get; } = area;

        public string? CompletionAction { get; set; }

        public bool Extended { get; set; }

        public SortedSet<long> From { get; } = [];
    }

    /// <summary>Codes registered with two different kinds or categories (the first one is kept).</summary>
    public IReadOnlyCollection<string> Conflicts => _conflicts;

    public int ActionCount => _actions.Count;

    public int TaskCount => _tasks.Count;

    public bool HasAction(string code) => _actions.ContainsKey(code);

    /// <summary>Registers one use of an Action type code.</summary>
    public void Action(string code, string label, string kind, IEnumerable<string> offices, IEnumerable<string> ipTypes, IEnumerable<long> from, string? recordsFact = null)
    {
        if (!_actions.TryGetValue(code, out var entry))
        {
            entry = new ActionEntry(code, CodeTaxonomy.Label(label), kind, recordsFact);
            _actions.Add(code, entry);
        }
        else if (entry.Kind != kind || entry.RecordsFact != recordsFact)
        {
            _conflicts.Add("action " + code + ": " + entry.Kind + " / " + kind);
        }

        entry.Offices.UnionWith(offices);
        entry.IpTypes.UnionWith(ipTypes);
        entry.From.UnionWith(from);
    }

    /// <summary>Registers one use of a Task type code. A cycle Task type (completion Action given) takes the cycle category.</summary>
    public void Task(string code, string label, string category, string area, IEnumerable<long> from, string? completionAction = null)
    {
        if (!_tasks.TryGetValue(code, out var entry))
        {
            entry = new TaskEntry(code, CodeTaxonomy.Label(label), category, area);
            _tasks.Add(code, entry);
        }
        else if (completionAction is null && entry.Category != category && entry.CompletionAction is null)
        {
            _conflicts.Add("task " + code + ": " + entry.Category + " / " + category);
        }

        if (completionAction is not null && entry.CompletionAction is null)
        {
            if (entry.Category != category)
            {
                _conflicts.Add("task " + code + ": " + entry.Category + " / " + category + " (cycle category kept)");
            }

            entry.Category = category;
            entry.CompletionAction = completionAction;
        }

        entry.From.UnionWith(from);
    }

    /// <summary>The Task type can be closed as Extended (a T-EXT tier activates on it).</summary>
    public void AllowExtended(string taskCode)
    {
        if (_tasks.TryGetValue(taskCode, out var entry))
        {
            entry.Extended = true;
        }
    }

    /// <summary>
    /// Registers the codes of an already-assembled draft (the task 004 spike drafts), so they validate against the same catalog: its
    /// trigger or triggers, the Actions of its activations and closings, its members' Task types and its cycle's due Task type.
    /// </summary>
    public void RegisterDraft(JsonNode document)
    {
        var offices = Strings(document["scope"]?["offices"]);
        var ipTypes = Strings(document["scope"]?["ipTypes"]);
        var from = (document["migratedFrom"] as JsonArray ?? []).Select(n => n!.GetValue<long>()).ToArray();
        var area = ipTypes.Count > 0 ? OfficeTaxonomy.Area(ipTypes[0]) : "PAT";
        var written = document["match"]?["trigger"];
        foreach (var trigger in written is null or JsonArray ? Strings(written) : [written.GetValue<string>()])
        {
            Action(trigger, trigger, "office", offices, ipTypes, from);
        }

        foreach (var member in document["members"] as JsonArray ?? [])
        {
            var task = member!["taskType"]!.GetValue<string>();
            Task(task, task, "other", area, from);
            if (member["activation"]?["actionTypeCode"]?.GetValue<string>() is { } activation)
            {
                Action(activation, activation, "office", offices, ipTypes, from);
            }
        }

        // A member that starts when another member is closed as Extended (a T-EXT tier, as the full migration's AllowExtended): that
        // member's Task type must offer Extended, or the tier can never start (SA104; task 213 review F2, EP-PAT-ART94-3-P2M).
        var taskOfMember = (document["members"] as JsonArray ?? [])
            .Where(m => m?["key"] is not null)
            .ToDictionary(m => m!["key"]!.GetValue<string>(), m => m!["taskType"]!.GetValue<string>(), StringComparer.Ordinal);
        foreach (var member in document["members"] as JsonArray ?? [])
        {
            if (member!["activation"] is JsonObject { } activation
                && activation["on"]?.GetValue<string>() == "outcome"
                && activation["outcome"]?.GetValue<string>() == "Extended"
                && activation["member"]?.GetValue<string>() is { } previous
                && taskOfMember.TryGetValue(previous, out var previousTask))
            {
                AllowExtended(previousTask);
            }
        }

        foreach (var group in document["closureGroups"] as JsonArray ?? [])
        {
            foreach (var closing in group!["closingActions"] as JsonArray ?? [])
            {
                var code = closing!["actionTypeCode"]!.GetValue<string>();
                Action(code, code, "office", offices, ipTypes, from);
            }
        }

        if (document["cycle"]?["dueTaskType"]?.GetValue<string>() is { } due)
        {
            var completion = CodeTaxonomy.CompletionCode(due);
            Action(completion, "Completed: " + due, "completion", offices, ipTypes, from);
            Task(due, due, CodeTaxonomy.CycleCategory(document["cycle"]!["periodKind"]!.GetValue<string>()), area, from, completion);
        }
    }

    /// <summary>Registers the Action types a signal map maps to.</summary>
    public void RegisterSignalMap(JsonNode map)
    {
        foreach (var entry in map["entries"] as JsonArray ?? [])
        {
            var code = entry!["actionTypeCode"]!.GetValue<string>();
            var from = (entry["migratedFrom"] as JsonArray ?? []).Select(n => n!.GetValue<long>());
            Action(code, code, "office", Strings(entry["scope"]?["offices"]), Strings(entry["scope"]?["ipTypes"]), from);
        }
    }

    /// <summary>The catalog files (path under the drafts root to content).</summary>
    public SortedDictionary<string, string> Render()
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var generic = new JsonArray
        {
            new JsonObject
            {
                ["code"] = MissedAction,
                ["label"] = "Task date passed", // owner decision 2026-12-14: no user text says "missed" (the code stays)
                ["kind"] = "system",
                ["scope"] = Scope(["ANY"], LegacyRead.IpTypeOrder),
            },
        };
        files[CatalogFolder + "GENERIC.json"] = DraftJson.Serialize(Catalog("GENERIC", "Shared catalog of the migrated drafts: the system Action the engine emits.", generic, []));

        var actionsByArea = _actions.Values.Where(a => a.Code != MissedAction).GroupBy(a => AreaOf(a.IpTypes));
        var tasksByArea = _tasks.Values.GroupBy(t => t.Area).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        var areas = actionsByArea.Select(g => g.Key).Concat(tasksByArea.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var actionsLookup = actionsByArea.ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        foreach (var area in areas)
        {
            var actions = actionsLookup.GetValueOrDefault(area) ?? [];
            var tasks = tasksByArea.GetValueOrDefault(area) ?? [];
            var parts = Math.Max(1, (int)Math.Ceiling(Math.Max(actions.Length, tasks.Length) / (double)MaxEntries));
            for (var part = 0; part < parts; part++)
            {
                var id = "MIGRATED-" + area + (part == 0 ? string.Empty : "-" + (part + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                var actionJson = new JsonArray(actions.Skip(part * MaxEntries).Take(MaxEntries).Select(a => (JsonNode?)ActionJson(a)).ToArray());
                var taskJson = new JsonArray(tasks.Skip(part * MaxEntries).Take(MaxEntries).Select(t => (JsonNode?)TaskJson(t)).ToArray());
                files[CatalogFolder + id + ".json"] = DraftJson.Serialize(Catalog(id, "Migrated catalog for the " + area + " area: the Action and Task types the migrated drafts use, proposed from the legacy names.", actionJson, taskJson));
            }
        }

        return files;
    }

    private static JsonObject Catalog(string id, string description, JsonArray actions, JsonArray tasks) => new()
    {
        ["schemaVersion"] = "1.0",
        ["catalogId"] = id,
        ["description"] = "Draft - not counsel-verified. " + description + " Migrated by task 203; codes, kinds and categories are proposals.",
        ["assurance"] = DraftJson.Assurance,
        ["gaps"] = DraftJson.Array([FullGaps.CatalogProposed]),
        ["actionTypes"] = actions,
        ["taskTypes"] = tasks,
    };

    private static JsonObject ActionJson(ActionEntry action)
    {
        var json = new JsonObject
        {
            ["code"] = action.Code,
            ["label"] = action.Label,
            ["kind"] = action.Kind,
            ["scope"] = Scope(action.Offices, LegacyRead.IpTypeOrder.Where(action.IpTypes.Contains)),
        };

        if (action.RecordsFact is not null)
        {
            json["recordsFact"] = action.RecordsFact;
        }

        if (action.From.Count is > 0 and <= MaxMigratedFrom)
        {
            json["migratedFrom"] = DraftJson.Array(action.From);
        }

        return json;
    }

    private static JsonObject TaskJson(TaskEntry task)
    {
        var outcomes = new JsonArray { task.CompletionAction is null ? new JsonObject { ["outcome"] = "Completed" } : new JsonObject { ["outcome"] = "Completed", ["completionAction"] = task.CompletionAction } };
        if (task.Extended)
        {
            outcomes.Add(new JsonObject { ["outcome"] = "Extended" });
        }

        outcomes.Add(new JsonObject { ["outcome"] = "Abandoned" });
        outcomes.Add(new JsonObject { ["outcome"] = "NotApplicable" });
        var json = new JsonObject
        {
            ["code"] = task.Code,
            ["label"] = task.Label,
            ["category"] = task.Category,
            ["completionOutcomes"] = outcomes,
        };

        if (task.From.Count is > 0 and <= MaxMigratedFrom)
        {
            json["migratedFrom"] = DraftJson.Array(task.From);
        }

        return json;
    }

    private static JsonObject Scope(IEnumerable<string> offices, IEnumerable<string> ipTypes)
    {
        var officeList = offices.ToArray();
        var typeList = ipTypes.ToArray();
        return new JsonObject
        {
            ["offices"] = DraftJson.Array(officeList.Length == 0 || officeList.Length > 200 || officeList.Contains("ANY") ? ["ANY"] : officeList),
            ["ipTypes"] = DraftJson.Array(typeList.Length == 0 ? LegacyRead.IpTypeOrder : typeList),
        };
    }

    private static string AreaOf(IReadOnlySet<string> ipTypes) =>
        LegacyRead.IpTypeOrder.FirstOrDefault(ipTypes.Contains) is { } first ? OfficeTaxonomy.Area(first) : "PAT";

    private static List<string> Strings(JsonNode? node) => (node as JsonArray ?? []).Select(n => n!.GetValue<string>()).ToList();
}
