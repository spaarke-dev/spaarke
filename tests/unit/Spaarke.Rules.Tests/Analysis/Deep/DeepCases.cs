using System.Text.Json.Nodes;
using Spaarke.Rules.Analysis;
using Spaarke.Rules.Tests.Analysis.Structural;
using Spaarke.Rules.Tests.Validation;

namespace Spaarke.Rules.Tests.Analysis.Deep;

/// <summary>
/// One must-fire or must-not-fire case of one deep check. The run is both families (<see cref="StructuralChecks"/> and
/// <see cref="DeepChecks"/>) over the task 110 clean release with ONE edit, so a case also proves the edit breaks nothing else: a
/// must-fire case expects its check at <see cref="Where"/> (and <see cref="Value"/> when given) and no other check except
/// <see cref="Also"/>; a must-not-fire case expects its check absent, and every other check too except <see cref="Also"/>.
/// </summary>
internal sealed record DeepCase(string CheckId, bool Fires, string Name, Place Where, string? Value, string[] Also, Func<AnalysisReport> Run)
{
    internal string Id => CheckId + (Fires ? " fires: " : " quiet: ") + Name;
}

/// <summary>The case table: every deep check has at least one must-fire and one must-not-fire case here.</summary>
internal static class DeepCases
{
    internal const string DeadlineKey = StructuralCases.DeadlineKey;
    internal const string DerivationKey = StructuralCases.DerivationKey;
    internal const string WatchKey = StructuralCases.WatchKey;

    internal const string CopyFile = "US-PAT-OA-NONFINAL-COPY.json";
    internal const string CopyKey = "US-PAT-OA-NONFINAL-COPY";
    internal const string Version2File = "US-PAT-OA-NONFINAL.v2.json";
    internal const string LoopFile = "US-DES-LOOP.json";
    internal const string LoopKey = "US-DES-LOOP";
    internal const string LoopAction = "US.DES.LOOP.DONE";
    internal const string LoopTask = "DES.LOOP.TASK";

    private static readonly Func<ReleaseFixture, JsonObject> Dl = f => f.Deadline;
    private static readonly Func<ReleaseFixture, JsonObject> Dv = f => f.Derivation;
    private static readonly Func<ReleaseFixture, JsonObject> Wt = f => f.Watch;
    private static readonly Func<ReleaseFixture, JsonObject> Cy = f => f.Cycle;
    private static readonly Func<ReleaseFixture, JsonObject> Ct = f => f.Catalog;

    internal static IReadOnlyList<DeepCase> All { get; } = Build();

    internal static IReadOnlyDictionary<string, DeepCase> ById { get; } = All.ToDictionary(c => c.Id, StringComparer.Ordinal);

    internal static IEnumerable<object[]> FireRows() => All.Where(c => c.Fires).Select(c => new object[] { c.Id });

    internal static IEnumerable<object[]> QuietRows() => All.Where(c => !c.Fires).Select(c => new object[] { c.Id });

    /// <summary>Both families over the fixture, as one report.</summary>
    internal static AnalysisReport RunBoth(ReleaseFixture fixture)
    {
        var input = fixture.Build();
        return new AnalysisReport(StructuralChecks.Run(input, fixture.Settings).Findings.Concat(DeepChecks.Run(input, fixture.Settings).Findings));
    }

    private static Place InDeadline(string pointer) => new(ReleaseFixture.DeadlineFile, DeadlineKey, pointer);

    private static Place InCopy(string pointer) => new(CopyFile, CopyKey, pointer);

    private static Place InVersion2(string pointer) => new(Version2File, DeadlineKey, pointer);

    private static Place InDerivation(string pointer) => new(ReleaseFixture.DerivationFile, DerivationKey, pointer);

    private static Place InWatch(string pointer) => new(ReleaseFixture.WatchFile, WatchKey, pointer);

    private static Place InFile(string file, string key, string pointer) => new(file, key, pointer);

    private static DeepCase Fire(string id, string name, Place where, string? value, Action<ReleaseFixture> edit, params string[] also) =>
        new(id, true, name, where, value, also, () => Run(edit));

    private static DeepCase Quiet(string id, string name, Action<ReleaseFixture> edit, params string[] also) =>
        new(id, false, name, default, null, also, () => Run(edit));

    private static AnalysisReport Run(Action<ReleaseFixture> edit)
    {
        var fixture = new ReleaseFixture();
        edit(fixture);
        return RunBoth(fixture);
    }

    private static JsonNode J(string json) => JsonNode.Parse(json)!;

    private static Action<ReleaseFixture> Set(Func<ReleaseFixture, JsonObject> rule, string pointer, string json) => f => JsonEdit.Set(rule(f), pointer, J(json));

    private static Action<ReleaseFixture> Many(params Action<ReleaseFixture>[] edits) => f =>
    {
        foreach (var edit in edits)
        {
            edit(f);
        }
    };

    /// <summary>Adds a copy of a fixture rule under <paramref name="file"/>, with the edits (pointer, JSON) applied to the copy.</summary>
    private static Action<ReleaseFixture> AddCopy(Func<ReleaseFixture, JsonObject> rule, string file, params (string Pointer, string Json)[] edits) => f =>
    {
        var copy = rule(f).DeepClone().AsObject();
        foreach (var (pointer, json) in edits)
        {
            JsonEdit.Set(copy, pointer, J(json));
        }

        f.AddRule(file, copy);
    };

    /// <summary>A second rule key in the deadline's slot, with the same trigger, scope and tests unless edited.</summary>
    private static Action<ReleaseFixture> Rival(params (string Pointer, string Json)[] edits) =>
        AddCopy(Dl, CopyFile, [("/ruleKey", "\"" + CopyKey + "\""), .. edits]);

    /// <summary>A second version of the deadline rule.</summary>
    private static Action<ReleaseFixture> Version2(params (string Pointer, string Json)[] edits) =>
        AddCopy(Dl, Version2File, [("/version", "2"), .. edits]);

    internal const string CycleKey = "US-PAT-MAINTENANCE";
    internal const string CycleVersion2File = "US-PAT-MAINTENANCE.v2.json";

    private static Place InCycleVersion2(string pointer) => new(CycleVersion2File, CycleKey, pointer);

    internal const string CycleRivalKey = "US-PAT-MAINTENANCE-B";
    internal const string CycleRivalFile = "US-PAT-MAINTENANCE-B.json";

    private static Place InCycle(string pointer) => new(ReleaseFixture.CycleFile, CycleKey, pointer);

    private static Place InCycleRival(string pointer) => new(CycleRivalFile, CycleRivalKey, pointer);

