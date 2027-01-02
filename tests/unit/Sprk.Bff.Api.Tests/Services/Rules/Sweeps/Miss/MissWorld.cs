using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Collections.Concurrent;
using System.Data;
using System.Data.SqlTypes;
using System.ServiceModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Azure.Messaging.ServiceBus;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Plans;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411: an in-memory <c>sprk_event</c> store for the miss route (411a) and the miss sweep (411b): rows by id, the
/// by-id close read, a query that applies the conditions, order and top count the sweep sends (keyset on the id, SQL order), and the
/// all-or-nothing conditional write. Ids only; synthetic data.
/// </summary>
internal sealed class MissWorld
{
    internal static readonly Guid App = Guid.Parse("41100000-0000-4000-8000-0000000000ee");
    internal static readonly Guid Person = Guid.Parse("41100000-0000-4000-8000-000000000001");
    internal const string NewYork = "America/New_York";
    internal const string Tokyo = "Asia/Tokyo";

    // Task 411d: the assignees' contacts and the one enabled person each represents.
    internal static readonly Guid ContactA = Guid.Parse("41100000-0000-4000-8000-0000000c0a00");
    internal static readonly Guid ContactB = Guid.Parse("41100000-0000-4000-8000-0000000c0b00");
    internal static readonly Guid ContactWithNoUser = Guid.Parse("41100000-0000-4000-8000-0000000c0c00");
    internal static readonly Guid UserA = Guid.Parse("41100000-0000-4000-8000-0000000e0a00");
    internal static readonly Guid UserB = Guid.Parse("41100000-0000-4000-8000-0000000e0b00");

    // Owner decision 2026-12-14: the fallback. Every Task is filed under SourceAction (its engine link: sprk_sourceaction and a CreateTask intent
    // key of that Action); the Action's core record is Matter, whose Assigned Paralegal 1 is Paralegal (when set) representing UserP.
    internal static readonly Guid SourceAction = Guid.Parse("41100000-0000-4000-8000-0000000a0000");
    internal static readonly Guid Matter = Guid.Parse("41100000-0000-4000-8000-0000000b0000");
    internal static readonly Guid ParalegalContact = Guid.Parse("41100000-0000-4000-8000-0000000c0d00");
    internal static readonly Guid UserP = Guid.Parse("41100000-0000-4000-8000-0000000e0d00");

    /// <summary>Task 411c-2: the right every Task of this world is stamped with (<c>sprk_engineright</c>), unless a test says otherwise.</summary>
    internal static readonly Guid Right = Guid.Parse("41100000-0000-4000-8000-0000000f0000");

    /// <summary>The family the right names, unless a test says otherwise.</summary>
    internal static readonly Guid Family = Guid.Parse("41100000-0000-4000-8000-0000000f0100");

    private int _nextTask;

