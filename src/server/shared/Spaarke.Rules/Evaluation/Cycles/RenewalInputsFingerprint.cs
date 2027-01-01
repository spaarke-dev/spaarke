using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Evaluation.Cycles;

/// <summary>
/// The recorded outcome of a renewal row, for the fingerprint, as the reader worked it out. "No row" and "an open row with no outcome" are one
/// value: a run writes the open row itself. The two outcomes a run can cause on its own period have values of their own, because the outcome
/// column alone does not say who decided.
/// </summary>
public enum RenewalPeriodOutcome
{
    /// <summary>There is no row at the id, or a row with no outcome.</summary>
    NoOutcome,

    /// <summary>Paid.</summary>
    Paid,

    /// <summary>Paid by another channel, recorded by a person.</summary>
    PaidOtherChannel,

    /// <summary>Paid by another channel, set by the period's writer when it created the row: a run's own effect.</summary>
    PaidOtherChannelAtCreation,

    /// <summary>Not payable.</summary>
    NotPayable,

    /// <summary>Abandoned by a person's own decision, and the value whenever the reader cannot confirm <see cref="StandingAbandoned"/>.</summary>
    Abandoned,

    /// <summary>
    /// Abandoned under the client's do-not-renew instruction, by the intact standing record the period's writer causes, while that instruction
    /// stands: a run's own effect.
    /// </summary>
    StandingAbandoned,

    /// <summary>Lapsed.</summary>
    Lapsed,

    /// <summary>Cancelled.</summary>
    Cancelled,

    /// <summary>On hold.</summary>
    OnHold,

    /// <summary>Not paid: the period was not paid in time. Recorded, as an abandoned one is, and no payment (task 405ah).</summary>
    NotPaid,
}

/// <summary>One trusted renewal row of the right. A class: no culture-sensitive PrintMembers.</summary>
/// <param name="period">The period the row's own id encodes.</param>
/// <param name="lastPeriodCovered">The last period it covers (a block payment covers several); the period itself otherwise.</param>
/// <param name="outcome">Its outcome; null when it has a value the caller does not know.</param>
public sealed class RenewalHistoryEntry(int period, int lastPeriodCovered, RenewalPeriodOutcome? outcome)
{
    /// <summary>The period.</summary>
    public int Period { get; } = period;

    /// <summary>The last period it covers.</summary>
    public int LastPeriodCovered { get; } = lastPeriodCovered;

    /// <summary>The outcome.</summary>
    public RenewalPeriodOutcome? Outcome { get; } = outcome;
}

/// <summary>
/// A right's renewal history as the reader states it: its trusted rows (none of them is "no history"), or that it cannot be relied on. A class: no
/// culture-sensitive PrintMembers.
/// </summary>
public sealed class RenewalHistory
{
    private RenewalHistory(IReadOnlyList<RenewalHistoryEntry>? rows) => Rows = rows;

    /// <summary>
    /// The source says the history cannot be relied on (the fact document leaves <c>renewal</c> out and names it in <c>unavailableFacts</c>). A
    /// known state with a fingerprint of its own, not a read that failed.
    /// </summary>
    public static RenewalHistory Unreadable { get; } = new(null);

    /// <summary>The trusted rows; null when the history is <see cref="Unreadable"/>.</summary>
    public IReadOnlyList<RenewalHistoryEntry>? Rows { get; }

    /// <summary>The history with these trusted rows, open ones included; empty when the right has none.</summary>
    public static RenewalHistory Of(IReadOnlyList<RenewalHistoryEntry> rows) => new(rows ?? throw new ArgumentNullException(nameof(rows)));
}

/// <summary>What the caller hands to <see cref="RenewalInputsFingerprint.Compute"/>: plain values it has already read. A class: no culture-sensitive PrintMembers.</summary>
public sealed class RenewalFingerprintInput
{
    /// <summary>The renewal slot.</summary>
    public required string Slot { get; init; }

    /// <summary>The content hash of the release the plan is made from (<see cref="ContentHash"/>: <c>sha256:</c> and 64 digits).</summary>
    public required string ReleaseContentHash { get; init; }

    /// <summary>
    /// The period the fingerprint is for: the period the plan was made for, also when today's plan is about another one. Null when no period is
    /// expected; <see cref="PeriodOutcome"/> is then not read, nor when the history is <see cref="RenewalHistory.Unreadable"/>.
    /// </summary>
    public required int? Period { get; init; }

    /// <summary>
    /// The right's facts, all of them, as the resolver reads them now. The function picks the ones that count
    /// (<see cref="RenewalInputsFingerprint.Facts"/>).
    /// </summary>
    public required FactSnapshot Facts { get; init; }

    /// <summary>
    /// The date the evaluated Action records on the right, with the fact it records (<c>asset.dates.grant</c>): it replaces the stored one, as the
    /// evaluator's milestone overlay does. Null when the caller evaluates no such Action (the check reads the stored date).
    /// </summary>
    public required RenewalMilestoneDate? RecordedDate { get; init; }

