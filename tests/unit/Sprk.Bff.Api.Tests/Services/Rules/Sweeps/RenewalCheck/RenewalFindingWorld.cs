using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405m: the worlds of the renewal check with writes of <c>sprk_event</c>. A create and a conditional update are applied as Dataverse applies them; any other write is a
/// fault of the test. The people and their access are <see cref="MissWorld"/>'s; the after-create step is the real one over the same rows.
/// </summary>
internal sealed class RenewalFindingWorld
{
    internal static readonly Guid Matter = Guid.Parse("405a0000-0000-4000-8000-00000000d001");
    internal static readonly Guid OtherMatter = Guid.Parse("405a0000-0000-4000-8000-00000000d002");
    internal static readonly Guid Project = Guid.Parse("405a0000-0000-4000-8000-00000000d003");
    internal static readonly Guid Family = Guid.Parse("405a0000-0000-4000-8000-00000000d004");
    internal static readonly LocalDate Today = LocalDate.FromDateTime(RenewalCheckServiceWorld.Day1.UtcDateTime);

    private static readonly IReadOnlySet<string> Regarding = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingipright", "sprk_regardingipfamily", "sprk_matterid", "sprk_projectid", "sprk_familyid",
    };

    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);

    internal RenewalFindingWorld(RenewalCheckServiceWorld world)
    {
        World = world;
        var stored = world.Stored;
        _entities.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Rights.App);
        _entities.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) => stored.Dataverse.RetrieveMultipleAsync(query, ct));
        _entities.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken ct) =>
            {
                if (table == "sprk_matter")
                    BeforeMatterRead?.Invoke();
                if (table == IpRenewalPeriodWriter.RightTable && columns.Contains("sprk_familyid") && FamilyFault is { } fault)
                    return System.Threading.Tasks.Task.FromException<Entity>(fault);
                return stored.Dataverse.RetrieveAsync(table, id, columns, ct);
            });
        _entities.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).Returns((Entity row, CancellationToken _) => Create(row));
        _entities.Setup(d => d.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) => Transact(requests));
        _entities.Setup(d => d.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> values, CancellationToken _) => Stamp(table, id, values));
        _entities.Setup(d => d.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string _, Dictionary<string, object> values, CancellationToken _) => Stamp(table, id, values));
        stored.Table(IpRenewalPeriodWriter.RightTable)[Rights.RightA]["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family);
        NameParalegal(MissWorld.ParalegalContact);
    }

    internal static async Task<RenewalFindingWorld> CreateAsync() => new(await RenewalCheckServiceWorld.CreateAsync());

    internal RenewalCheckServiceWorld World { get; }

    internal Rights Stored => World.Stored;

    internal MissWorld People { get; } = new();

    internal RecordOwnershipResolverDouble Ownership { get; } = new();

    internal IpRenewalsOptions Renewals { get; } = new() { Enabled = true };

    internal IGenericEntityService Dataverse => _entities.Object;

    /// <summary>The creates and updates of an event, as they were sent.</summary>
    internal List<Entity> Sent { get; } = [];

    /// <summary>What the after-create step wrote.</summary>
    internal List<string> Stamped { get; } = [];

    /// <summary>Thrown in place of a write of an event; it is not applied.</summary>
    internal Exception? WriteFault { get; set; }

    /// <summary>Thrown by the read of the right's own family column.</summary>
    internal Exception? FamilyFault { get; set; }

    /// <summary>Runs just before a write of an event: another writer.</summary>
    internal Action? BeforeWrite { get; set; }

    /// <summary>Runs just before the matter is read, which is after the Task was read and before it is written.</summary>
    internal Action? BeforeMatterRead { get; set; }

    /// <summary>The Task of right A in a generation; null when it is not there.</summary>
    internal Entity? Task(int generation = 1) => Stored.Events.GetValueOrDefault(RenewalFindingTasks.TaskIdOf(Rights.RightA, generation));

    internal Entity TheTask => Task()!;

    internal string Text => TheTask.GetAttributeValue<string>("sprk_description");

    internal int Status => TheTask.GetAttributeValue<OptionSetValue>("statuscode").Value;

    internal Guid? AssignedTo => TheTask.GetAttributeValue<EntityReference>("sprk_assignedto")?.Id;

    internal Entity Right => Stored.Table(IpRenewalPeriodWriter.RightTable)[Rights.RightA];

    /// <summary>Right A has a matter whose Assigned Paralegal 1 is <paramref name="contact"/>.</summary>
    internal void NameParalegal(Guid? contact, Guid? matter = null)
    {
        Right["sprk_matterid"] = new EntityReference("sprk_matter", matter ?? Matter);
        Stored.Table("sprk_matter")[matter ?? Matter] = new Entity("sprk_matter", matter ?? Matter)
        {
            ["sprk_assignedparalegal1"] = contact is { } named ? new EntityReference("contact", named) : null,
        };
    }

    /// <summary>A change of the Task by a person, or by the application when <paramref name="by"/> says so.</summary>
    internal void Change(string column, object? value, Guid? by = null)
    {
        var row = TheTask;
        row[column] = value;
        row["modifiedby"] = new EntityReference("systemuser", by ?? Rights.Person);
        row.RowVersion = (long.Parse(row.RowVersion, CultureInfo.InvariantCulture) + 1000).ToString(CultureInfo.InvariantCulture);
    }

    internal void Close(int status)
    {
        Change("statuscode", new OptionSetValue(status));
        Change("statecode", new OptionSetValue(EventStatusCode.GetStateCode(status)));
        if (status == EventStatusCode.Completed)
            Change("sprk_completeddate", new DateTime(2026, 12, 9));
    }

    internal RenewalFindingTasks Tasks() => new(
        Dataverse, World.Table.Store, Assignee(), Ownership, new CoreAncestorAfterWriteRestamp(new CoreAncestorRestamper(
            Dataverse, new CoreAncestorResolver(Dataverse, (_, _) => System.Threading.Tasks.Task.FromResult(Regarding), NullLogger<CoreAncestorResolver>.Instance),
            NullLogger<CoreAncestorRestamper>.Instance)),
        Options.Create(Renewals), World.Clock, Stored.Log.For<RenewalFindingTasks>());

    internal RenewalFindingAssignee Assignee()
    {
        var access = People.Access();
        var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => access).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        return new RenewalFindingAssignee(Dataverse, AssignedAccessTestDoubles.Representation(People.Links, People.ContactStore.Object), People.Identities.Object, scopes,
            Stored.Log.For<RenewalFindingAssignee>());
    }

    internal async Task<RenewalCheckTick> TickAsync(bool raise = true) =>
        new(Stored.Release, World.Identity, await Stored.SealAsync(), FactCaller.ForBackgroundRun(), World.Clock.GetUtcNow()) { FindingTasks = raise ? Tasks() : null };

    /// <summary>The step alone, for right A, on the day <paramref name="day"/> days after the first one, with these lines to show.</summary>
    internal Task<RenewalPassCounts> KeepAsync(int day, params RenewalFindingLine[] lines) => KeepAsync(day, notChecked: false, lines);

    internal async Task<RenewalPassCounts> KeepAsync(int day, bool notChecked, params RenewalFindingLine[] lines)
    {
        World.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(day));
        var work = new RenewalFindingWork(Rights.RightA, () => lines, await World.RowsAsync(), Today.PlusDays(day)) { NotChecked = notChecked };
        return await Tasks().KeepAsync(work, await TickAsync(), default);
    }

    /// <summary>A pass of the real service, in Raise unless told otherwise, <paramref name="day"/> days after the first one.</summary>
    internal async Task<RenewalPageResult> PassAsync(int day = 0, bool raise = true)
    {
        World.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(day));
        Stored.PlannerClock.SetUtcNow(World.Clock.GetUtcNow());
        return await new RenewalCheckService(World.Table.Store, Stored.Reader(), World.Clock, Stored.Log.For<RenewalCheckService>())
            .CheckPageAsync([Rights.RightA], await TickAsync(raise), default);
    }

    internal async Task<RenewalFindingTaskRow?> KeptAsync() => (await World.RowsAsync()).FindingTask(Rights.RightA);

    /// <summary>The stored lines, as period, member and the day a quiet one comes back.</summary>
    internal async Task<IReadOnlyList<(int?, string?, LocalDate?)>> LinesAsync() =>
        [.. (await World.RowsAsync()).FindingLines(Rights.RightA).Select(l => (l.Period, l.Member, l.QuietUntil)).OrderBy(l => l.Period).ThenBy(l => l.Member, StringComparer.Ordinal)];

    /// <summary>Every column of an event as text.</summary>
    internal static string Bytes(Entity row) =>
        string.Join('\n', row.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={RenewalCheckWorld.Text(a.Value)}"));

    private async Task<Guid> Create(Entity row)
    {
        await Before(row);
        if (Stored.Events.ContainsKey(row.Id))
            throw RenewalCheckWorld.Fault(RenewalCheckWorld.DuplicateRow);
        var copy = new Entity(row.LogicalName, row.Id);
        copy.Attributes.AddRange(row.Attributes);
        copy["createdon"] = World.Clock.GetUtcNow().UtcDateTime;
        Stored.Put(copy);
        return row.Id;
    }

    private async Task Transact(IReadOnlyList<OrganizationRequest> requests)
    {
        var update = (UpdateRequest)requests.Single();
        await Before(update.Target);
        if (update.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches)
            throw new InvalidOperationException("An update of an event that is not conditional.");
        if (!Stored.Events.TryGetValue(update.Target.Id, out var row))
            throw RenewalCheckWorld.Fault(RenewalCheckWorld.NoSuchRow);
        if (row.RowVersion != update.Target.RowVersion)
            throw RenewalCheckWorld.Fault(RenewalCheckWorld.VersionMismatch);
        foreach (var (column, value) in update.Target.Attributes)
            row[column] = value;
        row.RowVersion = (long.Parse(row.RowVersion, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
    }

    private Task Before(Entity row)
    {
        if (row.LogicalName != EngineEventColumns.Table)
            throw new InvalidOperationException($"A write of {row.LogicalName}.");
        BeforeWrite?.Invoke();
        if (WriteFault is { } fault)
            throw fault;
        Sent.Add(row);
        return System.Threading.Tasks.Task.CompletedTask;
    }

    private Task Stamp(string table, Guid id, Dictionary<string, object> values)
    {
        foreach (var (column, value) in values)
        {
            Stamped.Add(column);
            Stored.Table(table)[id][column] = value;
        }

        return System.Threading.Tasks.Task.CompletedTask;
    }
}
