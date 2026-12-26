using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>
/// <c>concat({const: separator}, value, value, ...)</c>: the values in order with the separator between them. A missing or blank value is
/// left out with its separator, so no text starts, ends or doubles with one; none left gives null.
/// </summary>
internal sealed class ConcatFunction : ITransformFunction
{
    public string Name => "concat";

    public int MinArguments => 3;

    public int? MaxArguments => null;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments)
    {
        var reasons = new List<string>();
        if (arguments[0] is not { IsConstant: true, Constant: string })
        {
            reasons.Add("argument 1, the separator, must be a constant text (it may be empty)");
        }

        if (arguments.Skip(1).All(argument => argument.IsConstant))
        {
            reasons.Add("none of the values is a source column");
        }

        if (arguments.Skip(1).Any(argument => argument is { IsConstant: true, Constant: not (string or bool or long or decimal) }))
        {
            reasons.Add("a constant among the values must be a single value");
        }

        return reasons;
    }

    public TransformResult Apply(IReadOnlyList<object?> arguments)
    {
        var values = arguments.Skip(1).Select(TransformValues.Text).Where(text => !string.IsNullOrWhiteSpace(text)).ToList();
        return TransformResult.Of(values.Count > 0 ? string.Join((string?)arguments[0], values) : null);
    }
}
