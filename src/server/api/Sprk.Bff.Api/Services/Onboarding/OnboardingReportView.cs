using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// A validation report as it is shown to a person (spaarke-data-onboarding-r1 task 042, slice 4): the report without what it says about single
/// records that were there before the batch. What is left out is named, because the approval is for the whole report.
/// </summary>
/// <param name="Report">The report as shown.</param>
/// <param name="MatchedNotShown">How many entries of its list of matched rows are not shown.</param>
internal sealed record OnboardingReportView(JsonObject Report, int MatchedNotShown)
{
    /// <summary>What no answer shows, whether or not this report has it.</summary>
    public static readonly IReadOnlyList<string> LeftOut =
    [
        "sections.dedupe: every recordId",
        "sections.dedupe: every state",
        "sections.dedupe: the reason in every cannotBeConfirmed",
        "sections.dedupe.droppedWithRecord.entries: every kind",
        "sections.dedupe.matched.entries: the entries that matchedNotShown counts; total counts them too",
    ];

    /// <summary>What the report shows of itself, or null when its section about existing records does not have the form that the job writes: it is
    /// then not shown at all. Changes <paramref name="report"/>.</summary>
    public static OnboardingReportView? Of(JsonObject report)
    {
        if (report["sections"] is not JsonObject sections)
        {
            return null;
        }

        if (!sections.TryGetPropertyValue("dedupe", out var section))
        {
            return new OnboardingReportView(report, 0); // the check did not run
        }

        if (section is not JsonObject dedupe
            || !TryEntries(dedupe, "matched", out var matched) || !TryEntries(dedupe, "droppedWithRecord", out var dropped))
        {
            return null;
        }

        var hidden = matched.Where(entry => entry!["action"] is JsonValue action && action.TryGetValue(out string? name) && name == "refused").ToList();
        foreach (var entry in hidden)
        {
            matched.Remove(entry);
        }

        foreach (var entry in dropped)
        {
            entry!.AsObject().Remove("kind");
        }

        Strip(dedupe);
        return new OnboardingReportView(report, hidden.Count);
    }

    /// <summary>The entries of a list; none when the section has no such list, as one that did not run to its end.</summary>
    private static bool TryEntries(JsonObject section, string list, out JsonArray entries)
    {
        entries = [];
        if (!section.TryGetPropertyValue(list, out var node))
        {
            return true;
        }

        if ((node as JsonObject)?["entries"] is not JsonArray found || found.Any(entry => entry is not JsonObject))
        {
            return false;
        }

        entries = found;
        return true;
    }

    private static void Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray items:
                foreach (var item in items)
                {
                    Strip(item);
                }

                break;
            case JsonObject members:
                members.Remove("recordId");
                members.Remove("state");
                if (members.ContainsKey("cannotBeConfirmed"))
                {
                    members["cannotBeConfirmed"] = true;
                }

                foreach (var member in members)
                {
                    Strip(member.Value);
                }

                break;
        }
    }
}
