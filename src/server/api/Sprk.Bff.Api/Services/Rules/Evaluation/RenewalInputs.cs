namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// What the renewal parts of a plan were made from (spaarke-rules-engine-r1 task 405n), kept on the run beside the plan: the plan's own Action, and for
/// each renewal period a fingerprint of the right's facts (<c>RenewalInputsFingerprint</c>). A later write of one of those parts reads the same inputs
/// again and goes on only when they are equal.
/// </summary>
/// <remarks>
/// <para>In the run state (<see cref="RulesRunState.RenewalInputs"/>), never in the plan, its hash or a log. IP's row state is not here: it is read again
/// for every write and never stored.</para>
/// <para><b>The Action is compared beside the fingerprint, not hashed in</b>: the daily check computes the same fingerprint for a right with no Action.</para>
/// <para><b>Two numbers, two questions.</b> <paramref name="TextFormat"/> says whether the fingerprints can be compared with new ones at all, and is read
/// before them. <paramref name="PlannerNumber"/> says which planner made the plan: equal inputs under another number are not the same plan. A run that
/// stored neither has 0 for both, which no build has.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the run state holds the plan, its hash and the release, and nothing of the
/// facts. (2) Extension: this is a member of that state, no new column. (3) Cost of doing nothing: a plan taken up again could write dates that a newer
/// plan has replaced.</para>
/// </remarks>
/// <param name="TextFormat">The number of the text the fingerprints are made from (<c>RenewalInputsFingerprint.TextFormat</c>).</param>
/// <param name="PlannerNumber">The number of the planner that made the plan (<c>RenewalInputsFingerprint.PlannerNumber</c>).</param>
/// <param name="ActionTypeCode">The Action's type code.</param>
/// <param name="ActionBaseDate">The Action's base date, <c>yyyy-MM-dd</c>.</param>
/// <param name="ActionRightId">The right the Action is about.</param>
/// <param name="RecordedFact">The date fact a milestone Action records (<c>asset.dates.grant</c>); null when it records none.</param>
/// <param name="Periods">One entry per renewal period of the plan and rule.</param>
public sealed record RenewalInputs(
    int TextFormat, int PlannerNumber, string ActionTypeCode, string ActionBaseDate, Guid ActionRightId, string? RecordedFact, IReadOnlyList<RenewalPeriodInput> Periods);

/// <summary>The inputs of one renewal period of a plan.</summary>
/// <param name="RuleKey">The rule that planned the period.</param>
/// <param name="Slot">That rule's slot.</param>
/// <param name="Period">The period.</param>
/// <param name="Fingerprint">The fingerprint of the right's facts for that slot and period; null when one of the next two says why there is none.</param>
/// <param name="NotCountedRule">The rule of the slot that reads a fact the fingerprint does not count (<c>RenewalInputsFingerprint.NotCounted</c>); null when none does.</param>
/// <param name="NotCountedFact">That fact's name, never its value; null when there is none.</param>
/// <param name="UnknownOutcomeRows">The renewal rows of the right's other periods whose outcome this build did not know when it planned; null when there were none.</param>
public sealed record RenewalPeriodInput(
    string RuleKey, string Slot, int Period, string? Fingerprint, string? NotCountedRule = null, string? NotCountedFact = null, IReadOnlyList<Guid>? UnknownOutcomeRows = null);
