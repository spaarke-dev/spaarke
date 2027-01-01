using System.Data;
using System.Globalization;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

// The register of candidates in the world: the sprk_processingjob table, the business unit and team its owner is looked up in, and the transaction that writes a
// candidate and its entry together.
internal sealed partial class CandidateWorld
{
    internal static readonly Guid SecureUnit = Guid.Parse("500b0000-0000-4000-8000-0000000000b1");
    internal static readonly Guid SecureTeam = Guid.Parse("500b0000-0000-4000-8000-0000000000b2");

    internal static readonly IConfiguration Configuration = new ConfigurationBuilder().Build();

    private readonly Dictionary<Guid, Entity> _entries = [];
    private readonly Dictionary<Guid, long> _entryVersions = [];
    private int _entryWrites;

    internal RunRecorder Register { get; private set; } = null!;

    internal ListLogger<RunRecorder> RegisterLog { get; } = new();

    /// <summary>The time the register writes; the seam tests have a clock of their own for the rest.</summary>
    internal FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    /// <summary>The business units and the teams the owner's lookup finds.</summary>
    internal List<Guid> SecureUnits { get; } = [SecureUnit];

    internal List<Guid> SecureTeams { get; } = [SecureTeam];

    /// <summary>What happens instead of, or before, a use of the register: "team", "create", "read", "query", "update". An exception thrown here is the fault.</summary>
    internal Action<string>? OnRegister { get; set; }

    /// <summary>The candidates whose entry cannot be written: the write faults, and it is no version conflict.</summary>
    internal HashSet<Guid> UnwritableEntries { get; } = [];

    /// <summary>Runs before each transaction, once.</summary>
    internal Action? BeforeTransaction { get; set; }

    /// <summary>The tables of each transaction's requests, in order.</summary>
    internal List<string[]> Transactions { get; } = [];

    /// <summary>Runs in place of the read of an event by its id.</summary>
    internal Action<Guid>? OnEventRetrieve { get; set; }

    internal List<Guid> EventsRetrieved { get; } = [];

    /// <summary>Every column of every register row, as created and updated.</summary>
    internal IReadOnlyList<Entity> Entries
    {
        get
        {
            lock (_lock)
                return [.. _entries.Values];
        }
    }

    internal int EntryWrites => _entryWrites;

    internal Entity EntryRowOf(Guid candidateId) => _entries[RunRecorder.CandidateRunIdFor(candidateId)];

    internal RunCandidate? EntryOf(Guid candidateId) =>
        _entries.TryGetValue(RunRecorder.CandidateRunIdFor(candidateId), out var row) ? RulesRunState.TryParse((string)row["sprk_result"])!.Candidate : null;

    internal bool IsOpen(Guid candidateId) => EntryRowOf(candidateId).GetAttributeValue<OptionSetValue>("sprk_status").Value == 1;

    /// <summary>Opens an entry as the creator does and lets <paramref name="change"/> alter what it holds.</summary>
    internal async Task RegisterAsync(Guid candidateId, Guid rightId, Func<RunCandidate, RunCandidate>? change = null, bool open = true)
    {
        await Register.OpenCandidateAsync(candidateId, rightId, Configuration, default);
        var entry = (await Register.ReadCandidateAsync(candidateId, default))!;
        var stored = entry.Candidate with { Stored = true };
        (await Register.WriteCandidateAsync(entry, change?.Invoke(stored) ?? stored, open, default)).Should().BeTrue();
    }

    /// <summary>A person's own change of an entry in Dataverse.</summary>
    internal void ChangeEntry(Guid candidateId, Action<Entity> change)
    {
        lock (_lock)
        {
            var row = EntryRowOf(candidateId);
            row["modifiedby"] = new EntityReference("systemuser", Guid.NewGuid());
            change(row);
            _entryVersions[row.Id]++;
        }
    }

    internal void RemoveEntry(Guid id, bool isRunId = false)
    {
        lock (_lock)
            _entries.Remove(isRunId ? id : RunRecorder.CandidateRunIdFor(id));
    }

