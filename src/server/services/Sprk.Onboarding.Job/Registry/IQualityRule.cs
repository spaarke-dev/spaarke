namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// One kind of data-quality rule a mapping definition may use (design §6.6): required, a range, a comparison of two columns. The rule
/// judges one mapped row and reads nothing else.
/// </summary>
public interface IQualityRule
{
    /// <summary>The name a mapping definition uses, for example <c>required</c>.</summary>
    string Name { get; }

    /// <summary>Judges <paramref name="row"/>, a mapped row by target column, with the arguments the definition gives the rule.</summary>
    /// <returns>Null when the row passes; otherwise what is wrong with it, in words, for the report.</returns>
    string? Judge(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments);
}

/// <summary>The quality rules a mapping definition may use, by name.</summary>
public sealed class QualityRuleRegistry(IEnumerable<IQualityRule> rules)
    : NamedRegistry<IQualityRule>("quality rule", rules, rule => rule.Name);
