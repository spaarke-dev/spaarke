using Sprk.Onboarding.Job.Mapping.Transforms;

namespace Sprk.Onboarding.Job.Registry.QualityRules;

/// <summary>
/// <c>dateOrder(column, column)</c>: the first date is not after the second. Equal dates pass, and so does a row in which one of the two is
/// blank.
/// </summary>
/// <remarks>
/// <para><b>Days and moments.</b> A staged date always has a time and an offset, and a source date without a time is staged as the first
/// moment of its day: midnight, or one o'clock where the clock skips midnight. So midnight stands for the day: when either date is at
/// midnight, the days the source shows are compared, and a day is not before a time within it. When both have another time, the moments are
/// compared, each with its own offset; but a pair on one day with a date at exactly one o'clock passes, because the rule cannot see whether
/// its source had a time. A time that is indeed midnight or one o'clock counts as its day too, which lets such a pair pass.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="RangeRule"/>. Extension: it compares with a constant. Cost of
/// doing nothing: a record that ends before it starts goes unseen.</para>
/// </remarks>
internal sealed class DateOrderRule : IQualityRule
{
    /// <summary>The first moment of a day whose midnight the clock skips.</summary>
    private static readonly TimeSpan SkippedMidnight = TimeSpan.FromHours(1);

    public string Name => "dateOrder";

    public IReadOnlyList<string> CheckArguments(TableDescriptor table, IReadOnlyList<string> arguments) =>
        arguments.Count != 2 ? ["it takes two columns, the earlier date first"]
        : arguments[0] == arguments[1] ? [.. RuleValues.Missing(table, arguments.Take(1)), "it names one column twice"]
        : [.. RuleValues.Missing(table, arguments)];

    public IReadOnlyList<string> ColumnsOf(IReadOnlyList<string> arguments) => arguments;

    public string? Judge(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments) =>
        TransformValues.Moment(row.GetValueOrDefault(arguments[0])) is { } first
        && TransformValues.Moment(row.GetValueOrDefault(arguments[1])) is { } second
        && IsAfter(first, second)
            ? $"{arguments[0]} is after {arguments[1]}."
            : null;

    public bool Compares(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments) =>
        arguments.Select(column => row.GetValueOrDefault(column)).ToList() is var values
        && (values.Exists(value => TransformValues.Trimmed(value) is null) || values.TrueForAll(value => TransformValues.Moment(value) is not null));

    private static bool IsAfter(DateTimeOffset first, DateTimeOffset second) =>
        first.TimeOfDay == TimeSpan.Zero || second.TimeOfDay == TimeSpan.Zero ? first.Date > second.Date
        : first > second && !(first.Date == second.Date && (first.TimeOfDay == SkippedMidnight || second.TimeOfDay == SkippedMidnight));
}
