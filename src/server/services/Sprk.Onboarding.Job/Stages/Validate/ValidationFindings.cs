using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// What the checks of one validation found: the sections, what blocks, and per table which rows are rejected and which have a warning. The
/// findings themselves go on to <see cref="RowsCsv"/>.
/// </summary>
/// <remarks>
/// It holds a position for each rejected or warned row and no finding. Component justification (CLAUDE.md section 11): Existing:
/// <see cref="RowsCsv"/>, a list for people. Extension: it cannot say how many rows its lines name. Cost of doing nothing: a row with two
/// defects counts twice, and nothing tells which rows to leave out.
/// </remarks>
internal sealed class ValidationFindings(RowsCsv csv, IReadOnlyList<string> tables, IReadOnlySet<string> allOrNothing)
{
    private readonly Dictionary<string, (HashSet<StagedRowPosition> Rejected, HashSet<StagedRowPosition> Warned)> _rows =
        tables.ToDictionary(table => table, _ => (new HashSet<StagedRowPosition>(), new HashSet<StagedRowPosition>()), StringComparer.Ordinal);

    /// <summary>The report's sections by name.</summary>
    public Dictionary<string, JsonObject> Sections { get; } = new(StringComparer.Ordinal);

    /// <summary>The sections that block the batch.</summary>
    public HashSet<string> Blocking { get; } = new(StringComparer.Ordinal);

    /// <summary>The required sections that no registered check gives.</summary>
    public List<string> NotBuilt { get; } = [];

    /// <summary>The sections whose check did not run, each with the reason.</summary>
    public Dictionary<string, string> NotRun { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether the batch must not become Validated.</summary>
    public bool Blocks => Blocking.Count + NotRun.Count > 0 || NotBuilt.Exists(name => !RequiredChecks.NotBlocking.Contains(name));

    /// <summary>Takes one finding of the check <paramref name="check"/>. A rejected row of an all-or-nothing table blocks under its name.</summary>
    /// <exception cref="InvalidOperationException">The mapping summary has no such table, so no count would hold the finding.</exception>
    public ValueTask AddAsync(string check, RowFinding finding, CancellationToken ct)
    {
        if (!_rows.TryGetValue(finding.Table, out var rows))
        {
            throw new InvalidOperationException($"The check '{check}' names a table that the mapping summary does not have.");
        }

        if (finding.Severity is RowFindingSeverity.Rejected)
        {
            rows.Rejected.Add(finding.Position);
            if (allOrNothing.Contains(finding.Table))
            {
                Blocking.Add(check);
            }
        }
        else
        {
            rows.Warned.Add(finding.Position);
        }

        return csv.AddAsync(check, finding, ct);
    }

    public IReadOnlyCollection<StagedRowPosition> Rejected(string table) => _rows.TryGetValue(table, out var rows) ? rows.Rejected : [];

    public long Warned(string table) => _rows.TryGetValue(table, out var rows) ? rows.Warned.Count : 0;
}
