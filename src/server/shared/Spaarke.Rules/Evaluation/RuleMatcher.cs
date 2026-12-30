using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Evaluation.RuleTypes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation;

/// <summary>Whether a rule applies to the Action.</summary>
internal enum DecisionKind
{
    /// <summary>The version in force matched: trigger, scope and every test.</summary>
    Hit,

    /// <summary>Decided: the rule does not apply (no version in force, another trigger, out of scope, a test is false).</summary>
    NotHit,

    /// <summary>Not decided: a fact is missing or the content cannot be read; the diagnostics say why (FR-03).</summary>
    Undecided,
}

/// <summary>What the matcher decided for one rule key.</summary>
internal sealed class RuleDecision
{
    internal required DecisionKind Kind { get; init; }

    /// <summary>The version in force, or (when the version could not be chosen) the latest version, for its slot and policy.</summary>
    internal required CompiledRule Rule { get; init; }

    /// <summary>The run of the version in force; null when no version was chosen.</summary>
    internal RuleRun? Run { get; init; }

    /// <summary>Why the rule is undecided; empty otherwise.</summary>
    internal IReadOnlyList<PlanDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Why the rule does not apply (NotHit); null otherwise.</summary>
    internal string? NotHitReason { get; init; }

    /// <summary>
    /// For a CycleSchedule rule that does not apply (NotHit) and that no value the right has rules out: what to say when no rule of its slot applies. Only facts
    /// that are null, or a first application of a type the rule does not count from, fail its tests, and a fee may be owed all the same. For a right whose own
    /// state decides that no fee is planned (<see cref="CyclePlanner.DecidedByState"/>) it says that, for information, as when the facts are there. Empty otherwise.
    /// </summary>
    internal IReadOnlyList<PlanDiagnostic> NotCertain { get; init; } = [];

    internal string RuleKey => Rule.Document.RuleKey;

    internal string Slot => Rule.Document.Slot;
}

/// <summary>
/// Picks each rule key's version by its governing date (design 7.1) and decides whether it applies: trigger, scope, then the unary
/// tests (rule schema $defs/test). Null facts follow each test's own null rule; an absent fact is missing and the rule is undecided,
/// unless another test of the conjunction is already false. Nothing is guessed and nothing throws.
/// </summary>
/// <remarks>
/// <b>A renewal is not ruled out by what nobody recorded</b> (task 405al). The tests mean the same for every rule: <c>in</c> and <c>range</c> are false on a null
/// fact. For a CycleSchedule rule the decision also says when nothing but null facts, or the type of the right's first application, made it false
/// (<see cref="RuleDecision.NotCertain"/>). While another rule of the slot applies that changes nothing; when none does, <see cref="HitPolicies"/> and
/// <see cref="ExpectedRenewal"/> say it instead of "does not apply". A right whose scope is off, that is outside the start stages or whose latest period was
/// abandoned gets that answer, whatever fact is null.
/// </remarks>
internal static class RuleMatcher
{
    private const string OfficeFact = "asset.office.st3Code";
    private const string IpTypeFact = "asset.ipType";
    private const string AnyOffice = "ANY";

