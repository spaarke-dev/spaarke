using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.AccessControl;
using RunRecords = Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>What records the runs of an <see cref="IntakeRunRecordTestBed"/>.</summary>
public enum Recording
{
    /// <summary>The store and the handler are built without a recorder.</summary>
    NoRecorder,

    /// <summary>The recorder is there; records of intake runs are switched off.</summary>
    Off,

    On,

    /// <summary>On, and every Dataverse call made for the record throws.</summary>
    Throwing,

    /// <summary>On, and no Dataverse call made for the record ever answers, or looks at its token.</summary>
    Hanging,
}

/// <summary>
/// The arrangement of the intake run record tests (spaarke-ai-platform-consolidation-r1 task 063g): the real handler, store and approval
/// service over <see cref="IntakeApprovalTestBed"/>, with the real <see cref="DurableRunRecorder"/>, <see cref="RunRecords"/> and
/// <see cref="RunOnBehalfOfResolver"/> over the SAME in-memory Dataverse. Substituted: the per-person access evaluator, which has its own tests.
/// </summary>
internal sealed class IntakeRunRecordTestBed
{
    public static readonly Guid Person = Guid.Parse("063f0000-0000-4000-8000-0000000000b0");
    private static readonly string[] InitiatorRead = [IntakeRunStore.RunInitiatedBy];
    private static readonly string[] StartRead = [IntakeRunStore.RunStarted];

    private readonly DurableRunRecorder? _recorder;
    private readonly LimitClock _clock;
    private int _jobs;

