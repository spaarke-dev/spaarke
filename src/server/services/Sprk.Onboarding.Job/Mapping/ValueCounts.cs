namespace Sprk.Onboarding.Job.Mapping;

/// <summary>
/// How often each of the values met stood in a row. At most <see cref="MaxValues"/> distinct values are kept, those met first; the rows of
/// every further one are counted in one number, so the total is exact. A text longer than <see cref="MaxLength"/> is kept shortened: two
/// that differ only after the cut are one value.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: the dictionaries of <see cref="CodeLists.CodeListCounts"/> and
/// <see cref="Users.UserMapCounts"/>. Extension: both need the same bound. Cost of doing nothing: a free-text column mapped as a code holds
/// every text of the source in memory.</remarks>
internal sealed class ValueCounts(StringComparer comparer)
{
    public const int MaxValues = 10_000;

    /// <summary>The longest text kept, in characters.</summary>
    public const int MaxLength = 256;

    public const string CountColumn = "count";

    /// <summary>Stands, with true, beside a value that is shortened.</summary>
    public const string ShortenedColumn = "shortened";

    /// <summary>The number of rows whose value is not kept. It stands in a row of its own.</summary>
    public const string LeftOutColumn = "leftOut";

    private readonly Dictionary<string, long> _whole = new(comparer);
    private readonly Dictionary<string, long> _shortened = new(comparer);
    private long _leftOut;

    public void Add(string value)
    {
        var (counts, key) = value.Length > MaxLength ? (_shortened, Shortened(value)) : (_whole, value);
        if (counts.TryGetValue(key, out var count))
        {
            counts[key] = count + 1;
        }
        else if (_whole.Count + _shortened.Count < MaxValues)
        {
            counts.Add(key, 1);
        }
        else
        {
            _leftOut++;
        }
    }

    /// <summary>A staged row per kept value, under <paramref name="valueColumn"/>, and one for the values left out when there are any.</summary>
    public IEnumerable<Dictionary<string, object?>> Rows(string valueColumn)
    {
        foreach (var (value, count) in _whole)
        {
            yield return new() { [valueColumn] = value, [CountColumn] = count };
        }

        foreach (var (value, count) in _shortened)
        {
            yield return new() { [valueColumn] = value, [CountColumn] = count, [ShortenedColumn] = true };
        }

        if (_leftOut > 0)
        {
            yield return new() { [LeftOutColumn] = _leftOut };
        }
    }

    /// <summary>The start of the text. A surrogate pair is not cut in two: staging takes no half of one.</summary>
    private static string Shortened(string value) => value[..(char.IsHighSurrogate(value[MaxLength - 1]) ? MaxLength - 1 : MaxLength)];
}
