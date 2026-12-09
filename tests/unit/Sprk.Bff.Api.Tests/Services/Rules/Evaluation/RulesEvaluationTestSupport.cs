using System.Collections.Concurrent;
using System.Data;
using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>An in-memory <c>IGenericEntityService</c> for the Action and run rows: create, update and retrieve by id, every call recorded.</summary>
internal sealed class RunRowsFake
{
    public RunRowsFake()
    {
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
                    return Task.FromException<Guid>(new InvalidOperationException("Cannot insert duplicate key"));
                }

                Rows[entity.Id] = Clone(entity);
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

                Apply(row, fields);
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

                Apply(row, fields);
                Versions[id]++;
                return Task.CompletedTask;
            });
    }

    public Mock<IGenericEntityService> Mock { get; } = new();

    public IGenericEntityService Service => Mock.Object;

    public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();

    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>The row versions (<c>versionnumber</c>); every write bumps one.</summary>
    public ConcurrentDictionary<Guid, long> Versions { get; } = new();

    /// <summary>Runs once, just before the next conditional update compares versions: another delivery writing in between.</summary>
    public Action? BeforeConditionalUpdate { get; set; }

    /// <summary>Another delivery's write: sets <paramref name="fields"/> on the row and bumps its version.</summary>
    public void ForeignWrite(Guid id, Dictionary<string, object> fields)
    {
        Apply(Rows[id], fields);
        Versions[id]++;
    }

    private static void Apply(Entity row, Dictionary<string, object> fields)
    {
        foreach (var (column, value) in fields)
        {
            row[column] = value is DBNull ? null : value;
        }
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

    public static async Task<EvaluationRig> CreateAsync(bool importRelease = true)
    {
        var rig = new EvaluationRig(new RulesStoreRig());
        if (importRelease)
        {
            (await rig.Store.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        }

        return rig;
    }

    public RunRecorder Recorder => new(Rows.Service, Owners.Object, Time, NullLogger<RunRecorder>.Instance);

    public EvaluateActionJobHandler Handler(IServiceProvider? services = null)
    {
        var provider = services ?? new ServiceCollection()
            .AddSingleton(Rows.Service)
            .AddSingleton(Recorder)
            .AddSingleton(Store.Store)
            .AddSingleton(Facts)
            .AddSingleton<IPlanExecutor>(Executor)
            .BuildServiceProvider();
        return new EvaluateActionJobHandler(provider, Time, NullLogger<EvaluateActionJobHandler>.Instance);
    }

    public static JobContract Job(EvaluateActionPayload payload, int deliveryCount = 1)
    {
        var job = EvaluateActionJobHandler.CreateJob(payload, "corr-401");
        job.DeliveryCount = deliveryCount;
        return job;
    }

    public async Task<JobOutcome> RunAsync(EvaluateActionPayload payload, int deliveryCount = 1) =>
        await Handler().ProcessAsync(Job(payload, deliveryCount), CancellationToken.None);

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
            .Select(t => t.Code)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The first (fixture, trigger) pair whose plan has <paramref name="predicate"/>, found with the engine directly; null if none.</summary>
    public async Task<(string Fixture, string Trigger)?> FindAsync(Func<OutcomePlan, bool> predicate)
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

            foreach (var trigger in await TriggerCodesAsync())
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
