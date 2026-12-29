using Sprk.Onboarding.Job.Mapping.Transforms;

namespace Sprk.Onboarding.Job.Registry.QualityRules;

/// <summary>
/// <c>oneOf(column, value, ...)</c>: the value is one of those listed. A number is compared as a number (<c>1.0</c> is 1), anything else as
/// text, exactly, without the space around it. A blank value passes.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="RangeRule"/>. Extension: a list has no order. Cost of doing
/// nothing: a text column takes values the target never has.</remarks>
internal sealed class OneOfRule : IQualityRule
{
    public string Name => "oneOf";

    public IReadOnlyList<string> CheckArguments(TableDescriptor table, IReadOnlyList<string> arguments) =>
    [
        .. arguments.Count < 2 ? ["it takes a column and at least one value"] : Array.Empty<string>(),
        .. RuleValues.Missing(table, arguments.Take(1)),
        .. Enumerable.Range(1, Math.Max(0, arguments.Count - 1)).Where(index => TransformValues.Trimmed(arguments[index]) != arguments[index])
            .Select(index => $"argument {index + 1} is blank or has white space around it, so it would never match"),
    ];

    public IReadOnlyList<string> ColumnsOf(IReadOnlyList<string> arguments) => [.. arguments.Take(1)];

    public string? Judge(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments)
    {
        var value = row.GetValueOrDefault(arguments[0]);
        return TransformValues.Trimmed(value) is not { } text || arguments.Skip(1).Any(listed => IsSame(value, text, listed))
            ? null
            : $"{arguments[0]} is none of the listed values.";
    }

    private static bool IsSame(object? value, string text, string listed) =>
        value is long or decimal or double ? RuleValues.Number(listed) is { } number && RuleValues.Compare(value, number) == 0 : text == listed;
}
