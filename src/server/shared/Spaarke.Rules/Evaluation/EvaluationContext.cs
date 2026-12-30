using System.Globalization;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Evaluation;

// The evaluator's inputs (spec FR-03): the Action, the asset facts, the compiled rules, the calendars and parameters, a settings
// snapshot and the as-of date and instant. Every input is a value the host builds; nothing here reads a clock, a file or a store.

/// <summary>What a <see cref="FactValue"/> holds.</summary>
public enum FactKind
{
    /// <summary>The fact was read and is null: unknown, or does not apply (IP fact contract 0.1). Tests read it by their null rule.</summary>
    Null,

    /// <summary>A code or other text.</summary>
    Text,

    /// <summary>An integer.</summary>
    Integer,

    /// <summary>A boolean.</summary>
    Boolean,

    /// <summary>An office-local date.</summary>
    Date,

    /// <summary>A list of codes (for example the offices an Action lists for a family, design 8.6).</summary>
    Codes,
}

/// <summary>
/// One typed fact value. A fact the snapshot does not hold at all is <b>missing</b> (spec FR-03: "cannot evaluate", naming it); a fact
/// it holds as <see cref="FactKind.Null"/> was read and is null, which a test reads by its own null rule (rule schema $defs/test).
/// </summary>
public sealed class FactValue
{
    private FactValue(FactKind kind, string? text, long? integer, bool? boolean, LocalDate? date, IReadOnlyList<string>? codes)
    {
        Kind = kind;
        Text = text;
        Integer = integer;
        Boolean = boolean;
        Date = date;
        Codes = codes;
    }

    /// <summary>The null value.</summary>
    public static FactValue Null { get; } = new(FactKind.Null, null, null, null, null, null);

    /// <summary>What the value holds.</summary>
    public FactKind Kind { get; }

    /// <summary>The text, when <see cref="Kind"/> is <see cref="FactKind.Text"/>.</summary>
    public string? Text { get; }

    /// <summary>The integer, when <see cref="Kind"/> is <see cref="FactKind.Integer"/>.</summary>
    public long? Integer { get; }

    /// <summary>The boolean, when <see cref="Kind"/> is <see cref="FactKind.Boolean"/>.</summary>
    public bool? Boolean { get; }

    /// <summary>The date, when <see cref="Kind"/> is <see cref="FactKind.Date"/>.</summary>
    public LocalDate? Date { get; }

    /// <summary>The codes, in the order given, when <see cref="Kind"/> is <see cref="FactKind.Codes"/>.</summary>
    public IReadOnlyList<string>? Codes { get; }

    /// <summary>A text value.</summary>
    public static FactValue OfText(string text) => new(FactKind.Text, text ?? throw new ArgumentNullException(nameof(text)), null, null, null, null);

    /// <summary>An integer value.</summary>
    public static FactValue OfInteger(long value) => new(FactKind.Integer, null, value, null, null, null);

    /// <summary>A boolean value.</summary>
    public static FactValue OfBoolean(bool value) => new(FactKind.Boolean, null, null, value, null, null);

    /// <summary>A date value.</summary>
    public static FactValue OfDate(LocalDate value) => new(FactKind.Date, null, null, null, value, null);

    /// <summary>A date value, or <see cref="Null"/>.</summary>
    public static FactValue OfDate(LocalDate? value) => value is { } date ? OfDate(date) : Null;

    /// <summary>A list of codes (copied).</summary>
    public static FactValue OfCodes(IEnumerable<string> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        return new(FactKind.Codes, null, null, null, null, codes.ToArray());
    }

    /// <summary>The value as text for a trace (<c>TraceFact.Value</c>): ISO dates, invariant numbers; null for a null fact.</summary>
    public string? ToTraceText() => Kind switch
    {
        FactKind.Text => Text,
        FactKind.Integer => Integer!.Value.ToString(CultureInfo.InvariantCulture),
        FactKind.Boolean => Boolean!.Value ? "true" : "false",
        FactKind.Date => LocalDatePattern.Iso.Format(Date!.Value),
        FactKind.Codes => string.Join(",", Codes!),
        _ => null,
    };
}

