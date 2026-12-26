using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>
/// <c>parse_bool(column, {const: [Y, 1]}, {const: [N, 0]})</c>: true for a value of the first set, false for one of the second, compared as
/// text without regard to case and the space around it. Any other value fails; a missing one stays missing.
/// </summary>
internal sealed class ParseBoolFunction : ITransformFunction
{
    public string Name => "parse_bool";

    public int MinArguments => 3;

    public int? MaxArguments => 3;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments)
    {
        var reasons = new List<string>();
        if (TransformValues.IsNoColumn(arguments, 0, out var reason))
        {
            reasons.Add(reason);
        }

        if (arguments.Skip(1).Any(argument => argument.Constant is not IReadOnlyList<object?> { Count: > 0 } values || values.Any(value => TransformValues.Trimmed(value) is null)))
        {
            reasons.Add("arguments 2 and 3, the values for true and for false, must each be a constant list of values, none of them blank");
        }
        else if (((IReadOnlyList<object?>)arguments[1].Constant!).Any(value => Holds(arguments[2].Constant, TransformValues.Trimmed(value)!)))
        {
            reasons.Add("a value stands in both lists, for true and for false");
        }

        return reasons;
    }

    public TransformResult Apply(IReadOnlyList<object?> arguments) =>
        TransformValues.Trimmed(arguments[0]) is not { } text ? TransformResult.Of(null)
        : Holds(arguments[1], text) ? TransformResult.Of(true)
        : Holds(arguments[2], text) ? TransformResult.Of(false)
        : TransformResult.Failed(TransformErrorCodes.BoolUnknown, "The value is in neither list, for true or for false.");

    private static bool Holds(object? list, string text) =>
        ((IReadOnlyList<object?>)list!).Any(value => string.Equals(TransformValues.Trimmed(value), text, StringComparison.OrdinalIgnoreCase));
}