    /// <summary>The decisions for every rule key with a version triggered by the Action, rule key order (ordinal).</summary>
    internal static IReadOnlyList<RuleDecision> Decide(EvaluationContext ctx)
    {
        var decisions = new List<RuleDecision>();
        foreach (var group in ctx.Rules.GroupBy(rule => rule.Document.RuleKey, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var versions = group.OrderBy(rule => rule.Document.Version).ToList();
            if (versions.Any(rule => Triggers(rule.Document, ctx.Action.TypeCode)))
            {
                decisions.Add(DecideKey(ctx, versions));
            }
        }

        return decisions;
    }

    /// <summary>True when the Action type code is the rule's trigger, or one of them (FR-06: codes only).</summary>
    internal static bool Triggers(RuleDocument rule, string actionTypeCode) =>
        rule.Match.Trigger is ActionTypeTrigger trigger && trigger.Answers(actionTypeCode);

    private static RuleDecision DecideKey(EvaluationContext ctx, IReadOnlyList<CompiledRule> versions)
    {
        var latest = versions[^1];
        var key = latest.Document.RuleKey;
        var facts = new FactReader(ctx);
        facts.TryRead(FactReader.ActionTypeCode, out _);

        var governing = versions.Select(rule => rule.Document.GoverningDate).Distinct().ToList();
        if (governing.Count != 1)
        {
            return Undecided(latest, Diagnostics.Defect("The versions of the rule declare different governing dates, so no version can be chosen.", key, null));
        }

        LocalDate date;
        CycleGoverning? cycles = null;
        switch (governing[0].Kind)
        {
            case RuleGoverningDateKind.ActionBaseDate:
                facts.TryRead(FactReader.ActionBaseDate, out _);
                date = ctx.Action.BaseDate;
                break;

            case RuleGoverningDateKind.CycleDate:
                // The version in force on the date of the cycle it plans (task 109). When a version's cycle cannot be computed here
                // (a missing fact, a defect) or none plans a period, the Action's base date selects the version and the evaluator
                // reports what it finds, after scope and tests have decided whether the rule applies at all. A version selected that way
                // is used only for a cycle in its own window (below).
                facts.TryRead(FactReader.ActionBaseDate, out _);
                date = ctx.Action.BaseDate;
                cycles = CycleGoverning.Of(ctx, versions);
                break;

            case RuleGoverningDateKind.AssetDate when governing[0].Fact is { } fact:
                if (!facts.TryRead(fact, out var value) || value.Kind == FactKind.Null)
                {
                    return Undecided(latest, Diagnostics.Missing([fact], key, null));
                }

                if (value.Date is not { } assetDate)
                {
                    return Undecided(latest, Diagnostics.Defect("The governing date fact " + fact + " is not a date.", key, null));
                }

                date = assetDate;
                break;

            default:
                return Undecided(latest, Diagnostics.Defect("The governing date names no fact it can read.", key, null));
        }

        var cycleDates = cycles is { Decides: true } ? cycles.Dates : null;
        var inForce = cycleDates is null
            ? versions.Where(rule => InForce(rule.Document.Effective, date)).ToList()
            : versions.Where(rule => cycleDates.TryGetValue(rule, out var cycleDate) && InForce(rule.Document.Effective, cycleDate)).ToList();
        if (cycleDates is not null && inForce.Count > 0)
        {
            date = cycleDates[inForce[0]];
        }

        if (inForce.Count == 0 && cycleDates is not null)
        {
            // Each version planned a cycle, but none is in force on its own cycle date (a gap between the versions' windows). Not a
            // "rule does not apply": a due period would be dropped with nothing said (review R3b-3). Undecided, naming each version's
            // date, unless no version's scope and tests match the right at all.
            return NoVersionOnItsCycleDate(ctx, versions, cycleDates, facts);
        }

        if (inForce.Count == 0)
        {
            // The Action's date stands in for the date of a cycle that cannot be computed: when a null fact fails the tests, that is not certain either.
            IReadOnlyList<PlanDiagnostic> open = [];
            if (cycles is { Undated.Count: > 0 })
            {
                AnyApplies(ctx, versions, facts, out _, out open);
            }

            return NotHit(latest, "no version is in force on " + Diagnostics.Iso(date), notCertain: open);
        }

        if (inForce.Count > 1)
        {
            return Undecided(latest, Diagnostics.Defect(
                "Versions " + string.Join(", ", inForce.Select(rule => Diagnostics.Number(rule.Document.Version))) + " are all in force on "
                + Diagnostics.Iso(date) + "; one version applies on a date.",
                key,
                null));
        }

        var chosen = inForce[0];
        if (cycles is { Decides: false } && cycles.Dates.TryGetValue(chosen, out var planned) && !InForce(chosen.Document.Effective, planned))
        {
            // Another version cannot be dated, and the one on the Action's date is not in force on the date of the cycle it plans, so the
            // undated version may govern that cycle. An older version is never used in its place.
            return UndatedVersion(ctx, versions, cycles, chosen, planned, facts);
        }

        if (!Triggers(chosen.Document, ctx.Action.TypeCode))
        {
            return NotHit(chosen, "the version in force on " + Diagnostics.Iso(date) + " has another trigger");
        }

        var run = new RuleRun(ctx, chosen, date, facts);
        var check = new Check();
        Scope(run, check);
        foreach (var test in chosen.Document.Match.Tests)
        {
            Test(run, test, check);
        }

        if (check.False)
        {
            return NotHit(chosen, check.FalseReason!, run, NotCertain(ctx, chosen, check));
        }

        var diagnostics = check.Defects.Select(message => Diagnostics.Defect(message, key, null)).ToList();
        if (check.Missing.Count > 0)
        {
            diagnostics.Add(Diagnostics.Missing(check.Missing, key, null));
        }

        return diagnostics.Count > 0
            ? new RuleDecision { Kind = DecisionKind.Undecided, Rule = chosen, Run = run, Diagnostics = diagnostics }
            : new RuleDecision { Kind = DecisionKind.Hit, Rule = chosen, Run = run };
    }

    private static RuleDecision NoVersionOnItsCycleDate(EvaluationContext ctx, IReadOnlyList<CompiledRule> versions, IReadOnlyDictionary<CompiledRule, LocalDate> cycleDates, FactReader facts)
    {
        var latest = versions[^1];
        if (!AnyApplies(ctx, versions, facts, out var reason, out var notCertain))
        {
            return NotHit(latest, reason, notCertain: notCertain);
        }

        var dates = versions.Select(v =>
            "version " + Diagnostics.Number(v.Document.Version) + ": "
            + (cycleDates.TryGetValue(v, out var date) ? Diagnostics.Iso(date) : "no period")
            + " (in force " + Diagnostics.Iso(v.Document.Effective.From) + " to " + (v.Document.Effective.To is { } to ? Diagnostics.Iso(to) : "open") + ")");
        return Undecided(latest, Diagnostics.Defect(
            "No version of " + latest.Document.RuleKey + " is in force on the date of the cycle it plans (" + string.Join("; ", dates)
            + "), so no period is planned; the versions' windows leave this cycle uncovered.",
            latest.Document.RuleKey,
            null));
    }

    /// <summary>
    /// The decision when a version's cycle cannot be computed and the version in force on the Action's date (<paramref name="chosen"/>) plans a
    /// cycle outside its own window: undecided, with what keeps each such version from being dated. When no version's scope and tests match the
    /// right, the rule does not match, with the reason, and nothing is said about the versions' dates.
    /// </summary>
    private static RuleDecision UndatedVersion(
        EvaluationContext ctx, IReadOnlyList<CompiledRule> versions, CycleGoverning cycles, CompiledRule chosen, LocalDate planned, FactReader facts)
    {
        var latest = versions[^1];
        if (!AnyApplies(ctx, versions, facts, out var reason, out var notCertain))
        {
            return NotHit(latest, reason, notCertain: notCertain);
        }

        var key = latest.Document.RuleKey;
        var diagnostics = cycles.Undated.Where(u => u.Plan.Kind != CyclePlanKind.Missing)
            .Select(u => Diagnostics.Defect(
                "Version " + Diagnostics.Number(u.Version.Document.Version) + " of " + key + " cannot date the cycle it plans ("
                + (u.Plan.Defect ?? "a date is outside the calendar's coverage") + "), and version " + Diagnostics.Number(chosen.Document.Version)
                + " is not in force on the date of the cycle it plans (" + Diagnostics.Iso(planned) + "), so no version can be chosen and no period is planned.",
                key,
                null))
            .ToList();
        var missing = cycles.Undated.SelectMany(u => u.Plan.Missing).Distinct(StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            diagnostics.Add(Diagnostics.Missing(missing, key, null));
        }

        return new RuleDecision { Kind = DecisionKind.Undecided, Rule = latest, Diagnostics = diagnostics };
    }

    /// <summary>
    /// True when the scope and tests of some version with the Action's trigger match the right, or cannot be decided. When none does,
    /// <paramref name="reason"/> says why the last of them does not, and <paramref name="notCertain"/> is <see cref="RuleDecision.NotCertain"/> of the last one that names a fact
    /// or the first application, else of the first one that has any.
    /// </summary>
    private static bool AnyApplies(
        EvaluationContext ctx, IReadOnlyList<CompiledRule> versions, FactReader facts, out string reason, out IReadOnlyList<PlanDiagnostic> notCertain)
    {
        reason = "no version with this trigger covers it";
        notCertain = [];
        foreach (var version in versions.Where(v => Triggers(v.Document, ctx.Action.TypeCode)))
        {
            var check = new Check();
            var run = new RuleRun(ctx, version, ctx.Action.BaseDate, facts.Fork());
            Scope(run, check);
            foreach (var test in version.Document.Match.Tests)
            {
                Test(run, test, check);
            }

            if (!check.False)
            {
                return true;
            }

            reason = check.FalseReason ?? reason;
            var open = NotCertain(ctx, version, check);
            if (open.Count > 0 && (notCertain.Count == 0 || open.Any(d => d.Kind is PlanDiagnosticKind.MissingFact or PlanDiagnosticKind.FirstApplicationTypeNotCounted)))
            {
                notCertain = open; // what is not certain goes before what the state of the right decides for another version
            }
        }

        return false;
    }

    private static bool InForce(RuleEffective effective, LocalDate date) =>
        effective.From <= date && (effective.To is not { } to || date <= to);

    private static RuleDecision Undecided(CompiledRule rule, PlanDiagnostic diagnostic) =>
        new() { Kind = DecisionKind.Undecided, Rule = rule, Diagnostics = [diagnostic] };

    private static RuleDecision NotHit(CompiledRule rule, string reason, RuleRun? run = null, IReadOnlyList<PlanDiagnostic>? notCertain = null) =>
        new() { Kind = DecisionKind.NotHit, Rule = rule, Run = run, NotHitReason = reason, NotCertain = notCertain ?? [] };

    /// <summary>
    /// True when neither the scope nor a test of <paramref name="rule"/> rules the right out, whatever its effective window says (a missing fact
    /// rules nothing out). For a caller that must know why a rule in no window plans nothing (<see cref="Cycles.ExpectedRenewal"/>).
    /// </summary>
    internal static bool MayApply(EvaluationContext ctx, CompiledRule rule) => !Checked(ctx, rule).False;

    /// <summary><see cref="RuleDecision.NotCertain"/> of a rule, whatever its effective window says; empty when it may apply.</summary>
    internal static IReadOnlyList<PlanDiagnostic> NotCertain(EvaluationContext ctx, CompiledRule rule) => NotCertain(ctx, rule, Checked(ctx, rule));

    // The planner is asked what the state of the right decides: with it nothing is owed, whatever the null facts are.
    private static IReadOnlyList<PlanDiagnostic> NotCertain(EvaluationContext ctx, CompiledRule rule, Check check)
    {
        var open = check.NotCertain(rule.Document);
        return open.Count > 0 && rule.Document.Cycle is { } cycle && CyclePlanner.DecidedByState(ctx, cycle) is { } decided
            ? [CycleScheduleEvaluator.ByState(rule.Document, ctx.Action.TypeCode, decided)!]
            : open;
    }

    private static Check Checked(EvaluationContext ctx, CompiledRule rule)
    {
        var check = new Check();
        var run = new RuleRun(ctx, rule, ctx.Action.BaseDate, new FactReader(ctx));
        Scope(run, check);
        foreach (var test in rule.Document.Match.Tests)
        {
            Test(run, test, check);
        }

        return check;
    }

    /// <summary>
    /// Whether the scope of <paramref name="rule"/> covers the right's office and IP type: false when it does not, true when it does or when
    /// <paramref name="missing"/> names the facts that would tell. Its tests are not read.
    /// </summary>
    internal static bool ScopeCovers(EvaluationContext ctx, CompiledRule rule, out IReadOnlyList<string> missing)
    {
        var check = new Check();
        Scope(new RuleRun(ctx, rule, ctx.Action.BaseDate, new FactReader(ctx)), check);
        missing = check.False ? [] : check.Missing;
        return !check.False;
    }

    private static void Scope(RuleRun run, Check check)
    {
        var scope = run.Document.Scope;
        if (!scope.Offices.Contains(AnyOffice, StringComparer.Ordinal))
        {
            if (!run.Facts.TryRead(OfficeFact, out var office) || office.Kind == FactKind.Null)
            {
                check.Missing.Add(OfficeFact);
            }
            else if (office.Text is not { } code)
            {
                check.Defects.Add("The fact " + OfficeFact + " is not a code.");
            }
            else if (!scope.Offices.Contains(code, StringComparer.Ordinal))
            {
                check.Fail("its scope does not cover the right's office");
            }
        }

        if (!run.Facts.TryRead(IpTypeFact, out var ipType) || ipType.Kind == FactKind.Null)
        {
            check.Missing.Add(IpTypeFact);
        }
        else if (ipType.Text is not { } text)
        {
            check.Defects.Add("The fact " + IpTypeFact + " is not a code.");
        }
        else if (!ContentEnumNames.TryParse<ContentIpType>(text, out var parsed) || !scope.IpTypes.Contains(parsed))
        {
            check.Fail("its scope does not cover the right's IP type");
        }
    }

    private static void Test(RuleRun run, RuleTest test, Check check)
    {
        if (!run.Facts.TryRead(test.Attr, out var value))
        {
            check.Missing.Add(test.Attr);
            return;
        }

        var result = Evaluate(test, value);
        if (result is null)
        {
            check.Defects.Add("The test '" + test.Test + "' on " + test.Attr + " cannot compare the fact's value (" + value.Kind + ") with the rule's values.");
        }
        else if (!result.Value)
        {
            var reason = "its test on " + test.Attr + " is not met";
            if (IsNull(value))
            {
                check.FailOnNull(test.Attr, reason);
            }
            else if (test is InTest && value.Text is { } type && string.Equals(test.Attr, IpFactDocument.FirstApplicationFilingTypeFact, StringComparison.Ordinal))
            {
                check.FailOnFirstApplication(type, reason);
            }
            else
            {
                check.Fail(reason);
            }
        }
    }

    private static bool IsNull(FactValue value) => value.Kind == FactKind.Null || (value.Kind == FactKind.Codes && value.Codes!.Count == 0);

    /// <summary>One unary test; null when the fact's type does not fit the test (a content or fact defect, never a guess).</summary>
    internal static bool? Evaluate(RuleTest test, FactValue value)
    {
        var isNull = IsNull(value);
        switch (test)
        {
            case IsNullTest isNullTest:
                return isNull == isNullTest.Value;

            case InTest inTest:
                return isNull ? false : In(inTest.Values, value);

            case NotInTest notIn:
                if (isNull)
                {
                    return notIn.MatchesNull;
                }

                var inside = In(notIn.Values, value);
                return inside is null ? null : !inside.Value;

            case BoolTest boolTest:
                if (isNull)
                {
                    return false;
                }

                return value.Boolean is { } boolean ? boolean == boolTest.Value : null;

            case RangeTest range:
                return isNull ? false : Range(range, value);

            default:
                return null;
        }
    }

    private static bool? In(IReadOnlyList<RuleTestValue> values, FactValue value) => value.Kind switch
    {
        FactKind.Text => values.Any(v => v.Text is { } text && string.Equals(text, value.Text, StringComparison.Ordinal)),
        FactKind.Integer => values.Any(v => v.Integer == value.Integer),
        FactKind.Codes => value.Codes!.Any(code => values.Any(v => v.Text is { } text && string.Equals(text, code, StringComparison.Ordinal))),
        _ => null,
    };

    private static bool? Range(RangeTest range, FactValue value)
    {
        if ((range.Min is not null && range.MinInclusive is null) || (range.Max is not null && range.MaxInclusive is null))
        {
            return null;
        }

        int? Compare(RuleBound bound) => value.Kind switch
        {
            FactKind.Date when bound.Date is { } date => value.Date!.Value.CompareTo(date),
            FactKind.Integer when bound.Integer is { } integer => value.Integer!.Value.CompareTo(integer),
            _ => null,
        };

        if (range.Min is { } min)
        {
            if (Compare(min) is not { } c)
            {
                return null;
            }

            if (c < 0 || (c == 0 && range.MinInclusive == false))
            {
                return false;
            }
        }

        if (range.Max is { } max)
        {
            if (Compare(max) is not { } c)
            {
                return null;
            }

            if (c > 0 || (c == 0 && range.MaxInclusive == false))
            {
                return false;
            }
        }

        return true;
    }

    private sealed class Check
    {
        private readonly List<string> _nulls = [];

        private bool _certain; // a value the right has ruled it out: the rule is not about this right, whatever else is null

        private string? _firstApplicationType;

        internal bool False => FalseReason is not null;

        /// <summary>The first condition that ruled the right out; null while none did.</summary>
        internal string? FalseReason { get; private set; }

        internal void Fail(string reason)
        {
            _certain = true;
            FalseReason ??= reason;
        }

        /// <summary>A test failed because the fact is null.</summary>
        internal void FailOnNull(string fact, string reason)
        {
            _nulls.Add(fact);
            FalseReason ??= reason;
        }

        /// <summary>The right's first application is known, and the rule does not count from one of its type.</summary>
        internal void FailOnFirstApplication(string filingType, string reason)
        {
            _firstApplicationType = filingType;
            FalseReason ??= reason;
        }

        /// <summary>What nobody can say of the rule these conditions were asked for, whatever the state of the right is: the missing facts first.</summary>
        internal IReadOnlyList<PlanDiagnostic> NotCertain(RuleDocument rule)
        {
            if (!False || _certain || rule.RuleType != RuleType.CycleSchedule)
            {
                return [];
            }

            var said = new List<PlanDiagnostic>();
            if (_nulls.Count + Missing.Count > 0)
            {
                said.Add(Diagnostics.Missing([.. _nulls, .. Missing], rule.RuleKey, null));
            }

            if (_firstApplicationType is { } type)
            {
                said.Add(Diagnostics.FirstApplicationTypeNotCounted(rule.RuleKey, type));
            }

            return said;
        }

        internal List<string> Missing { get; } = [];

        internal List<string> Defects { get; } = [];
    }
}