    private void SetUpRegister()
    {
        Register = new RunRecorder(Mock.Object, new Mock<IRecordOwnershipResolver>(MockBehavior.Strict).Object, Clock, RegisterLog);
        Mock.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).Returns((Entity row, CancellationToken _) =>
        {
            row.LogicalName.Should().Be("sprk_processingjob");
            OnRegister?.Invoke("create");
            lock (_lock)
            {
                if (_entries.ContainsKey(row.Id))
                    throw IdTaken();
                var stored = new Entity(row.LogicalName, row.Id);
                foreach (var (column, value) in row.Attributes)
                    stored[column] = value;
                _entries.Add(row.Id, stored);
                _entryVersions[row.Id] = 1;
                Written(stored, created: true);
            }

            return Task.FromResult(row.Id);
        });
        Mock.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                if (table == "sprk_event")
                {
                    EventsRetrieved.Add(id);
                    OnEventRetrieve?.Invoke(id);
                    lock (_lock)
                        return _rows.TryGetValue(id, out var found) ? Task.FromResult(Selected(found, new ColumnSet(columns), null)) : throw NotFound(id);
                }

                table.Should().Be("sprk_processingjob");
                OnRegister?.Invoke("read");
                lock (_lock)
                    return _entries.TryGetValue(id, out var row) ? Task.FromResult(SelectedEntry(row, new ColumnSet(columns))) : throw NotFound(id);
            });
        Mock.Setup(d => d.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                Execute([.. requests.Cast<UpdateRequest>()]);
                return Task.CompletedTask;
            });
    }

    /// <summary>All of the updates or none: every version is compared before anything is written.</summary>
    private void Execute(UpdateRequest[] requests)
    {
        var before = BeforeTransaction;
        BeforeTransaction = null;
        before?.Invoke();
        lock (_lock)
        {
            Transactions.Add([.. requests.Select(r => r.Target.LogicalName)]);
            for (var index = 0; index < requests.Length; index++)
            {
                var (target, behavior) = (requests[index].Target, requests[index].ConcurrencyBehavior);
                behavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
                var versions = target.LogicalName == "sprk_event" ? _versions : _entryVersions;
                var there = target.LogicalName == "sprk_event" ? _rows.ContainsKey(target.Id) : _entries.ContainsKey(target.Id);
                if (!there)
                    throw new DataverseTransactionException("gone", index, false, NotFound(target.Id));
                if (versions[target.Id].ToString(CultureInfo.InvariantCulture) != target.RowVersion)
                    throw new DataverseTransactionException("changed", index, false, Fault(DataverseConcurrencyFault.VersionMismatchCode));
            }

            foreach (var target in requests.Select(r => r.Target))
            {
                var fields = target.Attributes.ToDictionary(a => a.Key, a => a.Value ?? DBNull.Value);
                if (target.LogicalName == "sprk_event")
                    Update(target.LogicalName, target.Id, target.RowVersion, fields);
                else
                    UpdateEntry(target.Id, target.RowVersion, fields);
            }
        }
    }

    private void UpdateEntry(Guid id, string version, Dictionary<string, object> fields)
    {
        OnRegister?.Invoke("update");
        if (UnwritableEntries.Any(candidate => RunRecorder.CandidateRunIdFor(candidate) == id))
            throw new TimeoutException("down");
        lock (_lock)
        {
            if (!_entries.TryGetValue(id, out var row))
                throw NotFound(id);
            if (_entryVersions[id].ToString(CultureInfo.InvariantCulture) != version)
                throw new DBConcurrencyException("changed");
            foreach (var (column, value) in fields)
                row[column] = value is DBNull ? null : value;
            _entryVersions[id]++;
            Written(row, created: false);
        }
    }

    // Dataverse's own stamps, at the world's time. Each write is a second later than the one before.
    private void Written(Entity row, bool created)
    {
        if (created)
            row["createdby"] = new EntityReference("systemuser", Identity);
        row["modifiedby"] = new EntityReference("systemuser", Identity);
        row["modifiedon"] = Clock.GetUtcNow().UtcDateTime.AddSeconds(++_entryWrites);
    }

    private EntityCollection AnswerRegister(QueryExpression query)
    {
        if (query.EntityName == "businessunit")
        {
            OnRegister?.Invoke("team");
            return new EntityCollection([.. SecureUnits.Select(id => new Entity("businessunit", id))]);
        }

        if (query.EntityName == "team")
        {
            query.Criteria.Conditions.Single(c => c.AttributeName == "businessunitid").Values.Should().Equal(SecureUnit);
            return new EntityCollection([.. SecureTeams.Select(id => new Entity("team", id))]);
        }

        OnRegister?.Invoke("query");
        lock (_lock)
        {
            var order = query.Orders.FirstOrDefault()?.AttributeName;
            var matching = _entries.Values.Where(row => MeetsEntry(row, query.Criteria))
                .OrderBy(row => order == "modifiedon" ? row.GetAttributeValue<DateTime>("modifiedon") : default).ThenBy(row => row.Id)
                .Select(row => SelectedEntry(row, query.ColumnSet)).ToList();
            if (query.TopCount is { } top)
                return new EntityCollection([.. matching.Take(top)]);
            var page = query.PageInfo;
            return new EntityCollection([.. matching.Skip((Math.Max(page.PageNumber, 1) - 1) * page.Count).Take(page.Count == 0 ? int.MaxValue : page.Count)])
            {
                MoreRecords = page.Count > 0 && matching.Count > page.PageNumber * page.Count,
                PagingCookie = "cookie",
            };
        }
    }

    private static bool MeetsEntry(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(c => MeetsEntry(row, c)).Concat(filter.Filters.Select(f => MeetsEntry(row, f))).ToList();
        return filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p);
    }

    private static bool MeetsEntry(Entity row, ConditionExpression condition)
    {
        var value = condition.AttributeName == "sprk_processingjobid" ? row.Id : row.GetAttributeValue<object>(condition.AttributeName) switch
        {
            EntityReference reference => reference.Id,
            OptionSetValue option => option.Value,
            var other => other,
        };
        return condition.Operator switch
        {
            ConditionOperator.Null => value is null,
            ConditionOperator.NotNull => value is not null,
            ConditionOperator.Equal => Equals(value, condition.Values[0]),
            ConditionOperator.NotEqual => value is not null && !Equals(value, condition.Values[0]),
            ConditionOperator.In => condition.Values.Contains(value),
            ConditionOperator.LessThan => value is DateTime then && then < (DateTime)condition.Values[0],
            ConditionOperator.BeginsWith => value is string text && text.StartsWith((string)condition.Values[0], StringComparison.OrdinalIgnoreCase),
            ConditionOperator.DoesNotBeginWith => value is string begun && !begun.StartsWith((string)condition.Values[0], StringComparison.OrdinalIgnoreCase),
            _ => throw new InvalidOperationException($"The register does not know {condition.AttributeName} {condition.Operator}."),
        };
    }

    private Entity SelectedEntry(Entity row, ColumnSet columns)
    {
        var answer = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns.Columns)
        {
            if (column == "versionnumber")
                answer[column] = _entryVersions[row.Id];
            else if (row.Attributes.TryGetValue(column, out var value) && value is not null)
                answer[column] = value;
        }

        return answer;
    }

    /// <summary>What Dataverse answers to a create whose id is taken.</summary>
    internal static FaultException<OrganizationServiceFault> IdTaken() => Fault(unchecked((int)0x80040237), "Cannot insert duplicate key");

    private static FaultException<OrganizationServiceFault> NotFound(Guid id) => Fault(unchecked((int)0x80040217), $"{id} Does Not Exist");

    private static FaultException<OrganizationServiceFault> Fault(int code, string text = "fault") => new(new OrganizationServiceFault { ErrorCode = code }, text);
}