    /// <summary>A second rule key in the CycleSchedule rule's slot (Unique), with the same trigger, scope, tests and cycle unless edited.</summary>
    private static Action<ReleaseFixture> CycleRival(params (string Pointer, string Json)[] edits) =>
        AddCopy(Cy, CycleRivalFile, [("/ruleKey", "\"" + CycleRivalKey + "\""), .. edits]);

    /// <summary>A second version of the CycleSchedule rule.</summary>
    private static Action<ReleaseFixture> CycleVersion2(params (string Pointer, string Json)[] edits) =>
        AddCopy(Cy, CycleVersion2File, [("/version", "2"), .. edits]);

    /// <summary>An UpdateField outcome writing the expiry as the filing date plus <paramref name="term"/> (the derivation's second outcome uses P20Y).</summary>
    private static string ExpiryWrite(string term) =>
        """{ "type": "UpdateField", "gate": "Confirm", "field": "asset.dates.expiry", "valueKind": "date", "formula": [ { "op": "anchor", "kind": "assetDate", "fact": "asset.dates.filing" }, { "op": "plus", "period": """
        + "\"" + term + "\"" + """ }, { "op": "roll", "mode": "none" } ] }""";

    /// <summary>The trigger Action type of the deadline applies to the EP office too, so a rule scoped to EP can fire on it.</summary>
    private static Action<ReleaseFixture> TriggerAlsoInEp => Set(Ct, "/actionTypes/0/scope/offices", "[\"US\",\"EP\"]");

    /// <summary>
    /// The completion-Action loop task 108 escalates (its brief: "if a completion Action can loop back to itself, add a fixture for 111"):
    /// a rule triggered by an Action creates a Task whose Task type, closed as Completed, records that same Action. Here a watch triggered
    /// by <see cref="LoopAction"/> creates <see cref="LoopTask"/>, which records <see cref="LoopAction"/>.
    /// </summary>
    internal static void AddCompletionLoop(ReleaseFixture f)
    {
        f.AddAction(LoopAction, "completion", ["US"], ["DESIGN"]);
        f.AddTask(LoopTask);
        JsonEdit.Set(f.Catalog, "/taskTypes/" + (f.Catalog["taskTypes"]!.AsArray().Count - 1) + "/completionOutcomes/0/completionAction", J("\"" + LoopAction + "\""));
        var loop = f.Watch.DeepClone().AsObject();
        JsonEdit.Set(loop, "/ruleKey", J("\"" + LoopKey + "\""));
        JsonEdit.Set(loop, "/slot", J("\"" + LoopKey + "\""));
        JsonEdit.Set(loop, "/match/trigger", J("\"" + LoopAction + "\""));
        JsonEdit.Set(loop, "/watch/taskType", J("\"" + LoopTask + "\""));
        f.AddRule(LoopFile, loop);
    }

    /// <summary>The CycleSchedule rule answers two Actions (task 405ad, rule 18): the grant, and the paid Action second in the list.</summary>
    private static Action<ReleaseFixture> CycleOnGrantAndPaid => Set(Cy, "/match/trigger", """["US.PAT.GRANTED", "US.PAT.MAINT_FEE.PAID"]""");

    /// <summary>The loop rule of <see cref="AddCompletionLoop"/>, whose trigger is a list with the Action its Task records second.</summary>
    private static void AddLoopThroughTheSecondTrigger(ReleaseFixture f)
    {
        AddCompletionLoop(f);
        JsonEdit.Set(f.Rules.Single(r => r.File == LoopFile).Rule, "/match/trigger", J("[\"WO.DES.IR.PUBLISHED\", \"" + LoopAction + "\"]"));
    }

    /// <summary>
    /// A loop through the notPayableAction of a Task type (task 405ad, rule 19): <see cref="LoopTask"/>, which a watch on <see cref="LoopAction"/>
    /// creates, records another Action when it is Completed and <see cref="LoopAction"/> when its fee is not payable.
    /// </summary>
    private static void AddLoopThroughNotPayable(ReleaseFixture f)
    {
        AddCompletionLoop(f);
        var task = f.Catalog["taskTypes"]!.AsArray().Single(t => t!["code"]!.GetValue<string>() == LoopTask)!;
        task["category"] = "maintenance";
        task["completionOutcomes"] = J("""[{ "outcome": "Completed", "completionAction": "US.PAT.OA.RESPONSE.FILED" }, { "outcome": "NotApplicable" }]""");
        task["notPayableAction"] = LoopAction;
    }

