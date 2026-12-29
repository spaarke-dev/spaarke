using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Ai.Telemetry;
using Sprk.Bff.Api.Services.Compose;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.Mocks;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ChatSessions;

/// <summary>
/// The writers of one stored chat session: a chat turn writes the conversation, a tab save writes the open tabs. Each keeps
/// what the other wrote.
/// </summary>
public class SessionDocumentWritersTests
{
    private const string Tenant = "tenant-1";
    private const string Session = "session-1";

    private readonly TrackingTenantCache _cache = new();
    private readonly Mock<Container> _container = new();
    private readonly List<StoredSession> _warmWrites = [];
    private readonly SessionPersistenceService _sut;
    private readonly StepTime _time = new();

    public SessionDocumentWritersTests()
    {
        WarmStoreAnswers(new CosmosException("Not found", HttpStatusCode.NotFound, 0, "", 0));
        _container.Setup(c => c.UpsertItemAsync(
                It.IsAny<StoredSession>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns((StoredSession session, PartitionKey? _, ItemRequestOptions _, CancellationToken _) => WarmWriteAsync(session));
        var cosmos = new Mock<CosmosClient>();
        cosmos.Setup(c => c.GetContainer(It.IsAny<string>(), It.IsAny<string>())).Returns(_container.Object);
        _sut = new SessionPersistenceService(
            _cache, cosmos.Object, new ConfigurationBuilder().AddInMemoryCollection([new("CosmosPersistence:DatabaseName", "test")]).Build(), NullLogger<SessionPersistenceService>.Instance, Mock.Of<IContextEventEmitter>())
        {
            Time = _time,
        };
    }

    private Func<StoredSession, Task> _beforeWarmWrite = _ => Task.CompletedTask;

    [Fact]
    public async Task AChatTurn_KeepsTheOpenTabsAndTheActiveTab_InBothStores()
    {
        await SeedAsync(Tab("t1"));
        await _sut.SaveTabsAsync(Session, Tenant, [Tab("t1"), Tab("t2")], "t2");

        // The document of a turn is mapped from the conversation, which holds no tabs.
        await _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);

        var stored = await StoredAsync();
        stored.Messages.Should().ContainSingle(m => m.Content == "hello");
        stored.Tabs.Select(t => t.Id).Should().Equal("t1", "t2");
        stored.ActiveTabId.Should().Be("t2");
        _warmWrites[^1].Tabs.Select(t => t.Id).Should().Equal("t1", "t2");
        _warmWrites[^1].ActiveTabId.Should().Be("t2");
    }

    [Fact]
    public async Task AChatTurn_AfterTheHotCopyExpired_KeepsTheTabsOfTheWarmCopy()
    {
        var response = new Mock<ItemResponse<StoredSession>>();
        response.SetupGet(r => r.Resource).Returns(Document(Tab("t1")));
        _container.Setup(c => c.ReadItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response.Object);

        await _sut.PersistSessionAsync(TurnDocument("hello"));

        (await StoredAsync()).Tabs.Should().ContainSingle(t => t.Id == "t1");
    }

    [Fact]
    public async Task WhenTheStoredDocumentCannotBeRead_AChatTurnWritesNothingOverIt()
    {
        WarmStoreAnswers(new CosmosException("Unavailable", HttpStatusCode.ServiceUnavailable, 0, "", 0));

        await _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);

        _warmWrites.Should().BeEmpty();
        _cache.SetCount.Should().Be(0);
    }

    [Fact]
    public async Task ATabSaveDuringAChatTurn_LosesNeither()
    {
        // The turn has read the stored document and has not written it yet when the tab save arrives.
        var turnIsReading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _container.Setup(c => c.ReadItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                var response = new Mock<ItemResponse<StoredSession>>();
                response.SetupGet(r => r.Resource).Returns(Document(Tab("t1")));
                if (turnIsReading.TrySetResult())
                {
                    await release.Task;
                }

                return response.Object;
            });

        var turn = _sut.PersistSessionAsync(TurnDocument("hello"));
        await turnIsReading.Task;
        var save = _sut.SaveTabsAsync(Session, Tenant, [Tab("t1"), Tab("t2")], "t2");
        await Task.WhenAny(save, Task.Delay(200));
        release.SetResult();
        await Task.WhenAll(turn, save);

        var stored = await StoredAsync();
        stored.Tabs.Should().HaveCount(2);
        stored.Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task TheWarmStore_EndsWithTheNewestDocument_WhenAnEarlierWriteIsSlow()
    {
        await SeedAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeWarmWrite = session => session.Tabs.Count == 1 ? release.Task : Task.CompletedTask;

        await _sut.SaveTabsAsync(Session, Tenant, [Tab("t1")], "t1");
        var turn = _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);
        await _sut.SaveTabsAsync(Session, Tenant, [Tab("t1"), Tab("t2")], "t2");
        release.SetResult();
        await turn;
        await _sut.RecordReturnedTabsAsync(Session, Tenant, [], []);
        await WaitForAsync(() => _warmWrites.Count == 4);

