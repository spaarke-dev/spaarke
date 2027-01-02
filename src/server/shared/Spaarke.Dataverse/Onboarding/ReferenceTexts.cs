using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The codes of reference rows by id, as <see cref="RowFacts.FromValues"/> takes them for the lookups of a policy's <c>codeColumns</c>
/// (spaarke-data-onboarding-r1 task 045): the trimmed text of the match column, whether the row is active or not.
/// </summary>
/// <remarks>Not for concurrent use. Component justification (CLAUDE.md section 11): Existing: the job's code lists read the id of a text, not
/// the text of an id. Extension: the writer and the baseline pass cannot reference the job. Cost of doing nothing: validation, load and
/// baseline would each read the code of a row in their own way.</remarks>
public sealed class ReferenceTexts
{
    private readonly Dictionary<(TriggerPolicyCodeColumn Source, Guid Id), string?> _texts = [];

    /// <summary>Reads the texts of those of <paramref name="ids"/> that are not held yet.</summary>
    public async Task ReadAsync(IGenericEntityService dataverse, TriggerPolicyCodeColumn source, IEnumerable<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(ids);

        foreach (var chunk in ids.Where(id => id != Guid.Empty && !_texts.ContainsKey((source, id))).Distinct().Chunk(ReferenceRows.ValuesPerQuery))
        {
            var rows = await ReferenceRows.ReadAsync(
                dataverse, source, source.Table + "id", [.. chunk.Cast<object>()], onlyActive: false, ct).ConfigureAwait(false);
            foreach (var id in chunk)
            {
                _texts[(source, id)] = rows.GetValueOrDefault(id);
            }
        }
    }

    /// <summary>The text of the row, or null when it is not known: the row was not read, did not come back, or has no text.</summary>
    internal string? Of(TriggerPolicyCodeColumn source, Guid id) => _texts.GetValueOrDefault((source, id));
}

/// <summary>The one read of reference rows with the text of their match column.</summary>
internal static class ReferenceRows
{
    public const int ValuesPerQuery = 500;
    private const int PageSize = 5000;

    /// <summary>The rows by id whose <paramref name="column"/> is one of <paramref name="values"/>, each with the trimmed text of the match
    /// column, or null when that is blank.</summary>
    /// <exception cref="InvalidOperationException">The answer is not whole.</exception>
    public static async Task<Dictionary<Guid, string?>> ReadAsync(
        IGenericEntityService dataverse, TriggerPolicyCodeColumn source, string column, object[] values, bool onlyActive, CancellationToken ct)
    {
        var query = new QueryExpression(source.Table)
        {
            ColumnSet = new ColumnSet(source.Column),
            PageInfo = new PagingInfo { PageNumber = 1, Count = PageSize },
        };
        query.Criteria.AddCondition(column, ConditionOperator.In, values);
        if (onlyActive)
        {
            query.Criteria.AddCondition(TriggerPolicyCodeColumns.StateColumn, ConditionOperator.Equal, 0);
        }

        var rows = new Dictionary<Guid, string?>();
        while (true)
        {
            var page = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            if (page is null || (page.MoreRecords && page.Entities.Count == 0))
            {
                throw new InvalidOperationException($"The rows of {source.Table} did not all come back.");
            }

            foreach (var row in page.Entities)
            {
                rows[row.Id] = row.GetAttributeValue<object>(source.Column) is string text && text.Trim() is { Length: > 0 } code ? code : null;
            }

            if (!page.MoreRecords)
            {
                return rows;
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }
}
