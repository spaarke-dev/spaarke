using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Caching;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// #3730 — the caller's document access is read as ONE batch (one token exchange, one oid → systemuser lookup, the
/// documents at bounded concurrency), with the same answer per document as the per-document read; the unused team and
/// role reads are gone; the cache gate and the narrowing's answer are unchanged.
/// </summary>
/// <remarks>
/// <para><b>Instruments (ADR-038).</b> <see cref="DataverseAccessDataSource"/> runs as production code against an
/// in-memory ASP.NET Core server standing in for the Dataverse Web API (the instrument of
/// <c>AccessCacheFaultCachingTests</c>); its ONE override is the MSAL OBO exchange (an internal virtual seam), which
/// cannot be driven offline. The cache is the production <see cref="TenantCache"/> over a memory distributed cache. The
/// authorization tests use the production <see cref="AuthorizationService"/> with a hand-written access source and a
/// rule that names the document in its reason, so "which deny came back" is observable.</para>
/// </remarks>
public sealed class AccessBatchReadTests
{
    private const string Tenant = "37300000-0000-0000-0000-0000000000aa";
    private const string Oid = "37300000-0000-0000-0000-0000000000f0";
    private const string CallerToken = "user-token";

    /// <summary>Bounds a real hang only (#4699): every wait it guards ends on an event, never on a time.</summary>
    private static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(5);

    private static readonly string[] Documents = Enumerable.Range(1, 10)
        .Select(i => $"37300000-0000-0000-0000-{i:D12}")
        .ToArray();

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════
    // DataverseAccessDataSource.GetUserAccessManyAsync
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Batch_MakesOneExchange_OneUserLookup_AndOneRpaPerDocument_NeverMoreThanFourAtOnce()
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        var asked = 0;
        var allSlotsTaken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dataverse.RpaHeldUntil = _ =>
        {
            if (Interlocked.Increment(ref asked) == DataverseAccessDataSource.MaxConcurrentDocumentReads)
            {
                allSlotsTaken.SetResult();
            }

            return answer.Task;
        };
        var source = new SeamAccessDataSource(dataverse.CreateClient());

        // No document is answered until every slot is taken.
        var batch = source.GetUserAccessManyAsync(Oid, Documents, CallerToken);
        await allSlotsTaken.Task.WaitAsync(HangGuard);
        await Task.Delay(100); // time for a read over the bound to arrive; too short a time can only miss one, never fail
        answer.SetResult();
        var snapshots = (await batch)!;