    public MissWorld()
    {
        Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => AppIdentity);
        Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns<QueryExpression, CancellationToken>((query, ct) => ct.IsCancellationRequested ? Task.FromCanceled<EntityCollection>(ct) : Task.FromResult(Query(query)));
        Dataverse.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == OutboxTable), It.IsAny<CancellationToken>()))
            .Returns<Entity, CancellationToken>((row, _) => CreateOutbox(row));
        Links.UsersByLink[ContactA] = [Candidate(UserA, ContactA)];
        Links.UsersByLink[ContactB] = [Candidate(UserB, ContactB)];
        Links.UsersByLink[ContactWithNoUser] = [];
        Links.UsersByLink[ParalegalContact] = [Candidate(UserP, ParalegalContact)];
        Rows[SourceAction] = new Entity(EngineEventColumns.Table, SourceAction);
        Dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string[], CancellationToken>((table, id, columns, _) => RoleRead(table, id, columns));
        ContactStore.Setup(s => s.GetContactAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => ContactLookup.Of(new ContactBindingRow(id, 0, null, null)));
        Identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => Journal.Add("external"))
            .ReturnsAsync((Guid user, CancellationToken _) => ExternalReadFaults.Contains(user)
                ? throw new TimeoutException("Simulated identity read fault")
                : ExternalUsers.Contains(user));
        var bus = new Mock<IOptions<ServiceBusOptions>>();
        bus.Setup(o => o.Value).Returns(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        Jobs = new Mock<JobSubmissionService>(MockBehavior.Strict, bus.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns<JobContract, CancellationToken>((job, _) =>
            {
                if (FailSubmit || FailSubmitOf?.ToString("D") == job.SubjectId)
                    return System.Threading.Tasks.Task.FromException(new TimeoutException("Simulated queue fault"));
                Submitted.Add(job);
                return System.Threading.Tasks.Task.CompletedTask;
            });
        Creator = new RowCreator(this);
        Dataverse.Setup(d => d.BulkUpdateIfRowVersionsMatchAsync(EngineEventColumns.Table, It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
            .Returns<string, List<(Guid id, Dictionary<string, object> fields, long rowVersion)>, CancellationToken>((_, updates, _) => BulkWrite(updates));
    }

    public Mock<IGenericEntityService> Dataverse { get; } = new();

    public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();

    /// <summary>Every conditional write, in order (one list per write).</summary>
    public List<List<(Guid Id, Dictionary<string, object> Fields)>> Writes { get; } = [];

    /// <summary>The event queries the store answered (the sweep's pages and the writer's by-id reads).</summary>
    public List<QueryExpression> Queries { get; } = [];

    /// <summary>Runs before each event query is answered (a change since the read before it).</summary>
    public Action<QueryExpression>? OnQuery { get; set; }

    /// <summary>What <c>GetCurrentIdentityIdAsync</c> answers.</summary>
    public Guid AppIdentity { get; set; } = App;

    /// <summary>When set, this row's version is bumped just before the next write (a person's edit in between).</summary>
    public Guid? ChangeBeforeWrite { get; set; }

    public ILogger<EngineEventWriter> WriterLogger { get; set; } = NullLogger<EngineEventWriter>.Instance;

    public EngineEventWriter Writer() => new(Dataverse.Object, FailClosedManualValueGuard.Instance, WriterLogger);

    /// <summary>The Task whose job the queue refuses (task 412).</summary>
    public Guid? FailSubmitOf { get; set; }

    /// <summary>The deployment flag (task 411b). On by default here so a test states only the switch it is about.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Task 411c-2: <see cref="MissSweepOptions.RecordTaskMissed"/>. On in this world so the TaskMissed path is exercised; production's default
    /// is off (tested in <c>TaskMissedTests</c>).
    /// </summary>
    public bool RecordTaskMissed { get; set; } = true;

    public int PageSize { get; set; } = 250;

    public int MaxPages { get; set; } = 40;

    /// <summary>The tenant settings in force: both kill switches on unless a test says otherwise.</summary>
    public CurrentSettingsRead Settings { get; set; } = SettingsWith("""{"killSwitches":{"engine":true,"missSweep":true}}""");

    public ILogger<MissSweepService> SweepLogger { get; set; } = NullLogger<MissSweepService>.Instance;

    // ── Task 411d: the notice world (the NotifyHandlerTests pattern: the real OutboxService over this store, a recording access check and ping) ──

    private const string OutboxTable = "sprk_notificationoutbox";

    public AssignedAccessTestDoubles.FakeAssignedAccessStore Links { get; } = new();

    public Mock<IContactIdentityStore> ContactStore { get; } = new();

    public Mock<ISystemUserIdentityResolver> Identities { get; } = new();

    public HashSet<Guid> ExternalUsers { get; } = [];

    /// <summary>Users whose external read throws (an identity outage; uac-r2 411e ruling b).</summary>
    public HashSet<Guid> ExternalReadFaults { get; } = [];

    /// <summary>Users whose outbox row write throws a fault that is neither a duplicate nor an owner-read refusal (uac-r2 411e F2).</summary>
    public HashSet<Guid> OutboxFaults { get; } = [];

    /// <summary>The access check's answer per recipient (Allowed when not set).</summary>
    public Dictionary<Guid, NotificationRecipientDecision> AccessOf { get; } = [];

    public List<(Guid User, string Table, Guid Id)> AccessAsked { get; } = [];

    /// <summary>Runs during a recipient's access check (task 412: something changes while a delivery is running).</summary>
    public Action<Guid>? OnAccess { get; set; }

    public List<Entity> Outbox { get; } = [];

    public List<(Guid Row, Guid User)> Pings { get; } = [];

    /// <summary>The order the notice's gates and the mark ran in: lookup, external, access, outbox, ping, mark.</summary>
    public List<string> Journal { get; } = [];

    /// <summary>The source Action's matter's Assigned Paralegal 1 (null: the role is empty).</summary>
    public Guid? Paralegal { get; set; }

    /// <summary>When set, the fallback's role read (the source Action, then its matter) throws a fault.</summary>
    public bool FailRoleRead { get; set; }

    /// <summary>The right as <c>sprk_ipright</c> answers it; what it throws is the read's fault. With a family unless a test says otherwise.</summary>
    public Func<Entity> RightRow { get; set; } = () => new Entity("sprk_ipright", Right) { ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family) };

    /// <summary>The fallback's role reads (table and id), in order.</summary>
    public List<(string Table, Guid Id)> RoleReads { get; } = [];

    /// <summary>Task 405ac: runs before a stored event row is read by its id (a change since the sweep's page was read, or a fault).</summary>
    public Action<Guid>? OnRowRead { get; set; }

    /// <summary>Task 405ac: runs once, inside the next access check (another sweep at the same moment, past its look-up).</summary>
    public Func<Task>? BeforeAccess { get; set; }

    private Task<Entity> RoleRead(string table, Guid id, string[] columns)
    {
        // Task 411c-3: the K-1 check's trusted-right read of a person's source Action (ActionPlanEvaluator reads its type code, base date and
        // link by id) is not a role read: answered from the store, not recorded, never failed by FailRoleRead.
        if (table == EngineEventColumns.Table && columns.Contains("sprk_eventtypecode"))
        {
            OnRowRead?.Invoke(id);
            return Rows.TryGetValue(id, out var stored)
                ? System.Threading.Tasks.Task.FromResult(Project(Clone(stored), new ColumnSet(columns)))
                : System.Threading.Tasks.Task.FromException<Entity>(new InvalidOperationException("Does Not Exist"));
        }

        // Task 405an: a mark "deleted by a person", read by its id. A world holds none unless a test puts it there.
        if (table == Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder.RunEntity)
        {
            return Rows.TryGetValue(id, out var run)
                ? System.Threading.Tasks.Task.FromResult(Project(Clone(run), new ColumnSet(columns)))
                : Execution.SourceDeletedTestData.NotFound();
        }

        // Not a role read: what the right itself names.
        if (table == "sprk_ipright")
        {
            Journal.Add("right");
            return System.Threading.Tasks.Task.Run(() => Project(RightRow(), new ColumnSet(columns)));
        }

        RoleReads.Add((table, id));
        if (FailRoleRead)
            return System.Threading.Tasks.Task.FromException<Entity>(new TimeoutException("Simulated role read fault"));

        var row = new Entity(table, id);
        if (table == EngineEventColumns.Table && id == SourceAction)
            row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter);
        if (table == "sprk_matter" && id == Matter && Paralegal is { } paralegal && columns.Contains("sprk_assignedparalegal1"))
            row["sprk_assignedparalegal1"] = new EntityReference("contact", paralegal);
        return System.Threading.Tasks.Task.FromResult(row);
    }

    /// <summary>Puts <paramref name="contacts"/> in the Task's slots, in slot order (sprk_assignedto, 1, 2).</summary>
    public void Assign(Entity task, params Guid[] contacts)
    {
        for (var i = 0; i < contacts.Length; i++)
            task[MissQuery.SlotColumns[i]] = new EntityReference("contact", contacts[i]);
    }

    /// <summary>The recording access check and ping, for a notifier other than the miss sweep's (task 412).</summary>
    public NotificationRecipientAccess Access() => new RecordingAccess(this);

    public SignalRDeliveryService Delivery() => new RecordingDelivery(this);

    public MissNotifier Notifier()
    {
        var access = new RecordingAccess(this);
        var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => access).BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
        return new MissNotifier(
            Dataverse.Object, AssignedAccessTestDoubles.Representation(Links, ContactStore.Object), Identities.Object, scopes,
            new OutboxService(Dataverse.Object, NullLogger<OutboxService>.Instance), new RecordingDelivery(this), NullLogger<MissNotifier>.Instance);
    }

    private static AssignedLinkCandidate Candidate(Guid user, Guid contact) => new(user, contact, null, false, 0, null, false);

    private Task<Guid> CreateOutbox(Entity row)
    {
        Journal.Add("outbox");
        if (row.GetAttributeValue<EntityReference>("ownerid") is { } owner && OutboxFaults.Contains(owner.Id))
            return System.Threading.Tasks.Task.FromException<Guid>(new TimeoutException("Simulated outbox write fault"));
        if (Outbox.Any(o => o.Id == row.Id))
        {
            return System.Threading.Tasks.Task.FromException<Guid>(new InvalidOperationException("Dataverse create failed", new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237) }, new FaultReason("Cannot insert duplicate key"))));
        }

        Outbox.Add(row);
        return System.Threading.Tasks.Task.FromResult(row.Id);
    }

    private EntityCollection QueryOutbox(QueryExpression query)
    {
        Journal.Add("lookup");
        var id = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "sprk_notificationoutboxid").Values.Single();
        var owner = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "ownerid").Values.Single();
        return new EntityCollection(Outbox.Where(o => o.Id == id && o.GetAttributeValue<EntityReference>("ownerid").Id == owner).ToList());
    }

    private sealed class RecordingAccess(MissWorld world)
        : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, NullLogger<NotificationRecipientAccess>.Instance)
    {
        public override async Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct)
        {
            world.Journal.Add("access");
            world.AccessAsked.Add((recipientId, recordTable!, recordId));
            world.OnAccess?.Invoke(recipientId);
            if (world.BeforeAccess is { } before)
            {
                world.BeforeAccess = null;
                await before();
            }

            return world.AccessOf.GetValueOrDefault(recipientId, NotificationRecipientDecision.Allowed);
        }
    }

    private sealed class RecordingDelivery(MissWorld world) : SignalRDeliveryService(null, NullLogger<SignalRDeliveryService>.Instance)
    {
        public override Task PingUserAsync(Guid outboxRowId, Guid recipientSystemUserId, NotificationKind kind, CancellationToken ct = default)
        {
            world.Journal.Add("ping");
            world.Pings.Add((outboxRowId, recipientSystemUserId));
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }

    /// <summary>
    /// The sweep's distributed cache: the run cursor (uac-r2 411 pass 1 F1) and each miss's first attempt (E-3), shared by every run of this
    /// world, as Redis is across runs.
    /// </summary>
    public Microsoft.Extensions.Caching.Distributed.IDistributedCache Cursor { get; set; } =
        new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(
            Options.Create(new Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions()));

    /// <summary>E-3: records <paramref name="localDate"/> as the first attempt of the miss (Task, due date), as the sweep writes it.</summary>
    public void FirstAttemptOn(Guid taskId, DateOnly due, DateOnly localDate) =>
        Microsoft.Extensions.Caching.Distributed.DistributedCacheExtensions.SetString(Cursor,
            MissSweepService.FirstAttemptKeyOf(MissRunId.For(taskId, due)), localDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>E-3: the first attempt kept for the miss (Task, due date), as stored (null: none).</summary>
    public string? FirstAttemptOf(Guid taskId, DateOnly due) =>
        Microsoft.Extensions.Caching.Distributed.DistributedCacheExtensions.GetString(Cursor, MissSweepService.FirstAttemptKeyOf(MissRunId.For(taskId, due)));

    /// <summary>When set, a write that names this row throws a fault that is neither a conflict nor a not-found (uac-r2 411 pass 1 F2).</summary>
    public Guid? FaultOnWrite { get; set; }

    // ── Task 411c-2: the TaskMissed record (the completion enqueuer over this store, an engine creator that writes into it, a job queue) ──

    /// <summary>The release content of the committed draft release (US-DES-CPA v1 is a DeadlineFamily, US-DES-HAGUE-REFUSAL v1 a Watch).</summary>
    internal static readonly Lazy<ReleaseBundleContent> Release = new(() => ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!);

    internal const string DeadlineRule = "US-DES-CPA";
    internal const string WatchRule = "US-DES-HAGUE-REFUSAL";

    /// <summary>What the stamped release read answers (default: the committed release, found). A throwing function is a read fault.</summary>
    public Func<string, ReleaseContentRead> ReleaseRead { get; set; } = _ => new ReleaseContentRead(ReleaseContentState.Found, Release.Value);

    /// <summary>The release ids the TaskMissed path asked for.</summary>
    public List<string> ReleaseReads { get; } = [];

    public Mock<JobSubmissionService> Jobs { get; }

    /// <summary>Every evaluation job submitted, in order.</summary>
    public List<JobContract> Submitted { get; } = [];

    /// <summary>When set, a job submission throws (a queue fault).</summary>
    public bool FailSubmit { get; set; }

    public RowCreator Creator { get; }

    public ILogger<CompletionActionEnqueuer> ActionsLogger { get; set; } = NullLogger<CompletionActionEnqueuer>.Instance;

    /// <summary>The completion enqueuer (its TaskMissed path) over this store.</summary>
    /// <summary>When set, the run recorder of <see cref="Actions"/>.</summary>
    public Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder? CompletionRuns { get; set; }

    public CompletionActionEnqueuer Actions() => new(
        Dataverse.Object, Creator, Jobs.Object, new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance),
        Evaluation.TrustedRightTestSupport.Over(Dataverse.Object),
        CompletionRuns ?? new Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder(Dataverse.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance), ActionsLogger)
    {
        ReleaseSource = (id, _) =>
        {
            ReleaseReads.Add(id);
            return System.Threading.Tasks.Task.FromResult(ReleaseRead(id));
        },
        TrustedRightSource = TrustedRight,
    };

    /// <summary>
    /// Task 411c-3: a person's source Action's trusted right, as the K-1 check asks it. Null (the default): the real
    /// <see cref="Sprk.Bff.Api.Services.Rules.Evaluation.ActionPlanEvaluator.TrustedRightAsync"/> over this store, which holds no run rows, so
    /// it answers "no run" (no trusted right).
    /// </summary>
    public Func<Guid, CancellationToken, Task<Sprk.Bff.Api.Services.Rules.Evaluation.ActionTrustedRight>>? TrustedRight { get; set; }

    /// <summary>The TaskMissed Actions created in this store (rows of type SYS.TASK.MISSED).</summary>
    public IReadOnlyList<Entity> MissedActions => Rows.Values
        .Where(r => r.GetAttributeValue<string>("sprk_eventtypecode") == TaskMissedAction.TypeCode).ToList();

    /// <summary>
    /// The engine create for this store: the real body (<see cref="EngineEventCreator.BodyOf"/>, so a bad create throws as in production), the
    /// intent key as an alternate key over every row of the store, and the row written as the one server create writes it (app-created for
    /// nobody, origin Engine, the stamps, the right, the parent and the run).
    /// </summary>
    internal sealed class RowCreator(MissWorld world) : IEngineEventCreator
    {
        public List<EngineEventCreate> Creates { get; } = [];

        /// <summary>The ids of the rows this creator wrote, in order.</summary>
        public List<Guid> Created { get; } = [];

        /// <summary>When set, the create answers this outcome and writes nothing.</summary>
        public EngineEventCreateOutcome? Answer { get; set; }

        /// <summary>The code of <see cref="Answer"/>.</summary>
        public string AnswerCode { get; set; } = "creator.answer";

        /// <summary>Task 405d: runs once, after a row was written and before the caller hears of it (another writer at the same moment).</summary>
        public Action? AfterCreate { get; set; }

        /// <summary>Task 405d: whether a claim is taken back when its creator asks (its row is deleted). Off: the answer is that it was not.</summary>
        public bool Releases { get; set; }

        /// <summary>Runs after a holder was found (a row deleted before it is read again).</summary>
        public Action? AfterFind { get; set; }

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var body = EngineEventCreator.BodyOf(route, create);
            if (Answer is { } answer)
                return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(answer, null, AnswerCode));

            var held = world.Rows.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == create.IntentKey);
            if (held is not null)
                return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, held.Id));

            Creates.Add(create);
            var id = Guid.NewGuid();
            var row = new Entity(EngineEventColumns.Table, id)
            {
                [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
                [EngineEventColumns.RuleKey] = create.Stamp.RuleKey,
                [EngineEventColumns.RuleVersion] = create.Stamp.RuleVersion,
                [EngineEventColumns.ReleaseId] = create.Stamp.ReleaseId,
                [EngineEventColumns.ContentHash] = create.Stamp.ContentHash,
                [EngineEventColumns.IntentKey] = create.IntentKey,
                [EngineEventColumns.RunId] = route.RunId.ToString("D"),
                [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, create.SourceActionId),
                [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, create.EngineRightId),
                [EngineEventColumns.FieldProvenance] = body.GetValueOrDefault(EngineEventColumns.FieldProvenance),
                [EngineEventColumns.ConfirmationState] = new OptionSetValue((int)create.Confirmation),
                ["createdby"] = new EntityReference("systemuser", world.AppIdentity),
                ["modifiedby"] = new EntityReference("systemuser", world.AppIdentity),
                ["createdon"] = new DateTime(2027, 3, 10, 5, 0, 0, DateTimeKind.Utc).AddSeconds(Created.Count),
                ["versionnumber"] = 1L,
            };
            foreach (var (column, value) in create.Columns)
                row[column] = column is EngineEventColumns.BaseDate or EventStateColumns.DueDate or EngineEventColumns.FinalDueDate && value is string day
                    ? DateTime.ParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                    : value;
            if (create.MemberKey is not null)
                row[EngineEventColumns.MemberKey] = create.MemberKey;
            if (!row.Contains(EventStateColumns.StatusCode) && create.IsTask)
            {
                row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
                row[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Open));
            }

            world.Rows[id] = row.Sealed();
            Created.Add(id);
            var after = AfterCreate;
            AfterCreate = null;
            after?.Invoke();
            return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct)
        {
            var row = world.Rows.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == intentKey);
            // Task 405a: the creator's own verdict on the stored row (creator only; resumable when nobody else modified it).
            var holder = row is null ? null : EngineEventCreator.HolderOf(row, world.AppIdentity);
            AfterFind?.Invoke();
            return System.Threading.Tasks.Task.FromResult(holder);
        }

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return System.Threading.Tasks.Task.FromResult(Releases && world.Rows.TryRemove(eventId, out _));
        }
    }

    // ── Task 405h: the run rows, where the review item of an overdue Task that is not verified is kept ──

    /// <summary>The run rows (<c>sprk_processingjob</c>), a store of their own.</summary>
    public Evaluation.RunRowsFake Runs { get; } = new() { Identity = App };

    /// <summary>What a run row's owner was resolved from, in order.</summary>
    public List<RecordOwnershipContext> OwnersAsked { get; } = [];

    /// <summary>Runs once, before a run row's owner is answered (another sweep at the same moment).</summary>
    public Func<Task>? BeforeRunOwner { get; set; }

    private Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder Recorder(TimeProvider time)
    {
        var owners = new Mock<IRecordOwnershipResolver>();
        owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Returns<RecordOwnershipContext, CancellationToken>(async (context, _) =>
            {
                OwnersAsked.Add(context);
                if (BeforeRunOwner is { } before)
                {
                    BeforeRunOwner = null;
                    await before();
                }

                return RecordOwnerResolution.Owned(Guid.Parse("41100000-0000-4000-8000-0000000d0000"));
            });
        return new(Runs.Service, owners.Object, time, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance);
    }

    /// <summary>The miss sweep at <paramref name="now"/> (a fake clock), over this store.</summary>
    public MissSweepService Sweep(DateTimeOffset now) => new(
        Dataverse.Object, Writer(), Notifier(), Actions(), Recorder(new FakeTimeProvider(now)), new DocketingSettingsStore(Dataverse.Object),
        Options.Create(new MissSweepOptions { Enabled = Enabled, RecordTaskMissed = RecordTaskMissed, PageSize = PageSize, MaxPagesPerRun = MaxPages }),
        new FakeTimeProvider(now), Cursor, SweepLogger)
    {
        SettingsSource = _ => System.Threading.Tasks.Task.FromResult(Settings),
    };

    /// <summary>A found settings version with <paramref name="body"/>.</summary>
    public static CurrentSettingsRead SettingsWith(string body) => new(
        CurrentSettingsState.Found,
        Version: new SettingsVersionRow(Guid.Parse("41100000-0000-4000-8000-00000000c0de"), null, 1, null, body, null, null, null, null));

    /// <summary>
    /// An open engine Task as the executor writes it (task 411-pre: with its office zone), created by the application for nobody, unless the
    /// caller says otherwise. Added to the store and returned.
    /// </summary>
    /// <param name="right">Task 411c-2: the Task's own <c>sprk_engineright</c> (null: <see cref="Right"/>; remove the column to model a Task with none).</param>
    /// <param name="ruleKey">The stamped rule key (default <see cref="EventOutcomeTestData.RuleKey"/>, which the committed release does not hold at version 3).</param>
    /// <param name="version">The stamped (and creating) rule version.</param>
    /// <param name="source">Task 411c-4: the Task's source Action (null: <see cref="SourceAction"/>); its row must be in the store.</param>
    public Entity AddTask(
        DateOnly due, string? zone = NewYork, string member = "respond/final", int status = EventStatusCode.Open, Guid? creator = null,
        bool onBehalf = false, bool forPerson = false, Guid? id = null, Guid? right = null, string ruleKey = EventOutcomeTestData.RuleKey,
        int version = 3, Guid? source = null)
    {
        var taskId = id ?? Guid.Parse($"41100000-0000-4000-8000-{++_nextTask:x12}");
        var sourceAction = source ?? SourceAction;
        var row = EventOutcomeTestData.EngineRow(taskId,
            (EngineEventColumns.RuleKey, ruleKey),
            (EngineEventColumns.RuleVersion, version.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            (EngineEventColumns.ReleaseId, RulesReleaseFiles.ReleaseId),
            (EngineEventColumns.MemberKey, member),
            (EventStateColumns.DueDate, due.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified)),
            (EventStateColumns.StatusCode, new OptionSetValue(status)),
            (EventStateColumns.StateCode, new OptionSetValue(EventStatusCode.GetStateCode(status))),
            ("createdby", new EntityReference("systemuser", creator ?? App)),
            (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, sourceAction)),
            (EngineEventColumns.IntentKey, IntentId.Compute(sourceAction.ToString("D"), ruleKey, version, IntentKind.CreateTask, member)),
            ("versionnumber", 1L));
        row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right ?? Right);
        if (zone is not null)
            row[EngineEventColumns.OfficeTimeZone] = zone;
        if (onBehalf)
            row["createdonbehalfby"] = new EntityReference("systemuser", Person);
        if (forPerson)
            row[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", Person);
        Rows[taskId] = row.Sealed();
        return row;
    }

    public int Status(Guid id) => Rows[id].GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode).Value;

    public int? Outcome(Guid id) => Rows[id].GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value;

    /// <summary>A person's edit: the row's version moves on.</summary>
    public void Bump(Guid id) => Rows[id]["versionnumber"] = Rows[id].GetAttributeValue<long>("versionnumber") + 1;

    private EntityCollection Query(QueryExpression query)
    {
        if (query.EntityName == OutboxTable)
            return QueryOutbox(query);
        if (query.EntityName != EngineEventColumns.Table)
            return new EntityCollection();

        OnQuery?.Invoke(query);
        Queries.Add(query);
        IEnumerable<Entity> found = Rows.Values;
        found = found.Where(r => Matches(r, query.Criteria));

        IOrderedEnumerable<Entity>? ordered = null;
        foreach (var order in query.Orders)
        {
            if (order.OrderType != OrderType.Ascending)
                throw new InvalidOperationException("the store orders ascending only");
            ordered = order.AttributeName switch
            {
                var id when id == $"{EngineEventColumns.Table}id" => ordered is null ? found.OrderBy(r => new SqlGuid(r.Id)) : ordered.ThenBy(r => new SqlGuid(r.Id)),
                "createdon" => ordered is null ? found.OrderBy(r => r.GetAttributeValue<DateTime?>("createdon") ?? DateTime.MinValue) : ordered.ThenBy(r => r.GetAttributeValue<DateTime?>("createdon") ?? DateTime.MinValue),
                _ => throw new InvalidOperationException($"the store does not order by {order.AttributeName}"),
            };
        }

        if (ordered is not null)
            found = ordered;

        // Dataverse returns only the requested columns (uac-r2 F3): a column the query drops is absent, never silently present.
        var rows = found.Select(r => Project(Clone(r), query.ColumnSet)).ToList();
        return query.PageInfo is { Count: > 0 } page ? PageOf(rows, page)
            : new EntityCollection(query.TopCount is { } top ? rows.Take(top).ToList() : rows);
    }

    /// <summary>One page of a paged query, as Dataverse answers it: the rows, whether more follow, and the cookie the next page is asked with.</summary>
    private static EntityCollection PageOf(List<Entity> rows, PagingInfo page)
    {
        if (page.PageNumber > 1 && page.PagingCookie != CookieOf(page.PageNumber - 1))
            throw new InvalidOperationException("a further page is asked with the cookie of the page before it");
        var skipped = (page.PageNumber - 1) * page.Count;
        return new EntityCollection(rows.Skip(skipped).Take(page.Count).ToList())
        {
            MoreRecords = rows.Count > skipped + page.Count,
            PagingCookie = CookieOf(page.PageNumber),
        };

        static string CookieOf(int number) => $"<cookie page=\"{number}\" />";
    }

    private static bool Matches(Entity row, FilterExpression filter)
    {
        var results = filter.Conditions.Select(c => Matches(row, c)).Concat(filter.Filters.Select(f => Matches(row, f)));
        return filter.FilterOperator == LogicalOperator.Or ? results.Any(r => r) : results.All(r => r);
    }

    private static bool Matches(Entity row, Microsoft.Xrm.Sdk.Query.ConditionExpression condition)
    {
        var stored = condition.AttributeName == $"{EngineEventColumns.Table}id" ? row.Id : Plain(row.GetAttributeValue<object>(condition.AttributeName));
        return condition.Operator switch
        {
            ConditionOperator.Equal => Equals(stored, Plain(condition.Values.Single())),
            ConditionOperator.In => condition.Values.Select(Plain).Contains(stored),
            ConditionOperator.NotNull => stored is not null,
            // Dataverse: NotEqual never matches an empty column.
            ConditionOperator.NotEqual => stored is not null && !Equals(stored, Plain(condition.Values.Single())),
            ConditionOperator.Null => stored is null,
            // A prefix LIKE only ("text%"), as the TaskMissed beside lookup asks.
            ConditionOperator.Like when condition.Values.Single() is string pattern && pattern.EndsWith('%') && pattern.IndexOf('%') == pattern.Length - 1
                => stored is string text && text.StartsWith(pattern[..^1], StringComparison.Ordinal),
            ConditionOperator.OnOrBefore => stored is DateTime date && date.Date <= ((DateTime)condition.Values.Single()).Date,
            ConditionOperator.OnOrAfter => stored is DateTime start && start.Date >= ((DateTime)condition.Values.Single()).Date,
            ConditionOperator.On => stored is DateTime day && day.Date == ((DateTime)condition.Values.Single()).Date,
            ConditionOperator.GreaterThan when stored is Guid id => new SqlGuid(id).CompareTo(new SqlGuid((Guid)condition.Values.Single())) > 0,
            _ => throw new InvalidOperationException($"the store does not model {condition.Operator} on {condition.AttributeName}"),
        };
    }

    private static object? Plain(object? value) => value switch
    {
        OptionSetValue option => option.Value,
        EntityReference reference => reference.Id,
        _ => value,
    };

    private Task BulkWrite(List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates)
    {
        if (FaultOnWrite is { } faulty && updates.Any(u => u.id == faulty))
            return System.Threading.Tasks.Task.FromException(new TimeoutException("Simulated write fault"));

        if (ChangeBeforeWrite is { } moved)
        {
            ChangeBeforeWrite = null;
            Bump(moved);
        }

        if (updates.Any(u => !Rows.TryGetValue(u.id, out var row) || row.GetAttributeValue<long>("versionnumber") != u.rowVersion))
            return System.Threading.Tasks.Task.FromException(new DBConcurrencyException("ConcurrencyVersionMismatch"));

        Writes.Add(updates.Select(u => (u.id, u.fields)).ToList());
        Journal.Add("mark");
        foreach (var (id, fields, _) in updates)
        {
            foreach (var (column, value) in fields)
                Rows[id][column] = value;
            Bump(id);
        }

        return System.Threading.Tasks.Task.CompletedTask;
    }

    private static Entity Project(Entity row, ColumnSet columns)
    {
        if (columns.AllColumns)
            return row;

        foreach (var name in row.Attributes.Keys.Where(k => !columns.Columns.Contains(k)).ToList())
            row.Attributes.Remove(name);
        return row;
    }

    private static Entity Clone(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.GetAttributeValue<long>("versionnumber").ToString() };
        foreach (var attribute in row.Attributes)
            copy[attribute.Key] = attribute.Value;
        return copy;
    }
}
