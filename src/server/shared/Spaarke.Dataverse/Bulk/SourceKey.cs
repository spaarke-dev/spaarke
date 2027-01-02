using System.Collections.Frozen;

namespace Spaarke.Dataverse.Bulk;

/// <summary>
/// The FR-13 landing key (<c>sprk_sourcesystem</c> + <c>sprk_sourceid</c>, an alternate key on every migrated table) and its
/// validation. Pure.
/// </summary>
/// <remarks>
/// <para>Key values must be usable by key through the Web API (design §7.1, research §5). Microsoft Learn lists the characters
/// that break retrieve, update and upsert by key as <c>/ &lt; &gt; * % &amp; : \ ? +</c>
/// (<c>developer/data-platform/use-alternate-key-reference-record</c>); the maker page
/// (<c>maker/data-platform/define-alternate-keys-portal</c>) adds <c>#</c>. All eleven are refused.</para>
/// <para>Dataverse compares key text with the environment's SQL collation, by default case- and accent-insensitive
/// (<c>Latin1_General_CI_AI</c>), and SQL equality ignores trailing spaces. So two keys that differ only in case, accents or width
/// are ONE key to the server: <see cref="Comparer"/> treats them as one for duplicates, and a value with leading or trailing
/// whitespace is refused outright.</para>
/// </remarks>
public static class SourceKey
{
    /// <summary><c>sprk_sourceid</c>'s length (text 100, FR-13).</summary>
    public const int SourceIdMaxLength = 100;

    /// <summary><c>sprk_sourcesystem</c>'s length (text 50, FR-13).</summary>
    public const int SourceSystemMaxLength = 50;

    /// <summary>The characters a key value may not contain.</summary>
    public static IReadOnlyList<char> ReservedCharacters { get; } = ['/', '#', '<', '>', '*', '%', '&', ':', '\\', '?', '+'];

    /// <summary>
    /// How the writer decides two key values are the same key: case-, accent-, width- and kana-insensitive, approximating the
    /// server's collation. Used for duplicate detection only; chunk order is ordinal, so chunk identity never depends on
    /// culture data.
    /// </summary>
    public static StringComparer Comparer { get; } = StringComparer.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace |
        System.Globalization.CompareOptions.IgnoreWidth | System.Globalization.CompareOptions.IgnoreKanaType);

    private static readonly char[] Reserved = [.. ReservedCharacters];

    /// <summary>
    /// Null when <paramref name="sourceId"/> is a valid <c>sprk_sourceid</c>; otherwise <see cref="BulkWriteCodes.SourceIdInvalid"/>
    /// (null, empty, blank, longer than 100, or with leading or trailing whitespace) or <see cref="BulkWriteCodes.SourceIdReservedCharacter"/>.
    /// </summary>
    public static string? ValidateSourceId(string? sourceId) =>
        Validate(sourceId, SourceIdMaxLength, BulkWriteCodes.SourceIdInvalid, BulkWriteCodes.SourceIdReservedCharacter);

    /// <summary>
    /// Null when <paramref name="sourceSystem"/> is a valid <c>sprk_sourcesystem</c>: a registered code of lower-case letters,
    /// digits and hyphens (<c>[a-z0-9-]</c>, 1 to 50 characters; <c>docs/data-model/onboarding-landing-contract.md</c>). Otherwise
    /// <see cref="BulkWriteCodes.SourceSystemReservedCharacter"/> (a reserved character) or
    /// <see cref="BulkWriteCodes.SourceSystemInvalid"/> (null, empty, blank, longer than 50, or any other character outside the
    /// alphabet, upper case and whitespace included). One alphabet, so two spellings of one code can never be two keys.
    /// </summary>
    public static string? ValidateSourceSystem(string? sourceSystem)
    {
        if (Validate(sourceSystem, SourceSystemMaxLength, BulkWriteCodes.SourceSystemInvalid, BulkWriteCodes.SourceSystemReservedCharacter) is { } code)
        {
            return code;
        }

        foreach (var c in sourceSystem!)
        {
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
            {
                return BulkWriteCodes.SourceSystemInvalid;
            }
        }

        return null;
    }

    private static string? Validate(string? value, int maxLength, string invalidCode, string reservedCode)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength ||
            char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
        {
            return invalidCode;
        }

        return value.IndexOfAny(Reserved) >= 0 ? reservedCode : null;
    }
}

/// <summary>
/// The columns the bulk writer owns on every row it sends (FR-13, FR-14, FR-17). A caller value for any of them is replaced; a row
/// that names <see cref="Source"/> is refused.
/// </summary>
public static class LandingColumns
{
    /// <summary>Registered source system id (text 50); half of the landing key.</summary>
    public const string SourceSystem = "sprk_sourcesystem";

    /// <summary>The row's id in the source system (text 100, URL-safe); half of the landing key.</summary>
    public const string SourceId = "sprk_sourceid";

    /// <summary>SHA-256 (hex) over the row's mapped column names and values, for delta detection (text 100).</summary>
    public const string SourceEtag = "sprk_sourceetag";

    /// <summary>When the source row was extracted (date-time, UTC).</summary>
    public const string SourceAsOf = "sprk_sourceasof";

    /// <summary>Lookup to the import batch that created the row; stamped on a create only. An update compares the stored value and never
    /// writes it.</summary>
    public const string ImportBatch = "sprk_importbatch";

    /// <summary>The table <see cref="ImportBatch"/> points at.</summary>
    public const string ImportBatchTable = "sprk_importbatch";

    /// <summary>The record-source (origin) choice; stamped on a create only, and only where the table's metadata shows it
    /// (FR-17). An update compares the stored value and never writes it.</summary>
    public const string Source = "sprk_source";

    /// <summary><c>sprk_source</c>'s Migration value (task 012: 0 User, 1 System, 2 Workflow, 3 External, 4 Migration).</summary>
    public const int SourceMigrationValue = 4;

    /// <summary>Every column the writer sets itself. Caller values for these never reach Dataverse (a row that names
    /// <see cref="Source"/> is refused whole).</summary>
    public static IReadOnlySet<string> WriterOwned { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        SourceSystem, SourceId, SourceEtag, SourceAsOf, ImportBatch, Source,
    };

    /// <summary>
    /// The tables whose rows a load may create with the Don't Monitor stamp (spaarke-data-onboarding-r1 task 044;
    /// <see cref="DontMonitorStamp"/>). Equal to <c>$MonitoringStampTables</c> of
    /// <c>scripts/dataverse/Setup-OnboardingLandingSchema.ps1</c>; enforced by <c>DontMonitorFlagColumnGuardTests</c>.
    /// </summary>
    public static IReadOnlySet<string> MonitoringStampTables { get; } =
        new[] { "sprk_matter", "sprk_project", "sprk_communication", "sprk_event" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