        snapshots.Should().HaveCount(Documents.Length);
        snapshots.Should().OnlyContain(s => s.AccessRights == (AccessRights.Read | AccessRights.Write) && !s.Faulted);
        source.OboCalls.Should().Be(1, "the token exchange depends only on the caller");
        dataverse.LookupCalls.Should().Be(1, "the oid → systemuser lookup depends only on the caller");
        dataverse.RpaCalls.Should().Be(Documents.Length, "each document is asked once");
        dataverse.MaxRpaInFlight.Should().BeLessThanOrEqualTo(DataverseAccessDataSource.MaxConcurrentDocumentReads);
        dataverse.MaxRpaInFlight.Should().BeGreaterThanOrEqualTo(DataverseAccessDataSource.MaxConcurrentDocumentReads,
            "the documents are read concurrently, not one after another");
    }

    [Fact]
    public async Task Batch_ResultsAreInInputOrder_EachTheSingleReadsAnswer()
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        var rights = new[] { "ReadAccess", "", "ReadAccess,WriteAccess", "ReadAccess,DeleteAccess,ShareAccess", "" };
        var ids = Documents.Take(rights.Length).ToArray();
        for (var i = 0; i < ids.Length; i++)
        {
            dataverse.Rights[ids[i]] = rights[i];
        }

        // The FIRST id answers last: it is held until every other one has been read.
        var completed = new ConcurrentQueue<int>();
        var answerTheFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dataverse.RpaHeldUntil = id => id == ids[0] ? answerTheFirst.Task : Task.CompletedTask;
        var source = new SeamAccessDataSource(dataverse.CreateClient());

        var batch = (await source.GetUserAccessManyAsync(Oid, ids, CallerToken, onAnswered: (index, _) =>
        {
            completed.Enqueue(index);
            if (completed.Count == ids.Length - 1)
            {
                answerTheFirst.TrySetResult();
            }
        }, CancellationToken.None).WaitAsync(HangGuard))!;
        completed.Should().HaveCount(ids.Length).And.Subject.Last().Should().Be(0, "completion order is not input order (the instrument's precondition)");
        var single = new List<AccessSnapshot>();
        foreach (var id in ids)
        {
            single.Add(await source.GetUserAccessAsync(Oid, id, CallerToken));
        }

        batch.Select(s => s.ResourceId).Should().Equal(ids);
        batch.Select(s => s.AccessRights).Should().Equal(single.Select(s => s.AccessRights));
        batch.Select(s => s.AccessRights).Should().Equal(
            AccessRights.Read, AccessRights.None, AccessRights.Read | AccessRights.Write,
            AccessRights.Read | AccessRights.Delete | AccessRights.Share, AccessRights.None);
        batch.Should().OnlyContain(s => !s.Faulted, "RetrievePrincipalAccess answered for every document");
    }

    [Theory]
    [InlineData(500)]
    [InlineData(429)]
    public async Task Batch_UserLookupFault_DeniesEveryDocument_AsAFault_AndAsksNoDocument(int status)
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        dataverse.LookupStatus = status;
        var source = new SeamAccessDataSource(dataverse.CreateClient());

        var snapshots = (await source.GetUserAccessManyAsync(Oid, Documents.Take(4).ToList(), CallerToken))!;

        snapshots.Should().HaveCount(4).And.OnlyContain(s => s.AccessRights == AccessRights.None && s.Faulted);
        dataverse.RpaCalls.Should().Be(0);
    }

    [Fact]
    public async Task Batch_NoSuchSystemUser_DeniesEveryDocument_AsAnAnswer()
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        dataverse.LookupBody = "{\"value\":[]}";
        var source = new SeamAccessDataSource(dataverse.CreateClient());

        var snapshots = (await source.GetUserAccessManyAsync(Oid, Documents.Take(3).ToList(), CallerToken))!;

        snapshots.Should().HaveCount(3).And.OnlyContain(s => s.AccessRights == AccessRights.None && !s.Faulted);
        dataverse.RpaCalls.Should().Be(0);
    }

    [Fact]
    public async Task Batch_TokenExchangeFault_DeniesEveryDocument_AsAFault()
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        var source = new SeamAccessDataSource(dataverse.CreateClient()) { OboFails = true };

        var snapshots = (await source.GetUserAccessManyAsync(Oid, Documents.Take(3).ToList(), CallerToken))!;

        snapshots.Should().HaveCount(3).And.OnlyContain(s => s.AccessRights == AccessRights.None && s.Faulted);
        dataverse.LookupCalls.Should().Be(0);
    }

    [Fact]
    public async Task Batch_OneDocumentFaults_OnlyThatSlotIsFaulted()
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        dataverse.RpaStatusFor[Documents[1]] = 500;
        dataverse.ProbeStatusFor[Documents[1]] = 500;
        var source = new SeamAccessDataSource(dataverse.CreateClient());

        var snapshots = (await source.GetUserAccessManyAsync(Oid, Documents.Take(3).ToList(), CallerToken))!;

        snapshots[1].AccessRights.Should().Be(AccessRights.None);
        snapshots[1].Faulted.Should().BeTrue();
        snapshots[0].Faulted.Should().BeFalse();
        snapshots[2].Faulted.Should().BeFalse();
        snapshots[0].AccessRights.Should().Be(AccessRights.Read | AccessRights.Write);
        snapshots[2].AccessRights.Should().Be(AccessRights.Read | AccessRights.Write);
    }

    [Fact]
    public async Task Batch_CallerCancellation_Propagates()
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        dataverse.RpaDelay = TimeSpan.FromSeconds(10);
        var source = new SeamAccessDataSource(dataverse.CreateClient());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var read = () => source.GetUserAccessManyAsync(Oid, Documents, CallerToken, cts.Token);

        await read.Should().ThrowAsync<OperationCanceledException>("a client abort is not an answer (task 132)");
    }

    [Fact]
    public async Task Batch_AppOnly_StaysSequential_OneReadPerDocument()
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        dataverse.RpaDelay = TimeSpan.FromMilliseconds(30);
        var source = new SeamAccessDataSource(dataverse.CreateClient());

        var snapshots = (await source.GetUserAccessManyAsync(Oid, Documents.Take(4).ToList(), userAccessToken: null))!;

        snapshots.Should().HaveCount(4).And.OnlyContain(s => s.AccessRights == (AccessRights.Read | AccessRights.Write));
        source.OboCalls.Should().Be(0);
        dataverse.LookupCalls.Should().Be(4, "app-only is the per-document read, unchanged");
        dataverse.MaxRpaInFlight.Should().Be(1, "the app-only token field is unsynchronised, so app-only never runs concurrently");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════
    // O2 — no team or role read (must not fire)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(CallerToken)]
    [InlineData(null)]
    public async Task SingleRead_MakesNoTeamOrRoleRequest(string? token)
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        var source = new SeamAccessDataSource(dataverse.CreateClient());

        var snapshot = await source.GetUserAccessAsync(Oid, Documents[0], token);

        snapshot.AccessRights.Should().Be(AccessRights.Read | AccessRights.Write);
        dataverse.TeamCalls.Should().Be(0, "nothing decides on team membership; RetrievePrincipalAccess already accounts for it");
        dataverse.RoleCalls.Should().Be(0, "nothing decides on security roles; RetrievePrincipalAccess already accounts for them");
        snapshot.TeamMemberships.Should().BeEmpty();
        snapshot.Roles.Should().BeEmpty();
    }

    [Fact]
    public async Task BatchRead_MakesNoTeamOrRoleRequest()
    {
        await using var dataverse = await FakeDataverse.StartAsync();
        var source = new SeamAccessDataSource(dataverse.CreateClient());

        await source.GetUserAccessManyAsync(Oid, Documents.Take(3).ToList(), CallerToken);

        dataverse.TeamCalls.Should().Be(0);
        dataverse.RoleCalls.Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════
    // CachedAccessDataSource.GetUserAccessManyAsync
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task CachedBatch_OneRpaFault_DeniesThatDocument_IsNotCached_WhileTheOthersAre()
    {
        await using var world = await CacheWorld.StartAsync();
        world.Dataverse.RpaStatusFor[Documents[1]] = 500;
        world.Dataverse.ProbeStatusFor[Documents[1]] = 500;
        var ids = Documents.Take(3).ToList();

        var snapshots = (await world.Cached.GetUserAccessManyAsync(Oid, ids, CallerToken))!;

        snapshots[1].AccessRights.Should().Be(AccessRights.None);
        snapshots[1].Faulted.Should().BeTrue();
        (await world.EntryAsync(ids[1])).Should().BeNull("a faulted answer is never stored (task 132)");
        (await world.EntryAsync(ids[0])).Should().NotBeNull("a complete answer is stored, as by the single read");
        (await world.EntryAsync(ids[2])).Should().NotBeNull();

        // The narrowing's view of that set: the faulted document denies.
        var decisions = await world.Authorization().AuthorizeManyAsync(Oid, ids, "read", CallerToken, "corr");
        decisions.Select(d => d.IsAllowed).Should().Equal(true, false, true);
    }

    [Fact]
    public async Task CachedBatch_HitsAreNotReRead_OnlyMissesGoToOneInnerBatch_AndEachCachedAtIsKept()
    {
        await using var world = await CacheWorld.StartAsync();
        var hitId = Documents[0];
        await world.Cached.GetUserAccessAsync(Oid, hitId, CallerToken);
        var cachedAt = (await world.Cached.GetUserAccessAsync(Oid, hitId, CallerToken)).CachedAt;
        world.Dataverse.Reset();
        world.Source.ResetCounts();
        // The two misses get DIFFERENT answers, so an answer stored or returned under the other miss's id is seen (#3730
        // review pass 1, K1).
        world.Dataverse.Rights[Documents[1]] = "ReadAccess";
        world.Dataverse.Rights[Documents[2]] = "";

        var asked = DateTimeOffset.UtcNow;
        var snapshots = (await world.Cached.GetUserAccessManyAsync(Oid, new[] { hitId, Documents[1], Documents[2] }, CallerToken))!;

        snapshots.Select(s => s.ResourceId).Should().Equal(hitId, Documents[1], Documents[2]);
        snapshots[1].AccessRights.Should().Be(AccessRights.Read);
        snapshots[2].AccessRights.Should().Be(AccessRights.None);
        var stored1 = StoredEntry(await world.EntryAsync(Documents[1]));
        var stored2 = StoredEntry(await world.EntryAsync(Documents[2]));
        stored1.ResourceId.Should().Be(Documents[1]);
        stored1.AccessRightsValue.Should().Be((int)AccessRights.Read, "each miss's answer is stored under its own key");
        stored2.ResourceId.Should().Be(Documents[2]);
        stored2.AccessRightsValue.Should().Be((int)AccessRights.None);

        world.Dataverse.RpaCalls.Should().Be(2, "the cached document is not read again");
        world.Dataverse.LookupCalls.Should().Be(1, "the two misses go to the inner source as ONE batch");
        world.Source.OboCalls.Should().Be(1);
        world.Source.BatchCalls.Should().Be(1);
        snapshots[0].CachedAt.Should().Be(cachedAt, "a hit keeps the time it was cached, so MayWriteAsync can see it is old");
        snapshots[0].CachedAt.Should().BeBefore(asked);
        snapshots[1].CachedAt.Should().BeOnOrAfter(asked, "a miss carries the time of its own Dataverse read");
        snapshots[2].CachedAt.Should().BeOnOrAfter(asked);
        (await world.EntryAsync(Documents[1])).Should().NotBeNull();
    }

    [Fact]
    public async Task CachedBatch_AllHits_ReadsNothing()
    {
        await using var world = await CacheWorld.StartAsync();
        var ids = Documents.Take(3).ToList();
        await world.Cached.GetUserAccessManyAsync(Oid, ids, CallerToken);
        world.Dataverse.Reset();
        world.Source.ResetCounts();

        var snapshots = (await world.Cached.GetUserAccessManyAsync(Oid, ids, CallerToken))!;

        snapshots.Should().HaveCount(3).And.OnlyContain(s => s.AccessRights == (AccessRights.Read | AccessRights.Write));
        world.Dataverse.TotalCalls.Should().Be(0);
        world.Source.OboCalls.Should().Be(0);
    }

    [Fact]
    public async Task CachedBatch_UserLookupFault_CachesNothing()
    {
        await using var world = await CacheWorld.StartAsync();
        world.Dataverse.LookupStatus = 500;
        var ids = Documents.Take(2).ToList();

        var snapshots = (await world.Cached.GetUserAccessManyAsync(Oid, ids, CallerToken))!;

        snapshots.Should().OnlyContain(s => s.AccessRights == AccessRights.None && s.Faulted);
        (await world.EntryAsync(ids[0])).Should().BeNull();
        (await world.EntryAsync(ids[1])).Should().BeNull();
    }

    [Fact]
    public async Task CachedBatch_AMissReadLongBeforeTheBatchEnds_IsReturned_ButNotStored_WhileAFreshMissIs()
    {
        // #3730 review pass 2 (K1): the batch writes its misses only when the whole inner batch ends. A revocation whose
        // eviction ran between the early document's read and that write would be undone by storing the early answer, so
        // an answer older than MaxBatchMissAgeToCache is returned to this request but never stored.
        await using var world = await CacheWorld.StartAsync();
        world.Source.Streams = false; // a source that answers only when its whole batch ends: the age rule is for it (#3699)
        var early = Documents[0];
        var late = Documents[1];
        world.HoldUntilTheFirstAnswerIsTooOldToStore(late);

        var snapshots = (await world.Cached.GetUserAccessManyAsync(Oid, new[] { early, late }, CallerToken).WaitAsync(HangGuard))!;
        var batchEnded = DateTimeOffset.UtcNow;

        snapshots[0].AccessRights.Should().Be(AccessRights.Read | AccessRights.Write, "the early answer is still this request's answer");
        snapshots[0].Faulted.Should().BeFalse();
        (batchEnded - snapshots[0].CachedAt).Should().BeGreaterThan(CachedAccessDataSource.MaxBatchMissAgeToCache,
            "the early read finished well before the batch ended (the instrument's precondition)");
        snapshots[1].AccessRights.Should().Be(AccessRights.Read | AccessRights.Write);
        (await world.EntryAsync(early)).Should().BeNull("an answer read long before the batch ended is never stored");
        // The decorator measured its "batch ended" no later than this test's, so a late answer that is within the bound here
        // was within it there and must be stored. On a starved machine the late answer can itself age past the bound before
        // the batch returns; then it is (correctly) not stored and this half of the test has nothing to prove.
        if (batchEnded - snapshots[1].CachedAt <= CachedAccessDataSource.MaxBatchMissAgeToCache)
        {
            (await world.EntryAsync(late)).Should().NotBeNull("an answer read as the batch ended is stored, as by the single read");
        }
    }

    [Fact]
    public async Task CachedBatch_AStreamingSourceReportsAnEarlyRead_SoItIsStored_EvenThoughTheBatchEndsMuchLater()
    {
        // #3699 (second review, F2): the mirror of the test above with the PRODUCTION source, which reports each document's
        // answer as its own read completes. The early answer is stored because it was reported fresh; were it only stored when the
        // whole batch ended it would be older than MaxBatchMissAgeToCache by then and be dropped.
        // The age is measured on the real clock. When the machine itself pauses for longer than the limit between the read and its
        // report, the answer is (correctly) not stored and the run proves nothing: it is run again.
        var runs = 1;
        while (!await AnEarlyReportIsStoredAsync())
        {
            runs++.Should().BeLessThan(20, "a pause of over a second at that one point does not happen every time");
        }
    }

    /// <summary>False when the early answer was already too old to store as it was reported.</summary>
    private static async Task<bool> AnEarlyReportIsStoredAsync()
    {
        await using var world = await CacheWorld.StartAsync();
        world.Source.Streams.Should().BeTrue("this test is about the production source's own reports");
        var early = Documents[0];
        var late = Documents[1];
        world.HoldUntilTheFirstAnswerIsTooOldToStore(late);

        var snapshots = (await world.Cached.GetUserAccessManyAsync(Oid, new[] { early, late }, CallerToken).WaitAsync(HangGuard))!;
        var batchEnded = DateTimeOffset.UtcNow;

        (batchEnded - snapshots[0].CachedAt).Should().BeGreaterThan(CachedAccessDataSource.MaxBatchMissAgeToCache,
            "the early read finished well before the batch ended (the instrument's precondition)");
        snapshots[0].AccessRights.Should().Be(AccessRights.Read | AccessRights.Write);
        if (world.FirstAnswerAgeOnceReported > CachedAccessDataSource.MaxBatchMissAgeToCache)
        {
            return false;
        }

        (await world.EntryAsync(early)).Should().NotBeNull("an answer reported as its own read completed is stored, however long the rest of the batch takes");
        return true;
    }

    [Fact]
    public async Task CachedBatch_CancelledAfterOneReadCompleted_HasReportedAndStoredThatAnswer_AndOnlyThat()
    {
        // #3699 (second review, F2): production streaming, end to end. One document answers at once, the other is still being
        // read when the caller stops waiting. What had arrived is reported through onAnswered and kept in the cache, so the
        // next request reads only the document that did not arrive.
        await using var world = await CacheWorld.StartAsync();
        var answered = Documents[0];
        var pending = Documents[1];
        var never = new TaskCompletionSource();
        world.Dataverse.RpaHeldUntil = id => id == pending ? never.Task : Task.CompletedTask;
        var reported = new ConcurrentBag<int>();
        var firstReport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();

        var batch = world.Cached.GetUserAccessManyAsync(
            Oid, new[] { answered, pending }, CallerToken, (index, _) =>
            {
                reported.Add(index);
                firstReport.TrySetResult();
            }, cts.Token);
        await firstReport.Task.WaitAsync(HangGuard);

        reported.Should().Contain(0, "the completed read is reported before the batch ends");
        cts.Cancel();
        var act = async () => await batch;
        await act.Should().ThrowAsync<OperationCanceledException>("the caller stopped waiting");

        reported.Should().BeEquivalentTo(new[] { 0 }, "the document still being read was never reported");
        (await world.EntryAsync(answered)).Should().NotBeNull("the answer that had arrived is stored although the batch was cut short");
        (await world.EntryAsync(pending)).Should().BeNull("a read that never answered stores nothing");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════
    // AccessDataSourceBatch.ReadAsync — a source with no complete batch reply is asked per id
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReadAsync_AMockWithNoBatchSetup_IsAskedPerDocument()
    {
        var mock = new Mock<IAccessDataSource>();
        mock.Setup(s => s.GetUserAccessAsync(Oid, It.IsAny<string>(), CallerToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string user, string id, string? _, CancellationToken _) => new AccessSnapshot
            {
                UserId = user,
                ResourceId = id,
                AccessRights = id == Documents[1] ? AccessRights.None : AccessRights.Read,
            });

        var snapshots = await AccessDataSourceBatch.ReadAsync(mock.Object, Oid, Documents.Take(3).ToList(), CallerToken, CancellationToken.None);

        snapshots.Select(s => s.AccessRights).Should().Equal(AccessRights.Read, AccessRights.None, AccessRights.Read);
        mock.Verify(s => s.GetUserAccessAsync(Oid, It.IsAny<string>(), CallerToken, It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task ReadAsync_ANullSlot_IsAFaultedNone()
    {
        var source = new ScriptedSource { BatchReply = ids => ids.Select((id, i) => i == 1 ? null! : Allow(id)).ToArray() };

        var snapshots = await AccessDataSourceBatch.ReadAsync(source, Oid, Documents.Take(3).ToList(), CallerToken, CancellationToken.None);

        snapshots[1].AccessRights.Should().Be(AccessRights.None);
        snapshots[1].Faulted.Should().BeTrue("a missing answer is never an allow and never cached");
        snapshots[0].AccessRights.Should().Be(AccessRights.Read);
    }

    [Fact]
    public async Task BatchReply_SlotNamingAnotherDocument_IsAFault_NeverThatDocumentsAnswer()
    {
        // #3730 review pass 1 (K2): a full-length reply in another order must not grant one document's rights to another.
        var ids = Documents.Take(3).ToList();
        var source = new ScriptedSource
        {
            BatchReply = asked => new[] { Allow(asked[1]), Allow(asked[0]), Allow(asked[2].ToUpperInvariant()) },
        };

        var snapshots = await AccessDataSourceBatch.ReadAsync(source, Oid, ids, CallerToken, CancellationToken.None);

        snapshots[0].ResourceId.Should().Be(ids[0], "the fault is recorded for the id that was asked");
        snapshots[1].ResourceId.Should().Be(ids[1]);
        snapshots[0].Faulted.Should().BeTrue();
        snapshots[0].AccessRights.Should().Be(AccessRights.None);
        snapshots[1].Faulted.Should().BeTrue();
        snapshots[1].AccessRights.Should().Be(AccessRights.None);
        snapshots[2].Faulted.Should().BeFalse("the same id in another spelling is the same document");
        snapshots[2].AccessRights.Should().Be(AccessRights.Read);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-guid")]
    [InlineData(null)]
    public async Task BatchReply_SlotWithNoGuidId_ForAGuidAsk_IsAFault(string? answeredId)
    {
        // #3730 review pass 2 (K3): when the asked id is a GUID, a slot naming no GUID at all names no document, so it is
        // never taken as the asked document's answer.
        var ids = Documents.Take(2).ToList();
        var source = new ScriptedSource { BatchReply = asked => new[] { Allow(answeredId!), Allow(asked[1]) } };

        var snapshots = await AccessDataSourceBatch.ReadAsync(source, Oid, ids, CallerToken, CancellationToken.None);

        snapshots[0].ResourceId.Should().Be(ids[0], "the fault is recorded for the id that was asked");
        snapshots[0].Faulted.Should().BeTrue();
        snapshots[0].AccessRights.Should().Be(AccessRights.None);
        snapshots[1].Faulted.Should().BeFalse("a slot naming its own document is still its answer");
        snapshots[1].AccessRights.Should().Be(AccessRights.Read);
    }

    [Fact]
    public async Task BatchReply_ANonGuidAsk_IsStillTakenByPosition()
    {
        // Must-not-fire control for K3: an asked id that is not a GUID cannot be compared, so its slot is taken by position.
        var source = new ScriptedSource { BatchReply = _ => new[] { Allow("") } };

        var snapshots = await AccessDataSourceBatch.ReadAsync(source, Oid, new[] { "doc-a" }, CallerToken, CancellationToken.None);

        snapshots[0].Faulted.Should().BeFalse();
        snapshots[0].AccessRights.Should().Be(AccessRights.Read);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════
    // AuthorizationService.AuthorizeManyAsync / GetCallerAccessManyAsync
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AuthorizeMany_InInputOrder_EachTheSingleDecision_FromOneBatchRead()
    {
        var source = new ScriptedSource();
        source.Rights[Documents[1]] = AccessRights.None;
        source.Rights[Documents[3]] = AccessRights.None;
        var service = Service(source);
        var ids = Documents.Take(5).ToList();

        var batch = await service.AuthorizeManyAsync(Oid, ids, "read", CallerToken, "corr");
        var batchReads = source.BatchCalls;
        var single = new List<AuthorizationResult>();
        foreach (var id in ids)
        {
            single.Add(await service.AuthorizeAsync(Context(id)));
        }

        batchReads.Should().Be(1);
        batch.Select(Shape).Should().Equal(single.Select(Shape));
        batch.Select(r => r.ReasonCode).Should().Equal(
            $"allow:{ids[0]}", $"deny:{ids[1]}", $"allow:{ids[2]}", $"deny:{ids[3]}", $"allow:{ids[4]}");
    }

    [Fact]
    public async Task AuthorizeMany_NoCallerToken_DeniesEveryDocument_WithoutReading()
    {
        var source = new ScriptedSource();
        var service = Service(source);

        var results = await service.AuthorizeManyAsync(Oid, Documents.Take(3).ToList(), "read", userAccessToken: null, "corr");

        results.Should().HaveCount(3).And.OnlyContain(r => !r.IsAllowed && r.ReasonCode == "sdap.access.deny.no_caller_token");
        source.BatchCalls.Should().Be(0);
        source.SingleCalls.Should().Be(0);
    }

    [Fact]
    public async Task AuthorizeMany_ARuleThrowsForOneDocument_DeniesOnlyThatOne_AsASystemFailure()
    {
        var service = Service(new ScriptedSource(), throwFor: Documents[1]);

        var results = await service.AuthorizeManyAsync(Oid, Documents.Take(3).ToList(), "read", CallerToken, "corr");

        results.Select(r => r.IsAllowed).Should().Equal(true, false, true);
        results[1].ReasonCode.Should().Be(AuthorizationResult.SystemFailureReasonCode);
    }

    [Fact]
    public async Task AuthorizeMany_TheBatchReadThrows_EachDocumentIsDecidedOnItsOwnRead()
    {
        // A source whose batch throws as a whole (its batch loops and one id throws): only that id becomes a
        // system-failure deny; the others keep their own answers, as in the per-id loop.
        var source = new ScriptedSource { ThrowFor = Documents[2] };
        source.Rights[Documents[0]] = AccessRights.None;
        var service = Service(source);

        var results = await service.AuthorizeManyAsync(Oid, Documents.Take(4).ToList(), "read", CallerToken, "corr");

        results.Select(r => r.ReasonCode).Should().Equal(
            $"deny:{Documents[0]}", $"allow:{Documents[1]}", AuthorizationResult.SystemFailureReasonCode, $"allow:{Documents[3]}");
    }

    [Fact]
    public async Task AuthorizeMany_ASourceWithNoBatch_ReadsEachDocumentOnce_AndAThrowDeniesOnlyThatDocument()
    {
        // A source with only the single read (a decorator, a hand-written double): one read per document, never a
        // second read of a document after another document's read throws.
        var source = new PerIdOnlySource { ThrowFor = Documents[2] };
        source.Rights[Documents[0]] = AccessRights.None;
        var service = Service(source);

        var results = await service.AuthorizeManyAsync(Oid, Documents.Take(4).ToList(), "read", CallerToken, "corr");

        results.Select(r => r.ReasonCode).Should().Equal(
            $"deny:{Documents[0]}", $"allow:{Documents[1]}", AuthorizationResult.SystemFailureReasonCode, $"allow:{Documents[3]}");
        source.Calls.Should().Equal(Documents.Take(4), "each document is read exactly once, in input order");
    }

    [Fact]
    public async Task AuthorizeMany_AnExceptionEscapingTheService_IsNeverAnsweredByASecondRead()
    {
        // The verifier-item-7 shape (AnalysisEndpointsAuthorizationContractTests.Promote_SessionDocumentCheckException_Denies):
        // the read throws and the logger throws on that error, so the exception leaves the service. It must leave after
        // ONE read, as it did from AuthorizeAsync — not be caught and answered by reading the document again.
        var source = new PerIdOnlySource { ThrowFor = Documents[0] };
        var service = new AuthorizationService(source, new IAuthorizationRule[] { new NamingRule(null) }, new ThrowingOnErrorLogger());

        var authorize = () => service.AuthorizeManyAsync(Oid, new[] { Documents[0] }, "read", CallerToken, "corr");

        await authorize.Should().ThrowAsync<InvalidOperationException>().WithMessage("logger*");
        source.Calls.Should().Equal(new[] { Documents[0] }, "one read, never a re-read");
    }

    [Fact]
    public async Task CachedBatch_AnInnerSourceWithNoBatch_AnswersNoBatch_SoTheCallerAsksPerDocumentThroughTheCache()
    {
        var inner = new PerIdOnlySource { ThrowFor = Documents[1] };
        var cached = new CachedAccessDataSource(inner, new TenantCache(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<TenantCache>.Instance),
            new FixedHttpContextAccessor
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tid", Tenant) }, "test")),
                },
            }, NullLogger<CachedAccessDataSource>.Instance);

        var reply = await cached.GetUserAccessManyAsync(Oid, Documents.Take(3).ToList(), CallerToken);
        var results = await Service(cached).AuthorizeManyAsync(Oid, Documents.Take(3).ToList(), "read", CallerToken, "corr");

        reply.Should().BeNull("the inner source has no batch read, so neither has the decorator");
        inner.Calls.Should().Equal(Documents.Take(3), "the batch asked nothing; the per-document path read each once");
        results.Select(r => r.ReasonCode).Should().Equal(
            $"allow:{Documents[0]}", AuthorizationResult.SystemFailureReasonCode, $"allow:{Documents[2]}");
    }

    [Fact]
    public async Task Batch_TenDocumentsThatAllFault_EveryReadReleasesItsSlot_AndTheBatchCompletes()
    {
        // Ten reads through four slots: a slot not released on the fault path would leave six reads waiting forever.
        await using var dataverse = await FakeDataverse.StartAsync();
        foreach (var id in Documents)
        {
            dataverse.RpaStatusFor[id] = 500;
            dataverse.ProbeStatusFor[id] = 500;
        }

        var source = new SeamAccessDataSource(dataverse.CreateClient());

        var snapshots = (await source.GetUserAccessManyAsync(Oid, Documents, CallerToken).WaitAsync(HangGuard))!;

        snapshots.Should().HaveCount(Documents.Length)
            .And.OnlyContain(s => s.AccessRights == AccessRights.None && s.Faulted);
        dataverse.RpaCalls.Should().Be(Documents.Length);
    }

    [Fact]
    public async Task AuthorizeMany_CallerCancelled_DeniesEveryDocument_NeverAllows()
    {
        var service = Service(new ScriptedSource());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var results = await service.AuthorizeManyAsync(Oid, Documents.Take(3).ToList(), "read", CallerToken, "corr", cts.Token);

        results.Should().HaveCount(3).And.OnlyContain(r => !r.IsAllowed && r.ReasonCode == AuthorizationResult.SystemFailureReasonCode);
    }

    [Fact]
    public async Task GetCallerAccessMany_NoCallerToken_ReturnsNoneForEveryDocument_WithoutReading()
    {
        var source = new ScriptedSource();
        var service = Service(source);

        var snapshots = await service.GetCallerAccessManyAsync(Oid, Documents.Take(2).ToList(), userAccessToken: null);

        snapshots.Should().HaveCount(2).And.OnlyContain(s => s.AccessRights == AccessRights.None);
        source.BatchCalls.Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════
    // InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync — the observable answer is the sequential loop's
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════

    public static TheoryData<string, string> NarrowingScenarios() => new()
    {
        // (rights per document: A = allow, D = deny, T = the source throws, R = the rule throws), expected outcome
        { "ADD", "deny:1" },
        { "DAD", "deny:0" },
        { "DDD", "deny:0" },
        { "AAA", "allow:0" },
        { "A", "allow:0" },
        { "ATD", "system" },
        { "DTA", "deny:0" },
        { "ARD", "system" },
        { "AAAAAAAAAD", "deny:9" },
    };

    [Theory]
    [MemberData(nameof(NarrowingScenarios))]
    public async Task Narrowing_TheBatchAnswer_EqualsTheSequentialLoopsAnswer(string script, string expected)
    {
        var ids = Enumerable.Range(0, script.Length).Select(i => Guid.Parse(Documents[i])).ToList();
        var source = new ScriptedSource();
        string? ruleThrowsFor = null;
        for (var i = 0; i < script.Length; i++)
        {
            switch (script[i])
            {
                case 'D':
                    source.Rights[Documents[i]] = AccessRights.None;
                    break;
                case 'T':
                    source.ThrowFor = Documents[i];
                    break;
                case 'R':
                    ruleThrowsFor = Documents[i];
                    break;
            }
        }

        var service = Service(source, ruleThrowsFor);
        var http = RequestShowingEveryDocument();

        var batch = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
            http, service, Oid, ids, "read", CallerToken, "test", null, CancellationToken.None);
        var batchReads = source.BatchCalls;
        var sequential = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
            http, new PerDocumentView(service), Oid, ids, "read", CallerToken, "test", null, CancellationToken.None);

        Shape(batch).Should().Be(Shape(sequential), "the batch must give exactly the per-document loop's answer");
        batchReads.Should().Be(1, "the production service reads the set as one batch");
        var expectedCode = expected == "system"
            ? AuthorizationResult.SystemFailureReasonCode
            : $"{expected.Split(':')[0]}:{Documents[int.Parse(expected.Split(':')[1])]}";
        batch.ReasonCode.Should().Be(expectedCode);
    }

    // Mutation alert #1821: every batch scenario above runs with a narrowing that shows every document, so the batch
    // path's early return on a root deny (InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync) could be dropped,
    // inverted or forced without any of them failing. These three tell "root deny", "hidden by the narrowing" and "no
    // documents" apart on the batch path.

    [Fact]
    public async Task Narrowing_RootGrantsAllowEveryDocument_ButTheNarrowingHidesOne_TheBatchAnswerIsTheHiddenDenial()
    {
        var ids = Documents.Take(3).Select(Guid.Parse).ToList();
        var source = new ScriptedSource();
        var narrowing = new HidingNarrowing(hidden: ids[1]);

        var result = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
            narrowing.Request(), Service(source), Oid, ids, "read", CallerToken, "test", null, CancellationToken.None);

        result.IsAllowed.Should().BeFalse("a document the narrowing hides is never served, whatever the root grants say");
        result.ReasonCode.Should().Be(InternalPlaneDocumentNarrowing.HiddenReasonCode);
        result.RuleName.Should().Be(InternalPlaneDocumentNarrowing.HiddenRuleName);
        source.BatchCalls.Should().Be(1, "the root grants are read as one batch");
        narrowing.Calls.Should().Be(1, "an allowed batch goes on to the narrowing");
    }

    [Theory(DisplayName = "#4489: a hidden document is a definite no; a narrowing or a caller lookup that did not answer is marked, with the same reason")]
    [InlineData(StepZeroCallerKind.FlagTrue, false, false)]  // known external, narrowing answered: hidden
    [InlineData(StepZeroCallerKind.FlagTrue, true, true)]    // known external, narrowing faulted
    [InlineData(StepZeroCallerKind.LookupFault, false, true)] // caller could not be classified
    public async Task Narrowing_AnUnansweredHiddenDenial_IsMarkedIncomplete(StepZeroCallerKind caller, bool narrowingFaults, bool incomplete)
    {
        var hidden = Guid.Parse(Documents[0]);
        var narrowing = new HidingNarrowing(hidden);

        var result = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
            narrowing.Request(caller, narrowingFaults), Service(new ScriptedSource()), Oid, [hidden], "read", CallerToken, "test", null,
            CancellationToken.None);

        result.IsAllowed.Should().BeFalse();
        result.ReasonCode.Should().Be(InternalPlaneDocumentNarrowing.HiddenReasonCode);
        result.AnswerIncomplete.Should().Be(incomplete);
    }

    [Fact]
    public async Task Narrowing_ARootDenyOnTheBatchPath_IsAnsweredAsIs_WithoutAskingTheNarrowing()
    {
        var ids = Documents.Take(3).Select(Guid.Parse).ToList();
        var source = new ScriptedSource();
        source.Rights[Documents[1]] = AccessRights.None;
        // This narrowing would hide the very document the root grants deny: had it been asked, the answer would be its
        // hidden denial instead of the root deny.
        var narrowing = new HidingNarrowing(hidden: ids[1]);

        var result = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
            narrowing.Request(), Service(source), Oid, ids, "read", CallerToken, "test", null, CancellationToken.None);

        result.IsAllowed.Should().BeFalse();
        result.ReasonCode.Should().Be($"deny:{Documents[1]}", "the first root deny is the answer, unchanged");
        narrowing.Calls.Should().Be(0, "a request the root grants deny never reads the narrowing");
    }

    [Fact]
    public async Task Narrowing_NoDocumentsOnTheBatchPath_IsAllowed_WithoutAskingTheNarrowing()
    {
        var narrowing = new HidingNarrowing(hidden: Guid.Parse(Documents[0]));

        var result = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
            narrowing.Request(), Service(new ScriptedSource()), Oid, Array.Empty<Guid>(), "read", CallerToken, "test", null,
            CancellationToken.None);

        result.Should().NotBeNull("an empty list is answered, never left without an answer");
        result.IsAllowed.Should().BeTrue();
        result.ReasonCode.Should().Be("sdap.access.allow.no_documents");
        narrowing.Calls.Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════
    // SemanticSearchAuthorizationFilter — the scope=documentIds pre-check, end to end over the production stack
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task SearchDocumentIds_PreCheck_OneInnerBatch_AuthorizesOnlyReadableIds_AndNeverCachesTheFault()
    {
        // #3730 review pass 2 (test gap): the filter's documentIds pre-check through the REAL AuthorizationService over
        // CachedAccessDataSource over the production DataverseAccessDataSource (FakeDataverse behind it).
        await using var world = await CacheWorld.StartAsync();
        var allowed = Documents[0];
        var denied = Documents[1];
        var faulted = Documents[2];
        world.Dataverse.Rights[denied] = "";
        world.Dataverse.RpaStatusFor[faulted] = 500;
        world.Dataverse.ProbeStatusFor[faulted] = 500;

        var filter = new SemanticSearchAuthorizationFilter(world.Authorization());
        var http = SearchRequestShowingEveryDocument();
        var request = new SemanticSearchRequest
        {
            Query = "contract",
            Scope = SearchScope.DocumentIds,
            DocumentIds = [allowed, denied, faulted],
        };
        var nextCalled = false;

        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(http, request), _ =>
        {
            nextCalled = true;
            return ValueTask.FromResult<object?>(Results.Ok());
        });

        nextCalled.Should().BeTrue("one id is readable, so the request is allowed");
        var authorization = http.Items[SemanticSearchAuthorization.HttpContextItemsKey].Should()
            .BeOfType<SemanticSearchAuthorization>().Subject;
        authorization.AuthorizedDocumentIds.Should().BeEquivalentTo(new[] { allowed },
            "only the readable id is authorized; the denied and the faulted id are not");
        world.Source.BatchCalls.Should().Be(1, "the three misses go to the data source as ONE batch");
        world.Dataverse.LookupCalls.Should().Be(1, "one oid → systemuser lookup for the set");
        world.Source.OboCalls.Should().Be(1);
        (await world.EntryAsync(faulted)).Should().BeNull("a faulted answer is never stored (task 132)");
        (await world.EntryAsync(allowed)).Should().NotBeNull();
        (await world.EntryAsync(denied)).Should().NotBeNull("a legitimate None is an answer and is stored");
    }

    /// <summary>
    /// An authenticated caller with <c>oid</c>, <c>tid</c> and a bearer token, whose external flag cannot be read (no
    /// resolver), so the narrowing applies (fail closed) and shows every id.
    /// </summary>
    private static HttpContext SearchRequestShowingEveryDocument()
    {
        var http = RequestShowingEveryDocument();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("oid", Oid), new Claim("tid", Tenant) }, "Test"));
        http.Request.Headers.Authorization = $"Bearer {CallerToken}";
        return http;
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Harness
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static string Shape(AuthorizationResult result) => $"{result.IsAllowed}|{result.ReasonCode}|{result.RuleName}";

    private static AuthorizationContext Context(string id) => new()
    {
        UserId = Oid,
        ResourceId = id,
        Operation = "read",
        CorrelationId = "corr",
        UserAccessToken = CallerToken,
    };

    private static AccessSnapshot Allow(string id) => new() { UserId = Oid, ResourceId = id, AccessRights = AccessRights.Read };

    private sealed record StoredAccess(string ResourceId, int AccessRightsValue);

    /// <summary>The stored cache entry's id and rights (the decorator's stored shape, read case-insensitively).</summary>
    private static StoredAccess StoredEntry(string? json)
    {
        json.Should().NotBeNull("the answer was stored");
        return System.Text.Json.JsonSerializer.Deserialize<StoredAccess>(
            json!, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    private static AuthorizationService Service(IAccessDataSource source, string? throwFor = null)
        => new(source, new IAuthorizationRule[] { new NamingRule(throwFor) }, NullLogger<AuthorizationService>.Instance);

    /// <summary>
    /// A request whose narrowing shows every document: the caller's external flag cannot be read (no resolver), so the
    /// narrowing applies (fail closed), and the narrowing delegate returns every id visible.
    /// </summary>
    private static HttpContext RequestShowingEveryDocument()
    {
        var services = new ServiceCollection();
        services.AddSingleton<InternalRouteDocumentNarrowing>((ids, _) => Task.FromResult(
            DocumentNarrowingResult.NotNarrowed(ids.Select(id => new DocumentNarrowingRow(id, default, Guid.Empty, Guid.Empty)))));
        return new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
    }

    /// <summary>
    /// A narrowing that hides one document and shows every other id it is asked about, counting its calls. The request's
    /// caller cannot be classified (no resolver), so the narrowing applies (fail closed), as in
    /// <see cref="RequestShowingEveryDocument"/>.
    /// </summary>
    private sealed class HidingNarrowing(Guid hidden)
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        /// <summary><paramref name="caller"/>: what the caller lookup finds; null = no resolver, so the caller cannot be classified.</summary>
        public HttpContext Request(StepZeroCallerKind? caller = null, bool faults = false)
        {
            var services = new ServiceCollection();
            if (caller is { } kind)
            {
                StatedCaller.Register(services, kind, normaliseOid: true);
            }

            services.AddSingleton<InternalRouteDocumentNarrowing>((ids, _) =>
            {
                Interlocked.Increment(ref _calls);
                if (faults)
                {
                    throw new HttpRequestException("simulated narrowing fault");
                }

                var decided = ids.Distinct().ToDictionary(
                    id => new DocumentNarrowingRow(id, default, Guid.Empty, Guid.Empty),
                    id => id == hidden ? DocumentNarrowingReason.OwnRestricted : DocumentNarrowingReason.Visible);
                return Task.FromResult(new DocumentNarrowingResult(decided, faulted: false));
            });
            return new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        }
    }

    /// <summary>Allows a document whose snapshot has Read and denies one without; the reason names the document.</summary>
    private sealed class NamingRule(string? throwFor) : IAuthorizationRule
    {
        public Task<RuleResult> EvaluateAsync(AuthorizationContext context, AccessSnapshot snapshot, CancellationToken ct = default)
        {
            if (context.ResourceId == throwFor)
            {
                throw new InvalidOperationException("simulated rule failure");
            }

            return Task.FromResult(snapshot.AccessRights.HasFlag(AccessRights.Read)
                ? new RuleResult { Decision = AuthorizationDecision.Allow, ReasonCode = $"allow:{context.ResourceId}" }
                : new RuleResult { Decision = AuthorizationDecision.Deny, ReasonCode = $"deny:{context.ResourceId}" });
        }
    }

    /// <summary>The production service seen through the interface only: the narrowing then takes its per-document loop.</summary>
    private sealed class PerDocumentView(AuthorizationService inner) : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(AuthorizationContext context, CancellationToken ct = default)
            => inner.AuthorizeAsync(context, ct);
    }

    /// <summary>A hand-written source: Read unless told otherwise; throws for <see cref="ThrowFor"/>; counts both entries.</summary>
    /// <summary>A source with only the single read: the interface's batch default ("no batch") applies.</summary>
    private sealed class PerIdOnlySource : IAccessDataSource
    {
        private readonly ConcurrentQueue<string> _calls = new();

        public ConcurrentDictionary<string, AccessRights> Rights { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? ThrowFor { get; set; }

        public IReadOnlyList<string> Calls => _calls.ToArray();

        public Task<AccessSnapshot> GetUserAccessAsync(string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default)
        {
            _calls.Enqueue(resourceId);
            if (string.Equals(resourceId, ThrowFor, StringComparison.OrdinalIgnoreCase))
            {
                throw new TimeoutException("simulated access source failure");
            }

            return Task.FromResult(new AccessSnapshot
            {
                UserId = userId,
                ResourceId = resourceId,
                AccessRights = Rights.TryGetValue(resourceId, out var rights) ? rights : AccessRights.Read,
            });
        }

        public Task<AccessSnapshot> GetRecordAccessAsync(string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    /// <summary>A logger that throws when asked to log an error, so an exception leaves the authorization service.</summary>
    private sealed class ThrowingOnErrorLogger : ILogger<AuthorizationService>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                throw new InvalidOperationException("logger refused the error");
            }
        }
    }

    private sealed class ScriptedSource : IAccessDataSource
    {
        public ConcurrentDictionary<string, AccessRights> Rights { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? ThrowFor { get; set; }

        public Func<IReadOnlyList<string>, AccessSnapshot[]>? BatchReply { get; set; }

        private int _singleCalls;
        private int _batchCalls;

        public int SingleCalls => Volatile.Read(ref _singleCalls);

        public int BatchCalls => Volatile.Read(ref _batchCalls);

        public Task<AccessSnapshot> GetUserAccessAsync(string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _singleCalls);
            ct.ThrowIfCancellationRequested();
            if (string.Equals(resourceId, ThrowFor, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("simulated access source failure");
            }

            return Task.FromResult(new AccessSnapshot
            {
                UserId = userId,
                ResourceId = resourceId,
                AccessRights = Rights.TryGetValue(resourceId, out var rights) ? rights : AccessRights.Read,
            });
        }

        public async Task<IReadOnlyList<AccessSnapshot>?> GetUserAccessManyAsync(
            string userId, IReadOnlyList<string> resourceIds, string? userAccessToken, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _batchCalls);
            if (BatchReply is not null)
            {
                return BatchReply(resourceIds);
            }

            var results = new AccessSnapshot[resourceIds.Count];
            for (var i = 0; i < results.Length; i++)
            {
                results[i] = await GetUserAccessAsync(userId, resourceIds[i], userAccessToken, ct);
            }

            return results;
        }

        public Task<AccessSnapshot> GetRecordAccessAsync(string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class CacheWorld : IAsyncDisposable
    {
        private CacheWorld(FakeDataverse dataverse)
        {
            Dataverse = dataverse;
            Source = new SeamAccessDataSource(dataverse.CreateClient());
            Cache = new TenantCache(
                new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<TenantCache>.Instance);
            Cached = new CachedAccessDataSource(Source, Cache, new FixedHttpContextAccessor
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tid", Tenant) }, "test")),
                },
            }, NullLogger<CachedAccessDataSource>.Instance);
        }

        public FakeDataverse Dataverse { get; }

        public SeamAccessDataSource Source { get; }

        public ITenantCache Cache { get; }

        public CachedAccessDataSource Cached { get; }

        public static async Task<CacheWorld> StartAsync() => new(await FakeDataverse.StartAsync());

        public AuthorizationService Authorization() => Service(Cached);

        /// <summary>How old the batch's first answer was once the source had reported it: at least the age the decorator saw.</summary>
        public TimeSpan FirstAnswerAgeOnceReported { get; private set; }

        /// <summary>
        /// Holds <paramref name="documentId"/>'s read until the batch's FIRST document has been read and its answer has passed
        /// <see cref="CachedAccessDataSource.MaxBatchMissAgeToCache"/> on the clock the product uses.
        /// </summary>
        public void HoldUntilTheFirstAnswerIsTooOldToStore(string documentId)
        {
            var tooOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Dataverse.RpaHeldUntil = id => id == documentId ? tooOld.Task : Task.CompletedTask;
            Source.AnswerReported = (index, snapshot) =>
            {
                if (index == 0)
                {
                    FirstAnswerAgeOnceReported = DateTimeOffset.UtcNow - snapshot.CachedAt;
                    _ = ReleaseOnceTooOldAsync(snapshot.CachedAt);
                }
            };

            async Task ReleaseOnceTooOldAsync(DateTimeOffset readAt)
            {
                while (DateTimeOffset.UtcNow - readAt <= CachedAccessDataSource.MaxBatchMissAgeToCache)
                {
                    await Task.Delay(50);
                }

                tooOld.TrySetResult();
            }
        }

        /// <summary>The stored entry for one document, read without the decorator. The cache write is fire-and-forget, so
        /// a present entry is waited for briefly; an absent one is checked after the same wait.</summary>
        public async Task<string?> EntryAsync(string documentId)
        {
            var id = CachedAccessDataSource.DocumentAccessCacheId("obo", Oid, CachedAccessDataSource.DocumentIdSegment(documentId));
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var entry = await Cache.GetStringAsync(
                    Tenant, CachedAccessDataSource.DocumentAccessResource, id, CachedAccessDataSource.CacheVersion);
                if (entry is not null)
                {
                    return entry;
                }

                await Task.Yield();
            }

            return null;
        }

        public ValueTask DisposeAsync() => Dataverse.DisposeAsync();
    }

    private sealed class FixedHttpContextAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    /// <summary>
    /// The PRODUCTION data source with its one non-drivable step — the MSAL OBO exchange — replaced; every Dataverse
    /// read, and the classification of its answer, is production code.
    /// </summary>
    private sealed class SeamAccessDataSource : DataverseAccessDataSource, IAccessDataSource
    {
        private int _oboCalls;
        private int _batchCalls;

        public SeamAccessDataSource(HttpClient client)
            : base(
                Mock.Of<IDataverseService>(),
                client,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Dataverse:ServiceUrl"] = "https://fake-dataverse.crm.dynamics.com",
                    ["Graph:ManagedIdentity:Enabled"] = "true",
                }).Build(),
                NullLogger<DataverseAccessDataSource>.Instance,
                credential: new StaticTokenCredential())
        {
        }

        public bool OboFails { get; init; }

        public int OboCalls => Volatile.Read(ref _oboCalls);

        public int BatchCalls => Volatile.Read(ref _batchCalls);

        public void ResetCounts()
        {
            Interlocked.Exchange(ref _oboCalls, 0);
            Interlocked.Exchange(ref _batchCalls, 0);
        }

        internal override Task<string> GetDataverseTokenViaOBOAsync(string userAccessToken, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _oboCalls);
            return OboFails
                ? Task.FromException<string>(new InvalidOperationException("simulated OBO exchange failure"))
                : Task.FromResult("obo-dataverse-token");
        }

        /// <summary>Counts the batch entry, then runs the production one (interface re-implementation: every other member
        /// still maps to the production class).</summary>
        Task<IReadOnlyList<AccessSnapshot>?> IAccessDataSource.GetUserAccessManyAsync(
            string userId, IReadOnlyList<string> resourceIds, string? userAccessToken, CancellationToken ct)
        {
            Interlocked.Increment(ref _batchCalls);
            return GetUserAccessManyAsync(userId, resourceIds, userAccessToken, ct);
        }

        /// <summary>
        /// False makes this a source that answers only when its WHOLE batch ends (it reports every answer then, as the interface's
        /// default does), True (the default) is the production source, which reports each answer as its read completes (GitHub #3699).
        /// </summary>
        public bool Streams { get; set; } = true;

        /// <summary>Called as the production source reports each document's answer, after the asker has handled a streamed one.</summary>
        public Action<int, AccessSnapshot>? AnswerReported { get; set; }

        /// <summary>The streaming entry the cache decorator asks (#3699): counted as the same one batch.</summary>
        async Task<IReadOnlyList<AccessSnapshot>?> IAccessDataSource.GetUserAccessManyAsync(
            string userId, IReadOnlyList<string> resourceIds, string? userAccessToken,
            Action<int, AccessSnapshot>? onAnswered, CancellationToken ct)
        {
            Interlocked.Increment(ref _batchCalls);
            if (Streams)
            {
                return await GetUserAccessManyAsync(userId, resourceIds, userAccessToken, (index, snapshot) =>
                {
                    onAnswered?.Invoke(index, snapshot);
                    AnswerReported?.Invoke(index, snapshot);
                }, ct);
            }

            var reply = (await GetUserAccessManyAsync(userId, resourceIds, userAccessToken, AnswerReported, ct))!;
            for (var i = 0; i < reply.Count; i++)
            {
                onAnswered?.Invoke(i, reply[i]);
            }

            return reply;
        }
    }

    private sealed class StaticTokenCredential : TokenCredential
    {
        private static AccessToken Token => new("test-token-not-a-credential", DateTimeOffset.UtcNow.AddHours(1));

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(Token);
    }

    /// <summary>
    /// The Web API surface <see cref="DataverseAccessDataSource"/> reads, over an in-memory server: the oid lookup,
    /// RetrievePrincipalAccess per document (with an in-flight counter), the document probe, and — must not fire — the
    /// team and role reads.
    /// </summary>
    private sealed class FakeDataverse : IAsyncDisposable
    {
        private static readonly Regex DocumentIdPattern = new(@"sprk_documents\(([0-9a-fA-F-]{36})\)", RegexOptions.Compiled);
        private readonly WebApplication _app;
        private int _lookups;
        private int _rpas;
        private int _teams;
        private int _roles;
        private int _total;
        private int _inFlight;
        private int _maxInFlight;

        private FakeDataverse(WebApplication app) => _app = app;

        public int LookupStatus { get; set; } = 200;

        public string LookupBody { get; set; } = "{\"value\":[{\"systemuserid\":\"37300000-0000-0000-0000-0000000000f9\"}]}";

        public ConcurrentDictionary<string, string> Rights { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ConcurrentDictionary<string, int> RpaStatusFor { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ConcurrentDictionary<string, int> ProbeStatusFor { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>When set, a document's RetrievePrincipalAccess is answered only once the task given for its id has completed.</summary>
        public Func<string, Task>? RpaHeldUntil { get; set; }

        public TimeSpan RpaDelay { get; set; } = TimeSpan.Zero;

        public int LookupCalls => Volatile.Read(ref _lookups);

        public int RpaCalls => Volatile.Read(ref _rpas);

        public int TeamCalls => Volatile.Read(ref _teams);

        public int RoleCalls => Volatile.Read(ref _roles);

        public int TotalCalls => Volatile.Read(ref _total);

        public int MaxRpaInFlight => Volatile.Read(ref _maxInFlight);

        public void Reset()
        {
            Interlocked.Exchange(ref _lookups, 0);
            Interlocked.Exchange(ref _rpas, 0);
            Interlocked.Exchange(ref _teams, 0);
            Interlocked.Exchange(ref _roles, 0);
            Interlocked.Exchange(ref _total, 0);
            Interlocked.Exchange(ref _maxInFlight, 0);
        }

        public static async Task<FakeDataverse> StartAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            var app = builder.Build();
            var fake = new FakeDataverse(app);
            app.Map("/api/data/v9.2/{**rest}", (HttpContext context) => fake.HandleAsync(context));
            await app.StartAsync();
            return fake;
        }

        public HttpClient CreateClient()
        {
            var client = _app.GetTestClient();
            client.BaseAddress = new Uri("http://localhost/api/data/v9.2/");
            client.Timeout = HangGuard;
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        private async Task HandleAsync(HttpContext context)
        {
            Interlocked.Increment(ref _total);
            var path = Uri.UnescapeDataString(context.Request.Path.Value ?? string.Empty)["/api/data/v9.2/".Length..];

            if (path == "systemusers")
            {
                Interlocked.Increment(ref _lookups);
                await WriteAsync(context, LookupStatus, LookupStatus == 200 ? LookupBody : "{\"error\":{}}");
                return;
            }

            if (path.EndsWith("/teammembership_association", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _teams);
                await WriteAsync(context, 200, "{\"value\":[]}");
                return;
            }

            if (path.EndsWith("/systemuserroles_association", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _roles);
                await WriteAsync(context, 200, "{\"value\":[]}");
                return;
            }

            if (path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _rpas);
                var documentId = DocumentIdPattern.Match(Uri.UnescapeDataString(context.Request.QueryString.Value ?? string.Empty)).Groups[1].Value;
                var now = Interlocked.Increment(ref _inFlight);
                int seen;
                while ((seen = Volatile.Read(ref _maxInFlight)) < now
                       && Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen)
                {
                }

                try
                {
                    if (RpaDelay > TimeSpan.Zero)
                    {
                        await Task.Delay(RpaDelay, context.RequestAborted);
                    }

                    if (RpaHeldUntil is { } heldUntil)
                    {
                        await heldUntil(documentId).WaitAsync(context.RequestAborted);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlight);
                }

                if (RpaStatusFor.TryGetValue(documentId, out var status))
                {
                    await WriteAsync(context, status, "{\"error\":{}}");
                    return;
                }

                var rights = Rights.TryGetValue(documentId, out var r) ? r : "ReadAccess,WriteAccess";
                await WriteAsync(context, 200, $"{{\"AccessRights\":\"{rights}\"}}");
                return;
            }

            // The document probe: sprk_documents({id}).
            var probed = DocumentIdPattern.Match(path).Groups[1].Value;
            await WriteAsync(context, ProbeStatusFor.TryGetValue(probed, out var probeStatus) ? probeStatus : 200,
                "{\"sprk_documentid\":\"" + probed + "\"}");
        }

        private static async Task WriteAsync(HttpContext context, int status, string json)
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(json, Encoding.UTF8);
        }
    }
}
