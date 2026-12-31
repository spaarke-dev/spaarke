// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `regression`
//   - Issue:    #4300. A refused job is retried after a minute, and a minute is also the age at which a job may take over its own lock: the
//               second delivery of a job took the lock of the first copy while that one still worked, and both ran at once.
//               #5037: the same for a sent message's post-send job (CommunicationPostSend).
//   - Doubles:  the Redis connection (LockRedis), the clock, and each handler's own work (the AI call, the indexing, the invoice's evaluation or re-run). The handlers,
//               IdempotencyService and RedisProcessingLockStore run unchanged. No Mock<HttpMessageHandler>, no DI assertion.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Jobs.Insights;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Services.Records.Jobs;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Shared.Records;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using SubmissionTests = Sprk.Bff.Api.Tests.Services.Jobs.Handlers.InvoiceSubmissionProcessingJobHandlerTests;

namespace Sprk.Bff.Api.Tests.Regression;

public class Issue4300_JobLockHeartbeatTests
{
    private const string Event = "job-key";
    private static readonly TimeSpan Beat = ProcessingLockHeartbeat.JobRenewInterval;
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    public static TheoryData<string> Handlers => new() { "RagIndexing", "InsightsIngest", "DocumentAnalysis", "RecordPrefill", "InvoiceSubmission", "InvoiceRerun", "CommunicationPostSend" };

