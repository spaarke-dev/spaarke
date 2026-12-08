using System.Globalization;
using System.Text.Json;
using NodaTime;
using Offset = Spaarke.Rules.Migration.Normalise.Offset;
using NodaTime.Text;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Migration.Reports;

/// <summary>
/// Spike plan step 10 (task 005): the 2020-10-02 migration regression. Two parts.
/// <list type="number">
/// <item><description><b>Diff.</b> Steps 1 and 2 (normalise, classify) run on the complete 2020-10-02 snapshot and on today's tables. For the
/// rules present in both, the report counts the rules whose conditions, outcomes and offsets changed (review Q8.2: 448, 563, 280) and
/// checks that every rule whose generated record changed also has a changed source row (header logic column, notes, condition or
/// outcome): no generated change is unexplained.</description></item>
/// <item><description><b>Golden case-051.</b> Legacy rule 176: the offsets the normaliser derives from each snapshot are put into the case's
/// chain (anchor, plus, roll) and computed with the engine's date chain and the case's fixture calendar. Expected values come from the
/// case file, never from this code; the case also requires that rule 176 differs between the snapshots by the final-due offset alone.</description></item>
/// </list>
/// The regression passes when both parts pass: the three change counts within +/-5% of the expected counts (review Q8.2 unless
/// given), no unexplained generated change (explained by raw table rows, independent of the normaliser) and every case-051 check.
/// Both snapshots use today's lookup tables; the report states that limit. Ids, codes, counts and dates only.
/// </summary>
public sealed class RegressionReport
{
    /// <summary>Rules (in both) whose conditions, outcomes and offsets changed since the snapshot.</summary>
    public sealed record ChangeCounts(int Conditions, int Outcomes, int Offsets)
    {
        /// <summary>Review Q8.2.</summary>
        public static ChangeCounts Review { get; } = new(ReviewConditionsChanged, ReviewOutcomesChanged, ReviewOffsetsChanged);
    }

    public const string File = "regression-2020-10-02.json";
    public const string CaseFile = "case-051.json";

    /// <summary>The legacy rule case-051 is about (its source citation).</summary>
    public const long CaseRuleId = 176;

    /// <summary>Review Q8.2 (rules present in both, changed since 2020-10-02).</summary>
    public const int ReviewConditionsChanged = 448;
    public const int ReviewOutcomesChanged = 563;
    public const int ReviewOffsetsChanged = 280;

    /// <summary>The tolerance on the change counts, in percent of the expected count (the coverage tolerance, review Q10).</summary>
    public const double TolerancePercent = CoverageReport.TolerancePercent;

    /// <summary>What the report states it cannot see (written into the report).</summary>
    public const string SharedLookupLimit =
        "Both snapshots are normalised and classified with today's lookup tables (field, operator, value type, outcome type, subtype, matter type, country): a lookup row renamed or recoded since 2020-10-02 is not detected by this regression.";

