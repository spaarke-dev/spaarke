using System.ServiceModel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;

/// <summary>
/// spaarke-rules-engine-r1 task 405an: a docket in memory for the read of what hangs on an Action and the marks of its delete. It answers reads by id and the rows under a
/// source Action with the columns that were asked for only, as Dataverse does, and whether an evaluation of an Action is running. Nothing else is asked of it: another query throws.
/// </summary>
internal sealed class DeletionDocket
{
    internal const string FeePaid = SourceDeletedTestData.FeePaid;
    internal static readonly Guid App = Guid.Parse("405a4000-0000-4000-8000-0000000000ee");
    internal static readonly Guid Person = Guid.Parse("405a4000-0000-4000-8000-000000000001");
    internal static readonly Guid Right = Guid.Parse("405a4000-0000-4000-8000-0000000000f1");
    internal static readonly Guid Team = Guid.Parse("405a4000-0000-4000-8000-0000000000aa");

    /// <summary>The Actions of a chain of three periods: IP's, which raised period 1, and the completion Actions of periods 1 and 2.</summary>
    internal static readonly Guid First = Guid.Parse("405a4000-0000-4000-8000-0000000000a1");
    internal static readonly Guid Second = Guid.Parse("405a4000-0000-4000-8000-0000000000a2");
    internal static readonly Guid Third = Guid.Parse("405a4000-0000-4000-8000-0000000000a3");

    /// <summary>The docket's clock.</summary>
    internal static readonly DateTimeOffset Now = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private int _next;

