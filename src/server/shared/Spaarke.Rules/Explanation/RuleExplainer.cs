using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// Controlled-English explanations of rules, derivation traces and outcome plans (spec FR-09, FR-27; design 7.3). Produced by code
/// from the rule body and the plan, never by a model: the same input gives the same bytes on every host and under every thread culture
/// (dates are <c>12 Mar 2027</c>, numbers invariant, lines end in <c>\n</c>, the text is plain ASCII apart from what a rule quotes).
/// </summary>
/// <remarks>
/// <para><b>Every explanation names</b> the rule key, the rule version, the release (<c>none (not from a release bundle)</c> when there
/// is none), the sources (<c>none cited</c> when there are none) and the assurance tier (<see cref="AssuranceText.NotVerified"/>).
/// A tier that is not known, or not one of the three draft tiers, is refused with an <see cref="ExplanationException"/>: nothing is
/// ever shown as verified.</para>
/// <para><b>No dates are computed here.</b> A date in an explanation of a plan is one the plan carries. The renderer reads
/// <see cref="Plans.DerivationTrace"/> as it is.</para>
/// <para><b>Not rendered:</b> a rule's free-text description (display only, design 6.7) and the label of a code. The pure core has no
/// catalog, so codes appear as codes; a caller that shows labels looks them up beside the explanation.</para>
/// </remarks>
public static class RuleExplainer
{
    /// <summary>
    /// A rule version in controlled English: stamp, tier, sources, scope, match, hit policy and what the rule creates, member by member,
    /// each date formula as numbered steps.
    /// </summary>
    /// <param name="rule">The rule version.</param>
    /// <param name="release">The pack release the rule version came from; null when it did not come from a release bundle.</param>
    /// <param name="contentHash">The <c>sha256:</c> content hash of the stored rule, when the caller has it; shown when given.</param>
    /// <exception cref="ExplanationException">The rule's assurance tier is not one of the three draft tiers, or a part of the rule has no template.</exception>
    public static string ExplainRule(RuleDocument rule, string? release, string? contentHash = null) =>
        RuleText.Render(rule, release, contentHash);

    /// <summary>
    /// One derivation: the rule stamp, the tier, the steps in order, the facts read and the authorities cited, with their quotes.
    /// </summary>
    /// <param name="trace">The derivation of an intent.</param>
    /// <param name="assurance">The assurance tier of the rule version <paramref name="trace"/> names.</param>
    /// <param name="release">The release the plan was evaluated against; null when none.</param>
    /// <exception cref="ExplanationException"><paramref name="assurance"/> is null or not one of the three draft tiers.</exception>
    public static string ExplainTrace(DerivationTrace trace, ContentAssurance? assurance, string? release) =>
        string.Join("\n", TraceText.Block(trace, assurance, release));

    /// <summary>
    /// One intent: what it will do, the gate that decides how, and the derivation of its trace (see
    /// <see cref="ExplainTrace(DerivationTrace, ContentAssurance?, string?)"/>).
    /// </summary>
    /// <param name="intent">The intent.</param>
    /// <param name="assurance">The assurance tier of the rule version that produced the intent.</param>
    /// <param name="release">The release the plan was evaluated against; null when none.</param>
    /// <param name="notShown">
    /// The names of the facts whose value is not written (<see cref="ValueNotShown"/> stands in its place, whatever the value is, also none); the
    /// names stay. Null: every value is written.
    /// </param>
    /// <exception cref="ExplanationException"><paramref name="assurance"/> is null or not one of the three draft tiers.</exception>
    public static string ExplainIntent(PlanIntent intent, ContentAssurance? assurance, string? release, IReadOnlySet<string>? notShown = null) =>
        IntentText.Render(intent, assurance, release, notShown);

    /// <summary>What stands in the place of a value that is not written: one text for every fact and every value.</summary>
    public const string ValueNotShown = "(value not shown)";

    /// <summary>
    /// A whole outcome plan: its header, each intent explained in the order they are applied, and the reasons nothing was decided.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="assuranceOf">
    /// The assurance tier of a rule version, by its reference (the stamp on each intent). Returning null for a rule that an intent
    /// names refuses the plan: an explanation is never written without a tier.
    /// </param>
    /// <exception cref="ExplanationException">A rule an intent names has no known tier.</exception>
    public static string ExplainPlan(OutcomePlan plan, Func<PlanRuleReference, ContentAssurance?> assuranceOf) =>
        IntentText.RenderPlan(plan, assuranceOf);

    /// <summary>
    /// A whole outcome plan explained from the plan alone: each intent's tier is the one the evaluator stamped on its rule reference
    /// (<see cref="PlanRuleReference.Assurance"/>, task 213). The header carries the not-verified warning naming every rule version.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <exception cref="ExplanationException">An intent's rule reference carries no tier (a plan written before task 213): use the overload with a lookup.</exception>
    public static string ExplainPlan(OutcomePlan plan) => IntentText.RenderPlan(plan, static _ => null);

    /// <summary>One date-formula step as one sentence (one template per operator), for example <c>Add 3 months to the anchor date</c>.</summary>
    public static string ExplainStep(RuleStep step) => StepText.Step(step);

    /// <summary>One unary test of a rule's match as one clause, for example <c>asset.ipType is one of PATENT</c>.</summary>
    public static string ExplainTest(RuleTest test) => MatchText.Test(test);

    /// <summary>One outcome of a rule as its lines: a sentence ending with the gate, then (for a date formula) the numbered steps.</summary>
    public static IReadOnlyList<string> ExplainOutcome(RuleOutcome outcome) => OutcomeText.Outcome(outcome);

    /// <summary>One step of a derivation trace as one sentence, for example <c>Add 3 months: 28 Feb 2027</c>.</summary>
    public static string ExplainTraceStep(TraceStep step) => TraceText.Step(step);

    /// <summary>
    /// A structured roll reason as the clause after "because" (tasks 104, 107, 112), for example <c>the USPTO 2027.1 calendar
    /// (office US, as known at 2026-12-08T00:00:00Z) is closed on Sunday 28 Feb 2027 (weekend)</c>. The evaluator stores it in
    /// <see cref="CreateTaskIntent.RollReason"/>; the due-date sentence reads it from there.
    /// </summary>
    public static string ExplainRollReason(PlanRollReason reason) => RollReasonText.Clause(reason);
}
