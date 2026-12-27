using System.Text.Json.Nodes;
using Spaarke.Rules.Analysis;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Validation;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Tests.Analysis.Structural;

/// <summary>Where a must-fire case expects its finding: the file, the rule key (empty for a catalog or signal-map finding) and the JSON pointer.</summary>
internal readonly record struct Place(string Source, string RuleKey, string Pointer);

/// <summary>
/// One must-fire or must-not-fire case of one structural check. A must-fire case edits the clean release so that exactly the rule of
/// the check is broken, and expects that check at <see cref="Where"/> and no other check except those in <see cref="Also"/>. A
/// must-not-fire case is the neighbour on the other side of the boundary: the check must be absent, and so must every other check
/// except those in <see cref="Also"/>.
/// </summary>
internal sealed record StructuralCase(string CheckId, bool Fires, string Name, Place Where, string[] Also, Func<AnalysisReport> Run)
{
    internal string Id => CheckId + (Fires ? " fires: " : " quiet: ") + Name;
}

/// <summary>The case table: every structural check has at least one must-fire and one must-not-fire case here.</summary>
internal static class StructuralCases
{
    internal const string DeadlineKey = "US-PAT-OA-NONFINAL";
    internal const string DerivationKey = "US-PAT-GRANT-FIELDS";
    internal const string WatchKey = "US-DES-HAGUE-REFUSAL-WINDOW";
    internal const string CycleKey = "US-PAT-MAINTENANCE";

    private const string Orphan = "US.PAT.ORPHAN.DONE";

    /// <summary>The trigger of a next-fee rule of <c>PAT.MAINT.FEE</c>: the paid Action alone, or with <see cref="ReleaseFixture.NotPayableAction"/>.</summary>
    private const string Paid = "\"US.PAT.MAINT_FEE.PAID\"";
    private const string PaidOrNotPayable = "[" + Paid + ", \"" + ReleaseFixture.NotPayableAction + "\"]";

    /// <summary>A cycle base that is the date of the Action.</summary>
    private const string ActionDate = "{ \"kind\": \"actionBaseDate\" }";

    private static readonly Func<ReleaseFixture, JsonObject> Dl = f => f.Deadline;
    private static readonly Func<ReleaseFixture, JsonObject> Dv = f => f.Derivation;
    private static readonly Func<ReleaseFixture, JsonObject> Wt = f => f.Watch;
    private static readonly Func<ReleaseFixture, JsonObject> Cy = f => f.Cycle;
    private static readonly Func<ReleaseFixture, JsonObject> Ct = f => f.Catalog;

    internal static IReadOnlyList<StructuralCase> All { get; } = Build();

    internal static IReadOnlyDictionary<string, StructuralCase> ById { get; } = All.ToDictionary(c => c.Id, StringComparer.Ordinal);

    internal static IEnumerable<object[]> FireRows() => All.Where(c => c.Fires).Select(c => new object[] { c.Id });

    internal static IEnumerable<object[]> QuietRows() => All.Where(c => !c.Fires).Select(c => new object[] { c.Id });

    private static Place InDeadline(string pointer) => new(ReleaseFixture.DeadlineFile, DeadlineKey, pointer);

    private static Place InDerivation(string pointer) => new(ReleaseFixture.DerivationFile, DerivationKey, pointer);

    private static Place InWatch(string pointer) => new(ReleaseFixture.WatchFile, WatchKey, pointer);

    private static Place InCycle(string pointer) => new(ReleaseFixture.CycleFile, CycleKey, pointer);

    private static Place InCatalog(string pointer) => new(ReleaseFixture.CatalogFile, string.Empty, pointer);

    private static Place InSignalMap(string pointer) => new(ReleaseFixture.SignalMapFile, string.Empty, pointer);

    private static Place WholeRelease => new(string.Empty, string.Empty, string.Empty);

    private static StructuralCase Fire(string id, string name, Place where, Action<ReleaseFixture> edit, params string[] also) =>
        new(id, true, name, where, also, () => Run(edit));

    private static StructuralCase Quiet(string id, string name, Action<ReleaseFixture> edit, params string[] also) =>
        new(id, false, name, default, also, () => Run(edit));

    private static AnalysisReport Run(Action<ReleaseFixture> edit)
    {
        var fixture = new ReleaseFixture();
        edit(fixture);
        return fixture.Run();
    }

    private static JsonNode J(string json) => JsonNode.Parse(json)!;

    private static Action<ReleaseFixture> Set(Func<ReleaseFixture, JsonObject> rule, string pointer, string json) => f => JsonEdit.Set(rule(f), pointer, J(json));

    private static Action<ReleaseFixture> Del(Func<ReleaseFixture, JsonObject> rule, string pointer) => f => JsonEdit.Remove(rule(f), pointer);

    private static Action<ReleaseFixture> Add(Func<ReleaseFixture, JsonObject> rule, string pointer, string json) => f => JsonEdit.Append(rule(f), pointer, J(json));

    private static Action<ReleaseFixture> Insert(Func<ReleaseFixture, JsonObject> rule, string pointer, int index, string json) => f => JsonEdit.Insert(rule(f), pointer, index, J(json));

    private static Action<ReleaseFixture> Many(params Action<ReleaseFixture>[] edits) => f =>
    {
        foreach (var edit in edits)
        {
            edit(f);
        }
    };

    private static Action<ReleaseFixture> Tests(params string[] tests) => f => f.AddTests(tests);

    private static Action<ReleaseFixture> OrphanAction() => f => f.AddAction(Orphan, "completion");

    private static Action<ReleaseFixture> NotPayable() => f => f.AddNotPayable();

    private static Action<ReleaseFixture> WithSettings(IEnumerable<string> creationTimeDateFacts) => f =>
        f.Settings = AnalysisSettings.Create([], creationTimeDateFacts).Value ?? throw new InvalidOperationException("The settings did not build.");