/// <summary>One link of the right, as the fact resolver selects it for <c>linkDate</c> anchors (IP fact contract 1.10).</summary>
/// <param name="LinkTypeCode">The link type code (<c>PRIORITY</c>, <c>US_PROVISIONAL_BENEFIT</c>).</param>
/// <param name="Date">The link's date; null when the link has none.</param>
public sealed class LinkFact(string linkTypeCode, LocalDate? date)
{
    /// <summary>The link type code.</summary>
    public string LinkTypeCode { get; } = linkTypeCode ?? throw new ArgumentNullException(nameof(linkTypeCode));

    /// <summary>The link's date, or null.</summary>
    public LocalDate? Date { get; } = date;
}

/// <summary>
/// A snapshot of named facts (<c>asset.*</c>, <c>derived.*</c>, or an Action's <c>action.*</c>), looked up by exact name (ordinal).
/// Immutable; the order facts were given in does not matter.
/// </summary>
public sealed class FactSnapshot
{
    private readonly SortedDictionary<string, FactValue> _facts;

    private FactSnapshot(SortedDictionary<string, FactValue> facts, IReadOnlyList<LinkFact> links)
    {
        _facts = facts;
        Links = links;
    }

    /// <summary>A snapshot with no fact and no link.</summary>
    public static FactSnapshot Empty { get; } = new(new SortedDictionary<string, FactValue>(StringComparer.Ordinal), []);

    /// <summary>The right's links for <c>linkDate</c> anchors, in the order given.</summary>
    public IReadOnlyList<LinkFact> Links { get; }

    /// <summary>The fact names, ordinal order.</summary>
    public IEnumerable<string> Names => _facts.Keys;

    /// <summary>Builds a snapshot. A name given twice is refused.</summary>
    /// <exception cref="ArgumentException">A name is empty or repeats.</exception>
    public static FactSnapshot Create(IEnumerable<KeyValuePair<string, FactValue>> facts, IEnumerable<LinkFact>? links = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var map = new SortedDictionary<string, FactValue>(StringComparer.Ordinal);
        foreach (var (name, value) in facts)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(value);
            if (!map.TryAdd(name, value))
            {
                throw new ArgumentException("The fact '" + name + "' is given twice.", nameof(facts));
            }
        }

        return new FactSnapshot(map, links?.ToArray() ?? []);
    }

    /// <summary>The fact named <paramref name="name"/>; false when the snapshot does not hold it (a missing fact).</summary>
    public bool TryGet(string name, out FactValue value)
    {
        if (_facts.TryGetValue(name, out var found))
        {
            value = found;
            return true;
        }

        value = FactValue.Null;
        return false;
    }
}

/// <summary>The Action a run evaluates: the trigger of new blocks, and the later Action of open blocks (remedies and closes).</summary>
public sealed class EvaluationAction
{
    /// <summary>The Action's id as the host knows it (opaque; hashed into every intent and block id).</summary>
    public required string ActionId { get; init; }

    /// <summary>The Action type code (<c>US.PAT.OA.NONFINAL.MAILED</c>). Rules fire on codes only (FR-06).</summary>
    public required string TypeCode { get; init; }

    /// <summary>The Action's base date (fact <c>action.baseDate</c>).</summary>
    public required LocalDate BaseDate { get; init; }

    /// <summary>
    /// The Action's declared facts, named <c>action.*</c> (<c>action.documentDate</c>, <c>action.receivedDate</c>, a family's
    /// member list). <c>action.baseDate</c> and <c>action.typeCode</c> are built in and need not be repeated.
    /// </summary>
    public FactSnapshot Facts { get; init; } = FactSnapshot.Empty;

    /// <summary>
    /// For a system Action about one block member (the TaskMissed Action of design 8.3, or a completion Action), which member and
    /// which outcome. Null for an Action from outside.
    /// </summary>
    public ActionRegarding? Regarding { get; init; }
}

