using System.Reflection;
using System.Text;
using NodaTime;
using NodaTime.Text;

namespace Spaarke.Rules.Model;

/// <summary>
/// The exact spelling of an enum member in the content schemas (<c>ifwDocumentCode</c>, <c>UTILITY_MODEL</c>, <c>migrated-draft</c>).
/// Loaders match this text, ordinally; they never use <c>Enum.Parse</c>, whose rules depend on case folding and on numbers.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ContentSchemaNameAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    public ContentSchemaNameAttribute(string name) => Name = name;

    /// <summary>The spelling in the JSON files.</summary>
    public string Name { get; }
}

/// <summary>Converts between the C# enums of the content models and their JSON spellings (ordinal, no culture).</summary>
public static class ContentEnumNames
{
    /// <summary>The JSON spelling of <paramref name="value"/>.</summary>
    public static string ToSchemaName<T>(T value)
        where T : struct, Enum => Names<T>.ByValue[value];

    /// <summary>Parses the exact JSON spelling. Returns false for any other text (case matters).</summary>
    public static bool TryParse<T>(string? name, out T value)
        where T : struct, Enum
    {
        value = default;
        return name is not null && Names<T>.ByName.TryGetValue(name, out value);
    }

    /// <summary>Every accepted spelling of <typeparamref name="T"/>, ordinal order (stable in messages).</summary>
    public static IReadOnlyList<string> AllNames<T>()
        where T : struct, Enum => Names<T>.Sorted;

    private static class Names<T>
        where T : struct, Enum
    {
        internal static readonly Dictionary<string, T> ByName = new(StringComparer.Ordinal);
        internal static readonly Dictionary<T, string> ByValue = new();
        internal static readonly IReadOnlyList<string> Sorted;

        static Names()
        {
            foreach (var field in typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var attribute = field.GetCustomAttribute<ContentSchemaNameAttribute>();
                if (attribute is null)
                {
                    continue;
                }

                var value = (T)field.GetValue(null)!;
                ByName.Add(attribute.Name, value);
                ByValue.Add(value, attribute.Name);
            }

            Sorted = ByName.Keys.Order(StringComparer.Ordinal).ToList();
        }
    }
}

/// <summary>Assurance level of a content file (rule schema <c>$defs/assurance</c>). <c>verified</c> is deliberately absent in R1.</summary>
public enum ContentAssurance
{
    /// <summary>Assembled by the migration tool from legacy rules.</summary>
    [ContentSchemaName("migrated-draft")]
    MigratedDraft = 0,

    /// <summary>Assembled from Helios seed data.</summary>
    [ContentSchemaName("helios-draft")]
    HeliosDraft = 1,

    /// <summary>Newly written; requires at least one source.</summary>
    [ContentSchemaName("authored-draft")]
    AuthoredDraft = 2,
}

/// <summary>IP type (IP fact contract 1.2.0 section 1.1; rule schema <c>$defs/ipType</c>).</summary>
public enum ContentIpType
{
    /// <summary>A patent.</summary>
    [ContentSchemaName("PATENT")]
    Patent = 0,

    /// <summary>A utility model.</summary>
    [ContentSchemaName("UTILITY_MODEL")]
    UtilityModel = 1,

    /// <summary>A design.</summary>
    [ContentSchemaName("DESIGN")]
    Design = 2,

    /// <summary>A trademark.</summary>
    [ContentSchemaName("TRADEMARK")]
    Trademark = 3,

    /// <summary>A supplementary protection certificate.</summary>
    [ContentSchemaName("SPC")]
    Spc = 4,
}

/// <summary>Gate class (design 8.1).</summary>
public enum ContentGate
{
    /// <summary>Applied without a person.</summary>
    [ContentSchemaName("Auto")]
    Auto = 0,

    /// <summary>A person confirms first.</summary>
    [ContentSchemaName("Confirm")]
    Confirm = 1,

    /// <summary>Prepared as a draft.</summary>
    [ContentSchemaName("Draft")]
    Draft = 2,

    /// <summary>A person does it.</summary>
    [ContentSchemaName("Manual")]
    Manual = 3,
}

/// <summary>Classification of a Task fixed by the pack (FR-26).</summary>
public enum ContentTaskClass
{
    /// <summary>Required.</summary>
    [ContentSchemaName("Mandatory")]
    Mandatory = 0,

