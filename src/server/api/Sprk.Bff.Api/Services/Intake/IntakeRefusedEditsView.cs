using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 015b (FR-09f): the ONE place that turns a run's stored refused edits into what the intake approval item
/// shows ("Changes to make by hand"). The decision plan reads the list only through <see cref="From"/>, so when a later task moves where the
/// harness keeps it (today <see cref="IntakePersistedOutputs.RefusedEdits"/> on the run state, written by the NDA harness's Persist), the
/// source changes here and nowhere else.
/// </summary>
/// <remarks>
/// <para><b>What is shown.</b> Per edit the index, the closed reason code and the pinned topic id: nothing else (ADR-015), not the clause,
/// the plan, the engine's text or the edit's source. The count is the run's exact count; the list is what the run stored, which it caps
/// (<see cref="IntakePersistedOutputs.MaxStoredRefusedEdits"/>), so <see cref="DecisionPlanRefusedEdits.Shown"/> can be smaller.</para>
/// <para><b>Defence in depth.</b> The state is written only by the BFF, but the read still keeps the closed shape: a code that is not a
/// lower-case word with underscores is shown as <see cref="UnknownCode"/>, and a topic id that is not a plain identifier is dropped, so a
/// hand-edited state column cannot carry text into the item.</para>
/// </remarks>
internal static class IntakeRefusedEditsView
{
    /// <summary>The code shown for a stored code that is not in the closed shape.</summary>
    public const string UnknownCode = "unknown";

    private static readonly Regex CodeShape = new("^[a-z][a-z_]{0,39}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Topic ids are identifiers of the pinned standard (letters, digits, dots, dashes, underscores); never prose.
    private static readonly Regex TopicShape = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The edits the run left for the attorney to make by hand, or null when it left none (or has no outputs yet), so the plan carries no
    /// such member.
    /// </summary>
    public static DecisionPlanRefusedEdits? From(IntakeRunState? state)
    {
        if (state?.Outputs is not { } outputs)
        {
            return null;
        }

        // The harness numbers every refused edit of ONE subject in one index space (task 015b: the final plan's edits, then the edits
        // outside it as Nf + i), so the subject and the index together name an edit (task 021c-3: each subject has its own index space,
        // and the same index in two subjects is two edits). The list is shown by subject, then index; a repeated pair (never written) is
        // shown once. The subject is carried only when the run stored one (a run with several subjects), so one subject's list is
        // unchanged.
        var stored = outputs.RefusedEdits ?? [];
        var edits = stored
            .Take(IntakePersistedOutputs.MaxStoredRefusedEdits)
            .Select(e => (Edit: e, Subject: ShapeSubject(e.Subject)))
            .OrderBy(e => e.Subject ?? 0)
            .ThenBy(e => e.Edit.Edit)
            .DistinctBy(e => (e.Subject ?? 0, e.Edit.Edit))
            .Select(e => new DecisionPlanRefusedEdit(e.Edit.Edit, ShapeCode(e.Edit.Code), ShapeTopic(e.Edit.TopicId), e.Subject))
            .ToList();

        // The count is exact on the run; it is never smaller than what is listed.
        var count = Math.Max(outputs.RefusedEditCount, edits.Count);
        return count <= 0 ? null : new DecisionPlanRefusedEdits(count, edits.Count, edits);
    }

    private static string ShapeCode(string? code) => code is not null && CodeShape.IsMatch(code) ? code : UnknownCode;

    private static string? ShapeTopic(string? topicId) => topicId is not null && TopicShape.IsMatch(topicId) ? topicId : null;

    /// <summary>A stored subject number (0-based); a negative one (never written) is dropped.</summary>
    private static int? ShapeSubject(int? subject) => subject is >= 0 ? subject : null;
}
