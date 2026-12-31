// spaarke-rules-engine-r1 task 405m: which people the Daily Briefing shows an ordinary Task about an IP right to.
//
// The collector runs over the REAL people matching: MembershipResolverService, MembershipFieldDiscoveryService,
// IdentityNormalizationService and PeopleTargetedSet. Only the Dataverse boundary is replaced, by one in-memory store
// that answers both kinds of query the Briefing sends:
//   - the resolver's FetchXML (who is this record for);
//   - the collector's OData read as the user (type, status, date, ids).
// The store applies each query to the same rows, and refuses a query it cannot apply. The lookup metadata comes from
// the solution source, so the columns that can name a person are the ones the table has.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Ai.Narrators;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Sprk.Bff.Api.Tests.Services.Ai.Narrators;

public sealed class DailyBriefingIpRightTaskPeopleTests
{
    private const string UpcomingTasks = "upcoming-tasks";
    private const string OverdueTasks = "overdue-tasks";

    // Two people who differ in nothing but who they are: both enabled, both with a linked contact, both in the team that
    // owns every Task here, both in the same business unit.
    private static readonly Guid UserA = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly Guid ContactA = Guid.Parse("a0000000-0000-0000-0000-0000000000c1");
    private static readonly Guid UserB = Guid.Parse("b0000000-0000-0000-0000-000000000001");
    private static readonly Guid ContactB = Guid.Parse("b0000000-0000-0000-0000-0000000000c1");

    private static readonly Guid ApplicationUser = Guid.Parse("d0000000-0000-0000-0000-000000000001");
    private static readonly Guid OwningTeam = Guid.Parse("d0000000-0000-0000-0000-000000000002");
    private static readonly Guid BusinessUnit = Guid.Parse("d0000000-0000-0000-0000-000000000003");
    private static readonly Guid IpRight = Guid.Parse("d0000000-0000-0000-0000-000000000004");
    private static readonly Guid OtherEventType = Guid.Parse("d0000000-0000-0000-0000-000000000005");

    private static readonly Guid TheTask = Guid.Parse("e0000000-0000-0000-0000-000000000001");
    private static readonly Guid TaskOfA = Guid.Parse("e0000000-0000-0000-0000-00000000000a");
    private static readonly Guid TaskOfB = Guid.Parse("e0000000-0000-0000-0000-00000000000b");

    // 21:00 on October 5 in New York, where both users are: their today is October 5, the UTC day is already October 6.
    private static readonly DateTimeOffset Now = new(2026, 10, 6, 1, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 5);

    [Theory]
    [InlineData(-1, OverdueTasks)]
    [InlineData(-30, OverdueTasks)]
    [InlineData(1, UpcomingTasks)]
    public async Task ATaskAboutAnIpRight_IsInTheBriefingOfItsAssignedParalegal(int dueInDays, string channel)
    {
        var dataverse = Office(IpRightTask(TheTask, paralegal: ContactA, dueInDays));

        (await BriefingAsync(dataverse, UserA)).Should().Equal((channel, TheTask));
    }

    /// <summary>The other person can read the Task and is in the team that owns it. Neither makes the Task theirs.</summary>
    [Fact]
    public async Task ATaskAboutAnIpRight_IsNotInTheBriefingOfAPersonWhoIsNotOnIt()
    {
        var dataverse = Office(IpRightTask(TheTask, paralegal: ContactA), IpRightTask(TaskOfB, paralegal: ContactB));

        (await BriefingAsync(dataverse, UserB)).Should().Equal((OverdueTasks, TaskOfB));
        (await BriefingAsync(dataverse, UserA)).Should().Equal((OverdueTasks, TheTask));
    }

