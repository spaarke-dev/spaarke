using System.Text;
using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.SignalMap;

/// <summary>
/// One source signal to be mapped to an Action type code (design 9.0). Every channel (feed poller, email and document detector,
/// AI interpreter checks) builds the same input, so every channel maps a signal the same way. Any of <see cref="Code"/>,
/// <see cref="FormNumber"/>, <see cref="Title"/> and <see cref="TemplateFingerprint"/> may be null; at least one must be present.
/// </summary>
/// <param name="Office">ST.3 office code of the signal (US, EP, WO). Required.</param>
/// <param name="AsOf">The date the signal applies on, as an office-local calendar date (the document, mail or event date). Entries must be in force on it.</param>
/// <param name="Source">Office or data source code (USPTO_PATENTS, USPTO_TRADEMARKS) when known; null matches any source.</param>
/// <param name="IpType">IP type when known; null matches any (the right is not matched yet when the map runs, design 9.1).</param>
/// <param name="FilingTypeCode">Filing-type code when known. An entry that lists filing types matches only a signal that names one of them.</param>
/// <param name="Code">A document, transaction, status, notification or legal-event code (a feed event code or a code read from a document), or null.</param>
/// <param name="CodeKind">Which kind of code <paramref name="Code"/> is, when the channel knows it; null matches an entry of any code kind.</param>
/// <param name="FormNumber">A form number (PCT/ISA/210, EPO 2004), or null.</param>
/// <param name="Title">The standard title line of the document, or null. Matched as a normalised whole phrase, never fuzzily.</param>
/// <param name="TemplateFingerprint">A letter-template fingerprint, or null.</param>
public sealed record SignalInput(
    string Office,
    LocalDate AsOf,
    string? Source = null,
    ContentIpType? IpType = null,
    string? FilingTypeCode = null,
    string? Code = null,
    SignalMapKind? CodeKind = null,
    string? FormNumber = null,
    string? Title = null,
    string? TemplateFingerprint = null)
{
    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Office = ").Append(Office)
            .Append(", AsOf = ").Append(ContentDates.Iso(AsOf))
            .Append(", Source = ").Append(Source)
            .Append(", IpType = ").Append(IpType)
            .Append(", FilingTypeCode = ").Append(FilingTypeCode)
            .Append(", Code = ").Append(Code)
            .Append(", CodeKind = ").Append(CodeKind)
            .Append(", FormNumber = ").Append(FormNumber)
            .Append(", Title = ").Append(Title)
            .Append(", TemplateFingerprint = ").Append(TemplateFingerprint);
        return true;
    }
}
