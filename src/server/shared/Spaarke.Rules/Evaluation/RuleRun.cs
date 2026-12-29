using System.Globalization;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation;

/// <summary>
/// Reads facts for one derivation and remembers what it read, in the order read, for the trace (design 7.3). A fact the snapshot does
/// not hold is missing (the caller reports it, FR-03); a fact it holds as null is read and recorded with no value.
/// </summary>
internal sealed class FactReader
{
    /// <summary>The built-in Action fact: the Action's base date.</summary>
    internal const string ActionBaseDate = "action.baseDate";

    /// <summary>The built-in Action fact: the Action type code.</summary>
    internal const string ActionTypeCode = "action.typeCode";

    /// <summary>The start of the trace fact of <see cref="RecordLeftOut"/> (<c>block.leftOut.bar</c>).</summary>
    internal const string LeftOutPrefix = "block.leftOut.";

    private readonly EvaluationContext _ctx;
    private readonly List<TraceFact> _read;
    private readonly HashSet<string> _seen;

    internal FactReader(EvaluationContext ctx)
        : this(ctx, [], new HashSet<string>(StringComparer.Ordinal))
    {
    }

    private FactReader(EvaluationContext ctx, List<TraceFact> read, HashSet<string> seen)
    {
        _ctx = ctx;
        _read = read;
        _seen = seen;
    }

    /// <summary>The facts read so far, in the order first read.</summary>
    internal IReadOnlyList<TraceFact> Read => _read;

    /// <summary>A reader that starts with what this one has read (one per member, so each trace names the facts its own date used).</summary>
    internal FactReader Fork() => new(_ctx, [.. _read], new HashSet<string>(_seen, StringComparer.Ordinal));

    /// <summary>Reads a fact; false when the snapshot does not hold it.</summary>
    internal bool TryRead(string name, out FactValue value)
    {
        if (!Lookup(name, out value))
        {
            return false;
        }

        Record(name, value.ToTraceText());
        return true;
    }

    /// <summary>Records a value the derivation used that is not a snapshot fact (a parameter, a block date).</summary>
    internal void Record(string name, string? value)
    {
        if (_seen.Add(name))
        {
            _read.Add(new TraceFact { Name = name, Value = value });
        }
    }

    /// <summary>Records that a date came from a member a person left out: the fact names the member, its value is the block id.</summary>
    internal void RecordLeftOut(string blockId, string memberKey) => Record(LeftOutPrefix + memberKey, blockId);

    private bool Lookup(string name, out FactValue value)
    {
        if (string.Equals(name, ActionBaseDate, StringComparison.Ordinal))
        {
            value = FactValue.OfDate(_ctx.Action.BaseDate);
            return true;
        }

        if (string.Equals(name, ActionTypeCode, StringComparison.Ordinal))
        {
            value = FactValue.OfText(_ctx.Action.TypeCode);
            return true;
        }

        return name.StartsWith("action.", StringComparison.Ordinal)
            ? _ctx.Action.Facts.TryGet(name, out value)
            : _ctx.Facts.TryGet(name, out value);
    }
}

/// <summary>One rule version being evaluated for one Action: its stamp, the governing date that selected it and the facts read.</summary>
internal sealed class RuleRun
{
    internal RuleRun(EvaluationContext context, CompiledRule rule, LocalDate governingDate, FactReader facts)
    {
        Context = context;
        Rule = rule;
        GoverningDate = governingDate;
        Facts = facts;
        Reference = new PlanRuleReference
        {
            RuleKey = rule.Document.RuleKey,
            Version = rule.Document.Version,
            ContentHash = rule.ContentHash,
            Assurance = rule.Document.Assurance, // every intent names its rule's tier: the not-verified warning (task 213)
        };
    }

    internal EvaluationContext Context { get; }

    internal CompiledRule Rule { get; }

    internal RuleDocument Document => Rule.Document;

    internal PlanRuleReference Reference { get; }

    /// <summary>The date that selected the version (design 7.1); the trace's effective date.</summary>
    internal LocalDate GoverningDate { get; }

    internal FactReader Facts { get; }

    /// <summary>The authorities the rule cites, for the trace.</summary>
    internal IReadOnlyList<TraceAuthority> Authorities() =>
        Document.Sources.Select(source => new TraceAuthority { AuthorityCode = source.AuthorityCode, Locator = source.Locator, Quote = source.Quote }).ToList();

    /// <summary>A trace stamped with this rule version.</summary>
    internal DerivationTrace Trace(LocalDate effectiveDate, IReadOnlyList<TraceStep> steps, IReadOnlyList<TraceFact> facts) => new()
    {
        Rule = Reference,
        EffectiveDate = effectiveDate,
        Steps = steps,
        Facts = facts,
        Authorities = Authorities(),
    };

    /// <summary>The id of an intent of this rule version for the evaluated Action.</summary>
    internal string IntentIdOf(IntentKind kind, string memberKey) => IntentId.Compute(Context.Action.ActionId, Reference, kind, memberKey);
}

