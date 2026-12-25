namespace Spaarke.Rules.Dates;

/// <summary>
/// Thrown when a date operator that schema v1 reserves is invoked (spec FR-01, FR-02; legacy review R6 c-f). The name is held for
/// a later minor version so that it never means anything else; until then no evaluator computes it.
/// </summary>
/// <remarks>
/// Reserved in v1: <c>plusBusinessDays</c>, <c>nextFixedDate</c>, <c>statedPeriod</c> (a <c>plus</c> whose period is an Action
/// fact) and the anchor kind <c>actionFactDate</c>. The validator rejects them at publish; this exception is the core's own
/// refusal if one ever reaches evaluation.
/// </remarks>
public sealed class ReservedOperatorException : Exception
{
    /// <summary>The operator names reserved in schema v1, in ordinal order.</summary>
    public static IReadOnlyList<string> ReservedOperators { get; } = ["actionFactDate", "nextFixedDate", "plusBusinessDays", "statedPeriod"];

    /// <summary>Creates the exception for the reserved operator <paramref name="operatorName"/>.</summary>
    public ReservedOperatorException(string operatorName)
        : base("The date operator '" + operatorName + "' is reserved in rule schema v1 and cannot be evaluated.")
    {
        OperatorName = operatorName;
    }

    /// <summary>The reserved operator that was invoked.</summary>
    public string OperatorName { get; }
}