    [Fact]
    public async Task ATaskAboutAnIpRight_WithNobodyAssigned_IsInNeitherPersonsBriefing()
    {
        var dataverse = Office(
            IpRightTask(TheTask, paralegal: null),
            IpRightTask(TaskOfA, paralegal: ContactA),
            IpRightTask(TaskOfB, paralegal: ContactB));

        (await BriefingAsync(dataverse, UserA)).Should().Equal((OverdueTasks, TaskOfA));
        (await BriefingAsync(dataverse, UserB)).Should().Equal((OverdueTasks, TaskOfB));
    }

    [Fact]
    public async Task ACompletedTaskAboutAnIpRight_IsNotInTheBriefingOfItsAssignedParalegal()
    {
        var dataverse = Office(
            IpRightTask(TheTask, paralegal: ContactA, status: EventStatusCode.Completed),
            IpRightTask(TaskOfA, paralegal: ContactA));

        (await BriefingAsync(dataverse, UserA)).Should().Equal((OverdueTasks, TaskOfA));
    }

    /// <summary>
    /// A Task due today is upcoming, not overdue, by the user's own day; so is one due on the last day of the window, and
    /// one due the day after it is not listed.
    /// </summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task ATaskDueFromTodayToTheLastDayOfTheWindow_IsUpcoming(int dueInDays, bool listed)
    {
        var dataverse = Office(IpRightTask(TheTask, paralegal: ContactA, dueInDays: dueInDays));

        var briefing = await BriefingAsync(dataverse, UserA);

        dataverse.EventReads.Should().HaveCount(2, "both Task channels are read")
            .And.OnlyContain(q => q.Contains($"sprk_eventid eq {TheTask:D}"), "the people matching selects the Task for its paralegal");
        briefing.Should().Equal(listed ? [(UpcomingTasks, TheTask)] : []);
    }

    /// <summary>Control: the store applies the people terms. Asked the resolver's own query, it returns only the event naming the user's contact.</summary>
    [Fact]
    public async Task Control_TheStoreLeavesOutAnEventThatDoesNotNameThePerson()
    {
        var dataverse = Office(
            IpRightTask(TheTask, paralegal: ContactA),
            IpRightTask(TaskOfB, paralegal: ContactB),
            IpRightTask(Guid.NewGuid(), paralegal: null));
        await BriefingAsync(dataverse, UserA);

        var peopleQuery = dataverse.FetchQueries.Should().ContainSingle(q => q.Contains("<entity name='sprk_event'>")).Subject;

        dataverse.Fetch(new FetchExpression(peopleQuery)).Entities.Select(e => e.Id).Should().Equal(TheTask);
    }

    /// <summary>Control: the store applies type, status, date and ids. Each other event differs from the matching one in one of them.</summary>
    [Fact]
    public async Task Control_TheStoreLeavesOutAnEventOfAnotherTypeStatusDateOrId()
    {
        var otherType = IpRightTask(Guid.NewGuid(), paralegal: ContactA);
        otherType["sprk_eventtype_ref"] = new EntityReference("sprk_eventtype_ref", OtherEventType);
        var dataverse = Office(
            IpRightTask(TheTask, paralegal: ContactA),
            otherType,
            IpRightTask(Guid.NewGuid(), paralegal: ContactA, status: EventStatusCode.Completed),
            IpRightTask(Guid.NewGuid(), paralegal: ContactA, dueInDays: 1),
            IpRightTask(TaskOfB, paralegal: ContactB));
        await BriefingAsync(dataverse, UserA);

        var overdueRead = dataverse.EventReads.Should().ContainSingle(q => q.Contains("OnOrBefore") && !q.Contains("OnOrAfter")).Subject;
        var rows = await dataverse.QueryAsync("sprk_events", overdueRead, UserA, CancellationToken.None);

        rows.Select(r => r["sprk_eventid"].GetGuid()).Should().Equal(TheTask);
    }

    // ── The Briefing over the real people matching ───────────────────────────────────────────────────────────────

