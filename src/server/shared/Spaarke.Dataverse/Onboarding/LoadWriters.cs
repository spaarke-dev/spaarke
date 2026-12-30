using Spaarke.Dataverse.Bulk;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>One writer of an import's loaded rows.</summary>
/// <param name="Writer">The full name of the type that sends the writes.</param>
/// <param name="Tables">The tables it writes, or null when its caller names the table.</param>
/// <param name="SuppressesFlows">Whether every write it sends carries <see cref="WriteRequestParameters.SuppressFlows"/>.</param>
public sealed record LoadWriter(string Writer, IReadOnlyCollection<string>? Tables, bool SuppressesFlows);

/// <summary>
/// Everything that writes the loaded rows of an import, as a closed list: a pass that comes later is a line of its own. A mapping may say that
/// an import starts no cloud flow only for a table whose writers all suppress them.
/// </summary>
/// <remarks>
/// <para>Component justification (CLAUDE.md section 11): Existing: the census of bulk senders in the ArchTests. Extension: a test's list cannot
/// be asked by the job. Cost of doing nothing: a mapping's word that no flow starts is taken for a pass that starts them.</para>
/// <para>Enforced by: <c>LoadWriterCensusTests</c>. It reads the job, the bulk writer and the onboarding namespaces; a pass written anywhere
/// else is not seen, so the tasks of such passes carry the rule (import-staging-plan D1; tasks 037, 061 and 062).</para>
/// </remarks>
public static class LoadWriters
{
    public static readonly IReadOnlyList<LoadWriter> All = [new(typeof(BulkRecordWriter).FullName!, null, SuppressesFlows: true)];

    /// <summary>The writers among <paramref name="writers"/> whose writes of <paramref name="table"/> start cloud flows.</summary>
    public static IEnumerable<LoadWriter> ThatStartFlows(IEnumerable<LoadWriter> writers, string table) =>
        writers.Where(writer => !writer.SuppressesFlows && (writer.Tables is null || writer.Tables.Contains(table, StringComparer.Ordinal)));
}
