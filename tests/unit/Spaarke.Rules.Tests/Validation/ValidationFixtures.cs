using System.Text.Json.Nodes;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Tests.Validation;

/// <summary>Edits a JSON tree by RFC 6901 pointer, so a test changes one thing in a valid 001 example and expects one result.</summary>
internal static class JsonEdit
{
    internal static JsonNode Get(JsonNode root, string pointer)
    {
        var node = root;
        foreach (var segment in Segments(pointer))
        {
            node = node is JsonArray array ? array[int.Parse(segment, System.Globalization.CultureInfo.InvariantCulture)] : node![segment];
        }

        return node!;
    }

    /// <summary>Sets (or adds) the value at <paramref name="pointer"/>. The parent must exist.</summary>
    internal static void Set(JsonNode root, string pointer, JsonNode? value)
    {
        var segments = Segments(pointer);
        var parent = Get(root, "/" + string.Join('/', segments[..^1]));
        if (segments.Length == 1)
        {
            parent = root;
        }

        var last = segments[^1];
        if (parent is JsonArray array)
        {
            array[int.Parse(last, System.Globalization.CultureInfo.InvariantCulture)] = value;
        }
        else
        {
            parent.AsObject()[last] = value;
        }
    }

    /// <summary>Removes the property or array item at <paramref name="pointer"/>.</summary>
    internal static void Remove(JsonNode root, string pointer)
    {
        var segments = Segments(pointer);
        var parent = segments.Length == 1 ? root : Get(root, "/" + string.Join('/', segments[..^1]));
        if (parent is JsonArray array)
        {
            array.RemoveAt(int.Parse(segments[^1], System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            parent.AsObject().Remove(segments[^1]);
        }
    }

    /// <summary>Inserts <paramref name="value"/> into the array at <paramref name="pointer"/>.</summary>
    internal static void Insert(JsonNode root, string pointer, int index, JsonNode value) => Get(root, pointer).AsArray().Insert(index, value);

    /// <summary>Appends <paramref name="value"/> to the array at <paramref name="pointer"/>.</summary>
    internal static void Append(JsonNode root, string pointer, JsonNode value) => Get(root, pointer).AsArray().Add(value);

    internal static JsonNode Parse(string json) => JsonNode.Parse(json)!;

    private static string[] Segments(string pointer) => pointer.Split('/', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>One content file of a release: its artifact kind (<see cref="ReleaseArtifactKinds"/>) and its text.</summary>
internal sealed record ReleaseFile(string Kind, string Json);

/// <summary>Reference data (catalog, parameters, calendars, field allow-list) generated to fit one rule document; <c>Files</c> is the text it was loaded from.</summary>
internal sealed record ReferenceData(
    CatalogSet Catalog, IReadOnlyList<ParametersDocument> Parameters, CalendarSet Calendars, IReadOnlyCollection<string> Fields, IReadOnlyList<ReleaseFile> Files)
{
    internal RuleValidationContext Context(RuleValidationStage stage = RuleValidationStage.Load) => new()
    {
        Stage = stage,
        Catalog = Catalog,
        Parameters = Parameters,
        Calendars = Calendars,
        UpdatableFields = Fields,
    };
}

/// <summary>
/// Builds the reference data a rule needs from the rule itself: every Action type, Task type, parameter, reminder set, calendar and
/// updatable field it names exists. A test builds it from the UNEDITED example and then edits the rule, so an edit that names
/// something else names something the data does not have.
/// </summary>
internal static class ReferenceFixtures
{
    /// <summary>In the place of an outcome of <c>completions</c>: the Action is the Task type's notPayableAction.</summary>
    internal const string NotPayable = "notPayableAction";

    /// <param name="rule">The rule the data fits.</param>
    /// <param name="facts">The facts an Action type declares.</param>
    /// <param name="integerParams">Integer parameters to add.</param>
    /// <param name="completions">
    /// The Action a Task type records when it closes with an outcome; an Action or outcome named here is added. <see cref="NotPayable"/> in the
    /// place of the outcome makes the Action the Task type's notPayableAction (task 405ad), and the Task type a maintenance one.
    /// </param>
    internal static ReferenceData For(
        JsonNode rule, (string Action, string Name, string Type)[] facts, string[]? integerParams = null, (string Task, string Outcome, string Action)[]? completions = null)
    {
        var refs = new Refs();
        Walk(rule, null, refs);
        refs.Actions.UnionWith((completions ?? []).Select(c => c.Action));

        var actionTypes = new JsonArray();
        foreach (var code in refs.Actions.Order(StringComparer.Ordinal))
        {
            var action = new JsonObject
            {
                ["code"] = code,
                ["label"] = "Test action " + code,
                ["kind"] = "filing",
                ["scope"] = new JsonObject { ["offices"] = new JsonArray("US"), ["ipTypes"] = new JsonArray("PATENT") },
            };
            var declared = facts.Where(f => f.Action == code).ToList();
            if (declared.Count > 0)
            {
                action["facts"] = new JsonArray(declared.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["type"] = f.Type, ["required"] = false }).ToArray());
            }

            actionTypes.Add(action);
        }

        var taskTypes = new JsonArray();
        foreach (var code in refs.Tasks.Order(StringComparer.Ordinal))
        {
            var outcomes = new JsonArray();
            var notPayable = (completions ?? []).Where(c => c.Task == code && c.Outcome == NotPayable).Select(c => c.Action).SingleOrDefault();
            foreach (var (_, outcome, action) in (completions ?? []).Where(c => c.Task == code && c.Outcome != NotPayable))
            {
                outcomes.Add(new JsonObject { ["outcome"] = outcome, ["completionAction"] = action });
            }

            if (!outcomes.Any(o => o!["outcome"]!.GetValue<string>() == "Completed"))
            {
                outcomes.Insert(0, new JsonObject { ["outcome"] = "Completed" });
            }

            var taskType = new JsonObject
            {
                ["code"] = code,
                ["label"] = "Test task " + code,
                ["category"] = notPayable is null ? "other" : "maintenance",
                ["completionOutcomes"] = outcomes,
            };
            if (notPayable is not null)
            {
                taskType["notPayableAction"] = notPayable;
            }

            taskTypes.Add(taskType);
        }

        var catalogJson = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["catalogId"] = "TEST-CATALOG",
            ["assurance"] = "authored-draft",
            ["actionTypes"] = actionTypes,
            ["taskTypes"] = taskTypes,
        }.ToJsonString();

        var catalog = CatalogSet.Load([new CatalogSource("test-catalog.json", catalogJson)]);
        if (catalog.Value is null)
        {
            throw new InvalidOperationException("The generated test catalog did not load: " + string.Join("; ", catalog.Diagnostics.Select(d => d.ToString())));
        }

        var parameters = new JsonArray();
        foreach (var code in refs.Params.Append("TEST.UNUSED").Distinct().Order(StringComparer.Ordinal))
        {
            parameters.Add(new JsonObject
            {
                ["code"] = code,
                ["valueType"] = "period",
                ["values"] = new JsonArray(new JsonObject { ["office"] = "ANY", ["effectiveFrom"] = "2000-01-01", ["value"] = "P3M", ["source"] = "TEST-AUTHORITY" }),
            });
        }

        foreach (var code in integerParams ?? [])
        {
            parameters.Add(new JsonObject
            {
                ["code"] = code,
                ["valueType"] = "integer",
                ["values"] = new JsonArray(new JsonObject { ["office"] = "ANY", ["effectiveFrom"] = "2000-01-01", ["value"] = 3, ["source"] = "TEST-AUTHORITY" }),
            });
        }

        var reminderSets = new JsonArray();
        foreach (var code in refs.Reminders.Append("TEST-UNUSED").Distinct().Order(StringComparer.Ordinal))
        {
            reminderSets.Add(new JsonObject
            {
                ["code"] = code,
                ["reminders"] = new JsonArray(new JsonObject { ["before"] = "P1M", ["delivery"] = "inApp", ["recipientRole"] = "assignedAttorney1" }),
            });
        }

        var parametersJson = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["parameterSetId"] = "TEST-PARAMETERS",
            ["assurance"] = "authored-draft",
            ["sources"] = new JsonArray(new JsonObject { ["authorityCode"] = "TEST-AUTHORITY", ["part"] = "general", ["locator"] = "Test" }),
            ["parameters"] = parameters,
            ["reminderSets"] = reminderSets,
        }.ToJsonString();

        var loaded = ParametersLoader.Load(parametersJson, "test-parameters.json");
        if (loaded.Value is null)
        {
            throw new InvalidOperationException("The generated test parameters did not load: " + string.Join("; ", loaded.Diagnostics.Select(d => d.ToString())));
        }

        var calendars = CalendarSourcesFor(refs);
        var set = CalendarSet.Load(calendars);
        return new ReferenceData(
            catalog.Value,
            [loaded.Value],
            set.Value ?? throw new InvalidOperationException("The generated test calendars did not load: " + string.Join("; ", set.Diagnostics.Select(d => d.ToString()))),
            refs.Fields.ToList(),
            [
                new ReleaseFile(ReleaseArtifactKinds.Catalog, catalogJson),
                new ReleaseFile(ReleaseArtifactKinds.Parameters, parametersJson),
                .. calendars.Select(c => new ReleaseFile(ReleaseArtifactKinds.Calendar, c.Json)),
            ]);
    }

