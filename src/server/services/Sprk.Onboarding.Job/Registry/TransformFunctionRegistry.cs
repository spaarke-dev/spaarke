namespace Sprk.Onboarding.Job.Registry;

/// <summary>The closed set of transform functions, by name. A mapping definition that names another function does not load.</summary>
public sealed class TransformFunctionRegistry(IEnumerable<ITransformFunction> functions)
    : NamedRegistry<ITransformFunction>("transform function", functions, function => function.Name);
