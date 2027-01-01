using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

/// <summary>
/// The <c>sprk_event</c> table as the candidate store sees it (task 500b): it answers a query by its own conditions, columns and pages, and updates a row
/// only at the version asked for. A query with a condition it does not know throws.
/// </summary>
internal sealed partial class CandidateWorld
{
    internal static readonly Guid App = Guid.Parse("500b0000-0000-4000-8000-0000000000aa");

    private readonly object _lock = new();
    private readonly Dictionary<Guid, Entity> _rows = [];
    private readonly Dictionary<Guid, long> _versions = [];

    internal CandidateWorld()
    {
        Mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        Mock.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => Identity);
        Mock.Setup(d => d.GetColumnMetadataAsync("sprk_event", It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(Metadata()));
        Mock.Setup(d => d.GetColumnMetadataAsync("sprk_processingjob", It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(RunRowsFake.Reasons(ReasonsSecured)));
        Mock.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(async (QueryExpression q, CancellationToken _) =>
            {
                var answer = Answer(q);
                if (AfterRead is { } after)
                    await after();
                return answer;
            });
        Mock.Setup(d => d.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (table == "sprk_processingjob")
                    UpdateEntry(id, version, fields);
                else
                    Update(table, id, version, fields);
                return Task.CompletedTask;
            });
        SetUpRegister();
    }

    internal Mock<IGenericEntityService> Mock { get; }

    internal Guid Identity { get; set; } = App;

    /// <summary>What the column metadata read answers.</summary>
    internal Func<IReadOnlyDictionary<string, ColumnMetadata>> Metadata { get; set; } = () => Column(true);

    /// <summary>Whether the column of the reasons is field-secured; null when it is not there (task 408b-2).</summary>
    internal bool? ReasonsSecured { get; set; } = true;

    /// <summary>What the event type catalog answers for the candidate's code.</summary>
    internal Func<EntityCollection> EventTypes { get; set; } = () => new EntityCollection();

    /// <summary>The rights a read by id finds.</summary>
    internal Dictionary<Guid, Entity> Rights { get; } = [];

    /// <summary>Runs before a right is read.</summary>
    internal Action? BeforeRightRead { get; set; }

    /// <summary>Runs before each <c>sprk_event</c> read.</summary>
    internal Action? BeforeEventRead { get; set; }

    internal ProcessLease Lease { get; } = new();

    internal List<(Guid Id, string Version, Dictionary<string, object> Fields)> Updates { get; } = [];

    internal int Queries { get; private set; }

    /// <summary>Rows another writer created since the last read (the create pipeline of the seam tests).</summary>
    internal Func<IEnumerable<Entity>>? CreatedElsewhere { get; set; }

    /// <summary>Runs before each update: lets a test change the row after the store read it.</summary>
    internal Action? BeforeUpdate { get; set; }

    /// <summary>Runs after each read, before its answer is given: lets two callers read at the same time.</summary>
    internal Func<Task>? AfterRead { get; set; }

    /// <summary>How many <c>sprk_event</c> rows the reads answered.</summary>
    internal int RowsAnswered { get; private set; }

    /// <summary>The office of each right.</summary>
    internal Dictionary<Guid, string> OfficeOf { get; } = [];

    internal static IReadOnlyDictionary<string, ColumnMetadata> Column(bool? secured) => Columns(secured, secured);

    internal static IReadOnlyDictionary<string, ColumnMetadata> Columns(bool? payloadSecured, bool? finishedSecured) => new Dictionary<string, ColumnMetadata>
    {
        ["sprk_candidatepayload"] = new("sprk_candidatepayload", "Memo", true, payloadSecured, 100_000),
        ["sprk_candidatefinished"] = new("sprk_candidatefinished", "Boolean", true, finishedSecured, null),
    };

    /// <summary>The store. Without <paramref name="creator"/> it can create nothing.</summary>
    internal DataverseCandidateStore Store(CandidateEventCreator? creator = null, ILogger<DataverseCandidateStore>? logger = null, CandidateDefaultReviewer? reviewer = null) =>
        new(Mock.Object, creator ?? (CandidateEventCreator)RuntimeHelpers.GetUninitializedObject(typeof(CandidateEventCreator)),
            reviewer ?? Reviewers(new FakeCandidateAccess()), new CandidateRowReplacer(Mock.Object, Register), Register, Lease, logger ?? NullLogger<DataverseCandidateStore>.Instance);

