using System.Text.Json.Nodes;

namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// One check of the validation stage (spec FR-09), which gives one section of the report. A check reads the batch's mapped rows from the
/// staging store and may read Dataverse. It writes no row of a table the job loads (FR-01); the one thing it may write is the batch's
/// own record, where it keeps a result that is a fact of the batch.
/// </summary>
public interface IValidationCheck
{
    /// <summary>The name of the check's section in the report.</summary>
    string SectionName { get; }

    /// <summary>Checks the mapped rows that <paramref name="context"/> names.</summary>
    /// <param name="context">The batch, the runs whose rows are checked, and the tables to check.</param>
    /// <param name="report">Takes one row the check rejects or warns about. The check hands over each finding as it finds it, awaits the
    /// call and keeps none, so a finding on every row costs no memory.</param>
    /// <param name="ct">Cancels the check.</param>
    Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct);
}

/// <summary>What a check is given. A check takes staged rows and counts under these run ids only.</summary>
/// <param name="BatchId">The batch.</param>
/// <param name="MapRunId">The map run whose rows and counts are checked.</param>
/// <param name="ExtractRunId">The extract run that map run read.</param>
/// <param name="Tables">The load plan's tables, each once, in load order. A check reads these, never the store's list of tables.</param>
public sealed record ValidationContext(Guid BatchId, Guid MapRunId, Guid ExtractRunId, IReadOnlyList<string> Tables);

/// <summary>What one check found, next to the rows it handed over.</summary>
/// <param name="Content">The report section: counts and listed values.</param>
/// <param name="Blocks">True when the batch must not become Validated, whatever the other checks say.</param>
public sealed record ValidationCheckResult(JsonObject Content, bool Blocks);

/// <summary>
/// Which staged row of a table: the part it is stored in and its place there, as <c>IStagingStore</c> keeps them. Two rows of one table
/// never share it, also when their source ids are missing or the same.
/// </summary>
/// <param name="Part">The part number, from 0.</param>
/// <param name="RowNumber">The row's 1-based number in the part, in the order the store returns.</param>
public readonly record struct StagedRowPosition(int Part, long RowNumber);

/// <summary>One row a check rejects or warns about.</summary>
/// <param name="Table">The target table.</param>
/// <param name="Position">Where the mapped row is staged.</param>
/// <param name="SourceId">The row's id in the source system, or null when the row has none.</param>
/// <param name="Severity">Whether the row is left out of the load.</param>
/// <param name="Code">A stable reason code, safe to log.</param>
/// <param name="Reason">The reason in words, for the report.</param>
public sealed record RowFinding(
    string Table, StagedRowPosition Position, string? SourceId, RowFindingSeverity Severity, string Code, string Reason);

/// <summary>What a finding does to its row.</summary>
public enum RowFindingSeverity
{
    /// <summary>The row is loaded and listed in the report.</summary>
    Warned,

    /// <summary>The row is not loaded.</summary>
    Rejected,
}

/// <summary>The checks of the validation stage, by section name.</summary>
public sealed class ValidationCheckRegistry(IEnumerable<IValidationCheck> checks)
    : NamedRegistry<IValidationCheck>("validation check", checks, check => check.SectionName);