/// <summary>The plan being built: intents and diagnostics in the order they are decided, and the calendar versions the dates used.</summary>
internal sealed class PlanBuilder
{
    private readonly List<PlanIntent> _intents = [];
    private readonly List<PlanDiagnostic> _diagnostics = [];
    private readonly List<RenewalPeriodPassedOver> _passedOver = [];
    private readonly List<RenewalPeriodPassedOver> _series = [];
    private readonly SortedSet<string> _calendars = new(StringComparer.Ordinal);

    internal IReadOnlyList<PlanIntent> Intents => _intents;

    internal IReadOnlyList<PlanDiagnostic> Diagnostics => _diagnostics;

    internal IReadOnlyList<RenewalPeriodPassedOver> PassedOver => _passedOver;

    internal void AddAll(IEnumerable<RenewalPeriodPassedOver> periods) => _passedOver.AddRange(periods);

    internal IReadOnlyList<RenewalPeriodPassedOver> Series => _series;

    internal void AddSeries(IEnumerable<RenewalPeriodPassedOver> periods) => _series.AddRange(periods);

    internal void Add(PlanIntent intent) => _intents.Add(intent);

    internal void AddAll(IEnumerable<PlanIntent> intents) => _intents.AddRange(intents);

    internal void Add(PlanDiagnostic diagnostic) => _diagnostics.Add(diagnostic);

    internal void AddAll(IEnumerable<PlanDiagnostic> diagnostics) => _diagnostics.AddRange(diagnostics);

    internal void UsedCalendar(string? calendarVersion)
    {
        if (!string.IsNullOrEmpty(calendarVersion))
        {
            _calendars.Add(calendarVersion);
        }
    }

    internal void UsedCalendars(IEnumerable<string> calendarVersions)
    {
        foreach (var calendar in calendarVersions)
        {
            UsedCalendar(calendar);
        }
    }

    /// <summary>The calendar versions, ordinal order, each once.</summary>
    internal IReadOnlyList<string> CalendarVersions => _calendars.ToList();
}

/// <summary>The plan diagnostics the evaluator writes, one wording per kind.</summary>
internal static class Diagnostics
{
    internal static PlanDiagnostic Missing(IReadOnlyList<string> facts, string? ruleKey, string? memberKey) => new()
    {
        Kind = PlanDiagnosticKind.MissingFact,
        Message = "Cannot evaluate: " + string.Join(", ", facts) + (facts.Count == 1 ? " is missing." : " are missing."),
        RuleKey = ruleKey,
        MemberKey = memberKey,
        MissingFacts = facts.Distinct(StringComparer.Ordinal).ToList(),
    };

    internal static PlanDiagnostic Defect(string message, string? ruleKey, string? memberKey) => new()
    {
        Kind = PlanDiagnosticKind.ContentDefect,
        Message = message,
        RuleKey = ruleKey,
        MemberKey = memberKey,
        MissingFacts = [],
    };

    /// <summary>
    /// The standing instruction that covers a planned period holds a code the engine does not know (task 405f): for review, beside the period's
    /// intents. Names the fact and its code, as a renewal scope code is named; hosts keep the message in the plan only.
    /// </summary>
    internal static PlanDiagnostic UnknownInstructionCode(string fact, string code, string ruleKey, string memberKey) => Defect(
        "The renewal instruction code '" + code + "' (" + fact + ") is not one the engine knows, so it is read as ASK and the period is planned that way. Correct the code.",
        ruleKey,
        memberKey);

    internal static PlanDiagnostic Conflict(string message, string? ruleKey) => new()
    {
        Kind = PlanDiagnosticKind.HitPolicyConflict,
        Message = message,
        RuleKey = ruleKey,
        MissingFacts = [],
    };

    internal static PlanDiagnostic OutsideCoverage(LocalDate computed, LocalDate outside, string calendar, string? ruleKey, string? memberKey) => new()
    {
        Kind = PlanDiagnosticKind.OutsideCalendarCoverage,
        Message = "The computed date " + Iso(computed) + " cannot be rolled: calendar " + calendar + " does not cover " + Iso(outside)
            + ". No due date is guessed.",
        RuleKey = ruleKey,
        MemberKey = memberKey,
        MissingFacts = [],
    };

    /// <summary>A cycle start refused by its stage gate: information only, never a review item (review R4c-7).</summary>
    internal static PlanDiagnostic NotStarted(string ruleKey, string actionTypeCode, string stageCode, IReadOnlyList<string> startStageCodes) => new()
    {
        Kind = PlanDiagnosticKind.NotStarted,
        Message = "Not started: the Action " + actionTypeCode + " arrived while the right is at stage " + stageCode
            + ", and the series starts only at " + string.Join(", ", startStageCodes) + ". Nothing is planned for it; information only.",
        RuleKey = ruleKey,
        MissingFacts = [],
        ActionTypeCode = actionTypeCode,
        StageCode = stageCode,
        StartStageCodes = startStageCodes.ToList(),
    };

