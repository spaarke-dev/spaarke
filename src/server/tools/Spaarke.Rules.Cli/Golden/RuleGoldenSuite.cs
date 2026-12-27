using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Cli.Golden;

/// <summary>
/// The per-rule golden suite (spec FR-12; task 205 defines the format, task 200 OQ-200-2): every file under
/// <c>golden/{JUR}/{AREA}/</c> (other than the date corpus and the fact fixtures) holds the cases of one rule, named
/// <c>{ruleKey}.json</c> beside the rule's own folder (<c>rules/{JUR}/{AREA}/{ruleKey}.json</c>). Each case is one Action evaluated
/// against the whole release (all rules, calendars, parameters and the catalog, as a host evaluates it) and states exactly what the
/// rule must plan: its Task intents (member, Task type, class, computed, due and final due dates), its closes, its renewals, and the
/// facts it reports missing. Intents of other rules are not this rule's cases and are ignored.
/// </summary>
/// <remarks>
/// <para>Format <c>rule-golden-v1</c>: <c>ruleKey</c>; optional file-level <c>asOf</c> (date), <c>calendarKnownAt</c> (instant)
/// and <c>facts</c>; <c>cases[]</c> with <c>key</c>, <c>title</c>, <c>source</c> (the authority the expected dates come from),
/// <c>action</c> (<c>typeCode</c>, <c>baseDate</c>), optional <c>facts</c> (merged over the file's), <c>omitFacts</c> (names made
/// missing), <c>links</c> (<c>linkTypeCode</c>, <c>date</c>), <c>openBlocks</c> (<c>blockId</c>, <c>ruleKey</c>,
/// <c>ruleVersion</c>, optional <c>baseDate</c>), <c>asOf</c>, <c>calendarKnownAt</c>, and <c>expect</c> (<c>tasks</c>,
/// optional <c>closes</c>, <c>renewals</c> and <c>missingFacts</c>; an absent list expects none; optional booleans <c>notStarted</c>
/// and <c>scopeOff</c>, absent meaning false; a task that is created already closed names its outcome in <c>closed</c>, and one of two alternatives its side in <c>alternative</c>). A RaiseRenewal (CycleSchedule rules) passes only when <c>renewals</c> lists it with the same fields (task 206,
/// D-206-2). An informational NotStarted diagnostic (a cycle start refused by its stage gate, review R4c-7) passes only when the case
/// sets <c>notStarted: true</c>, and such a case fails when the plan has none; an informational ScopeOff (task 405c) likewise with <c>scopeOff: true</c>. The
/// optional <c>reason</c> names any other kind of diagnostic that says why the rule plans nothing (task 405al): the plan must have it, and without it a kind that is
/// for review fails the case. The optional list <c>passedOver</c> holds the periods with no record that the rule names (<c>period</c>, and <c>lastPayable</c>, absent when that
/// day is not known). A fact value that is an ISO date is a date; other
/// strings are text; a list of strings is a code list; null is a read null fact.</para>
/// <para>Fails closed: a rule of the release with no case, a case file for a rule the release does not have or in another folder,
/// a case without a source, an unexpected or missing intent, a diagnostic of the rule other than the expected missing facts (and the
/// expected NotStarted, ScopeOff, reason or passed-over periods), an expected one the plan does not have, an
/// invalid or non-deterministic plan, and an explanation (of the rule, or of a plan with this rule's intents) that does not carry
/// <see cref="AssuranceText.NotVerified"/>.</para>
/// </remarks>
internal static class RuleGoldenSuite
{
    public const string Name = "golden-rules";

    /// <summary>The format version every case file declares.</summary>
    public const string FormatVersion = "rule-golden-v1";

    /// <summary>The folders under <c>golden/</c> that belong to the other suites.</summary>
    public static readonly string[] OtherSuites = ["date-edge-cases", "facts"];

    private static readonly LocalDatePattern Date = LocalDatePattern.Iso;