    /// <summary>One office calendar per calendar the rule names, defining every notification fiction the rule names on it.</summary>
    /// <summary>The code of the excess-extension fiction every generated calendar defines.</summary>
    internal const string ExcessFictionCode = "TEST.EXCESS";

    /// <summary>The code of the fiction every generated calendar defines as deemed up to 2023-10-31 and excess from 2023-11-01.</summary>
    internal const string MixedFictionCode = "TEST.MIXED";

    private static List<CatalogSource> CalendarSourcesFor(Refs refs)
    {
        var sources = new List<CatalogSource>();
        foreach (var id in refs.Calendars.Order(StringComparer.Ordinal))
        {
            var fictions = new JsonArray();
            foreach (var code in refs.Fictions.Where(f => f.Calendar == id).Select(f => f.Fiction).Distinct().Order(StringComparer.Ordinal))
            {
                fictions.Add(new JsonObject
                {
                    ["code"] = code,
                    ["kind"] = "documentDatePlusDays",
                    ["days"] = 10,
                    ["effectiveFrom"] = "2000-01-01",
                    ["sourceRef"] = "TEST-SOURCE",
                });
            }

            // An excess-extension fiction on every calendar (EPC R.126(2) style), so a case can move a fiction step onto that kind
            // (RV033 places it after the offset; task 107 working decision on OQ-104-1).
            fictions.Add(new JsonObject
            {
                ["code"] = ExcessFictionCode,
                ["kind"] = "documentDateWithExcessExtension",
                ["thresholdDays"] = 7,
                ["effectiveFrom"] = "2000-01-01",
                ["sourceRef"] = "TEST-SOURCE",
            });

            // A fiction that changes kind on 2023-11-01, as EPO.R126 does: deemed before, excess from that date.
            fictions.Add(new JsonObject
            {
                ["code"] = MixedFictionCode,
                ["kind"] = "documentDatePlusDays",
                ["days"] = 10,
                ["effectiveFrom"] = "2000-01-01",
                ["effectiveTo"] = "2023-10-31",
                ["sourceRef"] = "TEST-SOURCE",
            });
            fictions.Add(new JsonObject
            {
                ["code"] = MixedFictionCode,
                ["kind"] = "documentDateWithExcessExtension",
                ["thresholdDays"] = 7,
                ["effectiveFrom"] = "2023-11-01",
                ["sourceRef"] = "TEST-SOURCE",
            });

            var calendar = new JsonObject
            {
                ["schemaVersion"] = "1.0",
                ["calendarId"] = id,
                ["office"] = "EP",
                ["kind"] = "office",
                ["timeZone"] = "Europe/Berlin",
                ["calendarVersion"] = "2027.1",
                ["assurance"] = "authored-draft",
                ["coverage"] = new JsonObject { ["from"] = "2027-01-01", ["to"] = "2027-12-31" },
                ["weekendDays"] = new JsonArray("SATURDAY", "SUNDAY"),
                ["sources"] = new JsonArray(new JsonObject { ["id"] = "TEST-SOURCE", ["title"] = "Test notice", ["url"] = "https://example.org/notice" }),
                ["closedDays"] = new JsonArray(),
            };
            if (fictions.Count > 0)
            {
                calendar["notificationFictions"] = fictions;
            }

            sources.Add(new CatalogSource("test-calendar-" + id + ".json", calendar.ToJsonString()));
        }

        return sources;
    }

