using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>What Dataverse says of one person's rights on the renewal rows, for the tests of the routes that ask: everything is granted until a test changes it.
/// </summary>
internal sealed class RenewalRowRights
{
    internal const string RowSet = "sprk_iprenewals";
    internal const string Privilege = "prvReadsprk_iprenewal";

    /// <summary>Read on the table; null: not answered.</summary>
    public bool? Table { get; set; } = true;

    /// <summary>The rights on every row that <see cref="Rows"/> does not name.</summary>
    public AccessRights? EachRow { get; set; } = AccessRights.Read | AccessRights.Write;

    /// <summary>The rights on one row; null: not answered.</summary>
    public Dictionary<Guid, AccessRights?> Rows { get; } = [];

    /// <summary>The field-secured renewal columns, which the person may not read.</summary>
    public HashSet<string> Secured { get; } = [];

    public bool ColumnsFault { get; set; }

    /// <summary>The rights on a record above the right (its parent, its family), by entity set; null: not answered. One that is not here is not expected.</summary>
    public Dictionary<(string Set, Guid Id), AccessRights?> Above { get; } = [];

    /// <summary>The field-secured columns of the right's table and the family's, which the person may not read.</summary>
    public HashSet<(string Table, string Column)> SecuredAbove { get; } = [];

    /// <summary>A table whose metadata is not answered.</summary>
    public string? FaultAbove { get; set; }

    /// <summary>Runs after an answer about a row, with how many were given.</summary>
    public Action<int>? AfterARow { get; set; }

    /// <summary>Who was asked about, in order: the table's privilege or the row.</summary>
    public List<(Guid Person, string What)> Asked { get; } = [];

    /// <summary>What was asked about the records above the right, in order: the record, or the table whose columns.</summary>
    public List<string> AskedAbove { get; } = [];

    private int _rowAnswers;

    public Task<bool?> HoldsAsync(Guid person, string privilege)
    {
        Asked.Add((person, privilege));
        return Task.FromResult(privilege == Privilege ? Table : throw new InvalidOperationException($"{privilege} was not expected."));
    }

    public Task<AccessRights?> OnRowAsync(Guid person, string entitySet, Guid id)
    {
        lock (Asked)
        {
            if (entitySet != RowSet)
                AskedAbove.Add($"{person:D} {entitySet} {id:D}");
            if (Above.TryGetValue((entitySet, id), out var above))
                return Task.FromResult(above);
            if (entitySet != RowSet)
                throw new InvalidOperationException($"{entitySet} was not expected.");
            Asked.Add((person, id.ToString("D")));
            var answer = Rows.TryGetValue(id, out var own) ? own : EachRow;
            AfterARow?.Invoke(++_rowAnswers);
            return Task.FromResult(answer);
        }
    }

    /// <summary>Whether this is the read that only finds which rows a right has, for the question about each.</summary>
    public static bool IsWhichRows(QueryExpression query) =>
        query.EntityName == IpRenewalPeriodWriter.Table && query.Criteria.Filters.Count > 0 && query.ColumnSet.Columns.SequenceEqual([IpRenewalPeriodWriter.RightColumn]);

    /// <summary>The metadata of the renewal columns, and nothing granted on a field-secured one.</summary>
    public void On(Mock<IGenericEntityService> entities)
    {
        foreach (var table in new[] { IpRenewalPeriodWriter.RightTable, "sprk_ipfamily" })
        {
            entities.Setup(e => e.GetColumnMetadataAsync(table, It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    AskedAbove.Add($"columns {table}");
                    return FaultAbove == table
                        ? Task.FromException<IReadOnlyDictionary<string, ColumnMetadata>>(new TimeoutException("scripted"))
                        : Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(IpRenewalDecisionWriter.InstructionColumns
                            .ToDictionary(c => c, c => new ColumnMetadata(c, null, null, SecuredAbove.Contains((table, c)), null)));
                });
        }

        entities.Setup(e => e.GetColumnMetadataAsync(IpRenewalPeriodWriter.Table, It.IsAny<CancellationToken>()))
            .Returns(() => ColumnsFault
                ? Task.FromException<IReadOnlyDictionary<string, ColumnMetadata>>(new TimeoutException("scripted"))
                : Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(IpRenewalDecisionWriter.PersonCloseRowColumns
                    .ToDictionary(c => c, c => new ColumnMetadata(c, null, null, Secured.Contains(c), null))));
    }

    /// <summary>For a double of the probe that is a mock.</summary>
    public void On(Mock<CallerRecordAccessProbe> probe)
    {
        probe.Setup(p => p.PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync(It.IsAny<Guid>(), Privilege, It.IsAny<CancellationToken>()))
            .Returns((Guid person, string privilege, CancellationToken _) => HoldsAsync(person, privilege));
        probe.Setup(p => p.GetPrincipalRightsAppOnlyOrUnknownAsync(It.IsAny<Guid>(), RowSet, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid person, string set, Guid id, CancellationToken _) => OnRowAsync(person, set, id));
    }

    /// <summary>Takes one thing away: what a test names. <paramref name="row"/> is one of the right's rows.</summary>
    public void Without(string what, Guid row)
    {
        switch (what)
        {
            case "the table": Table = false; break;
            case "an answer about the table": Table = null; break;
            case "a row": Rows[row] = AccessRights.None; break;
            case "an answer about a row": Rows[row] = null; break;
            case "a field-secured column": Secured.Add("sprk_paidon"); break;
            case "an answer about the columns": ColumnsFault = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(what), what, null);
        }
    }
}
