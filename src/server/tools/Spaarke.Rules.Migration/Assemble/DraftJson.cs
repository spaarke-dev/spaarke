using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>
/// Shared helpers for the spike drafts: canonical periods (schema v1 <c>$defs/period</c>), the common rule
/// header, and deterministic serialisation (two-space indent, LF, no BOM, insertion order, one trailing LF).
/// </summary>
public static class DraftJson
{
    /// <summary>Every spike draft is migrated content: draft, never verified (owner directive, spec A1).</summary>
    public const string Assurance = "migrated-draft";

    /// <summary>The legacy data has no effective dates (gap MS-15): every spike draft is open from this placeholder.</summary>
    public const string PlaceholderEffectiveFrom = "1900-01-01";

    public const string DraftStatement = "Draft - not counsel-verified. Assembled by the migration spike (task 004) from the legacy rules listed in migratedFrom; codes are proposals and every roll is new content.";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The draft as text: deterministic for a given document.</summary>
    public static string Serialize(JsonNode document) => document.ToJsonString(Options) + "\n";

    /// <summary>
    /// The canonical, unsigned period of a legacy offset: months as <c>PnY[mM]</c> (12 months is <c>P1Y</c>),
    /// days as <c>PnD</c>. Zero has no period (the caller adds no offset step).
    /// </summary>
    public static string? Period(Offset offset) => Period(offset.Unit, Math.Abs(offset.Amount));

    public static string? Period(char unit, long amount)
    {
        if (amount == 0)
        {
            return null;
        }

        if (amount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "A period is unsigned; the sign is the operator.");
        }

        if (unit == 'D')
        {
            return amount <= 9999
                ? "P" + amount.ToString(CultureInfo.InvariantCulture) + "D"
                : throw new AssemblyException($"A day offset of {amount} is longer than schema v1 allows.");
        }

        if (unit != 'M')
        {
            throw new AssemblyException($"Unknown offset unit '{unit}'.");
        }

        var years = amount / 12;
        var months = amount % 12;
        if (years > 999)
        {
            throw new AssemblyException($"A month offset of {amount} is longer than schema v1 allows.");
        }

        return years == 0
            ? "P" + months.ToString(CultureInfo.InvariantCulture) + "M"
            : "P" + years.ToString(CultureInfo.InvariantCulture) + "Y" + (months == 0 ? string.Empty : months.ToString(CultureInfo.InvariantCulture) + "M");
    }

    /// <summary>Months covered by an offset, for comparisons (days are not convertible and return null).</summary>
    public static long? Months(Offset offset) => offset.Unit == 'M' ? offset.Amount : null;

    /// <summary>The rule header every spike draft shares, in schema v1 property order.</summary>
    public static JsonObject RuleHeader(
        string ruleKey,
        string title,
        string ruleType,
        IEnumerable<long> migratedFrom,
        string confidence,
        IEnumerable<string> gaps,
        string governingDate,
        string office,
        IEnumerable<string> ipTypes,
        string trigger,
        JsonArray tests,
        string slot)
    {
        var header = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["domain"] = "Docketing",
            ["ruleKey"] = ruleKey,
            ["version"] = 1,
            ["title"] = title,
            ["description"] = DraftStatement,
            ["ruleType"] = ruleType,
            ["assurance"] = Assurance,
            ["migratedFrom"] = Array(migratedFrom.Distinct().Order()),
            ["migrationConfidence"] = confidence,
        };

        var gapList = gaps.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (gapList.Length > 0)
        {
            header["gaps"] = Array(gapList);
        }

        header["effective"] = new JsonObject { ["from"] = PlaceholderEffectiveFrom };
        header["governingDate"] = new JsonObject { ["kind"] = governingDate };
        header["scope"] = new JsonObject { ["offices"] = Array([office]), ["ipTypes"] = Array(ipTypes) };
        header["match"] = new JsonObject { ["trigger"] = trigger, ["tests"] = tests };
        header["hitPolicy"] = "Unique";
        header["slot"] = slot;
        return header;
    }

    public static JsonArray Array(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    public static JsonArray Array(IEnumerable<long> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
}