    private sealed class Refs
    {
        internal HashSet<string> Actions { get; } = new(StringComparer.Ordinal);

        internal HashSet<string> Tasks { get; } = new(StringComparer.Ordinal);

        internal HashSet<string> Params { get; } = new(StringComparer.Ordinal);

        internal HashSet<string> Reminders { get; } = new(StringComparer.Ordinal);

        internal HashSet<string> Calendars { get; } = new(StringComparer.Ordinal);

        internal List<(string Calendar, string Fiction)> Fictions { get; } = [];

        internal HashSet<string> Fields { get; } = new(StringComparer.Ordinal);
    }

    private static void Walk(JsonNode? node, string? key, Refs refs)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["op"]?.GetValue<string>() == "notificationFiction"
                    && obj["calendar"]?.GetValue<string>() is { } fictionCalendar
                    && obj["fiction"]?.GetValue<string>() is { } fiction)
                {
                    refs.Fictions.Add((fictionCalendar, fiction));
                }

                foreach (var (name, child) in obj)
                {
                    Walk(child, name, refs);
                }

                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    Walk(child, key, refs);
                }

                break;
            case JsonValue value when value.TryGetValue<string>(out var text):
                switch (key)
                {
                    case "trigger" or "actionTypeCode" or "lapseAction" or "confirmingActions":
                        refs.Actions.Add(text);
                        break;
                    case "taskType" or "dueTaskType" or "instructionTaskType" or "taskTypes":
                        refs.Tasks.Add(text);
                        break;
                    case "param":
                        refs.Params.Add(text);
                        break;
                    case "reminders":
                        refs.Reminders.Add(text);
                        break;
                    case "calendar":
                        refs.Calendars.Add(text);
                        break;
                    case "field":
                        refs.Fields.Add(text);
                        break;
                }

                break;
        }
    }
}