    /// <summary>A rule document cloned from <paramref name="source"/> with its version changed.</summary>
    private static JsonObject CloneAtVersion(JsonObject source, int version)
    {
        var clone = source.DeepClone().AsObject();
        clone["version"] = version;
        return clone;
    }

    private static string RecordedBy(string actionCode) => "{ \"outcome\": \"Extended\", \"completionAction\": \"" + actionCode + "\" }";

    private static List<StructuralCase> Build() =>
    [
        // ── SA101 TriggerScopeDisjoint ───────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.TriggerScopeDisjoint, "the rule's offices miss the trigger Action type's", InDeadline("/scope"), Set(Dl, "/scope/offices", "[\"EP\"]")),
        Fire(StructuralChecks.TriggerScopeDisjoint, "the rule's IP types miss the trigger Action type's", InDeadline("/scope"), Set(Dl, "/scope/ipTypes", "[\"DESIGN\"]")),
        Fire(StructuralChecks.TriggerScopeDisjoint, "the rule's offices miss those of the second trigger of a list", InDeadline("/scope"), Many(Set(Ct, "/actionTypes/5/scope/offices", "[\"EP\"]"), Set(Dl, "/match/trigger", "[\"" + ReleaseFixture.Trigger + "\", \"US.PAT.MAINT_FEE.PAID\"]"))),
        Quiet(StructuralChecks.TriggerScopeDisjoint, "the offices overlap in one office", Set(Dl, "/scope/offices", "[\"EP\", \"US\"]")),
        Quiet(StructuralChecks.TriggerScopeDisjoint, "the trigger Action type applies to every office (ANY)", Many(Set(Ct, "/actionTypes/0/scope/offices", "[\"ANY\"]"), Set(Dl, "/scope/offices", "[\"EP\"]"))),

        // ── SA106 TriggerScopeNarrowerIpTypes (review R4c-6) ─────────────────────────────────────────────────────────────
        Fire(StructuralChecks.TriggerScopeNarrowerIpTypes, "the rule covers designs, its trigger Action type patents only", InDeadline("/scope/ipTypes/1"), Set(Dl, "/scope/ipTypes", "[\"PATENT\", \"DESIGN\"]")),
        Fire(StructuralChecks.TriggerScopeNarrowerIpTypes, "the uncovered IP type listed first", InDeadline("/scope/ipTypes/0"), Set(Dl, "/scope/ipTypes", "[\"UTILITY_MODEL\", \"PATENT\"]")),
        Quiet(StructuralChecks.TriggerScopeNarrowerIpTypes, "the trigger Action type covers every IP type of the rule", Many(Set(Ct, "/actionTypes/0/scope/ipTypes", "[\"PATENT\", \"DESIGN\"]"), Set(Dl, "/scope/ipTypes", "[\"PATENT\", \"DESIGN\"]"))),
        Quiet(StructuralChecks.TriggerScopeNarrowerIpTypes, "the rule is narrower than its trigger Action type", Set(Ct, "/actionTypes/0/scope/ipTypes", "[\"PATENT\", \"DESIGN\"]")),
        Quiet(StructuralChecks.TriggerScopeNarrowerIpTypes, "no IP type meets: SA101 alone, not SA106 as well", Set(Dl, "/scope/ipTypes", "[\"DESIGN\"]"), StructuralChecks.TriggerScopeDisjoint),

        // ── SA107 NextFeeLeavesOutNotPayable (task 405ad, rule 20) ───────────────────────────────────────────────────────
        Fire(StructuralChecks.NextFeeLeavesOutNotPayable, "a next-fee rule answers the paid Action alone", InCycle("/match/trigger"), Many(NotPayable(), Set(Cy, "/match/trigger", Paid))),
        Quiet(StructuralChecks.NextFeeLeavesOutNotPayable, "a next-fee rule answers both Actions", Many(NotPayable(), Set(Cy, "/match/trigger", PaidOrNotPayable))),
        Quiet(StructuralChecks.NextFeeLeavesOutNotPayable, "the Task type has no notPayableAction", Set(Cy, "/match/trigger", Paid)),
        Quiet(StructuralChecks.NextFeeLeavesOutNotPayable, "the first-fee rule of a Task type that has one", NotPayable()),
        Quiet(StructuralChecks.NextFeeLeavesOutNotPayable, "a rule of another type on the paid Action", Many(NotPayable(), Set(Dl, "/match/trigger", Paid))),

        // ── SA102 UnsatisfiableTests ─────────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.UnsatisfiableTests, "a range whose minimum is above its maximum", InDeadline("/match/tests/2"), Tests("{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"min\": 10, \"max\": 5 }")),
        Fire(StructuralChecks.UnsatisfiableTests, "a value required by in and excluded by notIn", InDeadline("/match/tests/0"), Tests("{ \"attr\": \"asset.status.lifecycle\", \"test\": \"notIn\", \"values\": [\"PENDING\"], \"matchesNull\": false }")),
        Fire(StructuralChecks.UnsatisfiableTests, "two different booleans on one fact", InDeadline("/match/tests/2"), Tests("{ \"attr\": \"derived.flag\", \"test\": \"bool\", \"value\": true }", "{ \"attr\": \"derived.flag\", \"test\": \"bool\", \"value\": false }")),
        Fire(StructuralChecks.UnsatisfiableTests, "null required and a listed value required", InDeadline("/match/tests/0"), Tests("{ \"attr\": \"asset.status.lifecycle\", \"test\": \"isNull\", \"value\": true }")),
        Fire(StructuralChecks.UnsatisfiableTests, "exclusive integer bounds with no whole number between", InDeadline("/match/tests/2"), Tests("{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"min\": 5, \"minInclusive\": false }", "{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"max\": 6, \"maxInclusive\": false }")),
        Fire(StructuralChecks.UnsatisfiableTests, "every integer of the range excluded by notIn", InDeadline("/match/tests/2"), Tests("{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"min\": 1, \"max\": 2 }", "{ \"attr\": \"asset.claimCount\", \"test\": \"notIn\", \"values\": [1, 2], \"matchesNull\": false }")),
        Fire(StructuralChecks.UnsatisfiableTests, "a date bound and an integer bound on one fact", InDeadline("/match/tests/2"), Tests("{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"min\": \"2020-01-01\" }", "{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"max\": 5 }")),
        Fire(StructuralChecks.UnsatisfiableTests, "a date range whose minimum is after its maximum", InDeadline("/match/tests/2"), Tests("{ \"attr\": \"asset.dates.filing\", \"test\": \"range\", \"min\": \"2020-02-01\", \"max\": \"2020-01-01\" }")),
        Quiet(StructuralChecks.UnsatisfiableTests, "a range of one whole number", Tests("{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"min\": 5, \"max\": 5, \"minInclusive\": true, \"maxInclusive\": true }")),
        Quiet(StructuralChecks.UnsatisfiableTests, "exclusive bounds with one whole number between", Tests("{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"min\": 5, \"minInclusive\": false }", "{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"max\": 7, \"maxInclusive\": false }")),
        Quiet(StructuralChecks.UnsatisfiableTests, "a null passes both notIn (matching null) and isNull", Tests("{ \"attr\": \"asset.parent.routeCode\", \"test\": \"isNull\", \"value\": true }")),
        Quiet(StructuralChecks.UnsatisfiableTests, "one integer left by the exclusions", Tests("{ \"attr\": \"asset.claimCount\", \"test\": \"range\", \"min\": 1, \"max\": 3 }", "{ \"attr\": \"asset.claimCount\", \"test\": \"notIn\", \"values\": [1, 3], \"matchesNull\": false }")),
        Quiet(StructuralChecks.UnsatisfiableTests, "a date range that is not empty", Tests("{ \"attr\": \"asset.dates.filing\", \"test\": \"range\", \"min\": \"2020-01-01\", \"max\": \"2020-12-31\" }")),

        // ── SA103 TriggerNeverRecorded ───────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.TriggerNeverRecorded, "the trigger is a completion Action type no Task type records", InDeadline("/match/trigger"), Many(OrphanAction(), Set(Dl, "/match/trigger", "\"" + Orphan + "\""))),
        Quiet(StructuralChecks.TriggerNeverRecorded, "the trigger is a completion Action type a Task type records", Set(Dl, "/match/trigger", "\"US.PAT.MAINT_FEE.PAID\"")),
        Quiet(StructuralChecks.TriggerNeverRecorded, "the trigger is a filing Action type", Many(f => f.AddAction("US.PAT.NEW.FILED", "filing"), Set(Dl, "/match/trigger", "\"US.PAT.NEW.FILED\""))),

        Fire(StructuralChecks.TriggerNeverRecorded, "the second trigger of a list is a completion Action type no Task type records", InDeadline("/match/trigger/1"), Many(OrphanAction(), Set(Dl, "/match/trigger", "[\"" + ReleaseFixture.Trigger + "\", \"" + Orphan + "\"]"))),
        Quiet(StructuralChecks.TriggerNeverRecorded, "both triggers of a list are recorded", Set(Dl, "/match/trigger", "[\"" + ReleaseFixture.Trigger + "\", \"US.PAT.MAINT_FEE.PAID\"]")),

        Quiet(StructuralChecks.TriggerNeverRecorded, "NotPayableAction_CountsAsRecorded: the trigger is the notPayableAction of a Task type", Many(NotPayable(), Set(Dl, "/match/trigger", "\"" + ReleaseFixture.NotPayableAction + "\""))),
        Fire(StructuralChecks.TriggerNeverRecorded, "ACodeNoTaskTypeRecords_IsStillReported: another Action than the notPayableAction", InDeadline("/match/trigger"), Many(NotPayable(), OrphanAction(), Set(Dl, "/match/trigger", "\"" + Orphan + "\""))),

        // ── SA104 ActivationNeverReached ─────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.ActivationNeverReached, "a member starts on an outcome its Task type cannot be closed with", InDeadline("/members/4/activation/outcome"), Set(Dl, "/members/4/activation", "{ \"on\": \"outcome\", \"member\": \"reportClient\", \"outcome\": \"Extended\" }")),
        Quiet(StructuralChecks.ActivationNeverReached, "the outcome is one the Task type lists", Set(Dl, "/members/4/activation", "{ \"on\": \"outcome\", \"member\": \"reportClient\", \"outcome\": \"Completed\" }")),
        Quiet(StructuralChecks.ActivationNeverReached, "a Task type that lists Extended", Set(Dl, "/members/4/activation", "{ \"on\": \"outcome\", \"member\": \"ssp\", \"outcome\": \"Extended\" }")),
        Quiet(StructuralChecks.ActivationNeverReached, "a member that starts on Missed is not judged", Set(Dl, "/members/4/activation", "{ \"on\": \"missed\", \"member\": \"reportClient\" }")),

        // ── SA105 DuplicateRuleVersion ───────────────────────────────────────────────────────────────────────────────────
        new(StructuralChecks.DuplicateRuleVersion, true, "the same rule key and version in a second file", new Place("copy/watch.json", WatchKey, "/version"), [], () => Run(f => f.AddRule("copy/watch.json", f.Watch.DeepClone().AsObject()))),
        new(StructuralChecks.DuplicateRuleVersion, false, "the same rule key at another version", default, [], () => Run(f => f.AddRule("copy/watch.json", CloneAtVersion(f.Watch, 2)))),

        // ── SA111 UnknownActionCode ──────────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.UnknownActionCode, "the trigger", InDeadline("/match/trigger"), Set(Dl, "/match/trigger", "\"US.PAT.NOPE\"")),
        Fire(StructuralChecks.UnknownActionCode, "the second trigger of a list", InDeadline("/match/trigger/1"), Set(Dl, "/match/trigger", "[\"" + ReleaseFixture.Trigger + "\", \"US.PAT.NOPE\"]")),
        Fire(StructuralChecks.UnknownActionCode, "a closing Action of a closure group", InDeadline("/closureGroups/0/closingActions/0/actionTypeCode"), Set(Dl, "/closureGroups/0/closingActions/0/actionTypeCode", "\"US.PAT.NOPE\"")),
        Fire(StructuralChecks.UnknownActionCode, "a block-closing Action", InDeadline("/blockClosingActions/0/actionTypeCode"), Set(Dl, "/blockClosingActions/0/actionTypeCode", "\"US.PAT.NOPE\""), StructuralChecks.UnusedActionType),
        Fire(StructuralChecks.UnknownActionCode, "the Action that activates a member", InDeadline("/members/4/activation/actionTypeCode"), Set(Dl, "/members/4/activation", "{ \"on\": \"action\", \"actionTypeCode\": \"US.PAT.NOPE\" }")),
        Fire(StructuralChecks.UnknownActionCode, "the lapse Action of a watch", InWatch("/watch/lapseAction"), Set(Wt, "/watch/lapseAction", "\"SYS.NOPE.LAPSED\"")),
        Fire(StructuralChecks.UnknownActionCode, "an Action a CreateEvent outcome creates", InDerivation("/outcomes/2/actionTypeCode"), Add(Dv, "/outcomes", "{ \"type\": \"CreateEvent\", \"gate\": \"Auto\", \"eventKind\": \"SystemAction\", \"actionTypeCode\": \"SYS.NOPE.RAISED\" }")),
        Quiet(StructuralChecks.UnknownActionCode, "a CreateEvent of a system Action type the catalog defines", Add(Dv, "/outcomes", "{ \"type\": \"CreateEvent\", \"gate\": \"Auto\", \"eventKind\": \"SystemAction\", \"actionTypeCode\": \"SYS.HAGUE.REFUSAL_PERIOD.LAPSED\" }")),
        Quiet(StructuralChecks.UnknownActionCode, "an activating Action the catalog defines", Set(Dl, "/members/4/activation", "{ \"on\": \"action\", \"actionTypeCode\": \"US.PAT.EXTENSION.FILED\" }")),
        Quiet(StructuralChecks.UnknownActionCode, "a rule of an unknown domain is the validator's", Many(Set(Wt, "/domain", "\"Todo\""), Set(Wt, "/match/trigger", "\"NOPE.TRIGGER\"")), StructuralChecks.UnusedActionType, StructuralChecks.UnusedTaskType),

        // ── SA112 UnknownTaskCode ────────────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.UnknownTaskCode, "the Task type of a member", InDeadline("/members/1/taskType"), Set(Dl, "/members/1/taskType", "\"PAT.NOPE\"")),
        Fire(StructuralChecks.UnknownTaskCode, "the Task type of a watch", InWatch("/watch/taskType"), Set(Wt, "/watch/taskType", "\"DES.NOPE\""), StructuralChecks.UnusedTaskType),
        Fire(StructuralChecks.UnknownTaskCode, "the due Task type of a cycle", InCycle("/cycle/dueTaskType"), Set(Cy, "/cycle/dueTaskType", "\"PAT.NOPE\""), StructuralChecks.UnusedTaskType),
        Fire(StructuralChecks.UnknownTaskCode, "a Task type a CloseEvent closes", InDerivation("/outcomes/2/taskTypes/0"), Add(Dv, "/outcomes", "{ \"type\": \"CloseEvent\", \"gate\": \"Auto\", \"taskTypes\": [\"PAT.NOPE\"], \"closeOutcome\": \"Completed\" }")),
        Fire(StructuralChecks.UnknownTaskCode, "a Task type a SupersedeEvent supersedes", InDerivation("/outcomes/2/taskTypes/1"), Add(Dv, "/outcomes", "{ \"type\": \"SupersedeEvent\", \"gate\": \"Auto\", \"taskTypes\": [\"PAT.REPORT.CLIENT\", \"PAT.NOPE\"] }")),
        Quiet(StructuralChecks.UnknownTaskCode, "a CloseEvent of a Task type the catalog defines", Add(Dv, "/outcomes", "{ \"type\": \"CloseEvent\", \"gate\": \"Auto\", \"taskTypes\": [\"PAT.REPORT.CLIENT\"], \"closeOutcome\": \"Completed\" }")),

        // ── SA113 UnusedActionType ───────────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.UnusedActionType, "an Action type no rule, Task type or signal-map entry uses", InCatalog("/actionTypes/9/code"), f => f.AddAction("US.PAT.UNUSED")),
        Fire(StructuralChecks.UnusedActionType, "a completion Action type no Task type records", InCatalog("/actionTypes/9/code"), OrphanAction()),
        Fire(StructuralChecks.UnusedActionType, "ACodeNoTaskTypeRecords_IsStillReported: another completion Action type than the notPayableAction", InCatalog("/actionTypes/10/code"), Many(NotPayable(), OrphanAction())),
        Quiet(StructuralChecks.UnusedActionType, "NotPayableAction_CountsAsRecorded: the notPayableAction of a Task type", NotPayable()),
        Quiet(StructuralChecks.UnusedActionType, "an unused system Action type", f => f.AddAction("SYS.NOBODY.NAMES.THIS", "system")),
        Quiet(StructuralChecks.UnusedActionType, "an Action type only a signal-map entry maps to", f =>
        {
            f.AddAction("US.PAT.MAPPED.ONLY");
            f.AddSignalEntry("US-PAT-0002", "CTFR", "US.PAT.MAPPED.ONLY");
        }),
        Quiet(StructuralChecks.UnusedActionType, "a completion Action type a Task type records", Many(OrphanAction(), Add(Ct, "/taskTypes/2/completionOutcomes", RecordedBy(Orphan)))),

        // ── SA114 UnusedTaskType ─────────────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.UnusedTaskType, "a Task type no rule creates, closes or supersedes", InCatalog("/taskTypes/6/code"), f => f.AddTask("PAT.UNUSED")),
        Quiet(StructuralChecks.UnusedTaskType, "a Task type only a CloseEvent closes", Many(f => f.AddTask("PAT.CLOSED.ONLY"), Add(Dv, "/outcomes", "{ \"type\": \"CloseEvent\", \"gate\": \"Auto\", \"taskTypes\": [\"PAT.CLOSED.ONLY\"], \"closeOutcome\": \"Completed\" }"))),
        Quiet(StructuralChecks.UnusedTaskType, "a Task type only a SupersedeEvent supersedes", Many(f => f.AddTask("PAT.SUPERSEDED.ONLY"), Add(Dv, "/outcomes", "{ \"type\": \"SupersedeEvent\", \"gate\": \"Auto\", \"taskTypes\": [\"PAT.SUPERSEDED.ONLY\"] }"))),

        // ── SA115 SignalMapUnknownActionType ─────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.SignalMapUnknownActionType, "an entry maps to an Action type no catalog defines", InSignalMap("/entries/1/actionTypeCode"), f => f.AddSignalEntry("US-PAT-0002", "CTFR", "US.PAT.NOPE")),
        Quiet(StructuralChecks.SignalMapUnknownActionType, "an entry maps to an Action type the catalog defines", f => f.AddSignalEntry("US-PAT-0002", "CTFR", "US.PAT.GRANTED")),
        Quiet(StructuralChecks.SignalMapUnknownActionType, "no signal map is supplied", f => f.OmitSignalMap = true),

        // ── SA121 ClosureGroupBarCount ───────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.ClosureGroupBarCount, "a firstCompletes group with no terminal member", InDeadline("/closureGroups/0"), Del(Dl, "/members/3/terminal"), StructuralChecks.FinalDueMemberNotBar),
        Fire(StructuralChecks.ClosureGroupBarCount, "a firstCompletes group with two terminal members", InDeadline("/members/3/terminal"), Set(Dl, "/members/0/terminal", "true")),
        Fire(StructuralChecks.ClosureGroupBarCount, "an each group with two terminal members", InDeadline("/members/5/terminal"), Many(Set(Dl, "/members/4/terminal", "true"), Set(Dl, "/members/5/terminal", "true"))),
        Quiet(StructuralChecks.ClosureGroupBarCount, "an each group with one terminal member", Set(Dl, "/members/4/terminal", "true")),
        Quiet(StructuralChecks.ClosureGroupBarCount, "a firstCompletes group no member belongs to", Add(Dl, "/closureGroups", "{ \"code\": \"SPARE\", \"policy\": \"firstCompletes\", \"closeGate\": \"Auto\" }"), StructuralChecks.ClosureGroupEmpty),

        // ── SA122 FinalDueMemberNotBar ───────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.FinalDueMemberNotBar, "the final due member is not terminal", InDeadline("/members/0/finalDueMember"), Set(Dl, "/members/0/finalDueMember", "\"ext1\"")),
        Fire(StructuralChecks.FinalDueMemberNotBar, "the final due member is the bar of another group", InDeadline("/members/4/finalDueMember"), Set(Dl, "/members/4/finalDueMember", "\"bar\"")),
        Quiet(StructuralChecks.FinalDueMemberNotBar, "the final due member is the member itself and terminal", Set(Dl, "/members/3/finalDueMember", "\"bar\"")),
        Quiet(StructuralChecks.FinalDueMemberNotBar, "the final due member does not exist (the validator's)", Set(Dl, "/members/4/finalDueMember", "\"ghost\"")),

        // ── SA123 ChainedMemberAnchor ────────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.ChainedMemberAnchor, "a member anchors on a member that anchors on a member date", InDeadline("/members/5/formula/0/member"), Set(Dl, "/members/5/formula/0", "{ \"op\": \"anchor\", \"kind\": \"memberDate\", \"member\": \"internalTarget\", \"date\": \"due\", \"basis\": \"computed\" }")),
        Fire(StructuralChecks.ChainedMemberAnchor, "a bound step on a chained member", InDeadline("/members/5/formula/2/member"), Insert(Dl, "/members/5/formula", 2, "{ \"op\": \"earliestOf\", \"kind\": \"memberDate\", \"member\": \"internalTarget\", \"date\": \"due\", \"basis\": \"computed\", \"whenNull\": \"ignore\" }")),
        Quiet(StructuralChecks.ChainedMemberAnchor, "a member anchors on a member that anchors on the Action date", Set(Dl, "/members/5/formula/0", "{ \"op\": \"anchor\", \"kind\": \"memberDate\", \"member\": \"ssp\", \"date\": \"due\", \"basis\": \"computed\" }")),

        // ── SA124 MemberDependencyCycle ──────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.MemberDependencyCycle, "two members start on each other's outcome", InDeadline("/members/5/key"), Many(Set(Dl, "/members/5/activation", "{ \"on\": \"outcome\", \"member\": \"considerIds\", \"outcome\": \"Completed\" }"), Set(Dl, "/members/6/activation", "{ \"on\": \"outcome\", \"member\": \"reportClient\", \"outcome\": \"Completed\" }"))),
        Fire(StructuralChecks.MemberDependencyCycle, "a member starts on its own outcome", InDeadline("/members/5/key"), Set(Dl, "/members/5/activation", "{ \"on\": \"outcome\", \"member\": \"reportClient\", \"outcome\": \"Completed\" }")),
        Fire(StructuralChecks.MemberDependencyCycle, "two members anchor on each other's date", InDeadline("/members/0/key"), Set(Dl, "/members/0/formula/0", "{ \"op\": \"anchor\", \"kind\": \"memberDate\", \"member\": \"internalTarget\", \"date\": \"due\", \"basis\": \"computed\" }"), StructuralChecks.ChainedMemberAnchor),
        Quiet(StructuralChecks.MemberDependencyCycle, "one member starts on another's outcome, with no way back", Set(Dl, "/members/5/activation", "{ \"on\": \"outcome\", \"member\": \"considerIds\", \"outcome\": \"Completed\" }")),

        // ── SA125 ClosingActionIsTrigger ─────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.ClosingActionIsTrigger, "a block-closing Action is the trigger", InDeadline("/blockClosingActions/1/actionTypeCode"), Add(Dl, "/blockClosingActions", "{ \"actionTypeCode\": \"" + ReleaseFixture.Trigger + "\", \"closeOutcome\": \"NotApplicable\" }")),
        Fire(StructuralChecks.ClosingActionIsTrigger, "a block-closing Action is the second trigger of a list", InDeadline("/blockClosingActions/1/actionTypeCode"), Many(
            Set(Dl, "/match/trigger", "[\"" + ReleaseFixture.Trigger + "\", \"US.PAT.MAINT_FEE.PAID\"]"),
            Add(Dl, "/blockClosingActions", "{ \"actionTypeCode\": \"US.PAT.MAINT_FEE.PAID\", \"closeOutcome\": \"NotApplicable\" }"))),
        Fire(StructuralChecks.ClosingActionIsTrigger, "a closing Action of a group is the trigger", InDeadline("/closureGroups/0/closingActions/2/actionTypeCode"), Add(Dl, "/closureGroups/0/closingActions", "{ \"actionTypeCode\": \"" + ReleaseFixture.Trigger + "\", \"closeOutcome\": \"Completed\", \"target\": \"allOpen\" }")),
        Fire(StructuralChecks.ClosingActionIsTrigger, "a confirming Action of a watch is the trigger", InWatch("/watch/confirmingActions/1"), Add(Wt, "/watch/confirmingActions", "\"WO.DES.IR.PUBLISHED\"")),
        Quiet(StructuralChecks.ClosingActionIsTrigger, "a block-closing Action other than the trigger", Add(Dl, "/blockClosingActions", "{ \"actionTypeCode\": \"US.PAT.EXTENSION.FILED\", \"closeOutcome\": \"NotApplicable\" }")),

        // ── SA126 ClosureGroupEmpty ──────────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.ClosureGroupEmpty, "a closure group no member belongs to", InDeadline("/closureGroups/2"), Add(Dl, "/closureGroups", "{ \"code\": \"SPARE\", \"policy\": \"each\", \"closeGate\": \"Auto\" }")),
        Quiet(StructuralChecks.ClosureGroupEmpty, "a closure group with a member", Many(Add(Dl, "/closureGroups", "{ \"code\": \"SPARE\", \"policy\": \"each\", \"closeGate\": \"Auto\" }"), Set(Dl, "/members/6/closureGroup", "\"SPARE\""))),

        // ── SA127 ClosingActionNeverRecorded ─────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.ClosingActionNeverRecorded, "a block-closing completion Action nothing records", InDeadline("/blockClosingActions/1/actionTypeCode"), Many(OrphanAction(), Add(Dl, "/blockClosingActions", "{ \"actionTypeCode\": \"" + Orphan + "\", \"closeOutcome\": \"NotApplicable\" }"))),
        Fire(StructuralChecks.ClosingActionNeverRecorded, "a closing completion Action of a group nothing records", InDeadline("/closureGroups/0/closingActions/2/actionTypeCode"), Many(OrphanAction(), Add(Dl, "/closureGroups/0/closingActions", "{ \"actionTypeCode\": \"" + Orphan + "\", \"closeOutcome\": \"Completed\", \"target\": \"allOpen\" }"))),
        Fire(StructuralChecks.ClosingActionNeverRecorded, "a confirming completion Action of a watch nothing records", InWatch("/watch/confirmingActions/1"), Many(OrphanAction(), Add(Wt, "/watch/confirmingActions", "\"" + Orphan + "\""))),
        Quiet(StructuralChecks.ClosingActionNeverRecorded, "a block-closing completion Action a Task type records", Add(Dl, "/blockClosingActions", "{ \"actionTypeCode\": \"US.PAT.MAINT_FEE.PAID\", \"closeOutcome\": \"NotApplicable\" }")),
        Quiet(StructuralChecks.ClosingActionNeverRecorded, "NotPayableAction_CountsAsRecorded: a block-closing Action that is a Task type's notPayableAction", Many(NotPayable(), Add(Dl, "/blockClosingActions", "{ \"actionTypeCode\": \"" + ReleaseFixture.NotPayableAction + "\", \"closeOutcome\": \"NotApplicable\" }"))),
        Quiet(StructuralChecks.ClosingActionNeverRecorded, "a block-closing filing Action", Many(f => f.AddAction("US.PAT.NEW.FILED", "filing"), Add(Dl, "/blockClosingActions", "{ \"actionTypeCode\": \"US.PAT.NEW.FILED\", \"closeOutcome\": \"NotApplicable\" }"))),

        // ── SA128 NoClosurePath ──────────────────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.NoClosurePath, "a closedByAction group whose closing Actions and the block's are never recorded", InDeadline("/closureGroups/0/closingActions"), ClosedByActionWith(keepBlockClosing: false), StructuralChecks.ClosingActionNeverRecorded, StructuralChecks.UnusedActionType),
        Quiet(StructuralChecks.NoClosurePath, "the block has a block-closing Action that can happen", ClosedByActionWith(keepBlockClosing: true), StructuralChecks.ClosingActionNeverRecorded),
        Quiet(StructuralChecks.NoClosurePath, "a closing Action of the group can happen", Many(ClosedByActionWith(keepBlockClosing: false), Add(Dl, "/closureGroups/0/closingActions", "{ \"actionTypeCode\": \"US.PAT.OA.RESPONSE.FILED\", \"closeOutcome\": \"Completed\", \"target\": \"allOpen\" }")), StructuralChecks.ClosingActionNeverRecorded, StructuralChecks.UnusedActionType),
        Quiet(StructuralChecks.NoClosurePath, "a firstCompletes group is closed by its members, not judged", Many(OrphanAction(), Set(Dl, "/closureGroups/0/closingActions", "[{ \"actionTypeCode\": \"" + Orphan + "\", \"closeOutcome\": \"Completed\", \"target\": \"allOpen\" }]"), Del(Dl, "/blockClosingActions")), StructuralChecks.ClosingActionNeverRecorded, StructuralChecks.UnusedActionType),

        // ── SA131 AssetDateAnchorWithoutMilestone ────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.AssetDateAnchorWithoutMilestone, "a formula anchors on a date no milestone Action records", InDerivation("/outcomes/1/formula/0/fact"), Set(Dv, "/outcomes/1/formula/0/fact", "\"asset.dates.publication\"")),
        Fire(StructuralChecks.AssetDateAnchorWithoutMilestone, "a cycle bases on a date no milestone Action records", InCycle("/cycle/base/fact"), Set(Cy, "/cycle/base/fact", "\"asset.dates.registration\"")),
        Fire(StructuralChecks.AssetDateAnchorWithoutMilestone, "a cycle decides its first term by a date no milestone Action records", InCycle("/cycle/firstTermOnOrAfter"), Set(Cy, "/cycle/firstTermOnOrAfter", "\"asset.dates.registration\"")),
        Quiet(StructuralChecks.AssetDateAnchorWithoutMilestone, "a cycle decides its first term by a date a milestone Action records", Set(Cy, "/cycle/firstTermOnOrAfter", "\"asset.dates.grant\"")),
        Quiet(StructuralChecks.AssetDateAnchorWithoutMilestone, "a date a milestone Action records", Set(Dv, "/outcomes/1/formula/0/fact", "\"asset.dates.grant\"")),
        Quiet(StructuralChecks.AssetDateAnchorWithoutMilestone, "a date the settings say exists at creation", Many(Set(Dv, "/outcomes/1/formula/0/fact", "\"asset.dates.publication\""), WithSettings(["asset.dates.filing", "asset.dates.publication"]))),

        // ── SA132 NextFeeBaseIsActionDate (task 405ad, rule 20) ──────────────────────────────────────────────────────────
        Fire(StructuralChecks.NextFeeBaseIsActionDate, "a next-fee rule on the paid Action", InCycle("/cycle/base/kind"), Many(Set(Cy, "/match/trigger", Paid), Set(Cy, "/cycle/base", ActionDate))),
        Fire(StructuralChecks.NextFeeBaseIsActionDate, "a next-fee rule on both Actions", InCycle("/cycle/base/kind"), Many(NotPayable(), Set(Cy, "/match/trigger", PaidOrNotPayable), Set(Cy, "/cycle/base", ActionDate))),
        Fire(StructuralChecks.NextFeeBaseIsActionDate, "a rule on the Not payable Action alone", InCycle("/cycle/base/kind"), Many(NotPayable(), Set(Cy, "/match/trigger", "\"" + ReleaseFixture.NotPayableAction + "\""), Set(Cy, "/cycle/base", ActionDate))),
        Quiet(StructuralChecks.NextFeeBaseIsActionDate, "a next-fee rule on an asset date", Set(Cy, "/match/trigger", Paid)),
        Quiet(StructuralChecks.NextFeeBaseIsActionDate, "the first-fee rule on the date of its Action", Set(Cy, "/cycle/base", ActionDate)),

        // ── SA141..SA147 IP reference codes ──────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.UnknownStageCode, "a stage code an UpdateField writes", InDerivation("/outcomes/0/value"), Set(Dv, "/outcomes/0/value", "\"BOGUS\"")),
        Fire(StructuralChecks.UnknownStageCode, "a stage code a match test lists", InDeadline("/match/tests/2/values/1"), Tests("{ \"attr\": \"asset.status.stageCode\", \"test\": \"in\", \"values\": [\"PENDING\", \"BOGUS\"] }")),
        Fire(StructuralChecks.UnknownStageCode, "a stage code a cycle starts at", InCycle("/cycle/startStageCodes/0"), Set(Cy, "/cycle/startStageCodes/0", "\"BOGUS\"")),
        Quiet(StructuralChecks.UnknownStageCode, "stage codes in the catalog's reference list", Tests("{ \"attr\": \"asset.status.stageCode\", \"test\": \"in\", \"values\": [\"PENDING\", \"GRANTED\"] }")),
        Quiet(StructuralChecks.UnknownStageCode, "a stage code only the supplied reference list has", Many(Set(Dv, "/outcomes/0/value", "\"ZZZ\""), f => f.IpLists[IpReferenceKind.Stage] = ["ZZZ", "GRANTED"])),
        Quiet(StructuralChecks.UnknownStageCode, "no stage list anywhere, at load", Many(Del(Ct, "/referenceCodes"), Set(Dv, "/outcomes/0/value", "\"BOGUS\""))),

        Fire(StructuralChecks.UnknownClosedReasonCode, "a closed-reason code an UpdateField writes", InDerivation("/outcomes/2/value"), Add(Dv, "/outcomes", "{ \"type\": \"UpdateField\", \"gate\": \"Confirm\", \"field\": \"asset.status.closedReasonCode\", \"valueKind\": \"code\", \"value\": \"BOGUS\" }")),
        Fire(StructuralChecks.UnknownClosedReasonCode, "a closed-reason code a match test lists", InDeadline("/match/tests/2/values/0"), Tests("{ \"attr\": \"asset.status.closedReasonCode\", \"test\": \"in\", \"values\": [\"BOGUS\"] }")),
        Quiet(StructuralChecks.UnknownClosedReasonCode, "a closed-reason code in the catalog's list", Add(Dv, "/outcomes", "{ \"type\": \"UpdateField\", \"gate\": \"Confirm\", \"field\": \"asset.status.closedReasonCode\", \"valueKind\": \"code\", \"value\": \"ABANDONED\" }")),

        Fire(StructuralChecks.UnknownFilingTypeCode, "a filing-type code a match test lists", InDeadline("/match/tests/2/values/1"), Tests("{ \"attr\": \"asset.filingType.code\", \"test\": \"in\", \"values\": [\"US-PAT-NS\", \"BOGUS-FT\"] }")),
        Fire(StructuralChecks.UnknownFilingTypeCode, "a filing-type code a CreateRecord creates", InDerivation("/outcomes/2/filingTypeCode"), Add(Dv, "/outcomes", "{ \"type\": \"CreateRecord\", \"gate\": \"Confirm\", \"recordKind\": \"PATENT\", \"filingTypeCode\": \"BOGUS-FT\", \"relation\": \"CONTINUATION\" }")),
        Fire(StructuralChecks.UnknownFilingTypeCode, "a filing-type override of a CreateFamilyMembers", InDerivation("/outcomes/2/filingTypeOverrides/0/filingTypeCode"), Add(Dv, "/outcomes", FamilyMembers("US-PAT-NS", "BOGUS-FT"))),
        Quiet(StructuralChecks.UnknownFilingTypeCode, "filing-type codes the reference list has", Many(Tests("{ \"attr\": \"asset.filingType.code\", \"test\": \"in\", \"values\": [\"US-PAT-NS\"] }"), Add(Dv, "/outcomes", FamilyMembers("US-PAT-NS", "US-PAT-CON")))),

        Fire(StructuralChecks.UnknownRouteCode, "a route code a match test lists", InWatch("/match/tests/0/values/0"), Set(Wt, "/match/tests/0/values/0", "\"BOGUS_ROUTE\"")),
        Quiet(StructuralChecks.UnknownRouteCode, "a route code the reference list has", Set(Wt, "/match/tests/0/values/0", "\"NATIONAL\"")),

        Fire(StructuralChecks.UnknownFilingKindCode, "a filing-kind code a match test lists", InDeadline("/match/tests/2/values/0"), Tests("{ \"attr\": \"asset.filingType.filingKindCode\", \"test\": \"in\", \"values\": [\"BOGUS\"] }")),
        Quiet(StructuralChecks.UnknownFilingKindCode, "a filing-kind code the reference list has", Tests("{ \"attr\": \"asset.filingType.filingKindCode\", \"test\": \"in\", \"values\": [\"CONTINUATION\"] }")),

        Fire(StructuralChecks.UnknownSubtypeCode, "a subtype code a match test lists", InDerivation("/match/tests/0/values/0"), Set(Dv, "/match/tests/0/values/0", "\"BOGUS\"")),
        Quiet(StructuralChecks.UnknownSubtypeCode, "a subtype code the reference list has", Set(Dv, "/match/tests/0/values/0", "\"PROVISIONAL\"")),

        Fire(StructuralChecks.UnknownLinkTypeCode, "a link type a linkDate step reads", InDerivation("/outcomes/1/formula/2/linkTypeCode"), Insert(Dv, "/outcomes/1/formula", 2, LinkDateStep("BOGUS"))),
        Quiet(StructuralChecks.UnknownLinkTypeCode, "a link type the reference list has", Insert(Dv, "/outcomes/1/formula", 2, LinkDateStep("PRIORITY"))),

        // ── SA149 ReferenceDataUnavailable ───────────────────────────────────────────────────────────────────────────────
        Fire(StructuralChecks.ReferenceDataUnavailable, "at publish, no catalog", WholeRelease, f =>
        {
            f.Stage = RuleValidationStage.Publish;
            f.OmitCatalog = true;
        }),
        Fire(StructuralChecks.ReferenceDataUnavailable, "at publish, no code list of a kind the rules use", WholeRelease, f =>
        {
            f.Stage = RuleValidationStage.Publish;
            f.OmitIpLists = true;
        }),
        Quiet(StructuralChecks.ReferenceDataUnavailable, "at load, no code lists", f => f.OmitIpLists = true),
        Quiet(StructuralChecks.ReferenceDataUnavailable, "at load, no catalog", f => f.OmitCatalog = true),
        Quiet(StructuralChecks.ReferenceDataUnavailable, "at publish, every list and the catalog supplied", f => f.Stage = RuleValidationStage.Publish),
    ];