    /// <summary>The outcome of the row at <see cref="Period"/>'s own id; null when it could not be read or has a value the caller does not know.</summary>
    public required RenewalPeriodOutcome? PeriodOutcome { get; init; }

    /// <summary>
    /// Every trusted row of the right, or <see cref="RenewalHistory.Unreadable"/>; null when the read failed. The function leaves
    /// <see cref="Period"/>'s own row out, so what a run did to its own period does not count twice.
    /// </summary>
    public required RenewalHistory? History { get; init; }

    /// <summary>
    /// True when the source says the parent's payment history cannot be relied on (the document names <c>parent.lastPaidPeriod</c> in
    /// <c>unavailableFacts</c>): it then counts as "unreadable", not as a fact that could not be read.
    /// </summary>
    public required bool ParentHistoryUnreadable { get; init; }

    /// <summary>
    /// The planner whose fingerprint this one is compared with; this build's when none is said. The value of a planner before
    /// <see cref="RenewalInputsFingerprint.NotPayablePlanner"/> has no line for the not payable periods, and one before
    /// <see cref="RenewalInputsFingerprint.FirstFilingPlanner"/> none for the facts that count since (<see cref="RenewalFactDecision.CountsFrom"/>), so the
    /// comparison with one has none either: such a run is told apart by its planner number, not as a right that changed.
    /// </summary>
    public int PlannerNumber { get; init; } = RenewalInputsFingerprint.PlannerNumber;
}

/// <summary>A date a milestone Action records on the right. A class: no culture-sensitive PrintMembers.</summary>
/// <param name="fact">The fact it records (<c>asset.dates.grant</c>).</param>
/// <param name="date">The Action's base date.</param>
public sealed class RenewalMilestoneDate(string fact, LocalDate date)
{
    /// <summary>The fact it records.</summary>
    public string Fact { get; } = fact ?? throw new ArgumentNullException(nameof(fact));

    /// <summary>The date.</summary>
    public LocalDate Date { get; } = date;
}

/// <summary>A fingerprint, or the input that kept it from being computed. Never both, never neither.</summary>
public sealed class RenewalFingerprint
{
    private RenewalFingerprint(string? value, string? notReadable)
    {
        Value = value;
        NotReadable = notReadable;
    }

    /// <summary>32 lower-case hexadecimal digits; null when it was not computed.</summary>
    public string? Value { get; }

    /// <summary>
    /// The input that is missing or cannot be read (a fact name, <c>slot</c>, <c>releaseContentHash</c>, <c>period</c>, <c>periodOutcome</c> or <c>history</c>); null when the
    /// fingerprint was computed. A caller treats it as a fault to retry, never as "the same" or as "changed".
    /// </summary>
    public string? NotReadable { get; }

    internal static RenewalFingerprint Of(string value) => new(value, null);

    internal static RenewalFingerprint NotComputed(string input) => new(null, input);
}

/// <summary>Whether a fact counts in the fingerprint, and why not when it does not.</summary>
public sealed class RenewalFactDecision
{
    private RenewalFactDecision(FactKind? kind, string? notAnInputBecause, bool plannerMayRead, int? countsFrom = null)
    {
        Kind = kind;
        NotAnInputBecause = notAnInputBecause;
        PlannerMayRead = plannerMayRead;
        CountsFrom = countsFrom;
    }

    /// <summary>True when the fact counts.</summary>
    public bool IsInput => Kind is not null;

    /// <summary>The kind of value the fact holds when it is not null; null when the fact does not count.</summary>
    public FactKind? Kind { get; }

    /// <summary>Why the fact does not count; null when it does.</summary>
    public string? NotAnInputBecause { get; }

    /// <summary>True for the few facts the planner itself reads although they do not count. No rule may read one.</summary>
    public bool PlannerMayRead { get; }

    /// <summary>
    /// The first planner whose fingerprints count the fact; null when every planner's do. Such a fact has a line only when it is not null, so the value of a
    /// right without one is the one it always was. A document that leaves it out is still a missing input.
    /// </summary>
    public int? CountsFrom { get; }

    internal static RenewalFactDecision Input(FactKind kind, int? countsFrom = null) => new(kind, null, false, countsFrom);

    internal static RenewalFactDecision NotAnInput(string because, bool plannerMayRead = false) => new(null, because, plannerMayRead);
}

/// <summary>A fact a renewal rule reads and the fingerprint does not count (<see cref="RenewalInputsFingerprint.NotCounted"/>). A class: no culture-sensitive PrintMembers.</summary>
/// <param name="ruleKey">The rule that reads it.</param>
/// <param name="fact">The fact's name; never its value.</param>
public sealed class RenewalFactNotCounted(string ruleKey, string fact)
{
    /// <summary>The rule that reads it.</summary>
    public string RuleKey { get; } = ruleKey ?? throw new ArgumentNullException(nameof(ruleKey));

