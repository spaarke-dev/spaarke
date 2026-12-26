using System.Globalization;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>
/// <c>split(column, {const: separator}, {const: n})</c>: the n-th part of the text, from 1, without the white space around it. A text with
/// fewer parts gives null.
/// </summary>
internal sealed class SplitFunction : ITransformFunction
{
    public string Name => "split";

    public int MinArguments => 3;

    public int? MaxArguments => 3;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments)
    {
        var reasons = new List<string>();
        if (TransformValues.IsNoColumn(arguments, 0, out var reason))
        {
            reasons.Add(reason);
        }

        if (TransformValues.ConstantText(arguments, 1) is null)
        {
            reasons.Add("argument 2, the separator, must be a constant text");
        }

        if (arguments[2] is not { IsConstant: true, Constant: long and >= 1 and <= int.MaxValue })
        {
            reasons.Add("argument 3, the part, must be a constant whole number from 1");
        }

        return reasons;
    }

    public TransformResult Apply(IReadOnlyList<object?> arguments)
    {
        var parts = (TransformValues.Text(arguments[0]) ?? string.Empty).Split((string)arguments[1]!);
        return TransformResult.Of(TransformValues.Trimmed(parts.ElementAtOrDefault(Convert.ToInt32(arguments[2], CultureInfo.InvariantCulture) - 1)));
    }
}
