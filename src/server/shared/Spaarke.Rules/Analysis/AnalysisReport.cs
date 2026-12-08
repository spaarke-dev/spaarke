using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

/// <summary>
/// One finding of the static analysis: which check found it (a stable <c>SAnnn</c> id), how serious it is under the settings in force,
/// the rule it is about, where in the file it is, and a message. The shape follows the validator's <c>RuleDiagnostic</c>
/// (task 105): tools match on <see cref="CheckId"/> and <see cref="Pointer"/>, never on <see cref="Message"/> (spec FR-08).
/// </summary>
/// <param name="CheckId">The stable check id (<see cref="AnalysisChecks"/>), for example <c>SA101</c>.</param>
/// <param name="Severity">The check's default severity, or the one the <see cref="AnalysisSettings"/> gave it.</param>
/// <param name="RuleKey">The rule key of the rule the finding is about, or empty when it is about a catalog or signal-map file.</param>
/// <param name="Pointer">The RFC 6901 JSON Pointer of the offending value inside the file named by <paramref name="Source"/>; empty is the whole document.</param>
/// <param name="Message">Human-readable text. Not a contract.</param>
/// <param name="Value">The offending code, key or kind, or null.</param>
/// <param name="Source">The caller-supplied name of the file the finding is in (may be empty).</param>
public sealed record AnalysisFinding(
    string CheckId,
    ContentSeverity Severity,
    string RuleKey,
    string Pointer,
    string Message,
    string? Value = null,
    string Source = "")
{
    /// <summary><c>source#pointer</c>; the source is left out when the caller gave none.</summary>
    public string Location => Source.Length == 0 ? "#" + Pointer : Source + "#" + Pointer;

    /// <inheritdoc />
    public override string ToString() => Location + " [" + CheckId + "] " + Message;
}

/// <summary>
/// The result of one static-analysis run: every finding, in a fixed order, so the same inputs always give the same list and the
/// same bytes (spec NFR-01). A clean rule set gives an empty report. The CLI <c>analyze</c> command (task 200) and CI read it.
/// </summary>
public sealed class AnalysisReport
{
    /// <summary>A report with no findings.</summary>
    public static AnalysisReport Empty { get; } = new([]);

    /// <summary>Builds a report from <paramref name="findings"/>, putting them in the report order (see <see cref="Order"/>).</summary>
    /// <param name="findings">The findings, in any order.</param>
    public AnalysisReport(IEnumerable<AnalysisFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var ordered = findings.ToList();
        ordered.Sort(Order);
        Findings = ordered;
    }

    /// <summary>Every finding, ordered by file, rule key, pointer, check id, value, then message (all ordinal).</summary>
    public IReadOnlyList<AnalysisFinding> Findings { get; }

    /// <summary>The error findings.</summary>
    public IEnumerable<AnalysisFinding> Errors => Findings.Where(f => f.Severity == ContentSeverity.Error);

    /// <summary>The warning findings.</summary>
    public IEnumerable<AnalysisFinding> Warnings => Findings.Where(f => f.Severity == ContentSeverity.Warning);

    /// <summary>True when there is at least one error. CI fails on it.</summary>
    public bool HasErrors => Findings.Any(f => f.Severity == ContentSeverity.Error);

    /// <summary>True when there are no findings at all.</summary>
    public bool IsClean => Findings.Count == 0;

    /// <summary>True when some finding came from <paramref name="checkId"/>.</summary>
    public bool Has(string checkId) => Findings.Any(f => string.Equals(f.CheckId, checkId, StringComparison.Ordinal));

    /// <summary>The findings of <paramref name="checkId"/>.</summary>
    public IEnumerable<AnalysisFinding> Of(string checkId) => Findings.Where(f => string.Equals(f.CheckId, checkId, StringComparison.Ordinal));

    /// <summary>The total order of the report: source, rule key, pointer, check id, value, message; every comparison ordinal.</summary>
    public static int Order(AnalysisFinding left, AnalysisFinding right)
    {
        var result = string.CompareOrdinal(left.Source, right.Source);
        if (result != 0)
        {
            return result;
        }

        result = string.CompareOrdinal(left.RuleKey, right.RuleKey);
        if (result != 0)
        {
            return result;
        }

        result = string.CompareOrdinal(left.Pointer, right.Pointer);
        if (result != 0)
        {
            return result;
        }

        result = string.CompareOrdinal(left.CheckId, right.CheckId);
        if (result != 0)
        {
            return result;
        }

        result = string.CompareOrdinal(left.Value ?? string.Empty, right.Value ?? string.Empty);
        return result != 0 ? result : string.CompareOrdinal(left.Message, right.Message);
    }
}