    private static List<DeepCase> Build() =>
    [
        // ── SA201 UniqueOverlap ──────────────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.UniqueOverlap, "a second rule key with the same trigger, scope and tests in the same Unique slot", InDeadline("/match"), CopyKey, Rival()),
        Fire(DeepChecks.UniqueOverlap, "the rival is reported too, naming the deadline", InCopy("/match"), DeadlineKey, Rival()),
        Fire(DeepChecks.UniqueOverlap, "integer ranges that share only their bound value", InDeadline("/match"), CopyKey, Many(
            f => f.AddTests("""{ "attr": "asset.claimCount", "test": "range", "min": 1, "minInclusive": true, "max": 20, "maxInclusive": true }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.claimCount", "test": "range", "min": 20, "minInclusive": true, "max": 30, "maxInclusive": true }""")))),
        Fire(DeepChecks.UniqueOverlap, "a notIn that matches null meets a rival that only asks for null", InDeadline("/match"), CopyKey,
            Rival(("/match/tests/1", """{ "attr": "asset.parent.routeCode", "test": "isNull", "value": true }"""))),
        Fire(DeepChecks.UniqueOverlap, "an office scope of ANY meets a US scope", InDeadline("/match"), CopyKey,
            Rival(("/scope/offices", "[\"ANY\"]"))),
        Quiet(DeepChecks.UniqueOverlap, "a rival scoped to a disjoint jurisdiction", Many(TriggerAlsoInEp, Rival(("/scope/offices", "[\"EP\"]")))),
        Quiet(DeepChecks.UniqueOverlap, "a rival whose test excludes the deadline's value", Rival(("/match/tests/0", """{ "attr": "asset.status.lifecycle", "test": "notIn", "values": ["PENDING"], "matchesNull": false }"""))),
        Quiet(DeepChecks.UniqueOverlap, "integer ranges that meet at a bound one side excludes", Many(
            f => f.AddTests("""{ "attr": "asset.claimCount", "test": "range", "min": 1, "minInclusive": true, "max": 20, "maxInclusive": true }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.claimCount", "test": "range", "min": 20, "minInclusive": false, "max": 30, "maxInclusive": true }""")))),
        Quiet(DeepChecks.UniqueOverlap, "a notIn that does not match null against a rival that only asks for null",
            Many(Set(Dl, "/match/tests/1/matchesNull", "false"), Rival(("/match/tests/1", """{ "attr": "asset.parent.routeCode", "test": "isNull", "value": true }""")))),
        Quiet(DeepChecks.UniqueOverlap, "effective windows that do not meet", Many(
            Set(Dl, "/effective", """{ "from": "2020-01-01", "to": "2022-12-31" }"""),
            Rival(("/effective", """{ "from": "2023-01-01" }""")))),
        Quiet(DeepChecks.UniqueOverlap, "the same tests under another trigger", Many(
            f => f.AddAction("US.PAT.OA.OTHER.MAILED"),
            Rival(("/match/trigger", "\"US.PAT.OA.OTHER.MAILED\"")))),
        Quiet(DeepChecks.UniqueOverlap, "a test on the Action type code that names another code", Rival(("/match/tests/1", """{ "attr": "action.typeCode", "test": "in", "values": ["US.PAT.OA.FINAL.MAILED"] }"""))),
        Quiet(DeepChecks.UniqueOverlap, "the same tests in another slot", Rival(("/slot", "\"US-PAT-OA-RESPONSE-B\""))),

        // R3b-8: a code-list fact (contract code[]) passes 'in' when ANY element is listed, so a right with ["PCT","MADRID"] hits both.
        Fire(DeepChecks.UniqueOverlap, "in-tests naming different codes of a code-list fact both pass on a list holding both", InDeadline("/match"), CopyKey, Many(
            f => f.AddTests("""{ "attr": "asset.office.treaties", "test": "in", "values": ["PCT"] }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.office.treaties", "test": "in", "values": ["MADRID"] }""")))),
        Fire(DeepChecks.UniqueOverlap, "an in and a notIn on a code-list fact meet on a list holding the in-code and another", InDeadline("/match"), CopyKey, Many(
            f => f.AddTests("""{ "attr": "asset.office.treaties", "test": "in", "values": ["PCT"] }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.office.treaties", "test": "notIn", "values": ["MADRID"], "matchesNull": false }""")))),
        Quiet(DeepChecks.UniqueOverlap, "an in and a notIn of the same code on a code-list fact are disjoint (a list holds the code or not)", Many(
            f => f.AddTests("""{ "attr": "asset.office.treaties", "test": "in", "values": ["PCT"] }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.office.treaties", "test": "notIn", "values": ["PCT"], "matchesNull": false }""")))),
        Quiet(DeepChecks.UniqueOverlap, "in-tests naming different codes of a scalar code fact stay disjoint", Many(
            f => f.AddTests("""{ "attr": "asset.markForm", "test": "in", "values": ["WORD"] }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.markForm", "test": "in", "values": ["FIGURATIVE"] }""")))),

        // ── SA209 OverlapAnalysisIncomplete ──────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.OverlapAnalysisIncomplete, "two rules name more codes of one code-list fact than the analysis enumerates", InDeadline("/match"), CopyKey, Many(
            f => f.AddTests("""{ "attr": "asset.office.treaties", "test": "in", "values": ["C00", "C01", "C02", "C03", "C04", "C05"] }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.office.treaties", "test": "in", "values": ["C06", "C07", "C08", "C09", "C10", "C11"] }"""))),
            DeepChecks.GapAnalysisIncomplete),
        Quiet(DeepChecks.OverlapAnalysisIncomplete, "a few codes of a code-list fact are decided exactly (here: an overlap)", Many(
            f => f.AddTests("""{ "attr": "asset.office.treaties", "test": "in", "values": ["C00", "C01", "C02", "C03", "C04"] }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.office.treaties", "test": "in", "values": ["C05", "C06", "C07", "C08", "C09"] }"""))),
            DeepChecks.UniqueOverlap),

        // R3b-13: two rule keys governed by cycleDate each read THEIR OWN cycle date, so with different cycle parameters the two dates are
        // different values of one right and a comparison of their windows decides nothing: undecided (SA209), never an overlap or a pass.
        Fire(DeepChecks.OverlapAnalysisIncomplete, "cycleDate rules of one slot with different periods and windows that do not meet", InCycle("/match"), CycleRivalKey, Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2019-12-31" }"""),
            CycleRival(("/effective", """{ "from": "2020-01-01" }"""), ("/cycle/period", "\"P5Y\""))),
            DeepChecks.GapAnalysisIncomplete),
        Fire(DeepChecks.OverlapAnalysisIncomplete, "the rival of the pair is reported too", InCycleRival("/match"), CycleKey, Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2019-12-31" }"""),
            CycleRival(("/effective", """{ "from": "2020-01-01" }"""), ("/cycle/period", "\"P5Y\""))),
            DeepChecks.GapAnalysisIncomplete),
        Fire(DeepChecks.OverlapAnalysisIncomplete, "cycleDate rules of one slot with different graces and windows that meet", InCycle("/match"), CycleRivalKey,
            CycleRival(("/cycle/grace", """{ "period": "P3M", "asTier": true }""")),
            DeepChecks.GapAnalysisIncomplete),
        Quiet(DeepChecks.UniqueOverlap, "cycleDate rules with different cycle parameters whose windows meet are undecided, not overlapping",
            CycleRival(("/cycle/grace", """{ "period": "P3M", "asTier": true }""")),
            DeepChecks.OverlapAnalysisIncomplete, DeepChecks.GapAnalysisIncomplete),
        Quiet(DeepChecks.OverlapAnalysisIncomplete, "cycleDate rules of one slot with the same cycle parameters and contiguous windows", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2019-12-31" }"""),
            CycleRival(("/effective", """{ "from": "2020-01-01" }""")))),
        Quiet(DeepChecks.OverlapAnalysisIncomplete, "cycleDate rules that differ only in what does not move the cycle date (gate, window opening)",
            CycleRival(("/cycle/gate", "\"Confirm\""), ("/cycle/windowOpenBefore", "\"P3M\"")),
            DeepChecks.UniqueOverlap),
        Quiet(DeepChecks.OverlapAnalysisIncomplete, "cycleDate rules with different cycle parameters that another fact separates",
            CycleRival(("/cycle/period", "\"P5Y\""), ("/match/tests/0", """{ "attr": "asset.filingType.subtypeCode", "test": "in", "values": ["PROVISIONAL"] }""")),
            DeepChecks.GapAnalysisIncomplete),
        Quiet(DeepChecks.OverlapAnalysisIncomplete, "versions of ONE cycleDate key with different periods are SA204's alone", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2025-12-31" }"""),
            CycleVersion2(("/effective", """{ "from": "2026-01-01" }"""), ("/cycle/period", "\"P5Y\""))),
            DeepChecks.VersionWindowsOverlap),

        // ── SA202 PriorityTie ────────────────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.PriorityTie, "two Priority rules of one slot at the same priority", InDeadline("/priority"), CopyKey, Many(
            Set(Dl, "/hitPolicy", "\"Priority\""), Set(Dl, "/priority", "5"),
            Rival(("/hitPolicy", "\"Priority\""), ("/priority", "5")))),
        Quiet(DeepChecks.PriorityTie, "two Priority rules of one slot at different priorities", Many(
            Set(Dl, "/hitPolicy", "\"Priority\""), Set(Dl, "/priority", "5"),
            Rival(("/hitPolicy", "\"Priority\""), ("/priority", "6")))),

        // ── A trigger that is a list (task 405ad, rule 18): each check runs under each trigger ───────────────────────────────
        Fire(DeepChecks.UniqueOverlap, "TwoRulesShareOneTrigger_Overlap: a rival on the second trigger of the list", InCycle("/match"), CycleRivalKey, Many(
            CycleOnGrantAndPaid,
            CycleRival(("/match/trigger", "\"US.PAT.MAINT_FEE.PAID\"")))),
        Fire(DeepChecks.UniqueOverlap, "TwoRulesShareOneTrigger_Overlap: the rival is reported too, naming the rule with the list", InCycleRival("/match"), CycleKey, Many(
            CycleOnGrantAndPaid,
            CycleRival(("/match/trigger", "\"US.PAT.MAINT_FEE.PAID\"")))),
        Fire(DeepChecks.UniqueOverlap, "TwoRulesShareOneTrigger_Overlap: two lists with one Action in common", InCycle("/match"), CycleRivalKey, Many(
            CycleOnGrantAndPaid,
            CycleRival(("/match/trigger", """["US.PAT.EXTENSION.FILED", "US.PAT.MAINT_FEE.PAID"]""")))),
        Quiet(DeepChecks.UniqueOverlap, "TwoRulesShareNone_DoNotOverlap: a rival on an Action the list does not name", Many(
            CycleOnGrantAndPaid,
            CycleRival(("/match/trigger", "\"US.PAT.EXTENSION.FILED\"")))),
        Fire(DeepChecks.CoverageGap, "GapUnderTheSecondTrigger_IsFound: only the second trigger is shared, and two combinations under it are open", InCycle("/slot"), null, Many(
            CycleOnGrantAndPaid,
            Set(Ct, "/actionTypes/5/scope/offices", "[\"US\",\"EP\"]"),
            CycleRival(("/match/trigger", "\"US.PAT.MAINT_FEE.PAID\""), ("/scope/offices", "[\"EP\"]"), ("/match/tests/0/values", "[\"PROVISIONAL\"]")))),
        Quiet(DeepChecks.CoverageGap, "NoGapUnderEither_IsQuiet: two rules cover the second trigger between them, and one rule alone answers the first", Many(
            CycleOnGrantAndPaid,
            Set(Ct, "/actionTypes/5/scope/offices", "[\"US\",\"EP\"]"),
            CycleRival(("/match/trigger", "\"US.PAT.MAINT_FEE.PAID\""), ("/scope/offices", "[\"EP\"]")))),
        Fire(DeepChecks.CompletionActionCycle, "LoopThroughTheSecondTrigger_IsFound: the Task's completion Action is the second trigger of the rule that created it", InFile(LoopFile, LoopKey, "/watch/taskType"), LoopAction, AddLoopThroughTheSecondTrigger),
        Quiet(DeepChecks.CompletionActionCycle, "LoopThroughACycleSchedule_IsStillQuiet: a renewal chain through a list of triggers", CycleOnGrantAndPaid),
        Fire(DeepChecks.CompletionActionCycle, "NotPayableAction_CountsAsRecorded: the notPayableAction of the Task is the trigger of the rule that created it", InFile(LoopFile, LoopKey, "/watch/taskType"), LoopAction, AddLoopThroughNotPayable),
        Quiet(DeepChecks.CompletionActionCycle, "a next-fee rule that answers the paid and the notPayableAction of its own due Task type", Many(
            f => f.AddNotPayable(),
            Set(Cy, "/match/trigger", "[\"US.PAT.MAINT_FEE.PAID\", \"" + ReleaseFixture.NotPayableAction + "\"]"))),
        Fire(DeepChecks.WatchLapseIsTrigger, "the watch lapses by recording the second trigger of its list", InWatch("/watch/lapseAction"), "SYS.HAGUE.REFUSAL_PERIOD.LAPSED",
            Set(Wt, "/match/trigger", """["WO.DES.IR.PUBLISHED", "SYS.HAGUE.REFUSAL_PERIOD.LAPSED"]""")),
        Fire(DeepChecks.FieldWriteConflict, "two Collect rules that share the second trigger of a list write different stage codes", InDerivation("/outcomes/0/field"), "asset.status.stageCode", Many(
            Set(Dv, "/match/trigger", """["US.PAT.GRANTED", "US.PAT.MAINT_FEE.PAID"]"""),
            AddCopy(Dv, "US-PAT-GRANT-FIELDS-ALT.json", ("/ruleKey", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/slot", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/outcomes/0/value", "\"PENDING\""), ("/match/trigger", "\"US.PAT.MAINT_FEE.PAID\"")))),
        Quiet(DeepChecks.FieldWriteConflict, "two Collect rules whose lists of triggers have no Action in common", Many(
            Set(Dv, "/match/trigger", """["US.PAT.GRANTED", "US.PAT.MAINT_FEE.PAID"]"""),
            AddCopy(Dv, "US-PAT-GRANT-FIELDS-ALT.json", ("/ruleKey", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/slot", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/outcomes/0/value", "\"PENDING\""), ("/match/trigger", """["US.PAT.EXTENSION.FILED", "US.PAT.ABANDONMENT.MAILED"]""")))),

        // ── SA203 SlotPolicyMismatch ─────────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.SlotPolicyMismatch, "a Collect rule in the deadline's Unique slot", InCopy("/hitPolicy"), "US-PAT-OA-RESPONSE", Rival(("/hitPolicy", "\"Collect\""))),
        Fire(DeepChecks.SlotPolicyMismatch, "the Unique rule of the slot is reported too", InDeadline("/hitPolicy"), "US-PAT-OA-RESPONSE", Rival(("/hitPolicy", "\"Collect\""))),
        Quiet(DeepChecks.SlotPolicyMismatch, "a Collect rule in a slot of its own", Rival(("/hitPolicy", "\"Collect\""), ("/slot", "\"US-PAT-OA-RESPONSE-B\""))),

        // ── SA204 VersionWindowsOverlap ──────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.VersionWindowsOverlap, "version 2 starts while the open-ended version 1 is in force", InVersion2("/effective"), "1",
            Version2(("/effective", """{ "from": "2024-01-01" }"""))),
        Fire(DeepChecks.VersionWindowsOverlap, "windows that share one day", InVersion2("/effective"), "1", Many(
            Set(Dl, "/effective", """{ "from": "2020-01-01", "to": "2024-12-31" }"""),
            Version2(("/effective", """{ "from": "2024-12-31" }""")))),
        Quiet(DeepChecks.VersionWindowsOverlap, "version 2 starts the day after version 1 ends", Many(
            Set(Dl, "/effective", """{ "from": "2020-01-01", "to": "2024-12-31" }"""),
            Version2(("/effective", """{ "from": "2025-01-01" }""")))),

        // R3b-3: each version of a cycleDate rule is chosen on its OWN cycle date, so versions whose dates are computed differently can
        // leave a day on which neither is in force on its own date (v1 to 2025-12-31 with no grace, v2 from 2026-01-01 with grace P6M).
        Fire(DeepChecks.VersionWindowsOverlap, "cycle versions with contiguous windows but a different grace", InCycleVersion2("/cycle/grace"), "1", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2025-12-31" }"""),
            f => JsonEdit.Remove(f.Cycle, "/cycle/grace"),
            CycleVersion2(("/effective", """{ "from": "2026-01-01" }"""), ("/cycle/grace", """{ "period": "P6M", "asTier": true }""")))),
        Fire(DeepChecks.VersionWindowsOverlap, "cycle versions with contiguous windows but a different recurrence", InCycleVersion2("/cycle/period"), "1", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2025-12-31" }"""),
            CycleVersion2(("/effective", """{ "from": "2026-01-01" }"""), ("/cycle/period", "\"P5Y\"")))),
        Fire(DeepChecks.VersionWindowsOverlap, "cycle versions with contiguous windows but a different base date", InCycleVersion2("/cycle/base"), "1", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2025-12-31" }"""),
            CycleVersion2(("/effective", """{ "from": "2026-01-01" }"""), ("/cycle/base", """{ "kind": "assetDate", "fact": "asset.dates.filing" }""")))),
        Fire(DeepChecks.VersionWindowsOverlap, "cycle versions with contiguous windows but other terms in the payment after the grant", InCycleVersion2("/cycle/accumulatedAtGrant"), "1", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2025-12-31" }"""),
            Set(Cy, "/cycle/accumulatedAtGrant", """{ "mode": "toGrantDate", "dueOffset": "P3M" }"""),
            CycleVersion2(("/effective", """{ "from": "2026-01-01" }"""), ("/cycle/accumulatedAtGrant", """{ "mode": "toGrantDate", "dueOffset": "P3M", "through": "dueDay" }""")))),
        Fire(DeepChecks.VersionWindowsOverlap, "cycle versions with contiguous windows but a payment after the grant that ends with the month in one", InCycleVersion2("/cycle/accumulatedAtGrant"), "1", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2025-12-31" }"""),
            Set(Cy, "/cycle/accumulatedAtGrant", """{ "mode": "toGrantDate", "dueOffset": "P3M" }"""),
            CycleVersion2(("/effective", """{ "from": "2026-01-01" }"""), ("/cycle/accumulatedAtGrant", """{ "mode": "toGrantDate", "dueOffset": "P3M", "endOfMonth": true }""")))),
        Quiet(DeepChecks.VersionWindowsOverlap, "cycle versions with contiguous windows and the same cycle-date parameters", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2025-12-31" }"""),
            CycleVersion2(("/effective", """{ "from": "2026-01-01" }""")))),
        Quiet(DeepChecks.VersionWindowsOverlap, "cycle versions that differ only in what does not move the cycle date (grace as a tier, the gate)", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2025-12-31" }"""),
            CycleVersion2(("/effective", """{ "from": "2026-01-01" }"""), ("/cycle/grace/asTier", "false"), ("/cycle/gate", "\"Confirm\"")))),

        // ── SA205 VersionGoverningDateMismatch ───────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.VersionGoverningDateMismatch, "version 2 is selected by the filing date, version 1 by the Action's base date", InVersion2("/governingDate"), "assetDate:asset.dates.filing", Many(
            Set(Dl, "/effective", """{ "from": "2020-01-01", "to": "2024-12-31" }"""),
            Version2(("/effective", """{ "from": "2025-01-01" }"""), ("/governingDate", """{ "kind": "assetDate", "fact": "asset.dates.filing" }""")))),
        Quiet(DeepChecks.VersionGoverningDateMismatch, "both versions are selected by the Action's base date", Many(
            Set(Dl, "/effective", """{ "from": "2020-01-01", "to": "2024-12-31" }"""),
            Version2(("/effective", """{ "from": "2025-01-01" }""")))),

        // ── SA211 CoverageGap ────────────────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.CoverageGap, "US pending and EP granted leave US granted and EP pending open", InDeadline("/slot"), "asset.office.st3Code=EP; asset.status.lifecycle=PENDING", Many(
            TriggerAlsoInEp,
            Rival(("/scope/offices", "[\"EP\"]"), ("/match/tests/0", """{ "attr": "asset.status.lifecycle", "test": "in", "values": ["GRANTED"] }""")))),
        Fire(DeepChecks.CoverageGap, "integer ranges with a hole between them", InDeadline("/slot"), "asset.claimCount=11", Many(
            f => f.AddTests("""{ "attr": "asset.claimCount", "test": "range", "min": 1, "minInclusive": true, "max": 10, "maxInclusive": true }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.claimCount", "test": "range", "min": 20, "minInclusive": true, "max": 30, "maxInclusive": true }""")))),
        Fire(DeepChecks.CoverageGap, "rules of different keys whose effective windows leave a year between them", InDeadline("/slot"), "action.baseDate=2023-01-01", Many(
            Set(Dl, "/effective", """{ "from": "2020-01-01", "to": "2022-12-31" }"""),
            Rival(("/effective", """{ "from": "2024-01-01" }""")))),
        Quiet(DeepChecks.CoverageGap, "US and EP rules with the same tests cover every combination they handle", Many(TriggerAlsoInEp, Rival(("/scope/offices", "[\"EP\"]")))),
        Quiet(DeepChecks.CoverageGap, "integer ranges that meet without a hole", Many(
            f => f.AddTests("""{ "attr": "asset.claimCount", "test": "range", "min": 1, "minInclusive": true, "max": 10, "maxInclusive": true }"""),
            Rival(("/match/tests/2", """{ "attr": "asset.claimCount", "test": "range", "min": 10, "minInclusive": false, "max": 30, "maxInclusive": true }""")))),
        Quiet(DeepChecks.CoverageGap, "a value no rule handles is not a gap (PENDING and GRANTED handled, ABANDONED by none)",
            Rival(("/match/tests/0", """{ "attr": "asset.status.lifecycle", "test": "in", "values": ["GRANTED"] }"""))),
        Quiet(DeepChecks.CoverageGap, "rules of a Collect slot are not judged for gaps", Many(
            Set(Dl, "/hitPolicy", "\"Collect\""), TriggerAlsoInEp,
            Rival(("/hitPolicy", "\"Collect\""), ("/scope/offices", "[\"EP\"]"), ("/match/tests/0", """{ "attr": "asset.status.lifecycle", "test": "in", "values": ["GRANTED"] }""")))),

        // ── SA212 VersionWindowGap ───────────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.VersionWindowGap, "version 2 starts a year after version 1 ends", InVersion2("/effective/from"), "2023-01-01", Many(
            Set(Dl, "/effective", """{ "from": "2020-01-01", "to": "2022-12-31" }"""),
            Version2(("/effective", """{ "from": "2024-01-01" }""")))),
        Quiet(DeepChecks.VersionWindowGap, "version 2 starts the day after version 1 ends", Many(
            Set(Dl, "/effective", """{ "from": "2020-01-01", "to": "2022-12-31" }"""),
            Version2(("/effective", """{ "from": "2023-01-01" }""")))),
        Quiet(DeepChecks.VersionWindowGap, "the last version ending is retirement, not a gap", Many(
            Set(Dl, "/effective", """{ "from": "2020-01-01", "to": "2022-12-31" }"""),
            Version2(("/effective", """{ "from": "2023-01-01", "to": "2025-12-31" }""")))),

        // ── SA219 GapAnalysisIncomplete ──────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.GapAnalysisIncomplete, "a slot whose uncovered region splits past the bound", InFile(FragmentedSlot.FirstFile, FragmentedSlot.FirstKey, "/slot"), FragmentedSlot.Slot,
            FragmentedSlot.Add(FragmentedSlot.RuleCount)),
        Quiet(DeepChecks.GapAnalysisIncomplete, "the same shape with few rules finishes (and finds the gap)", FragmentedSlot.Add(3), DeepChecks.CoverageGap),

        Fire(DeepChecks.GapAnalysisIncomplete, "a slot of cycleDate rules with different cycle parameters is not proved free of gaps", InCycle("/slot"), CycleKey, Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2019-12-31" }"""),
            CycleRival(("/effective", """{ "from": "2020-01-01" }"""), ("/cycle/period", "\"P5Y\""))),
            DeepChecks.OverlapAnalysisIncomplete),
        Quiet(DeepChecks.GapAnalysisIncomplete, "a slot of cycleDate rules with the same cycle parameters and a year between the windows is judged (a gap)", Many(
            Set(Cy, "/effective", """{ "from": "2013-03-19", "to": "2018-12-31" }"""),
            CycleRival(("/effective", """{ "from": "2020-01-01" }"""))),
            DeepChecks.CoverageGap),

        // ── SA221 WatchLapseIsTrigger ────────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.WatchLapseIsTrigger, "the watch lapses by recording its own trigger", InWatch("/watch/lapseAction"), "WO.DES.IR.PUBLISHED",
            Set(Wt, "/watch/lapseAction", "\"WO.DES.IR.PUBLISHED\"")),
        Quiet(DeepChecks.WatchLapseIsTrigger, "the watch lapses by recording another system Action", f => { }),

        // ── SA222 AutomaticActionCycle ───────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.AutomaticActionCycle, "two watches lapse into each other's trigger", InWatch("/watch/lapseAction"), "SYS.HAGUE.REFUSAL_PERIOD.LAPSED",
            AddCopy(Wt, "US-DES-HAGUE-RELAPSE.json", ("/ruleKey", "\"US-DES-HAGUE-RELAPSE\""), ("/slot", "\"US-DES-HAGUE-RELAPSE\""), ("/match/trigger", "\"SYS.HAGUE.REFUSAL_PERIOD.LAPSED\""), ("/watch/lapseAction", "\"WO.DES.IR.PUBLISHED\""))),
        Fire(DeepChecks.AutomaticActionCycle, "the second watch of the circle is reported too", InFile("US-DES-HAGUE-RELAPSE.json", "US-DES-HAGUE-RELAPSE", "/watch/lapseAction"), "WO.DES.IR.PUBLISHED",
            AddCopy(Wt, "US-DES-HAGUE-RELAPSE.json", ("/ruleKey", "\"US-DES-HAGUE-RELAPSE\""), ("/slot", "\"US-DES-HAGUE-RELAPSE\""), ("/match/trigger", "\"SYS.HAGUE.REFUSAL_PERIOD.LAPSED\""), ("/watch/lapseAction", "\"WO.DES.IR.PUBLISHED\""))),
        Fire(DeepChecks.AutomaticActionCycle, "a rule records its own trigger with CreateEvent", InDerivation("/outcomes/2/actionTypeCode"), "US.PAT.GRANTED",
            f => JsonEdit.Append(f.Derivation, "/outcomes", J("""{ "type": "CreateEvent", "gate": "Auto", "eventKind": "SystemAction", "actionTypeCode": "US.PAT.GRANTED" }"""))),
        Quiet(DeepChecks.AutomaticActionCycle, "the second watch lapses into an Action nothing triggers on", Many(
            f => f.AddAction("SYS.TEST.RELAPSE.LAPSED", "system", ["ANY"], ["DESIGN"]),
            AddCopy(Wt, "US-DES-HAGUE-RELAPSE.json", ("/ruleKey", "\"US-DES-HAGUE-RELAPSE\""), ("/slot", "\"US-DES-HAGUE-RELAPSE\""), ("/match/trigger", "\"SYS.HAGUE.REFUSAL_PERIOD.LAPSED\""), ("/watch/lapseAction", "\"SYS.TEST.RELAPSE.LAPSED\"")))),
        Quiet(DeepChecks.AutomaticActionCycle, "a CreateEvent of an Action no rule triggers on", Many(
            f => f.AddAction("SYS.TEST.GRANT.RECORDED", "system"),
            f => JsonEdit.Append(f.Derivation, "/outcomes", J("""{ "type": "CreateEvent", "gate": "Auto", "eventKind": "SystemAction", "actionTypeCode": "SYS.TEST.GRANT.RECORDED" }""")))),

        // ── SA223 CompletionActionCycle ──────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.CompletionActionCycle, "a Task's completion Action triggers the rule that created it (the task 108 loop)", InFile(LoopFile, LoopKey, "/watch/taskType"), LoopAction, AddCompletionLoop),
        Fire(DeepChecks.CompletionActionCycle, "a two-rule chain: step 1's Task records step 2's trigger and back", InFile(ChainFile1, ChainKey1, "/watch/taskType"), "US.PAT.TEST.STEP1.DONE", AddTwoRuleChain),
        Fire(DeepChecks.CompletionActionCycle, "the other rule of the chain is reported too", InFile(ChainFile2, ChainKey2, "/watch/taskType"), "US.PAT.TEST.STEP2.DONE", AddTwoRuleChain),
        Quiet(DeepChecks.CompletionActionCycle, "the same loop through a CycleSchedule (a renewal chain advances a period)", Set(Cy, "/match/trigger", "\"US.PAT.MAINT_FEE.PAID\"")),
        Quiet(DeepChecks.CompletionActionCycle, "a Task whose completion Action triggers nothing", f => { }),

        // ── SA231 FieldWriteConflict ─────────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.FieldWriteConflict, "two Collect rules on one trigger write different stage codes", InDerivation("/outcomes/0/field"), "asset.status.stageCode",
            AddCopy(Dv, "US-PAT-GRANT-FIELDS-ALT.json", ("/ruleKey", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/slot", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/outcomes/0/value", "\"PENDING\""))),
        Fire(DeepChecks.FieldWriteConflict, "the other writer is reported too", InFile("US-PAT-GRANT-FIELDS-ALT.json", "US-PAT-GRANT-FIELDS-ALT", "/outcomes/0/field"), "asset.status.stageCode",
            AddCopy(Dv, "US-PAT-GRANT-FIELDS-ALT.json", ("/ruleKey", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/slot", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/outcomes/0/value", "\"PENDING\""))),
        Quiet(DeepChecks.FieldWriteConflict, "the same field written on a different trigger",
            AddCopy(Dv, "US-PAT-GRANT-FIELDS-ALT.json", ("/ruleKey", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/slot", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/outcomes/0/value", "\"PENDING\""), ("/match/trigger", "\"US.PAT.MAINT_FEE.PAID\""))),
        Quiet(DeepChecks.FieldWriteConflict, "the same field written with the same value and the same formula",
            AddCopy(Dv, "US-PAT-GRANT-FIELDS-ALT.json", ("/ruleKey", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/slot", "\"US-PAT-GRANT-FIELDS-ALT\""))),
        Quiet(DeepChecks.FieldWriteConflict, "two writers whose conditions are disjoint",
            AddCopy(Dv, "US-PAT-GRANT-FIELDS-ALT.json", ("/ruleKey", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/slot", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/outcomes/0/value", "\"PENDING\""),
                ("/match/tests/0", """{ "attr": "asset.filingType.subtypeCode", "test": "in", "values": ["PROVISIONAL"] }"""))),

        // R3b-5: two outcomes of ONE rule version writing one field with different values both apply.
        Fire(DeepChecks.FieldWriteConflict, "one version writes the expiry twice with different formulas", InDerivation("/outcomes/1/field"), "asset.dates.expiry",
            f => JsonEdit.Append(f.Derivation, "/outcomes", J(ExpiryWrite("P19Y")))),
        Fire(DeepChecks.FieldWriteConflict, "the second write of the same version is reported too", InDerivation("/outcomes/2/field"), "asset.dates.expiry",
            f => JsonEdit.Append(f.Derivation, "/outcomes", J(ExpiryWrite("P19Y")))),
        Quiet(DeepChecks.FieldWriteConflict, "one version writes the expiry twice with the same formula",
            f => JsonEdit.Append(f.Derivation, "/outcomes", J(ExpiryWrite("P20Y")))),
        Quiet(DeepChecks.FieldWriteConflict, "two versions of one rule key write different expiries (one version is in force on a date)", Many(
            Set(Dv, "/effective", """{ "from": "1995-06-08", "to": "2029-12-31" }"""),
            AddCopy(Dv, "US-PAT-GRANT-FIELDS.v2.json", ("/version", "2"), ("/effective", """{ "from": "2030-01-01" }"""), ("/outcomes/1", ExpiryWrite("P19Y"))))),
        Quiet(DeepChecks.FieldWriteConflict, "two writers in one Unique slot (the hit policy lets one apply; SA201 reports the overlap)", Many(
            Set(Dv, "/hitPolicy", "\"Unique\""),
            AddCopy(Dv, "US-PAT-GRANT-FIELDS-ALT.json", ("/ruleKey", "\"US-PAT-GRANT-FIELDS-ALT\""), ("/outcomes/0/value", "\"PENDING\""))),
            DeepChecks.UniqueOverlap),

        // ── SA241 UnclosableClosureGroup ─────────────────────────────────────────────────────────────────────────────────
        Fire(DeepChecks.UnclosableClosureGroup, "an EP asset's closedByAction group closes only on US Actions", InDeadline("/closureGroups/1/closingActions"), "WORK", Many(
            TriggerAlsoInEp, Set(Dl, "/scope/offices", "[\"US\",\"EP\"]"), ClosedByResponseFiled)),
        Quiet(DeepChecks.UnclosableClosureGroup, "the block-closing Action also applies at EP", Many(
            TriggerAlsoInEp, Set(Dl, "/scope/offices", "[\"US\",\"EP\"]"), ClosedByResponseFiled, Set(Ct, "/actionTypes/3/scope/offices", "[\"US\",\"EP\"]"))),
        Quiet(DeepChecks.UnclosableClosureGroup, "NotPayableAction_CountsAsRecorded: at EP the group closes on the notPayableAction of a Task type", Many(
            TriggerAlsoInEp, Set(Dl, "/scope/offices", "[\"US\",\"EP\"]"), ClosedByResponseFiled, f => f.AddNotPayable(["EP"]), AlsoClosedBy(ReleaseFixture.NotPayableAction))),
        Fire(DeepChecks.UnclosableClosureGroup, "ACodeNoTaskTypeRecords_IsStillReported: at EP only an Action that no Task type records", InDeadline("/closureGroups/1/closingActions"), "WORK", Many(
            TriggerAlsoInEp, Set(Dl, "/scope/offices", "[\"US\",\"EP\"]"), ClosedByResponseFiled, f => f.AddNotPayable(), f => f.AddAction("US.PAT.ORPHAN.DONE", "completion", ["EP"]), AlsoClosedBy("US.PAT.ORPHAN.DONE")),
            StructuralChecks.ClosingActionNeverRecorded),
        Quiet(DeepChecks.UnclosableClosureGroup, "a group whose Actions are never recorded is SA128's, not this check's", Many(
            f => f.AddAction("US.PAT.ORPHAN.DONE", "completion", ["EP"]),
            Set(Dl, "/closureGroups/1", """{ "code": "WORK", "policy": "closedByAction", "closeGate": "Confirm", "closingActions": [ { "actionTypeCode": "US.PAT.ORPHAN.DONE", "closeOutcome": "Completed", "target": "allOpen" } ] }"""),
            Set(Ct, "/actionTypes/3/kind", "\"completion\"")),
            StructuralChecks.NoClosurePath, StructuralChecks.ClosingActionNeverRecorded),
    ];

    internal const string ChainFile1 = "US-PAT-TEST-STEP1.json";
    internal const string ChainKey1 = "US-PAT-TEST-STEP1";
    internal const string ChainFile2 = "US-PAT-TEST-STEP2.json";
    internal const string ChainKey2 = "US-PAT-TEST-STEP2";

    /// <summary>
    /// Two rules whose Tasks lead to each other: step 1 (triggered by STEP2.DONE) creates a Task that records STEP1.DONE, and step 2
    /// (triggered by STEP1.DONE) creates a Task that records STEP2.DONE.
    /// </summary>
    private static void AddTwoRuleChain(ReleaseFixture f)
    {
        AddStep(f, ChainFile1, ChainKey1, "US.PAT.TEST.STEP2.DONE", "PAT.TEST.STEP1", "US.PAT.TEST.STEP1.DONE");
        AddStep(f, ChainFile2, ChainKey2, "US.PAT.TEST.STEP1.DONE", "PAT.TEST.STEP2", "US.PAT.TEST.STEP2.DONE");
    }

    private static void AddStep(ReleaseFixture f, string file, string key, string trigger, string task, string records)
    {
        f.AddAction(records, "completion");
        f.AddTask(task);
        JsonEdit.Set(f.Catalog, "/taskTypes/" + (f.Catalog["taskTypes"]!.AsArray().Count - 1) + "/completionOutcomes/0/completionAction", J("\"" + records + "\""));
        var rule = f.Watch.DeepClone().AsObject();
        JsonEdit.Set(rule, "/ruleKey", J("\"" + key + "\""));
        JsonEdit.Set(rule, "/slot", J("\"" + key + "\""));
        JsonEdit.Set(rule, "/scope", J("""{ "offices": ["US"], "ipTypes": ["PATENT"] }"""));
        JsonEdit.Set(rule, "/match/trigger", J("\"" + trigger + "\""));
        JsonEdit.Set(rule, "/match/tests", J("[]"));
        JsonEdit.Set(rule, "/watch/taskType", J("\"" + task + "\""));
        f.AddRule(file, rule);
    }

    /// <summary>The deadline's WORK group closed by the response being filed (a US-only Action).</summary>
    private static Action<ReleaseFixture> ClosedByResponseFiled => Set(Dl, "/closureGroups/1",
        """{ "code": "WORK", "policy": "closedByAction", "closeGate": "Confirm", "closingActions": [ { "actionTypeCode": "US.PAT.OA.RESPONSE.FILED", "closeOutcome": "Completed", "target": "allOpen" } ] }""");

    /// <summary>The deadline's WORK group also closes on Action <paramref name="code"/>.</summary>
    private static Action<ReleaseFixture> AlsoClosedBy(string code) => f =>
        JsonEdit.Append(f.Deadline, "/closureGroups/1/closingActions", J("{ \"actionTypeCode\": \"" + code + "\", \"closeOutcome\": \"Completed\", \"target\": \"allOpen\" }"));
}