    public static GoldenSuiteResult Run(ContentTree tree)
    {
        var failures = new List<CliFinding>();
        var parsed = tree.Rules.Where(r => r.Document is not null).ToList();
        var compiled = parsed.Select(r => CompiledRule.Compile(r.Document!)).ToList();
        var lookup = ActionRuleLookup.Build(compiled);
        var files = CaseFiles(tree.Root);
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var caseCount = 0;

        foreach (var file in files)
        {
            var source = ContentTree.Relative(tree.Root, file);
            caseCount += RunFile(tree, parsed, compiled, lookup, file, source, covered, failures);
        }

        foreach (var rule in parsed.Where(r => !covered.Contains(r.Document!.RuleKey)).OrderBy(r => r.Source, StringComparer.Ordinal))
        {
            failures.Add(Failure(rule.Source, rule.Document!.RuleKey, "the rule has no golden case: every rule needs at least one (golden/{JUR}/{AREA}/" + rule.Document.RuleKey + ".json)."));
        }

        var ruleKeys = parsed.Select(r => r.Document!.RuleKey).Distinct(StringComparer.Ordinal).Count();
        var summary = new List<string>
        {
            $"Rule golden: {files.Count} file(s), {caseCount} case(s) for {covered.Count} of {ruleKeys} rule(s); {failures.Count} failed.",
        };
        return new GoldenSuiteResult(Name, summary, failures) { RulesEvaluated = caseCount == 0 ? new HashSet<string>(StringComparer.Ordinal) : covered };
    }

    /// <summary>The case files: every <c>*.json</c> under <c>golden/</c> outside the other suites' folders, ordinal order.</summary>
    internal static List<string> CaseFiles(string root)
    {
        var golden = Path.Combine(root, "golden");
        if (!Directory.Exists(golden))
        {
            return [];
        }

        return Directory.EnumerateDirectories(golden)
            .Where(directory => !OtherSuites.Contains(Path.GetFileName(directory), StringComparer.Ordinal))
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static int RunFile(ContentTree tree, List<RuleFile> parsed, List<CompiledRule> compiled, ActionRuleLookup lookup, string file, string source, HashSet<string> covered, List<CliFinding> failures)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new InvalidDataException("the file is not a JSON object");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            failures.Add(Failure(source, string.Empty, "the case file does not read: " + ex.Message));
            return 0;
        }

        try
        {
            if (Text(root, "schemaVersion") != FormatVersion)
            {
                throw new InvalidDataException("schemaVersion must be '" + FormatVersion + "'");
            }

            var ruleKey = Text(root, "ruleKey");
            if (!string.Equals(Path.GetFileNameWithoutExtension(file), ruleKey, StringComparison.Ordinal))
            {
                throw new InvalidDataException("the file name must be the rule key '" + ruleKey + "'");
            }

            var rule = parsed.FirstOrDefault(r => string.Equals(r.Document!.RuleKey, ruleKey, StringComparison.Ordinal));
            if (rule is null)
            {
                failures.Add(Failure(source, ruleKey, "the rule " + ruleKey + " is not in rules/: a case for a rule the release does not have proves nothing."));
                return 0;
            }

            var expectedFolder = "golden/" + Path.GetDirectoryName(rule.Source.Substring("rules/".Length))!.Replace('\\', '/');
            var actualFolder = Path.GetDirectoryName(source)!.Replace('\\', '/');
            if (!rule.Source.StartsWith("rules/", StringComparison.Ordinal) || !string.Equals(expectedFolder, actualFolder, StringComparison.Ordinal))
            {
                failures.Add(Failure(source, ruleKey, "the cases of " + rule.Source + " belong in " + expectedFolder + "/."));
                return 0;
            }

            var explanation = RuleExplainer.ExplainRule(rule.Document!, null);
            if (!explanation.Contains(AssuranceText.NotVerified, StringComparison.Ordinal))
            {
                failures.Add(Failure(source, ruleKey, "the explanation of the rule does not say '" + AssuranceText.NotVerified + "'."));
            }

            var cases = root["cases"] as JsonArray ?? throw new InvalidDataException("the file has no 'cases' array");
            if (cases.Count == 0)
            {
                throw new InvalidDataException("the file has no case");
            }

            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in cases)
            {
                var item = node as JsonObject ?? throw new InvalidDataException("a case is not an object");
                var key = Text(item, "key");
                if (!keys.Add(key))
                {
                    throw new InvalidDataException("the case key '" + key + "' repeats");
                }

                if (RunCase(tree, compiled, lookup, root, item, ruleKey) is { } problem)
                {
                    failures.Add(Failure(source, ruleKey, ruleKey + "/" + key + ": " + problem));
                }
            }