/// <summary>The block member a system Action is about, and the outcome it records (Missed for TaskMissed).</summary>
public sealed class ActionRegarding
{
    /// <summary>The block id of the member.</summary>
    public required string BlockId { get; init; }

    /// <summary>The member key.</summary>
    public required string MemberKey { get; init; }

    /// <summary>The outcome the Action records for the member.</summary>
    public required ContentCompletionOutcome Outcome { get; init; }
}

/// <summary>
/// A block of the right that is open on the docket (design 6.2): the host lists them so a later Action can close their members
/// (<c>closedByAction</c>, block closing Actions) or add a remedy member (<c>on: action</c>, <c>on: missed</c>). The evaluator reads
/// no Task status: the host decides which blocks are open.
/// </summary>
public sealed class OpenBlock
{
    /// <summary>The block id stamped on its members (<see cref="BlockKeys.BlockId"/> of the creating Action and rule version).</summary>
    public required string BlockId { get; init; }

    /// <summary>The rule key that created the block.</summary>
    public required string RuleKey { get; init; }

    /// <summary>The rule version that created the block: remedies and closes follow that version, not a later one.</summary>
    public required int RuleVersion { get; init; }

    /// <summary>
    /// The base date of the Action that created the block. A remedy activated on a member's outcome or miss reads its
    /// <c>actionBaseDate</c> anchor from here (the communication date the tiers count from); null when the host does not know it, and
    /// then such a remedy reports the missing fact <c>block.baseDate</c>.
    /// </summary>
    public LocalDate? BaseDate { get; init; }

    /// <summary>The block's members as the docket holds them (the dates a remedy may anchor on).</summary>
    public IReadOnlyList<OpenBlockMember> Members { get; init; } = [];
}

/// <summary>One member of an open block and its dates.</summary>
public sealed class OpenBlockMember
{
    /// <summary>The member key.</summary>
    public required string MemberKey { get; init; }

    /// <summary>The computed (unrolled) due date, when the member has one.</summary>
    public LocalDate? ComputedDue { get; init; }

    /// <summary>The due date the Task shows (rolled), when the member has one.</summary>
    public LocalDate? DueDate { get; init; }

    /// <summary>The completion date, when the member is completed.</summary>
    public LocalDate? CompletionDate { get; init; }
}

/// <summary>
/// The Tasks of one block that a person left out when recording an Action, so that they were never created. The dates a run calculated for them
/// still count for the block's later Tasks. Whether the block is open is not said here: it is open when it is one of
/// <see cref="EvaluationContext.OpenBlocks"/>.
/// </summary>
public sealed class LeftOutBlock
{
    /// <summary>The block id (<see cref="BlockKeys.BlockId"/> of the creating Action and rule version).</summary>
    public required string BlockId { get; init; }

    /// <summary>The rule key that created the block.</summary>
    public required string RuleKey { get; init; }

    /// <summary>The rule version that created the block: its later Tasks follow that version, not a later one.</summary>
    public required int RuleVersion { get; init; }

    /// <summary>
    /// The base date of the Action that created the block; null when the host does not know it. No plan reads it: in an open block
    /// <see cref="OpenBlock.BaseDate"/> counts, and from a block that is not open nothing is planned.
    /// </summary>
    public LocalDate? BaseDate { get; init; }

    /// <summary>The members left out. An entry with none has no effect.</summary>
    public IReadOnlyList<LeftOutMember> Members { get; init; } = [];
}

/// <summary>
/// One left-out member and its due date. It has no computed (unrolled) date, as <see cref="OpenBlockMember.ComputedDue"/> of a member read from the
/// docket is not set, and no completion date: there is no Task that could be completed. A formula that reads one of them reports the missing fact.
/// </summary>
public sealed class LeftOutMember
{
    /// <summary>The member key: the bare key or its <see cref="BlockKeys.Remedy"/> form (<see cref="BlockKeys.IsMember"/>).</summary>
    public required string MemberKey { get; init; }

    /// <summary>The due date (rolled) the Task would show, when the member has one.</summary>
    public LocalDate? DueDate { get; init; }
}