    private readonly List<CaseCheck> _checks = [];
    private readonly List<string> _ruleDifferences = [];
    private readonly List<string> _messages = [];
    private readonly ChangeCounts _expected;
    private DiffCounts _diff = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []);

    private RegressionReport(ChangeCounts expected)
    {
        _expected = expected;
    }

    /// <summary>True when the change counts are within tolerance of the expected counts, the diff is fully explained and every case-051 check passes.</summary>
    public bool Passed => CountsWithin && _diff.Unexplained.Count == 0 && _checks.Count > 0 && _checks.All(c => c.Pass) && _ruleDifferences.SequenceEqual(ExpectedRuleDifferences);

    /// <summary>True when the condition, outcome and offset change counts are each within <see cref="TolerancePercent"/> of the expected counts.</summary>
    public bool CountsWithin =>
        Within(_expected.Conditions, _diff.ConditionsChanged) && Within(_expected.Outcomes, _diff.OutcomesChanged) && Within(_expected.Offsets, _diff.OffsetsChanged);

    /// <summary>Within tolerance: the absolute difference is at most <see cref="TolerancePercent"/> of the expected count (exact when it is 0).</summary>
    public static bool Within(int expected, int measured) => Math.Abs(measured - expected) <= expected * TolerancePercent / 100.0;

    public IReadOnlyList<string> Messages => _messages;

    /// <summary>What case-051 says differs in rule 176 between the snapshots: the final-due offset, nothing else.</summary>
    public static IReadOnlyList<string> ExpectedRuleDifferences { get; } = ["finalDueOffset"];

    /// <param name="current">Today's data (lookups come from here for both).</param>
    /// <param name="currentRules">Today's normalised rules.</param>
    /// <param name="snapshot">The 2020-10-02 data (<see cref="RuleTables.Snapshot20201002"/>).</param>
    /// <param name="goldenFolder">The golden date corpus folder (holds <see cref="CaseFile"/> and <c>calendars/</c>).</param>
    /// <param name="expected">The expected change counts; default review Q8.2 (<see cref="ChangeCounts.Review"/>).</param>
    /// <param name="normalise">The normaliser applied to the snapshot (default <see cref="RuleNormaliser.Normalise"/>); a seam for tests.</param>
    public static RegressionReport Create(
        LegacyDataSet current,
        IReadOnlyList<NormalisedRule> currentRules,
        LegacyDataSet snapshot,
        string goldenFolder,
        ChangeCounts? expected = null,
        Func<LegacyDataSet, IReadOnlyList<NormalisedRule>>? normalise = null)
    {
        var report = new RegressionReport(expected ?? ChangeCounts.Review);
        var snapshotRules = (normalise ?? RuleNormaliser.Normalise)(snapshot);
        report.Diff(current.Lookups, currentRules, snapshotRules, current, snapshot);
        report.RunCase(goldenFolder, currentRules, snapshotRules);
        var e = report._expected;
        report._messages.Add(
            $"Regression 2020-10-02: {report._diff.InBoth:N0} rules in both; conditions changed {report._diff.ConditionsChanged} (expected {e.Conditions}), outcomes {report._diff.OutcomesChanged} (expected {e.Outcomes}), offsets {report._diff.OffsetsChanged} (expected {e.Offsets}), {(report.CountsWithin ? "within" : "OUTSIDE")} +/-{TolerancePercent:0}%; generated changes {report._diff.GeneratedChanged}, unexplained {report._diff.Unexplained.Count}; case-051 {(report._checks.All(c => c.Pass) ? "pass" : "FAIL")} ({report._checks.Count(c => c.Pass)}/{report._checks.Count}).");
        if (!report.Passed)
        {
            report._messages.Add("FAILED regression 2020-10-02: see " + File + ".");
        }

        return report;
    }

    private void Diff(LegacyLookups lookups, IReadOnlyList<NormalisedRule> current, IReadOnlyList<NormalisedRule> snapshot, LegacyDataSet currentData, LegacyDataSet snapshotData)
    {
        var now = current.ToDictionary(r => r.Id);
        var then = snapshot.ToDictionary(r => r.Id);
        var both = now.Keys.Intersect(then.Keys).Order().ToArray();
        var nowGenerated = RuleClassifier.ClassifyAll(both.Select(id => now[id]).ToArray(), lookups).ToDictionary(a => a.RuleId);
        var thenGenerated = RuleClassifier.ClassifyAll(both.Select(id => then[id]).ToArray(), lookups).ToDictionary(a => a.RuleId);

        // The explanation side reads the raw table rows, never the normaliser's output: a generated change is explained only by a
        // source row that changed in the tables themselves, so a normaliser defect cannot explain its own effects.
        var nowRows = RawRows(currentData);
        var thenRows = RawRows(snapshotData);

        int conditions = 0, outcomes = 0, offsets = 0, headers = 0, generated = 0, withConditions = 0, withOutcomes = 0, byRows = 0, byHeaderOnly = 0;
        var headerOnlyColumns = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var unexplained = new List<long>();
        foreach (var id in both)
        {
            var a = then[id];
            var b = now[id];
            if (a.Conditions.Count > 0 || b.Conditions.Count > 0)
            {
                withConditions++;
            }

            if (a.Outcomes.Count > 0 || b.Outcomes.Count > 0)
            {
                withOutcomes++;
            }

            // Counted the way the review counted (Q8.2): condition values and outcome labels as cleaned text, offsets over every dated
            // outcome row. These are the numbers set beside 448, 563 and 280.
            conditions += ReviewConditionKey(a) != ReviewConditionKey(b) ? 1 : 0;
            outcomes += ReviewOutcomeKey(a) != ReviewOutcomeKey(b) ? 1 : 0;
            offsets += ReviewOffsetKey(a) != ReviewOffsetKey(b) ? 1 : 0;

            // The explanation is strict: any byte of a source row counts, so a generated change is never put down to nothing.
            var rowsChanged = nowRows.GetValueOrDefault(id, string.Empty) != thenRows.GetValueOrDefault(id, string.Empty);
            var columns = HeaderColumns(a).Zip(HeaderColumns(b)).Where(p => p.First.Value != p.Second.Value).Select(p => p.First.Name).ToArray();
            headers += columns.Length > 0 ? 1 : 0;
            if (GeneratedKey(a, thenGenerated[id]) == GeneratedKey(b, nowGenerated[id]))
            {
                continue;
            }

            generated++;
            if (rowsChanged)
            {
                byRows++;
            }
            else if (columns.Length > 0)
            {
                byHeaderOnly++;
                foreach (var column in columns)
                {
                    headerOnlyColumns[column] = headerOnlyColumns.GetValueOrDefault(column) + 1;
                }
            }
            else
            {
                unexplained.Add(id);
            }
        }

        _diff = new DiffCounts(
            snapshotData.Rules.Count,
            currentData.Rules.Count,
            both.Length,
            now.Keys.Except(then.Keys).Count(),
            then.Keys.Except(now.Keys).Count(),
            withConditions,
            withOutcomes,
            conditions,
            outcomes,
            offsets,
            generated,
            unexplained)
        {
            HeaderChanged = headers,
            ExplainedByRows = byRows,
            ExplainedByHeaderOnly = byHeaderOnly,
            HeaderOnlyColumns = headerOnlyColumns,
        };
    }

    /// <summary>Every raw condition and outcome row of each rule as read from the tables (row ids left out: a re-keyed row is not a change).</summary>
    private static Dictionary<long, string> RawRows(LegacyDataSet data)
    {
        var rows = data.Conditions.Select(c => (c.RuleId, Row: "C\u001f" + string.Join("\u001f", Num(c.FieldId), Num(c.OperatorId), c.Value ?? "\u0000", Num(c.ValueTypeId))))
            .Concat(data.Outcomes.Select(o => (o.RuleId, Row: "O\u001f" + string.Join("\u001f", Num(o.OutcomeTypeId), o.Label ?? "\u0000", Num(o.FieldId), o.Value ?? "\u0000", Num(o.ValueTypeId), Num(o.BaseFieldId), Num(o.BaseFieldValueTypeId)))));
        return rows.GroupBy(r => r.RuleId).ToDictionary(g => g.Key, g => string.Join("\u001e", g.Select(r => r.Row).Order(StringComparer.Ordinal)));
    }

    private static string ConditionKey(NormalisedRule rule) =>
        string.Join("\u001e", rule.Conditions.Select(c => string.Join("\u001f", c.Field, c.Operator, c.Value ?? "\u0000", c.ValueType)).Order(StringComparer.Ordinal));

    private static string OffsetKey(NormalisedRule rule) => string.Join("|", Off(rule.Base), Off(rule.Due), Off(rule.Final));

    private static string ReviewConditionKey(NormalisedRule rule) =>
        string.Join("\u001e", rule.Conditions.Select(c => string.Join("\u001f", c.Field, c.Operator, Text.Key(c.Value), c.ValueType)).Order(StringComparer.Ordinal));

    private static string ReviewOutcomeKey(NormalisedRule rule) =>
        string.Join("\u001e", rule.Outcomes.Select(o => string.Join(
            "\u001f", Num(o.OutcomeTypeId), Text.Clean(o.Label), Num(o.FieldId), Text.Clean(o.Value), Num(o.ValueTypeId), Num(o.BaseFieldId), Num(o.BaseFieldValueTypeId))).Order(StringComparer.Ordinal));

    /// <summary>Every dated outcome row (value type "Exact Field"): the label it dates, the target field, the number, the base field and the unit.</summary>
    private static string ReviewOffsetKey(NormalisedRule rule) =>
        string.Join("\u001e", rule.Outcomes.Where(o => o.ValueTypeId == RuleNormaliser.ValueTypeExactField).Select(o => string.Join(
            "\u001f", Text.Key(o.Label), Num(o.FieldId), o.Value ?? "\u0000", Num(o.BaseFieldId), Num(o.BaseFieldValueTypeId))).Order(StringComparer.Ordinal));

    /// <summary>The header columns the generated record can depend on: the review's logic columns plus the notes the classifier scans.</summary>
    private static (string Name, string Value)[] HeaderColumns(NormalisedRule rule)
    {
        var r = rule.Rule;
        return
        [
            ("RuleType", Num(r.RuleTypeId)),
            ("Stage", Num(r.StageId)),
            ("MatterType", Ids(r.MatterTypeIds)),
            ("Jurisdiction", Ids(r.JurisdictionIds)),
            ("SubType", Ids(r.SubTypeIds)),
            ("TriggerdBy", Ids(r.TriggerIds)),
            ("ConditionFormat", r.ConditionFormat ?? "\u0000"),
            ("TriggerCriteria", Num(r.TriggerCriteriaId)),
            ("CalcCode", r.CalcCode ?? "\u0000"),
            ("Active", r.Active ? "1" : "0"),
            ("Notes", r.Notes ?? "\u0000"),
        ];
    }
    /// <summary>What migration generates for a rule: its classification, offsets, created labels and tests.</summary>
    private static string GeneratedKey(NormalisedRule rule, RuleAnalysis analysis) => string.Join(
        "\u001d",
        analysis.Kind.Code,
        analysis.Artifact,
        analysis.Verdict,
        string.Join(",", analysis.Gaps),
        string.Join(",", analysis.Transforms),
        string.Join(",", analysis.Flags),
        OffsetKey(rule),
        string.Join(",", rule.CreatedLabels.Order(StringComparer.Ordinal)),
        ConditionKey(rule),
        Ids(rule.Rule.JurisdictionIds),
        Ids(rule.Rule.MatterTypeIds));

    private static string Num(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private static string Ids(IEnumerable<long> ids) => string.Join(",", ids.Distinct().Order());

    private static string Off(Offset? offset) =>
        offset is null ? "-" : (offset.BaseField ?? "?") + ":" + offset.Amount.ToString(CultureInfo.InvariantCulture) + offset.Unit;

    private void RunCase(string goldenFolder, IReadOnlyList<NormalisedRule> current, IReadOnlyList<NormalisedRule> snapshot)
    {
        using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(Path.Combine(goldenFolder, CaseFile)));
        var root = doc.RootElement;
        var dates = root.GetProperty("inputs").GetProperty("dates");
        var anchorDate = LocalDatePattern.Iso.Parse(dates.GetProperty("actionBaseDate").GetString()!).Value;
        var knownAt = InstantPattern.ExtendedIso.Parse(root.GetProperty("inputs").GetProperty("calendarKnownAt").GetString()!).Value;

        // Only the calendars the case names, each by its exact file name (calendars/{id}.json): the tool never lists a folder.
        var calendarFiles = root.GetProperty("calendarRefs").EnumerateArray()
            .Select(id => id.GetString()!)
            .Order(StringComparer.Ordinal)
            .Select(id => Path.Combine(goldenFolder, "calendars", id + ".json"));
        var calendars = CalendarSet.Load(calendarFiles.Select(f => new CatalogSource(Path.GetFileName(f), System.IO.File.ReadAllText(f))));
        var calendarSet = calendars.Value ?? throw new InvalidDataException("The golden fixture calendars do not load: " + string.Join("; ", calendars.Errors));

        var now = current.Single(r => r.Id == CaseRuleId);
        var then = snapshot.Single(r => r.Id == CaseRuleId);
        if (ConditionKey(now) != ConditionKey(then))
        {
            _ruleDifferences.Add("conditions");
        }

        if (Off(now.Base) != Off(then.Base))
        {
            _ruleDifferences.Add("baseOffset");
        }

        if (Off(now.Due) != Off(then.Due))
        {
            _ruleDifferences.Add("dueOffset");
        }

        if (Off(now.Final) != Off(then.Final))
        {
            _ruleDifferences.Add("finalDueOffset");
        }

        if (!now.CreatedLabels.SetEquals(then.CreatedLabels))
        {
            _ruleDifferences.Add("createdLabels");
        }

        if (Ids(now.Rule.JurisdictionIds) != Ids(then.Rule.JurisdictionIds) || Ids(now.Rule.MatterTypeIds) != Ids(then.Rule.MatterTypeIds) || Ids(now.Rule.TriggerIds) != Ids(then.Rule.TriggerIds))
        {
            _ruleDifferences.Add("scopeOrTrigger");
        }

        var main = root.GetProperty("expected");
        var variants = root.GetProperty("variants").EnumerateArray().ToDictionary(v => v.GetProperty("key").GetString()!, StringComparer.Ordinal);

        Check("expected (current, final due)", "legacy-current", now.Final, root.GetProperty("operatorChain"), main, anchorDate, knownAt, calendarSet);
        Check("snapshot-2020-10-02 (final due)", "legacy-2020-10-02", then.Final, variants["snapshot-2020-10-02"].GetProperty("operatorChain"), variants["snapshot-2020-10-02"].GetProperty("expected"), anchorDate, knownAt, calendarSet);
        Check("due-2m (current, due)", "legacy-current", now.Due, variants["due-2m"].GetProperty("operatorChain"), variants["due-2m"].GetProperty("expected"), anchorDate, knownAt, calendarSet);
        Check("due-2m (snapshot, due)", "legacy-2020-10-02", then.Due, variants["due-2m"].GetProperty("operatorChain"), variants["due-2m"].GetProperty("expected"), anchorDate, knownAt, calendarSet);
    }

    private void Check(string scenario, string version, Offset? derived, JsonElement chain, JsonElement expected, LocalDate anchor, Instant knownAt, CalendarSet calendars)
    {
        var steps = chain.EnumerateArray().ToArray();
        var plus = steps.Single(s => s.GetProperty("op").GetString() == "plus");
        var roll = steps.Single(s => s.GetProperty("op").GetString() == "roll");
        var expectedPeriod = plus.GetProperty("period").GetString()!;
        var calendarId = roll.GetProperty("calendar").GetString()!;
        var expectedComputed = expected.GetProperty("computed").GetString()!;
        var expectedRolled = expected.GetProperty("rolled").GetString()!;

        // The derived offset as a schema v1 period: months only, from the Action date, forward (the legacy rows hold months for rule 176).
        string? derivedPeriod = derived is { Unit: 'M', Amount: > 0 } d ? Period(d.Amount) : null;
        string? computed = null, rolled = null;
        if (derivedPeriod is not null && DatePeriod.TryParse(derivedPeriod, out var period))
        {
            var mode = roll.GetProperty("mode").GetString() == "forward" ? RuleRollMode.Forward : RuleRollMode.None;
            var result = DateChain.Empty
                .Anchor(Anchor.Of("actionBaseDate", anchor))
                .Plus(period)
                .Roll(mode, mode == RuleRollMode.None ? null : calendars.AsOf(calendarId, knownAt))
                .ToResult();
            computed = result.Computed is { } c ? LocalDatePattern.Iso.Format(c) : null;
            rolled = result.Rolled is { } r ? LocalDatePattern.Iso.Format(r) : null;
        }

        var pass = derivedPeriod == expectedPeriod
                   && derived?.BaseField == ActionDateField
                   && computed == expectedComputed
                   && rolled == expectedRolled;
        _checks.Add(new CaseCheck(scenario, version, derived?.BaseField, expectedPeriod, derivedPeriod, calendarId, expectedComputed, computed, expectedRolled, rolled, pass));
    }

    /// <summary>The legacy base field case-051 names ("from Action Date"): the anchor <c>actionBaseDate</c>.</summary>
    public const string ActionDateField = "Action.Action Date";

    /// <summary>Whole months as a canonical schema v1 period (12 months is <c>P1Y</c>).</summary>
    public static string Period(long months)
    {
        var years = months / 12;
        var rest = months % 12;
        return years == 0
            ? "P" + rest.ToString(CultureInfo.InvariantCulture) + "M"
            : "P" + years.ToString(CultureInfo.InvariantCulture) + "Y" + (rest == 0 ? string.Empty : rest.ToString(CultureInfo.InvariantCulture) + "M");
    }

    public string Render()
    {
        var json = new ReportJson("spaarke.rules.migration.regression/1");
        var w = json.Writer;
        w.WriteString("result", Passed ? "pass" : "fail");
        w.WriteString("snapshot", "2020-10-02");
        w.WriteString("method", "Steps 1-2 (normalise, classify) run on the 2020-10-02 snapshot tables and on today's tables; golden case-051 dates computed with the Spaarke.Rules date chain on its fixture calendar from the offsets the normaliser derives. Expected values are read from the case file.");

        w.WriteStartObject("diff");
        w.WriteNumber("rulesSnapshot", _diff.RulesSnapshot);
        w.WriteNumber("rulesCurrent", _diff.RulesCurrent);
        w.WriteNumber("rulesInBoth", _diff.InBoth);
        w.WriteNumber("rulesAdded", _diff.Added);
        w.WriteNumber("rulesRemoved", _diff.Removed);
        w.WriteNumber("inBothWithConditions", _diff.WithConditions);
        w.WriteNumber("inBothWithOutcomes", _diff.WithOutcomes);
        w.WriteNumber("tolerancePercent", TolerancePercent);
        Compare(w, "conditionsChanged", _expected.Conditions, _diff.ConditionsChanged);
        Compare(w, "outcomesChanged", _expected.Outcomes, _diff.OutcomesChanged);
        Compare(w, "offsetsChanged", _expected.Offsets, _diff.OffsetsChanged);
        w.WriteString("counts", CountsWithin ? "within tolerance of the expected counts" : "FAIL: a change count is outside tolerance");
        w.WriteString("countedAs", "conditions: (field, operator, value as a cleaned lower-case key, value type); outcomes: every column, label and value cleaned of extra whitespace; offsets: every dated outcome row (label key, field, number, base field, unit). Rules in both: same legacy ID.");
        w.WriteNumber("headerChanged", _diff.HeaderChanged);
        w.WriteNumber("generatedChanged", _diff.GeneratedChanged);
        w.WriteNumber("generatedExplainedByConditionOrOutcomeRows", _diff.ExplainedByRows);
        w.WriteNumber("generatedExplainedByHeaderColumnsOnly", _diff.ExplainedByHeaderOnly);
        json.Counts("headerOnlyColumns", _diff.HeaderOnlyColumns);
        json.Ids("generatedChangedUnexplained", _diff.Unexplained);
        w.WriteString("explained", _diff.Unexplained.Count == 0 ? "every generated change has a changed source row" : "FAIL: generated changes with no changed source row");
        w.WriteString("explainedBy", "raw condition and outcome rows as read from the tables, and the rule header columns; never the normaliser's output");
        w.WriteString("limit", SharedLookupLimit);
        w.WriteEndObject();

        w.WriteStartObject("case051");
        w.WriteNumber("legacyRule", CaseRuleId);
        json.Strings("ruleDifferencesExpected", ExpectedRuleDifferences);
        json.Strings("ruleDifferencesActual", _ruleDifferences);
        json.Rows("checks", _checks);
        w.WriteEndObject();
        return json.Finish();
    }

    private static void Compare(Utf8JsonWriter w, string name, int expected, int measured)
    {
        w.WriteStartObject(name);
        w.WriteNumber("review", expected);
        w.WriteNumber("measured", measured);
        w.WriteBoolean("within", Within(expected, measured));
        w.WriteEndObject();
    }

    private sealed record DiffCounts(
        int RulesSnapshot,
        int RulesCurrent,
        int InBoth,
        int Added,
        int Removed,
        int WithConditions,
        int WithOutcomes,
        int ConditionsChanged,
        int OutcomesChanged,
        int OffsetsChanged,
        int GeneratedChanged,
        IReadOnlyList<long> Unexplained)
    {
        public int HeaderChanged { get; init; }

        public int ExplainedByRows { get; init; }

        public int ExplainedByHeaderOnly { get; init; }

        public IReadOnlyDictionary<string, int> HeaderOnlyColumns { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
    }

    /// <summary>One case-051 scenario: expected (from the case file) against actual (migration-derived period, engine-computed dates).</summary>
    public sealed record CaseCheck(
        string Scenario,
        string RuleVersion,
        string? BaseField,
        string ExpectedPeriod,
        string? ActualPeriod,
        string Calendar,
        string ExpectedComputed,
        string? ActualComputed,
        string ExpectedRolled,
        string? ActualRolled,
        bool Pass);

    /// <summary>The case-051 checks, for tests.</summary>
    public IReadOnlyList<CaseCheck> Checks => _checks;
}
