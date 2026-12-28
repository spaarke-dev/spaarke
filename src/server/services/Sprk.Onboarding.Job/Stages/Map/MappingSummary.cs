using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Map;

/// <summary>
/// What one map run did: the runs and the mapping version its rows come from, and either the tables it staged or why it stopped before the
/// first row. Exactly one of <see cref="Tables"/> and <see cref="Stop"/> is set, so a run that stopped never reads as one without rows.
/// </summary>
/// <remarks>
/// <para>It may hold a customer's own values: staging only, never a log line.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="ExtractSummary"/>. Extension: it describes source sets, not
/// target tables. Cost of doing nothing: nobody can tell a finished map run from half of one.</para>
/// </remarks>
public sealed record MappingSummary
{
    /// <summary>The map run. The names of its staged tables carry this id.</summary>
    public required Guid MapRunId { get; init; }

    /// <summary>The extract run whose rows were mapped.</summary>
    public required Guid ExtractRunId { get; init; }

    /// <summary>The mapping version that was applied.</summary>
    public required int MappingVersion { get; init; }

    /// <summary>The hash of that version's content.</summary>
    public required string MappingHash { get; init; }

    /// <summary>Every table of the load plan, in load order, one without a row included. Null: the run stopped.</summary>
    public IReadOnlyList<MappedTableCounts>? Tables { get; init; }

    /// <summary>Why the run stopped before it mapped a row, or null.</summary>
    public MappingStop? Stop { get; init; }

    /// <summary>Whether the run staged every row. Whether it is the batch's last map run is the reader's question.</summary>
    [JsonIgnore]
    [MemberNotNullWhen(true, nameof(Tables))]
    [MemberNotNullWhen(false, nameof(Stop))]
    public bool IsFinished => Stop is null;
}

/// <summary>The staged rows of one target table (<see cref="StagingPaths.MappedTable"/>).</summary>
/// <param name="Table">The table's logical name.</param>
/// <param name="Parts">How many parts are staged, numbered from 0; none is empty.</param>
/// <param name="Rows">How many rows they hold.</param>
/// <param name="Entities">The mapping entities that fill the table, in the order their rows stand.</param>
public sealed record MappedTableCounts(string Table, int Parts, long Rows, IReadOnlyList<MappedEntityCounts> Entities);

/// <summary>What became of the source rows of one mapping entity.</summary>
/// <param name="Entity">The entity's name in the definition.</param>
/// <param name="Set">The key of its source set in the extract summary.</param>
/// <param name="In">The rows read.</param>
/// <param name="Filtered">The rows a filter left out.</param>
/// <param name="Mapped">The rows staged.</param>
/// <param name="WithFieldError">The staged rows of which at least one field could not be mapped.</param>
/// <param name="AbsentColumns">The source columns the entity reads and no row of the set shows, by name: each was read as null. Empty for a
/// set without a row.</param>
public sealed record MappedEntityCounts(
    string Entity, string Set, long In, long Filtered, long Mapped, long WithFieldError, IReadOnlyList<string> AbsentColumns);

/// <summary>Why a map run stopped before its first row.</summary>
/// <param name="Code">The run's failure code.</param>
/// <param name="CodeLists">The errors of the code lists; empty for another reason.</param>
/// <param name="UserCauses">The number of entries of the users map that were not told, by cause; empty for another reason. The entries
/// themselves stand in staging under the run (<see cref="Mapping.Users.UserMapCounts"/>).</param>
/// <param name="Sources">What the mapping reads and the source or the extract does not have, by entity; empty for another reason. Empty with
/// <see cref="StageCodes.ExtractOutdated"/>: the version the extract used names another source, or cannot be read.</param>
public sealed record MappingStop(
    string Code, IReadOnlyList<MappingStopCodeList> CodeLists, IReadOnlyDictionary<string, long> UserCauses, IReadOnlyList<MappingStopSource> Sources);

/// <summary>What one mapping entity reads that is not there: its source set, or columns of it.</summary>
/// <param name="Entity">The entity's name in the definition.</param>
/// <param name="MissingSet">The name of the source set when there is none of that name; otherwise null.</param>
/// <param name="MissingColumns">The columns the set does not have, by name; empty when the set itself is missing.</param>
public sealed record MappingStopSource(string Entity, string? MissingSet, IReadOnlyList<string> MissingColumns);

/// <summary>One error of a code list.</summary>
/// <param name="List">The list's name.</param>
/// <param name="Target">The target value as text, or null when the fault is the list's target column.</param>
/// <param name="Reason">The reason in words, without the value.</param>
public sealed record MappingStopCodeList(string List, string? Target, string Reason);

/// <summary>Reads the mapping summary, so that its form is known in one place.</summary>
/// <remarks>
/// The summary may be that of an earlier run. A decision may rest on it only when its run is Completed and is the batch's last map run, and
/// when it <see cref="MappingSummary.IsFinished"/>.
/// </remarks>
public sealed class MappingSummaryReader(IStagingStore staging)
{
    internal static BinaryData Write(MappingSummary summary) => BinaryData.FromObjectAsJson(summary, ExtractReader.Json);

    /// <summary>The batch's mapping summary, or null when no map run has written one.</summary>
    /// <exception cref="InvalidDataException">It states both its tables and a stop, or neither.</exception>
    public async Task<MappingSummary?> ReadAsync(Guid batchId, CancellationToken ct)
    {
        var summary = (await staging.GetReportAsync(batchId, StagingReportName.MappingSummary, ct).ConfigureAwait(false))
            ?.ToObjectFromJson<MappingSummary>(ExtractReader.Json);
        return summary is null || summary.Tables is null != summary.Stop is null
            ? summary
            : throw new InvalidDataException("A mapping summary states either its tables or why the run stopped.");
    }
}