    /// <summary>The fact's name.</summary>
    public string Fact { get; } = fact ?? throw new ArgumentNullException(nameof(fact));
}

/// <summary>
/// A fingerprint of everything that can change the renewal plan of one slot of a right (task 405k; uac-r2 ruling 2026-12-22). Two equal
/// fingerprints mean the inputs are the same; the plan is the same when the planner is too (<see cref="PlannerNumber"/>). Then a stored plan may be
/// used again and an evaluation that settled nothing is not repeated.
/// </summary>
/// <remarks>
/// <para><b>What counts.</b> <see cref="Facts"/> decides it for every fact of the IP fact contract: an input, or not an input and why. Besides the
/// facts: the slot, the release content hash, the period, the outcome of the row at the period's own id (a row corrected to not payable or
/// cancelled changes the plan and no history fact shows it), and the trusted rows of the OTHER periods: their last recorded, last paid and lowest open
/// period (the planner plans an open period before any later one), and their last not payable period (it plans the one after it; task 405ad).</para>
/// <para><b>What counts only when it is there.</b> <see cref="WhenPresent"/>: the facts of the right's reinstatement that decide its plan (contract 1.9.0; task
/// 405d). The contract leaves them out for a right that was never reinstated; its text then has no line for them, so its value is the one it always was. The
/// lowest open and the last not payable period of the other rows have a line only when there is one, and so have the facts that count since a later planner
/// (<see cref="RenewalFactDecision.CountsFrom"/>): the parent's filing date, the entry date and the first application (task 405ak), whose
/// level each standing instruction is (task 405ap), and whether priority is claimed (task 405am).</para>
/// <para><b>What never counts.</b> Today's date, and a run's own effects. Raising a period opens its row, so "no row" equals "an open row with no
/// outcome", and <c>asset.renewal.openPeriodNumber</c>, which would name that row, is replaced by the lowest open period of the other rows. The writer may record that period as paid by another channel, or as abandoned
/// under the standing instruction, so both equal "no outcome", and the two history facts, which would include that row, are replaced by the
/// history of the other periods. It also sets the right's next renewal date, so <c>asset.dates.nextRenewal</c> is left out; that holds only
/// while nothing plans from it.</para>
/// <para><b>Not the Action.</b> The Action a plan was made from (its type, base date and right) is not an input: a right with no Action has a
/// fingerprint too, and all Actions of one right give the same one. A caller that must know compares the Action beside it.</para>
/// <para><b>Enforced by</b> <c>RenewalInputsFingerprintTests</c>: a fact in the contract, read by a renewal rule or read by the planner, with no
/// decision here fails the test; so does a rule that reads a fact decided "not an input", <c>asset.dates.nextRenewal</c> among them. The rules are those
/// of every committed release and every rule folder. For a release this build's tests did not see, <see cref="NotCounted"/> asks the same question of the
/// rules as they are used, and a caller treats an answer as "cannot be compared".</para>
/// <para><b>History that cannot be relied on.</b> The reader states it (<see cref="RenewalHistory.Unreadable"/>, and
/// <see cref="RenewalFingerprintInput.ParentHistoryUnreadable"/> for the parent's). It is a value of its own: not "no history", and not "not
/// computed".</para>
/// <para><b>Not computed.</b> A missing or unreadable input gives no value and names the input. So does a reinstatement the document names in
/// <c>unavailableFacts</c>: a right whose reinstatement is not trusted never gets the value of one without. The value is never made from part of the
/// inputs.</para>
/// </remarks>
public static class RenewalInputsFingerprint
{
    /// <summary>The number of hexadecimal digits of a fingerprint.</summary>
    public const int Length = 32;

    /// <summary>
    /// Which renewal planner this build has. Raised by one whenever the plan of some right can come out differently for the same inputs. A caller stores it
    /// beside the fingerprint, never inside it: the fingerprint says what the inputs were, this number says which planner made the plan. A plan is the
    /// same only when both are equal.
    /// </summary>
    /// <remarks>
    /// <para><b>Enforced by</b> <c>RenewalPlannerPairTests</c>: the plans of fixed cases have a pinned hash for each number. <b>The limit</b>: a change of
    /// the planner that none of those cases shows is not caught; whoever makes one adds a case and raises the number.</para>
    /// <para><b>Not the engine version</b> of a plan (<c>OutcomePlan.EngineVersion</c>): that stamp is the same in every build and does not identify one.</para>
    /// </remarks>
    public const int PlannerNumber = 9;

    /// <summary>The first planner that plans after a not payable period, and the first whose fingerprints have a line for it (task 405ad).</summary>
    internal const int NotPayablePlanner = 4;

