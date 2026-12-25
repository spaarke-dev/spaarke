namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// One named function of the closed list a mapping definition may use (spec FR-06). A function computes a value from its arguments and
/// nothing else: the same arguments give the same result, so a load can be repeated and explained.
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
    /// Computes the value. <paramref name="arguments"/> are the values of the source columns and the constants the rule names, in its
    /// order. A value the function cannot take gives <see cref="TransformResult.Failed"/>, never an exception.
    /// </summary>
    TransformResult Apply(IReadOnlyList<object?> arguments);
}

/// <summary>The outcome of a transform for one row: a value, or the reason there is none.</summary>
public sealed record TransformResult
{
    private TransformResult(object? value, string? errorCode, string? reason)
    {
        Value = value;
        ErrorCode = errorCode;
        Reason = reason;
    }

    /// <summary>The value; null is a value (the target stays empty). Null also when the transform failed.</summary>
    public object? Value { get; }

    /// <summary>A stable reason code when the transform failed, safe to log; otherwise null.</summary>
    public string? ErrorCode { get; }

    /// <summary>The reason in words when the transform failed, for the report; otherwise null.</summary>
    public string? Reason { get; }

    /// <summary>The transform gave <paramref name="value"/>.</summary>
    public static TransformResult Of(object? value) => new(value, null, null);

    /// <summary>The transform cannot take the row's value.</summary>
    public static TransformResult Failed(string errorCode, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(null, errorCode, reason);
    }
}
