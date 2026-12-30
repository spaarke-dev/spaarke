using System.Globalization;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

/// <summary>
/// Static analysis II (spec FR-08; design 13.3; task 111): the checks that look across rules. Overlap and gaps between the rules of
/// one output slot under its declared hit policy, overlap and gaps between the versions of one rule key, completion-Action and
/// engine-Action cycles across rules, field-write conflicts, and closure groups that no Action can close for part of the rule's scope.
/// Structural and code checks of one rule are <see cref="StructuralChecks"/> (<c>SA1xx</c>, task 110); one document's own fields are
/// the validator's (task 105, <c>RVnnn</c>).
/// </summary>
/// <remarks>
/// <para><b>Ids.</b> <c>SA20x</c> overlap. <c>SA21x</c> gaps. <c>SA22x</c> cycles. <c>SA23x</c> field writes. <c>SA24x</c> closure across
/// the catalog. Ids are stable and never reused; each has a default severity that <see cref="AnalysisSettings"/> can override; tests
/// match the id, the pointer and the value, never the message.</para>
/// <para><b>Exactness.</b> Overlap and gaps are decided on the rules' normal form (<see cref="RuleCondition"/>): the trigger and, per fact,
/// the conjunction of the rule's unary tests with its scope and effective window folded in as tests. The tests of a set of rules cut each
/// fact's values into finitely many classes on which every test is constant, so one value per class decides the question exactly
/// (<see cref="ConditionSpace"/>); the values are judged by the evaluator's own test semantics. Nothing is sampled. A code-list fact
/// (<see cref="RuleCondition.ListFacts"/>) takes sets of codes, as the matcher's any-element <c>in</c> reads it; past a bound of named
/// codes its question is reported undecided (SA209, SA219), never answered as disjoint.</para>
/// <para><b>Determinism.</b> Pure function of the input and the settings: rules are visited in (rule key, version, source) order, all
/// comparisons are ordinal, numbers and dates print invariant, and the report orders its own findings.</para>
/// </remarks>
public static partial class DeepChecks
{
    // ── SA20x: overlap ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Two rules of a Unique slot with the same trigger can both match one Action: the slot then plans nothing (a conflict).</summary>
    public const string UniqueOverlap = "SA201";

    /// <summary>Two rules of a Priority slot with the same trigger and the same priority can both match one Action: a tie plans nothing.</summary>
    public const string PriorityTie = "SA202";

    /// <summary>The rules of one output slot declare different hit policies, so the slot plans nothing whenever two of them meet.</summary>
    public const string SlotPolicyMismatch = "SA203";

    /// <summary>Two versions of one rule key are in force on the same day, so on that day no version can be chosen.</summary>
    public const string VersionWindowsOverlap = "SA204";

    /// <summary>The versions of one rule key declare different governing dates, so no version can ever be chosen.</summary>
    public const string VersionGoverningDateMismatch = "SA205";

    /// <summary>
    /// Two rules test one code-list fact with more distinct codes than the overlap analysis enumerates, so whether one Action can match
    /// both was not decided (it is never reported as disjoint).
    /// </summary>
    public const string OverlapAnalysisIncomplete = "SA209";

    // ── SA21x: gaps ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>In a Unique or Priority slot shared by two or more rule keys with one trigger, a combination of fact values inside what the rules handle matches none of them.</summary>
    public const string CoverageGap = "SA211";

    /// <summary>The versions of one rule key leave days between the first version's start and the last version's end on which no version is in force.</summary>
    public const string VersionWindowGap = "SA212";

    /// <summary>The gap analysis of a slot stopped at its bound before it finished, so the slot was not proved free of gaps.</summary>
    public const string GapAnalysisIncomplete = "SA219";

    // ── SA22x: cycles ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A watch records as its lapse Action the Action that triggers it, so every lapse starts the same watch again.</summary>
    public const string WatchLapseIsTrigger = "SA221";

    /// <summary>Rules that record Actions themselves (CreateEvent, a watch lapse) trigger each other in a circle: the engine would loop with no person involved.</summary>
    public const string AutomaticActionCycle = "SA222";

    /// <summary>A Task a rule creates records, when closed, an Action that leads back to the same rule through no CycleSchedule (which advances a period): each close starts the chain again.</summary>
    public const string CompletionActionCycle = "SA223";

    // ── SA23x: field writes ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Two rules that can both apply to one Action write the same asset field with different values.</summary>
    public const string FieldWriteConflict = "SA231";

    // ── SA24x: closure across the catalog ────────────────────────────────────────────────────────────────────────────────

    /// <summary>For part of the rule's scope (an office and IP type), no closing or block-closing Action of a closedByAction group can ever happen.</summary>
    public const string UnclosableClosureGroup = "SA241";

