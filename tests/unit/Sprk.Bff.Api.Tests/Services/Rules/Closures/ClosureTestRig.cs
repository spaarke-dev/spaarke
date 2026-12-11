using System.Collections.Concurrent;
using System.Data;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 409a: an in-memory <c>sprk_event</c> table behind the REAL <see cref="EngineEventWriter"/> (its all-or-nothing
/// conditional write modelled with row versions), the REAL <see cref="CompletionActionEnqueuer"/> over an in-memory alternate-key claim store, and
/// a small release (the task 403 test catalog and one block rule). "Nothing written" is a count of conditional writes and of changed rows.
/// </summary>
internal sealed class ClosureTestRig
{
    internal static readonly Guid Right = Guid.Parse("40900000-0000-4000-8000-0000000000f1");
    internal static readonly Guid SourceAction = Guid.Parse("40900000-0000-4000-8000-000000000100");
    internal static readonly Guid Person = Guid.Parse("40900000-0000-4000-8000-000000000001");
    internal static readonly Guid TaskA = Guid.Parse("40900000-0000-4000-8000-0000000000a1");
    internal static readonly Guid SiblingB = Guid.Parse("40900000-0000-4000-8000-0000000000b1");
    internal static readonly Guid ClosedSiblingC = Guid.Parse("40900000-0000-4000-8000-0000000000c1");
    internal static readonly Guid OtherGroupD = Guid.Parse("40900000-0000-4000-8000-0000000000d1");
    internal static readonly DateOnly Today = new(2027, 1, 20);

    internal const string Block = "block-renewal-1";
    internal const string Group = "respond";
    internal const string MemberA = "renewal";
    internal const string MemberB = "grace";

    public ClosureTestRig()
    {
        Members[(EventOutcomeTestData.RuleKey, 3, MemberA)] = new ClosureMemberRule(ContentCloseMode.Quick, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);
        Members[(EventOutcomeTestData.RuleKey, 3, MemberB)] = new ClosureMemberRule(ContentCloseMode.Quick, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);

        Rows[TaskA] = TaskRow(TaskA, MemberA);
        Rows[SiblingB] = TaskRow(SiblingB, MemberB);
        Rows[ClosedSiblingC] = TaskRow(ClosedSiblingC, MemberB, EventStatusCode.Completed);
        Rows[OtherGroupD] = TaskRow(OtherGroupD, MemberB, group: "other");

        Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns<QueryExpression, CancellationToken>((query, _) => Task.FromResult(Query(query)));
        Dataverse.Setup(d => d.BulkUpdateIfRowVersionsMatchAsync(EngineEventColumns.Table, It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
            .Returns<string, List<(Guid id, Dictionary<string, object> fields, long rowVersion)>, CancellationToken>((_, updates, _) => BulkWrite(updates));

        var options = new Mock<IOptions<ServiceBusOptions>>();
        options.Setup(o => o.Value).Returns(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        Jobs = new Mock<JobSubmissionService>(MockBehavior.Strict, options.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns<JobContract, CancellationToken>((job, _) =>
            {
                if (FailJobs)
                    return Task.FromException(new ServiceBusException("queue down", ServiceBusFailureReason.ServiceCommunicationProblem));
                Submitted.Add(job);
                return Task.CompletedTask;
            });
    }

    public Mock<IGenericEntityService> Dataverse { get; } = new();

    public Mock<JobSubmissionService> Jobs { get; }

    public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();

    public Dictionary<(string RuleKey, int Version, string Member), ClosureMemberRule> Members { get; } = new();

    public List<List<(Guid Id, Dictionary<string, object> Fields)>> Writes { get; } = [];

    public List<JobContract> Submitted { get; } = [];

    public ClaimStore Claims { get; } = new();

    /// <summary>When set, the next bulk write finds this row changed (the row version moved) and throws as Dataverse does.</summary>
    public Guid? ChangeBeforeWrite { get; set; }

    public bool FailJobs { get; set; }

    /// <summary>The rows the caller may not write (the sibling check answers false); <see cref="FaultingWriteChecks"/> throw instead.</summary>
    public HashSet<Guid> NotWritable { get; } = [];

    public HashSet<Guid> FaultingWriteChecks { get; } = [];

    public List<Guid> WriteChecks { get; } = [];

    public EngineEventWriter Writer() => new(Dataverse.Object, FailClosedManualValueGuard.Instance, NullLogger<EngineEventWriter>.Instance);

    public CompletionActionEnqueuer Enqueuer() => new(Dataverse.Object, Claims, Jobs.Object, NullLogger<CompletionActionEnqueuer>.Instance);

    public ClosureRelease Release() =>
        new(EventOutcomeTestData.Catalog(), (key, version, member) => Members.TryGetValue((key, version, member), out var rule) ? rule : null);

    /// <summary>The service with the test seams set: the server "knows" the right named is the Action's, and reads the small release.</summary>
    public ClosureService Service(ActionRightSource? rightSource = null) =>
        new(Dataverse.Object, Writer(), Enqueuer(), new ServiceCollection().BuildServiceProvider(), NullLogger<ClosureService>.Instance)
        {
            RightSource = rightSource ?? KnownRight,
            ReleaseSource = _ => Task.FromResult<ClosureRelease?>(Release()),
        };

    /// <summary>The service as production builds it: no right source (decision B2), so every close is refused before any write.</summary>
    public ClosureService ProductionService() =>
        new(Dataverse.Object, Writer(), Enqueuer(), new ServiceCollection().BuildServiceProvider(), NullLogger<ClosureService>.Instance)
        {
            ReleaseSource = _ => Task.FromResult<ClosureRelease?>(Release()),
        };

    public static readonly ActionRightSource KnownRight = (_, _, _) => Task.FromResult(ActionRightCheck.Matches);

    public ClosureCaller Caller() => new(Person, Today, (id, _) =>
    {
        WriteChecks.Add(id);
        if (FaultingWriteChecks.Contains(id))
            return Task.FromException<bool>(new TaskCanceledException("the probe timed out"));
        return Task.FromResult(!NotWritable.Contains(id));
    });

    public static TaskCloseRequest Request(string outcome = "Completed", DateOnly? completedDate = null) => new(outcome, Right, completedDate);

    public int Status(Guid id) => Rows[id].GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)!.Value;

    public int? Outcome(Guid id) => Rows[id].GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value;

    /// <summary>An open engine Task of the block (origin Engine, the four stamps, the 403 renewal type, filed under the source Action), version 1.</summary>
    public static Entity TaskRow(Guid id, string member, int status = EventStatusCode.Open, string group = Group)
    {
        var row = EventOutcomeTestData.EngineRow(id,
            (CreateTaskHandler.TypeCodeColumn, EventOutcomeTestData.RenewalTaskType),
            (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, SourceAction)),
            (EngineEventColumns.BlockId, Block),
            (EngineEventColumns.MemberKey, member),
            (EngineEventColumns.ClosureGroup, group),
            (EventStateColumns.StatusCode, new OptionSetValue(status)),
            (EventStateColumns.StateCode, new OptionSetValue(EventStatusCode.GetStateCode(status))),
            ("versionnumber", 1L));
        row.RowVersion = "1";
        return row;
    }

    private EntityCollection Query(QueryExpression query)
    {
        if (query.EntityName != EngineEventColumns.Table)
            return new EntityCollection();

        IEnumerable<Entity> found = Rows.Values;
        foreach (var condition in query.Criteria.Conditions)
        {
            var value = condition.Values.Single();
            found = found.Where(r => condition.AttributeName == $"{EngineEventColumns.Table}id"
                ? r.Id == (Guid)value
                : Equals(r.GetAttributeValue<object>(condition.AttributeName), value));
        }

        return new EntityCollection(found.Select(Clone).ToList());
    }

    private Task BulkWrite(List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates)
    {
        if (ChangeBeforeWrite is { } moved)
        {
            ChangeBeforeWrite = null;
            Bump(Rows[moved]);
        }

        // All-or-nothing, as ExecuteTransaction: one row not at its version rolls every update back.
        if (updates.Any(u => !Rows.TryGetValue(u.id, out var row) || row.GetAttributeValue<long>("versionnumber") != u.rowVersion))
            return Task.FromException(new DBConcurrencyException("ConcurrencyVersionMismatch"));

        Writes.Add(updates.Select(u => (u.id, u.fields)).ToList());
        foreach (var (id, fields, _) in updates)
        {
            foreach (var (column, value) in fields)
                Rows[id][column] = value;
            Bump(Rows[id]);
        }

        return Task.CompletedTask;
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

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            EngineEventCreator.BodyOf(route, create);
            var id = Guid.NewGuid();
            return Task.FromResult(Rows.TryAdd(create.IntentKey, (id, route.RunId, create))
                ? new EngineEventCreateResult(EngineEventCreateOutcome.Created, id)
                : new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) => Task.FromResult(false);
    }
}
