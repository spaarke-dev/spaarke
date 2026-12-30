using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>
/// <c>parent_key(value, ...)</c>: the source id of a row's parent, which is what <c>source_key</c> gives on the parent's row for the same
/// values. The last value names the parent, the ones before it qualify it (a company, a constant). The last one missing: the row has no
/// parent, and the result is null. Another one missing fails the row, because the parent is then named by halves.
/// </summary>
internal sealed class ParentKeyFunction : ITransformFunction
{
    public string Name => "parent_key";

    public int MinArguments => 1;

    public int? MaxArguments => null;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments) => new SourceKeyFunction().CheckArguments(arguments);

    public TransformResult Apply(IReadOnlyList<object?> arguments) =>
        SourceKeyFunction.KeyOf(arguments) is { } key ? TransformResult.Of(key)
        : TransformValues.Trimmed(arguments[^1]) is null ? TransformResult.Of(null)
        : TransformResult.Failed(TransformErrorCodes.ParentKeyIncomplete, "The row names a parent, and a value that qualifies it is missing.");
}