    /// <summary>
    /// The first planner that can count a period from the parent's filing date or the first application's, and the first whose fingerprints count these facts
    /// and the date of the national phase entry (task 405ak). No plan of an earlier one that can be compared was made from any of them.
    /// </summary>
    internal const int FirstFilingPlanner = 5;

    /// <summary>
    /// The first planner that asks whose level each standing instruction is and ends the walk at a parent or family level that starts after period 1
    /// (<see cref="InstructionWalk"/>), and the first whose fingerprints count the source of each level (task 405ap). A plan of an earlier one can rest on such a level, so no
    /// period is raised from it.
    /// </summary>
    public const int InstructionSourcePlanner = 8;

    /// <summary>
    /// The first planner whose fingerprints count whether priority is claimed (task 405am, S6). No plan of an earlier one that can be compared was made from it.
    /// </summary>
    internal const int PriorityClaimPlanner = 9;

    /// <summary>
    /// The number of the canonical text a fingerprint is made from; it heads the text. Raised when the text changes, which changes every fingerprint: two
    /// fingerprints with different numbers cannot be compared at all. A caller stores it beside the fingerprint.
    /// </summary>
    public const int TextFormat = 2;

    private const string ParentPaidFact = "asset.parent.lastPaidPeriod";
    private const string Below = "asset.renewalInstruction.belowFromPeriod";
    private const string BelowTwice = Below + ".belowFromPeriod";
    private static readonly FactValue Unreadable = FactValue.OfText("UNREADABLE");

    private static readonly Regex FactName = new(@"^(asset|derived|action)\.[A-Za-z0-9_.]+\z", RegexOptions.CultureInvariant);

    private const string Reinstatement = "asset.renewal.reinstatement";
    private const string NotRead = "no renewal rule reads it";
    private const string OnlyWhenPresent = "it counts, but only for a reinstated right (WhenPresent): a right without one has no such fact";
    private const string OwnHistory = "it includes the period's own row, which a run may write; the history of the other periods counts instead";
    private const string Holder = "an object that may be null: its members are decided one by one";

    /// <summary>The decision for every fact of the IP fact contract, by engine fact name.</summary>
    public static IReadOnlyDictionary<string, RenewalFactDecision> Facts { get; } = Decisions();

    /// <summary>
    /// The facts that count only for a right that has them, with the kind of value each holds when it is not null. A document has all of them or none: one
    /// without the others is a missing input. No rule may read one, so <see cref="Facts"/> does not say "input" for them.
    /// </summary>
    public static IReadOnlyDictionary<string, FactKind> WhenPresent { get; } = new SortedDictionary<string, FactKind>(StringComparer.Ordinal)
    {
        [CyclePlanner.DesignItemRowsFact] = FactKind.Boolean,
        [CyclePlanner.ReinstatedOnFact] = FactKind.Date,
        [CyclePlanner.SkippedThroughFact] = FactKind.Integer,
    };

