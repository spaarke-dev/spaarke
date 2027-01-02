using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Stages.Load;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Load;

/// <summary>
/// What <see cref="StagingBulkWriteLedger"/> stores in the ledger area and how it reads it (data-onboarding task 037). What it shares with
/// every other ledger is in <see cref="BulkWriteLedgerContractTests"/>.
/// </summary>
public sealed class StagingBulkWriteLedgerTests
{
    private const string Table = "sprk_matter";
    private const string Secret = "ZZ-source-id-4471";

    private static readonly Guid Batch = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid Record = Guid.Parse("10000000-0000-0000-0000-000000000001");

    private readonly InMemoryStagingStore _staging = new();
    private readonly TestLogs _logs = new();

    [Fact]
    public async Task WhatIsStored_IsThis()
    {
        await FillAsync();

        var names = Ids();
        names.Should().HaveCount(3).And.OnlyContain(id => StagingPaths.IsValidChunkId(id));
        names[0].Should().Be("c-000000001");
        names[1].Should().MatchRegex("^e-1-l0000000002-r0000000001-c000000-[0-9a-f]{32}$");
        names[2].Should().Be("s-1-l0000000002-r0000000001");
        Text(names[0]).Should().Be(
            $$$"""{"format":1,"content":{"batchId":"{{{Batch}}}","table":"sprk_matter","records":[{"sourceId":"{{{Secret}}}","recordId":"{{{Record}}}","dontMonitorStamped":true}]}}""");
        Text(names[1]).Should().Be(
            $$$"""{"format":1,"content":{"batchId":"{{{Batch}}}","table":"sprk_matter","pass":"First","level":2,"round":1,"chunkId":"c000000","chunkHash":"abc","checksVersion":"release-1","rowCount":2,"created":1,"updated":0,"unwritten":[{"sourceId":"{{{Secret}}}","status":"Rejected","code":"test.refused","column":null,"errorCode":null}],"dontMonitorStamped":1}}""");
        Text(names[2]).Should().Be($$$"""{"format":1,"content":{"batchId":"{{{Batch}}}","table":"sprk_matter","pass":"First","level":2,"round":1}}""");
    }

    /// <summary>Every member of every stored entry, left out one at a time: none is read as 0, as null or as absent.</summary>
    [Fact]
    public async Task AMemberThatIsMissing_StopsTheLoad_WhicheverItIs()
    {
        await FillAsync();
        var removed = new List<string>();
        foreach (var id in Ids())
        {
            var whole = Text(id);
            foreach (var path in MembersOf(JsonNode.Parse(whole)!, []))
            {
                var changed = JsonNode.Parse(whole)!;
                var parent = path.SkipLast(1).Aggregate(changed, (node, step) => int.TryParse(step, out var index) ? node[index]! : node[step]!);
                ((JsonObject)parent).Remove(path[^1]).Should().BeTrue();

                await Unreadable(id, changed.ToJsonString());

                removed.Add(path[^1]);
            }

            Plant(id, whole);
        }

        removed.Should().HaveCount(35).And.Contain(["dontMonitorStamped", "errorCode", "checksVersion", "round", "format"]);
        (await Ledger().ReadCreatedAsync(Batch, Table)).Should().ContainSingle("the whole entries are read");
    }

