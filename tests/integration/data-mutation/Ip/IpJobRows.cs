using System.Data;
using System.Globalization;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// The application's <c>sprk_processingjob</c> rows and the Secure Record owner team, as the IP store meets them: a create stamps this
/// application as creator and modifier and refuses an id that is taken (0x80040237), as Dataverse does. An update is conditional on the version.
/// </summary>
internal sealed class IpJobRows
{
    public const string Table = "sprk_processingjob";
    public static readonly Guid Team = Guid.Parse("0b430000-0000-4000-8000-0000000000c1");
    private static readonly Guid Unit = Guid.Parse("0b430000-0000-4000-8000-0000000000c2");
    private readonly Lock _gate = new();

    public IpJobRows(Mock<IGenericEntityService> app, Guid application)
    {
        Application = application;
        app.Setup(a => a.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "businessunit"), It.IsAny<CancellationToken>()))
            .Returns(() => TeamReadFault is { } fault ? Task.FromException<EntityCollection>(fault) : Task.FromResult(Rows("businessunit", Units)));
        app.Setup(a => a.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "team"), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(Rows("team", Teams)));
        app.Setup(a => a.CreateAsync(It.Is<Entity>(e => e.LogicalName == Table), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) =>
            {
                BeforeCreate?.Invoke(row);
                if (CreateFault is { } fault)
                    return Task.FromException<Guid>(fault);
                Store(row);
                Order.Add("row");
                return Task.FromResult(row.Id);
            });
        app.Setup(a => a.RetrieveAsync(Table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] _, CancellationToken token) =>
            {
                Reads.Add((id, token));
                if (ReadAnswer is { } scripted)
                    return scripted();
                lock (_gate)
                {
                    return Stored.TryGetValue(id, out var row)
                        ? Task.FromResult(row)
                        : Task.FromException<Entity>(Fault(unchecked((int)0x80040217)));
                }
            });
        app.Setup(a => a.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == Table), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => ListFault is { } fault
                ? Task.FromException<EntityCollection>(fault)
                : Task.FromResult(Page(query)));
        app.Setup(a => a.UpdateIfRowVersionMatchesAsync(Table, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                var row = Stored[id];
                if (version != Convert.ToString(row["versionnumber"], CultureInfo.InvariantCulture))
                    throw new DBConcurrencyException("ConcurrencyVersionMismatch");
                Updates.Add((id, fields));
                foreach (var (column, value) in fields)
                    row[column] = value;
                row["modifiedby"] = new EntityReference("systemuser", Application);
                row["versionnumber"] = (long)row["versionnumber"] + 1;
                return AfterUpdate?.Invoke(fields) is { } reported ? Task.FromException(reported) : Task.CompletedTask;
            });
        app.Setup(a => a.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => Application);
    }

    public static IConfiguration Configuration { get; } = new ConfigurationBuilder().Build();

    public Guid Application { get; set; }

    public List<Guid> Units { get; } = [Unit];

    public List<Guid> Teams { get; } = [Team];

    /// <summary>The team can't be read: thrown by its first read.</summary>
    public Exception? TeamReadFault { get; set; }

    /// <summary>Runs before a create of a row on its own: what someone else does at that moment.</summary>
    public Action<Entity>? BeforeCreate { get; set; }

    /// <summary>Thrown by every create of a row on its own; nothing is stored.</summary>
    public Exception? CreateFault { get; set; }

    public Dictionary<Guid, Entity> Stored { get; } = [];

    /// <summary>When a row is created.</summary>
    public Func<DateTime> Now { get; set; } = () => new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>Every update that was stored, in order.</summary>
    public List<(Guid Id, Dictionary<string, object> Fields)> Updates { get; } = [];

    /// <summary>What a stored update reports in place of success, or null. The client's second send of a write that landed reports a version conflict.</summary>
    public Func<Dictionary<string, object>, Exception?>? AfterUpdate { get; set; }

    /// <summary>Every read of one row by its id, with the token it was given.</summary>
    public System.Collections.Concurrent.ConcurrentBag<(Guid Id, CancellationToken Token)> Reads { get; } = [];

    /// <summary>The answer of every read of one row, in place of the stored one.</summary>
    public Func<Task<Entity>>? ReadAnswer { get; set; }

    /// <summary>Thrown by the list of the rows.</summary>
    public Exception? ListFault { get; set; }

    /// <summary>How many rows a page of the list has.</summary>
    public int PageSize { get; set; } = 5000;

    /// <summary>What happened, in order: "row" for a row created on its own; a test adds the change.</summary>
    public List<string> Order { get; } = [];

    /// <summary>The rows a committed transaction creates.</summary>
    public void Commit(IEnumerable<OrganizationRequest> requests)
    {
        foreach (var create in requests.OfType<CreateRequest>().Where(c => c.Target.LogicalName == Table))
            Store(create.Target);
    }

    /// <summary>The one row there is, as stored, and its content: owned by the team, open, of this job type.</summary>
    public (Guid Id, IpFactsChange Change) Single()
    {
        var row = Stored.Values.Should().ContainSingle().Subject;
        row["sprk_jobtype"].Should().Be(new OptionSetValue((int)ProcessingJobType.IpFactsChanged));
        row["sprk_status"].Should().Be(new OptionSetValue((int)ProcessingJobStatus.Pending));
        row["ownerid"].Should().Be(new EntityReference("team", Team));
        IpFactsChange.TryRead((string)row["sprk_payload"], out var change).Should().BeTrue();
        return (row.Id, change!);
    }

    /// <summary>A row as another request or a person left it.</summary>
    public Entity Seed(Guid id, Action<Entity>? change = null)
    {
        var row = Stamped(new Entity(Table, id)
        {
            ["ownerid"] = new EntityReference("team", Team),
            ["sprk_jobtype"] = new OptionSetValue((int)ProcessingJobType.IpFactsChanged),
            ["sprk_status"] = new OptionSetValue((int)ProcessingJobStatus.Pending),
            ["sprk_payload"] = "{}",
        });
        change?.Invoke(row);
        Stored[id] = row;
        return row;
    }

    public static FaultException<OrganizationServiceFault> Fault(int code) => new(new OrganizationServiceFault { ErrorCode = code });

    private void Store(Entity row)
    {
        lock (_gate)
        {
            if (Stored.ContainsKey(row.Id))
                throw Fault(unchecked((int)0x80040237));
            Stored[row.Id] = Stamped(row);
        }
    }

    private Entity Stamped(Entity source)
    {
        var row = new Entity(source.LogicalName, source.Id);
        foreach (var (column, value) in source.Attributes)
            row[column] = value;
        row["createdby"] = new EntityReference("systemuser", Application);
        row["modifiedby"] = new EntityReference("systemuser", Application);
        row["createdon"] = Now();
        row["versionnumber"] = 1L;
        return row;
    }

    /// <summary>A page of the rows whose option columns equal the conditions, in the asked order (<c>createdon</c>, then the id).</summary>
    private EntityCollection Page(QueryExpression query)
    {
        query.Orders.Select(o => (o.AttributeName, o.OrderType)).Should().Equal(("createdon", OrderType.Ascending), (Table + "id", OrderType.Ascending));
        var rows = Stored.Values
            .Where(row => query.Criteria.Conditions.All(c => c.Operator == ConditionOperator.Equal && Equals(((OptionSetValue)row[c.AttributeName]).Value, c.Values.Single())))
            .OrderBy(row => row.GetAttributeValue<DateTime?>("createdon")).ThenBy(row => row.Id).ToList();
        var from = (query.PageInfo.PageNumber - 1) * PageSize;
        return new EntityCollection([.. rows.Skip(from).Take(PageSize)]) { MoreRecords = rows.Count > from + PageSize };
    }

    private static EntityCollection Rows(string table, IEnumerable<Guid> ids) => new([.. ids.Select(id => new Entity(table, id))]);
}
