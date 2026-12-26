using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary><c>copy(column)</c>: the value as it is. The rule of every entry of an entity's <c>columns</c>.</summary>
internal sealed class CopyFunction : ITransformFunction
{
    public const string FunctionName = "copy";

    public string Name => FunctionName;

    public int MinArguments => 1;

    public int? MaxArguments => 1;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments) =>
        TransformValues.IsNoColumn(arguments, 0, out var reason) ? [$"{reason}; the function 'constant' takes a constant"] : [];

    public TransformResult Apply(IReadOnlyList<object?> arguments) => TransformResult.Of(arguments[0]);
}