/// <summary>
/// A Priority slot (distinct priorities, so no tie) whose rules each accept two of three codes on each of many facts: every rule cuts
/// through the boxes left uncovered by the ones before it, so with enough rules the uncovered region splits past the bound of
/// <see cref="DeepChecks"/> and the gap analysis says so instead of guessing.
/// </summary>
internal static class FragmentedSlot
{
    internal const string Slot = "US-PAT-FRAGMENTED";
    internal const int RuleCount = 40;
    internal const int Facts = 10;

    internal static string FirstFile => File(0);

    internal static string FirstKey => Key(0);

    internal static Action<ReleaseFixture> Add(int count) => f =>
    {
        for (var i = 0; i < count; i++)
        {
            var rule = f.Deadline.DeepClone().AsObject();
            JsonEdit.Set(rule, "/ruleKey", JsonNode.Parse("\"" + Key(i) + "\"")!);
            JsonEdit.Set(rule, "/slot", JsonNode.Parse("\"" + Slot + "\"")!);
            JsonEdit.Set(rule, "/hitPolicy", JsonNode.Parse("\"Priority\"")!);
            JsonEdit.Set(rule, "/priority", JsonNode.Parse((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))!);
            var tests = new JsonArray();
            for (var d = 0; d < Facts; d++)
            {
                // Rule i leaves out one of C0, C1, C2 on fact d, scattered by a fixed hash of (i, d). With 10 facts the uncovered region of
                // this sequence passes 4096 boxes at the 22nd rule (and stays far below it with 3 rules).
                var x = ((ulong)(i + 1) * 0x9E3779B97F4A7C15UL) ^ ((ulong)(d + 1) * 0xC2B2AE3D27D4EB4FUL);
                x ^= x >> 29;
                var excluded = (int)(x % 3);
                var values = new JsonArray(Enumerable.Range(0, 3).Where(c => c != excluded).Select(c => (JsonNode)JsonValue.Create("C" + c.ToString(System.Globalization.CultureInfo.InvariantCulture))!).ToArray());
                tests.Add(new JsonObject { ["attr"] = "derived.f" + d.ToString(System.Globalization.CultureInfo.InvariantCulture), ["test"] = "in", ["values"] = values });
            }

            JsonEdit.Set(rule, "/match/tests", tests);
            f.AddRule(File(i), rule);
        }
    };

    private static string Key(int i) => "US-PAT-FRAG-" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);

    private static string File(int i) => Key(i) + ".json";
}
