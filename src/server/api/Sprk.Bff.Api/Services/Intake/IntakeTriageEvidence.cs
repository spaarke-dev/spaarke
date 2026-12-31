using System.Globalization;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// What the triage Work Item shows of a run whose harness left items it could not place (rules engine task 511): one context line per
/// submitted document, naming the document's row, with how many items were filed, which were not and why.
/// </summary>
/// <remarks>
/// <para><b>One line per document, not per item.</b> A line's text is shown only to a reader who can read the record it names, and a second line
/// with the same record is not kept, so everything about a document is in its one line. Numbers, counts and fixed words only: never the
/// document's text, its file name or an IP right (ADR-015).</para>
/// <para>Built from the stored state alone, so a retry sends the same lines.</para>
/// <para>§11: <i>Existing</i> - the approval's lines (<see cref="IntakeRunJobHandler"/>.ApprovalEvidence) name what was produced, with labels
/// only. <i>Extension</i> - the same trigger carries these (<see cref="SignalEvaluationTrigger.EnqueueWithContextAsync"/>). <i>Cost of doing
/// nothing</i> - the Work Item says only that the request needs triage, and nobody learns which items were left out.</para>
/// </remarks>
internal static class IntakeTriageEvidence
{
    /// <summary>The seeded triage policy (<c>config/intake-approval.policies.json</c>): the one policy the lines belong to.</summary>
    internal const string PolicyCode = "POL-INTAKE-TRIAGE";

    /// <summary>The start of the result kinds under which a harness files docketing candidates, one kind per candidate
    /// (<see cref="IntakeHarnessPersistResult.ResultIdsByKind"/>): "docket-candidate-3".</summary>
    internal const string CandidateKindPrefix = "docket-candidate-";

    /// <summary>The lines of <paramref name="state"/>, in document order; a document with nothing filed and nothing left has none.</summary>
    internal static IReadOnlyList<SignalEvidenceRef> Of(IntakeRunState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Outputs is not { UnplacedCounts: { } counts } outputs)
        {
            return [];
        }

        var documents = state.SubjectDocumentIds is { Count: > 0 } subjects ? subjects : state.ContentDocumentIds;
        var filed = outputs.ResultIdsByKind.Keys
            .Select(IntakeSubjectKeys.Split)
            .Where(kind => kind.Name.StartsWith(CandidateKindPrefix, StringComparison.OrdinalIgnoreCase))
            .CountBy(kind => kind.Subject)
            .ToDictionary();

        var lines = new List<SignalEvidenceRef>();
        for (var subject = 0; subject < Math.Min(counts.Count, documents.Count); subject++)
        {
            var sent = filed.GetValueOrDefault(subject);
            if (sent == 0 && counts[subject] == 0)
            {
                continue;
            }

            var label = counts.Count > 1 ? $"Submitted document {Text(subject + 1)}" : "Submitted document";
            var items = (outputs.UnplacedItems ?? []).Where(item => (item.Subject ?? 0) == subject).ToList();
            lines.Add(new SignalEvidenceRef("document", $"{IntakeRunStore.DocumentEntity}:{documents[subject]:D}", "Fact")
            {
                Text = $"{label}: {Describe(sent, counts[subject], items)}",
            });
        }

        return lines;
    }

    private static string Describe(int sent, int unplaced, IReadOnlyList<IntakeUnplacedItem> items)
    {
        var sentences = new List<string>
        {
            sent switch
            {
                0 => "no item was sent to docketing review.",
                1 => "1 item was sent to docketing review.",
                _ => $"{Text(sent)} items were sent to docketing review.",
            },
        };

        var reasons = IntakeUnplacedReasons.Numbered
            .Select(reason => (reason.Words, Numbers: items.Where(item => item.Code == reason.Code).Select(item => item.Number).Order().ToList()))
            .Where(reason => reason.Numbers.Count > 0)
            .Select(reason => $"item {string.Join(", ", reason.Numbers.Select(Text))} ({reason.Words})")
            .ToList();
        if (unplaced - items.Count is > 0 and var more)
        {
            reasons.Add($"{Text(more)} more");
        }

        if (reasons.Count > 0)
        {
            sentences.Add($"Not placed: {string.Join("; ", reasons)}.");
        }

        if (items.Any(item => item.Code == IntakeUnplacedReasons.NotReadWhole))
        {
            sentences.Add("The document could not be read to the end. Check it yourself.");
        }

        return string.Join(" ", sentences);
    }

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
}
