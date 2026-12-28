using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// Runs the SHARED IP entries over one row as <see cref="RecordInvariantRegistry"/> does (facts, then every derivation, then every check on the
/// derived row), without the registry's own judgment of the derived columns. That judgment needs a column rule for the table
/// (<see cref="RecordColumnSets.R1TableColumnPolicies"/>); the IP tables have none, because no load takes them, so the registry refuses every
/// row a derivation adds a column to (<c>IpLookupWithoutIdTests.TheRegistry_RefusesARightItWouldDeriveAColumnFor</c>). What the IP rules
/// themselves decide is tested here.
/// </summary>
internal static class IpEntriesRun
{
    public static async Task<InvariantRowDecision> DecideAsync(
        IEnumerable<InvariantEntry> entries, IEnumerable<IReferenceFactLoader> loaders, InvariantRow row, InvariantWriteContext context)
    {
        var own = entries.Where(e => e.TableLogicalName == row.Row.LogicalName).OrderBy(e => e.Order).ToList();
        var byKind = loaders.ToDictionary(l => l.Kind);
        var facts = new ReferenceSnapshot.Builder();
        foreach (var asked in own.SelectMany(e => e.Invariant.FactsNeeded(row, context)).ToList().GroupBy(r => r.Kind))
        {
            if (byKind.TryGetValue(asked.Key, out var loader))
                await loader.LoadIntoAsync(asked.Select(r => r.Key).ToList(), context, facts, CancellationToken.None);
        }

        var snapshot = facts.Build();
        var working = new Entity(row.Row.LogicalName, row.Row.Id);
        foreach (var (column, value) in row.Row.Attributes)
            working[column] = value;
        var judged = row with { Row = working };
        var derived = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var derivation in own.Select(e => e.Invariant).OfType<IRowDerivation>())
        {
            var result = derivation.Derive(judged, context, snapshot);
            if (result.IsRejected)
                return InvariantRowDecision.Reject(result.Code!, result.Column, result.Reason ?? string.Empty);
            foreach (var (column, value) in result.Proposed)
                working[column] = derived[column] = value;
        }

        foreach (var check in own.Select(e => e.Invariant).OfType<IRowCheck>())
        {
            var result = check.Check(judged, context, snapshot);
            if (!result.IsAccepted)
                return InvariantRowDecision.Reject(result.Code!, result.Column, result.Reason ?? string.Empty, result.Details);
        }

        return InvariantRowDecision.Accept(derived);
    }
}
