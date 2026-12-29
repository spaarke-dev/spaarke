using System.Runtime.CompilerServices;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>Every record that a query finds, page after page. An answer that is not whole is no answer.</summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: the pages of <see cref="ParentRecords"/>, which uses this. Extension:
/// they were private to its question. Cost of doing nothing: two readers judge differently what a whole answer is.</remarks>
internal static class WholeAnswer
{
    private const int PageSize = 5000;

    /// <exception cref="InvalidDataException">A page is missing.</exception>
    public static async IAsyncEnumerable<Entity> ReadAsync(
        IGenericEntityService dataverse, QueryExpression query, [EnumeratorCancellation] CancellationToken ct)
    {
        query.PageInfo = new PagingInfo { PageNumber = 1, Count = PageSize };
        while (true)
        {
            var page = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            if (page is null || (page.MoreRecords && page.Entities.Count == 0))
            {
                throw new InvalidDataException("The answer is not whole.");
            }

            foreach (var record in page.Entities)
            {
                yield return record;
            }

            if (!page.MoreRecords)
            {
                yield break;
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }
}
