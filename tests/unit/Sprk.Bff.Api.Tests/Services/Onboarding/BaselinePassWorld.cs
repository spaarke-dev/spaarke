using System.Security.Cryptography;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Communication;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>
/// A batch in Baselining with its run, a queue and the nightly job, all in memory, and the real handlers, stores, stored files and scheduler host
/// over them (spaarke-data-onboarding-r1 task 045). Only the call of the Signal baseline is a stand-in: a test says what each call answers. It
/// holds the lease of the nightly job while it runs, as the real one does.
/// </summary>
internal sealed class BaselinePassWorld
{
    public static readonly Guid Batch = StageStartWorld.Batch;
    public static readonly Guid Person = Guid.Parse("04500000-0000-4000-8000-0000000000a1");
    public static readonly DateTime Noon = StageStartWorld.Now;

    /// <summary>A value of a record, which no message, log line or progress may hold.</summary>
    public const string RecordValue = "Marlowe v. Example";

    public static readonly ImportTriggerPolicy Policy = ImportTriggerPolicy.Parse(
        """{"schemaVersion":1,"default":"baseline","columns":{"sprk_event":{"statuscode":"status"}},"tables":{"sprk_event":{"liveWhen":[{"name":"open","when":[{"statusIn":["1"]}]}]}}}""");