    public IntakeRunRecordTestBed(Recording recording, Guid? initiator = null)
    {
        Recording = recording;
        Initiator = initiator;
        _clock = new LimitClock(Bed.Time, recording == Recording.Hanging);
        Bed.Dataverse.Seed(new Entity("systemuser", Person) { ["isdisabled"] = false, ["accessmode"] = new OptionSetValue(0) });
        IntakeStatusTestRig.Enable(Bed.Options);
        IntakeStatusTestRig.OptIn(Bed.Dataverse, IntakeRunTestBed.RequestId);
        Approval.SetClaimer(IntakeApprovalTestBed.Alice.ContactId);
        if (recording is Recording.NoRecorder)
        {
            return;
        }

        if (recording is Recording.Throwing or Recording.Hanging)
        {
            // The two reads of the run row that are made for the record only.
            foreach (var columns in new[] { InitiatorRead, StartRead })
            {
                Bed.Dataverse.Mock
                    .Setup(s => s.RetrieveAsync(IntakeRunStore.RunEntity, It.IsAny<Guid>(), It.Is<string[]>(c => c.SequenceEqual(columns)), It.IsAny<CancellationToken>()))
                    .Returns(() => Broken<Entity>());
            }
        }

        var seam = new Mock<IGenericEntityService>(MockBehavior.Strict);
        seam.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken ct) => Answer("create", () => Bed.Dataverse.Object.CreateAsync(row, ct)));
        seam.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) => Answer("query", () => Bed.Dataverse.Object.RetrieveMultipleAsync(query, ct)));
        seam.Setup(s => s.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken ct) => Answer("update", async () =>
            {
                await Bed.Dataverse.Object.UpdateIfRowVersionMatchesAsync(table, id, version, fields, ct);
                return true;
            }));

        var access = new Mock<NotificationRecipientAccess>(MockBehavior.Strict, null!, null!, null!, null!, null!, null!, null!, null!);
        access.Setup(a => a.CheckReadAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid user, string? table, Guid id, CancellationToken _) =>
            {
                Asked.Add((user, table!, id));
                return Task.FromResult((NotificationRecipientDecision.Allowed, "test_reason"));
            });

        var records = new RunRecords(
            seam.Object, Options.Create(new AnalysisOptions { SystemRunRecordsEnabled = recording != Recording.Off }), time: _clock);
        _recorder = new DurableRunRecorder(
            records, new RunOnBehalfOfResolver(seam.Object, access.Object), RecorderLogs.CreateLogger<DurableRunRecorder>(), _clock);
    }

    public Recording Recording { get; }

    public Guid? Initiator { get; }

    public IntakeApprovalTestBed Approval { get; } = new();

    public IntakeRunTestBed Bed => Approval.Run;

    public Guid RunId { get; private set; }

    public CapturingLoggerProvider RecorderLogs { get; } = new();

    /// <summary>Every access question the resolver asked.</summary>
    public List<(Guid User, string Table, Guid Id)> Asked { get; } = [];

    /// <summary>Every call the recorder made on its Dataverse seam.</summary>
    public List<string> RecorderCalls { get; } = [];

    /// <summary>Runs before each call the recorder makes, with its name.</summary>
    public Action<string>? BeforeRecorderCall { get; set; }

    /// <summary>What people and the queue saw, as the scenarios note it.</summary>
    public List<string> Results { get; } = [];

    public IntakeRunStore Store => new(
        Bed.Dataverse.Object, Bed.Ownership.Object, Bed.Signals.Object, Bed.Status.Notifier, _clock, Bed.Logs.CreateLogger<IntakeRunStore>(), _recorder);

    /// <summary>The run's record, or null.</summary>
    public Entity? Record() => Bed.Dataverse.All(RunRecords.RunEntity).SingleOrDefault(r => r.Id == RunId);

    public PlaybookRunState RecordState() => StateOf(Record()!);

    public static PlaybookRunState StateOf(Entity row) =>
        Enum.GetValues<PlaybookRunState>().Single(s => RunRecords.ToRunOption(s) == row.GetAttributeValue<OptionSetValue>(RunRecords.StatusColumn).Value);

    public StoredRunInput RecordInput() => RunInputContext.Read(Record()!.GetAttributeValue<string>(RunRecords.InputContextColumn));

    /// <summary>The writes of the record, in order.</summary>
    public IReadOnlyList<WriteRecord> RecordWrites() => Bed.Dataverse.Writes.Where(w => w.Entity == RunRecords.RunEntity).ToList();

    public async Task CreateRunAsync(IReadOnlyList<Guid>? content = null, IntakeRunSeed? seed = null) =>
        RunId = await Store.CreateRunAsync(
            IntakeRunTestBed.RequestId, "front-door-submit", content ?? [IntakeRunTestBed.DocumentId], IntakeRunTestBed.CorrelationId, Initiator,
            CancellationToken.None, seed);

    public IntakeRunJobHandler Handler()
    {
        var routing = new Mock<IConsumerRoutingService>();
        routing.Setup(r => r.ResolveBindingAsync(
                ConsumerTypes.IntakeHarness, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string? code, IRoutingContext? _, string? _, CancellationToken _) =>
                code == "nda" ? new Binding { BindingId = Person, ConsumerType = ConsumerTypes.IntakeHarness, ConsumerCode = "nda" } : null);
        return new IntakeRunJobHandler(
            Store,
            new IntakeHarnessRegistry([Bed.Harness], routing.Object, NullLogger<IntakeHarnessRegistry>.Instance),
            Bed.CreateClassifier(),
            [Bed.Door],
            Bed.Options,
            Bed.Signals.Object,
            _clock,
            Bed.Logs.CreateLogger<IntakeRunJobHandler>(),
            _recorder);
    }

    /// <summary>One delivery of the run's job (each its own job), its answer noted in <see cref="Results"/>.</summary>
    public async Task<JobStatus?> DeliverAsync(int deliveryCount = 1, CancellationToken ct = default)
    {
        var job = IntakeRunTestBed.Job(RunId, new Guid(++_jobs, 0, 0, new byte[8]), deliveryCount);
        try
        {
            var outcome = await Handler().ProcessAsync(job, ct);
            Results.Add($"delivery {outcome.Status} {outcome.ErrorMessage}");
            return outcome.Status;
        }
        catch (OperationCanceledException)
        {
            Results.Add("delivery stopped");
            return null;
        }
    }

    public async Task<IntakeApprovalOutcome> DecideAsync(bool approve, CancellationToken ct = default)
    {
        var http = IntakeApprovalTestBed.Http(IntakeApprovalTestBed.Alice);
        var result = approve
            ? await Service().ApproveAsync(http, IntakeRunTestBed.RequestId, ct)
            : await Service().RejectAsync(http, IntakeRunTestBed.RequestId, ct);
        Results.Add($"decision {result.Outcome}");
        return result.Outcome;
    }

    private IntakeApprovalService Service()
    {
        var service = new Mock<IntakeApprovalService>(
            Store, Approval.Probe.Object, Approval.Identity.Object,
            AssignedAccessTestDoubles.Representation(new AssignedAccessTestDoubles.FakeAssignedAccessStore()),
            Approval.Files.Object, Bed.Jobs.Object, Bed.Options, Bed.Logs.CreateLogger<IntakeApprovalService>())
        { CallBase = true };
        service.Setup(s => s.ResolveCallerContactAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Sprk.Bff.Api.Services.ExternalAccess.UserContactResolution(
                Sprk.Bff.Api.Services.ExternalAccess.UserContactStatus.One, IntakeApprovalTestBed.Alice.ContactId, false, null, null));
        return service.Object;
    }

    /// <summary>A stop of the engine step the run waits for, as the engine completion asks it.</summary>
    public async Task<IntakeExternalWriteResult> StopAsync(IntakeExternalStopKind kind = IntakeExternalStopKind.Fail)
    {
        var result = await Store.StopAwaitedStepAsync(RunId, "segment", "exec-segment", acceptUnrecordedExecution: false, Stop(kind), CancellationToken.None);
        Results.Add($"stop {result}");
        return result;
    }

    public async Task<IntakeExternalWriteResult> FinishFailAsync()
    {
        var result = await Store.FinishFencedFailAsync(RunId, "exec-segment", Stop(IntakeExternalStopKind.Fail), CancellationToken.None);
        Results.Add($"finish {result}");
        return result;
    }

    private static readonly DateTime BedDate = new(2026, 11, 27);

    public const string StopCode = "intake.engine_input_invalid";

    private static IntakeExternalStop Stop(IntakeExternalStopKind kind) => new(kind, IntakeRunStage.Analyse, StopCode, "SECRET the engine could not read the draft");

    /// <summary>The harness whose first step is an engine job: the run waits for it after one delivery.</summary>
    public void UseEngineSteps() => Bed.Harness = new RecordingHarness("nda", externalEngineSteps: true);

    /// <summary>A change of the run row by someone else, and of its state.</summary>
    public void ChangeRun(Action<IntakeRunState> change, params (string Column, object? Value)[] columns)
    {
        var row = Bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState), RunId);
        change(state);
        row[IntakeRunStore.RunState] = state.Serialize(RunId);
        foreach (var (column, value) in columns)
        {
            row[column] = value;
        }

        Bed.Dataverse.Seed(row);
    }

    // ---- The boundary of the recorder -------------------------------------------------------------------------------------------------

    private async Task<T> Answer<T>(string call, Func<Task<T>> ask)
    {
        RecorderCalls.Add(call);
        BeforeRecorderCall?.Invoke(call);
        return await (Recording is Recording.Throwing or Recording.Hanging ? Broken<T>() : ask());
    }

    private Task<T> Broken<T>() => Recording == Recording.Hanging
        ? new TaskCompletionSource<T>().Task
        : Task.FromException<T>(new InvalidOperationException("SECRET row"));

    // ---- What the run did, without what was done for the record --------------------------------------------------------------------------

    /// <summary>
    /// Every Dataverse call in order, as text, and what people and the queue saw. Ids are numbered by first appearance and claims have no
    /// owner, so two runs of one scenario compare. <paramref name="withoutRecord"/> leaves out the calls made for the record only, and the row
    /// versions, which come from one counter over every table.
    /// </summary>
    public IReadOnlyList<string> Trace(bool withoutRecord)
    {
        var calls = Bed.Dataverse.Mock.Invocations
            .Where(i => !withoutRecord || !IsForTheRecord(i))
            .Select(i => $"{i.Method.Name}({string.Join(" | ", Arguments(i, withoutRecord).Select(Text))})");
        var seen = Results
            .Concat(Bed.Triggers.Select(t => $"trigger {t.Kind} {t.Entity} {t.SubjectId:D} {t.SourceId:D}"))
            .Concat(Bed.Enqueued.Select(j => $"job {j.JobType} {j.SubjectId} {j.IdempotencyKey}"))
            .Concat(Bed.Status.Channel.Sent.Select(s => $"mail {string.Join(",", s.Communication.To ?? [])} {s.Communication.Subject}"))
            .Concat(Bed.Door.Keys.Select(k => $"return {k}"))
            .Concat(Bed.Logs.Entries.Where(e => !withoutRecord || !e.Message.Contains("run record", StringComparison.Ordinal)).Select(e => "log " + e.Message));
        var ids = new Dictionary<Guid, int>();
        return calls.Concat(seen).Select(line => Regex.Replace(line,
            @"[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}|(?<![0-9a-fA-F])[0-9a-fA-F]{32}(?![0-9a-fA-F])",
            m => $"#{(ids.TryGetValue(Guid.Parse(m.Value), out var n) ? n : ids[Guid.Parse(m.Value)] = ids.Count)}")).ToList();
    }

    private static IEnumerable<object?> Arguments(IInvocation call, bool withoutVersion) => call.Arguments
        .Where((a, index) => a is not CancellationToken
            && !(withoutVersion && index == 2 && call.Method.Name == nameof(IGenericEntityService.UpdateIfRowVersionMatchesAsync)));

    private static bool IsForTheRecord(IInvocation call) => call.Arguments.Any(a => a switch
    {
        Entity row => row.LogicalName == RunRecords.RunEntity,
        QueryExpression query => query.EntityName is RunRecords.RunEntity or "systemuser",
        string table => table == RunRecords.RunEntity,
        string[] columns => columns.SequenceEqual(InitiatorRead) || columns.SequenceEqual(StartRead),
        _ => false,
    });

    private static string Text(object? value) => value switch
    {
        null or DBNull => "null",
        string text => Regex.Replace(text, @"[0-9a-f]{32}\.[0-9a-f]{32}", "owner"),
        OptionSetValue option => option.Value.ToString(CultureInfo.InvariantCulture),
        EntityReference reference => $"{reference.LogicalName}:{reference.Id:D}",
        // The mail rows are stamped with the machine's clock, not the bed's.
        DateTime time => time.Date == BedDate ? time.ToString("O", CultureInfo.InvariantCulture) : "machine time",
        Entity row => $"{row.LogicalName}:{row.Id:D} {string.Join("; ", row.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={Text(a.Value)}"))}",
        QueryExpression query => $"{query.EntityName} [{string.Join(",", query.ColumnSet.Columns)}] "
            + string.Join("; ", query.Criteria.Conditions.Select(c => $"{c.AttributeName} {c.Operator} {string.Join(",", c.Values.Select(Text))}")),
        UpdateRequest update => Text(update.Target),
        IDictionary fields => string.Join("; ", fields.Keys.Cast<object>().OrderBy(k => k.ToString(), StringComparer.Ordinal).Select(k => $"{k}={Text(fields[k])}")),
        IEnumerable list => string.Join(",", list.Cast<object?>().Select(Text)),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <summary>
    /// The bed's fixed clock. With <paramref name="limitsRunOut"/> the limits of the record's own calls run out after a few real
    /// milliseconds. A claim heartbeat never comes, so the writes of a run are the same each time.
    /// </summary>
    private sealed class LimitClock(TimeProvider inner, bool limitsRunOut) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override long GetTimestamp() => inner.GetTimestamp();

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            limitsRunOut && (dueTime == IntakeRunRecording.ReadBudget || dueTime == RunRecords.WriteBudget)
                ? System.CreateTimer(callback, state, TimeSpan.FromMilliseconds(5), period)
                : inner.CreateTimer(callback, state, dueTime, period);
    }
}
