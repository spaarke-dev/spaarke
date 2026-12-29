namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// One named function of the closed list a mapping definition may use (spec FR-06). A function computes a value from its arguments and,
/// where its name asks for it, from the batch's loaded definition (<c>code_list</c> its code lists, <c>user_ref</c> its users), with
/// what was read for that definition before the rows are mapped. It reads nothing while it computes, and the same arguments under the
/// same definition give the same result, so a load can be repeated and explained.
/// </summary>
public interface ITransformFunction
{
    /// <summary>The name a mapping definition uses, for example <c>trim</c>.</summary>
    string Name { get; }

    /// <summary>The fewest arguments the function takes. A definition with fewer does not load.</summary>
    int MinArguments { get; }

    /// <summary>The most arguments the function takes, or null when there is no limit. A definition with more does not load.</summary>
    int? MaxArguments { get; }

    /// <summary>
    /// Checks the arguments of one rule when the definition loads, before any row: a constant the function cannot work with (a time zone
    /// or a culture that does not exist), or a column where it needs a constant. Called with a number of arguments the function takes.
    /// </summary>
    /// <returns>Every reason the rule cannot be used, in words, for the loader's message; empty when there is none.</returns>
    IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments);

    /// <summary>
    /// Computes the value. <paramref name="arguments"/> are the values of the source columns and the constants the rule names, in its
    /// order. A value the function cannot take gives <see cref="TransformResult.Failed"/>, never an exception.
    /// </summary>
    TransformResult Apply(IReadOnlyList<object?> arguments);
}

/// <summary>One argument of a rule, as the definition states it.</summary>
/// <param name="SourceColumn">The source column that gives the value on each row, or null for a constant.</param>
/// <param name="Constant">The constant, which may be null. Always null for a source column, whose value no definition knows.</param>
public sealed record TransformArgument(string? SourceColumn, object? Constant)
{
    /// <summary>Whether the value is the same on every row.</summary>
    public bool IsConstant => SourceColumn is null;
}

/// <summary>The outcome of a transform for one row: a value, or the reason there is none.</summary>
public sealed record TransformResult
{
    private TransformResult(object? value, string? ruleDetail, string? errorCode, string? reason)
    {
        Value = value;
        RuleDetail = ruleDetail;
        ErrorCode = errorCode;
        Reason = reason;
    }

    /// <summary>The value; null is a value (the target stays empty). Null also when the transform failed.</summary>
    public object? Value { get; }

    /// <summary>
    /// What the field's provenance names as its rule when that depends on the row: which entry of a list gave the value, for example
    /// <c>docket_crosswalk:{entry key hash}</c>. The map stage keeps it with every row, so a function gives null when the rule as the
    /// definition states it says enough. It holds no customer value.
    /// </summary>
    public string? RuleDetail { get; }

    /// <summary>A stable reason code when the transform failed, safe to log; otherwise null.</summary>
    public string? ErrorCode { get; }

    /// <summary>The reason in words when the transform failed, for the report; otherwise null.</summary>
    public string? Reason { get; }

    /// <summary>The transform gave <paramref name="value"/>, by <paramref name="ruleDetail"/> where what gave it depends on the row.</summary>
    public static TransformResult Of(object? value, string? ruleDetail = null) => new(value, ruleDetail, null, null);

    /// <summary>The transform cannot take the row's value.</summary>
    public static TransformResult Failed(string errorCode, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(null, null, errorCode, reason);
    }
}