    public static TheoryData<string, string> Changes() => new()
    {
        { "\"format\":1", "\"format\":2" },
        { "\"format\":1", "\"format\":1,\"further\":1" },
        { "\"format\":1", "\"format\":1,\"format\":1" },
        { "\"table\":\"sprk_matter\"", "\"table\":\"sprk_event\"" },
        { "\"table\":\"sprk_matter\"", "\"table\":null" },
        { "aaaaaaaa-0000-4000-8000-000000000001", "bbbbbbbb-0000-4000-8000-000000000001" },
        { "\"level\":2", "\"level\":3" },
        { "\"round\":1", "\"round\":0" },
        { "\"pass\":\"First\"", "\"pass\":0" },
        { "\"chunkId\":\"c000000\"", "\"chunkId\":\"c000001\"" },
        { "release-1", "release-2" },
        { "\"dontMonitorStamped\":1", "\"dontMonitorStamped\":null" },
        { "\"chunkHash\":\"abc\"", "\"chunkHash\":null" },
        { "\"sourceId\":\"" + Secret + "\"", "\"sourceId\":null" },
        { "\"rowCount\":2", "\"rowCount\":\"2\"" },
        { "\"status\":\"Rejected\"", "\"status\":\"Created\"" },
        { "\"unwritten\":[", "\"unwritten\":[null," },
        { "\"records\":[", "\"records\":[null," },
        { "10000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000000" },
        { "{\"format\"", "[{\"format\"" },
        { "}}", "}" },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task AnEntryThatSaysSomethingElse_StopsTheLoad(string text, string other)
    {
        await FillAsync();
        var changed = 0;
        foreach (var id in Ids())
        {
            var whole = Text(id);
            if (!whole.Contains(text, StringComparison.Ordinal))
                continue;

            await Unreadable(id, whole.Replace(text, other, StringComparison.Ordinal));

            Plant(id, whole);
            changed++;
        }

        changed.Should().BePositive();
    }

    [Theory]
    [InlineData("x-1")]
    [InlineData("c")]
    [InlineData("c-1")]
    [InlineData("c-000000002x")]
    [InlineData("v000000001")]
    public async Task AnEntryUnderAnotherName_StopsTheLoad(string id)
    {
        await FillAsync();

        await Unreadable(id, Text("c-000000001"));
    }

    /// <summary>The table's entries are read once; what this instance stores it knows without a further read.</summary>
    [Fact]
    public async Task ALoadOfManyChunks_ReadsTheTableOnce()
    {
        var ledger = Ledger();
        for (var i = 0; i < 5; i++)
        {
            await ledger.ReadAsync(Batch, Table, BulkWritePass.First, i, 0);
            await ledger.MarkStartedAsync(Batch, Table, BulkWritePass.First, i, 0);
            await ledger.RecordCreatedAsync(Batch, Table, [new($"S-{i}", Guid.NewGuid(), false)]);
            await ledger.RecordAsync(Entry() with { Level = i });
            (await ledger.ReadCreatedAsync(Batch, Table)).Should().HaveCount(i + 1);
            (await ledger.ReadAsync(Batch, Table, BulkWritePass.First, i, 1)).Should().ContainSingle();
        }

        _staging.LedgerReads.Should().Be(1);
        await ledger.ReadCreatedAsync(Batch, "sprk_event");
        _staging.LedgerReads.Should().Be(2);
    }

    /// <summary>A read that fails is made again; it is not held as an empty table.</summary>
    [Fact]
    public async Task ARead_ThatFailed_IsNotKept()
    {
        await FillAsync();
        var whole = Text("c-000000001");
        Plant("c-000000001", "{");
        var ledger = Ledger();
        for (var i = 0; i < 2; i++)
            await ((Func<Task>)(() => ledger.ReadCreatedAsync(Batch, Table))).Should().ThrowAsync<StagingException>();

        Plant("c-000000001", whole);

        (await ledger.ReadCreatedAsync(Batch, Table)).Should().ContainSingle();
    }

    /// <summary>Two processes on one batch: what the second stores stands where the first would store next.</summary>
    [Fact]
    public async Task AnotherWriterOfTheBatch_IsAnError_AndTheSameContentIsNot()
    {
        var (one, two) = (Ledger(), Ledger());
        await one.ReadCreatedAsync(Batch, Table);
        await two.RecordCreatedAsync(Batch, Table, [new("S-1", Record, true)]);

        await one.RecordCreatedAsync(Batch, Table, [new("S-1", Record, true)]);
        await two.RecordCreatedAsync(Batch, Table, [new("S-2", Guid.NewGuid(), true)]);
        var other = () => one.RecordCreatedAsync(Batch, Table, [new("S-3", Guid.NewGuid(), true)]);

        (await other.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.LedgerConflict);
        (await one.ReadCreatedAsync(Batch, Table)).Should().ContainSingle("what was not stored is not held");
    }

    /// <summary>A chunk's entry was stored and the answer was lost: the instance that did not see it may record it again.</summary>
    [Fact]
    public async Task AnEntryThatStandsThereUnseen_IsAcceptedWithTheSameContent_AndHeld()
    {
        var ledger = Ledger();
        await ledger.ReadAsync(Batch, Table, BulkWritePass.First, 2, 1);
        await Ledger().RecordAsync(Entry());
        (await ledger.ReadAsync(Batch, Table, BulkWritePass.First, 2, 1)).Should().BeEmpty("the table was read before");

        await ledger.RecordAsync(Entry());

        (await ledger.ReadAsync(Batch, Table, BulkWritePass.First, 2, 1)).Should().ContainSingle();
        (await ((Func<Task>)(() => ledger.RecordAsync(Entry() with { Created = 0 }))).Should().ThrowAsync<StagingException>())
            .Which.Code.Should().Be(StagingErrorCodes.LedgerConflict);
    }

    [Fact]
    public async Task TwoStoredRecordsForOneSourceRow_StopTheLoad()
    {
        await FillAsync();
        Plant("c-000000002", Text("c-000000001").Replace(Record.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal));

        var thrown = (await ((Func<Task>)(() => Ledger().ReadCreatedAsync(Batch, Table))).Should().ThrowAsync<StagingException>()).Which;

        thrown.Code.Should().Be(StagingErrorCodes.LedgerConflict);
        SaysNothingOfTheContent(thrown);
    }

    [Fact]
    public async Task TheNames_FitTheLargestNumbers_AndSortInTheOrderOfTheSteps()
    {
        var ledger = Ledger();
        BulkWriteLedgerEntry[] steps =
        [
            Entry() with { Level = 2, Round = 0 }, Entry() with { Level = 2, Round = 0, ChunkId = "c000001" }, Entry() with { Level = 2, Round = 10 },
            Entry() with { Level = 10, Round = 0 }, Entry() with { Level = int.MaxValue, Round = int.MaxValue, ChunkId = "c999999" },
            Entry() with { Pass = BulkWritePass.Later, Level = 0, Round = 0 },
        ];
        var stored = new List<string>();
        foreach (var step in steps)
        {
            await ledger.RecordAsync(step);
            stored.Add(Ids().Except(stored).Single());
        }

        stored.Should().BeInAscendingOrder(StringComparer.Ordinal).And.OnlyContain(id => StagingPaths.IsValidChunkId(id));
    }

    /// <summary>The mapping versions stand in the same area under a name that is no table of a load, and neither reads the other.</summary>
    [Fact]
    public async Task TheMappingVersions_AreNeverRead()
    {
        await _staging.AppendLedgerEntryAsync(Batch, "mapping_versions", "v000000001", BinaryData.FromString("{}"));
        await FillAsync();

        (await Ledger().ReadAsync(Batch, Table, BulkWritePass.First, 2, 1)).Should().ContainSingle();
        var versions = new List<string>();
        await foreach (var version in _staging.ReadLedgerAsync(Batch, "mapping_versions"))
            versions.Add(version.ChunkId);
        versions.Should().Equal("v000000001");
    }

    // ---- builders ----

    private StagingBulkWriteLedger Ledger() => new(_staging, _logs.For<StagingBulkWriteLedger>());

    private static BulkWriteLedgerEntry Entry() =>
        new(Batch, Table, BulkWritePass.First, 2, 1, "c000000", "abc", "release-1", 2, 1, 0,
            [new(Secret, BulkWriteRowStatus.Rejected, "test.refused", null, null)])
        { DontMonitorStamped = 1 };

    private async Task FillAsync()
    {
        var ledger = Ledger();
        await ledger.MarkStartedAsync(Batch, Table, BulkWritePass.First, 2, 1);
        await ledger.RecordCreatedAsync(Batch, Table, [new(Secret, Record, true)]);
        await ledger.RecordAsync(Entry());
    }

    private static string Name(string id) => StagingPaths.LedgerPrefix(Batch, Table) + id + StagingPaths.LedgerSuffix;

    private List<string> Ids() => [.. _staging.Names.Where(name => name.StartsWith(StagingPaths.LedgerPrefix(Batch, Table), StringComparison.Ordinal))
        .Select(name => name[StagingPaths.LedgerPrefix(Batch, Table).Length..^StagingPaths.LedgerSuffix.Length])];

    private string Text(string id) => Encoding.UTF8.GetString(_staging.Stored(Name(id))!);

    private void Plant(string id, string text) => _staging.Plant(Name(id), Encoding.UTF8.GetBytes(text));

    /// <summary>With <paramref name="text"/> under <paramref name="id"/>, every read of the table stops, and nothing of the text is said.</summary>
    private async Task Unreadable(string id, string text)
    {
        Plant(id, text);
        foreach (var read in new Func<Task>[]
        {
            () => Ledger().ReadAsync(Batch, Table, BulkWritePass.First, 0, 0), () => Ledger().ReadCreatedAsync(Batch, Table),
            () => Ledger().RecordAsync(Entry() with { ChunkId = "c000009" }), () => Ledger().RecordCreatedAsync(Batch, Table, [new("S-9", Record, false)]),
        })
        {
            var thrown = (await read.Should().ThrowAsync<StagingException>(text)).Which;
            thrown.Code.Should().Be(StagingErrorCodes.LedgerUnreadable, text);
            SaysNothingOfTheContent(thrown);
        }
    }

    private void SaysNothingOfTheContent(StagingException thrown)
    {
        thrown.ToString().Should().NotContain(Secret).And.NotContain(Record.ToString());
        _logs.Lines.Should().NotBeEmpty().And.NotContain(line => line.Contains(Secret, StringComparison.Ordinal));
    }

    private static IEnumerable<string[]> MembersOf(JsonNode? node, string[] path) => node switch
    {
        JsonObject members => members.SelectMany(member => MembersOf(member.Value, [.. path, member.Key]).Prepend([.. path, member.Key])),
        JsonArray items => items.SelectMany((item, i) => MembersOf(item, [.. path, i.ToString()])),
        _ => [],
    };
}