    public DeletionDocket()
    {
        Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        Dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) => ReadFault is { } fault ? Task.FromException<Entity>(fault)
                : Rows.TryGetValue(id, out var row) && row.LogicalName == table ? Task.FromResult(Project(row, columns))
                : Task.FromException<Entity>(NotFound()));
        Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => QueryFault is { } fault ? Task.FromException<EntityCollection>(fault) : Task.FromResult(Answer(query)));
    }

    public Mock<IGenericEntityService> Dataverse { get; } = new(MockBehavior.Strict);

    public Dictionary<Guid, Entity> Rows { get; } = [];

    public Exception? ReadFault { get; set; }

    public Exception? QueryFault { get; set; }

    /// <summary>Runs after the rows under these Actions were answered: what happens in Dataverse between two reads.</summary>
    public Action<IReadOnlyList<Guid>>? AfterRowsOf { get; set; }

    public bool MoreRecords { get; set; }

    public int Teams { get; set; } = 1;

    public int BusinessUnits { get; set; } = 1;

    public ActionDeletion Deletion() => new(
        Dataverse.Object, new ConfigurationBuilder().Build(), new FakeTimeProvider(Now), NullLogger<ActionDeletion>.Instance);

    public Task<ActionDeletionRead> ReadAsync(Guid? action = null) => Deletion().ReadAsync(action ?? First, CancellationToken.None);

    /// <summary>Applies the parts as their transactions would: the marks are written by the application, and the Actions and their rows go.</summary>
    public void Apply(ActionDeletionRead read, ActionDeletionPreparation prepared)
    {
        foreach (var part in prepared.Parts!)
        {
            foreach (var request in part.Requests)
                Rows.Add(request.Target.Id, Written(request.Target));
            var node = read.Later.Append(read.Chosen!).Single(n => n.Id == part.ActionId);
            foreach (var id in node.Rows.Select(r => r.Id).Append(node.Id))
                Rows.Remove(id);
            foreach (var kept in Rows.Values.Where(r => SourceOf(r) == node.Id))
                kept[EngineEventColumns.SourceAction] = null; // Dataverse empties the link
        }
    }

    /// <summary>A run of <paramref name="action"/>'s evaluation, last written <paramref name="minutesAgo"/>.</summary>
    public Entity AddRun(Guid action, ProcessingJobStatus status, double minutesAgo, ProcessingJobType type = ProcessingJobType.RulesEvaluation)
    {
        var id = Guid.NewGuid();
        return Rows[id] = new Entity(RunRecorder.RunEntity, id)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)type),
            [RunRecorder.StatusColumn] = new OptionSetValue((int)status),
            [RunRecorder.PayloadColumn] = $"{RunRecorder.PayloadPrefixOf(action)},\"rightId\":\"{Right:D}\"}}",
            [RunRecorder.ModifiedOnColumn] = Now.UtcDateTime.AddMinutes(-minutesAgo),
        };
    }

    /// <summary>A create as it is read back.</summary>
    internal static Entity Written(Entity row, Guid? by = null)
    {
        row["createdby"] = row["modifiedby"] = new EntityReference("systemuser", by ?? App);
        return row;
    }

    internal static Guid? SourceOf(Entity row) => row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id;

    /// <summary>IP's Action, which raised period 1, with that period's Tasks and claim; the completion Actions of periods 1 and 2 with theirs.</summary>
    public DeletionDocket ThreePeriods()
    {
        Rows[First] = new Entity(EngineEventColumns.Table, First)
        {
            [CreateTaskHandler.TypeCodeColumn] = "US.PAT.GRANTED",
            [EngineEventColumns.BaseDate] = new DateTime(2022, 1, 15),
            [EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", Right),
            ["createdby"] = new EntityReference("systemuser", App),
            ["versionnumber"] = 11L,
        };
        AddPeriod(First, 1, paid: true);
        AddCompletion(Second, First, 1);
        AddPeriod(Second, 2, paid: true);
        AddCompletion(Third, Second, 2);
        AddPeriod(Third, 3, paid: false);
        return this;
    }

    public void AddPeriod(Guid source, int period, bool paid)
    {
        AddTask(source, CycleMemberKeys.Of(period, "due"), paid ? EventStatusCode.Completed : EventStatusCode.Open, paid ? ContentCompletionOutcome.Completed : null);
        AddTask(source, CycleMemberKeys.Of(period, "instruction"), paid ? EventStatusCode.Closed : EventStatusCode.Open, paid ? ContentCompletionOutcome.NotApplicable : null);
        AddClaim(source, period);
    }

    public Entity AddCompletion(Guid id, Guid source, int period, string? key = null, string? provenance = "") => Add(EventOutcomeTestData.EngineRow(id,
        (CreateTaskHandler.TypeCodeColumn, FeePaid),
        (EngineEventColumns.BaseDate, new DateTime(2022 + (4 * period), 1, 15)),
        (EngineEventColumns.IntentKey, key ?? CompletionActionKey.For(Right, FeePaid, period)),
        (EngineEventColumns.RunId, OutcomeOf(source, period, key).RunId!.Value.ToString("D")),
        (EngineEventColumns.FieldProvenance, provenance is "" ? SourceDeletedTestData.Provenance(source) : provenance)), source, EventStatusCode.Completed);

    /// <summary>What <see cref="AddCompletion"/>'s Action recorded: its key, its source Action and its recorder's run.</summary>
    internal static ActionDeletionOutcome OutcomeOf(Guid source, int period, string? key = null)
    {
        var own = key ?? CompletionActionKey.For(Right, FeePaid, period);
        return new ActionDeletionOutcome(own, source, CompletionActionKey.RunIdFor(own, "the Task of period " + period));
    }

    public Entity AddTask(Guid source, string member, int status = EventStatusCode.Open, ContentCompletionOutcome? outcome = null) => Add(EventOutcomeTestData.EngineRow(
        NextId(),
        (CreateTaskHandler.TypeCodeColumn, "PAT.MAINT.FEE"),
        (EngineEventColumns.MemberKey, member),
        (EngineEventColumns.IntentKey, IntentId.Compute(source.ToString("D"), EventOutcomeTestData.RuleKey, 3, IntentKind.CreateTask, member)),
        (EngineEventColumns.CompletionOutcome, outcome is { } o ? new OptionSetValue(CompletionOutcomeChoice.Of(o)) : null)), source, status);

    public Entity AddClaim(Guid source, int period) => Add(EventOutcomeTestData.EngineRow(
        NextId(),
        (EngineEventColumns.MemberKey, CycleMemberKeys.Of(period)),
        (EngineEventColumns.IntentKey, IntentId.Compute(source.ToString("D"), EventOutcomeTestData.RuleKey, 3, IntentKind.RaiseRenewal, CycleMemberKeys.Of(period)))),
        source, EventStatusCode.Open);

    /// <summary>Stores <paramref name="row"/> as the engine made it, about <see cref="Right"/> and under <paramref name="source"/>.</summary>
    public Entity Add(Entity row, Guid source, int status = EventStatusCode.Open)
    {
        row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, source);
        row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Right);
        row[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateActive);
        row[EventStateColumns.StatusCode] = new OptionSetValue(status);
        row["createdby"] = new EntityReference("systemuser", App);
        row["versionnumber"] = 100L + _next++;
        return Rows[row.Id] = row.Sealed();
    }

    public Guid NextId() => Guid.Parse($"405a4000-0000-4000-8000-{0xb00000 + _next:x12}");

    internal static FaultException<OrganizationServiceFault> NotFound() => new(new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" });

    private EntityCollection Answer(QueryExpression query)
    {
        if (query.EntityName is "businessunit" or "team")
        {
            var count = query.EntityName == "team" ? Teams : BusinessUnits;
            return new EntityCollection(Enumerable.Range(0, count).Select(i => new Entity(query.EntityName, i == 0 ? Team : Guid.NewGuid())).ToList());
        }

        if (query.EntityName == RunRecorder.RunEntity)
            return new EntityCollection(Rows.Values.Where(r => r.LogicalName == RunRecorder.RunEntity && Matches(r, query.Criteria)).Take(query.TopCount!.Value).ToList());

        var condition = query.Criteria.Conditions.Single();
        if (query.EntityName != EngineEventColumns.Table || condition.AttributeName != EngineEventColumns.SourceAction || condition.Operator != ConditionOperator.In)
            throw new InvalidOperationException("The docket is asked for the rows under a source Action only.");
        var found = Rows.Values.Where(r => SourceOf(r) is { } source && condition.Values.Contains(source));
        var answer = new EntityCollection(found.Take(query.TopCount ?? int.MaxValue).Select(r => Project(r, [.. query.ColumnSet.Columns])).ToList()) { MoreRecords = MoreRecords };
        AfterRowsOf?.Invoke([.. condition.Values.Cast<Guid>()]);
        return answer;
    }

    /// <summary>The conditions of the question whether an evaluation is running, and no other.</summary>
    internal static bool Matches(Entity row, FilterExpression filter)
    {
        var results = filter.Conditions.Select(c => c.Operator switch
        {
            ConditionOperator.Equal => row.GetAttributeValue<OptionSetValue>(c.AttributeName)?.Value == (int)c.Values.Single(),
            ConditionOperator.GreaterEqual => row.GetAttributeValue<DateTime?>(c.AttributeName) >= (DateTime)c.Values.Single(),
            ConditionOperator.BeginsWith => row.GetAttributeValue<string>(c.AttributeName)?.StartsWith((string)c.Values.Single(), StringComparison.Ordinal) == true,
            _ => throw new InvalidOperationException($"The docket does not model {c.Operator}."),
        }).Concat(filter.Filters.Select(f => Matches(row, f)));
        return filter.FilterOperator == LogicalOperator.Or ? results.Any(r => r) : results.All(r => r);
    }

    private static Entity Project(Entity row, string[] columns)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns.Where(row.Contains))
            copy[column] = row[column];
        return copy;
    }
}
