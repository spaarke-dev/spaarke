using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// The parts of a validation report. Every one is a member of the stored report, also when it is null or empty. It holds no time and no id
/// of the validation run, so the same inputs give the same report.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="Registry.ValidationCheckResult"/>, one section. Extension:
/// it knows no batch, table or run. Cost of doing nothing: there is no report to approve.</remarks>
public sealed record ValidationReport
{
    public required Guid BatchId { get; init; }

    /// <summary>The extract run and the map run whose rows were checked.</summary>
    public required Guid ExtractRunId { get; init; }

    public required Guid MapRunId { get; init; }

    /// <summary>The mapping version the map run used, and the hash of its content.</summary>
    public required int MappingVersion { get; init; }

    public required string MappingHash { get; init; }

    /// <summary>Whether the batch must not become Validated.</summary>
    public required bool Blocked { get; init; }

    /// <summary>The sections that block.</summary>
    public required IReadOnlyCollection<string> BlockingChecks { get; init; }

    /// <summary>The required sections that no registered check gives.</summary>
    public required IReadOnlyCollection<string> NotBuilt { get; init; }

    /// <summary>The sections whose check did not run, each with the reason.</summary>
    public required IReadOnlyDictionary<string, string> NotRun { get; init; }

    /// <summary>The hash of the canonical trigger policy; null exactly when the report blocks.</summary>
    public required string? TriggerPolicyHash { get; init; }

    /// <summary>The batch's fallback team, or null when it has none.</summary>
    public required Guid? FallbackTeam { get; init; }

    /// <summary>How many enabled people that team has. Null without a team; beside a team it means "not known", and the report blocks.</summary>
    public required long? FallbackTeamPeople { get; init; }

    /// <summary>The counts by target table; empty when no row was mapped.</summary>
    public required IReadOnlyDictionary<string, ValidationReportTable> Tables { get; init; }

    /// <summary>The checks' sections by name. Every list in one is stored as <see cref="ReportList"/> writes it.</summary>
    public required IReadOnlyDictionary<string, JsonObject> Sections { get; init; }

    /// <summary>The profile's sections by name.</summary>
    public required IReadOnlyDictionary<string, JsonNode?> Profile { get; init; }

    /// <summary>The rules that are checked after the load only.</summary>
    public required IReadOnlyCollection<string> CheckedAtVerify { get; init; }

    /// <summary>The list of rejected and warned rows.</summary>
    public required StagedRowsCsv RowsCsv { get; init; }
}

/// <summary>
/// What became of the rows of one target table. The accepted rows are the mapped ones without the rejected, dropped and skipped ones.
/// </summary>
public sealed record ValidationReportTable
{
    /// <summary>The source rows read.</summary>
    public required long In { get; init; }

    /// <summary>The source rows a filter left out.</summary>
    public required long Filtered { get; init; }

    public required long Mapped { get; init; }

    public required long Rejected { get; init; }

    public required long Dropped { get; init; }

    public required long Skipped { get; init; }

    /// <summary>The rows with a warning, accepted or not.</summary>
    public required long Warned { get; init; }

    /// <summary>The accepted rows that make a record, and those that change one. Null: not known, and the report blocks.</summary>
    public required long? Creates { get; init; }

    public required long? Updates { get; init; }

    /// <summary>The accepted rows the trigger policy makes live, baselines and leaves unmonitored. Null: not known, and the report blocks.</summary>
    public required long? Live { get; init; }

    public required long? Baselined { get; init; }

    public required long? DontMonitor { get; init; }

    /// <summary>The table's decision list.</summary>
    public required StagedDecisionList Decisions { get; init; }

    /// <summary>The number and the hash of its accepted rows (<see cref="AcceptedRows.HashAsync"/>).</summary>
    public required AcceptedRowsContent Accepted { get; init; }
}

/// <summary>The list of rejected and warned rows as it is stored.</summary>
/// <param name="File">Its name and hash.</param>
/// <param name="Rows">How many lines it has, without the heading.</param>
public sealed record StagedRowsCsv(StagedTextFile File, long Rows);
