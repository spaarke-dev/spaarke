using System.Collections.Concurrent;
using System.Data;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System.ServiceModel;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 409a: an in-memory <c>sprk_event</c> table behind the REAL <see cref="EngineEventWriter"/> (its all-or-nothing
/// conditional write modelled with row versions), the REAL <see cref="CompletionActionEnqueuer"/> over an in-memory alternate-key claim store, and
/// a small release (the task 403 test catalog and one block rule). "Nothing written" is a count of conditional writes and of changed rows.
/// Every read answers with the columns it asked for and no others, as Dataverse does (<see cref="ColumnProjection"/>).
/// </summary>
internal sealed class ClosureTestRig
{
    internal static readonly Guid Right = Guid.Parse("40900000-0000-4000-8000-0000000000f1");
    internal static readonly Guid SourceAction = Guid.Parse("40900000-0000-4000-8000-000000000100");

    /// <summary>The Action <see cref="SourceAction"/> itself came from. No row of the rig: Dataverse answers that it does not exist.</summary>
    internal static readonly Guid SourceOfTheAction = Guid.Parse("40900000-0000-4000-8000-0000000000aa");
    internal static readonly Guid Person = Guid.Parse("40900000-0000-4000-8000-000000000001");
    internal static readonly Guid TaskA = Guid.Parse("40900000-0000-4000-8000-0000000000a1");
    internal static readonly Guid SiblingB = Guid.Parse("40900000-0000-4000-8000-0000000000b1");
    internal static readonly Guid ClosedSiblingC = Guid.Parse("40900000-0000-4000-8000-0000000000c1");
    internal static readonly Guid OtherGroupD = Guid.Parse("40900000-0000-4000-8000-0000000000d1");
    internal static readonly DateOnly Today = new(2027, 1, 20);

    internal static readonly Guid Engine = Guid.Parse("40900000-0000-4000-8000-0000000000ee");
    internal static readonly Guid Forger = Guid.Parse("40900000-0000-4000-8000-0000000000ef");
    internal static readonly DateTime CreatedOn = new(2027, 1, 2, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>The engine's own block key for (source Action, rule, version): what the engine writes (uac-r2 409a F1).</summary>
    internal static readonly string Block = BlockKeys.BlockId(SourceAction.ToString("D"), EventOutcomeTestData.RuleKey, 3);
    internal const string Group = "respond";
    internal const string MemberA = "renewal";
    internal const string MemberB = "grace";
    internal const string MemberC = "lapsed";
    internal const string MemberD = "other";

    // ── Task 409b: the held item (a Confirm-gated CreateTask intent the run held) ──
    internal static readonly Guid HeldItem = Guid.Parse("40900000-0000-4000-8000-0000000000e1");
    internal const string HeldMember = "held-confirm";
    internal const string HeldGroup = "held";

    /// <summary>The due date and statutory bar the plan's held intent carries: what a confirmation writes.</summary>
    internal static readonly DateOnly HeldDue = new(2027, 3, 1);
    internal static readonly DateOnly HeldBar = new(2027, 5, 1);

    /// <summary>The internal contact the source Action names (task 404: a confirmed Task is assigned from it, as at create).</summary>
    internal static readonly Guid Responsible = Guid.Parse("40900000-0000-4000-8000-0000000000c0");

    /// <summary>The evaluation run that created the block (default pass): its id is on every Task the rig makes (uac-r2 409a K3).</summary>
    internal static readonly Guid Run = RunRecorder.RunIdFor(SourceAction, Right, EvaluateActionJobHandler.DefaultPassKey);

    public ClosureTestRig()
    {
        Members[(EventOutcomeTestData.RuleKey, 3, MemberA)] = new ClosureMemberRule(ContentCloseMode.Quick, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);
        Members[(EventOutcomeTestData.RuleKey, 3, MemberB)] = new ClosureMemberRule(ContentCloseMode.Quick, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);

        Rows[TaskA] = TaskRow(TaskA, MemberA);
        Rows[SiblingB] = TaskRow(SiblingB, MemberB);
        Rows[ClosedSiblingC] = TaskRow(ClosedSiblingC, MemberC, EventStatusCode.Completed);
        Rows[OtherGroupD] = TaskRow(OtherGroupD, MemberD, group: "other");

        // The source Action: an engine row the application created (uac-r2 409a K3: the close and the enqueue ask it).
        Rows[SourceAction] = CompletionAction(SourceAction);

        // Task 409b: a Confirm-gated CreateTask intent the run held (Pending, Yellow, only its name), in a group of its own so no close reads it as a sibling.
        Rows[HeldItem] = HeldRow(HeldItem, HeldMember);

        // The block as the run planned it: (member, group) of each Task intent of the block, in plan order.
        PlanMembers.AddRange([(MemberA, Group), (MemberB, Group), (MemberC, Group), (MemberD, "other"), (HeldMember, HeldGroup)]);

        Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns<QueryExpression, CancellationToken>((query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(Query(query));
            });
        Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Engine);
        // The source Action as the assignee decision reads it (task 404): the responsible internal contact it names, when it names one.
        Dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string[], CancellationToken>((_, id, columns, _) =>
            {
                TaskReadCounts[id] = TaskReadCounts.GetValueOrDefault(id) + 1;
                if (FaultingTaskReads.Contains(id))
                    return Task.FromException<Entity>(new TimeoutException("the read timed out"));
                if (id == SourceAction)
                {
                    // Task 421 K3: the role read of the source Action (its core lookups are asked for) can fault on its own.
                    if (FailRoleReads && columns.Contains("sprk_regardingmatter"))
                        return Task.FromException<Entity>(new TimeoutException("the role read timed out"));
                    var action = new Entity(EngineEventColumns.Table, SourceAction);
                    if (ActionNamesResponsible)
                        action["sprk_assignedtointernal"] = new EntityReference("contact", Responsible);
                    foreach (var (column, contact) in ActionRoles.Where(r => columns.Contains(r.Key)))
                        action[column] = new EntityReference("contact", contact);
                    return Task.FromResult(action);
                }

                return Rows.TryGetValue(id, out var row)
                    ? Task.FromResult(row.To(columns))
                    : Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }, "Does Not Exist"));
            });
        Dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string, Dictionary<string, object>, CancellationToken>(async (_, id, version, fields, _) =>
            {
                if (BeforeRunUpdate is { } between)
                {
                    BeforeRunUpdate = null;
                    await between();
                }

                if (RunUpdateFault is { } fault)
                    throw fault;
                if (!ConfirmRuns.TryGetValue(id, out var row) || row.RowVersion != version)
                    throw new DBConcurrencyException("the run row changed");
                foreach (var (column, value) in fields)
                    row[column] = value is DBNull ? null : value;
                row["modifiedon"] = Time.GetUtcNow().UtcDateTime;
                row.RowVersion = (long.Parse(version) + 1).ToString();
            });
        Dataverse.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns<Entity, CancellationToken>((entity, _) =>
            {
                if (entity.LogicalName != RunRecorder.RunEntity)
                    throw new InvalidOperationException("the rig creates only run rows");
                if (FailRunCreate?.Invoke(entity) == true)
                    throw new TimeoutException("the run row was not created");
                if (ConfirmRuns.ContainsKey(entity.Id))
                    throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237) }, "Cannot insert duplicate key.");
                var stored = Clone(entity);
                stored["modifiedon"] = Time.GetUtcNow().UtcDateTime;
                stored["createdby"] = new EntityReference("systemuser", Engine);
                stored["modifiedby"] = new EntityReference("systemuser", Engine);
                stored.RowVersion = "1";
                ConfirmRuns[entity.Id] = stored;
                return Task.FromResult(entity.Id);
            });
        Dataverse.Setup(d => d.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string[], CancellationToken>((_, id, columns, _) =>
            {
                if (FaultRunRead?.Invoke(id) == true)
                    return Task.FromException<Entity>(RunReadFault);
                if (id == Run || ConfirmRuns.ContainsKey(id))
                    RunReads++;
                return id == Run && RunRow() is { } row
                    ? Task.FromResult(row.To(columns))
                    : ConfirmRuns.TryGetValue(id, out var confirmation) ? Task.FromResult(confirmation.To(columns))
                    : Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }, "Does Not Exist"));
            });
        Dataverse.Setup(d => d.BulkUpdateIfRowVersionsMatchAsync(EngineEventColumns.Table, It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
            .Returns<string, List<(Guid id, Dictionary<string, object> fields, long rowVersion)>, CancellationToken>((_, updates, ct) => BulkWrite(updates, ct));
        // Task 405b: the renewal close's one transaction, the Task's rows and its closure record.
        Dataverse.Setup(d => d.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns<IReadOnlyList<OrganizationRequest>, CancellationToken>((requests, ct) => TransactionWrite(requests, ct));

        var options = new Mock<IOptions<ServiceBusOptions>>();
        options.Setup(o => o.Value).Returns(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        Jobs = new Mock<JobSubmissionService>(MockBehavior.Strict, options.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns<JobContract, CancellationToken>(async (job, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (HangJobs)
                    await Task.Delay(Timeout.Infinite, ct);
                if (FailJobs)
                    throw new ServiceBusException("queue down", ServiceBusFailureReason.ServiceCommunicationProblem);
                OnSubmit?.Invoke();
                Submitted.Add(job);
            });
    }

    public Mock<IGenericEntityService> Dataverse { get; } = new();

    public Mock<JobSubmissionService> Jobs { get; }

    public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();

    public Dictionary<(string RuleKey, int Version, string Member), ClosureMemberRule> Members { get; } = new();

    /// <summary>The rules (key, version) the small release holds; a member key no version of the rule lists is not a block member of it.</summary>
    public HashSet<(string RuleKey, int Version)> RulesHeld { get; } = [(EventOutcomeTestData.RuleKey, 3)];

    /// <summary>The CycleSchedule lone members the small release holds: (rule key, version, member key) to close mode and class.</summary>
    public Dictionary<(string RuleKey, int Version, string Member), ClosureLoneRule> LoneRules { get; } = new()
    {
        [(EventOutcomeTestData.RuleKey, 3, RenewalMember)] = new ClosureLoneRule(ContentCloseMode.Quick, ContentTaskClass.Recommended),
    };

    /// <summary>When set, the release's membership answer is replaced (seeding: a release that is never asked).</summary>
    public Func<string, int, string, ReleaseMembership>? MembershipOverride { get; set; }

    public List<List<(Guid Id, Dictionary<string, object> Fields)>> Writes { get; } = [];

    public List<JobContract> Submitted { get; } = [];

    public ClaimStore Claims { get; } = new();

    /// <summary>Task 405d: the kinds of notice on a right the close knows (production's, unless a test gives others).</summary>
    public RightNoticeKinds NoticeKinds { get; set; } = RightNoticeKinds.Declared;

    /// <summary>When set, the next bulk write finds this row changed (the row version moved) and throws as Dataverse does.</summary>
    public Guid? ChangeBeforeWrite { get; set; }

    /// <summary>
    /// Task 409c (review F1): after the close's write, a person natively re-points this Task to another Action, with that Action's intent key,
    /// between the caller's check and the completion record.
    /// </summary>
    public (Guid Task, Guid Action, string Member)? RepointAfterWrite { get; set; }

    public bool FailJobs { get; set; }

    /// <summary>While set, a job submission never answers; it ends only with its token.</summary>
    public bool HangJobs { get; set; }

    /// <summary>Runs once, after a close has built its transaction and before Dataverse applies it: another close in between.</summary>
    public Func<Task>? BeforeTransaction { get; set; }

    /// <summary>Runs once, after a run row was read and before its conditional update applies: another close of the same Task in between.</summary>
    public Func<Task>? BeforeRunUpdate { get; set; }

    /// <summary>Runs as the close's write reaches Dataverse, before the write looks at its own token.</summary>
    public Action? OnWriting { get; set; }

    /// <summary>Runs each time a close has been written (the request going away right then, for example).</summary>
    public Action? OnWritten { get; set; }

    /// <summary>How many closes were written with a closure record in the same transaction.</summary>
    public int Transactions { get; private set; }

    /// <summary>The answer for a table that is not the rig's own (task 405b: IP's renewal row). None by default: no row.</summary>
    public Func<QueryExpression, EntityCollection>? OtherTables { get; set; }

    /// <summary>The close's limit on its write and what follows (<see cref="ClosureService.AfterWriteLimit"/>).</summary>
    public TimeSpan AfterWriteLimit { get; set; } = ClosureService.DefaultAfterWriteLimit;

    /// <summary>Whether the source Action names a responsible internal contact (the assignee a confirmed Task gets, task 404).</summary>
    public bool ActionNamesResponsible { get; set; } = true;

    // ── Task 421 K3: the held item's role map, the run's settings version, the role read and the contact states ──

    /// <summary>The role map the plan's held intent carries (null: the rule maps no slot).</summary>
    public RuleTaskAssignees? HeldAssignees { get; set; }

    /// <summary>The settings version the run recorded (<see cref="RulesRunState.SettingsVersion"/>); the unversioned run by default.</summary>
    public string? RunSettingsVersion { get; set; } = EvaluateActionJobHandler.UnversionedSettings;

    /// <summary>The settings service the service resolves (null: none registered).</summary>
    public Sprk.Bff.Api.Services.Rules.Admin.DocketingRunSettingsLoader? SettingsLoader { get; set; }

    /// <summary>The source Action's role columns (it names no core record, so it is the record its Tasks are about): column to contact.</summary>
    public Dictionary<string, Guid> ActionRoles { get; } = new(StringComparer.Ordinal);

    /// <summary>While set, the role read of the source Action times out (the fallback-only read does not).</summary>
    public bool FailRoleReads { get; set; }

    /// <summary>Contacts that are inactive (statecode 1).</summary>
    public HashSet<Guid> InactiveContacts { get; } = [];

    /// <summary>Active contacts whose external access an administrator removed (the marker is set).</summary>
    public HashSet<Guid> RemovedContacts { get; } = [];

    /// <summary>Every contact-state query asked.</summary>
    public List<QueryExpression> ContactQueries { get; } = [];

    /// <summary>While set, the active-contact query times out.</summary>
    public bool FailContactQueries { get; set; }


    /// <summary>The logger the engine writer is built with (a test swaps in a capturing one).</summary>
    public ILogger<EngineEventWriter> WriterLogger { get; set; } = NullLogger<EngineEventWriter>.Instance;

    /// <summary>When set, this row is deleted just before the write (uac-r2 409a K4).</summary>
    public Guid? DeleteBeforeWrite { get; set; }

    /// <summary>Reads of these rows by id throw (a timeout), and so does every block read while <see cref="FailBlockReads"/> is set (uac-r2 409a F2).</summary>
    public HashSet<Guid> FaultingReads { get; } = [];

    public bool FailBlockReads { get; set; }

    /// <summary>How many sibling (block) reads ran.</summary>
    public int BlockReads { get; private set; }

    /// <summary>The rows the caller may not write (the sibling check answers false); <see cref="FaultingWriteChecks"/> throw instead.</summary>
    public HashSet<Guid> NotWritable { get; } = [];

    public HashSet<Guid> FaultingWriteChecks { get; } = [];

    public List<Guid> WriteChecks { get; } = [];

    /// <summary>The members whose plan intent waits for a person (task 405n adds a renewal period's).</summary>
    public HashSet<string> ConfirmGated { get; } = [HeldMember];

    /// <summary>What the run records of its plan's renewal parts (task 405n). Nothing by default.</summary>
    public Func<OutcomePlan, RenewalInputs?> RecordsOfRenewals { get; set; } = _ => null;

    // ── The run row (uac-r2 409a K3): what the block close believes about the block ──

    /// <summary>The block's Task intents the stored plan names: (member key, closure group).</summary>
    public List<(string Member, string Group)> PlanMembers { get; } = [];

    /// <summary>False: the plan did not fit the run row (<see cref="RulesRunState.PlanStored"/> false).</summary>
    public bool PlanStored { get; set; } = true;

    /// <summary>
    /// The fact source the run row records (<see cref="RulesRunState.FactSource"/>): <c>Fixture</c> by default, as every run that stores its plan
    /// records one (uac-r2 pre-master ruling: the confirm refuses <c>Synthetic</c> and fails closed on anything it does not know).
    /// </summary>
    public string? RunFactSource { get; set; } = nameof(Sprk.Bff.Api.Services.Rules.Facts.FactSource.Fixture);

    /// <summary>False: there is no run row at the Tasks' run id.</summary>
    public bool RunExists { get; set; } = true;

    /// <summary>Who created and last modified the run row.</summary>
    public Guid RunCreator { get; set; } = Engine;

    public Guid RunModifier { get; set; } = Engine;

    /// <summary>When set, the stored plan hash is this (the plan no longer matches it).</summary>
    public string? PlanHashOverride { get; set; }

    /// <summary>When set, the run row stores this plan text (with <see cref="PlanHashOverride"/>) instead of the plan of <see cref="PlanMembers"/>.</summary>
    public string? StoredPlanJson { get; set; }

    /// <summary>The catalog of the small release.</summary>
    public CatalogSet Catalog { get; set; } = EventOutcomeTestData.Catalog();

    /// <summary>How many reads of a run's row ran. The question whether a deleted Action's mark is there (task 405an) asks for a row that is no run, and is not counted.</summary>
    public int RunReads { get; private set; }

    public EngineEventWriter Writer() => new(Dataverse.Object, FailClosedManualValueGuard.Instance, WriterLogger);

    /// <summary>More services the closure service resolves (task 405b: the renewals switch, IP's row and W5). None by default.</summary>
    public Action<IServiceCollection>? Register { get; set; }

    /// <summary>When set, the release's catalog (task 405b: a Task type that declares Abandoned).</summary>
    public CatalogSet? CatalogOverride { get; set; }

    private IServiceProvider Services()
    {
        var services = new ServiceCollection();
        if (SettingsLoader is { } loader)
            services.AddSingleton(loader);
        services.AddSingleton(Intake.Gate.ClosedDoor.New()); // production's own switch (task 408b-2)
        Register?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public CompletionActionEnqueuer Enqueuer(IEngineEventCreator? creator = null) => new(Dataverse.Object, creator ?? Claims, Jobs.Object,
        new Sprk.Bff.Api.Services.Rules.Store.ReleaseRulesReader(null!, null!, NullLogger<Sprk.Bff.Api.Services.Rules.Store.ReleaseRulesReader>.Instance),
        Evaluation.TrustedRightTestSupport.Over(Dataverse.Object), // the source Action's right is read only by the TaskMissed path (task 411c-3)
        Runs(), CompletionLogger); // the release is read only by the TaskMissed path (task 411c-2)

    /// <summary>The owner that is decided for a run row.</summary>
    public Func<RecordOwnerResolution> RunOwner { get; set; } =
        () => new RecordOwnerResolution(RecordOwnerOutcome.Owned, Guid.Parse("40900000-0000-4000-8000-0000000000d1"), null, null);

    public RunRecorder Runs()
    {
        var owners = new Mock<IRecordOwnershipResolver>();
        owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => RunOwner());
        return new(Dataverse.Object, owners.Object, Time, NullLogger<RunRecorder>.Instance);
    }

    /// <summary>Runs with every submit of a job.</summary>
    public Action? OnSubmit { get; set; }

    /// <summary>Whether the read of the run row with this id faults.</summary>
    public Func<Guid, bool>? FaultRunRead { get; set; }

    /// <summary>What such a read fails with.</summary>
    public Exception RunReadFault { get; set; } = new TimeoutException("the run row was not read");

    /// <summary>Whether the create of a run row faults.</summary>
    public Func<Entity, bool>? FailRunCreate { get; set; }

    /// <summary>The clock of <see cref="Runs"/> and of the run rows' <c>modifiedon</c>.</summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>The logger the enqueuer is built with.</summary>
    public ILogger<CompletionActionEnqueuer> CompletionLogger { get; set; } = NullLogger<CompletionActionEnqueuer>.Instance;

    /// <summary>The confirmation rows (task 409b) the application wrote, by id: the rig's <c>sprk_processingjob</c> rows besides the evaluation run.</summary>
    public Dictionary<Guid, Entity> ConfirmRuns { get; } = new();

    /// <summary>The logger the closure service is built with (a test swaps in a capturing one).</summary>
    public ILogger<ClosureService> ServiceLogger { get; set; } = NullLogger<ClosureService>.Instance;

    /// <summary>When set, every update of a run row fails with this (uac-r2 pass 2 F1: the completion after Written).</summary>
    public Exception? RunUpdateFault { get; set; }

    /// <summary>How many times each sprk_event row was read by id through RetrieveAsync (uac-r2 pass 2 K2: one read per Task per lookup).</summary>
    public Dictionary<Guid, int> TaskReadCounts { get; } = new();

    /// <summary>Task rows whose by-id read (the confirmer lookup's currency check) faults with a timeout (uac-r2 F2-2).</summary>
    public HashSet<Guid> FaultingTaskReads { get; } = new();

    /// <summary>
    /// Runs once, on the SECOND read of the held item that asks for its due date (the service's read is the first, the writer's the second): a native change
    /// between the service's checks and the writer's (uac-r2 F2-1), so the writer refuses a row the service passed.
    /// </summary>
    public Action? OnWriterReadOfHeldItem { get; set; }

    private int _heldReadsWithDates;

    public ClosureRelease Release() =>
        new(CatalogOverride ?? Catalog, (key, version, member) => Members.TryGetValue((key, version, member), out var rule) ? rule : null,
            MembershipOverride ?? Membership, (key, version, member) => LoneRules.TryGetValue((key, version, member), out var lone) ? lone : null);

    /// <summary>The release's definition as <see cref="ClosureRelease.From"/> applies it: a member of any held version, else the rule at that version.</summary>
    private ReleaseMembership Membership(string ruleKey, int version, string memberKey) =>
        Members.Keys.Any(k => k.RuleKey == ruleKey && k.Member == memberKey) ? ReleaseMembership.BlockMember
        : RulesHeld.Contains((ruleKey, version)) ? ReleaseMembership.NotBlockMember
        : ReleaseMembership.RuleUnknown;

    /// <summary>The member key a CycleSchedule renewal Task carries (<c>CycleScheduleEvaluator</c>: <c>period:{n}/due</c>); no rule member of the release.</summary>
    internal const string RenewalMember = "period:3/due";

    /// <summary>
    /// An open CycleSchedule renewal Task (uac-r2 ruling on lone members): the executor writes its member key and intent key but no block id or
    /// closure group, because it is not a block member of its rule.
    /// </summary>
    public static Entity RenewalTask(Guid id, string member = RenewalMember)
    {
        var row = TaskRow(id, member);
        row.Attributes.Remove(EngineEventColumns.BlockId);
        row.Attributes.Remove(EngineEventColumns.ClosureGroup);
        return row.Sealed();
    }

    /// <summary>
    /// The service with production's own right source (task 408b B1) unless a test gives another, reading the small release and creating the completion
    /// Action as a claim only, unless a test gives its own release or creator.
    /// </summary>
    public ClosureService Service(ClosureRightSource? rightSource = null, ClosureRelease? release = null, IEngineEventCreator? creator = null) =>
        new(Dataverse.Object, Writer(), Enqueuer(creator), Runs(), Services(), ServiceLogger)
        {
            RightSource = rightSource ?? ClosureRight.Over(Dataverse.Object, ServiceLogger),
            ReleaseSource = _ => Task.FromResult<ClosureRelease?>(release ?? Release()),
            AfterWriteLimit = AfterWriteLimit,
            NoticeKinds = NoticeKinds,
        };

    /// <summary>Makes the source Action one a person recorded: none of the columns only the engine writes, and its right the link people set.</summary>
    public Entity PersonsAction(Guid? right = null)
    {
        var action = Rows[SourceAction];
        foreach (var column in EngineEventColumns.RequiredStamps.Concat([
                     EngineEventColumns.Source, EngineEventColumns.EngineRight, EngineEventColumns.EngineSeal, EngineEventColumns.IntentKey, EngineEventColumns.SourceAction,
                     EngineEventColumns.FieldProvenance,
                 ]))
            action.Attributes.Remove(column);
        action[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, right ?? Right);
        return action;
    }

    /// <summary>The service built without a right source: every close and confirm is refused before any write.</summary>
    public ClosureService UnwiredService() =>
        new(Dataverse.Object, Writer(), Enqueuer(), Runs(), Services(), ServiceLogger)
        {
            ReleaseSource = _ => Task.FromResult<ClosureRelease?>(Release()),
        };

    /// <summary>
    /// An open engine Task that closes alone: a block member of its own closure group (so no sibling is ever read as one), with its member in
    /// the release. The executor writes a member key on every Task it creates, so a lone Task is still a member.
    /// </summary>
    public Entity LoneTask(Guid id)
    {
        var member = "lone-" + id.ToString("N")[^4..];
        Members[(EventOutcomeTestData.RuleKey, 3, member)] =
            new ClosureMemberRule(ContentCloseMode.Quick, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);
        return TaskRow(id, member, group: member);
    }

    /// <summary>The CreateTask intent id the executor gives a Task of <paramref name="member"/> (rule version 3) under <paramref name="action"/>.</summary>
    internal static string IntentKeyOf(string member, Guid? action = null, string ruleKey = EventOutcomeTestData.RuleKey) =>
        IntentId.Compute((action ?? SourceAction).ToString("D"), ruleKey, 3, IntentKind.CreateTask, member);

    /// <summary>True: the creating run's plan also raises a renewal period, and was stored before <c>standingDecision</c> existed (task 405f).</summary>
    public bool PlanRaisesRenewal { get; set; }

    /// <summary>Adds a later run of the same Action and right (another pass) whose plan differs from the creating run's only by <c>standingDecision</c>; its plan hash.</summary>
    public string AddLaterRun(string standingDecision)
    {
        const string Pass = "a-later-pass";
        var id = RunRecorder.RunIdFor(SourceAction, Right, Pass);
        var row = RunRow(id, Pass, standingDecision);
        ConfirmRuns[id] = row;
        return RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!.PlanHash!;
    }

    /// <summary>The run row as the evaluation job writes it: job type 9, the run document with the plan and its hash, the application as writer.</summary>
    private Entity? RunRow() => RunExists ? RunRow(Run, EvaluateActionJobHandler.DefaultPassKey, null) : null;

    private Entity RunRow(Guid runId, string passKey, string? standingDecision)
    {
        var rule = new PlanRuleReference { RuleKey = EventOutcomeTestData.RuleKey, Version = 3, ContentHash = EventOutcomeTestData.ContentHash };
        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = SourceAction.ToString("D"), ActionTypeCode = EventOutcomeTestData.RenewalFiled },
            AsOf = new LocalDate(2027, 1, 2),
            Release = "2027.Q1-full-draft",
            EngineVersion = "engine-1",
            CalendarVersions = [],
            Intents = RenewalIntents(rule, standingDecision).Concat(PlanMembers.Select(m => (PlanIntent)new CreateTaskIntent
            {
                IntentId = IntentKeyOf(m.Member),
                MemberKey = m.Member,
                Gate = ConfirmGated.Contains(m.Member) ? ContentGate.Confirm : ContentGate.Auto,
                Trace = new DerivationTrace
                {
                    Rule = rule,
                    EffectiveDate = new LocalDate(2027, 1, 2),
                    Steps = [new TraceStep { Operator = "roll", Argument = "forward", Value = new LocalDate(2027, 3, 1) }],
                    Facts = [],
                    Authorities = [],
                },
                EventKind = PlanEventKind.Task,
                TypeCode = EventOutcomeTestData.RenewalTaskType,
                BlockId = Block,
                ClosureGroup = m.Group,
                DueDate = LocalDate.FromDateOnly(HeldDue),
                FinalDueDate = LocalDate.FromDateOnly(HeldBar),
                Assignees = m.Member == HeldMember ? HeldAssignees : null,
            })).ToList(),
            Diagnostics = [],
        };

        var state = new RulesRunState
        {
            RunId = runId,
            ActionEventId = SourceAction,
            RightId = Right,
            PassKey = passKey,
            AsOf = "2027-01-02",
            EvaluatedAt = "2027-01-02T09:00:00Z",
            Status = RulesRunStatus.Completed,
            PlanHash = PlanHashOverride ?? PlanJson.Hash(plan),
            PlanStored = PlanStored,
            SettingsVersion = RunSettingsVersion,
            FactSource = RunFactSource,
            RenewalInputs = RecordsOfRenewals(plan),
        };
        if (PlanStored)
        {
            using var document = System.Text.Json.JsonDocument.Parse(StoredPlanJson ?? System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(plan)));
            state.Plan = document.RootElement.Clone();
        }

        return new Entity(RunRecorder.RunEntity, runId)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)Sprk.Bff.Api.Models.ProcessingJobType.RulesEvaluation),
            [RunRecorder.ResultColumn] = state.Serialize(),
            ["createdby"] = new EntityReference("systemuser", RunCreator),
            ["modifiedby"] = new EntityReference("systemuser", RunModifier),
        };
    }

    /// <summary>The last term the plan's renewal period covers; null: the period itself.</summary>
    public int? RenewalThrough { get; set; }

    private IEnumerable<PlanIntent> RenewalIntents(PlanRuleReference rule, string? standingDecision) => !PlanRaisesRenewal ? [] :
    [
        new RaiseRenewalIntent
        {
            IntentId = IntentId.Compute(SourceAction.ToString("D"), rule, IntentKind.RaiseRenewal, "period:3"),
            MemberKey = "period:3",
            Gate = ContentGate.Auto,
            Trace = new DerivationTrace
            {
                Rule = rule,
                EffectiveDate = new LocalDate(2027, 1, 2),
                Steps = [new TraceStep { Operator = "roll", Argument = "forward", Value = new LocalDate(2027, 3, 1) }],
                Facts = [],
                Authorities = [],
            },
            PeriodNumber = 3,
            ThroughPeriodNumber = RenewalThrough,
            BasisDate = new LocalDate(2017, 3, 1),
            DueDate = LocalDate.FromDateOnly(HeldDue),
            StandingDecision = standingDecision,
        },
    ];

    public ClosureCaller Caller(Guid? person = null) => new(person ?? Person, Today, (id, _) =>
    {
        WriteChecks.Add(id);
        if (FaultingWriteChecks.Contains(id))
            return Task.FromException<bool>(new TaskCanceledException("the probe timed out"));
        return Task.FromResult(!NotWritable.Contains(id));
    });

    public static TaskCloseRequest Request(string outcome = "Completed", DateOnly? completedDate = null) => new(outcome, Right, completedDate);

    public int Status(Guid id) => Rows[id].GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)!.Value;

    public int? Outcome(Guid id) => Rows[id].GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value;

    /// <summary>
    /// An open engine Task of the block (origin Engine, the four stamps, the 403 renewal type, filed under the source Action), version 1, created by
    /// the engine with the CreateTask intent key of its member and the block's run id (uac-r2 409a K3).
    /// </summary>
    public static Entity TaskRow(
        Guid id, string member, int status = EventStatusCode.Open, string group = Group, Guid? creator = null, string? block = null, string? intentKey = null)
    {
        var row = EventOutcomeTestData.EngineRow(id,
            (CreateTaskHandler.TypeCodeColumn, EventOutcomeTestData.RenewalTaskType),
            (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, SourceAction)),
            (EngineEventColumns.IntentKey, intentKey ?? IntentKeyOf(member)),
            (EngineEventColumns.RunId, Run.ToString("D")),
            (EngineEventColumns.EngineRight, new EntityReference(EngineEventColumns.EngineRightTable, Right)), // task 411c R3: the creator's stamp
            (ClosureService.CreatedByColumn, new EntityReference("systemuser", creator ?? Engine)),
            (ClosureService.CreatedOnColumn, CreatedOn),
            (EngineEventColumns.BlockId, block ?? Block),
            (EngineEventColumns.MemberKey, member),
            (EngineEventColumns.ClosureGroup, group),
            (EventStateColumns.StatusCode, new OptionSetValue(status)),
            (EventStateColumns.StateCode, new OptionSetValue(EventStatusCode.GetStateCode(status))),
            ("versionnumber", 1L));
        row.RowVersion = "1";
        return row;
    }

    /// <summary>
    /// A held CreateTask item as the executor writes it at a Confirm gate (task 402 D2): engine-stamped, the CreateTask intent key of its member, the
    /// run id, Pending and Yellow, and nothing but its name ("Confirm: type (rule)"): no Task type, no dates, no assignee.
    /// </summary>
    public static Entity HeldRow(Guid id, string member, string group = HeldGroup)
    {
        var row = EventOutcomeTestData.EngineRow(id,
            (CreateTaskHandler.NameColumn, $"Confirm: {EventOutcomeTestData.RenewalTaskType} ({EventOutcomeTestData.RuleKey})"),
            (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, SourceAction)),
            (EngineEventColumns.IntentKey, IntentKeyOf(member)),
            (EngineEventColumns.RunId, Run.ToString("D")),
            (EngineEventColumns.EngineRight, new EntityReference(EngineEventColumns.EngineRightTable, Right)), // task 411c R3: the creator's stamp
            (ClosureService.CreatedByColumn, new EntityReference("systemuser", Engine)),
            (ClosureService.CreatedOnColumn, CreatedOn),
            (EngineEventColumns.BlockId, Block),
            (EngineEventColumns.MemberKey, member),
            (EngineEventColumns.ClosureGroup, group),
            (EngineEventColumns.ConfirmationState, new OptionSetValue((int)EngineConfirmationState.Pending)),
            (EngineEventColumns.ConfidenceBand, new OptionSetValue((int)EngineConfidenceBand.Yellow)),
            (EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Open)),
            (EventStateColumns.StateCode, new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Open))),
            ("versionnumber", 1L));
        row.RowVersion = "1";
        return row;
    }

    public static TaskConfirmRequest ConfirmRequest() => new(Right);

    /// <summary>Answers a read of many rows (<see cref="Many"/>) in place of the rig, or faults it; null: the rig answers.</summary>
    public Func<QueryExpression, Func<EntityCollection>, EntityCollection>? OnMany { get; set; }

    /// <summary>Task 405as: a read of rows by a list of ids or keys, or by more conditions than one value each, as Dataverse answers it.</summary>
    private EntityCollection Many(QueryExpression query)
    {
        var ofRuns = query.EntityName == RunRecorder.RunEntity;
        var found = (ofRuns ? ConfirmRuns.Values : Rows.Values.Concat(Claims.Rows.Select(c => RowOfClaim(c.Key, c.Value.Id)))).Where(r => Meets(r, query.Criteria));
        foreach (var order in query.Orders.Reverse())
            found = order.AttributeName == query.EntityName + "id" ? found.OrderBy(r => r.Id) : found.OrderBy(r => r.GetAttributeValue<DateTime>(order.AttributeName));
        return new EntityCollection((query.TopCount is { } most ? found.Take(most) : found).Select(r => r.To(query.ColumnSet)).ToList());
    }

    /// <summary>The row of a completion Action that <see cref="Claims"/> holds.</summary>
    private Entity RowOfClaim(string key, Guid id)
    {
        var row = CompletionAction(id);
        row[EngineEventColumns.IntentKey] = key;
        row[ClosureService.CreatedByColumn] = new EntityReference("systemuser", Claims.HoldersUnverified ? Forger : Engine);
        row["modifiedby"] = new EntityReference("systemuser", Claims.NotResumable ? Forger : Engine);
        return row.Sealed();
    }

    private EntityCollection Query(QueryExpression query)
    {
        if (query.EntityName is RunRecorder.RunEntity or EngineEventColumns.Table
            && (query.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.In || c.Operator == ConditionOperator.BeginsWith && Equals(c.Values.Single(), RunRecorder.CloseFinishNamePrefix))
                || query.EntityName == EngineEventColumns.Table && query.Criteria.Filters.Count > 0))
        {
            return OnMany is { } instead ? instead(query, () => Many(query)) : Many(query);
        }

        if (query.EntityName == RunRecorder.RunEntity
            && query.Criteria.Conditions.Concat(query.Criteria.Filters.SelectMany(f => f.Conditions)).Any(c => c.Operator is ConditionOperator.BeginsWith or ConditionOperator.DoesNotBeginWith))
        {
            var byId = query.Orders.Any(o => o.AttributeName == RunRecorder.RunEntity + "id");
            var met = ConfirmRuns.Values.Where(r => Meets(r, query.Criteria));
            var matching = (byId ? met.OrderBy(r => r.Id) : met.OrderBy(r => r.GetAttributeValue<DateTime>("modifiedon"))).Select(r => r.To(query.ColumnSet));
            return new EntityCollection((query.TopCount is { } most ? matching.Take(most) : matching).ToList());
        }

        if (query.EntityName == RunRecorder.RunEntity)
        {
            var name = query.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == RunRecorder.NameColumn)?.Values.Single();
            return new EntityCollection(ConfirmRuns.Values.Where(r => Equals(r.GetAttributeValue<string>(RunRecorder.NameColumn), name)).Select(r => r.To(query.ColumnSet)).ToList());
        }

        if (query.EntityName == "contact")
        {
            // Task 421's state query: the asked ids that are active; a removed person is left out only when the query asks for the marker to be empty.
            ContactQueries.Add(query);
            if (FailContactQueries)
                throw new TimeoutException("the contact state query timed out");
            var asked = query.Criteria.Conditions.Single(c => c.AttributeName == "contactid").Values.Cast<Guid>();
            var activeOnly = query.Criteria.Conditions.Any(c => c.AttributeName == "statecode" && c.Operator == ConditionOperator.Equal && Equals(c.Values.Single(), 0));
            var unmarkedOnly = query.Criteria.Conditions.Any(c =>
                c.AttributeName == ContactBindingDecision.ExternalAccessRemovedOnColumn && c.Operator == ConditionOperator.Null);
            return new EntityCollection([.. asked
                .Where(id => !activeOnly || !InactiveContacts.Contains(id))
                .Where(id => !unmarkedOnly || !RemovedContacts.Contains(id))
                .Select(id => new Entity("contact", id))]);
        }

        if (query.EntityName != EngineEventColumns.Table)
            return OtherTables?.Invoke(query) ?? new EntityCollection();

        if (query.Criteria.Conditions.Any(c => c.AttributeName == EngineEventColumns.BlockId))
        {
            BlockReads++;
            if (FailBlockReads)
                throw new TimeoutException("the block read timed out");
        }

        if (query.Criteria.Conditions.Any(c => c.AttributeName == $"{EngineEventColumns.Table}id" && c.Values.Single() is Guid held && held == HeldItem)
            && query.ColumnSet.Columns.Contains(EventStateColumns.DueDate) && ++_heldReadsWithDates == 2)
        {
            OnWriterReadOfHeldItem?.Invoke();
        }

        IEnumerable<Entity> found = Rows.Values;
        foreach (var condition in query.Criteria.Conditions)
        {
            var value = condition.Values.Single();
            if (condition.AttributeName == $"{EngineEventColumns.Table}id" && FaultingReads.Contains((Guid)value))
                throw new TimeoutException("the read timed out");
            if (condition.Operator == ConditionOperator.Like)
            {
                // A prefix LIKE only ("text%"), as the renewal completion intake asks (task 405b part 2).
                var prefix = ((string)value)[..^1];
                found = found.Where(r => r.GetAttributeValue<string>(condition.AttributeName)?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true);
                continue;
            }

            found = found.Where(r => condition.AttributeName == $"{EngineEventColumns.Table}id"
                ? r.Id == (Guid)value
                : r.GetAttributeValue<object>(condition.AttributeName) is EntityReference reference
                    ? Equals(reference.Id, value)
                    : Equals(r.GetAttributeValue<object>(condition.AttributeName), value));
        }

        var rows = found.Select(r => r.To(query.ColumnSet)).ToList();

        return new EntityCollection(query.TopCount is { } top ? rows.Take(top).ToList() : rows);
    }

    /// <summary>The conditions of a query of run rows, as Dataverse answers them.</summary>
    private static bool Meets(Entity row, FilterExpression filter)
    {
        bool Holds(ConditionExpression c)
        {
            var stored = c.AttributeName == row.LogicalName + "id" ? row.Id : row.GetAttributeValue<object>(c.AttributeName) switch { EntityReference r => r.Id, OptionSetValue o => o.Value, var other => other };
            if (c.Operator == ConditionOperator.In)
                return stored is not null && c.Values.Contains(stored);
            var asked = c.Values.SingleOrDefault();
            return c.Operator switch
            {
                ConditionOperator.Equal => Equals(stored, asked),
                ConditionOperator.NotEqual => stored is not null && !Equals(stored, asked),
                ConditionOperator.Null => stored is null,
                ConditionOperator.NotNull => stored is not null,
                ConditionOperator.LessThan => stored is DateTime at && at < (DateTime)asked!,
                ConditionOperator.GreaterEqual => stored is DateTime at && at >= (DateTime)asked!,
                ConditionOperator.GreaterThan => stored is Guid id && id.CompareTo((Guid)asked!) > 0,
                ConditionOperator.BeginsWith => stored is string text && text.StartsWith((string)asked!, StringComparison.OrdinalIgnoreCase),
                ConditionOperator.DoesNotBeginWith => stored is string text && !text.StartsWith((string)asked!, StringComparison.OrdinalIgnoreCase),
                _ => throw new NotSupportedException(c.Operator.ToString()),
            };
        }

        var parts = filter.Conditions.Select(Holds).Concat(filter.Filters.Select(f => Meets(row, f)));
        return filter.FilterOperator == LogicalOperator.And ? parts.All(p => p) : parts.Any(p => p);
    }

    /// <summary>
    /// One <c>ExecuteTransaction</c> over event rows and closure records: every request is a version-conditional update, and one that does not apply rolls
    /// all of them back, with the fault <c>ExecuteTransactionAsync</c> throws for it.
    /// </summary>
    private async Task TransactionWrite(IReadOnlyList<OrganizationRequest> requests, CancellationToken ct)
    {
        OnWriting?.Invoke();
        ct.ThrowIfCancellationRequested();
        if (BeforeTransaction is { } between)
        {
            BeforeTransaction = null;
            await between();
        }

        ChangesBeforeTheWrite();
        var targets = requests.Cast<UpdateRequest>().Select(u => u.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches
            ? u.Target
            : throw new InvalidOperationException("the rig takes conditional updates only")).ToList();
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var stored = target.LogicalName == RunRecorder.RunEntity ? ConfirmRuns.GetValueOrDefault(target.Id) : Rows.GetValueOrDefault(target.Id);
            if (stored is null)
                throw Failed(i, unchecked((int)0x80040217), $"{target.LogicalName} With Id = {target.Id:D} Does Not Exist");
            if (stored.RowVersion != target.RowVersion)
                throw Failed(i, DataverseServiceClientImpl.ConcurrencyVersionMismatch, "ConcurrencyVersionMismatch");
        }

        Transactions++;
        Writes.Add(targets.Where(t => t.LogicalName == EngineEventColumns.Table).Select(t => (t.Id, t.Attributes.ToDictionary(a => a.Key, a => a.Value))).ToList());
        foreach (var target in targets)
        {
            var isRun = target.LogicalName == RunRecorder.RunEntity;
            var stored = isRun ? ConfirmRuns[target.Id] : Rows[target.Id];
            foreach (var (column, value) in target.Attributes)
                stored[column] = value;
            if (isRun)
                stored["modifiedon"] = Time.GetUtcNow().UtcDateTime;
            if (isRun)
                stored.RowVersion = (long.Parse(stored.RowVersion) + 1).ToString();
            else
                Written(stored);
        }

        AfterTheWrite();

        static DataverseTransactionException Failed(int index, int code, string message) => new(message, index, outcomeUnknown: false,
            new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = code, Message = message }, message));
    }

    private void ChangesBeforeTheWrite()
    {
        if (ChangeBeforeWrite is { } moved)
        {
            ChangeBeforeWrite = null;
            Bump(Rows[moved]);
        }

        if (DeleteBeforeWrite is { } deleted)
        {
            DeleteBeforeWrite = null;
            Rows.TryRemove(deleted, out _);
        }
    }

    private Task BulkWrite(List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates, CancellationToken ct)
    {
        OnWriting?.Invoke();
        ct.ThrowIfCancellationRequested();
        ChangesBeforeTheWrite();

        // A row that is gone fails the whole transaction as Dataverse does (the by-id "does not exist" fault, 0x80040217 in text).
        if (updates.FirstOrDefault(u => !Rows.ContainsKey(u.id)) is { id: var missing } && missing != Guid.Empty)
            return Task.FromException(new InvalidOperationException($"sprk_event With Ids = {missing:D} Does Not Exist"));

        // All-or-nothing, as ExecuteTransaction: one row not at its version rolls every update back.
        if (updates.Any(u => !Rows.TryGetValue(u.id, out var row) || row.GetAttributeValue<long>("versionnumber") != u.rowVersion))
            return Task.FromException(new DBConcurrencyException("ConcurrencyVersionMismatch"));

        Writes.Add(updates.Select(u => (u.id, u.fields)).ToList());
        foreach (var (id, fields, _) in updates)
        {
            foreach (var (column, value) in fields)
                Rows[id][column] = value;
            Written(Rows[id]);
        }

        AfterTheWrite();
        return Task.CompletedTask;
    }

    private void AfterTheWrite()
    {
        if (RepointAfterWrite is { } repoint)
        {
            RepointAfterWrite = null;
            Repoint(repoint.Task, repoint.Action, repoint.Member);
        }

        OnWritten?.Invoke();
    }

    /// <summary>Task 409c: another engine Action, which exists and which the caller may change unless a test takes it away.</summary>
    public Guid AddOtherAction()
    {
        var other = Guid.Parse("40900000-0000-4000-8000-0000000001a2");
        Rows[other] = CompletionAction(other);
        return other;
    }

    /// <summary>
    /// A completion Action as <see cref="CompletionActionEnqueuer"/> has it created (task 405h): its key, type code and base date, the link to the Action it
    /// came from, that Action's id in its provenance, and the seal of all of them.
    /// </summary>
    private static Entity CompletionAction(Guid id) => EventOutcomeTestData.EngineRow(id,
        (CreateTaskHandler.TypeCodeColumn, EventOutcomeTestData.RenewalFiled),
        (EngineEventColumns.BaseDate, new DateTime(2027, 1, 2)),
        (EngineEventColumns.IntentKey, $"sha256:{id:N}"),
        (EngineEventColumns.EngineRight, new EntityReference(EngineEventColumns.EngineRightTable, Right)),
        (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, SourceOfTheAction)),
        (EngineEventColumns.FieldProvenance, Execution.SourceDeletedTestData.Provenance(SourceOfTheAction)),
        (ClosureService.CreatedByColumn, new EntityReference("systemuser", Engine)));

    /// <summary>
    /// Task 409c: natively re-points a Task to <paramref name="action"/>, with that Action's own intent key and, for a block member, its block id.
    /// </summary>
    public void Repoint(Guid task, Guid action, string member)
    {
        Rows[task][EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, action);
        Rows[task][EngineEventColumns.IntentKey] = IntentKeyOf(member, action);
        if (Rows[task].Contains(EngineEventColumns.BlockId))
            Rows[task][EngineEventColumns.BlockId] = BlockKeys.BlockId(action.ToString("D"), EventOutcomeTestData.RuleKey, 3);
        Bump(Rows[task]);
    }

    /// <summary>What Dataverse sets when the application writes an event row.</summary>
    private void Written(Entity row)
    {
        row["modifiedon"] = Time.GetUtcNow().UtcDateTime;
        row["modifiedby"] = new EntityReference("systemuser", Engine);
        Bump(row);
    }

    private static void Bump(Entity row)
    {
        var next = row.GetAttributeValue<long>("versionnumber") + 1;
        row["versionnumber"] = next;
        row.RowVersion = next.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Entity Clone(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var (key, value) in source.Attributes)
            copy[key] = value;
        return copy;
    }

    /// <summary>The <c>sprk_event_intentkey</c> alternate key in memory (task 403's test double).</summary>
    internal sealed class ClaimStore : IEngineEventCreator
    {
        public ConcurrentDictionary<string, (Guid Id, Guid Run, EngineEventCreate Create)> Rows { get; } = new();

        /// <summary>While set, the create answers Unavailable before any claim (an outage before the completion Action exists).</summary>
        public bool FailCreates { get; set; }

        /// <summary>While set, the create is refused with this code before any claim (task 409c).</summary>
        public string? RefuseCreatesWith { get; set; }

        /// <summary>While set, a verified holder is not resumed: somebody changed it since.</summary>
        public bool NotResumable { get; set; }

        /// <summary>While set, a held claim's holder is not verified (a person created it).</summary>
        public bool HoldersUnverified { get; set; }

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            EngineEventCreator.BodyOf(route, create);
            if (FailCreates)
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Unavailable, null));
            if (RefuseCreatesWith is { } code)
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Refused, null, code));
            var id = Guid.NewGuid();
            return Task.FromResult(Rows.TryAdd(create.IntentKey, (id, route.RunId, create))
                ? new EngineEventCreateResult(EngineEventCreateOutcome.Created, id)
                : new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = !HoldersUnverified, Resumable = !HoldersUnverified && !NotResumable } : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) => Task.FromResult(false);
    }
}