    public BaselinePassWorld(DateTime? now = null)
    {
        Clock = new FakeTimeProvider(new DateTimeOffset(now ?? Noon));
        Run = Data.AddRun(ImportBatchStageRuns.BaselineStage, 1, ImportBatchStageRuns.StatusQueued);
        Data.Change(StageStartWorld.Runs, Run, ("sprk_createdbyperson", new EntityReference("systemuser", Person) { Name = RecordValue }));
        Data.Add(new Entity("systemuser", Person)
        {
            ["isdisabled"] = false,
            ["accessmode"] = new OptionSetValue(0),
            ["fullname"] = RecordValue,
        });
        Data.Change(StageStartWorld.Batches, Batch,
            ("sprk_name", RecordValue), ("sprk_triggerpolicy", Policy.ToCanonicalJson()), ("sprk_triggerpolicyhash", Policy.Hash),
            ("sprk_releasedby", new EntityReference("systemuser", Person) { Name = RecordValue }));

        Nightly = new NightlyJob(this);
        Jobs.AddOrReplaceJob(new BackgroundJobDefinition(SignalReevaluationJob.JobIdConstant, "Nightly", "Nightly", Enabled: true, "30 2 * * *", ConfigJson: null));
        var registry = new ScheduledJobRegistry();
        registry.Register(Nightly);
        Host = new ScheduledJobHost(registry, Jobs, new ScheduledJobHostOptions(), NullLogger<ScheduledJobHost>.Instance, Clock, Lease);

        var queue = new Mock<JobSubmissionService>(
            MockBehavior.Strict, Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions
            {
                QueueName = "jobs",
                CommunicationQueueName = "communication",
                ConnectionString = "Endpoint=sb://example.invalid/;SharedAccessKeyName=k;SharedAccessKey=v",
            }), NullLogger<JobSubmissionService>.Instance, new Mock<ServiceBusClient>().Object);
        queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken ct) => SendAsync(job, null, ct));
        queue.Setup(q => q.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, DateTimeOffset at, CancellationToken ct) => SendAsync(job, at.UtcDateTime, ct));

        Runs = new ImportBatchStageRuns(Data.Entities, Clock, NullLogger<ImportBatchStageRuns>.Instance);
        CatchUp = new OnboardingBaselineCatchUp(Jobs, Host, queue.Object, Runs, Clock, CatchUpLog);
        Handler = new OnboardingBaselinePassJobHandler(
            Runs, new ImportBatchStore(Data.Entities, Clock, NullLogger<ImportBatchStore>.Instance), BaselineAsync, CatchUp, Files.Service,
            Data.Entities, queue.Object, Microsoft.Extensions.Options.Options.Create(Options), Clock, PassLog);
    }

    public StageStartWorld Data { get; } = new(ImportBatchStatus.Baselining);
    public Guid Run { get; }
    public FakeTimeProvider Clock { get; }
    public OnboardingAdminOptions Options { get; } = new() { BaselineCap = 250 };
    public StoredFileRig Files { get; } = new();
    public InMemoryBackgroundJobStore Jobs { get; } = new();
    public FakeLease Lease { get; } = new();
    public ScheduledJobHost Host { get; }
    public NightlyJob Nightly { get; }
    public ImportBatchStageRuns Runs { get; }
    public OnboardingBaselineCatchUp CatchUp { get; }
    public OnboardingBaselinePassJobHandler Handler { get; }
    public CapturingLogger<OnboardingBaselinePassJobHandler> PassLog { get; } = new();
    public CapturingLogger<OnboardingBaselineCatchUp> CatchUpLog { get; } = new();

    public DateTime Now => Clock.GetUtcNow().UtcDateTime;

    // ── The queue ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What waits in the queue, and when it is delivered; null: at once.</summary>
    public List<(JobContract Job, DateTime? At)> Queue { get; } = [];

    /// <summary>Every message that was sent.</summary>
    public List<(JobContract Job, DateTime? At)> Sent { get; } = [];

    /// <summary>Runs before a message is sent; it can throw.</summary>
    public Action<JobContract>? BeforeSend { get; set; }

    private Task SendAsync(JobContract job, DateTime? at, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        BeforeSend?.Invoke(job);
        Queue.Add((job, at));
        Sent.Add((job, at));
        return Task.CompletedTask;
    }

    public IEnumerable<(OnboardingBaselinePage Page, DateTime? At)> PagesSent =>
        Sent.Where(s => s.Job.JobType == OnboardingBaselinePassJobHandler.JobTypeName).Select(s => (PageOf(s.Job), s.At));

    public static OnboardingBaselinePage PageOf(JobContract job) => System.Text.Json.JsonSerializer.Deserialize<OnboardingBaselinePage>(job.Payload!)!;

    public OnboardingBaselinePage First => new(Run, Batch, Policy.Hash);

    /// <summary>Delivers one page to the handler, without the queue.</summary>
    public Task<JobOutcome> DeliverAsync(OnboardingBaselinePage page, int delivery = 1, CancellationToken ct = default)
    {
        var job = OnboardingBaselinePassJobHandler.JobFor(page);
        job.DeliveryCount = delivery;
        return Handler.ProcessAsync(job, ct);
    }

    /// <summary>Delivers the next message of the queue at its time.</summary>
    public Task<JobOutcome> DeliverNextAsync()
    {
        var next = Queue.MinBy(message => message.At ?? DateTime.MinValue);
        Queue.Remove(next);
        if (next.At is { } time && time > Now) Clock.SetUtcNow(new DateTimeOffset(time));
        return DeliverAsync(next.Job);
    }

    private JobContract? _delivered;

    private Task<JobOutcome> DeliverAsync(JobContract job, int delivery = 1)
    {
        job.DeliveryCount = delivery;
        if (job.JobType != OnboardingBaselinePassJobHandler.JobTypeName) return CatchUp.ProcessAsync(job, default);
        _delivered = job;
        return Handler.ProcessAsync(job, default);
    }

    /// <summary>The evaluations that <see cref="Long"/> gave, and the most messages that waited at once.</summary>
    public (int Evaluations, int MostWaiting) Seen { get; private set; }

    /// <summary>A call that takes this long. Its message is delivered once more when its lock has run out, and what comes due in the queue is
    /// delivered too.</summary>
    public Func<SignalBaselineResult> Long(int minutes, Func<SignalBaselineResult> answer) => () =>
    {
        var (mine, began, isAgain) = (_delivered!, Now, false);
        Seen = Seen with { Evaluations = Seen.Evaluations + 1 };
        while (Now < began.AddMinutes(minutes))
        {
            Clock.Advance(TimeSpan.FromMinutes(1));
            if (!isAgain && Now >= began + LockTime)
            {
                isAgain = true;
                DeliverAsync(mine, delivery: 2).GetAwaiter().GetResult().Status.Should().Be(JobStatus.Completed);
            }

            while (Queue.Any(message => (message.At ?? DateTime.MinValue) <= Now)) DeliverNextAsync().GetAwaiter().GetResult();
            Seen = Seen with { MostWaiting = Math.Max(Seen.MostWaiting, Queue.Count) };
        }

        return answer();
    };

    private static readonly TimeSpan LockTime = TimeSpan.FromMinutes(15);

    /// <summary>The whole pass, from its first message until the queue is empty.</summary>
    public async Task RunPassAsync()
    {
        (await DeliverAsync(OnboardingBaselinePassJobHandler.JobFor(First))).Status.Should().Be(JobStatus.Completed);
        await DrainAsync();
    }

    public async Task DrainAsync()
    {
        for (var i = 0; Queue.Count > 0; i++)
        {
            i.Should().BeLessThan(400, "a pass ends");
            await Lease.ShouldBeReleasedAsync(); // the nightly run is beside its caller, in real time
            (await DeliverNextAsync()).Status.Should().Be(JobStatus.Completed);
        }
    }

    // ── The calls of the baseline ─────────────────────────────────────────────────────────────────────

    /// <summary>What was asked of the baseline.</summary>
    public List<(string? Cursor, int Cap, string PolicyHash)> Calls { get; } = [];

    /// <summary>The answers, in order; the last one is given again.</summary>
    public List<Func<SignalBaselineResult>> Answers { get; } = [];

    public BaselinePassWorld Answer(params Func<SignalBaselineResult>[] answers)
    {
        Answers.AddRange(answers);
        return this;
    }

    /// <summary>A call from the first policy on that went through, for the batch as it is now.</summary>
    public SignalBaselineResult Counted(int n, int m = 0) => new(SignalBaselineOutcome.Completed)
    {
        StandsBaselined = n,
        WillRaise = m,
        BatchVersion = Data.BatchRow.RowVersion,
        StartedOn = Now,
    };

    public static SignalBaselineResult More(string cursor, int written = 250) => new(SignalBaselineOutcome.More) { Cursor = cursor, Baselined = written };

    /// <summary>A call that went on from a cursor and came to the end: it counts nothing.</summary>
    public static SignalBaselineResult Through(int written = 10) => new(SignalBaselineOutcome.Completed) { Cursor = "POL-1", Baselined = written };

    /// <summary>What happens between the note of the next call and its question for the lease; once.</summary>
    public Func<Task>? BeforeLease { get; set; }

    private async Task<SignalBaselineResult> BaselineAsync(ImportTriggerPolicy policy, string hash, Guid batch, string? cursor, int cap, CancellationToken ct)
    {
        batch.Should().Be(Batch);
        policy.Hash.Should().Be(Policy.Hash);
        ct.ThrowIfCancellationRequested();
        if (BeforeLease is { } before)
        {
            BeforeLease = null;
            await before();
        }

        ScheduledJobLeaseGrant grant;
        try
        {
            grant = await Lease.TryAcquireAsync(SignalReevaluationJob.JobIdConstant, occurrenceUtc: null, TimeSpan.FromMinutes(5), ct);
        }
        catch (ScheduledJobLeaseUnavailableException)
        {
            return new SignalBaselineResult(SignalBaselineOutcome.Failed, SignalBaseline.LeaseUnavailable) { Cursor = cursor };
        }

        if (grant.Token is not { } token) return new SignalBaselineResult(SignalBaselineOutcome.Busy) { Cursor = cursor };
        try
        {
            Calls.Add((cursor, cap, hash));
            return Answers[Math.Min(Calls.Count, Answers.Count) - 1]();
        }
        finally
        {
            await Lease.ReleaseAsync(SignalReevaluationJob.JobIdConstant, token, default);
        }
    }

    // ── What is stored ────────────────────────────────────────────────────────────────────────────────

    /// <summary>The run's status and failure code.</summary>
    public (int Status, string? Code) Ended => Data.Run(Run);

    public async Task<ImportBatchBaselineProgress> ProgressAsync() => (await Runs.ReadBaselineAsync(Run, Batch, default))!.Progress;

    public (int? N, int? M, DateTime? On) Counts => (
        Data.BatchRow.GetAttributeValue<int?>("sprk_baselinedcount"), Data.BatchRow.GetAttributeValue<int?>("sprk_willraisecount"),
        Data.BatchRow.GetAttributeValue<DateTime?>("sprk_baselinepasscompletedon"));

    public int BatchWrites => Data.Steps.Count(step => step == "update sprk_importbatch");

    public IReadOnlyList<Entity> FileRows => [.. Files.Dataverse.Rows.Values];

    public (System.Text.Json.JsonElement Content, string Sha256) FileOf(Guid id)
    {
        var name = Files.Gateway.Names.Single(n => n.Name.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase)
            || n.Name.Contains(id.ToString("N"), StringComparison.OrdinalIgnoreCase));
        var bytes = Files.Gateway.Get(name.Container, name.Name)!.Content;
        return (System.Text.Json.JsonDocument.Parse(bytes).RootElement, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    /// <summary>The scheduled job in place of the nightly Signal evaluation.</summary>
    internal sealed class NightlyJob(BaselinePassWorld world) : IScheduledJob
    {
        private readonly SemaphoreSlim _ran = new(0);

        public int Runs { get; private set; }
        public bool Succeeds { get; set; } = true;
        public string JobId => SignalReevaluationJob.JobIdConstant;
        public string DisplayName => "Nightly";
        public string Description => "Nightly";

        /// <summary>The host runs the job beside its caller: waits until it began.</summary>
        public async Task ShouldRunAsync() => (await _ran.WaitAsync(TimeSpan.FromSeconds(30))).Should().BeTrue("the nightly run is started");

        public Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
        {
            Runs++;
            _ran.Release();
            return Task.FromResult(new JobRunResult(Succeeds, Succeeds ? null : "failed", world.Calls.Count, TimeSpan.Zero));
        }
    }

    /// <summary>The lease of the nightly job: free, held by another, or not to be reached.</summary>
    internal sealed class FakeLease : IScheduledJobLease
    {
        private volatile string? _holder;

        /// <summary>Whether somebody else has it, whoever asks.</summary>
        public bool IsHeld { get; set; }
        public bool IsUnavailable { get; set; }
        public bool IsDistributed => true;

        /// <summary>Waits until the one that was granted the lease gave it back.</summary>
        public async Task ShouldBeReleasedAsync()
        {
            for (var i = 0; _holder is not null; i++)
            {
                i.Should().BeLessThan(3000, "the lease is released");
                await Task.Delay(10);
            }
        }

        public Task<ScheduledJobLeaseGrant> TryAcquireAsync(string jobId, DateTimeOffset? occurrenceUtc, TimeSpan duration, CancellationToken cancellationToken) =>
            IsUnavailable ? throw new ScheduledJobLeaseUnavailableException("not reached")
            : Task.FromResult(IsHeld || _holder is not null ? ScheduledJobLeaseGrant.Held : ScheduledJobLeaseGrant.Granted(_holder = Guid.NewGuid().ToString("N")));

        public Task<bool> RenewAsync(string jobId, string token, TimeSpan duration, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task ReleaseAsync(string jobId, string token, CancellationToken cancellationToken)
        {
            if (_holder == token) _holder = null;
            return Task.CompletedTask;
        }
    }
}
