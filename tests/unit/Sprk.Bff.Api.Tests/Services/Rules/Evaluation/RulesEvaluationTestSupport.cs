using System.Collections.Concurrent;
using System.Data;
using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// An in-memory <c>IGenericEntityService</c> for the Action and run rows: create, update and retrieve by id, every call recorded. Every write
/// through the service is stamped as Dataverse does (<c>createdby</c>/<c>modifiedby</c> = the application, <see cref="AppIdentity"/>, which
/// <c>GetCurrentIdentityIdAsync</c> answers); <see cref="PersonCreate"/> and <see cref="PersonWrite"/> are a team member's own writes.
/// </summary>
internal sealed class RunRowsFake
{
    /// <summary>The BFF's own systemuser.</summary>
    public static readonly Guid AppIdentity = Guid.Parse("a99a0000-0000-4000-8000-000000000401");

    /// <summary>A member of the Action's owning team, writing directly in Dataverse.</summary>
    public static readonly Guid Person = Guid.Parse("bee00000-0000-4000-8000-000000000401");

    public RunRowsFake()
    {
        Mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => Identity);
        Mock.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] _, CancellationToken _) =>
            {
                Calls.Enqueue($"retrieve {table}");
                return Rows.TryGetValue(id, out var row) && row.LogicalName == table
                    ? Task.FromResult(Versioned(Clone(row), id))
                    : Task.FromException<Entity>(NotFound());
            });
        Mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) =>
            {
                Calls.Enqueue($"create {entity.LogicalName}");
                if (Rows.ContainsKey(entity.Id))
                {
                    return Task.FromException<Guid>(new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = Sprk.Bff.Api.Services.Notifications.OutboxService.DuplicateRowFault, Message = "Cannot insert duplicate key" }));
                }

                Rows[entity.Id] = Stamp(Clone(entity), Identity, created: true);
                Versions[entity.Id] = 1;
                return Task.FromResult(entity.Id);
            });
        Mock.Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
            {
                Calls.Enqueue($"update {table}");
                if (!Rows.TryGetValue(id, out var row))
                {
                    return Task.FromException(NotFound());
                }

                Stamp(Apply(row, fields), Identity);
                Versions[id]++;
                return Task.CompletedTask;
            });
        Mock.Setup(e => e.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                Calls.Enqueue($"conditional {table}");
                if (BeforeConditionalUpdate is { } hook)
                {
                    BeforeConditionalUpdate = null;
                    hook();
                }

                if (!Rows.TryGetValue(id, out var row))
                {
                    return Task.FromException(NotFound());
                }

                if (Versions[id].ToString(System.Globalization.CultureInfo.InvariantCulture) != version)
                {
                    return Task.FromException(new DBConcurrencyException("version mismatch"));
                }

                Stamp(Apply(row, fields), Identity);
                Versions[id]++;
                return Task.CompletedTask;
            });

        Mock.Setup(e => e.GetColumnMetadataAsync(RunRecorder.RunEntity, It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(ReasonColumn()));

        // Task 411c R3 S3: the engine open-block reader's two reads (engine rows by sprk_engineright; creating Actions by id), answered from the
        // rows held here, one page. Not recorded in Calls. A test's own RetrieveMultipleAsync setup made later takes precedence.
        Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsOpenBlockRead(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                Interlocked.Increment(ref _openBlockReads);
                var matched = Rows.Values.Where(r => r.LogicalName == EngineEventColumns.Table && query.Criteria.Conditions.All(c => Satisfies(r, c)))
                    .OrderBy(r => r.Id).Select(Clone).ToList();
                return Task.FromResult(new EntityCollection(matched) { MoreRecords = false });
            });

        // Task 408b-2: the search of the choice rows (what a person left out). Not recorded in Calls either.
        Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTaskChoiceRead(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(TaskChoicesFor(query)));
    }

    /// <summary>Whether <paramref name="query"/> is <see cref="RunRecorder.FindTaskChoicesAsync"/>'s.</summary>
    internal static bool IsTaskChoiceRead(QueryExpression query) =>
        query.EntityName == RunRecorder.RunEntity && TaskChoiceNames(query).Any();

    private static IEnumerable<string> TaskChoiceNames(QueryExpression query) => query.Criteria.Filters.SelectMany(f => f.Conditions)
        .Where(c => c is { AttributeName: RunRecorder.NameColumn, Operator: ConditionOperator.BeginsWith }).Select(c => (string)c.Values[0])
        .Where(name => name.StartsWith(RunRecorder.TaskChoiceNamePrefix, StringComparison.Ordinal));

    /// <summary>The rows a page of the choice search gives, when it is to be another number than the query asks for.</summary>
    public int? TaskChoicePageSize { get; set; }

    /// <summary>The choice rows <paramref name="query"/> finds, page by page, as Dataverse gives them: by the start of the name, and by who created them.</summary>
    internal EntityCollection TaskChoicesFor(QueryExpression query)
    {
        var app = (Guid)query.Criteria.Conditions.Single(c => c is { AttributeName: RunRecorder.CreatedByColumn, Operator: ConditionOperator.Equal }).Values[0];
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == RunRecorder.CreatedOnBehalfByColumn && c.Operator == ConditionOperator.Null);
        var found = Rows.Values
            .Where(r => r.LogicalName == RunRecorder.RunEntity && r.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id == app
                        && r.GetAttributeValue<EntityReference>(RunRecorder.CreatedOnBehalfByColumn) is null
                        && TaskChoiceNames(query).Any(name => (r.GetAttributeValue<string>(RunRecorder.NameColumn) ?? "").StartsWith(name, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.Id).Select(Clone).ToList();
        var size = TaskChoicePageSize ?? query.PageInfo.Count;
        return new EntityCollection(found.Skip((query.PageInfo.PageNumber - 1) * size).Take(size).ToList()) { MoreRecords = query.PageInfo.PageNumber * size < found.Count, PagingCookie = "c" };
    }

    /// <summary>The application every read and write runs as; a test that shares rows with another rig sets that one's.</summary>
    public Guid Identity { get; set; } = AppIdentity;

    /// <summary>What the metadata of the run table says about the column of the reasons (task 408b-2).</summary>
    public Func<IReadOnlyDictionary<string, ColumnMetadata>> ReasonColumn { get; set; } = () => Reasons(true);

    /// <summary>The metadata with that column, field-secured as given; null for a table without it.</summary>
    internal static IReadOnlyDictionary<string, ColumnMetadata> Reasons(bool? secured) => secured is not { } isSecured
        ? new Dictionary<string, ColumnMetadata>()
        : new Dictionary<string, ColumnMetadata> { [TaskChoiceReasons.Column] = new(TaskChoiceReasons.Column, "Memo", true, isSecured, TaskChoiceReasons.MaxLength) };

    private int _openBlockReads;

    /// <summary>How many open-block reads (either query) were answered.</summary>
    public int OpenBlockReads => Volatile.Read(ref _openBlockReads);

    private static bool IsOpenBlockRead(QueryExpression query) =>
        query.EntityName == EngineEventColumns.Table
        && query.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.In && c.AttributeName is EngineEventColumns.EngineRight or "sprk_eventid");

    private static bool Satisfies(Entity row, ConditionExpression condition) => (condition.Operator, condition.AttributeName) switch
    {
        (ConditionOperator.NotNull, _) => row.Attributes.TryGetValue(condition.AttributeName, out var value) && value is not null,
        (_, "sprk_eventid") => condition.Values.Contains(row.Id),
        _ => row.GetAttributeValue<EntityReference>(condition.AttributeName) is { } reference && condition.Values.Contains(reference.Id),
    };

    public Mock<IGenericEntityService> Mock { get; } = new();

    public IGenericEntityService Service => Mock.Object;

    public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();

    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>The row versions (<c>versionnumber</c>); every write bumps one.</summary>
    public ConcurrentDictionary<Guid, long> Versions { get; } = new();

    /// <summary>Runs once, just before the next conditional update compares versions: another delivery writing in between.</summary>
    public Action? BeforeConditionalUpdate { get; set; }

    /// <summary>Another delivery's write (the application's own): sets <paramref name="fields"/> on the row and bumps its version.</summary>
    public void ForeignWrite(Guid id, Dictionary<string, object> fields)
    {
        Stamp(Apply(Rows[id], fields), Identity);
        Versions[id]++;
    }

    /// <summary>A team member's direct Dataverse update (Write at Basic depth): <c>modifiedby</c> becomes <see cref="Person"/>.</summary>
    public void PersonWrite(Guid id, Dictionary<string, object> fields)
    {
        Stamp(Apply(Rows[id], fields), Person);
        Versions[id]++;
    }

    /// <summary>A team member's direct Dataverse create (Create at Basic depth): <c>createdby</c> and <c>modifiedby</c> are <see cref="Person"/>.</summary>
    public void PersonCreate(Entity row)
    {
        Rows[row.Id] = Stamp(row, Person, created: true);
        Versions[row.Id] = 1;
    }

    private static Entity Apply(Entity row, Dictionary<string, object> fields)
    {
        foreach (var (column, value) in fields)
        {
            row[column] = value is DBNull ? null : value;
        }

        return row;
    }

    private static Entity Stamp(Entity row, Guid by, bool created = false)
    {
        if (created)
        {
            row["createdby"] = new EntityReference("systemuser", by);
        }

        row["modifiedby"] = new EntityReference("systemuser", by);
        return row;
    }

    private Entity Versioned(Entity copy, Guid id)
    {
        if (Versions.TryGetValue(id, out var version))
        {
            copy["versionnumber"] = version;
        }

        return copy;
    }

    public IReadOnlyList<Entity> Runs => Rows.Values.Where(r => r.LogicalName == RunRecorder.RunEntity).ToList();

    public int Creates => Calls.Count(c => c.StartsWith("create", StringComparison.Ordinal));

    public Entity AddAction(Guid id, string? typeCode, DateTime? baseDate)
    {
        var row = new Entity(RunRecorder.ActionEntity, id);
        if (typeCode is not null)
        {
            row["sprk_eventtypecode"] = typeCode;
        }

        if (baseDate is not null)
        {
            row["sprk_basedate"] = baseDate;
        }

        Rows[id] = row;
        Versions[id] = 1;
        return row;
    }

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling A): the job reads the right from the Action itself. Test convenience: an Action the test left with no right
    /// and no engine claim (<see cref="EvaluateActionJobHandler.ClaimsEngine"/>) becomes a person's Action about <paramref name="rightId"/>
    /// (its <c>sprk_regardingipright</c>). An Action that is absent, already names a right, or claims to be the engine's is left as the test made
    /// it, so the ruling's must-fire tests see exactly their own rows.
    /// </summary>
    public void LinkRight(Guid actionId, Guid rightId)
    {
        if (Rows.TryGetValue(actionId, out var row) && row.LogicalName == RunRecorder.ActionEntity
            && !row.Contains(EngineEventRegardingLock.RightColumn) && !EvaluateActionJobHandler.ClaimsEngine(row))
        {
            row[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", rightId);
        }
    }

    private static Entity Clone(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id);
        foreach (var (key, value) in source.Attributes)
        {
            if (value is not null)
            {
                copy[key] = value;
            }
        }

        return copy;
    }

    private static FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> NotFound() =>
        new(new Microsoft.Xrm.Sdk.OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" });
}