    /// <summary>Puts <paramref name="candidate"/>'s row in the table as the creator and the replacer leave it, then lets <paramref name="change"/> alter it.</summary>
    internal DocketCandidate Seed(DocketCandidate candidate, Action<Entity>? change = null, bool reseal = false)
    {
        var first = candidate.Original ?? candidate;
        var body = CandidateEventCreator.BodyOf(candidate);
        body["sprk_intentkey"] = first.Key.ToClaimKey();
        body["sprk_candidatefinished"] = candidate.IsFinished;
        body["sprk_engineseal"] = EngineRowSeal.ForCreate(candidate.Id, body);
        var row = RowOf(candidate.Id, body);
        change?.Invoke(row);
        if (reseal)
            row["sprk_engineseal"] = EngineRowSeal.Seal(VerifiedEngineRow.ValuesOf(row, null)!);
        Put(row);
        return candidate;
    }

    internal void Put(Entity row)
    {
        lock (_lock)
        {
            _rows[row.Id] = row;
            _versions[row.Id] = _versions.GetValueOrDefault(row.Id) + 1;
        }
    }

    internal void Remove(Guid id)
    {
        lock (_lock)
            _rows.Remove(id);
    }

    /// <summary>The stored row itself, for a change by hand (its version moves).</summary>
    internal void Change(Guid id, Action<Entity> change)
    {
        lock (_lock)
        {
            change(_rows[id]);
            _versions[id]++;
        }
    }

    internal IReadOnlyList<Entity> Rows
    {
        get
        {
            lock (_lock)
                return [.. _rows.Values];
        }
    }

    /// <summary>The row Dataverse would hold after a create with <paramref name="body"/> (a Web API body).</summary>
    internal static Entity RowOf(Guid id, IReadOnlyDictionary<string, object?> body)
    {
        var row = new Entity("sprk_event", id) { ["createdby"] = new EntityReference("systemuser", App), ["modifiedby"] = new EntityReference("systemuser", App) };
        foreach (var (key, raw) in body)
        {
            var value = raw is JsonElement json ? Plain(json) : raw;
            if (key.EndsWith("@odata.bind", StringComparison.Ordinal))
            {
                var column = key[..^"@odata.bind".Length].ToLowerInvariant();
                row[column] = new EntityReference(column is "sprk_engineright" or "sprk_regardingipright" ? "sprk_ipright" : column, Guid.Parse(((string)value!)[^37..^1]));
            }
            else
            {
                row[key] = value is int number ? new OptionSetValue(number) : value;
            }
        }

        return row;
    }

    private static object? Plain(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.Number => json.GetInt32(),
        JsonValueKind.True or JsonValueKind.False => json.GetBoolean(),
        _ => json.GetString(),
    };

    private EntityCollection Answer(QueryExpression query)
    {
        if (query.EntityName is "businessunit" or "team" or "sprk_processingjob")
            return AnswerRegister(query);
        query.EntityName.Should().BeOneOf("sprk_event", "sprk_eventtype_ref", "sprk_ipright", "sprk_ipfamily", "sprk_matter");
        if (query.EntityName == "sprk_eventtype_ref")
            return EventTypes();
        if (query.EntityName is "sprk_ipfamily" or "sprk_matter")
            return AnswerParent(query);
        if (query.EntityName == "sprk_ipright")
        {
            BeforeRightRead?.Invoke();
            var asked = query.Criteria.Conditions.Should().ContainSingle().Subject;
            (asked.AttributeName, asked.Operator).Should().Be(("sprk_iprightid", ConditionOperator.Equal));
            return new EntityCollection(Rights.TryGetValue((Guid)asked.Values[0], out var right) ? [right] : []);
        }

        BeforeEventRead?.Invoke();
        lock (_lock)
        {
            Queries++;
            foreach (var created in CreatedElsewhere?.Invoke() ?? [])
            {
                if (_rows.TryAdd(created.Id, created))
                    _versions[created.Id] = 1;
            }

            var office = query.LinkEntities.Count == 0 ? null : OfficeAlias(query);
            var matching = _rows.Values
                .Where(row => Meets(row, query.Criteria, office))
                .OrderBy(row => row.Id)
                .Select(row => Selected(row, query.ColumnSet, office))
                .ToList();
            if (query.TopCount is { } top)
                return new EntityCollection(matching.Take(top).ToList());

            RowsAnswered += matching.Skip((query.PageInfo.PageNumber - 1) * query.PageInfo.Count).Take(query.PageInfo.Count).Count();

            var page = query.PageInfo;
            page.PageNumber.Should().BeGreaterThan(0);
            if (page.PageNumber > 1)
                page.PagingCookie.Should().Be("cookie-" + (page.PageNumber - 1));
            return new EntityCollection(matching.Skip((page.PageNumber - 1) * page.Count).Take(page.Count).ToList())
            {
                MoreRecords = matching.Count > page.PageNumber * page.Count,
                PagingCookie = "cookie-" + page.PageNumber,
            };
        }
    }

