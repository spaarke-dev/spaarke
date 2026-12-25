using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Taxonomy;

/// <summary>
/// Legacy names to proposed catalog codes (task 203, design 6.7: identity is by code, the label is display only). An Action name
/// becomes the spike's curated code when it has one, else <c>ACTION.{SLUG}</c>; a Task label becomes <c>TASK.{SLUG}</c>; a document
/// code with no Action of its own becomes <c>ACTION.DOCUMENT_{SLUG}</c>; the completion Action of a cycle Task type is
/// <c>COMPLETION.{SLUG}</c>. The same name gives the same code everywhere, so one catalog entry serves every office that uses it.
/// A code longer than schema v1 allows (100) is cut and given a stable hash suffix.
/// </summary>
public static partial class CodeTaxonomy
{
    public const int MaxCodeLength = 100;
    public const int MaxLabelLength = 200;

    [GeneratedRegex("^[A-Z][A-Z0-9_]*(\\.[A-Z0-9][A-Z0-9_]*)+$")]
    private static partial Regex DottedCode();

    [GeneratedRegex(@"\b(filed|submitted|paid|sent|filing)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FilingWords();

    /// <summary>The proposed Action type code of a legacy Action name (the spike's curated code when there is one).</summary>
    public static string ActionCode(string? actionName) => Fit(LegacyRead.ActionCodeOf(actionName));

    /// <summary>The proposed Task type code of a legacy Task label.</summary>
    public static string TaskCode(string? label) => Fit("TASK." + Text.Slug(Text.Key(label)));

    /// <summary>The proposed Action type code of a document code that no Action of the office maps.</summary>
    public static string DocumentActionCode(string documentValue) => Fit("ACTION.DOCUMENT_" + Text.Slug(documentValue));

    /// <summary>The completion Action a cycle Task type records when Completed (FR-07).</summary>
    public static string CompletionCode(string taskCode) => Fit("COMPLETION." + taskCode[(taskCode.IndexOf('.', StringComparison.Ordinal) + 1)..].Replace('.', '_'));

    /// <summary>True when the text is a schema v1 dotted code.</summary>
    public static bool IsCode(string code) => code.Length <= MaxCodeLength && DottedCode().IsMatch(code);

    /// <summary>A display label: the cleaned legacy text, cut to the schema v1 limit.</summary>
    public static string Label(string? text)
    {
        var clean = Text.Clean(text);
        return clean.Length == 0 ? "Unnamed" : clean.Length <= MaxLabelLength ? clean : clean[..MaxLabelLength].TrimEnd();
    }

    /// <summary>
    /// The catalog kind proposed for a manual Action (MANUAL-ACTION): <c>filing</c> when the name says something was filed,
    /// submitted, paid or sent, else <c>office</c>. A proposal for review (gap MG-08).
    /// </summary>
    public static string ManualActionKind(string? actionName) => FilingWords().IsMatch(Text.Clean(actionName)) ? "filing" : "office";

    /// <summary>
    /// The Task type category proposed from a label. Never renewal, annuity or maintenance for a one-shot Task: those categories need
    /// a completion Action and belong to cycle Task types; a one-shot fee is <c>fee</c>.
    /// </summary>
    public static string TaskCategory(string? label)
    {
        var key = Text.Key(label);
        return key switch
        {
            _ when key.Contains("report", StringComparison.Ordinal) => "report",
            _ when key.Contains("respon", StringComparison.Ordinal) || key.Contains("reply", StringComparison.Ordinal) => "response",
            _ when key.Contains("fee", StringComparison.Ordinal) || key.Contains("pay", StringComparison.Ordinal)
                || key.Contains("annuit", StringComparison.Ordinal) || key.Contains("renew", StringComparison.Ordinal) => "fee",
            _ when key.Contains("file", StringComparison.Ordinal) || key.Contains("filing", StringComparison.Ordinal) || key.Contains("submit", StringComparison.Ordinal) => "filing",
            _ when key.Contains("review", StringComparison.Ordinal) || key.Contains("check", StringComparison.Ordinal) || key.Contains("docket", StringComparison.Ordinal) => "review",
            _ when key.Contains("decid", StringComparison.Ordinal) || key.Contains("instruct", StringComparison.Ordinal) => "decision",
            _ => "other",
        };
    }

    /// <summary>The cycle kind of a legacy cycle (annuity, maintenance, or a renewal term by default).</summary>
    public static string PeriodKind(string? label)
    {
        var key = Text.Key(label);
        return key.Contains("annuit", StringComparison.Ordinal) ? "ANNUITY" : key.Contains("maintenance", StringComparison.Ordinal) ? "MAINTENANCE" : "RENEWAL_TERM";
    }

    /// <summary>The Task type category of a cycle Task of the given period kind.</summary>
    public static string CycleCategory(string periodKind) => periodKind switch
    {
        "ANNUITY" => "annuity",
        "MAINTENANCE" => "maintenance",
        _ => "renewal",
    };

    /// <summary>The code, or the code cut to <see cref="MaxCodeLength"/> with an 8-character hash of the whole code.</summary>
    public static string Fit(string code)
    {
        if (code.Length <= MaxCodeLength)
        {
            return code;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)))[..8];
        return code[..(MaxCodeLength - 9)].TrimEnd('_') + "_" + hash;
    }
}
