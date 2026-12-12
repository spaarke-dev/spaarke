using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Finance;

/// <summary>
/// The organization's base currency (<c>organization.basecurrencyid</c>), read at runtime and cached for the life of the process
/// (ebilling-r1 task 208 review K2): the currency a <c>sprk_document</c> row with no <c>transactioncurrencyid</c> is bound to when the
/// classification job writes its Money total hint. A Money column needs the row's currency; every <c>sprk_document</c> row the intake
/// mailboxes file has none.
/// </summary>
/// <remarks>
/// <para>The id is never configured or hard-coded. A read that fails throws to the caller (nothing is cached), a read that finds no base
/// currency returns null (nothing is cached), so a later call asks again; only a found id is cached. The base currency of an organization does
/// not change in practice (Dataverse fixes it at creation), so the cache has no expiry.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> <i>Existing:</i> <c>DecisionParameterSources</c> reads the same column, but
/// inline inside its business-unit default chain, uncached, as its last fallback; no other Finance code reads a base currency
/// (<c>FinanceRollupService</c> reads <c>currencyprecision</c> of a record's own currency). <i>Extension:</i> that read cannot be reused
/// without extracting it from a method that is about something else and changing a class this task does not own; a ten-line singleton with the
/// same query is the smaller change. <i>Cost of doing nothing:</i> on dev 20 of 20 recent documents have no currency, so the total hint is
/// never written and the Invoice Review Queue's total column is always blank.</para>
/// </remarks>
public sealed class OrganizationBaseCurrency
{
    private readonly IGenericEntityService _entities;
    private volatile Cached? _cached;

    public OrganizationBaseCurrency(IGenericEntityService entities)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
    }

    private sealed record Cached(Guid Id);

    /// <summary>The base currency id, or null when the organization row has none. A Dataverse fault throws.</summary>
    public async Task<Guid?> GetAsync(CancellationToken ct)
    {
        if (_cached is { } hit)
        {
            return hit.Id;
        }

        var org = await _entities.RetrieveMultipleAsync(
            new QueryExpression("organization") { ColumnSet = new ColumnSet("basecurrencyid"), TopCount = 1 }, ct).ConfigureAwait(false);
        if (org.Entities.FirstOrDefault()?.GetAttributeValue<EntityReference>("basecurrencyid") is { } baseCurrency && baseCurrency.Id != Guid.Empty)
        {
            _cached = new Cached(baseCurrency.Id);
            return baseCurrency.Id;
        }

        return null;
    }
}