    /// <summary>The alias of the office each row is joined to through its right. A row without a right or an office stays (an outer join).</summary>
    private static string OfficeAlias(QueryExpression query)
    {
        var right = query.LinkEntities.Should().ContainSingle().Subject;
        (right.LinkFromAttributeName, right.LinkToEntityName, right.LinkToAttributeName).Should().Be(("sprk_engineright", "sprk_ipright", "sprk_iprightid"));
        var office = right.LinkEntities.Should().ContainSingle().Subject;
        (office.LinkFromAttributeName, office.LinkToEntityName, office.LinkToAttributeName).Should().Be(("sprk_officeid", "sprk_countryregion_ref", "sprk_countryregion_refid"));
        (right.JoinOperator, office.JoinOperator).Should().Be((JoinOperator.LeftOuter, JoinOperator.LeftOuter));
        (right.LinkCriteria.Conditions.Count + office.LinkCriteria.Conditions.Count).Should().Be(0);
        office.Columns.Columns.Should().Equal("sprk_st3code");
        return office.EntityAlias;
    }

    private string? OfficeCodeOf(Entity row) =>
        row.GetAttributeValue<EntityReference>("sprk_engineright") is { } right ? OfficeOf.GetValueOrDefault(right.Id) : null;

    private bool Meets(Entity row, FilterExpression filter, string? office)
    {
        var parts = filter.Conditions.Select(c => c.EntityName is { Length: > 0 } alias ? MeetsOffice(row, c, alias, office) : Meets(row, c))
            .Concat(filter.Filters.Select(f => Meets(row, f, office))).ToList();
        return filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p);
    }

    private bool MeetsOffice(Entity row, ConditionExpression condition, string alias, string? office)
    {
        alias.Should().Be(office);
        condition.AttributeName.Should().Be("sprk_st3code");
        return condition.Operator switch
        {
            ConditionOperator.Equal => OfficeCodeOf(row) == (string)condition.Values[0],
            ConditionOperator.Null => OfficeCodeOf(row) is null,
            _ => throw new InvalidOperationException($"The table does not know the office {condition.Operator}."),
        };
    }

    private static bool Meets(Entity row, ConditionExpression condition) => (condition.AttributeName, condition.Operator) switch
    {
        ("createdby", ConditionOperator.Equal) => row.GetAttributeValue<EntityReference>("createdby")?.Id == (Guid)condition.Values[0],
        ("createdonbehalfby", ConditionOperator.Null) => row.GetAttributeValue<EntityReference>("createdonbehalfby") is null,
        ("sprk_engineright", ConditionOperator.Equal) => row.GetAttributeValue<EntityReference>("sprk_engineright")?.Id == (Guid)condition.Values[0],
        ("sprk_candidatepayload", ConditionOperator.NotNull) => row.GetAttributeValue<object>("sprk_candidatepayload") is not null,
        ("sprk_candidatefinished", ConditionOperator.Null) => row.GetAttributeValue<object>("sprk_candidatefinished") is null,
        ("sprk_candidatefinished", ConditionOperator.Equal) => row.GetAttributeValue<object>("sprk_candidatefinished") is bool says && says == (bool)condition.Values[0],
        ("sprk_eventid", ConditionOperator.Equal) => row.Id == (Guid)condition.Values[0],
        ("sprk_eventid", ConditionOperator.In) => condition.Values.Contains(row.Id),
        ("sprk_eventtypecode", ConditionOperator.Equal) => string.Equals(row.GetAttributeValue<string>("sprk_eventtypecode"), (string)condition.Values[0], StringComparison.OrdinalIgnoreCase),
        ("sprk_intentkey", ConditionOperator.Equal) => string.Equals(row.GetAttributeValue<string>("sprk_intentkey"), (string)condition.Values[0], StringComparison.OrdinalIgnoreCase),
        ("modifiedon", ConditionOperator.LastXDays) => row.GetAttributeValue<DateTime?>("modifiedon") >= DateTime.UtcNow.AddDays(-(int)condition.Values[0]),
        ("sprk_intentkey", ConditionOperator.BeginsWith) => row.GetAttributeValue<string>("sprk_intentkey")?.StartsWith((string)condition.Values[0], StringComparison.OrdinalIgnoreCase) == true,
        _ => throw new InvalidOperationException($"The table does not know {condition.AttributeName} {condition.Operator}."),
    };

    private Entity Selected(Entity row, ColumnSet columns, string? office)
    {
        columns.AllColumns.Should().BeFalse();
        var answer = new Entity("sprk_event", row.Id);
        foreach (var column in columns.Columns)
        {
            if (column == "versionnumber")
                answer[column] = _versions[row.Id];
            else if (row.Attributes.TryGetValue(column, out var value) && value is not null)
                answer[column] = value;
        }

        if (office is not null && OfficeCodeOf(row) is { } code)
            answer[office + ".sprk_st3code"] = new AliasedValue("sprk_countryregion_ref", "sprk_st3code", code);
        return answer;
    }

    private void Update(string table, Guid id, string version, Dictionary<string, object> fields)
    {
        table.Should().Be("sprk_event");
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var before = BeforeUpdate;
        BeforeUpdate = null;
        before?.Invoke();
        lock (_lock)
        {
            if (!_rows.TryGetValue(id, out var row))
                throw new InvalidOperationException("sprk_event With Id = " + id + " Does Not Exist", new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }, "gone"));
            if (_versions[id].ToString(CultureInfo.InvariantCulture) != version)
                throw new DBConcurrencyException("changed");
            foreach (var (column, value) in fields)
                row[column] = value;
            row["modifiedby"] = new EntityReference("systemuser", Identity);
            row["modifiedonbehalfby"] = null;
            _versions[id]++;
            Updates.Add((id, version, new Dictionary<string, object>(fields)));
        }
    }
}

