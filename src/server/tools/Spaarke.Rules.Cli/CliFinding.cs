using Spaarke.Rules.Analysis;
using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Cli;

/// <summary>
/// One line of CLI output, whichever part of the core it came from: a loader diagnostic, a validator finding (<c>RVnnn</c>), a
/// static-analysis finding (<c>SAnnn</c>), a layout finding (<c>LAYOUT-*</c>) or a golden failure (<c>GOLDEN-*</c>). Tools and CI
/// match on <see cref="Code"/> and <see cref="Pointer"/>, never on the message.
/// </summary>
/// <param name="Severity">Error (the gate fails) or warning (reported only).</param>
/// <param name="Code">The stable code or check id.</param>
/// <param name="Source">The file, relative to the content folder with <c>/</c> separators; or a suite name for a golden failure.</param>
/// <param name="Pointer">The RFC 6901 JSON Pointer inside the file; empty is the whole file.</param>
/// <param name="Message">Human-readable text. Not a contract.</param>
/// <param name="RuleKey">The rule the finding is about, or empty.</param>
internal sealed record CliFinding(ContentSeverity Severity, string Code, string Source, string Pointer, string Message, string RuleKey = "")
{
    /// <summary>The stable order of every report: source, pointer, code, then message (ordinal).</summary>
    public static IComparer<CliFinding> Order { get; } = Comparer<CliFinding>.Create((left, right) =>
    {
        var result = string.CompareOrdinal(left.Source, right.Source);
        result = result != 0 ? result : string.CompareOrdinal(left.Pointer, right.Pointer);
        result = result != 0 ? result : string.CompareOrdinal(left.Code, right.Code);
        return result != 0 ? result : string.CompareOrdinal(left.Message, right.Message);
    });

    /// <summary>The order of the analysis report: check id first (SA1xx before SA2xx), then the file, rule, pointer and message.</summary>
    public static IComparer<CliFinding> ByCode { get; } = Comparer<CliFinding>.Create((left, right) =>
    {
        var result = string.CompareOrdinal(left.Code, right.Code);
        result = result != 0 ? result : string.CompareOrdinal(left.Source, right.Source);
        result = result != 0 ? result : string.CompareOrdinal(left.RuleKey, right.RuleKey);
        result = result != 0 ? result : string.CompareOrdinal(left.Pointer, right.Pointer);
        return result != 0 ? result : string.CompareOrdinal(left.Message, right.Message);
    });

    /// <summary><c>source#pointer</c>; the source is left out when there is none.</summary>
    public string Location => Source.Length == 0 ? "#" + Pointer : Source + "#" + Pointer;

    /// <summary>The line the CLI prints: <c>error RV050 rules/US/PAT/x.json#/outcomes/0: message</c>.</summary>
    public override string ToString() =>
        (Severity == ContentSeverity.Error ? "error" : "warning") + " " + Code + " " + Location + ": " + Message;

    /// <summary>A loader diagnostic (catalog, signal map, parameters, calendars).</summary>
    public static CliFinding From(ContentDiagnostic diagnostic) =>
        new(diagnostic.Severity, diagnostic.Id, diagnostic.Source, diagnostic.Pointer, diagnostic.Message);

    /// <summary>A validator finding; its source is the file the caller named.</summary>
    public static CliFinding From(RuleDiagnostic diagnostic) =>
        new(diagnostic.Severity, diagnostic.Code, diagnostic.Source, diagnostic.Pointer, diagnostic.Message, diagnostic.RuleKey);

    /// <summary>A static-analysis finding.</summary>
    public static CliFinding From(AnalysisFinding finding) =>
        new(finding.Severity, finding.CheckId, finding.Source, finding.Pointer, finding.Message, finding.RuleKey);

    /// <summary>A layout error: the file is not where the layout (README, "Folder map") says it must be.</summary>
    public static CliFinding Layout(string code, string source, string message) =>
        new(ContentSeverity.Error, code, source, string.Empty, message);
}