            covered.Add(ruleKey);
            return cases.Count;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or FormatException or UnparsableValueException or ArgumentException or ExplanationException)
        {
            failures.Add(Failure(source, string.Empty, "the case file does not read: " + ex.Message));
            return 0;
        }
    }

    /// <summary>Null when the case passes; else why not.</summary>
    private static string? RunCase(ContentTree tree, List<CompiledRule> compiled, ActionRuleLookup lookup, JsonObject file, JsonObject item, string ruleKey)
    {
        if (item["source"] is not JsonValue sourceNode || sourceNode.GetValueKind() != JsonValueKind.String || sourceNode.GetValue<string>().Trim().Length == 0)
        {
            return "the case cites no source (every case names the authority its expected dates come from).";
        }

        var action = item["action"] as JsonObject ?? throw new InvalidDataException("a case has no 'action'");
        var asOf = Date.Parse(Text(item, "asOf", file)).GetValueOrThrow();
        var knownAt = InstantPattern.General.Parse(Text(item, "calendarKnownAt", file)).GetValueOrThrow();
        var context = new EvaluationContext
        {
            Action = new EvaluationAction
            {
                ActionId = "golden:" + ruleKey + ":" + Text(item, "key"),
                TypeCode = Text(action, "typeCode"),
                BaseDate = Date.Parse(Text(action, "baseDate")).GetValueOrThrow(),
            },
            Facts = FactSnapshot.Create(Facts(file, item), Links(item)),
            Rules = compiled,
            Calendars = tree.Calendars,
            Parameters = tree.Parameters,
            Catalog = tree.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "cli-golden" },
            AsOf = asOf,
            CalendarKnownAt = knownAt,
            OpenBlocks = OpenBlocks(item),
        };

        OutcomePlan plan;
        try
        {
            plan = Evaluator.Evaluate(context);
            plan.Validate();
            if (!PlanJson.Canonical(plan).AsSpan().SequenceEqual(PlanJson.Canonical(Evaluator.Evaluate(context))))
            {
                return "two evaluations of the same inputs gave different plans.";
            }

            if (RuleSelectionCheck.Problem(plan, context, lookup) is { } selection)
            {
                return selection;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return "the evaluation threw " + ex.GetType().Name + ": " + ex.Message;
        }

        var expect = item["expect"] as JsonObject ?? throw new InvalidDataException("a case has no 'expect'");
        var problems = new List<string>();

        var expectedTasks = (expect["tasks"] as JsonArray ?? throw new InvalidDataException("'expect' has no 'tasks' array (use [] for none)"))
            .Select(t => ExpectedTask(t as JsonObject ?? throw new InvalidDataException("an expected task is not an object")))
            .Order(StringComparer.Ordinal)
            .ToList();
        var actualTasks = plan.Intents.OfType<CreateTaskIntent>()
            .Where(i => string.Equals(i.Rule.RuleKey, ruleKey, StringComparison.Ordinal))
            .Select(ActualTask)
            .Order(StringComparer.Ordinal)
            .ToList();
        Compare("tasks", expectedTasks, actualTasks, problems);

        var expectedCloses = (expect["closes"] as JsonArray ?? [])
            .Select(c => ExpectedClose(c as JsonObject ?? throw new InvalidDataException("an expected close is not an object")))
            .Order(StringComparer.Ordinal)
            .ToList();
        var actualCloses = plan.Intents.OfType<CloseTaskIntent>()
            .Where(i => string.Equals(i.Rule.RuleKey, ruleKey, StringComparison.Ordinal))
            .Select(ActualClose)
            .Order(StringComparer.Ordinal)
            .ToList();
        Compare("closes", expectedCloses, actualCloses, problems);

        // A RaiseRenewal passes only when the case lists it, field for field (D-206-2); no renewals listed means none expected.
        var expectedRenewals = (expect["renewals"] as JsonArray ?? [])
            .Select(r => ExpectedRenewal(r as JsonObject ?? throw new InvalidDataException("an expected renewal is not an object")))
            .Order(StringComparer.Ordinal)
            .ToList();
        var actualRenewals = plan.Intents.OfType<RaiseRenewalIntent>()
            .Where(i => string.Equals(i.Rule.RuleKey, ruleKey, StringComparison.Ordinal))
            .Select(ActualRenewal)
            .Order(StringComparer.Ordinal)
            .ToList();
        Compare("renewals", expectedRenewals, actualRenewals, problems);

        var others = plan.Intents.Where(i => i is not CreateTaskIntent and not CloseTaskIntent and not RaiseRenewalIntent && string.Equals(i.Rule.RuleKey, ruleKey, StringComparison.Ordinal)).ToList();
        if (others.Count > 0)
        {
            problems.Add("unexpected intents of kind " + string.Join(", ", others.Select(i => i.Kind.ToString()).Distinct(StringComparer.Ordinal)));
        }

        var expectedMissing = (expect["missingFacts"] as JsonArray ?? []).Select(n => n!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
        var diagnostics = plan.Diagnostics.Where(d => string.Equals(d.RuleKey, ruleKey, StringComparison.Ordinal)).ToList();
        var actualMissing = diagnostics.Where(d => d.Kind == PlanDiagnosticKind.MissingFact).SelectMany(d => d.MissingFacts).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        Compare("missingFacts", expectedMissing, actualMissing, problems);

        // An informational NotStarted (R4c-7) passes only when the case expects it; a case that expects it fails without one.
        var expectNotStarted = Flag(expect, "notStarted");
        if (expectNotStarted && !diagnostics.Any(d => d.Kind == PlanDiagnosticKind.NotStarted))
        {
            problems.Add("notStarted expected, but the plan has no NotStarted diagnostic of the rule");
        }

        // The same for an informational ScopeOff (task 405c).
        var expectScopeOff = Flag(expect, "scopeOff");
        if (expectScopeOff && !diagnostics.Any(d => d.Kind == PlanDiagnosticKind.ScopeOff))
        {
            problems.Add("scopeOff expected, but the plan has no ScopeOff diagnostic of the rule");
        }

        // The reason a case names, whatever its kind (task 405al).
        PlanDiagnosticKind? expectReason = expect["reason"] is null ? null
            : Enum.TryParse<PlanDiagnosticKind>(Text(expect, "reason"), ignoreCase: false, out var named) && string.Equals(named.ToString(), Text(expect, "reason"), StringComparison.Ordinal) ? named
            : throw new InvalidDataException("'reason' is not a kind of diagnostic");
        if (expectReason is { } reason && !diagnostics.Any(d => d.Kind == reason))
        {
            problems.Add("reason " + reason + " expected, but the plan has no such diagnostic of the rule"
                + (diagnostics.Count == 0 ? string.Empty : ", only " + string.Join(", ", diagnostics.Select(d => d.Kind.ToString()).Distinct(StringComparer.Ordinal))));
        }

        // The periods with no record that the rule names (task 405al).
        var expectedPassed = (expect["passedOver"] as JsonArray ?? [])
            .Select(p => p as JsonObject ?? throw new InvalidDataException("an expected passed-over period is not an object"))
            .Select(p => PassedOver(CycleMemberKeys.PeriodPrefix + Integer(p, "period"), Optional(p, "lastPayable")))
            .Order(StringComparer.Ordinal)
            .ToList();
        var passedOver = plan.PassedOver.Where(p => string.Equals(p.RuleKey, ruleKey, StringComparison.Ordinal)).ToDictionary(
            p => CycleMemberKeys.PeriodPrefix + p.Period.ToString(System.Globalization.CultureInfo.InvariantCulture), p => Format(p.LastPayableDay), StringComparer.Ordinal);
        var actualPassed = diagnostics.Where(d => d.Kind == PlanDiagnosticKind.RenewalPeriodPassedOver)
            .Select(d => PassedOver(d.MemberKey!, passedOver.GetValueOrDefault(d.MemberKey!, "-")))
            .Order(StringComparer.Ordinal)
            .ToList();
        Compare("passedOver", expectedPassed, actualPassed, problems);

        // The informational kinds of task 405k say why a renewal rule planned nothing. The case already states that nothing is planned (its
        // tasks and renewals are compared above), so they are not findings; any other kind the case does not expect is.
        foreach (var diagnostic in diagnostics.Where(d => d.Kind is not (PlanDiagnosticKind.MissingFact or PlanDiagnosticKind.Abandoned
                or PlanDiagnosticKind.SeriesComplete or PlanDiagnosticKind.OutsideRuleRange or PlanDiagnosticKind.RuleNotMatched or PlanDiagnosticKind.RenewalPeriodPassedOver)
            && d.Kind != expectReason
            && !(expectNotStarted && d.Kind == PlanDiagnosticKind.NotStarted) && !(expectScopeOff && d.Kind == PlanDiagnosticKind.ScopeOff)))
        {
            problems.Add("unexpected " + diagnostic.Kind + " diagnostic: " + diagnostic.Message);
        }

        if (actualTasks.Count + actualCloses.Count + actualRenewals.Count > 0)
        {
            var text = RuleExplainer.ExplainPlan(plan, reference => compiled.FirstOrDefault(c =>
                string.Equals(c.Document.RuleKey, reference.RuleKey, StringComparison.Ordinal) && c.Document.Version == reference.Version)?.Document.Assurance);
            if (!text.Contains(AssuranceText.NotVerified, StringComparison.Ordinal))
            {
                problems.Add("the plan explanation does not say '" + AssuranceText.NotVerified + "'");
            }
        }

        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    private static string PassedOver(string member, string lastPayable) => member + " payable until " + lastPayable;

    private static void Compare(string what, List<string> expected, List<string> actual, List<string> problems)
    {
        if (!expected.SequenceEqual(actual, StringComparer.Ordinal))
        {
            problems.Add(what + " [" + string.Join(" | ", actual) + "], expected [" + string.Join(" | ", expected) + "]");
        }
    }

    private static bool Flag(JsonObject expect, string name) => expect[name] switch
    {
        null => false,
        JsonValue flag when flag.GetValueKind() == JsonValueKind.True => true,
        JsonValue flag when flag.GetValueKind() == JsonValueKind.False => false,
        _ => throw new InvalidDataException("'" + name + "' is not a boolean"),
    };

    private static string ExpectedTask(JsonObject task) =>
        Task(Text(task, "member"), Text(task, "taskType"), Text(task, "class"), Optional(task, "computed"), Optional(task, "due"), Optional(task, "finalDue"), Optional(task, "closed"), Optional(task, "alternative"));

    private static string ActualTask(CreateTaskIntent intent) =>
        Task(intent.MemberKey, intent.TypeCode, intent.TaskClass?.ToString() ?? "-", Format(intent.ComputedDate), Format(intent.DueDate), Format(intent.FinalDueDate), intent.ClosedOutcome?.ToString() ?? "-",
            intent.Alternative?.ToString() ?? "-");

    private static string Task(string member, string taskType, string taskClass, string computed, string due, string finalDue, string closed, string alternative) =>
        member + " " + taskType + " " + taskClass + " computed " + computed + " due " + due + " final " + finalDue + (closed == "-" ? string.Empty : " closed " + closed)
        + (alternative == "-" ? string.Empty : " alternative " + alternative);

    /// <summary>
    /// An expected RaiseRenewal: required <c>member</c>, <c>period</c> (integer), <c>basisDate</c> and <c>due</c> (the rolled due date);
    /// optional <c>throughPeriod</c> (integer), <c>periodKind</c>, <c>basisDateKind</c>, <c>designItem</c>, <c>graceEnd</c>,
    /// <c>windowOpen</c> (the earliest payable date, read from the trace fact <c>cycle.windowOpen</c> until the intent carries it,
    /// O-114-3), <c>instructionDeadline</c>, <c>nextRenewal</c> and <c>paidOtherChannel</c> (boolean). An absent optional field means
    /// the plan must not carry it. <c>standingDecision</c> is optional too, and absent means <c>NONE</c>: a plan always carries it (task 405f).
    /// </summary>
    private static string ExpectedRenewal(JsonObject renewal) =>
        Renewal(
            Text(renewal, "member"),
            Integer(renewal, "period"),
            renewal["throughPeriod"] is null ? "-" : Integer(renewal, "throughPeriod"),
            Optional(renewal, "periodKind"),
            Optional(renewal, "designItem"),
            Text(renewal, "basisDate"),
            Optional(renewal, "basisDateKind"),
            Text(renewal, "due"),
            Optional(renewal, "graceEnd"),
            Optional(renewal, "windowOpen"),
            Optional(renewal, "instructionDeadline"),
            Optional(renewal, "nextRenewal"),
            renewal["paidOtherChannel"] switch
            {
                null => "-",
                JsonValue paid when paid.GetValueKind() == JsonValueKind.True => "paid-other-channel",
                JsonValue paid when paid.GetValueKind() == JsonValueKind.False => "-",
                _ => throw new InvalidDataException("'paidOtherChannel' is not a boolean"),
            },
            renewal["standingDecision"] is null ? RenewalStandingDecision.None : Text(renewal, "standingDecision"));

    private static string ActualRenewal(RaiseRenewalIntent intent) =>
        Renewal(
            intent.MemberKey,
            intent.PeriodNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
            intent.ThroughPeriodNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
            intent.PeriodKind is { } kind ? ContentEnumNames.ToSchemaName(kind) : "-",
            intent.DesignItem ?? "-",
            Format(intent.BasisDate),
            intent.BasisDateKind ?? "-",
            Format(intent.DueDate),
            Format(intent.GraceEnd),
            intent.Trace.Facts.FirstOrDefault(f => string.Equals(f.Name, "cycle.windowOpen", StringComparison.Ordinal))?.Value ?? "-",
            Format(intent.InstructionDeadline),
            Format(intent.NextRenewalDate),
            intent.PaidOtherChannel == true ? "paid-other-channel" : "-",
            intent.StandingDecision ?? "-");

    private static string Renewal(string member, string period, string through, string kind, string designItem, string basis, string basisKind, string due, string graceEnd, string windowOpen, string instruction, string nextRenewal, string paidOther, string standing) =>
        "renewal " + member + " period " + period + " through " + through + " " + kind + " design " + designItem + " basis " + basis + " " + basisKind
        + " due " + due + " grace " + graceEnd + " window " + windowOpen + " instruction " + instruction + " next " + nextRenewal + " " + paidOther + " standing " + standing;

    private static string Integer(JsonObject node, string name) =>
        node[name] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<int>(out var number)
            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : throw new InvalidDataException("'" + name + "' is missing or not an integer");

    private static string ExpectedClose(JsonObject close)
    {
        var types = (close["taskTypes"] as JsonArray ?? throw new InvalidDataException("an expected close has no 'taskTypes'")).Select(n => n!.GetValue<string>()).Order(StringComparer.Ordinal);
        return Close(string.Join("+", types), Text(close, "outcome"), Text(close, "gate"));
    }

    private static string ActualClose(CloseTaskIntent intent) =>
        Close(string.Join("+", intent.TaskTypes.Order(StringComparer.Ordinal)), intent.Disposition == CloseDisposition.Supersede ? "Supersede" : intent.Outcome?.ToString() ?? "-", intent.Gate.ToString());

    private static string Close(string taskTypes, string outcome, string gate) => "close " + taskTypes + " " + outcome + " gate " + gate;

    private static string Format(LocalDate? date) => date is { } value ? Date.Format(value) : "-";

    private static string Optional(JsonObject node, string name) =>
        node[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : "-";

    /// <summary>A string property of <paramref name="node"/>, else of <paramref name="fallback"/>.</summary>
    private static string Text(JsonObject node, string name, JsonObject? fallback = null)
    {
        if (node[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String)
        {
            return value.GetValue<string>();
        }

        if (fallback is not null)
        {
            return Text(fallback, name);
        }

        throw new InvalidDataException("'" + name + "' is missing or not a string");
    }

    /// <summary>The file's facts, the case's facts over them, less the case's <c>omitFacts</c>.</summary>
    private static List<KeyValuePair<string, FactValue>> Facts(JsonObject file, JsonObject item)
    {
        var merged = new SortedDictionary<string, FactValue>(StringComparer.Ordinal);
        foreach (var source in new[] { file["facts"], item["facts"] })
        {
            if (source is null)
            {
                continue;
            }

            foreach (var (name, value) in source as JsonObject ?? throw new InvalidDataException("'facts' is not an object"))
            {
                merged[name] = Fact(name, value);
            }
        }

        foreach (var name in (item["omitFacts"] as JsonArray ?? []).Select(n => n!.GetValue<string>()))
        {
            merged.Remove(name);
        }

        return merged.ToList();
    }

    private static FactValue Fact(string name, JsonNode? node) => node switch
    {
        null => FactValue.Null,
        JsonArray array when array.All(i => i is JsonValue v && v.GetValueKind() == JsonValueKind.String) => FactValue.OfCodes(array.Select(i => i!.GetValue<string>())),
        JsonValue value => value.GetValueKind() switch
        {
            JsonValueKind.String when Date.Parse(value.GetValue<string>()) is { Success: true } date => FactValue.OfDate(date.Value),
            JsonValueKind.String => FactValue.OfText(value.GetValue<string>()),
            JsonValueKind.Number => FactValue.OfInteger(value.GetValue<long>()),
            JsonValueKind.True => FactValue.OfBoolean(true),
            JsonValueKind.False => FactValue.OfBoolean(false),
            _ => FactValue.Null,
        },
        _ => throw new InvalidDataException("the fact '" + name + "' is not a scalar or a list of codes"),
    };

    private static List<LinkFact> Links(JsonObject item) =>
        (item["links"] as JsonArray ?? []).Select(n =>
        {
            var link = n as JsonObject ?? throw new InvalidDataException("a link is not an object");
            var date = link["date"] is JsonValue d && d.GetValueKind() == JsonValueKind.String ? Date.Parse(d.GetValue<string>()).GetValueOrThrow() : (LocalDate?)null;
            return new LinkFact(Text(link, "linkTypeCode"), date);
        }).ToList();

    private static List<OpenBlock> OpenBlocks(JsonObject item) =>
        (item["openBlocks"] as JsonArray ?? []).Select(n =>
        {
            var block = n as JsonObject ?? throw new InvalidDataException("an open block is not an object");
            return new OpenBlock
            {
                BlockId = Text(block, "blockId"),
                RuleKey = Text(block, "ruleKey"),
                RuleVersion = block["ruleVersion"]?.GetValue<int>() ?? throw new InvalidDataException("an open block has no ruleVersion"),
                BaseDate = block["baseDate"] is JsonValue d && d.GetValueKind() == JsonValueKind.String ? Date.Parse(d.GetValue<string>()).GetValueOrThrow() : null,
            };
        }).ToList();

    private static CliFinding Failure(string source, string ruleKey, string message) =>
        new(ContentSeverity.Error, "GOLDEN-RULES", source, string.Empty, message, ruleKey);
}
