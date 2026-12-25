using System.Text.Json.Nodes;

namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// One check of the validation stage (spec FR-09), which gives one section of the report. A check reads the batch's mapped rows from the
/// staging store and may read Dataverse; it writes nothing (FR-01).
/// </summary>
public interface IValidationCheck
{
    /// <summary>The name of the check's section in the report.</summary>
    string SectionName { get; }

    /// <summary>Checks the mapped rows of the batch <paramref name="batchId"/>.</summary>
    Task<ValidationCheckResult> CheckAsync(Guid batchId, CancellationToken ct);
}

/// <summary>What one check found.</summary>
/// <param name="Content">The report section: counts and listed values.</param>
/// <param name="Blocks">True when the batch must not become Validated, whatever the other checks say.</param>
/// <param name="Rows">The rows the check rejects or warns about.</param>
public sealed record ValidationCheckResult(JsonObject Content, bool Blocks, IReadOnlyList<RowFinding> Rows);

/// <summary>One row a check rejects or warns about.</summary>
/// <param name="Table">The target table.</param>
/// <param name="SourceId">The row's id in the source system.</param>
/// <param name="Severity">Whether the row is left out of the load.</param>
/// <param name="Code">A stable reason code, safe to log.</param>
/// <param name="Reason">The reason in words, for the report.</param>
public sealed record RowFinding(string Table, string SourceId, RowFindingSeverity Severity, string Code, string Reason);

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