        _warmWrites[2].Tabs.Should().HaveCount(2, "the writes land in the order they were made");
    }

    [Fact]
    public async Task ADelete_ComesAfterAWarmWriteThatIsStillOnItsWay()
    {
        await SeedAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeWarmWrite = _ => release.Task;
        var writtenBeforeDelete = -1;
        _container.Setup(c => c.DeleteItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Callback(() => writtenBeforeDelete = _warmWrites.Count)
            .ReturnsAsync(Mock.Of<ItemResponse<StoredSession>>());

        await _sut.SaveTabsAsync(Session, Tenant, [Tab("t1")], "t1");
        var delete = _sut.DeleteSessionAsync(Tenant, Session);
        release.SetResult();
        await delete;

        writtenBeforeDelete.Should().Be(1);
    }

    [Fact]
    public async Task ADelete_DeletesNothing_WhileAnyWriteOfTheSessionIsStillRunning()
    {
        // The first write hangs; the second one overtakes it after the wait and completes.
        await SeedAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeWarmWrite = session => session.Messages.Count == 0 ? release.Task : Task.CompletedTask;
        await _sut.SaveTabsAsync(Session, Tenant, [Tab("t1")], "t1");
        var turn = _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);
        await _time.PassNextPauseAsync();
        await turn;

        var delete = _sut.DeleteSessionAsync(Tenant, Session);
        await _time.PassNextPauseAsync();

        (await ((Func<Task>)(() => delete)).Should().ThrowAsync<SdapProblemException>()).Which.Should().Match<SdapProblemException>(
            problem => problem.StatusCode == 503 && problem.Code == "session.store-unavailable");
        VerifyWarmDeletes(Times.Never());
        (await StoredAsync()).Messages.Should().ContainSingle();

        release.SetResult();
        await _sut.DeleteSessionAsync(Tenant, Session);
        VerifyWarmDeletes(Times.Once());
        _warmWrites.Should().HaveCount(2, "no write is left that could bring the session back");
        (await StoredAsync()).Should().BeNull();
    }

    [Fact]
    public async Task AWriteThatWaitsForADelete_DoesNotBringTheSessionBack()
    {
        await SeedAsync(Tab("t1"));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _container.Setup(c => c.DeleteItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await release.Task;
                return Mock.Of<ItemResponse<StoredSession>>();
            });

        var delete = _sut.DeleteSessionAsync(Tenant, Session);
        var turn = _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);
        release.SetResult();
        await Task.WhenAll(delete, turn);

        _warmWrites.Should().BeEmpty();
        (await StoredAsync()).Should().BeNull();
    }

    // ── a deleted session stays deleted ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ATurnThatEndsAfterTheDelete_IsNotSaved_AndTheSessionStaysDeleted()
    {
        var manager = Manager();
        var session = await manager.CreateSessionAsync(Tenant, "owner", documentId: null);
        await manager.DeleteSessionAsync(Tenant, session.SessionId);
        _warmWrites.Clear();
        var history = new ChatHistoryManager(manager, _dataverse.Object, NullLogger<ChatHistoryManager>.Instance);

        var turn = () => history.AddMessageAsync(session, Message("hello"));

        (await turn.Should().ThrowAsync<SdapProblemException>()).Which.Should().Match<SdapProblemException>(
            problem => problem.StatusCode == 404 && problem.Code == "session.deleted");
        await ShouldBeGoneAsync(session.SessionId);
        _dataverse.Verify(d => d.ArchiveSessionAsync(Tenant, session.SessionId, It.IsAny<CancellationToken>()), Times.Once());
        _dataverse.Verify(d => d.CreateSessionAsync(It.IsAny<ChatSession>(), It.IsAny<CancellationToken>()), Times.Once());
        _dataverse.Verify(d => d.UpdateSessionActivityAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Theory]
    [InlineData("turn")]
    [InlineData("message")]
    [InlineData("summary")]
    [InlineData("tabs")]
    [InlineData("marks")]
    [InlineData("files")]
    public async Task NoWriteOfTheStoredDocument_BringsADeletedSessionBack(string write)
    {
        await SeedAsync(Tab("t1"));
        await _sut.DeleteSessionAsync(Tenant, Session);

        var saved = write switch
        {
            "turn" => await NotReportedAsync(_sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true)),
            "message" => await NotReportedAsync(_sut.PersistMessageAsync(Tenant, Session, TurnDocument("hello").Messages[0])),
            "summary" => await NotReportedAsync(_sut.PersistSummaryAsync(Tenant, Session, new SessionSummary("summary", [], 1, DateTimeOffset.UnixEpoch, "model"))),
            "tabs" => await _sut.SaveTabsAsync(Session, Tenant, [Tab("t1")], "t1"),
            "marks" => await _sut.RecordReturnedTabsAsync(Session, Tenant, ["t1"], []),
            _ => await _sut.UpdateUploadedFilesAsync(Session, Tenant, []),
        };

        saved.Should().BeFalse();
        await ShouldBeGoneAsync(Session);
    }

    [Fact]
    public async Task AWarmWriteThatADeleteOnAnotherInstanceOvertook_IsTakenBack()
    {
        await SeedAsync(Tab("t1"));
        _beforeWarmWrite = _ => MarkAsync(Session);

        await _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);

        VerifyWarmDeletes(Times.Once());
    }

    [Fact]
    public async Task AReadDuringTheDelete_DoesNotLeaveTheSessionInRedis()
    {
        // The delete waits for a running write; the read puts the conversation in Redis meanwhile.
        await SeedAsync(Tab("t1"));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeWarmWrite = _ => release.Task;
        await _sut.PersistSessionAsync(TurnDocument("hello"));
        var manager = Manager();

        var delete = manager.DeleteSessionAsync(Tenant, Session);
        await _cache.RemoveAsync(Tenant, "session", Session, 1);
        (await manager.GetSessionAsync(Tenant, Session)).Should().NotBeNull("nothing is deleted yet");
        delete.IsCompleted.Should().BeFalse();
        release.SetResult();
        await delete;

        _warmWrites.Clear();
        await ShouldBeGoneAsync(Session);
        (await manager.GetSessionAsync(Tenant, Session)).Should().BeNull();
    }

    [Fact]
    public async Task AReadThatEndsAfterTheDelete_DoesNotPutTheSessionBackInRedis()
    {
        var release = new TaskCompletionSource<StoredSession?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStore = new Mock<ISessionPersistenceService>();
        slowStore.Setup(s => s.LoadSessionAsync(Tenant, Session, It.IsAny<CancellationToken>())).Returns(release.Task);
        await SeedAsync(Tab("t1"));

        var read = Manager(slowStore.Object).GetSessionAsync(Tenant, Session);
        await Manager().DeleteSessionAsync(Tenant, Session);
        release.SetResult(Document(Tab("t1")));
        await read;

        await ShouldBeGoneAsync(Session);
    }

    [Fact]
    public async Task AfterADeleteThatCosmosDidNotTake_TheSessionIsSavedAgain_AndDeletingAgainCompletes()
    {
        await SeedAsync(Tab("t1"));
        WarmStoreReturnsWhatItTook();
        var manager = Manager();
        var session = (await manager.GetSessionAsync(Tenant, Session))!;
        WarmDeleteAnswers(() => throw new TimeoutException());

        var delete = () => manager.DeleteSessionAsync(Tenant, Session);
        (await delete.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);

        await manager.UpdateSessionCacheAsync(session with { Title = "Lease" }, awaitCosmosWrite: true);
        (await _sut.SaveTabsAsync(Session, Tenant, [Tab("t1"), Tab("t2")], "t2")).Should().BeTrue();
        (await manager.GetSessionAsync(Tenant, Session))!.Title.Should().Be("Lease");
        _warmWrites[^1].Should().Match<StoredSession>(stored => stored.Title == "Lease" && stored.Tabs.Count == 2);

        WarmDeleteAnswers(() => WarmStoreAnswers(new CosmosException("Not found", HttpStatusCode.NotFound, 0, "", 0)));
        _warmWrites.Clear();
        await manager.DeleteSessionAsync(Tenant, Session);
        await ShouldBeGoneAsync(Session);
    }

    [Fact]
    public async Task WhenRedisFailsAtTheEndOfTheDelete_DeletingAgainCompletes()
    {
        await SeedAsync(Tab("t1"));
        var manager = Manager();
        WarmDeleteAnswers(() => _cache.RemoveThrows = new TimeoutException());

        var delete = () => manager.DeleteSessionAsync(Tenant, Session);
        (await delete.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);

        _cache.RemoveThrows = null;
        WarmDeleteAnswers(() => { });
        var session = await manager.GetSessionAsync(Tenant, Session);
        session.Should().NotBeNull("the route finds the session, so it can be deleted again");
        await manager.UpdateSessionCacheAsync(session!, awaitCosmosWrite: true);
        _warmWrites.Clear();
        await manager.DeleteSessionAsync(Tenant, Session);
        await ShouldBeGoneAsync(Session);
    }

    [Theory]
    [InlineData(true, "remove stored-session")]
    [InlineData(true, "delete stored document")]
    [InlineData(true, "remove session")]
    [InlineData(true, "mark for a day")]
    [InlineData(false, "remove session")]
    [InlineData(false, "mark for a day")]
    public async Task ADeleteThatStopsAtAnyStep_RefusesWritesForFiveMinutes(bool hasStore, string lastStep)
    {
        await SeedAsync(Tab("t1"));
        var manager = hasStore
            ? Manager()
            : new ChatSessionManager(_cache, _dataverse.Object, NullLogger<ChatSessionManager>.Instance);
        TimeSpan? markedFor = null;
        var stopped = false;
        void Step(string step)
        {
            stopped |= step == lastStep;
            if (stopped)
            {
                throw new TimeoutException();
            }
        }

        _cache.BeforeWrite = (write, resource, ttl) =>
        {
            Step(ttl == DeletedSessionMarker.Ttl ? "mark for a day" : $"{write} {resource}");
            markedFor = resource == "deleted-session" ? ttl : markedFor;
        };
        WarmDeleteAnswers(() => Step("delete stored document"));

        var delete = () => manager.DeleteSessionAsync(Tenant, Session);

        (await delete.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);
        markedFor.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task ACompletedDelete_MarksTheSessionForADay_AfterItsLastCopyIsGone()
    {
        await SeedAsync(Tab("t1"));
        var steps = new List<string>();
        _cache.BeforeWrite = (write, resource, ttl) => steps.Add($"{write} {resource} {ttl}".TrimEnd());
        WarmDeleteAnswers(() => steps.Add("delete stored document"));

        await Manager().DeleteSessionAsync(Tenant, Session);

        steps.Should().Equal(
            "set deleted-session 00:05:00", "remove stored-session", "delete stored document",
            "remove session", "set deleted-session 1.00:00:00");
    }

    [Fact]
    public async Task WhenArchivingFails_TheSessionStaysUsable_AndDeletingAgainCompletes()
    {
        await SeedAsync(Tab("t1"));
        WarmStoreReturnsWhatItTook();
        var manager = Manager();
        _dataverse.Setup(d => d.ArchiveSessionAsync(Tenant, Session, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("archive"));

        var delete = () => manager.DeleteSessionAsync(Tenant, Session);

        await delete.Should().ThrowAsync<InvalidOperationException>().WithMessage("archive");
        var session = await manager.GetSessionAsync(Tenant, Session);
        session.Should().NotBeNull("no copy of the session was deleted");
        await manager.UpdateSessionCacheAsync(session!, awaitCosmosWrite: true);

        _dataverse.Setup(d => d.ArchiveSessionAsync(Tenant, Session, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        _warmWrites.Clear();
        await manager.DeleteSessionAsync(Tenant, Session);
        await ShouldBeGoneAsync(Session);
    }

    [Fact]
    public async Task WhenRedisDoesNotAnswer_ADeleteEndsWith503_AndLeavesTheDataverseRecord()
    {
        await SeedAsync(Tab("t1"));
        _cache.GetThrows = new TimeoutException();

        var delete = () => Manager().DeleteSessionAsync(Tenant, Session);

        (await delete.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);
        _dataverse.Verify(d => d.ArchiveSessionAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task WhenTheDeletedMarkerCannotBeRead_ATurnIsStillSaved()
    {
        await SeedAsync(Tab("t1"));
        WarmStoreReturnsWhatItTook();
        var manager = Manager();
        var session = (await manager.GetSessionAsync(Tenant, Session))!;
        _cache.GetThrows = new TimeoutException();

        await manager.UpdateSessionCacheAsync(session with { Title = "Lease" }, awaitCosmosWrite: true);
        _cache.GetThrows = null;

        (await manager.GetSessionAsync(Tenant, Session))!.Title.Should().Be("Lease");
        _warmWrites.Should().ContainSingle().Which.Title.Should().Be("Lease");
    }

    [Fact]
    public async Task ADocumentSave_IsNotFailedByASessionThatIsDeletedMeanwhile()
    {
        var sessions = new DeletedMeanwhile(_cache, _dataverse.Object);
        var resolution = new ComposeRecordResolution(
            sessions, Mock.Of<IGenericEntityService>(), NullLogger.Instance, dedupDetector: null);

        (await resolution.RebindSessionDocumentIdAsync(Tenant, Session, "drive-item", "document", CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task ATurnThatRedisRefused_IsNotWrittenToTheWarmStore_WhenTheSessionIsDeletedMeanwhile()
    {
        // The turn's warm write waits for an earlier one; the session is marked as deleted in that time.
        await SeedAsync(Tab("t1"));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeWarmWrite = session => session.Messages.Count == 0 ? release.Task : Task.CompletedTask;
        await _sut.SaveTabsAsync(Session, Tenant, [Tab("t1")], "t1");
        _cache.SetThrows = new TimeoutException();
        var turn = _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);
        _cache.SetThrows = null;
        await MarkAsync(Session);

        release.SetResult();
        await turn;

        _warmWrites.Should().NotContain(session => session.Messages.Count > 0);
    }

    [Fact]
    public async Task AClientThatLeavesDuringASave_DoesNotKeepTheDocumentOutOfRedis()
    {
        using var client = new CancellationTokenSource();
        _container.Setup(c => c.ReadItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                client.Cancel();
                throw new CosmosException("Not found", HttpStatusCode.NotFound, 0, "", 0);
            });

        await _sut.PersistSessionAsync(TurnDocument("hello"), client.Token, awaitCosmosWrite: true);

        (await StoredAsync()).Messages.Should().ContainSingle(m => m.Content == "hello");
    }

    [Fact]
    public async Task AFileUploadedDuringTheDelete_IsErased()
    {
        await SeedAsync(Tab("t1"));
        var blobs = new InMemorySessionFileBlobGateway();
        UploadWhileArchiving(blobs);

        await Manager(files: blobs).DeleteSessionAsync(Tenant, Session);

        blobs.Count.Should().Be(0);
        (await _cache.GetAsync<string>(Tenant, SessionUploadCacheKeys.BinaryResource, SessionUploadCacheKeys.CacheId(Session, "late"), SessionUploadCacheKeys.Version))
            .Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenAFileUploadedDuringTheDeleteCannotBeErased_TheDeleteEndsWith503_AndDeletingAgainErasesIt(bool storageTimesOut)
    {
        await SeedAsync(Tab("t1"));
        var blobs = new InMemorySessionFileBlobGateway();
        UploadWhileArchiving(blobs, () => (blobs.FailNextDelete, blobs.TimeOutNextDelete) = (!storageTimesOut, storageTimesOut));
        var signal = new Mock<ISessionFilesCleanupSignal>();
        var manager = Manager(files: blobs, signal: signal.Object);

        var delete = () => manager.DeleteSessionAsync(Tenant, Session);

        (await delete.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);
        blobs.Count.Should().Be(1);
        signal.VerifyNoOtherCalls();
        (await manager.GetSessionAsync(Tenant, Session)).Should().NotBeNull("the route finds the session, so it can be deleted again");
        _dataverse.Setup(d => d.ArchiveSessionAsync(Tenant, Session, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        await manager.DeleteSessionAsync(Tenant, Session);
        blobs.Count.Should().Be(0);
        await ShouldBeGoneAsync(Session);
    }

    [Fact]
    public async Task WhenOnlyTheMarkerForADayFails_TheSearchChunksAreStillRemoved()
    {
        await SeedAsync(Tab("t1"));
        var signal = new Mock<ISessionFilesCleanupSignal>();
        _cache.BeforeWrite = (_, _, ttl) =>
        {
            if (ttl == DeletedSessionMarker.Ttl)
            {
                throw new TimeoutException();
            }
        };

        var delete = () => Manager(signal: signal.Object).DeleteSessionAsync(Tenant, Session);

        (await delete.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);
        signal.Verify(s => s.SignalSessionEnded(Tenant, Session), Times.Once());
    }

    /// <summary>An upload that stores its bytes after the delete erased the session's files, while the delete archives the session.</summary>
    private void UploadWhileArchiving(InMemorySessionFileBlobGateway blobs, Action? then = null)
    {
        _dataverse.Setup(d => d.ArchiveSessionAsync(Tenant, Session, It.IsAny<CancellationToken>())).Returns(async () =>
        {
            blobs.Seed(SessionFileBlobStore.BuildBlobName(Tenant, Session, "late"), BinaryData.FromString("bytes"));
            await _cache.SetAsync(
                Tenant, SessionUploadCacheKeys.BinaryResource, SessionUploadCacheKeys.CacheId(Session, "late"), SessionUploadCacheKeys.Version, "bytes");
            then?.Invoke();
        });
    }

    // ── one store takes a document and the other does not ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ADraftThatOnlyTheWarmStoreTook_IsReturnedByTheNextRead_AndKeptByTheNextChatTurn()
    {
        WarmStoreReturnsWhatItTook();
        await SeedAsync(Tab("t1"));
        _cache.SetThrows = new TimeoutException();

        (await _sut.SaveTabsAsync(Session, Tenant, [Tab("t1"), Draft("t2")], "t2")).Should().BeTrue();
        _cache.SetThrows = null;

        DraftIn(await _sut.LoadSessionAsync(Tenant, Session)).Should().Be(DraftHtml);
        await _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);
        DraftIn(await StoredAsync()).Should().Be(DraftHtml);
        DraftIn(_warmWrites[^1]).Should().Be(DraftHtml);
        _warmWrites[^1].Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task AReadWhileTheWarmStoreStillTakesTheDraft_ReturnsTheDraft()
    {
        WarmStoreReturnsWhatItTook();
        await SeedAsync(Tab("t1"));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeWarmWrite = _ => release.Task;
        _cache.SetThrows = new TimeoutException();

        var save = _sut.SaveTabsAsync(Session, Tenant, [Draft("t2")], "t2");
        _cache.SetThrows = null;
        await _cache.RemoveAsync(Tenant, "stored-session", Session, 1);
        var read = _sut.LoadSessionAsync(Tenant, Session);
        await Task.WhenAny(read, Task.Delay(200));
        release.SetResult();

        (await save).Should().BeTrue();
        DraftIn(await read).Should().Be(DraftHtml);
    }

    [Fact]
    public async Task WhenTheOlderHotCopyCannotBeRemoved_TheSaveAndTheMarksAreReportedAsNotStored()
    {
        await SeedAsync(Tab("t1"));
        _cache.SetThrows = _cache.RemoveThrows = new TimeoutException();

        var save = () => _sut.SaveTabsAsync(Session, Tenant, [Tab("t1"), Draft("t2")], "t2");

        (await save.Should().ThrowAsync<SdapProblemException>()).Which.Should().Match<SdapProblemException>(
            problem => problem.StatusCode == 503 && problem.Code == "session.store-unavailable");
        (await _sut.RecordReturnedTabsAsync(Session, Tenant, ["t1"], [])).Should().BeFalse();
    }

    [Fact]
    public async Task AChatTurnThatOnlyTheWarmStoreTook_IsReturnedByTheNextRead()
    {
        WarmStoreReturnsWhatItTook();
        await SeedAsync(Tab("t1"));
        _cache.SetThrows = new TimeoutException();

        await _sut.PersistSessionAsync(TurnDocument("hello"));
        _cache.SetThrows = null;

        var read = await _sut.LoadSessionAsync(Tenant, Session);
        read!.Messages.Should().ContainSingle(m => m.Content == "hello");
        read.Tabs.Should().ContainSingle(t => t.Id == "t1");
    }

    [Fact]
    public async Task AChatTurn_IsNotFailedByAHotCopyThatCannotBeRemoved()
    {
        await SeedAsync(Tab("t1"));
        _cache.SetThrows = _cache.RemoveThrows = new TimeoutException();

        await _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);

        _warmWrites.Should().ContainSingle().Which.Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task WhenNeitherStoreTakesTheWrite_TheHotCopyStays()
    {
        await SeedAsync(Tab("t1"));
        _cache.SetThrows = new TimeoutException();
        _beforeWarmWrite = _ => throw new TimeoutException();

        var save = () => _sut.SaveTabsAsync(Session, Tenant, [Tab("t1"), Tab("t2")], "t2");

        await save.Should().ThrowAsync<SdapProblemException>();
        (await StoredAsync()).Tabs.Should().ContainSingle(t => t.Id == "t1");
    }

    [Fact]
    public async Task ADraftThatTheWarmStoreTakesLate_IsReturnedFromThenOn()
    {
        WarmStoreReturnsWhatItTook();
        await SeedAsync(Tab("t1"));
        var release = await SaveADraftThatTheWarmStoreTakesLateAsync();

        DraftIn(await _sut.LoadSessionAsync(Tenant, Session)).Should().BeNull("the warm store has not taken the draft yet");
        release.SetResult();

        await WaitForAsync(() => _cache.RemoveCount == 1);
        DraftIn(await _sut.LoadSessionAsync(Tenant, Session)).Should().Be(DraftHtml);
    }

    [Fact]
    public async Task AnOlderHotCopyThatCannotBeRemoved_IsRemovedWhenRedisAnswersAgain()
    {
        WarmStoreReturnsWhatItTook();
        await SeedAsync(Tab("t1"));
        await SaveADraftWhoseOlderHotCopyStaysAsync();

        var pauses = new List<double>();
        for (var i = 0; i < 10; i++)
        {
            pauses.Add((await _time.PassNextPauseAsync()).TotalSeconds);
        }

        pauses.Should().Equal(1, 2, 4, 8, 16, 32, 64, 128, 256, 300);
        DraftIn(await StoredAsync()).Should().BeNull();

        _cache.SetThrows = _cache.RemoveThrows = null;
        await _time.PassNextPauseAsync();

        DraftIn(await _sut.LoadSessionAsync(Tenant, Session)).Should().Be(DraftHtml);
    }

    [Fact]
    public async Task TheRemovalOfAnOlderHotCopy_StopsWhenRedisTakesANewerDocument()
    {
        // The warm store does not take the newer document, so the hot copy is the only one that holds it.
        await SeedAsync(Tab("t1"));
        await SaveADraftWhoseOlderHotCopyStaysAsync();
        _beforeWarmWrite = _ => throw new TimeoutException();
        _cache.SetThrows = _cache.RemoveThrows = null;
        await _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);
        var removals = _cache.RemoveCount;

        await _time.PassNextPauseAsync();

        _cache.RemoveCount.Should().Be(removals);
        (await StoredAsync()).Messages.Should().ContainSingle(m => m.Content == "hello");
        _time.PausesLeft.Should().Be(0);
    }

    [Fact]
    public async Task HoweverManySavesRedisRefuses_OneRemovalPerSessionGoesOn()
    {
        await SeedAsync(Tab("t1"));
        for (var i = 0; i < 3; i++)
        {
            await SaveADraftWhoseOlderHotCopyStaysAsync();
        }

        var removals = _cache.RemoveCount;
        await _time.PassNextPauseAsync();

        _cache.RemoveCount.Should().Be(removals + 1);
    }

    [Fact]
    public async Task ALateWarmWrite_EndsTheRemovalsOfTheSessionsEarlierDocuments()
    {
        await SeedAsync(Tab("t1"));
        await SaveADraftWhoseOlderHotCopyStaysAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeWarmWrite = _ => release.Task;
        var save = () => Task.Run(() => _sut.SaveTabsAsync(Session, Tenant, [Draft("t2")], "t2"));
        var late = save();
        await WaitForAsync(() => _time.PausesLeft == 2);
        (await _time.PassNextPauseAsync()).Should().Be(TimeSpan.FromSeconds(1));
        (await _time.PassNextPauseAsync()).Should().Be(TimeSpan.FromSeconds(10));
        await ((Func<Task>)(() => late)).Should().ThrowAsync<SdapProblemException>();
        await WaitForAsync(() => _time.PausesLeft == 1);

        release.SetResult();
        await WaitForAsync(() => _time.PausesLeft == 2);
        var removals = _cache.RemoveCount;
        await Task.Run(() => _time.Advance(TimeSpan.FromSeconds(2)));

        _cache.RemoveCount.Should().Be(removals + 1);
    }

    [Fact]
    public async Task AWriteThatNeitherStoreTook_LeavesTheRemovalOfTheOlderHotCopy()
    {
        WarmStoreReturnsWhatItTook();
        await SeedAsync(Tab("t1"));
        await SaveADraftWhoseOlderHotCopyStaysAsync();
        _beforeWarmWrite = _ => throw new TimeoutException();
        await _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);
        _cache.SetThrows = _cache.RemoveThrows = null;

        await _time.PassNextPauseAsync();

        DraftIn(await _sut.LoadSessionAsync(Tenant, Session)).Should().Be(DraftHtml);
    }

    [Fact]
    public async Task TheRemovalOfAnOlderHotCopy_IsTriedForOneLifetimeOfTheCopy()
    {
        await SeedAsync(Tab("t1"));
        await SaveADraftWhoseOlderHotCopyStaysAsync();

        var passed = TimeSpan.Zero;
        while (passed < SessionPersistenceService.RedisTtl)
        {
            passed += await _time.PassNextPauseAsync();
        }

        _time.PausesLeft.Should().Be(0);
    }

    [Fact]
    public async Task AnUploadManifest_IsReportedAsStored_OnlyWhenTheNextReadReturnsIt()
    {
        await SeedAsync();
        _cache.SetThrows = _cache.RemoveThrows = new TimeoutException();
        var files = new[] { new ChatSessionFile("f1", "a.pdf", "application/pdf", 1, "d1", DateTimeOffset.UnixEpoch) };

        (await _sut.UpdateUploadedFilesAsync(Session, Tenant, files)).Should().BeFalse();
        (await StoredAsync()).UploadedFiles.Should().BeEmpty();

        _cache.SetThrows = _cache.RemoveThrows = null;
        (await _sut.UpdateUploadedFilesAsync(Session, Tenant, files)).Should().BeTrue();
    }

    [Fact]
    public async Task ALateWarmWrite_LeavesANewerHotCopy()
    {
        // The warm store does not take the newer document, so the hot copy is the only one that holds it.
        await SeedAsync(Tab("t1"));
        var release = await SaveADraftThatTheWarmStoreTakesLateAsync();
        var newerWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateWrite = _beforeWarmWrite;
        _beforeWarmWrite = session =>
        {
            if (session.Messages.Count == 0)
            {
                return lateWrite(session);
            }

            newerWrite.TrySetResult();
            throw new TimeoutException();
        };

        await _sut.PersistSessionAsync(TurnDocument("hello"));
        release.SetResult();
        await newerWrite.Task;
        await _sut.LoadSessionAsync(Tenant, Session);
        await Task.Delay(200);

        _cache.RemoveCount.Should().Be(0);
        (await StoredAsync()).Messages.Should().ContainSingle(m => m.Content == "hello");
    }

    [Fact]
    public async Task ALateWarmWriteThatFails_LeavesTheHotCopy()
    {
        await SeedAsync(Tab("t1"));
        var release = await SaveADraftThatTheWarmStoreTakesLateAsync();

        release.SetException(new TimeoutException());
        await Task.Delay(200);

        _cache.RemoveCount.Should().Be(0);
        (await StoredAsync()).Tabs.Should().ContainSingle(t => t.Id == "t1");
    }

    [Fact]
    public async Task ADraftThatOnlyTheHotStoreTook_IsReturned_AndTheNextTurnBringsItToTheWarmStore()
    {
        await SeedAsync();
        _beforeWarmWrite = _ => throw new TimeoutException();
        (await _sut.SaveTabsAsync(Session, Tenant, [Draft("t2")], "t2")).Should().BeTrue();
        _beforeWarmWrite = _ => Task.CompletedTask;

        DraftIn(await _sut.LoadSessionAsync(Tenant, Session)).Should().Be(DraftHtml);
        await _sut.PersistSessionAsync(TurnDocument("hello"), awaitCosmosWrite: true);

        DraftIn(_warmWrites.Should().ContainSingle().Subject).Should().Be(DraftHtml);
    }

    [Fact]
    public async Task TheOpenTabsBlock_GetsTheGeneralTitleAndNoOtherMembersOfATab()
    {
        await SeedAsync(new StoredWorkspaceTab(
            "t1", "document-viewer", JsonSerializer.SerializeToElement(new { kind = "DocumentViewer", documentName = "Acme lease.docx" }), "Acme lease.docx"));

        var tabs = ChatEndpoints.MapStoredTabsToWorkspaceTabs((await StoredAsync()).Tabs, Session, Tenant);
        var block = new AgentFactory().BuildWorkspaceStateBlock(tabs, Session);

        block.Should().Contain("Document Viewer").And.NotContain("Acme");
        tabs.Single().WidgetData.Should().BeNull();
    }

    /// <summary>
    /// A tab save that Redis refuses and that the warm store has not taken when the wait ends. Returns what lets the warm store go on.
    /// </summary>
    private async Task<TaskCompletionSource> SaveADraftThatTheWarmStoreTakesLateAsync()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeWarmWrite = _ => release.Task;
        _cache.SetThrows = new TimeoutException();
        var save = _sut.SaveTabsAsync(Session, Tenant, [Tab("t1"), Draft("t2")], "t2");
        await _time.PassNextPauseAsync();
        (await ((Func<Task>)(() => save)).Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);
        _cache.SetThrows = null;
        return release;
    }

    /// <summary>
    /// A tab save that only the warm store takes, while Redis answers reads and refuses writes and removals. It runs outside the
    /// test's synchronization context, so what follows a pause has run when <see cref="StepTime.PassNextPauseAsync"/> returns.
    /// </summary>
    private async Task SaveADraftWhoseOlderHotCopyStaysAsync()
    {
        _cache.SetThrows = _cache.RemoveThrows = new TimeoutException();
        var save = () => Task.Run(() => _sut.SaveTabsAsync(Session, Tenant, [Tab("t1"), Draft("t2")], "t2"));
        (await save.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);
    }

    private readonly Mock<IChatDataverseRepository> _dataverse = new();

    private ChatSessionManager Manager(
        ISessionPersistenceService? store = null, InMemorySessionFileBlobGateway? files = null, ISessionFilesCleanupSignal? signal = null) =>
        new(_cache, _dataverse.Object, NullLogger<ChatSessionManager>.Instance, store ?? _sut, signal,
            files is null ? null : new SessionFileBlobStore(files, NullLogger<SessionFileBlobStore>.Instance));

    private Task MarkAsync(string sessionId) =>
        DeletedSessionMarker.SetAsync(_cache, Tenant, sessionId, DeletedSessionMarker.Ttl);

    private static async Task<bool> NotReportedAsync(Task write)
    {
        await write;
        return false;
    }

    /// <summary>Neither Redis key holds the session, and the warm store took nothing since the writes were last cleared.</summary>
    private async Task ShouldBeGoneAsync(string sessionId)
    {
        (await _cache.GetAsync<ChatSession>(Tenant, "session", sessionId, 1)).Should().BeNull();
        (await _cache.GetAsync<StoredSession>(Tenant, "stored-session", sessionId, 1)).Should().BeNull();
        _warmWrites.Should().BeEmpty();
    }

    private void WarmDeleteAnswers(Action answer) => _container.Setup(c => c.DeleteItemAsync<StoredSession>(
            It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
        .Returns(() =>
        {
            answer();
            return Task.FromResult(Mock.Of<ItemResponse<StoredSession>>());
        });

    /// <summary>A session that is there when it is read and deleted when it is written.</summary>
    private sealed class DeletedMeanwhile(TrackingTenantCache cache, IChatDataverseRepository dataverse)
        : ChatSessionManager(cache, dataverse, NullLogger<ChatSessionManager>.Instance)
    {
        public override async Task<ChatSession?> GetSessionAsync(string tenantId, string sessionId, CancellationToken ct = default)
        {
            await DeletedSessionMarker.SetAsync(cache, tenantId, sessionId, DeletedSessionMarker.Ttl);
            return new ChatSession(sessionId, tenantId, "drive-item", null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, []);
        }
    }

    private static ChatMessage Message(string content) =>
        new("m1", Session, ChatMessageRole.User, content, 0, DateTimeOffset.UnixEpoch, 1);

    private void VerifyWarmDeletes(Times times) => _container.Verify(c => c.DeleteItemAsync<StoredSession>(
        Session, new PartitionKey(Tenant), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()), times);

    private async Task<ItemResponse<StoredSession>> WarmWriteAsync(StoredSession session)
    {
        await _beforeWarmWrite(session);
        lock (_warmWrites)
        {
            _warmWrites.Add(session);
        }

        return Mock.Of<ItemResponse<StoredSession>>();
    }

    private const string DraftHtml = "<p>We accept.</p>";

    private static StoredWorkspaceTab Draft(string id) =>
        new(id, "compose", JsonSerializer.SerializeToElement(new { compose = new { draft = new { html = DraftHtml } } }), "Compose");

    private static string? DraftIn(StoredSession? session) =>
        session!.Tabs.Select(SessionTabContentRules.DraftHtmlOf).SingleOrDefault(html => html is not null);

    /// <summary>The warm store answers a read with the last document it took.</summary>
    private void WarmStoreReturnsWhatItTook() => _container.Setup(c => c.ReadItemAsync<StoredSession>(
            It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
        .Returns(() =>
        {
            var response = new Mock<ItemResponse<StoredSession>>();
            response.SetupGet(r => r.Resource).Returns(_warmWrites.Count == 0 ? Document(Tab("t1")) : _warmWrites[^1]);
            return Task.FromResult(response.Object);
        });

    private void WarmStoreAnswers(Exception answer) => _container.Setup(c => c.ReadItemAsync<StoredSession>(
            It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
        .ThrowsAsync(answer);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        condition().Should().BeTrue();
    }

    private async Task SeedAsync(params StoredWorkspaceTab[] tabs)
    {
        await _cache.SetAsync(Tenant, "stored-session", Session, 1, Document(tabs));
        _cache.SetCount = 0;
    }

    private async Task<StoredSession> StoredAsync() => (await _cache.GetAsync<StoredSession>(Tenant, "stored-session", Session, 1))!;

    private static StoredSession Document(params StoredWorkspaceTab[] tabs) =>
        new() { Id = Session, SessionId = Session, TenantId = Tenant, Tabs = [.. tabs] };

    private static StoredSession TurnDocument(string message)
    {
        var document = Document();
        document.Messages.Add(new SessionMessage { MessageId = "m1", Role = "user", Content = message, Timestamp = DateTimeOffset.UtcNow });
        return document;
    }

    private static StoredWorkspaceTab Tab(string id) => new(id, "matters-list", null, "Matters");

    /// <summary>A clock that moves only when the test lets a pause of the code under test pass.</summary>
    private sealed class StepTime : FakeTimeProvider
    {
        private readonly Channel<TimeSpan> _pauses = Channel.CreateUnbounded<TimeSpan>();

        public int PausesLeft => _pauses.Reader.Count;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _pauses.Writer.TryWrite(dueTime);
            return timer;
        }

        /// <summary>Lets the next pause pass, once there is one, and returns how long it was.</summary>
        public async Task<TimeSpan> PassNextPauseAsync()
        {
            var pause = await _pauses.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Run(() => Advance(pause));
            return pause;
        }
    }

    private sealed class AgentFactory() : SprkChatAgentFactory(NullLogger<SprkChatAgentFactory>.Instance);
}