    /// <summary>Recommended.</summary>
    [ContentSchemaName("Recommended")]
    Recommended = 1,

    /// <summary>Optional.</summary>
    [ContentSchemaName("Optional")]
    Optional = 2,
}

/// <summary>Minimum close mode of a Task (design 8.7).</summary>
public enum ContentCloseMode
{
    /// <summary>One-click close.</summary>
    [ContentSchemaName("quick")]
    Quick = 0,

    /// <summary>Close with a confirmation.</summary>
    [ContentSchemaName("confirm")]
    Confirm = 1,

    /// <summary>A guided decision.</summary>
    [ContentSchemaName("decision")]
    Decision = 2,
}

/// <summary>Task completion outcome (FR-07, design 5.2).</summary>
public enum ContentCompletionOutcome
{
    /// <summary>Done.</summary>
    [ContentSchemaName("Completed")]
    Completed = 0,

    /// <summary>Extended to a later date.</summary>
    [ContentSchemaName("Extended")]
    Extended = 1,

    /// <summary>Waived.</summary>
    [ContentSchemaName("Waived")]
    Waived = 2,

    /// <summary>Abandoned.</summary>
    [ContentSchemaName("Abandoned")]
    Abandoned = 3,

    /// <summary>Missed (always the system TaskMissed Action).</summary>
    [ContentSchemaName("Missed")]
    Missed = 4,

    /// <summary>Not applicable.</summary>
    [ContentSchemaName("NotApplicable")]
    NotApplicable = 5,
}

/// <summary>Which rule part a citation supports (design 7.2).</summary>
public enum ContentCitationPart
{
    /// <summary>The trigger.</summary>
    [ContentSchemaName("trigger")]
    Trigger = 0,

    /// <summary>The offset or period.</summary>
    [ContentSchemaName("offset")]
    Offset = 1,

    /// <summary>An extension.</summary>
    [ContentSchemaName("extension")]
    Extension = 2,

    /// <summary>An exception.</summary>
    [ContentSchemaName("exception")]
    Exception = 3,

    /// <summary>General support.</summary>
    [ContentSchemaName("general")]
    General = 4,
}

/// <summary>An effective window: both ends are office-local calendar dates; <see cref="To"/> is the inclusive last day (null: open-ended).</summary>
/// <param name="From">First day.</param>
/// <param name="To">Last day, inclusive, or null.</param>
public sealed record ContentEffective(LocalDate From, LocalDate? To)
{
    /// <summary>True when <paramref name="date"/> is inside the window.</summary>
    public bool Contains(LocalDate date) => date >= From && (To is null || date <= To.Value);

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("From = ").Append(ContentDates.Iso(From)).Append(", To = ").Append(ContentDates.Iso(To));
        return true;
    }
}

/// <summary>ISO text for a date, in the invariant culture (the purity guard bans <c>LocalDate.ToString()</c>).</summary>
internal static class ContentDates
{
    internal static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);

    internal static string Iso(LocalDate? date) => date is { } value ? LocalDatePattern.Iso.Format(value) : "null";
}

/// <summary>One authority citation (rule schema <c>$defs/sourceCitation</c>).</summary>
/// <param name="AuthorityCode">Authority document code (35USC133, MPEP-710.02E).</param>
/// <param name="Edition">Edition, or null.</param>
/// <param name="Part">Which rule part the passage supports.</param>
/// <param name="Member">Member key the citation is for, or null.</param>
/// <param name="Locator">Passage locator.</param>
/// <param name="Quote">Verbatim passage, or null.</param>
/// <param name="Url">https URL, or null.</param>
public sealed record ContentSourceCitation(
    string AuthorityCode,
    string? Edition,
    ContentCitationPart Part,
    string? Member,
    string Locator,
    string? Quote,
    string? Url);

/// <summary>Where a content entry applies: offices, IP types, and (signal maps only) filing-type codes.</summary>
/// <param name="Offices">ST.3 office codes or <c>ANY</c>, in file order.</param>
/// <param name="IpTypes">IP types, in file order.</param>
/// <param name="FilingTypeCodes">Filing-type codes (signal maps), or an empty list.</param>
public sealed record ContentScope(
    IReadOnlyList<string> Offices,
    IReadOnlyList<ContentIpType> IpTypes,
    IReadOnlyList<string> FilingTypeCodes);