/// <summary>
/// Task 411c-3: the real <see cref="ActionPlanEvaluator"/> over <paramref name="entities"/>, for the completion enqueuer's K-1 check (a person's
/// source Action's trusted right). Its run search goes to the same store; the release store is never read on that path.
/// </summary>
internal static class TrustedRightTestSupport
{
    public static ActionPlanEvaluator Over(IGenericEntityService entities) => new(
        entities,
        new RunRecorder(entities, Mock.Of<IRecordOwnershipResolver>(), TimeProvider.System, NullLogger<RunRecorder>.Instance),
        new RuleStore(entities, null!, null!, NullLogger<RuleStore>.Instance),
        TimeProvider.System,
        new RenewalInputsDouble(entities),
        NullLogger<ActionPlanEvaluator>.Instance);
}

/// <summary>An executor that records what it was given and answers as configured.</summary>
internal sealed class RecordingExecutor : IPlanExecutor
{
    public List<PlanExecutionRequest> Requests { get; } = [];

    public PlanExecutionResult Result { get; set; } = new(PlanExecutionState.Executed);

    public Exception? Throws { get; set; }

    public Task<PlanExecutionResult> ExecuteAsync(PlanExecutionRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        return Throws is { } ex ? Task.FromException<PlanExecutionResult>(ex) : Task.FromResult(Result);
    }
}