    /// <summary>What the user's Briefing lists, by channel. A channel that could not be read fails the test: it is not an empty one.</summary>
    private static async Task<(string Channel, Guid Id)[]> BriefingAsync(InMemoryDataverse dataverse, Guid user)
    {
        var options = new MembershipOptions();
        new MembershipOptionsDefaults().PostConfigure(name: null, options);
        var membership = Options.Create(options);
        var cache = new InMemoryTenantCache();
        var service = dataverse.AsService();

        var resolver = new MembershipResolverService(
            new SolutionDiscovery(service, cache, membership),
            new IdentityNormalizationService(service, cache, [], membership, NullLogger<IdentityNormalizationService>.Instance),
            service, cache, membership, NullLogger<MembershipResolverService>.Instance);
        var collector = new DailyBriefingCollector(
            dataverse, resolver, NullLogger<DailyBriefingCollector>.Instance, new FakeTimeProvider(Now));

        var request = await collector.CollectAsync(user, DailyBriefingCollector.BriefingWindowOptions.Default, CancellationToken.None);

        request.FailedChannels.Should().BeEmpty("every query must be one the store can apply");
        return request.Channels.SelectMany(c => c.Items.Select(i => (c.Category, Guid.Parse(i.Id)))).ToArray();
    }

    /// <summary>The real discovery, with its one metadata read answered from the solution source.</summary>
    private sealed class SolutionDiscovery(IDataverseService dataverse, InMemoryTenantCache cache, IOptions<MembershipOptions> options)
        : MembershipFieldDiscoveryService(dataverse, cache, options, NullLogger<MembershipFieldDiscoveryService>.Instance)
    {
        private static readonly Lazy<ILookup<string, (string Column, string Target)>> Lookups = new(ReadRelationships);

        protected override Task<IReadOnlyList<LookupAttributeRow>> FetchLookupAttributesAsync(string entityLogicalName, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<LookupAttributeRow>>(Lookups.Value[entityLogicalName]
                .GroupBy(l => l.Column)
                .Select(g => new LookupAttributeRow(g.Key, g.Select(l => l.Target).Distinct().ToArray()))
                .ToArray());

        private static ILookup<string, (string Column, string Target)> ReadRelationships()
        {
            var folder = Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Other", "Relationships");
            return Directory.GetFiles(folder, "*.xml")
                .SelectMany(file => XDocument.Load(file).Descendants("EntityRelationship"))
                .Select(r => (
                    Table: ((string?)r.Element("ReferencingEntityName"))?.ToLowerInvariant(),
                    Column: ((string?)r.Element("ReferencingAttributeName"))?.ToLowerInvariant(),
                    Target: ((string?)r.Element("ReferencedEntityName"))?.ToLowerInvariant()))
                .Where(r => r.Table is not null && r.Column is not null && r.Target is not null)
                // An Owner column takes a user or a team; the platform names both as its targets.
                .SelectMany(r => (r.Target == "owner" ? ["systemuser", "team"] : new[] { r.Target! })
                    .Select(target => (Table: r.Table!, Column: r.Column!, Target: target)))
                .ToLookup(r => r.Table, r => (r.Column, r.Target));
        }

        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null)
            {
                // `.git` is a FILE in a git worktree.
                var git = Path.Combine(dir, ".git");
                if (Directory.Exists(git) || File.Exists(git))
                    return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }

            throw new InvalidOperationException("No repository root above " + AppContext.BaseDirectory);
        }
    }

    // ── The records ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>An ordinary Task the application created about an IP right only (no matter, no project), owned by a team.</summary>
    private static Row IpRightTask(Guid id, Guid? paralegal, int dueInDays = -1, int status = EventStatusCode.Open) => new()
    {
        ["sprk_eventid"] = id,
        ["sprk_eventname"] = "Review this IP right",
        ["sprk_eventtype_ref"] = new EntityReference("sprk_eventtype_ref", Guid.Parse(EventTypeRef.TaskId)),
        ["statecode"] = 0,
        ["statuscode"] = status,
        ["sprk_duedate"] = Today.AddDays(dueInDays),
        ["sprk_regardingipright"] = new EntityReference("sprk_ipright", IpRight),
        ["sprk_regardingmatter"] = null,
        ["sprk_regardingproject"] = null,
        ["sprk_assignedparalegal1"] = paralegal is { } contact ? new EntityReference("contact", contact) : null,
        ["ownerid"] = new EntityReference("team", OwningTeam),
        ["owningteam"] = new EntityReference("team", OwningTeam),
        ["owninguser"] = null,
        ["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnit),
        ["createdby"] = new EntityReference("systemuser", ApplicationUser),
    };

    /// <summary>The two people, set up alike, and the given events.</summary>
    private static InMemoryDataverse Office(params Row[] events)
    {
        var dataverse = new InMemoryDataverse();
        foreach (var (user, contact) in new[] { (UserA, ContactA), (UserB, ContactB) })
        {
            dataverse.Add("systemuser", new Row
            {
                ["systemuserid"] = user,
                ["isdisabled"] = false,
                ["applicationid"] = null,
                ["businessunitid"] = new EntityReference("businessunit", BusinessUnit),
                ["sprk_primarycontact"] = new EntityReference("contact", contact),
            });
            dataverse.Add("contact", new Row { ["contactid"] = contact, ["parentcustomerid"] = null });
            dataverse.Add("teammembership", new Row { ["teammembershipid"] = Guid.NewGuid(), ["systemuserid"] = user, ["teamid"] = OwningTeam });
            dataverse.Add("usersettings", new Row { ["systemuserid"] = user, ["timezonecode"] = 35 });
        }

        dataverse.Add("timezonedefinition", new Row { ["timezonecode"] = 35, ["standardname"] = "Eastern Standard Time" });
        foreach (var row in events)
        {
            dataverse.Add("sprk_event", row);
        }

        return dataverse;
    }

    // ── The Dataverse boundary ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One set of rows behind both seams: the application's reads (<see cref="AsService"/>) and the read as the user
    /// (<see cref="IImpersonatedCommunicationQuery"/>). Every filter is applied to the rows and only the selected columns
    /// come back. Anything it cannot apply throws. Every user may read every row, so a row that is missing from a
    /// Briefing was not selected; it was not merely unreadable.
    /// </summary>
    private sealed class InMemoryDataverse : IImpersonatedCommunicationQuery
    {
        private static readonly Regex Comparison = new(@"^(?<column>\w+) eq (?<value>[\w-]+)$");
        private static readonly Regex DateFunction = new(
            @"^Microsoft\.Dynamics\.CRM\.(?<name>\w+)\(PropertyName='(?<column>\w+)',PropertyValue='?(?<value>[\d-]+)'?\)$");

        private readonly Dictionary<string, List<Row>> _tables = [];

        public List<string> FetchQueries { get; } = [];

        public List<string> EventReads { get; } = [];

        public void Add(string table, Row row)
        {
            if (!_tables.TryGetValue(table, out var rows))
                _tables[table] = rows = [];
            rows.Add(row);
        }

        public IDataverseService AsService()
        {
            var service = new Mock<IDataverseService>(MockBehavior.Strict);
            service.Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) =>
                    ToEntity(table, Rows(table).Single(r => Equals(r[table + "id"], id)), columns));
            service.Setup(s => s.RetrieveMultipleAsync(It.IsAny<FetchExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((FetchExpression fetch, CancellationToken _) => Fetch(fetch));
            service.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) => new EntityCollection(Rows(query.EntityName)
                    .Where(r => query.Criteria.Conditions.All(c => c.Operator == ConditionOperator.Equal
                        ? Matches(r, c.AttributeName, $"{c.Values.Single()}")
                        : throw new NotSupportedException($"Operator {c.Operator}")))
                    .Select(r => ToEntity(query.EntityName, r, query.ColumnSet.Columns))
                    .ToList()));
            return service.Object;
        }

        /// <summary>Applies the resolver's FetchXML: one table, and one filter of <c>eq</c> conditions joined by its type.</summary>
        public EntityCollection Fetch(FetchExpression fetch)
        {
            lock (FetchQueries)
                FetchQueries.Add(fetch.Query);

            var entity = XDocument.Parse(fetch.Query).Root!.Element("entity")!;
            var filter = entity.Elements("filter").Single();
            if (entity.Elements("link-entity").Any() || filter.Elements().Any(e => e.Name != "condition" || (string?)e.Attribute("operator") != "eq"))
                throw new NotSupportedException(fetch.Query);

            var conditions = filter.Elements("condition")
                .Select(c => (Column: (string)c.Attribute("attribute")!, Value: (string)c.Attribute("value")!))
                .ToArray();
            Func<Row, bool> holds = (string?)filter.Attribute("type") == "or"
                ? row => conditions.Any(c => Matches(row, c.Column, c.Value))
                : row => conditions.All(c => Matches(row, c.Column, c.Value));

            var table = (string)entity.Attribute("name")!;
            var columns = entity.Elements("attribute").Select(a => (string)a.Attribute("name")!).ToArray();
            return new EntityCollection(Rows(table).Where(holds).Select(r => ToEntity(table, r, columns)).ToList());
        }

        /// <summary>Applies the collector's OData read: clauses joined by <c>and</c>, each one comparison or date function, or several joined by <c>or</c>.</summary>
        public Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(
            string entitySetName, string? odataQuery, Guid callerSystemUserId, CancellationToken ct)
        {
            if (entitySetName == "sprk_events")
            {
                lock (EventReads)
                    EventReads.Add(odataQuery!);
            }

            var table = entitySetName == "usersettingscollection" ? "usersettings" : entitySetName[..^1];
            var parts = odataQuery!.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
            var clauses = parts["$filter"].Split(" and ")
                .Select(c => (c.StartsWith('(') && c.EndsWith(')') ? c[1..^1] : c).Split(" or "))
                .ToArray();

            return Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(Rows(table)
                .Where(r => clauses.All(clause => clause.Any(term => Holds(r, term))))
                .Select(r => parts["$select"].Split(',').ToDictionary(c => c, c => JsonSerializer.SerializeToElement(Plain(r.GetValueOrDefault(Column(c))))))
                .ToList());
        }

        private bool Holds(Row row, string term)
        {
            if (Comparison.Match(term) is { Success: true } comparison)
                return Matches(row, Column(comparison.Groups["column"].Value), comparison.Groups["value"].Value);

            var function = DateFunction.Match(term);
            var value = function.Groups["value"].Value;
            var date = function.Success ? row.GetValueOrDefault(function.Groups["column"].Value) as DateOnly? : null;
            return function.Groups["name"].Value switch
            {
                "OnOrBefore" => date <= DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                "OnOrAfter" => date >= DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                _ => throw new NotSupportedException(term),
            };
        }

        private List<Row> Rows(string table) => _tables.GetValueOrDefault(table) ?? [];

        private static bool Matches(Row row, string column, string value) =>
            Plain(row.GetValueOrDefault(column)) is { } held
            && string.Equals(Convert.ToString(held, CultureInfo.InvariantCulture), value, StringComparison.OrdinalIgnoreCase);

        /// <summary>A lookup's OData name <c>_x_value</c> as its column <c>x</c>.</summary>
        private static string Column(string property) =>
            property.StartsWith('_') && property.EndsWith("_value", StringComparison.Ordinal) ? property[1..^"_value".Length] : property;

        private static object? Plain(object? value) => value switch
        {
            EntityReference reference => reference.Id,
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => value,
        };

        private static Entity ToEntity(string table, Row row, IEnumerable<string> columns)
        {
            var entity = new Entity(table) { Id = (Guid)row[table + "id"]! };
            foreach (var column in columns.Where(c => row.GetValueOrDefault(c) is not null))
            {
                entity[column] = row[column];
            }

            return entity;
        }
    }
}
