using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Stages.Load;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Load;

/// <summary>The behaviour of <see cref="IBulkWriteLedger"/> (data-onboarding task 037). Every implementation runs it.</summary>
public abstract class BulkWriteLedgerContractTests
{
    protected const string Table = "sprk_matter";

    protected static readonly Guid Batch = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");

    private static readonly Guid One = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Two = Guid.Parse("10000000-0000-0000-0000-000000000002");

    /// <summary>The ledger under test, empty.</summary>
    protected abstract IBulkWriteLedger Ledger { get; }

    /// <summary>Whether <paramref name="thrown"/> is how the ledger says that something else stands there.</summary>
    protected abstract bool IsConflict(Exception thrown);

    /// <summary>The ledger as the next run sees it.</summary>
    protected virtual IBulkWriteLedger NextRun() => Ledger;

    [Fact]
    public async Task AnEntry_ComesBackWhole_ForItsOwnBatchTablePassLevelAndRound()
    {
        var entry = Entry() with
        {
            Created = 1,
            Updated = 2,
            DontMonitorStamped = 3,
            Unwritten =
            [
                new("S-1", BulkWriteRowStatus.Rejected, "test.refused", "sprk_name", null), new("S-2", BulkWriteRowStatus.Failed, null, null, -5),
            ],
        };
        await Ledger.RecordAsync(entry);

        foreach (var ledger in new[] { Ledger, NextRun() })
        {
            (await ledger.ReadAsync(Batch, Table, BulkWritePass.First, 0, 0)).Should().ContainSingle().Which.SameContentAs(entry).Should().BeTrue();
            foreach (var other in new[]
            {
                ledger.ReadAsync(Guid.NewGuid(), Table, BulkWritePass.First, 0, 0), ledger.ReadAsync(Batch, "sprk_event", BulkWritePass.First, 0, 0),
                ledger.ReadAsync(Batch, Table, BulkWritePass.Later, 0, 0), ledger.ReadAsync(Batch, Table, BulkWritePass.First, 1, 0),
                ledger.ReadAsync(Batch, Table, BulkWritePass.First, 0, 1),
            })
                (await other).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task OneChunk_UnderTwoReleases_HasTwoEntries()
    {
        await Ledger.RecordAsync(Entry());
        await Ledger.RecordAsync(Entry() with { ChecksVersion = "release-2", Created = 1 });

        foreach (var ledger in new[] { Ledger, NextRun() })
            (await ledger.ReadAsync(Batch, Table, BulkWritePass.First, 0, 0)).Select(e => (e.ChecksVersion, e.Created))
                .Should().BeEquivalentTo([("release-1", 0), ("release-2", 1)]);
    }

    [Fact]
    public async Task AnEntry_IsNeverReplaced()
    {
        await Ledger.RecordAsync(Entry());

        await Ledger.RecordAsync(Entry());
        foreach (var other in new[]
        {
            Entry() with { ChunkHash = new string('1', 64) }, Entry() with { Created = 1 }, Entry() with { DontMonitorStamped = 1 },
            Entry() with { Unwritten = [new("S-1", BulkWriteRowStatus.Rejected, null, null, null)] },
        })
            await Conflicts(() => Ledger.RecordAsync(other));

        (await NextRun().ReadAsync(Batch, Table, BulkWritePass.First, 0, 0)).Should().ContainSingle().Which.SameContentAs(Entry()).Should().BeTrue();
    }

    [Fact]
    public async Task AStart_IsMarkedOnce_PerPassLevelAndRound()
    {
        (await Ledger.MarkStartedAsync(Batch, Table, BulkWritePass.First, 0, 0)).Should().BeTrue();

        foreach (var ledger in new[] { Ledger, NextRun() })
            (await ledger.MarkStartedAsync(Batch, Table, BulkWritePass.First, 0, 0)).Should().BeFalse();
        (await Ledger.MarkStartedAsync(Batch, Table, BulkWritePass.Later, 0, 0)).Should().BeTrue();
        (await Ledger.MarkStartedAsync(Batch, Table, BulkWritePass.First, 1, 0)).Should().BeTrue();
        (await Ledger.MarkStartedAsync(Batch, Table, BulkWritePass.First, 0, 1)).Should().BeTrue();
        (await Ledger.MarkStartedAsync(Batch, "sprk_event", BulkWritePass.First, 0, 0)).Should().BeTrue();
        (await NextRun().ReadAsync(Batch, Table, BulkWritePass.First, 0, 0)).Should().BeEmpty("a start is no chunk");
    }

    [Fact]
    public async Task CreatedRecords_BelongToTheBatchAndTheTable_AndEachIsHeldOnce()
    {
        await Ledger.RecordCreatedAsync(Batch, Table, [new("S-1", One, true)]);
        await Ledger.RecordCreatedAsync(Batch, Table, [new("s-1", One, true), new("S-2", Two, false)]);
        await Ledger.RecordCreatedAsync(Batch, Table, []);

        foreach (var ledger in new[] { Ledger, NextRun() })
        {
            (await ledger.ReadCreatedAsync(Batch, Table)).Should().BeEquivalentTo(
                new[] { new BulkWriteCreatedRecord("S-1", One, true), new BulkWriteCreatedRecord("S-2", Two, false) });
            (await ledger.ReadCreatedAsync(Batch, "sprk_event")).Should().BeEmpty();
            (await ledger.ReadCreatedAsync(Guid.NewGuid(), Table)).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task TheNextRun_AddsToWhatIsRecorded()
    {
        await Ledger.RecordCreatedAsync(Batch, Table, [new("S-1", One, true)]);

        await NextRun().RecordCreatedAsync(Batch, Table, [new("S-2", Two, false)]);

        (await NextRun().ReadCreatedAsync(Batch, Table)).Select(r => r.SourceId).Should().BeEquivalentTo("S-1", "S-2");
    }

    [Fact]
    public async Task AnotherRecord_OrAnotherStamp_ForASourceRow_IsRefused_AndNothingOfTheCallIsKept()
    {
        await Ledger.RecordCreatedAsync(Batch, Table, [new("S-1", One, true)]);

        foreach (var other in new BulkWriteCreatedRecord[] { new("S-1", Two, true), new("S-1", One, false), new("s-1", Two, true) })
            await Conflicts(() => Ledger.RecordCreatedAsync(Batch, Table, [new("S-2", Two, false), other]));
        await Conflicts(() => Ledger.RecordCreatedAsync(Batch, Table, [new("S-3", One, false), new("S-3", Two, false)]));

        (await NextRun().ReadCreatedAsync(Batch, Table)).Should().Equal(new BulkWriteCreatedRecord("S-1", One, true));
    }

    [Fact]
    public async Task ChunksThatRecordAtTheSameTime_LoseNothing()
    {
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
        {
            await Ledger.RecordCreatedAsync(Batch, Table, [new($"S-{i}", new Guid(i + 1, 0, 0, new byte[8]), i % 2 == 0)]);
            await Ledger.RecordAsync(Entry() with { ChunkId = $"c{i:D6}" });
        })));

        foreach (var ledger in new[] { Ledger, NextRun() })
        {
            (await ledger.ReadCreatedAsync(Batch, Table)).Select(r => r.SourceId).Should().HaveCount(40).And.OnlyHaveUniqueItems();
            (await ledger.ReadAsync(Batch, Table, BulkWritePass.First, 0, 0)).Should().HaveCount(40);
        }
    }

    protected static BulkWriteLedgerEntry Entry() =>
        new(Batch, Table, BulkWritePass.First, 0, 0, "c000000", new string('0', 64), "release-1", 3, 0, 0, []) { DontMonitorStamped = 0 };

    private async Task Conflicts(Func<Task> record) => IsConflict((await record.Should().ThrowAsync<Exception>()).Which).Should().BeTrue();
}

public sealed class InMemoryBulkWriteLedgerTests : BulkWriteLedgerContractTests
{
    protected override IBulkWriteLedger Ledger { get; } = new InMemoryBulkWriteLedger();

    protected override bool IsConflict(Exception thrown) => thrown is InvalidOperationException;
}

public sealed class StagingBulkWriteLedgerContractTests : BulkWriteLedgerContractTests
{
    private readonly InMemoryStagingStore _staging = new();

    public StagingBulkWriteLedgerContractTests() => Ledger = NextRun();

    protected override IBulkWriteLedger Ledger { get; }

    protected override IBulkWriteLedger NextRun() => new StagingBulkWriteLedger(_staging, NullLogger<StagingBulkWriteLedger>.Instance);

    protected override bool IsConflict(Exception thrown) => thrown is StagingException { Code: StagingErrorCodes.LedgerConflict };
}