/// <summary>A fact resolver that answers one thing and records the requests.</summary>
internal sealed class StubFactResolver(Func<FactRequest, FactResolution> answer) : IFactResolver
{
    public List<FactRequest> Requests { get; } = [];

    public Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(answer(request));
    }
}

/// <summary>
/// The evaluation job over the real committed release (<c>2027.Q1-draft</c>, imported through the real store), the golden fact fixtures,
/// an in-memory Action and run table, a recording executor and a controllable clock. Only the clock, the tables, the owner resolver and
/// the executor are test doubles.
/// </summary>
internal sealed class EvaluationRig
{
    public static readonly Guid TeamId = Guid.Parse("7e000000-0000-4000-8000-000000000401");
    public static readonly Guid ActionId = Guid.Parse("a0000000-0000-4000-8000-000000000401");

    private EvaluationRig(RulesStoreRig store)
    {
        Store = store;
        Time = store.Time;
        Owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => OwnerAnswer);
    }

    public RulesStoreRig Store { get; }

    public FakeTimeProvider Time { get; }

    public RunRowsFake Rows { get; } = new();

    public Mock<IRecordOwnershipResolver> Owners { get; } = new();

    public RecordOwnerResolution OwnerAnswer { get; set; } = RecordOwnerResolution.Owned(TeamId);

    public RecordingExecutor Executor { get; } = new();

    public IFactResolver Facts { get; set; } = new FixtureFactResolver(RulesFactTestSupport.Options(), RulesFactTestSupport.Environment());

    /// <summary>More services for the handler of <see cref="Handler"/>, beside the rig's own.</summary>
    public Action<IServiceCollection>? MoreServices { get; set; }

    public static async Task<EvaluationRig> CreateAsync(bool importRelease = true, (byte[] Bundle, byte[] Manifest)? release = null)
    {
        var rig = new EvaluationRig(new RulesStoreRig());
        if (importRelease)
        {
            (await (release is { } files ? rig.Store.ImportAsync(files.Bundle, files.Manifest) : rig.Store.ImportAsync())).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        }

        return rig;
    }

    public RunRecorder Recorder => new(Rows.Service, Owners.Object, Time, NullLogger<RunRecorder>.Instance);

    public EvaluateActionJobHandler Handler(IServiceProvider? services = null, ILogger<EvaluateActionJobHandler>? logger = null)
    {
        var own = new ServiceCollection()
            .AddSingleton(Rows.Service)
            .AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(Rows.Service))
            .AddSingleton(Recorder)
            .AddSingleton(Store.Store)
            .AddSingleton(Facts)
            .AddSingleton<IPlanExecutor>(Executor);
        MoreServices?.Invoke(own);
        return new EvaluateActionJobHandler(services ?? own.BuildServiceProvider(), Time, logger ?? NullLogger<EvaluateActionJobHandler>.Instance);
    }

    public static JobContract Job(EvaluateActionPayload payload, int deliveryCount = 1)
    {
        var job = EvaluateActionJobHandler.CreateJob(payload, "corr-401");
        job.DeliveryCount = deliveryCount;
        return job;
    }

    /// <summary>The job for <paramref name="payload"/>, with its Action linked to the payload's right as a person's (<see cref="RunRowsFake.LinkRight"/>).</summary>
    public JobContract JobFor(EvaluateActionPayload payload, int deliveryCount = 1)
    {
        Rows.LinkRight(payload.ActionEventId, payload.RightId);
        return Job(payload, deliveryCount);
    }

    public async Task<JobOutcome> RunAsync(EvaluateActionPayload payload, int deliveryCount = 1) =>
        await Handler().ProcessAsync(JobFor(payload, deliveryCount), CancellationToken.None);

    public RulesRunState StoredState(Guid runId) =>
        RulesRunState.TryParse(Rows.Rows[runId].GetAttributeValue<string>(RunRecorder.ResultColumn))!;

    public static Guid RunId(EvaluateActionPayload payload) =>
        RunRecorder.RunIdFor(payload.ActionEventId, payload.RightId, payload.PassKey ?? EvaluateActionJobHandler.DefaultPassKey);

    /// <summary>The distinct action-type triggers of the committed release.</summary>
    public async Task<IReadOnlyList<string>> TriggerCodesAsync()
    {
        var load = await Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        return load.Index!.Content.Rules
            .Select(r => r.Document.Match.Trigger)
            .OfType<ActionTypeTrigger>()
            .SelectMany(t => t.Codes)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The first (fixture, trigger) pair whose plan has <paramref name="predicate"/>, found with the engine directly; null if none. <paramref name="triggers"/>: the triggers looked at, or every one.</summary>
    public async Task<(string Fixture, string Trigger)?> FindAsync(Func<OutcomePlan, bool> predicate, Func<string, bool>? triggers = null)
    {
        var load = await Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        var content = load.Index!.Content;
        var asOf = new LocalDate(2026, 12, 9);
        foreach (var fixture in RulesFactTestSupport.FixtureNames())
        {
            var snapshot = (await Facts.ResolveAsync(RulesFactTestSupport.Request(RulesFactTestSupport.RightIdOf(fixture), FactCaller.ForBackgroundRun()))).Snapshot;
            if (snapshot is null)
            {
                continue;
            }

            foreach (var trigger in (await TriggerCodesAsync()).Where(triggers ?? (_ => true)))
            {
                var plan = Evaluator.Evaluate(new EvaluationContext
                {
                    Action = new EvaluationAction { ActionId = ActionId.ToString("D"), TypeCode = trigger, BaseDate = asOf },
                    Facts = snapshot.Facts,
                    Rules = content.Rules,
                    Calendars = content.Calendars,
                    Parameters = content.Parameters,
                    Catalog = content.Catalog,
                    Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
                    AsOf = asOf,
                    CalendarKnownAt = Instant.FromUtc(2026, 12, 9, 12, 0),
                });
                if (predicate(plan))
                {
                    return (fixture, trigger);
                }
            }
        }

        return null;
    }
}