    // ── The handlers ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Handlers))]
    public async Task ASecondDeliveryAfterTwoMinutes_IsRefused_WhileTheFirstStillWorks(string handler)
    {
        var rig = await Rig.CreateAsync(handler);
        var first = Task.Run(() => rig.NewHandler().ProcessAsync(rig.Job, CancellationToken.None));
        await rig.WorkStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        for (var worked = TimeSpan.Zero; worked < TimeSpan.FromMinutes(2); worked += Beat)
        {
            await rig.Time.NextBeatArmedAsync();
            rig.Time.Advance(Beat);
        }

        await rig.Time.NextBeatArmedAsync(); // the last renewal has landed

        var second = await rig.NewHandler().ProcessAsync(rig.Job, CancellationToken.None);

        second.Status.Should().Be(JobStatus.Failed, "refused, so it is retried");
        rig.TimesWorked.Should().Be(1, "the first copy still works");

        rig.LetTheFirstFinish.SetResult();
        (await first.WaitAsync(TimeSpan.FromSeconds(30))).Status.Should().Be(JobStatus.Completed);
        rig.Redis.LockOf(rig.Key).Should().BeNull();
        rig.Redis.Commands[^1].Should().Be(LockRedis.Remove, "no renewal comes after the release");
        rig.Time.BeatsArmed.Should().Be(0, "nothing is left that could renew the lock");

        (await rig.NewHandler().ProcessAsync(rig.Job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed, "the retry finds the work done");
        rig.TimesWorked.Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(Handlers))]
    public async Task ADeadAttemptsLock_IsTakenOverByTheRedelivery_AfterTheTakeoverAge(string handler)
    {
        var rig = await Rig.CreateAsync(handler);
        rig.LetTheFirstFinish.SetResult();
        // The dead attempt: it took the lock, and neither renewed nor released it.
        (await rig.Redis.NewInstance().TryAcquireProcessingLockAsync(rig.Key, rig.Job.JobId.ToString("N"), Ten)).Should().BeTrue();

        rig.Time.Advance(IdempotencyService.OwnerTakeoverAge - TimeSpan.FromSeconds(1));
        (await rig.NewHandler().ProcessAsync(rig.Job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        rig.TimesWorked.Should().Be(0);

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        (await rig.NewHandler().ProcessAsync(rig.Job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        rig.TimesWorked.Should().Be(1);
        rig.Redis.LockOf(rig.Key).Should().BeNull();
    }

    [Fact]
    public async Task ASubmissionsFailure_IsRecordedWhileTheLockIsStillRenewed()
    {
        var time = new BeatTime();
        var redis = new LockRedis(time);
        var submission = new SubmissionTests.Rig().HappyPath();
        submission.Processor.Script = (_, _) => throw new TimeoutException();
        var renewingDuringTheWrite = -1;
        submission.BeforeWrite = () => renewingDuringTheWrite = time.BeatsArmed;

        await submission.Build(redis.NewInstance(), time).ProcessAsync(SubmissionTests.FinalJob(), CancellationToken.None);

        submission.StatusWrites.Last().Status.Should().Be((int)InvoiceSubmissionStatus.Failed);
        renewingDuringTheWrite.Should().Be(1, "the write runs under the lock, so the lock is kept young until it is done");
        time.BeatsArmed.Should().Be(0);
        redis.Commands[^1].Should().Be(LockRedis.Remove);
    }

    [Fact]
    public async Task APostSendRunThatOutlivesItsStoppingHost_KeepsItsLock_UntilItIsDone()
    {
        var rig = await Rig.CreateAsync("CommunicationPostSend");
        using var host = new CancellationTokenSource();
        var first = Task.Run(() => rig.NewHandler().ProcessAsync(rig.Job, host.Token));
        await rig.WorkStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await host.CancelAsync(); // the step already running goes on (#4652)
        for (var worked = TimeSpan.Zero; worked < TimeSpan.FromMinutes(2); worked += Beat)
        {
            await rig.Time.NextBeatArmedAsync();
            rig.Time.Advance(Beat);
        }

        await rig.Time.NextBeatArmedAsync();

        (await rig.NewHandler().ProcessAsync(rig.Job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        rig.TimesWorked.Should().Be(1);

        rig.LetTheFirstFinish.SetResult();
        (await first.WaitAsync(TimeSpan.FromSeconds(30))).Status.Should().Be(JobStatus.Completed);
        rig.Redis.LockOf(rig.Key).Should().BeNull();
        rig.Time.BeatsArmed.Should().Be(0);
    }

    // ── The heartbeat ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARenewalThatFails_IsTriedAgainAtTheNextBeat_BeforeTheLockCanBeTakenOver()
    {
        var time = new BeatTime();
        var redis = new LockRedis(time);
        var locks = redis.NewInstance();
        (await locks.TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeTrue();
        await using var heartbeat = ProcessingLockHeartbeat.StartForJob(locks, Event, "job", Ten, time, NullLogger.Instance, CancellationToken.None);

        redis.Down = true;
        await time.NextBeatArmedAsync();
        time.Advance(Beat);
        await time.NextBeatArmedAsync();
        redis.Down = false;
        redis.TimeLeftOf(Event).Should().Be(Ten - Beat, "the renewal failed");

        time.Advance(Beat);
        await time.NextBeatArmedAsync();

        redis.TimeLeftOf(Event).Should().Be(Ten);
        time.Advance(Beat); // a minute after the take
        (await redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeFalse();
    }

    [Fact]
    public async Task ARenewalThatThrows_NeverReachesTheHandler_AndTheBeatsGoOn()
    {
        var time = new BeatTime();
        var renewals = 0;
        var locks = new Mock<IIdempotencyService>();
        locks.Setup(l => l.RenewProcessingLockAsync(Event, "job", Ten, It.IsAny<CancellationToken>()))
            .Callback(() => renewals++)
            .ThrowsAsync(new OperationCanceledException("the store's own"));
        var heartbeat = ProcessingLockHeartbeat.StartForJob(locks.Object, Event, "job", Ten, time, NullLogger.Instance, CancellationToken.None);

        for (var beat = 0; beat < 2; beat++)
        {
            await time.NextBeatArmedAsync();
            time.Advance(Beat);
        }

        await time.NextBeatArmedAsync();
        await heartbeat.DisposeAsync();
        await heartbeat.DisposeAsync(); // a second time is harmless

        renewals.Should().Be(2);
    }

    [Fact]
    public async Task ARenewalInFlight_IsWaitedFor_SoItCannotLandAfterTheRelease()
    {
        var time = new BeatTime();
        var redis = new LockRedis(time);
        var locks = redis.NewInstance();
        (await locks.TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeTrue();
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        redis.BeforeCommand = command =>
        {
            if (command != LockRedis.Replace) return Task.CompletedTask;
            inFlight.TrySetResult();
            return answer.Task;
        };
        var heartbeat = ProcessingLockHeartbeat.StartForJob(locks, Event, "job", Ten, time, NullLogger.Instance, CancellationToken.None);
        await time.NextBeatArmedAsync();
        time.Advance(Beat);
        await inFlight.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var stopped = heartbeat.DisposeAsync().AsTask();
        stopped.IsCompleted.Should().BeFalse("the renewal has not been answered yet");
        answer.SetResult();
        await stopped.WaitAsync(TimeSpan.FromSeconds(30));
        await locks.ReleaseProcessingLockAsync(Event, "job");

        redis.LockOf(Event).Should().BeNull();
        redis.Commands[^1].Should().Be(LockRedis.Remove);
    }

    [Fact]
    public async Task ACancelledJob_StopsRenewing()
    {
        var time = new BeatTime();
        var redis = new LockRedis(time);
        var locks = redis.NewInstance();
        (await locks.TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeTrue();
        using var job = new CancellationTokenSource();
        await using var heartbeat = ProcessingLockHeartbeat.StartForJob(locks, Event, "job", Ten, time, NullLogger.Instance, job.Token);
        await time.NextBeatArmedAsync();

        await job.CancelAsync();
        time.Advance(IdempotencyService.OwnerTakeoverAge);

        time.BeatsArmed.Should().Be(0);
        redis.Sent(LockRedis.Replace).Should().Be(0);
    }

    // ── Set-up ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One handler with its work replaced: the first run of the work waits for <see cref="LetTheFirstFinish"/>, a later one does not.</summary>
    private sealed class Rig
    {
        private int _timesWorked;

        public required BeatTime Time { get; init; }
        public required LockRedis Redis { get; init; }
        public Func<IJobHandler> NewHandler { get; private set; } = null!;
        public JobContract Job { get; private set; } = null!;
        public string Key { get; private set; } = Event;
        public int TimesWorked => Volatile.Read(ref _timesWorked);
        public TaskCompletionSource WorkStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource LetTheFirstFinish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static async Task<Rig> CreateAsync(string handler)
        {
            var time = new BeatTime();
            if (handler == "RecordPrefill")
            {
                var prefill = new RecordPrefillHarness(time);
                var draft = await prefill.CreateDraftAsync();
                var prefillRig = new Rig { Time = time, Redis = prefill.LockRedis };
                var fields = prefill.AiAnswer;
                prefill.AiAnswer = async ct => await prefillRig.WorkAsync(await fields(ct));
                prefillRig.NewHandler = prefill.Handler;
                prefillRig.Job = await prefill.QueuedJobAsync(draft);
                prefillRig.Key = RecordPrefillJobHandler.IdempotencyKey(draft.DraftId);
                return prefillRig;
            }

            var rig = new Rig { Time = time, Redis = new LockRedis(time) };
            var processed = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
            object payload;
            switch (handler)
            {
                case "InvoiceSubmission":
                    var submission = new SubmissionTests.Rig().HappyPath();
                    var evaluate = submission.Processor.Script!;
                    submission.Processor.Script = async (row, load) => await rig.WorkAsync(await evaluate(row, load));
                    submission.After.Run = _ =>
                    {
                        submission.Row["sprk_processingstatus"] = new OptionSetValue((int)InvoiceSubmissionStatus.Accepted); // what the after-steps write last
                        return Task.FromResult(SubmissionTests.AfterResult(SubmissionAfterStepsStatus.Completed));
                    };
                    rig.NewHandler = () => submission.Build(rig.Locks(processed), time);
                    rig.Job = SubmissionTests.Job();
                    rig.Key = InvoiceSubmissionProcessingJobHandler.LockKeyPrefix + SubmissionTests.SubmissionId.ToString("N");
                    return rig;

                case "InvoiceRerun":
                    var submissionId = Guid.NewGuid();
                    var state = "pending"; // the re-run's own stored state: a finished one is not run again
                    var totals = new Mock<IInvoiceTotalsService>();
                    totals.Setup(t => t.RecalculateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                        .ReturnsAsync(new InvoiceTotalsCalculation(0m, 0m, 0m, 0m, 0m, new Dictionary<Guid, decimal>(), null));
                    rig.NewHandler = () => new InvoiceSubmissionRerunJobHandler(
                        async (id, _, _, _) => state == InvoiceSubmissionRerun.StateDone
                            ? new InvoiceSubmissionRerunResult(InvoiceSubmissionRerunStatus.AlreadyCompleted, "done", false, id, RerunState: state)
                            : await rig.WorkAsync(new InvoiceSubmissionRerunResult(InvoiceSubmissionRerunStatus.Completed, "completed", false, id)),
                        (_, _) =>
                        {
                            state = InvoiceSubmissionRerun.StateDone;
                            return Task.FromResult(new InvoiceSubmissionRerunSignalsResult(InvoiceSubmissionRerunSignalsStatus.Done, "done"));
                        },
                        totals.Object, rig.Locks(processed),
                        Mock.Of<IOptionsMonitor<EbillingOptions>>(m => m.CurrentValue == new EbillingOptions { Enabled = true }),
                        new FinanceTelemetry(), NullLogger<InvoiceSubmissionRerunJobHandler>.Instance, time);
                    rig.Job = InvoiceSubmissionRerunJobHandler.BuildJob(submissionId, Guid.NewGuid(), "corr");
                    rig.Key = InvoiceSubmissionProcessingJobHandler.LockKeyPrefix + submissionId.ToString("N");
                    return rig;

                case "CommunicationPostSend":
                    var messageId = Guid.NewGuid();
                    var rows = new Mock<IGenericEntityService>();
                    rows.Setup(r => r.RetrieveAsync("sprk_communication", messageId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                        .ReturnsAsync(() => new Entity("sprk_communication", messageId));
                    rig.NewHandler = () => new AnnouncingHandler(() => rig.WorkAsync(true), rows.Object, rig.Locks(processed), time);
                    rig.Job = CommunicationPostSendJobHandler.CreateJob(
                        new CommunicationPostSendPayload(
                            messageId, null, Archive: false, Enrich: false, CreateThreadPrivate: false, Message: new CommunicationPostSendMessage(Announce: true)),
                        "corr");
                    rig.Key = CommunicationPostSendJobHandler.KeyFor(messageId);
                    return rig;

                case "RagIndexing":
                    var indexing = new Mock<IFileIndexingService>();
                    indexing.Setup(i => i.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
                        .Returns(() => rig.WorkAsync(FileIndexingResult.Succeeded(chunksIndexed: 1, duration: TimeSpan.FromSeconds(1))));
                    var dataverse = Mock.Of<IDataverseService>();
                    rig.NewHandler = () => new RagIndexingJobHandler(
                        indexing.Object, rig.Locks(processed), dataverse, Mock.Of<ISearchIndexNameResolver>(),
                        TestDocumentIndexParentResolver.Over(dataverse), new RagTelemetry(),
                        new global::Sprk.Bff.Api.Services.NotificationService(
                            Mock.Of<IGenericEntityService>(), NullLogger<global::Sprk.Bff.Api.Services.NotificationService>.Instance),
                        NullLogger<RagIndexingJobHandler>.Instance, TestMigrationGuard.Over(dataverse), time: time);
                    payload = new RagIndexingJobPayload { TenantId = "t", DriveId = "d", ItemId = "i", FileName = "f.pdf", Source = "Test" };
                    break;

                case "InsightsIngest":
                    var insights = new Mock<IInsightsAi>();
                    insights.Setup(i => i.RunIngestAsync(It.IsAny<InsightsIngestRequest>(), It.IsAny<CancellationToken>()))
                        .Returns(() => rig.WorkAsync(new InsightsIngestResult(1, null, false)));
                    rig.NewHandler = () => new InsightsIngestJobHandler(
                        insights.Object, rig.Locks(processed), NullLogger<InsightsIngestJobHandler>.Instance, time);
                    payload = new InsightsIngestPayload { DocumentId = "d", MatterId = "m", TenantId = "t", Source = "Test" };
                    break;

                case "DocumentAnalysis":
                    var documentId = Guid.NewGuid();
                    var analysis = new Mock<IAppOnlyAnalysisService>();
                    analysis.Setup(a => a.AnalyzeDocumentAsync(documentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                        .Returns(() => rig.WorkAsync(AppOnlyDocumentAnalysisResult.Success(documentId, new UpdateDocumentRequest())));
                    rig.NewHandler = () => new AppOnlyDocumentAnalysisJobHandler(
                        analysis.Object, rig.Locks(processed), new DocumentTelemetry(), NullLogger<AppOnlyDocumentAnalysisJobHandler>.Instance,
                        new OfficeJobStatusService(
                            Mock.Of<IProcessingJobService>(), Mock.Of<IJobStatusService>(), time, NullLogger<OfficeJobStatusService>.Instance),
                        time: time);
                    payload = new AppOnlyDocumentAnalysisPayload { DocumentId = documentId, Source = "Test" };
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(handler), handler, null);
            }

            rig.Job = new JobContract
            {
                JobId = Guid.NewGuid(),
                JobType = rig.NewHandler().JobType,
                SubjectId = "subject",
                CorrelationId = "corr",
                IdempotencyKey = Event,
                Attempt = 1,
                MaxAttempts = 3,
                Payload = JsonDocument.Parse(JsonSerializer.Serialize(payload)),
            };
            return rig;
        }

        /// <summary>Another BFF instance: its own service over the shared Redis and the shared processed markers.</summary>
        private IdempotencyService Locks(IDistributedCache processed) => Redis.NewInstance(processed);

        private async Task<T> WorkAsync<T>(T result)
        {
            if (Interlocked.Increment(ref _timesWorked) == 1)
            {
                WorkStarted.TrySetResult();
                await LetTheFirstFinish.Task;
            }

            return result;
        }
    }

    /// <summary>The post-send handler of a message that is only announced; the announcement is the work. The services it is given and does
    /// not reach are empty instances.</summary>
    private sealed class AnnouncingHandler(Func<Task> announce, IGenericEntityService rows, IIdempotencyService locks, TimeProvider time)
        : CommunicationPostSendJobHandler(
            Unused<CommunicationService>(), rows, Mock.Of<ICommunicationEnrichmentService>(), locks,
            Unused<global::Sprk.Bff.Api.Services.NotificationService>(),
            Unused<global::Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>(), Unused<IncomingAssociationResolver>(),
            NullLogger<CommunicationPostSendJobHandler>.Instance, time: time)
    {
        internal override Task EmitArrivedAsync(Guid communicationId, CancellationToken ct) => announce();

        private static T Unused<T>() => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));
    }

    /// <summary>A fake clock that tells when a heartbeat waits for its next beat, so a test never advances past a beat that is not armed yet.</summary>
    private sealed class BeatTime() : FakeTimeProvider(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero))
    {
        private readonly SemaphoreSlim _armed = new(0);
        private bool _noBeats;
        private int _beatsArmed;

        /// <summary>How many beats are waited for now.</summary>
        public int BeatsArmed => Volatile.Read(ref _beatsArmed);

        /// <summary>Waits until the next beat is armed, which is after the one before it has renewed. Without a heartbeat it gives up, once, and
        /// leaves the verdict to the test's assertions.</summary>
        public async Task NextBeatArmedAsync() => _noBeats = _noBeats || !await _armed.WaitAsync(TimeSpan.FromSeconds(30));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime != Beat)
            {
                return timer;
            }

            Interlocked.Increment(ref _beatsArmed);
            _armed.Release();
            return new BeatTimer(timer, () => Interlocked.Decrement(ref _beatsArmed));
        }

        private sealed class BeatTimer(ITimer inner, Action disposed) : ITimer
        {
            private int _disposed;

            public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(dueTime, period);

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0) disposed();
                inner.Dispose();
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
