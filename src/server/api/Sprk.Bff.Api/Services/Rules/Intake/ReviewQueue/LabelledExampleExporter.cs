using System.Text.RegularExpressions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>
/// The words an export may carry: the Action type codes of the applied release, and the fact names that release or the extraction declares
/// (<see cref="DocketExtractionFields"/>).
/// </summary>
internal sealed record LabelledExampleWords(IReadOnlySet<string> ActionTypeCodes, IReadOnlySet<string> FactNames)
{
    internal static LabelledExampleWords Of(CatalogSet catalog) => new(
        catalog.ActionTypes.Select(a => a.Code).ToHashSet(StringComparer.Ordinal),
        catalog.ActionTypes.SelectMany(a => a.Facts).Select(f => f.Name)
            .Append(DocketExtractionFields.BaseDate)
            .Append(DocketExtractionFields.AssetNumber)
            .ToHashSet(StringComparer.Ordinal));
}

/// <summary>
/// A corrected candidate as a labelled example (task 501): the original (<see cref="DocketCandidate.Original"/>) against what the person made of
/// it. The projection is a closed list of known codes, enum names and known fact NAMES; it carries no id, value, date, span, reference or person.
/// </summary>
internal static partial class LabelledExampleExporter
{
    internal const string ActionTypeCodeField = "actionTypeCode";
    internal const string OfficeDateField = "officeDate";
    internal const string FactsField = "facts";

    /// <summary>What a code or a name that is not a known word is exported as.</summary>
    internal const string Unknown = "unknown";

    /// <summary>A fact's name, as the rules catalog writes one (<c>content/docketing/schema/rule.schema.json</c>, <c>factName</c>).</summary>
    [GeneratedRegex(@"\A[a-z][A-Za-z0-9]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FactName();

    internal static bool IsFactName(string? name) => name is not null && FactName().IsMatch(name);

    /// <summary>
    /// The example, or null when the candidate keeps no original to compare with. One that an office feed reported, also after the correction, is exported as the card
    /// shows it: red, without method and confidence.
    /// </summary>
    internal static LabelledExample? From(DocketCandidate corrected, LabelledExampleWords words)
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
            Known(original.Resolution.ActionTypeCode, words.ActionTypeCodes),
            Known(corrected.Resolution.ActionTypeCode, words.ActionTypeCodes),
            original.Sources.Select(s => s.Channel.ToString()).Distinct(StringComparer.Ordinal).ToList(),
            corrected.IsFromOfficeFeed ? null : original.Resolution.Method.ToString(),
            (corrected.IsFromOfficeFeed ? corrected.ShownBand : original.ShownBand).ToString().ToLowerInvariant(),
            corrected.IsFromOfficeFeed ? null : original.Resolution.Confidence,
            Names(original.Facts.Select(f => f.Name), words),
            Names(corrected.Facts.Select(f => f.Name), words),
            changed,
            Names(changedFacts, words));
    }

    private static string Known(string value, IReadOnlySet<string> words) => words.Contains(value) ? value : Unknown;

    private static List<string> Names(IEnumerable<string> names, LabelledExampleWords words) =>
        names.Select(name => Known(name, words.FactNames)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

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
