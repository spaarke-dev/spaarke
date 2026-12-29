using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>What the record rules found about the field mapping of a run: counts, and the rules. No value of a row and no id of one.</summary>
/// <param name="pairs">The rules that the load can use, from the read by which the rows were judged.</param>
internal sealed class JudgedFieldMapping(IReadOnlyList<FieldMappingPair> pairs)
{
    public IReadOnlyList<FieldMappingPair> Pairs => pairs;

    public FilingParentFillSummary Fills { get; } = new();

    /// <summary>Per table with field mapping the rows that were judged.</summary>
    public SortedDictionary<string, JudgedRows> Tables { get; } = new(StringComparer.Ordinal);

    /// <summary>Counts one judged row. A row of a table without field mapping is none.</summary>
    /// <param name="table">Its table.</param>
    /// <param name="waits">Whether it stands under a row of the batch: what the mapping says of it now counts for nothing.</param>
    /// <param name="fill">What the mapping came to; null when an earlier rule refused the row before it.</param>
    public void Add(string table, bool waits, FilingParentFill? fill)
    {
        if (!FieldMappingRules.Derivations.ContainsKey(table))
        {
            return;
        }

        if (!Tables.TryGetValue(table, out var rows))
        {
            Tables[table] = rows = new JudgedRows();
        }

        rows.Judged++;
        if (waits)
        {
            rows.Waiting++;
        }
        else if (fill is null)
        {
            rows.NotReached++;
        }
        else
        {
            Fills.Add(table, fill);
        }
    }

    internal sealed class JudgedRows
    {
        public long Judged { get; set; }

        /// <summary>The rows under a row of the batch.</summary>
        public long Waiting { get; set; }

        /// <summary>The rows that an earlier rule refused before the mapping.</summary>
        public long NotReached { get; set; }
    }
}

/// <summary>
/// Hands what the check of the record rules found about the field mapping to the check that reports it. It is given once, and only in the run
/// it was found in.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="OwnerAnswers"/> and <see cref="KeyIndexes"/>, which share
/// answers and keys in the same way. Extension: each holds one kind of thing. Cost of doing nothing: every row is judged a second time for its
/// counts.</remarks>
internal sealed class FieldMappingOfRun
{
    private (Guid MapRun, OwnerAnswersResult? First, JudgedFieldMapping Found)? _last;

    /// <summary>Drops what an earlier run left.</summary>
    public void Forget() => _last = null;

    public void Keep(ValidationContext context, JudgedFieldMapping found) => _last = (context.MapRunId, context.FirstOwnerAnswers, found);

    /// <summary>What was found in this run, or null.</summary>
    public JudgedFieldMapping? Take(ValidationContext context)
    {
        var last = _last;
        _last = null;
        return last is { } kept && kept.MapRun == context.MapRunId && ReferenceEquals(kept.First, context.FirstOwnerAnswers) ? kept.Found : null;
    }
}
