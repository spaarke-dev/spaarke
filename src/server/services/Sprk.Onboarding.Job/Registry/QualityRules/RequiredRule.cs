using Sprk.Onboarding.Job.Mapping.Transforms;

namespace Sprk.Onboarding.Job.Registry.QualityRules;

/// <summary><c>required(column, ...)</c>: each of the columns has a value. An empty and a blank text are no value.</summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: none; it is the first quality rule. Extension: the column metadata does
/// not say whether a column must be filled. Cost of doing nothing: no mapping can ask for a value.</remarks>
internal sealed class RequiredRule : IQualityRule
{
    /// <summary>The rule's name. The section <c>schema</c> runs this rule, and the section <c>plausibility</c> every other one.</summary>
    public const string RuleName = "required";

    public string Name => RuleName;

    public IReadOnlyList<string> CheckArguments(TableDescriptor table, IReadOnlyList<string> arguments) =>
        arguments.Count == 0 ? ["it takes at least one column of the table"]
        : [.. RuleValues.Missing(table, arguments)];

    public IReadOnlyList<string> ColumnsOf(IReadOnlyList<string> arguments) => arguments;

    public string? Judge(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments) =>
        arguments.Where(column => TransformValues.Trimmed(row.GetValueOrDefault(column)) is null).ToList() is { Count: > 0 } missing
            ? $"There is no value for {string.Join(", ", missing)}."
            : null;
}