    /// <summary>The fingerprint of <paramref name="input"/>, or the input that could not be read.</summary>
    public static RenewalFingerprint Compute(RenewalFingerprintInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Slot))
        {
            return RenewalFingerprint.NotComputed("slot");
        }

        if (!ContentHash.IsWellFormed(input.ReleaseContentHash))
        {
            return RenewalFingerprint.NotComputed("releaseContentHash");
        }

        if (input.Period < 1)
        {
            return RenewalFingerprint.NotComputed("period");
        }

        if (input.History is not { } history)
        {
            return RenewalFingerprint.NotComputed("history");
        }

        var readsPeriod = input.Period is not null && history.Rows is not null;
        if (readsPeriod && !(input.PeriodOutcome is { } outcome && Enum.IsDefined(outcome)))
        {
            return RenewalFingerprint.NotComputed("periodOutcome");
        }

        if (history.Rows is { } rows
            && rows.Any(row => row.Period < 1 || row.LastPeriodCovered < row.Period || !(row.Outcome is { } known && Enum.IsDefined(known))))
        {
            return RenewalFingerprint.NotComputed("history");
        }

        if (input.RecordedDate is { } recorded
            && !(Facts.TryGetValue(recorded.Fact, out var decided) && decided.Kind == FactKind.Date && !(decided.CountsFrom > input.PlannerNumber)))
        {
            // It records a date nobody decided on: the plan may have changed in a way this text would not show.
            return RenewalFingerprint.NotComputed(recorded.Fact);
        }

        if (input.Facts.TryGet(CyclePlanner.UnavailableFact, out var named) && named.Codes is { } codes && codes.Contains(CyclePlanner.ReinstatementUnavailable, StringComparer.Ordinal))
        {
            return RenewalFingerprint.NotComputed(Reinstatement);
        }

        var text = new StringBuilder("renewal-inputs/").Append(TextFormat.ToString(CultureInfo.InvariantCulture)).Append('\n');
        Line(text, "slot", FactValue.OfText(input.Slot));
        Line(text, "releaseContentHash", FactValue.OfText(input.ReleaseContentHash));
        var others = history.Rows?.Where(row => row.Period != input.Period).ToList();
        Line(text, "period", Number(input.Period));
        Line(text, "periodOutcome", !readsPeriod ? FactValue.Null : FactValue.OfText(WithoutOwnEffect(input.PeriodOutcome!.Value).ToString()));
        Line(text, "history.lastRecordedPeriod", others is null ? Unreadable : Number(Last(others, IsRecorded)));
        Line(text, "history.lastPaidPeriod", others is null ? Unreadable : Number(Last(others, IsPaid)));
        if (others?.Where(row => IsOpen(row.Outcome!.Value)).Min(row => (int?)row.Period) is { } open)
        {
            // Written only when there is one, so the value of a right without one does not depend on this line.
            Line(text, "history.lowestOpenPeriod", Number(open));
        }

        if (input.PlannerNumber >= NotPayablePlanner && others is not null && Last(others, IsNotPayable) is { } notPayable)
        {
            // The same: one line, only when there is one.
            Line(text, "history.lastNotPayablePeriod", Number(notPayable));
        }

        foreach (var (name, decision) in Facts)
        {
            if (decision.Kind is not { } kind || decision.CountsFrom > input.PlannerNumber)
            {
                continue;
            }

            if (input.ParentHistoryUnreadable && name == ParentPaidFact)
            {
                Line(text, name, Unreadable);
                continue;
            }

            var value = input.RecordedDate is { } overlay && string.Equals(overlay.Fact, name, StringComparison.Ordinal)
                ? FactValue.OfDate(overlay.Date)
                : Read(input.Facts, name);
            if (value is null || (value.Kind != FactKind.Null && value.Kind != kind))
            {
                return RenewalFingerprint.NotComputed(name);
            }

            if (decision.CountsFrom is null || value.Kind != FactKind.Null)
            {
                Line(text, name, value);
            }
        }

        if (WhenPresent.Keys.Any(name => input.Facts.TryGet(name, out _)))
        {
            foreach (var (name, kind) in WhenPresent)
            {
                if (!input.Facts.TryGet(name, out var value) || (value.Kind != FactKind.Null && value.Kind != kind))
                {
                    return RenewalFingerprint.NotComputed(name);
                }

                Line(text, name, value);
            }
        }

        return RenewalFingerprint.Of(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..Length]);
    }

    /// <summary>
    /// The first fact read by a cycle rule of <paramref name="slot"/> that the fingerprint does not count, with that rule's key; null when all of them count.
    /// Every rule and version of the slot is asked, <paramref name="plannedBy"/> first: they decide together which one plans a period. An Action's own date
    /// that a cycle counts from (<c>action.baseDate</c>) is no fact of the right, so it does not count either.
    /// </summary>
    /// <param name="rules">The release's rules.</param>
    /// <param name="slot">The renewal slot.</param>
    /// <param name="plannedBy">The key of the rule that planned the period.</param>
    public static RenewalFactNotCounted? NotCounted(IEnumerable<CompiledRule> rules, string slot, string plannedBy)
    {
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var rule in rules
                     .Where(rule => rule.Document.RuleType == RuleType.CycleSchedule && string.Equals(rule.Document.Slot, slot, StringComparison.Ordinal))
                     .OrderBy(rule => string.Equals(rule.Document.RuleKey, plannedBy, StringComparison.Ordinal) ? 0 : 1)
                     .ThenBy(rule => rule.Document.RuleKey, StringComparer.Ordinal).ThenBy(rule => rule.Document.Version))
        {
            if (FactsOf(rule.Document).FirstOrDefault(name => !(Facts.TryGetValue(name, out var decision) && decision.IsInput)) is { } fact)
            {
                return new RenewalFactNotCounted(rule.Document.RuleKey, fact);
            }
        }

        return null;
    }

    /// <summary>Every fact <paramref name="rule"/> names, anywhere in it: a match test, the cycle's base, its stop or its governing date. Ordinal order.</summary>
    public static IReadOnlyCollection<string> FactsOf(RuleDocument rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(CanonicalJson.Serialize(rule));
        Walk(document.RootElement);
        return found;

        void Walk(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var member in value.EnumerateObject())
                    {
                        Walk(member.Value);
                    }

                    if (value.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String && kind.ValueEquals("actionBaseDate"))
                    {
                        found.Add("action.baseDate");
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in value.EnumerateArray())
                    {
                        Walk(item);
                    }

                    break;
                case JsonValueKind.String when value.GetString() is { } text && FactName.IsMatch(text):
                    found.Add(text);
                    break;
            }
        }
    }