/// <summary>
/// The one marked rule of the tests (task 405ah slice E1), a test fixture and no content: the deadline-family example with
/// <c>closedRight</c>, a closing trigger and no block-closing Action. Its members, closure groups and finalDueMember stay.
/// </summary>
internal static class ClosedRightFixture
{
    internal const string Example = "rule.valid.deadline-family.json";

    internal static void Mark(JsonNode rule, string trigger = ClosedRightTriggers.LapsedFee)
    {
        rule["closedRight"] = true;
        rule["match"]!["trigger"] = trigger;
        rule.AsObject().Remove("blockClosingActions");
    }

    internal static JsonObject MarkedRule(string trigger = ClosedRightTriggers.LapsedFee)
    {
        var rule = ValidatorTestSupport.Example(Example);
        Mark(rule, trigger);
        return rule;
    }
}

internal static class ValidatorTestSupport
{
    internal static JsonObject Example(string fileName) => RuleTestContent.LoadNode(fileName).AsObject();

    internal static RuleValidationReport Validate(JsonNode rule, RuleValidationContext? context = null) =>
        RuleValidator.Validate(rule.ToJsonString(), context);

    /// <summary>The codes of a report's findings, for failure messages.</summary>
    internal static string Describe(RuleValidationReport report) =>
        report.Diagnostics.Count == 0 ? "(no findings)" : string.Join(Environment.NewLine, report.Diagnostics.Select(d => d.ToString()));
}
