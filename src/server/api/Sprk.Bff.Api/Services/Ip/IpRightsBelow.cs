using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>A right that names another as its parent, with the filing type and the office it has stored.</summary>
internal sealed record IpRightBelow(Guid Id, Guid? FilingTypeId, Guid? OfficeId);

/// <summary>
/// The rights directly below a right in a person's request: the application lists them, and the person's own read says which of them they can open. A right they
/// can't open is never named or counted in an answer or a log: the caller of these reads refuses with one text, or leaves the right to the follow-up.
/// </summary>
/// <remarks>Component justification (CLAUDE.md �11). Existing: the key-field change and the copy of a corrected date each listed them with the person's own filter
/// on the parent. Extension: both need the same two questions, and neither is the other's part. Cost of doing nothing: the two lists could answer differently for
/// one right. A static class that takes its dependencies (ADR-010). A read that faults, or a list that is not complete, throws.</remarks>
internal static class IpRightsBelow
{
    private const int PageSize = 5000;

    /// <summary>How many rights one question of the person names.</summary>
    internal const int AskedAtOnce = 50;

    private const string IdColumn = "sprk_iprightid";

    /// <summary>Every right whose parent is <paramref name="parentId"/>, as the application reads them.</summary>
    internal static async Task<IReadOnlyList<IpRightBelow>> ListAsync(IGenericEntityService entities, Guid parentId, CancellationToken ct)
    {
        var query = new QueryExpression(IpFamilyInvariant.RightTable)
        {
            ColumnSet = new ColumnSet(IpIdentity.FilingTypeColumn, IpIdentity.OfficeColumn),
            PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition(IpClassificationRules.ParentColumn, ConditionOperator.Equal, parentId);
        var answer = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return answer.MoreRecords
            ? throw new InvalidOperationException("The rights below could not be read in one page.")
            : [.. answer.Entities.Select(r => new IpRightBelow(
                r.Id, IpFilingTypeReader.LookupOf(r, IpIdentity.FilingTypeColumn), IpFilingTypeReader.LookupOf(r, IpIdentity.OfficeColumn)))];
    }

    /// <summary>Which of <paramref name="rights"/> the person can open, by their own read. With none there is nothing to ask.</summary>
    internal static async Task<IReadOnlySet<Guid>> OpenedAsync(IDataverseUserClient user, IReadOnlyCollection<Guid> rights, CancellationToken ct)
    {
        var opened = new HashSet<Guid>();
        foreach (var asked in rights.Chunk(AskedAtOnce))
        {
            var answer = await user.GetAsync(
                $"sprk_iprights?$select={IdColumn}&$filter={string.Join(" or ", asked.Select(id => $"{IdColumn} eq {id:D}"))}", ct).ConfigureAwait(false);
            if (answer is not { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } body } || !body.TryGetProperty("value", out var rows)
                || rows.ValueKind != JsonValueKind.Array || body.TryGetProperty("@odata.nextLink", out _))
            {
                throw new InvalidOperationException("Which of the rights below the caller can open was not answered.");
            }

            opened.UnionWith(rows.EnumerateArray().Select(r => r.GetProperty(IdColumn).GetGuid()));
        }

        return opened;
    }
}
