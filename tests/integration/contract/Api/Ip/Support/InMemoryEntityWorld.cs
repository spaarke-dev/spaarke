using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061: the application's Dataverse client (<see cref="IGenericEntityService"/>, the module boundary ADR-038 allows
/// to mock) over in-memory tables, for the IP fact read. It answers <see cref="QueryExpression"/> reads the way Dataverse does for the shapes the
/// fact source sends: <c>Equal</c>, <c>In</c> and <c>Null</c> conditions, nested <c>And</c>/<c>Or</c> filters, <c>TopCount</c>, and ONLY the columns the
/// query's column set names (so a column the code reads but never selected comes back null in the test, as it does in Dataverse). For the administrators'
/// list also <c>NotEqual</c>, <c>NotIn</c> (neither meets a row without a value, as in Dataverse), <c>NotNull</c>, <c>Like</c>, one inner link with its aliased
/// columns, orders and pages.
/// </summary>
public sealed class InMemoryEntityWorld
{
    private readonly List<Entity> _rows = [];

    public InMemoryEntityWorld()
    {
        Entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => Answered(query));
        Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ApplicationIdentity);
        Entities.Setup(e => e.GetColumnMetadataAsync("sprk_iprenewal", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => IpFactSource.RenewalColumns.ToDictionary(c => c, c => new ColumnMetadata(c, null, null, SecuredRenewalColumns.Contains(c), null)));
        Entities.Setup(e => e.GetColumnMetadataAsync("sprk_ipright", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Dictionary<string, ColumnMetadata> { ["sprk_nextrenewaldate"] = new("sprk_nextrenewaldate", null, null, NextRenewalDateIsSecured, null) });
        Entities.Setup(e => e.RetrieveAsync("systemuser", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] columns, CancellationToken _) =>
            {
                UsersRead.Add(id);
                if (UnreadableUsers.Contains(id))
                    throw new TimeoutException(UserFaultText);
                return Select(_rows.SingleOrDefault(r => r.LogicalName == "systemuser" && r.Id == id) ?? throw NotFound("systemuser", id), columns.Contains);
            });
    }

    /// <summary>The BFF's own systemuser (WhoAmI): the <c>createdby</c> of a row the application wrote (task 063, renewal history).</summary>
    public static readonly Guid ApplicationIdentity = Guid.Parse("a0630000-0000-4000-8000-0000000000ee");

    /// <summary>The columns of <c>sprk_iprenewal</c> that are field-secured; none by default.</summary>
    public HashSet<string> SecuredRenewalColumns { get; } = [];

    /// <summary>Whether <c>sprk_ipright.sprk_nextrenewaldate</c> is field-secured; not by default.</summary>
    public bool NextRenewalDateIsSecured { get; set; }

    /// <summary>The columns a field security profile grants Read on: the user's own profile, or one of a team of theirs.</summary>
    public List<(Guid User, string Table, string Column, bool ThroughTeam)> ColumnGrants { get; } = [];

    /// <summary>The users who hold the System Administrator role.</summary>
    public HashSet<Guid> Administrators { get; } = [];

    /// <summary>The mock the code under test is given.</summary>
    public Mock<IGenericEntityService> Entities { get; }

    /// <summary>Every query run, in order (table names only), so a test can see what was read.</summary>
    public List<string> Queried { get; } = [];

    /// <summary>Every query run, as it was sent and with the ids of the rows it was answered with, in order.</summary>
    public List<Question> Questions { get; } = [];

    /// <summary>One query: its table, its columns, its page (0: it asked for none), every id a condition of it names, and the ids of the rows in the answer.</summary>
    public sealed record Question(string Table, IReadOnlyList<string> Columns, int Page, IReadOnlyList<Guid> Named, IReadOnlyList<Guid> Rows);

    /// <summary>Every <c>systemuser</c> read by id (what the user is), in order. A user the world does not hold is Dataverse's not-found.</summary>
    public List<Guid> UsersRead { get; } = [];

    /// <summary>The text of the fault that fails the read of an unreadable user.</summary>
    internal const string UserFaultText = "the fault's own text";

    /// <summary>The users whose read fails (a timeout), whether or not the world holds them.</summary>
    public HashSet<Guid> UnreadableUsers { get; } = [];

    /// <summary>What Dataverse throws for a row that is read by id and does not exist (<c>0x80040217</c>).</summary>
    internal static Exception NotFound(string table, Guid id)
    {
        var fault = new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217), Message = $"{table} With Id = {id:D} Does Not Exist" };
        return new System.ServiceModel.FaultException<OrganizationServiceFault>(fault, new System.ServiceModel.FaultReason(fault.Message));
    }

    /// <summary>Adds a row of <paramref name="table"/> with id <paramref name="id"/> and the attribute values given.</summary>
    public Entity Add(string table, Guid id, params (string Column, object? Value)[] values)
    {
        var row = new Entity(table, id);
        foreach (var (column, value) in values)
        {
            if (value is not null)
                row[column] = value;
        }

        _rows.Add(row);
        return row;
    }

    /// <summary>The stored row of <paramref name="table"/> with <paramref name="id"/> (for a test that changes a column after the scenario is built).</summary>
    public Entity Row(string table, Guid id) => _rows.Single(r => r.LogicalName == table && r.Id == id);

    /// <summary>The ids of the stored rows of <paramref name="table"/>.</summary>
    public IReadOnlyList<Guid> IdsOf(string table) => [.. _rows.Where(r => r.LogicalName == table).Select(r => r.Id)];

    /// <summary>Removes the row of <paramref name="table"/> with <paramref name="id"/> (a test builds the world in which a hidden item simply does not exist).</summary>
    public void Remove(string table, Guid id) => _rows.RemoveAll(r => r.LogicalName == table && r.Id == id);

    /// <summary>Removes every row of <paramref name="table"/> for which <paramref name="match"/> holds.</summary>
    public void RemoveWhere(string table, Func<Entity, bool> match) => _rows.RemoveAll(r => r.LogicalName == table && match(r));

    /// <summary>A lookup value.</summary>
    public static EntityReference Ref(string table, Guid id) => new(table, id);

    /// <summary>A choice value.</summary>
    public static OptionSetValue Opt(long value) => new((int)value);

    /// <summary>A date column value (Dataverse returns a date-only column as a DateTime at midnight).</summary>
    public static DateTime Day(string iso) => DateTime.SpecifyKind(DateTime.Parse(iso, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

    private EntityCollection Answered(QueryExpression query)
    {
        var answer = Run(query);
        Questions.Add(new Question(query.EntityName, [.. query.ColumnSet.Columns], query.PageInfo?.PageNumber ?? 0, [.. IdsIn(query.Criteria)], [.. answer.Entities.Select(e => e.Id)]));
        return AnswerFault is { } fault ? fault(query, answer)! : answer;
    }

    private static IEnumerable<Guid> IdsIn(FilterExpression filter) =>
        filter.Conditions.SelectMany(c => c.Values.OfType<Guid>()).Concat(filter.Filters.SelectMany(IdsIn));

    private EntityCollection Run(QueryExpression query)
    {
        Queried.Add(query.EntityName);
        QueryFault?.Invoke(query);
        if (query.EntityName is "fieldpermission" or "role")
            return Permissions(query);
        var matches = _rows.Where(r => r.LogicalName == query.EntityName && Matches(r, query.Criteria) && query.LinkEntities.All(l => Linked(r, l) is not null)).ToList();
        foreach (var order in query.Orders.Reverse())
        {
            object? Key(Entity r) => order.AttributeName == r.LogicalName + "id" ? r.Id.ToString("D") : Comparable(r.Contains(order.AttributeName) ? r[order.AttributeName] : null);
            matches = [.. order.OrderType == OrderType.Ascending ? matches.OrderBy(Key) : matches.OrderByDescending(Key)];
        }

        var result = new EntityCollection();
        if (query.PageInfo is { Count: > 0 } page)
        {
            var size = Math.Min(PageSize, page.Count);
            result.MoreRecords = matches.Count > page.PageNumber * size;
            result.PagingCookie = result.MoreRecords ? $"after page {page.PageNumber}" : null;
            matches = matches.Skip((page.PageNumber - 1) * size).Take(size).ToList();
        }

        if (query.TopCount is { } top)
            matches = matches.Take(top).ToList();

        foreach (var row in matches)
        {
            var copy = Select(row, c => query.ColumnSet.AllColumns || query.ColumnSet.Columns.Contains(c));
            foreach (var link in query.LinkEntities)
            {
                foreach (var column in link.Columns.Columns.Where(c => Linked(row, link)!.Contains(c)))
                    copy[$"{link.EntityAlias}.{column}"] = new AliasedValue(link.LinkToEntityName, column, Linked(row, link)![column]);
            }

            result.Entities.Add(copy);
        }

        return result;
    }

    /// <summary>The two reads of <see cref="SdkColumnReadPermissionSource"/> about a user's columns, from <see cref="ColumnGrants"/> and <see cref="Administrators"/>.</summary>
    private EntityCollection Permissions(QueryExpression query)
    {
        var throughTeam = query.LinkEntities[0].LinkToEntityName == "teamprofiles";
        var user = (throughTeam ? query.LinkEntities[0].LinkEntities[0] : query.LinkEntities[0]).LinkCriteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values[0];
        if (query.EntityName == "role")
            return new EntityCollection([.. Administrators.Where(a => a.Equals(user)).Select(_ => new Entity("role", Guid.NewGuid()))]);
        var asked = query.Criteria.Conditions.Single(c => c.AttributeName == "attributelogicalname").Values;
        return new EntityCollection([.. ColumnGrants.Where(g => g.User.Equals(user) && g.ThroughTeam == throughTeam && asked.Contains(g.Column))
            .Select(g => new Entity("fieldpermission", Guid.NewGuid()) { ["attributelogicalname"] = g.Column, ["entityname"] = g.Table })]);
    }

    /// <summary>The most rows of a page, for a query that asks for pages.</summary>
    public int PageSize { get; set; } = 5000;

    /// <summary>Runs before each query is answered: a test throws here what a read of that table would.</summary>
    public Action<QueryExpression>? QueryFault { get; set; }

    /// <summary>Changes the answer to a query before it is given: a test breaks a page off here, or gives no answer (null).</summary>
    public Func<QueryExpression, EntityCollection, EntityCollection?>? AnswerFault { get; set; }

    /// <summary>The row an inner link of <paramref name="row"/> leads to; <c>null</c>: none, so the row is not in the answer.</summary>
    private Entity? Linked(Entity row, LinkEntity link)
    {
        if (link.JoinOperator != JoinOperator.Inner || link.LinkToAttributeName != link.LinkToEntityName + "id" || link.LinkEntities.Count > 0)
            throw new NotSupportedException("The in-memory world answers one inner link to a table's own id.");
        return row.GetAttributeValue<EntityReference>(link.LinkFromAttributeName) is { } to
            ? _rows.SingleOrDefault(r => r.LogicalName == link.LinkToEntityName && r.Id == to.Id && Matches(r, link.LinkCriteria)) : null;
    }

    private static Entity Select(Entity row, Func<string, bool> selected)
    {
        var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        foreach (var attribute in row.Attributes.Where(a => selected(a.Key)))
            copy[attribute.Key] = attribute.Value;
        foreach (var text in row.FormattedValues.Where(f => selected(f.Key)))
            copy.FormattedValues[text.Key] = text.Value;
        return copy;
    }

    /// <summary>Whether <paramref name="row"/> meets <paramref name="filter"/>, nested filters included.</summary>
    internal static bool Matches(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(c => Holds(row, c)).Concat(filter.Filters.Select(f => Matches(row, f))).ToList();
        if (parts.Count == 0)
            return true;
        return filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p);
    }

    private static bool Holds(Entity row, ConditionExpression condition)
    {
        // A row's own id is the entity's id, not an attribute, as in the SDK (the primary key column is "<logical name>id").
        var stored = row.Contains(condition.AttributeName) ? Comparable(row[condition.AttributeName])
            : condition.AttributeName == row.LogicalName + "id" ? row.Id : null;
        return condition.Operator switch
        {
            ConditionOperator.Equal => stored is not null && Equals(stored, Comparable(condition.Values[0])),
            ConditionOperator.In => stored is not null && condition.Values.Select(Comparable).Any(v => Equals(stored, v)),
            ConditionOperator.Null => stored is null,
            ConditionOperator.NotNull => stored is not null,
            ConditionOperator.NotEqual => stored is not null && !Equals(stored, Comparable(condition.Values[0])),
            ConditionOperator.NotIn => stored is not null && !condition.Values.Select(Comparable).Any(v => Equals(stored, v)),
            ConditionOperator.Like when condition.Values[0] is string pattern && pattern.Length > 2 && pattern[0] == '%' && pattern[^1] == '%' =>
                stored is string text && text.Contains(pattern[1..^1], StringComparison.OrdinalIgnoreCase),
            _ => throw new NotSupportedException($"The in-memory world does not answer {condition.Operator}."),
        };
    }

    private static object? Comparable(object? value) => value switch
    {
        EntityReference reference => reference.Id,
        OptionSetValue option => option.Value,
        Guid or bool or int or long or string => value,
        _ => value,
    };
}