/// <summary>A lease store that can refuse, lose or fail a lease, and records the names it was asked for.</summary>
internal sealed class ProcessLease : IScheduledJobLease
{
    private readonly ProcessLocalScheduledJobLease _inner = new();

    internal List<string> Asked { get; } = [];

    internal bool Refuses { get; set; }

    internal bool Loses { get; set; }

    internal bool Fails { get; set; }

    /// <summary>Runs once, before the next renewal: while the holder is between its read and its write.</summary>
    internal Func<Task>? BeforeNextRenew { get; set; }

    public bool IsDistributed => false;

    public Task<ScheduledJobLeaseGrant> TryAcquireAsync(string jobId, DateTimeOffset? occurrenceUtc, TimeSpan duration, CancellationToken cancellationToken)
    {
        lock (Asked)
            Asked.Add(jobId);
        if (Fails)
            throw new ScheduledJobLeaseUnavailableException("down");
        return Refuses ? Task.FromResult(ScheduledJobLeaseGrant.Held) : _inner.TryAcquireAsync(jobId, occurrenceUtc, duration, cancellationToken);
    }

    public async Task<bool> RenewAsync(string jobId, string token, TimeSpan duration, CancellationToken cancellationToken)
    {
        var before = BeforeNextRenew;
        BeforeNextRenew = null;
        if (before is not null)
            await before();
        return !Loses && await _inner.RenewAsync(jobId, token, duration, cancellationToken);
    }

    public Task ReleaseAsync(string jobId, string token, CancellationToken cancellationToken) => _inner.ReleaseAsync(jobId, token, cancellationToken);
}