#pragma warning disable CS8524 // Unnamed enum values only: Compute refuses them. A new member does not build (CS8509) until each reader below names it (task 405ah).
    /// <summary>What the period's writer itself can record on the period it raises is no outcome; every other outcome is a value of its own.</summary>
    private static RenewalPeriodOutcome WithoutOwnEffect(RenewalPeriodOutcome outcome) => outcome switch
    {
        RenewalPeriodOutcome.PaidOtherChannelAtCreation or RenewalPeriodOutcome.StandingAbandoned => RenewalPeriodOutcome.NoOutcome,
        RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel or RenewalPeriodOutcome.NotPayable or RenewalPeriodOutcome.Abandoned
            or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.Cancelled or RenewalPeriodOutcome.OnHold or RenewalPeriodOutcome.NotPaid => outcome,
    };

    private static bool IsPaid(RenewalPeriodOutcome outcome) => outcome switch
    {
        RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel or RenewalPeriodOutcome.PaidOtherChannelAtCreation => true,
        RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.NotPayable or RenewalPeriodOutcome.Abandoned or RenewalPeriodOutcome.StandingAbandoned
            or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.Cancelled or RenewalPeriodOutcome.OnHold or RenewalPeriodOutcome.NotPaid => false,
    };

    // As the fact read model counts it: paid, abandoned in any way, or not paid. A not payable period is no record and has its own line; a cancelled one counts for nothing.
    private static bool IsRecorded(RenewalPeriodOutcome outcome) => outcome switch
    {
        RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel or RenewalPeriodOutcome.PaidOtherChannelAtCreation
            or RenewalPeriodOutcome.Abandoned or RenewalPeriodOutcome.StandingAbandoned or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.NotPaid => true,
        RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.NotPayable or RenewalPeriodOutcome.Cancelled or RenewalPeriodOutcome.OnHold => false,
    };

    private static bool IsNotPayable(RenewalPeriodOutcome outcome) => outcome switch
    {
        RenewalPeriodOutcome.NotPayable => true,
        RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel or RenewalPeriodOutcome.PaidOtherChannelAtCreation
            or RenewalPeriodOutcome.Abandoned or RenewalPeriodOutcome.StandingAbandoned or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.Cancelled
            or RenewalPeriodOutcome.OnHold or RenewalPeriodOutcome.NotPaid => false,
    };

    // As the fact read model counts it (asset.renewal.openPeriodNumber): no outcome yet, or on hold.
    private static bool IsOpen(RenewalPeriodOutcome outcome) => outcome switch
    {
        RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.OnHold => true,
        RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel or RenewalPeriodOutcome.PaidOtherChannelAtCreation or RenewalPeriodOutcome.NotPayable
            or RenewalPeriodOutcome.Abandoned or RenewalPeriodOutcome.StandingAbandoned or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.Cancelled
            or RenewalPeriodOutcome.NotPaid => false,
    };
