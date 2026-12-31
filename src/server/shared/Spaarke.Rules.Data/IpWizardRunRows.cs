using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Spaarke.Rules.Data;

/// <summary>What a right's facts need of the wizard run that created it: the run's family and whether it has completed.</summary>
/// <param name="FamilyId">The run's family; an empty id when the row names none, which is no right's family.</param>
/// <param name="Completed">Whether the run has completed.</param>
internal sealed record IpWizardRunState(Guid FamilyId, bool Completed);

/// <summary>The wizard runs of a page of rights, read by the run id column and not by the row's own id. Read for <see cref="IpFactAssembly.LinksPending"/> only.</summary>
/// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: <c>IpWizardRunWriter.FindAsync</c> of the BFF, which reads one run with every column. Extension: it is
/// the writer of the table and stays in the BFF; its names and codes are held equal to these by a test. Cost of doing nothing: a right whose links are not all written would be
/// judged as a right without links.</remarks>
internal static class IpWizardRunRows
{
    /// <summary>The table of the runs.</summary>
    internal const string Table = "sprk_ipwizardrun";

    /// <summary>The run's id, as text.</summary>
    internal const string RunIdColumn = "sprk_runid";

    /// <summary>The run's family.</summary>
    internal const string FamilyColumn = "sprk_regardingipfamily";

    /// <summary>How far the run is.</summary>
    internal const string StatusColumn = "sprk_status";

    /// <summary>The status of a run that has written everything.</summary>
    internal const int CompletedStatus = 100000002;

    /// <summary>The columns a run is read with.</summary>
    internal static readonly IReadOnlyList<string> Columns = [RunIdColumn, FamilyColumn, StatusColumn];

    /// <summary>The runs at <paramref name="runIds"/>, by run id; an id that no run has is not in the answer.</summary>
    /// <exception cref="IpFactsNotReadException">Two rows hold one run id, or the rows were not all read.</exception>
    internal static async Task<IReadOnlyDictionary<Guid, IpWizardRunState>> ReadAsync(
        IGenericEntityService entities, IEnumerable<Guid> runIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        var runs = new Dictionary<Guid, IpWizardRunState>();
        foreach (var group in runIds.Distinct().Chunk(WholeRead.IdsPerQuery))
        {
            var query = new QueryExpression(Table) { ColumnSet = new ColumnSet([.. Columns]) };
            query.Criteria.AddCondition(RunIdColumn, ConditionOperator.In, group.Select(id => (object)id.ToString("D")).ToArray());
            foreach (var row in await WholeRead.RowsAsync(entities, query, ct).ConfigureAwait(false))
            {
                if (!Guid.TryParse(row.GetAttributeValue<string>(RunIdColumn), out var runId))
                    throw new IpFactsNotReadException("A wizard run was read without its run id.");
                if (!runs.TryAdd(runId, StateOf(row)))
                    throw new IpFactsNotReadException("Two wizard run rows hold one run id.");
            }
        }

        return runs;
    }

    private static IpWizardRunState StateOf(Entity row) => new(
        row.GetAttributeValue<EntityReference>(FamilyColumn)?.Id ?? Guid.Empty,
        row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value == CompletedStatus);
}