    /// <summary>
    /// Renewal planning switched off by the right's scope (task 405c): information only, never a review item. A scope code the engine does not
    /// know is treated as Off and named, so the two can be told apart.
    /// </summary>
    internal static PlanDiagnostic ScopeOff(string ruleKey, string scopeCode) => new()
    {
        Kind = PlanDiagnosticKind.ScopeOff,
        Message = string.Equals(scopeCode, Cycles.CyclePlanner.ScopeOffCode, StringComparison.Ordinal)
            ? "Renewal planning is off for the right (renewal scope " + scopeCode + "). Nothing is planned for it; information only."
            : "The right's renewal scope " + scopeCode + " is not one the engine knows, so it is treated as off. Nothing is planned for it; information only.",
        RuleKey = ruleKey,
        MissingFacts = [],
    };

    /// <summary>No next period after an abandoned one (task 405k): information only.</summary>
    internal static PlanDiagnostic Abandoned(string ruleKey) => Decided(
        PlanDiagnosticKind.Abandoned, ruleKey, "The latest renewal period of the right was abandoned or not paid, so no later period is planned; information only.");

    /// <summary>No period left (task 405k): information only.</summary>
    internal static PlanDiagnostic SeriesComplete(string ruleKey) => Decided(
        PlanDiagnosticKind.SeriesComplete, ruleKey, "The series is complete: every period is recorded or past. Nothing is planned for it; information only.");

    /// <summary>The cycle date is another rule's (task 405k): information only.</summary>
    internal static PlanDiagnostic OutsideRuleRange(string ruleKey) => Decided(
        PlanDiagnosticKind.OutsideRuleRange, ruleKey, "The period's date is outside the dates this rule covers. The rule plans nothing for it; information only.");

    /// <summary>The rule does not apply to the right, and why (task 405k): information only.</summary>
    internal static PlanDiagnostic RuleNotMatched(string ruleKey, string reason) => Decided(
        PlanDiagnosticKind.RuleNotMatched, ruleKey, "The rule does not apply to the right: " + reason + ". The rule plans nothing for it; information only.");

    /// <summary>The right's first application is of a type the rule does not count from (task 405al): for review.</summary>
    internal static PlanDiagnostic FirstApplicationTypeNotCounted(string ruleKey, string filingType) => Decided(
        PlanDiagnosticKind.FirstApplicationTypeNotCounted,
        ruleKey,
        "The first application recorded for the right is of the type " + filingType + ", and the rule does not count from one of that type. An earlier application, such as a PCT application, may not be recorded. The rule plans nothing for the right.");

    /// <summary>
    /// A renewal period with no record that the plan does not raise (task 405al): for review. <paramref name="asOf"/> tells whether its last payable day has passed.
    /// </summary>
    internal static PlanDiagnostic RenewalPeriodPassedOver(RenewalPeriodPassedOver passed, LocalDate asOf)
    {
        var until = passed switch
        {
            { LastPayableDay: null } => "The last day it can be paid is not known",
            { LastPayableDay: { } day, NotRolled: true } => "Date passed: it could be paid until about " + Iso(day) + "; closed days may have moved that day",
            { LastPayableDay: { } day } => (day < asOf ? "Date passed: it could be paid until " : "It can be paid until ") + Iso(day),
        };
        return new PlanDiagnostic
        {
            Kind = PlanDiagnosticKind.RenewalPeriodPassedOver,
            Message = "Renewal period " + Number(passed.Period) + (passed.ThroughPeriod == passed.Period ? string.Empty : "-" + Number(passed.ThroughPeriod))
                + " of the right has no record, and nothing is planned for it. " + until + ". Check whether it was paid.",
            RuleKey = passed.RuleKey,
            MemberKey = Cycles.CycleMemberKeys.Of(passed.Period),
            MissingFacts = [],
        };
    }

    /// <summary>The right's latest reinstatement is not trusted (task 405d): for review.</summary>
    internal static PlanDiagnostic ReinstatementNotTrusted(string ruleKey) => Decided(
        PlanDiagnosticKind.ReinstatementNotTrusted, ruleKey, "The right's latest reinstatement cannot be relied on, so nobody can say which of its renewal periods count. The rule plans nothing for it.");

    /// <summary>A reinstated right with renewal rows of a design item (task 405d): for review.</summary>
    internal static PlanDiagnostic ReinstatementDesignItems(string ruleKey) => Decided(
        PlanDiagnosticKind.ReinstatementDesignItems, ruleKey, "The right was reinstated and has renewal periods of design items. The engine plans one series per right, so the rule plans nothing for it.");

    /// <summary>
    /// A later Task that is not planned, because its block is not open and a person left out a Task of it: information only. The kind says all there is
    /// to say, so there is no message.
    /// </summary>
    internal static PlanDiagnostic LeftOutByPerson(string ruleKey, string memberKey) => new()
    {
        Kind = PlanDiagnosticKind.LeftOutByPerson,
        Message = string.Empty,
        RuleKey = ruleKey,
        MemberKey = memberKey,
        MissingFacts = [],
    };

    private static PlanDiagnostic Decided(PlanDiagnosticKind kind, string ruleKey, string message) => new()
    {
        Kind = kind,
        Message = message,
        RuleKey = ruleKey,
        MissingFacts = [],
    };

    internal static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);

    internal static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
