using System.Text.Json;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

/// <summary>
/// The load and publish validator for one rule document (spec FR-01, task 105). It reports every finding it can in one pass, as
/// structured <see cref="RuleDiagnostic"/>s (stable code, severity, rule key, JSON pointer), and never throws for bad content.
/// </summary>
/// <remarks>
/// <para><b>Passes.</b> (1) Shape: <see cref="RuleJson.Parse(string)"/> is the schema pass. The typed model mirrors the schema one to
/// one (a test compares them mechanically), so loading enforces required and unknown properties, types, closed sets, dates and
/// operators; a failure is <see cref="DiagnosticCodes.SchemaViolation"/> and the load error is the only finding, because the
/// document did not load. (2) Everything the model leaves to the validator: string patterns, limits and uniqueness; reserved names
/// and open sets (<see cref="RuleMarkers"/>); the parts each rule type requires and forbids; date-formula structure and order; match
/// tests; members and closure groups; outcomes. (3) References, when reference data is supplied in the
/// <see cref="RuleValidationContext"/>: every Action type, Task type, parameter, reminder set, calendar and fact exists.</para>
/// <para><b>No JSON Schema library.</b> The core may take no package but NodaTime (ADR-029, NFR-11; the purity test checks it), so
/// there is no schema-engine pass. The typed model plus these checks are the conformance pass; the schema files stay the
/// authoritative contract and the content CLI (task 200) can additionally run them through an external validator. The checks
/// below implement every <c>if/then</c>, <c>propertyNames</c>, <c>contains</c> and <c>dependentRequired</c> rule of
/// <c>rule.schema.json</c> that the model cannot express.</para>
/// <para><b>Determinism.</b> Pure function of the document and the context; the findings come in a fixed order; nothing reads the
/// clock, the culture or the host.</para>
/// </remarks>
public static class RuleValidator
{
    /// <summary>Where a rule sets the service-start flag (parameter 14b).</summary>
    public const string ServiceStartPointer = "/cycle/paidOtherChannelBeforeServiceStart";

    /// <summary>
    /// The one check behind <see cref="DiagnosticCodes.CycleServiceStartRefused"/> (task 405i): why <paramref name="cycle"/> is refused, or null.
    /// A cycle that sets <c>paidOtherChannelBeforeServiceStart</c> is refused until the conditions in the 405i brief are met. This validator asks
    /// it (save and publish), the release importer asks it before anything is stored, and the planner asks it for a rule that is already stored.
    /// </summary>
    public static string? ServiceStartRefusal(ParametersCycleSchedule? cycle) =>
        cycle is { PaidOtherChannelBeforeServiceStart: true }
            ? "the cycle sets paidOtherChannelBeforeServiceStart, which is refused until the conditions for the service start date are met; leave it out"
            : null;

    /// <summary>Validates rule JSON text: loads it strictly, then validates the document.</summary>
    /// <param name="json">The rule document text.</param>
    /// <param name="context">The reference data and stage; null means <see cref="RuleValidationContext.Empty"/>.</param>
    public static RuleValidationReport Validate(string json, RuleValidationContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        context ??= RuleValidationContext.Empty;

        if (RuleJson.TryParse(json, out var document, out var error))
        {
            return Validate(document, context);
        }

        var diagnostic = new RuleDiagnostic(
            DiagnosticCodes.SchemaViolation,
            ContentSeverity.Error,
            TryReadRuleKey(json),
            error.Pointer,
            "The text is not a schema v1 rule document: " + error.Detail,
            null,
            context.Source);
        return new RuleValidationReport([diagnostic]);
    }

    /// <summary>Validates a loaded rule document.</summary>
    /// <param name="document">The document.</param>
    /// <param name="context">The reference data and stage; null means <see cref="RuleValidationContext.Empty"/>.</param>
    public static RuleValidationReport Validate(RuleDocument document, RuleValidationContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new RuleValidationReport(new RuleChecker(document, context ?? RuleValidationContext.Empty).Run());
    }

    private static string TryReadRuleKey(string json)
    {
        try
        {
            using var parsed = JsonDocument.Parse(json);
            return parsed.RootElement.ValueKind == JsonValueKind.Object
                   && parsed.RootElement.TryGetProperty("ruleKey", out var key)
                   && key.ValueKind == JsonValueKind.String
                ? key.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
    }
}
