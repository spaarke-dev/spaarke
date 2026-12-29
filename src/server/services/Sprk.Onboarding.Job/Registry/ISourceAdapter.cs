namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// Reads one kind of source (spec FR-12): the source sets it holds, and the rows of each. An adapter streams; it never holds a whole
/// source in memory, writes nothing, and calls no Dataverse (FR-01).
/// </summary>
public interface ISourceAdapter
{
    /// <summary>The source kind a mapping definition names, for example <c>csv</c>.</summary>
    string Name { get; }

    /// <summary>The source sets of <paramref name="source"/> with their columns.</summary>
    Task<SourceSchema> ReadSchemaAsync(SourceReference source, CancellationToken ct);

    /// <summary>
    /// Streams the rows of the source set <paramref name="sourceSet"/>, in source order. A row that cannot be read is a
    /// <see cref="SourceRow"/> with an <see cref="SourceRow.Error"/>; the rows after it are still read.
    /// </summary>
    IAsyncEnumerable<SourceRow> StreamRowsAsync(SourceReference source, string sourceSet, CancellationToken ct);
}

/// <summary>What an adapter opens, and how.</summary>
/// <param name="Location">The file or database, as the adapter addresses it. Never holds a secret (ADR-028).</param>
/// <param name="Options">The adapter's settings by name (a delimiter, an encoding), as the mapping definition gives them.</param>
/// <param name="SourceSystem">The batch's source system. A source that names its own system must name this one.</param>
public sealed record SourceReference(string Location, IReadOnlyDictionary<string, string> Options, string SourceSystem);

/// <summary>The source sets of one source.</summary>
public sealed record SourceSchema(IReadOnlyList<SourceSet> Sets);

/// <summary>One table-like part of a source (a file, a sheet, a database table) and its columns, in source order.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Columns">Its columns.</param>
/// <param name="ColumnsFromData">Whether <paramref name="Columns"/> are only those its rows show, because nothing else in the source names
/// them. A column that is not among them then has no value on any row. False: a column that is not among them does not exist.</param>
public sealed record SourceSet(string Name, IReadOnlyList<string> Columns, bool ColumnsFromData = false);

/// <summary>One row as read: its values, or why it could not be read.</summary>
/// <param name="RowNumber">The row's 1-based number in its source set, which every message about the row states.</param>
/// <param name="Values">The values of every column of the set, in the types <c>IStagingStore</c> takes; a column the row has no value for is
/// null, never missing. Empty when <paramref name="Error"/> is set.</param>
/// <param name="Error">Why the row could not be read, or null.</param>
public sealed record SourceRow(long RowNumber, IReadOnlyDictionary<string, object?> Values, SourceRowError? Error = null);

/// <summary>Why a source row could not be read.</summary>
/// <param name="Location">The file, and the sheet where there is one.</param>
/// <param name="Code">A stable reason code, safe to log.</param>
/// <param name="Reason">The reason in words, for the report. It holds no cell value.</param>
public sealed record SourceRowError(string Location, string Code, string Reason);

/// <summary>The source kinds the job can read, by name.</summary>
public sealed class SourceAdapterRegistry(IEnumerable<ISourceAdapter> adapters)
    : NamedRegistry<ISourceAdapter>("source adapter", adapters, adapter => adapter.Name);