/// <summary>A rule version ready to evaluate: the parsed document and its content hash (the stamp on every intent, design 7.3).</summary>
public sealed class CompiledRule
{
    private CompiledRule(RuleDocument document, string contentHash)
    {
        Document = document;
        ContentHash = contentHash;
    }

    /// <summary>The rule document.</summary>
    public RuleDocument Document { get; }

    /// <summary>The content hash of the document (<c>sha256:</c> and 64 lowercase hex digits).</summary>
    public string ContentHash { get; }

    /// <summary>Compiles a rule document: computes its content hash with <c>Canonical/ContentHash</c>.</summary>
    public static CompiledRule Compile(RuleDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new CompiledRule(document, Canonical.ContentHash.Compute(document));
    }
}

/// <summary>The settings snapshot a run is stamped with (design 7.3).</summary>
public sealed class EvaluationSettings
{
    /// <summary>The engine version stamped on the plan.</summary>
    public required string EngineVersion { get; init; }

    /// <summary>The release the rules come from, when they come from one.</summary>
    public string? Release { get; init; }
}

/// <summary>Everything one evaluation reads (spec FR-03). Build one per Action; the evaluator never changes it.</summary>
public sealed class EvaluationContext
{
    /// <summary>The Action evaluated.</summary>
    public required EvaluationAction Action { get; init; }

    /// <summary>The right's facts (<c>asset.*</c>, IP fact contract 1.2.0) and derived facts (<c>derived.*</c>).</summary>
    public required FactSnapshot Facts { get; init; }

    /// <summary>
    /// The compiled rules of the release, every version, or the ones <see cref="ActionRuleLookup.For"/> gives for this Action, these open
    /// blocks and <see cref="LeftOut"/> (the same plan; what the hosts pass). Input order does not matter.
    /// </summary>
    public required IReadOnlyList<CompiledRule> Rules { get; init; }

    /// <summary>The release's calendars; null when the release has none (a roll on a calendar is then a content defect).</summary>
    public CalendarSet? Calendars { get; init; }

    /// <summary>The release's parameter sets, for <c>{op: plus, param: CODE}</c> steps.</summary>
    public IReadOnlyList<ParametersDocument> Parameters { get; init; } = [];

    /// <summary>The engine version and release.</summary>
    public required EvaluationSettings Settings { get; init; }

    /// <summary>The as-of date of the run (the plan's "evaluated at", an office-local date).</summary>
    public required LocalDate AsOf { get; init; }

    /// <summary>The bitemporal as-of instant of every calendar lookup (NFR-05): closed days recorded later are invisible.</summary>
    public required Instant CalendarKnownAt { get; init; }

    /// <summary>The right's open blocks, for remedies and closes by a later Action. Empty when none.</summary>
    public IReadOnlyList<OpenBlock> OpenBlocks { get; init; } = [];

    /// <summary>
    /// Tasks a person left out when recording an earlier Action of the right, one entry for each block; empty when none, and the plan is then the same as
    /// without this input. In an open block a left-out member gives its due date to the later Tasks that need it; a miss or an outcome of it adds nothing.
    /// From a block that is not open nothing is planned, and the plan says so for each member the Action would have activated
    /// (<see cref="Plans.PlanDiagnosticKind.LeftOutByPerson"/>). An entry whose rule version is not in the release has no effect.
    /// </summary>
    /// <remarks>
    /// An entry does not name the Action a remedy member was left out from. So an Action that activates that member plans it, also when it is the
    /// same Action evaluated again.
    /// </remarks>
    public IReadOnlyList<LeftOutBlock> LeftOut { get; init; } = [];

    /// <summary>
    /// The release's catalog. When the Action type is a milestone (catalog <c>recordsFact</c>), the fact it records is the Action's base
    /// date for this evaluation (FR-04, <see cref="Evaluator.Evaluate"/>). Null: no milestone date is overlaid, and a rule that reads a
    /// milestone fact the snapshot does not have reports it missing. Hosts pass the release's catalog.
    /// </summary>
    public CatalogSet? Catalog { get; init; }
}