    /// <summary>The checks of this family, in id order. <see cref="AnalysisChecks"/> joins the families.</summary>
    public static IReadOnlyList<AnalysisCheckInfo> Info { get; } =
    [
        Check(UniqueOverlap, nameof(UniqueOverlap), ContentSeverity.Error, "Two rules of a Unique slot can both match one Action."),
        Check(PriorityTie, nameof(PriorityTie), ContentSeverity.Error, "Two rules of a Priority slot at the same priority can both match one Action."),
        Check(SlotPolicyMismatch, nameof(SlotPolicyMismatch), ContentSeverity.Error, "The rules of one slot declare one hit policy."),
        Check(VersionWindowsOverlap, nameof(VersionWindowsOverlap), ContentSeverity.Error, "Two versions of one rule key are in force on the same day."),
        Check(VersionGoverningDateMismatch, nameof(VersionGoverningDateMismatch), ContentSeverity.Error, "The versions of one rule key declare one governing date."),
        Check(OverlapAnalysisIncomplete, nameof(OverlapAnalysisIncomplete), ContentSeverity.Warning, "The overlap of two rules was not decided: a code-list fact past the analysis bound, or cycle dates computed from different cycle parameters."),
        Check(CoverageGap, nameof(CoverageGap), ContentSeverity.Warning, "A combination the rules of a Unique or Priority slot handle in part matches none of them."),
        Check(VersionWindowGap, nameof(VersionWindowGap), ContentSeverity.Warning, "The versions of one rule key leave days on which no version is in force."),
        Check(GapAnalysisIncomplete, nameof(GapAnalysisIncomplete), ContentSeverity.Warning, "The gap analysis of a slot did not finish: it reached its bound, or its rules read cycle dates computed from different cycle parameters."),
        Check(WatchLapseIsTrigger, nameof(WatchLapseIsTrigger), ContentSeverity.Error, "A watch's lapse Action is not its own trigger."),
        Check(AutomaticActionCycle, nameof(AutomaticActionCycle), ContentSeverity.Error, "Engine-recorded Actions do not trigger each other in a circle."),
        Check(CompletionActionCycle, nameof(CompletionActionCycle), ContentSeverity.Error, "A Task's completion Action does not lead back to the rule that created it, except through a CycleSchedule."),
        Check(FieldWriteConflict, nameof(FieldWriteConflict), ContentSeverity.Error, "Two rules that can both apply to one Action do not write different values to one field."),
        Check(UnclosableClosureGroup, nameof(UnclosableClosureGroup), ContentSeverity.Error, "Every office and IP type of the rule has an Action that can close each closedByAction group."),
    ];

    /// <summary>Runs every deep check over <paramref name="input"/>.</summary>
    /// <param name="input">The release's loaded rules and catalogs (signal maps and IP codes are not read by this family).</param>
    /// <param name="settings">Severity overrides; null means <see cref="AnalysisSettings.Default"/>.</param>
    /// <returns>The report: empty when nothing is wrong.</returns>
    public static AnalysisReport Run(AnalysisInput input, AnalysisSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var context = new DeepContext(input, settings ?? AnalysisSettings.Default);

        CheckVersions(context);
        CheckSlots(context);
        CheckGaps(context);
        CheckCycles(context);
        CheckFieldWrites(context);
        CheckClosureScopes(context);

        return new AnalysisReport(context.Findings.Distinct());
    }

    private static AnalysisCheckInfo Check(string id, string name, ContentSeverity severity, string summary) => new(id, name, severity, summary);

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Item(string pointer, int index) => pointer + "/" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>The state of one run: the rules in a fixed order with their normal forms, the settings and the findings so far.</summary>
    private sealed class DeepContext
    {
        internal DeepContext(AnalysisInput input, AnalysisSettings settings)
        {
            Settings = settings;
            Catalog = input.Catalog;

            // A rule of an unknown domain is the validator's (RV013); its vocabulary is not ours to read. The order is fixed here so
            // that "the first rule of a group" never depends on the order the files were handed over in.
            Rules = input.Rules
                .Where(r => r.Document.Domain.IsKnown)
                .Select(r => new DeepRule(r.Source, r.Document, RuleCondition.Of(r.Document, input.Catalog)))
                .OrderBy(r => r.Rule.RuleKey, StringComparer.Ordinal)
                .ThenBy(r => r.Rule.Version)
                .ThenBy(r => r.Source, StringComparer.Ordinal)
                .ToList();
        }

        internal AnalysisSettings Settings { get; }

        internal CatalogSet? Catalog { get; }

        internal IReadOnlyList<DeepRule> Rules { get; }

        internal List<AnalysisFinding> Findings { get; } = [];

        internal void Add(DeepRule rule, string checkId, string pointer, string message, string? value = null) =>
            Findings.Add(new AnalysisFinding(checkId, Settings.SeverityOf(checkId), rule.Rule.RuleKey, pointer, message, value, rule.Source));
    }

    /// <summary>One rule with the file it came from and its normal form under each of its triggers.</summary>
    private sealed record DeepRule(string Source, RuleDocument Rule, IReadOnlyList<RuleCondition> Conditions)
    {
        internal string Name => Rule.RuleKey + " v" + Number(Rule.Version);

        /// <summary>The cycle-date dimension of the governing date (<see cref="RuleCondition.CycleDate"/>): the same under every trigger.</summary>
        internal string? CycleDate => Conditions[0].CycleDate;
    }
}
