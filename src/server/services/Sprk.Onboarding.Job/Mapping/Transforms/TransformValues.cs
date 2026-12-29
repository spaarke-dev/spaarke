using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>What the transform functions share: how a staged value reads as text, and the words of the argument checks.</summary>
internal static class TransformValues
{
    private const string StagedDateFormat = "yyyy-MM-ddTHH:mm:sszzz"; // what parse_date gives

    /// <summary>
    /// A staged value as text, the same on every machine: a text as it is, a number in digits with a point and no trailing zeros, a
    /// two-option value as <c>true</c> or <c>false</c>. Null for null.
    /// </summary>
    public static string? Text(object? value) => value switch
    {
        null => null,
        string text => text,
        bool flag => flag ? "true" : "false",
        decimal number => number.ToString("0.############################", CultureInfo.InvariantCulture),
        IFormattable other => other.ToString(null, CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"A staged value of type {value.GetType().Name} is not supported.", nameof(value)),
    };

    /// <summary>The value's text without the space around it, or null when there is none: null, empty and blank are the same absence.</summary>
    public static string? Trimmed(object? value) => Text(value)?.Trim() is { Length: > 0 } text ? text : null;

    /// <summary>The day, time and offset that a staged date states, or null when the value states none.</summary>
    public static DateTimeOffset? Moment(object? value) =>
        value is string text && DateTimeOffset.TryParseExact(text, StagedDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment)
            ? moment
            : null;

    /// <summary>The constant text of argument <paramref name="index"/>, or null when it is a column, another kind of value or empty.</summary>
    public static string? ConstantText(IReadOnlyList<TransformArgument> arguments, int index) =>
        arguments[index] is { IsConstant: true, Constant: string { Length: > 0 } text } ? text : null;

    /// <summary>The reason when argument <paramref name="index"/> is not a source column.</summary>
    public static bool IsNoColumn(IReadOnlyList<TransformArgument> arguments, int index, [NotNullWhen(true)] out string? reason)
    {
        reason = arguments[index].IsConstant ? $"argument {index + 1} must be a source column" : null;
        return reason is not null;
    }
}

/// <summary>The reason codes of a transform that cannot take a row's value. Safe to log.</summary>
internal static class TransformErrorCodes
{
    public const string DateInvalid = "date-invalid";
    public const string DateNotInZone = "date-not-in-zone";
    public const string NumberInvalid = "number-invalid";
    public const string BoolUnknown = "bool-unknown";
    public const string SourceKeyEmpty = "source-key-empty";
    public const string ParentKeyIncomplete = "parent-key-incomplete";
    public const string CodeUnmapped = "code-unmapped";
}

/// <summary>A function of one source column that gives a text, or null when nothing is left. The column is its only argument.</summary>
internal abstract class TextFunction(string name) : ITransformFunction
{
    public string Name { get; } = name;

    public int MinArguments => 1;

    public int? MaxArguments => 1;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments) =>
        TransformValues.IsNoColumn(arguments, 0, out var reason) ? [reason] : [];

    public TransformResult Apply(IReadOnlyList<object?> arguments) =>
        TransformResult.Of(TransformValues.Text(arguments[0]) is { } text && Change(text) is { Length: > 0 } changed ? changed : null);

    /// <summary>Gives the changed text.</summary>
    protected abstract string Change(string text);
}
