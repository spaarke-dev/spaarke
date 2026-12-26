using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>
/// A corrected candidate as a labelled example (task 501): the original (<see cref="DocketCandidate.Original"/>) against what the person made of
/// it. The projection is a closed list of codes, enum names and fact NAMES; it carries no id, value, date, span, reference or person.
/// </summary>
internal static partial class LabelledExampleExporter
{
    internal const string ActionTypeCodeField = "actionTypeCode";
    internal const string OfficeDateField = "officeDate";
    internal const string FactsField = "facts";

    /// <summary>A fact's name, as the rules catalog writes one (<c>content/docketing/schema/rule.schema.json</c>, <c>factName</c>).</summary>
    [GeneratedRegex(@"\A[a-z][A-Za-z0-9]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FactName();

    internal static bool IsFactName(string? name) => name is not null && FactName().IsMatch(name);

    /// <summary>The example, or null when the candidate keeps no original to compare with.</summary>
    internal static LabelledExample? From(DocketCandidate corrected)
    {
        if (corrected.Original is not { } original)
            return null;

        var changedFacts = ChangedFactNames(original.Facts, corrected.Facts);
        var changed = new List<string>(3);
        if (!string.Equals(original.Resolution.ActionTypeCode, corrected.Resolution.ActionTypeCode, StringComparison.Ordinal))
            changed.Add(ActionTypeCodeField);
        if (original.OfficeDate != corrected.OfficeDate)
            changed.Add(OfficeDateField);
        if (changedFacts.Count > 0)
            changed.Add(FactsField);

        return new LabelledExample(
            Code(original.Resolution.ActionTypeCode),
            Code(corrected.Resolution.ActionTypeCode),
            original.Sources.Select(s => s.Channel.ToString()).Distinct(StringComparer.Ordinal).ToList(),
            original.Resolution.Method.ToString(),
            original.Band.ToString().ToLowerInvariant(),
            original.Resolution.Confidence,
            Names(original.Facts),
            Names(corrected.Facts),
            changed,
            changedFacts.Where(IsFactName).ToList());
    }

    private static string Code(string value) => DocketCandidate.IsWellFormedCode(value) ? value : string.Empty;

    private static List<string> Names(IReadOnlyList<ExtractedFact> facts) =>
        facts.Select(f => f.Name).Where(IsFactName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    // A name changed when its set of values differs: added, removed or given another value. Spans do not count.
    private static List<string> ChangedFactNames(IReadOnlyList<ExtractedFact> before, IReadOnlyList<ExtractedFact> after)
    {
        var was = before.ToLookup(f => f.Name, f => f.Value, StringComparer.Ordinal);
        var now = after.ToLookup(f => f.Name, f => f.Value, StringComparer.Ordinal);
        return was.Select(g => g.Key).Union(now.Select(g => g.Key), StringComparer.Ordinal)
            .Where(name => !was[name].Order(StringComparer.Ordinal).SequenceEqual(now[name].Order(StringComparer.Ordinal), StringComparer.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}
