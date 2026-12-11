using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029e (deferred item 3): the filing-type cache <see cref="IpRuleFactLoaders"/> shares between its
/// filing-type and siblings loaders holds every read when a registry host runs the loaders in parallel, and a miss is never cached.
/// </summary>
public class IpRuleFactLoadersConcurrencyTests
{
    private static readonly InvariantWriteContext Context = new(new InvariantPrincipal.SystemPrincipal("test"), correlationId: null);

    private static Entity FilingTypeRow(Guid id) => new(IpIdentity.FilingTypeTable, id)
    {
        ["sprk_code"] = "US-PAT-APP",
        ["sprk_iptype"] = 659490000L,
        ["sprk_treatygroup"] = (long)IpTreatyGroup.Pct,
        ["sprk_parentrule"] = (long)IpParentRule.None,
    };

    [Fact]
    public async Task ParallelFilingTypeLoads_CacheEveryRead_SoTheSiblingsLoaderReadsNoneAgain()
    {
        const int Count = 4000;
        var ids = Enumerable.Range(0, Count).Select(_ => Guid.NewGuid()).ToArray();
        var reads = 0;
        InvoiceFamilyCoreRecordGuard.RecordLookup read = async (_, id, _, _) =>
        {
            Interlocked.Increment(ref reads);
            await Task.Yield();
            return FilingTypeRow(id);
        };
        var loaders = new IpRuleFactLoaders(read, (_, _, _, _) => Task.FromResult<IReadOnlyList<Entity>?>([]));
        var filingType = loaders.Loaders.Single(l => l.Kind == IpRuleFacts.FilingType);
        var siblings = loaders.Loaders.Single(l => l.Kind == IpRuleFacts.FilingTypeSiblings);

        var loads = ids.Select(id => Task.Run(() =>
            filingType.LoadIntoAsync([id], Context, new ReferenceSnapshot.Builder(), CancellationToken.None)));
        await FluentActions.Awaiting(() => Task.WhenAll(loads)).Should().NotThrowAsync();
        reads.Should().Be(Count);

        await siblings.LoadIntoAsync([.. ids.Cast<object>()], Context, new ReferenceSnapshot.Builder(), CancellationToken.None);
        reads.Should().Be(Count, "every filing type read in parallel is in the cache, so the siblings loader reads none again");
    }

    [Fact]
    public async Task AMissIsNeverCached()
    {
        var id = Guid.NewGuid();
        var reads = 0;
        InvoiceFamilyCoreRecordGuard.RecordLookup read = (_, _, _, _) =>
        {
            Interlocked.Increment(ref reads);
            return Task.FromResult<Entity?>(null);
        };
        var loaders = new IpRuleFactLoaders(read, null);
        var siblings = loaders.Loaders.Single(l => l.Kind == IpRuleFacts.FilingTypeSiblings);

        await siblings.LoadIntoAsync([id], Context, new ReferenceSnapshot.Builder(), CancellationToken.None);
        await siblings.LoadIntoAsync([id], Context, new ReferenceSnapshot.Builder(), CancellationToken.None);
        reads.Should().Be(2, "a filing type that was not read is read again next time");
    }
}
