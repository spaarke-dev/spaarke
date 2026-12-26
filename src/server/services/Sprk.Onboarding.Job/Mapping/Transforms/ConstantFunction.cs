using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary><c>constant({const})</c>: the same value on every row.</summary>
internal sealed class ConstantFunction : ITransformFunction
{
    public string Name => "constant";

    public int MinArguments => 1;

    public int? MaxArguments => 1;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments) =>
        arguments[0] is { IsConstant: true, Constant: string { Length: > 0 } or bool or long or decimal } ? [] : ["argument 1 must be a constant with a single value"];

    public TransformResult Apply(IReadOnlyList<object?> arguments) => TransformResult.Of(arguments[0]);
}
