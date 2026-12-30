namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// One kind of data-quality rule a mapping definition may use (design §6.6): required, a range, a comparison of two columns. The rule
/// judges one mapped row and reads nothing else.
/// </summary>
public interface IQualityRule
{
    /// <summary>The name a mapping definition uses, for example <c>required</c>.</summary>
    string Name { get; }

    /// <summary>
    /// Checks the arguments of one use of the rule when the definition loads, before any row: their number, a constant the rule cannot
    /// work with, and a column that <paramref name="table"/>, the descriptor of the table it judges, does not hold.
    /// </summary>
    /// <returns>Every reason the rule cannot be used, in words, for the loader's message; empty when there is none.</returns>
    IReadOnlyList<string> CheckArguments(TableDescriptor table, IReadOnlyList<string> arguments);

    /// <summary>The arguments that name a column the rule reads. The loader refuses one that the judged entity does not fill.</summary>
    IReadOnlyList<string> ColumnsOf(IReadOnlyList<string> arguments);

    /// <summary>Judges <paramref name="row"/>, a mapped row by target column, with the arguments the definition gives the rule.</summary>
    /// <returns>Null when the row passes; otherwise what is wrong with it, in words, for the report.</returns>
    string? Judge(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments);

    /// <summary>
    /// Whether the rule could compare the values of a row that passes. False says that one is of another type than the rule compares: the
    /// report counts such rows. A blank value is compared, as it passes.
    /// </summary>
    bool Compares(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments) => true;
}

/// <summary>The quality rules a mapping definition may use, by name.</summary>
public sealed class QualityRuleRegistry(IEnumerable<IQualityRule> rules)
    : NamedRegistry<IQualityRule>("quality rule", rules, rule => rule.Name);
