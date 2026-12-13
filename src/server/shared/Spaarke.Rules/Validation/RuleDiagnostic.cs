using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

/// <summary>
/// One finding of the validator: a stable code, how serious it is, the rule it is about, where in the document it is, and a message.
/// Tools match on <see cref="Code"/> and <see cref="Pointer"/>, never on <see cref="Message"/> (FR-01).
/// </summary>
/// <param name="Code">The stable code (<see cref="DiagnosticCodes"/>), for example <c>RV050</c>.</param>
/// <param name="Severity">Error (the rule must not load or publish) or warning (a reviewer should look). Task 102's <see cref="ContentSeverity"/>.</param>
/// <param name="RuleKey">The rule key of the document, or empty when the finding is not about one rule (a catalog or signal-map finding) or the key could not be read.</param>
/// <param name="Pointer">The RFC 6901 JSON Pointer of the offending value; empty is the whole document.</param>
/// <param name="Message">Human-readable text. Not a contract.</param>
/// <param name="Value">The offending value (a code, a key, a pattern name), or null.</param>
/// <param name="Source">The caller-supplied name of the file the finding is in (may be empty).</param>
public sealed record RuleDiagnostic(
    string Code,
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
    public override string ToString() => Location + " [" + Code + "] " + Message;
}

/// <summary>The result of validating one rule document, or one content release.</summary>
public sealed class RuleValidationReport
{
    internal RuleValidationReport(IReadOnlyList<RuleDiagnostic> diagnostics)
    {
        Diagnostics = diagnostics;
    }

    /// <summary>Every finding, in a fixed order: the same input always gives the same list.</summary>
    public IReadOnlyList<RuleDiagnostic> Diagnostics { get; }

    /// <summary>The error findings.</summary>
    public IEnumerable<RuleDiagnostic> Errors => Diagnostics.Where(d => d.Severity == ContentSeverity.Error);

    /// <summary>The warning findings.</summary>
    public IEnumerable<RuleDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == ContentSeverity.Warning);

    /// <summary>True when there is at least one error. A rule with errors does not load or publish.</summary>
    public bool HasErrors => Diagnostics.Any(d => d.Severity == ContentSeverity.Error);

    /// <summary>True when there are no errors (warnings are allowed).</summary>
    public bool IsValid => !HasErrors;

    /// <summary>True when some finding has <paramref name="code"/>.</summary>
    public bool Has(string code) => Diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    /// <summary>The findings with <paramref name="code"/>.</summary>
    public IEnumerable<RuleDiagnostic> Of(string code) => Diagnostics.Where(d => string.Equals(d.Code, code, StringComparison.Ordinal));
}