    /// <summary>Group RESPONSE closes on a completion Action nothing records, and (unless kept) the block has no block-closing Action either.</summary>
    private static Action<ReleaseFixture> ClosedByActionWith(bool keepBlockClosing) => f =>
    {
        OrphanAction()(f);
        JsonEdit.Set(f.Deadline, "/closureGroups/0/policy", J("\"closedByAction\""));
        JsonEdit.Remove(f.Deadline, "/closureGroups/0/inferred");
        JsonEdit.Set(f.Deadline, "/closureGroups/0/closingActions", J("[{ \"actionTypeCode\": \"" + Orphan + "\", \"closeOutcome\": \"Completed\", \"target\": \"allOpen\" }]"));
        if (!keepBlockClosing)
        {
            JsonEdit.Remove(f.Deadline, "/blockClosingActions");
        }
    };

    private static string FamilyMembers(string filingType, string overrideFilingType) =>
        "{ \"type\": \"CreateFamilyMembers\", \"gate\": \"Confirm\", \"purpose\": \"NATIONAL_PHASE\", \"memberSource\": \"action.chosenOffices\", \"memberKey\": \"office\", "
        + "\"filingTypeCode\": \"" + filingType + "\", \"filingTypeOverrides\": [{ \"office\": \"EP\", \"filingTypeCode\": \"" + overrideFilingType + "\" }], \"relation\": \"NATIONAL_PHASE_OF\" }";

    private static string LinkDateStep(string linkType) =>
        "{ \"op\": \"latestOf\", \"kind\": \"linkDate\", \"linkTypeCode\": \"" + linkType + "\", \"select\": \"earliest\", \"sign\": \"plus\", \"period\": \"P6M\", \"whenNull\": \"cannotEvaluate\" }";
}