#pragma warning restore CS8524

    private static int? Last(IEnumerable<RenewalHistoryEntry> rows, Func<RenewalPeriodOutcome, bool> counts) =>
        rows.Where(row => counts(row.Outcome!.Value)).Select(row => (int?)row.LastPeriodCovered).Max();

    private static FactValue Number(int? value) => value is { } number ? FactValue.OfInteger(number) : FactValue.Null;

    /// <summary>The fact, null when the snapshot does not hold it. A member of an object the contract gives as null is null, not missing.</summary>
    private static FactValue? Read(FactSnapshot facts, string name)
    {
        if (facts.TryGet(name, out var value))
        {
            return value;
        }

        for (var dot = name.LastIndexOf('.'); dot > 0; dot = name.LastIndexOf('.', dot - 1))
        {
            if (facts.TryGet(name[..dot], out var holder))
            {
                return holder.Kind == FactKind.Null ? FactValue.Null : null;
            }
        }

        return null;
    }

    // One line per input: name, kind, length and value, so no two different inputs can give one text.
    private static void Line(StringBuilder text, string name, FactValue value)
    {
        text.Append(name).Append('=');
        var plain = value.Kind switch
        {
            FactKind.Null => null,
            FactKind.Text => value.Text,
            FactKind.Integer => value.Integer!.Value.ToString(CultureInfo.InvariantCulture),
            FactKind.Boolean => value.Boolean!.Value ? "true" : "false",
            FactKind.Date => LocalDatePattern.Iso.Format(value.Date!.Value),
            _ => string.Join('\u001f', value.Codes!),
        };
        if (plain is null)
        {
            text.Append("null\n");
            return;
        }

        text.Append(value.Kind.ToString()).Append(':').Append(plain.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(plain).Append('\n');
    }

    private static SortedDictionary<string, RenewalFactDecision> Decisions()
    {
        var facts = new SortedDictionary<string, RenewalFactDecision>(StringComparer.Ordinal)
        {
            // What the rules match on.
            ["asset.office.st3Code"] = RenewalFactDecision.Input(FactKind.Text),
            ["asset.ipType"] = RenewalFactDecision.Input(FactKind.Text),
            ["asset.filingType.code"] = RenewalFactDecision.Input(FactKind.Text),
            ["asset.filingType.routeCode"] = RenewalFactDecision.Input(FactKind.Text),
            ["asset.entitySize"] = RenewalFactDecision.Input(FactKind.Text),

            // Where the right is: the start stages, and whether it is open at all.
            ["asset.status.lifecycle"] = RenewalFactDecision.Input(FactKind.Text),
            ["asset.status.stageCode"] = RenewalFactDecision.Input(FactKind.Text),

            // The dates a cycle counts from.
            ["asset.dates.grant"] = RenewalFactDecision.Input(FactKind.Date),
            ["asset.dates.registration"] = RenewalFactDecision.Input(FactKind.Date),
            ["asset.dates.filing"] = RenewalFactDecision.Input(FactKind.Date),
            ["asset.dates.earliestPriority"] = RenewalFactDecision.Input(FactKind.Date),

            // The Action that records it starts the series of a right that came through the PCT; no period is counted from it.
            ["asset.dates.nationalPhaseEntry"] = RenewalFactDecision.Input(FactKind.Date, FirstFilingPlanner),

            // The parent, where a rule reads it (reissues count from the original patent and its paid fees; a PCT entry or a validation from the parent's filing).
            ["asset.parent.dates.grant"] = RenewalFactDecision.Input(FactKind.Date),
            ["asset.parent.dates.filing"] = RenewalFactDecision.Input(FactKind.Date, FirstFilingPlanner),
            ["asset.parent.filingTypeCode"] = RenewalFactDecision.Input(FactKind.Text),
            [ParentPaidFact] = RenewalFactDecision.Input(FactKind.Integer),

            // The first application, above the parent: a national part of a European patent that came through the PCT counts from it (task 405ak).
            [IpFactDocument.FirstApplicationFilingTypeFact] = RenewalFactDecision.Input(FactKind.Text, FirstFilingPlanner),
            [IpFactDocument.FirstApplicationFilingDateFact] = RenewalFactDecision.Input(FactKind.Date, FirstFilingPlanner),

            // Whether priority is claimed: a PCT entry's rules take the right by it, and no period is counted from it (contract 1.14.0; task 405am).
            ["asset.priorityClaim.code"] = RenewalFactDecision.Input(FactKind.Text, PriorityClaimPlanner),

            // The client's scope and standing instruction.
            ["asset.renewalScope.code"] = RenewalFactDecision.Input(FactKind.Text),
            ["asset.renewalInstruction.code"] = RenewalFactDecision.Input(FactKind.Text),
            ["asset.renewalInstruction.fromPeriod"] = RenewalFactDecision.Input(FactKind.Integer),
            ["asset.renewalInstruction.serviceStartDate"] = RenewalFactDecision.Input(FactKind.Date),
            ["asset.renewalInstruction.source"] = RenewalFactDecision.Input(FactKind.Text, InstructionSourcePlanner),

            // The next levels up, for the periods before a level's own from-period (contract 1.6.0): right, parent, family, so two below the first.
            // The planner and IP decide a period by them (task 405f).
            [Below] = RenewalFactDecision.NotAnInput(Holder, plannerMayRead: true),
            [Below + ".code"] = RenewalFactDecision.Input(FactKind.Text),
            [Below + ".fromPeriod"] = RenewalFactDecision.Input(FactKind.Integer),
            [Below + ".serviceStartDate"] = RenewalFactDecision.Input(FactKind.Date),
            [Below + ".source"] = RenewalFactDecision.Input(FactKind.Text, InstructionSourcePlanner),
            [BelowTwice] = RenewalFactDecision.NotAnInput(Holder, plannerMayRead: true),
            [BelowTwice + ".code"] = RenewalFactDecision.Input(FactKind.Text),
            [BelowTwice + ".fromPeriod"] = RenewalFactDecision.Input(FactKind.Integer),
            [BelowTwice + ".serviceStartDate"] = RenewalFactDecision.Input(FactKind.Date),
            [BelowTwice + ".source"] = RenewalFactDecision.Input(FactKind.Text, InstructionSourcePlanner),
            [BelowTwice + ".belowFromPeriod"] = RenewalFactDecision.NotAnInput("the contract has three levels, so it is always null"),
            ["asset.renewalInstruction.endedBy"] = RenewalFactDecision.NotAnInput("it follows from the source and the from-period of each level, which count"),

            // The trusted recorded history counts, but not from these three facts.
            ["asset.renewal.lastRecordedPeriod"] = RenewalFactDecision.NotAnInput(OwnHistory, plannerMayRead: true),
            ["asset.renewal.lastPaidPeriod"] = RenewalFactDecision.NotAnInput(OwnHistory, plannerMayRead: true),
            [CyclePlanner.LastNotPayableFact] = RenewalFactDecision.NotAnInput(OwnHistory, plannerMayRead: true),

            // A run's own effects.
            ["asset.renewal.openPeriodNumber"] = RenewalFactDecision.NotAnInput("raising a period opens its row, so it is a run's own effect; the lowest open period of the other rows counts instead", plannerMayRead: true),
            ["asset.dates.nextRenewal"] = RenewalFactDecision.NotAnInput("raising a period sets it, so it is a run's own effect; this holds only while nothing plans from it"),
            ["asset.dates.filingBasis"] = RenewalFactDecision.NotAnInput("Says where the filing date comes from; the date itself counts."),

            // The right's reinstatement (contract 1.9.0; task 405d): what decides the plan counts when it is there, the rest of the record does not.
            [CyclePlanner.SkippedThroughFact] = RenewalFactDecision.NotAnInput(OnlyWhenPresent, plannerMayRead: true),
            [CyclePlanner.ReinstatedOnFact] = RenewalFactDecision.NotAnInput(OnlyWhenPresent, plannerMayRead: true),
            [CyclePlanner.DesignItemRowsFact] = RenewalFactDecision.NotAnInput(OnlyWhenPresent, plannerMayRead: true),
            [Reinstatement + ".recordId"] = RenewalFactDecision.NotAnInput("it names the record; the limit and the day say what the record changes"),
            [Reinstatement + ".lapsedPeriod"] = RenewalFactDecision.NotAnInput("the limit counts instead: it covers the lapsed periods of every reinstatement of the right"),
            [Reinstatement + ".lapsedPeriodOpen"] = RenewalFactDecision.NotAnInput("no plan is made for a period at or below the limit, open or not"),
            [Reinstatement] = RenewalFactDecision.NotAnInput(Holder),

            // It names what the document leaves out: the reader states an unreadable history from it, a reinstatement it names gives no value, and any other
            // missing input is not computed.
            [CyclePlanner.UnavailableFact] = RenewalFactDecision.NotAnInput("a counted fact it names is missing, its history is stated unreadable by the reader, or nothing is computed", plannerMayRead: true),

            // The planner asks whether these objects are null.
            ["asset.parent"] = RenewalFactDecision.NotAnInput(Holder, plannerMayRead: true),
            ["asset.renewal"] = RenewalFactDecision.NotAnInput(Holder, plannerMayRead: true),
            ["asset.family"] = RenewalFactDecision.NotAnInput(Holder),
            ["asset.filingType"] = RenewalFactDecision.NotAnInput(Holder),
            ["asset.office"] = RenewalFactDecision.NotAnInput(Holder),
        };

        // Facts of the contract no renewal rule reads. A rule that starts to read one fails the pinning test until its line moves up.
        foreach (var name in new[]
        {
            "asset.claimsCount",
            "asset.classes",
            "asset.dates.allowance",
            "asset.dates.designation",
            "asset.dates.expiry",
            "asset.dates.publication",
            "asset.designItems",
            "asset.designations",
            "asset.family.clientId",
            "asset.family.earliestPriorityDate",
            "asset.family.firstFilingRightId",
            "asset.family.id",
            "asset.filingType.filingKindCode",
            "asset.filingType.id",
            "asset.filingType.subtypeCode",
            "asset.kindOfMark",
            "asset.language",
            "asset.links",
            "asset.linksPending",
            "asset.markForm",
            "asset.numbers.applicationNormalised",
            "asset.numbers.identityDiscriminator",
            "asset.numbers.identityNumber",
            "asset.numbers.internationalNormalised",
            "asset.numbers.publicationNormalised",
            "asset.numbers.registrationNormalised",
            "asset.office.id",
            "asset.office.kind",
            "asset.office.maxClassesPerApplication",
            "asset.office.oneClassPerApplication",
            "asset.office.oneDesignPerApplication",
            "asset.office.treaties",
            "asset.parent.dates.earliestPriority",
            "asset.parent.dates.publication",
            "asset.parent.dates.registration",
            "asset.parent.lastPaidOn",
            "asset.parent.lifecycle",
            "asset.parent.officeSt3Code",
            "asset.parent.rightId",
            "asset.parent.routeCode",
            "asset.parent.stageCode",
            "asset.parentChain",
            "asset.parentChain.earliestFilingDate",
            "asset.parties.annuityProviderId",
            "asset.parties.currentOwnership",
            "asset.planning.approvedById",
            "asset.planning.approvedByKind",
            "asset.planning.approvedOn",
            "asset.planning.filingBatchId",
            "asset.planning.targetFilingDate",
            "asset.renewal.lastPaidOn",
            "asset.renewalScope.source",
            "asset.status.closedReasonCode",
            "asset.status.closedReasonContinued",
            "asset.status.st27State",
        })
        {
            facts.Add(name, RenewalFactDecision.NotAnInput(NotRead));
        }

        return facts;
    }
}
