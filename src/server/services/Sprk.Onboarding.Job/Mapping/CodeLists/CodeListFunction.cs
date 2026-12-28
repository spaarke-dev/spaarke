using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.CodeLists;

/// <summary>
/// <c>code_list(column, {const: list})</c>: what the definition's code list gives for the value (spec FR-07). A missing or blank value
/// gives null, which is no code and not an unmapped one; it is counted as blank. A value the list lacks takes the list's default; without one the row's field
/// has no value. <see cref="CodeListTranslator.PrepareAsync"/> comes first.
/// </summary>
internal sealed class CodeListFunction(CodeListTranslator translator, CodeListCounts counts) : ITransformFunction
{
    public const string FunctionName = "code_list";

    public string Name => FunctionName;

    public int MinArguments => 2;

    public int? MaxArguments => 2;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments)
    {
        var reasons = new List<string>();
        if (TransformValues.IsNoColumn(arguments, 0, out var reason))
        {
            reasons.Add(reason);
        }

        if (TransformValues.ConstantText(arguments, 1) is null)
        {
            reasons.Add("argument 2, the list's name, must be a constant text");
        }

        return reasons;
    }

    public TransformResult Apply(IReadOnlyList<object?> arguments)
    {
        var list = translator.Translated((string)arguments[1]!);
        var rule = $"{FunctionName}:{list.List.Name}";
        if (TransformValues.Trimmed(arguments[0]) is not { } source)
        {
            counts.AddBlank(list.List);
            return TransformResult.Of(null, rule);
        }

        if (list.Values.TryGetValue(source, out var target))
        {
            return TransformResult.Of(target, rule);
        }

        counts.Add(list.List, source, defaulted: list.Default is not null);
        return list.Default is { } fallback
            ? TransformResult.Of(fallback, rule)
            : TransformResult.Failed(TransformErrorCodes.CodeUnmapped, $"The value is not in the code list '{list.List.Name}'.");
    }
}
