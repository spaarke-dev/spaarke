using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Finance.Files;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>Change sets for the tests: distinct, valid items built from an index.</summary>
internal static class ChangeSets
{
    public static readonly Guid RunId = Guid.Parse("413a2000-0000-4000-8000-000000000001");
    public static readonly Guid SourceAction = Guid.Parse("413a2000-0000-4000-8000-0000000000a1");

    public static ChangeSetMatchKey Key(int i) => new(SourceAction, "US-PAT-OA-3MO", "member-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static string IntentFor(int i) =>
        IntentId.Compute(SourceAction.ToString("D"), "US-PAT-OA-3MO", 2, IntentKind.CreateTask, "member-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static Guid TaskId(int i) => new($"7a5c0000-0000-4000-8000-{i:D12}");

    public static ChangeSetItem Changed(int i, string column = "sprk_duedate") =>
        ChangeSetItem.Changed(TaskId(i), column, new DateOnly(2027, 1, 4), new DateOnly(2027, 2, 4), Key(i), IntentFor(i));

    /// <summary><paramref name="count"/> changed items, one Task each.</summary>
    public static RecalculationChangeSet OfChanged(int count, Guid? runId = null) =>
        new(runId ?? RunId, Enumerable.Range(1, count).Select(i => Changed(i)).ToList());

    /// <summary>A mixed change set: two date changes on one Task, one on another, one created and one superseded Task.</summary>
    public static RecalculationChangeSet Mixed(Guid? runId = null) => new(runId ?? RunId,
    [
        Changed(1, EventStateColumns.DueDate),
        ChangeSetItem.Changed(TaskId(1), EngineEventColumns.FinalDueDate, null, new DateOnly(2027, 3, 1), Key(1), IntentFor(1)),
        Changed(2, EngineEventColumns.BaseDate),
        ChangeSetItem.Created(Key(3), IntentFor(3), new DateOnly(2027, 5, 6)),
        ChangeSetItem.Superseded(TaskId(4), Key(4)),
    ])
    {
        UnchangedCount = 11,
        HeldCount = 2,
        ErrorCount = 1,
    };
}

/// <summary>
/// An in-memory Dataverse for <c>sprk_rulesimulation</c> rows (create, update, and the by-id query the store asks), over a strict Moq
/// <see cref="IGenericEntityService"/>; every call is recorded.
/// </summary>
internal sealed class RuleSimulationFake
{
    public RuleSimulationFake()
    {
        Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) =>
            {
                Calls.Enqueue("query " + q.EntityName);
                var id = q.Criteria.Conditions.Single(c => c.AttributeName == q.EntityName + "id").Values.OfType<Guid>().Single();
                var found = Rows.TryGetValue(id, out var row) && row.LogicalName == q.EntityName ? new[] { Copy(row) } : [];
                return Task.FromResult(new EntityCollection(found.ToList()));
            });
        Mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) =>
            {
                Calls.Enqueue($"create {entity.LogicalName} {entity.Id}");
                if (Rows.ContainsKey(entity.Id))
                    return Task.FromException<Guid>(new InvalidOperationException("duplicate key"));
                Rows[entity.Id] = Copy(entity);
                return Task.FromResult(entity.Id);
            });
        Mock.Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
            {
                Calls.Enqueue($"update {table} {id}");
                var row = Rows[id];
                foreach (var (column, value) in fields)
                    row[column] = value;
                return Task.CompletedTask;
            });
    }

    public Mock<IGenericEntityService> Mock { get; } = new(MockBehavior.Strict);

    public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();

    public ConcurrentQueue<string> Calls { get; } = new();

    public int Writes => Calls.Count(c => c.StartsWith("create", StringComparison.Ordinal) || c.StartsWith("update", StringComparison.Ordinal));

    private static Entity Copy(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id);
        foreach (var (column, value) in source.Attributes)
            copy[column] = value;
        return copy;
    }
}

/// <summary>The store over the real <c>StoredFileService</c> (in-memory blobs and file rows, scanning off) and an in-memory simulation table.</summary>
internal sealed class ChangeSetStoreRig
{
    public static readonly Guid ActingUser = Guid.Parse("a1c70000-0000-4000-8000-000000000413");
    public static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 30, 0, TimeSpan.Zero);

    public ChangeSetStoreRig(bool configured = true)
    {
        Files = new StoredFileRig(malwareScanningEnabled: false, configured: configured);
        Store = new ChangeSetStore(Rows.Mock.Object, Files.Service, Files.Owners.Object, new FakeTimeProvider(Now), NullLogger<ChangeSetStore>.Instance);
    }

    public StoredFileRig Files { get; }

    public RuleSimulationFake Rows { get; } = new();

    public ChangeSetStore Store { get; }

    public Task<ChangeSetSaveResult> SaveAsync(RecalculationChangeSet changeSet, Guid? requestedBy = null) =>
        Store.SaveAsync(changeSet, requestedBy ?? ActingUser, CancellationToken.None);

    /// <summary>Every stored byte: the report blobs as text.</summary>
    public IReadOnlyList<string> BlobTexts() =>
        Files.Gateway.Names.Select(n => System.Text.Encoding.UTF8.GetString(Files.Gateway.Get(n.Container, n.Name)!.Content)).ToList();

    /// <summary>True when nothing at all was written or asked: no row, no owner question, no blob, no file row.</summary>
    public bool NothingStored =>
        Rows.Rows.IsEmpty && Rows.Writes == 0 && Files.OwnerContexts.Count == 0 && Files.Gateway.Names.Count == 0 && Files.Dataverse.Rows.IsEmpty;
}
