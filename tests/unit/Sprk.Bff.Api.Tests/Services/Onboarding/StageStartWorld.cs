using System.Data;
using System.Net;
using System.ServiceModel;
using System.Text;
using Azure.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>
/// One import batch with its runs, the migration user's roles and the onboarding job in Azure, all in memory, and the real start service with the
/// real store, runs, run creator and job starter over them (spaarke-data-onboarding-r1 task 042). The service tests and the route tests share it.
/// </summary>
internal sealed class StageStartWorld
{
    public const string Batches = "sprk_importbatch";
    public const string Runs = "sprk_processingjob";
    public const string Execution = "onboarding-job-abc123";
    public static readonly Guid Batch = Guid.Parse("04200000-0000-4000-8000-0000000000b1");
    public static readonly Guid Caller = Guid.Parse("04200000-0000-4000-8000-0000000000a1");
    public static readonly Guid Another = Guid.Parse("04200000-0000-4000-8000-0000000000a2");
    public static readonly Guid Team = Guid.Parse("04200000-0000-4000-8000-0000000000c1");
    public static readonly Guid Migration = Guid.Parse("04200000-0000-4000-8000-0000000000d1");
    public static readonly Guid Approval = Guid.Parse("04200000-0000-4000-8000-0000000000e1");
    public static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = [];
    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
    private readonly Mock<IRecordOwnershipResolver> _owners = new(MockBehavior.Strict);

    public StageStartWorld(ImportBatchStatus? status = ImportBatchStatus.Staged)
    {
        var batch = new Entity(Batches, Batch)
        {
            ["sprk_statuschangedon"] = Now.AddDays(-1),
            ["sprk_stagedby"] = new EntityReference("systemuser", Another),
            ["sprk_createdbyperson"] = new EntityReference("systemuser", Another),
            ["sprk_triggerpolicyrequestedby"] = new EntityReference("systemuser", Another),
            ["sprk_triggerpolicyrequest"] = "{}",
        };
        if (status is { } value)
        {
            batch["sprk_batchstatus"] = new OptionSetValue((int)value);
        }

        Add(batch);
        Roles[Guid.NewGuid()] = "Spaarke Onboarding Migration";
        OwnRoles.AddRange(Roles.Keys);
        SetUp();
    }

    /// <summary>What was asked of Dataverse and Azure that changes something, in order.</summary>
    public List<string> Steps { get; } = [];

    public Dictionary<Guid, string> Roles { get; } = [];
    public List<Guid> OwnRoles { get; } = [];
    public Dictionary<Guid, List<Guid>> TeamRoles { get; } = [];
    public HashSet<Guid> HiddenRoles { get; } = [];

    /// <summary>Runs before each call to Dataverse, with its name and table; it can change a row, or throw.</summary>
    public Action<string, string>? Before { get; set; }

    /// <summary>Runs after a write landed; it can throw, as a lost answer does.</summary>
    public Action<string, string>? After { get; set; }

    public OnboardingAdminOptions Options { get; } = new()
    {
        JobResourceId = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-example/providers/Microsoft.App/jobs/onboarding-job",
        MigrationApplicationUserId = Migration.ToString(),
    };

    public FakeAzure Azure { get; } = new();

    public RecordOwnerResolution Owner { get; set; } = new(RecordOwnerOutcome.Owned, Team, null, null);

    public IGenericEntityService Entities => _entities.Object;

    public ImportBatchStageRuns StageRuns => new(Entities, new Clock(), NullLogger<ImportBatchStageRuns>.Instance);

    public OnboardingStageStartService Service()
    {
        var clients = new Mock<IHttpClientFactory>();
        clients.Setup(c => c.CreateClient(OnboardingJobStarter.HttpClientName)).Returns(() => new HttpClient(Azure, disposeHandler: false));
        Azure.Steps = Steps;
        var options = Microsoft.Extensions.Options.Options.Create(Options);
        return new OnboardingStageStartService(
            new ImportBatchStore(Entities, new Clock(), NullLogger<ImportBatchStore>.Instance),
            StageRuns,
            new OnboardingStageRunCreator(Entities, _owners.Object, NullLogger<OnboardingStageRunCreator>.Instance),
            new OnboardingJobStarter(clients.Object, new Token(), options, new Clock(), NullLogger<OnboardingJobStarter>.Instance),
            Entities, options, new Clock(), NullLogger<OnboardingStageStartService>.Instance);
    }

    public Task<OnboardingStageStartResult> StartAsync(string stage = "extract", bool voidApproval = false, Guid? caller = null, CancellationToken ct = default) =>
        Service().StartAsync(Batch, stage, voidApproval, new OnboardingCapabilityDecision(caller ?? Caller, OnboardingCapabilityReason.Granted), ct);

    public Entity Row(string table, Guid id) => _rows[(table, id)];

    public Entity BatchRow => Row(Batches, Batch);

    public ImportBatchStatus? Status => (ImportBatchStatus?)BatchRow.GetAttributeValue<OptionSetValue>("sprk_batchstatus")?.Value;

    public IReadOnlyList<Entity> RunRows => [.. _rows.Values.Where(row => row.LogicalName == Runs)];

    /// <summary>The run's status and failure code.</summary>
    public (int Status, string? Code) Run(Guid id) =>
        (Row(Runs, id).GetAttributeValue<OptionSetValue>("sprk_status").Value, Row(Runs, id).GetAttributeValue<string>("sprk_errorcode"));

    public void Remove(string table, Guid id) => _rows.Remove((table, id));

    public void Add(Entity row)
    {
        row.RowVersion = "1";
        _rows.Add((row.LogicalName, row.Id), row);
    }

    public void Change(string table, Guid id, params (string Column, object? Value)[] fields)
    {
        var row = Row(table, id);
        foreach (var (column, value) in fields)
        {
            row[column] = value;
        }

        row.RowVersion = (int.Parse(row.RowVersion!) + 1).ToString();
    }

    /// <summary>Another run of the batch.</summary>
    public Guid AddRun(string stage, int attempt, int status, TimeSpan? age = null, TimeSpan? startedAgo = null)
    {
        var id = ImportBatchStageRuns.RunIdFor(Batch, stage, attempt);
        var run = new Entity(Runs, id)
        {
            ["sprk_jobtype"] = new OptionSetValue(8),
            ["sprk_status"] = new OptionSetValue(status),
            ["sprk_importbatch"] = new EntityReference(Batches, Batch),
            ["sprk_currentstage"] = stage,
            ["sprk_idempotencykey"] = ImportBatchStageRuns.IdempotencyKeyFor(Batch, stage, attempt),
            ["sprk_createdbyperson"] = new EntityReference("systemuser", Another),
            ["createdon"] = Now - (age ?? TimeSpan.FromHours(1)),
        };
        if (startedAgo is { } started)
        {
            run["sprk_starteddate"] = Now - started;
        }

        Add(run);
        return id;
    }

    /// <summary>Gives the batch a validation and an approval.</summary>
    public void Approve()
    {
        Validate();
        Change(Batches, Batch,
            ("sprk_batchstatus", new OptionSetValue((int)ImportBatchStatus.Approved)), ("sprk_approval", new EntityReference("sprk_decisionrecord", Approval)),
            ("sprk_approvedmappingversion", 4), ("sprk_approvedreporthash", "aaaa"), ("sprk_triggerpolicyhash", "bbbb"));
    }

    public void Validate() => Change(Batches, Batch,
        ("sprk_batchstatus", new OptionSetValue((int)ImportBatchStatus.Validated)), ("sprk_reporthash", "aaaa"), ("sprk_mappingversion", 4),
        ("sprk_triggerpolicy", "{\"v\":1}"));

    private void SetUp()
    {
        _owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => Owner);
        _entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(async (string table, Guid id, string[] columns, CancellationToken ct) =>
            {
                await CallAsync("read", table, ct);
                if (!_rows.TryGetValue((table, id), out var stored))
                {
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147220969, Message = "does not exist" }, new FaultReason("does not exist"));
                }

                return Copy(stored, columns);
            });
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(async (QueryExpression query, CancellationToken ct) =>
            {
                await CallAsync("list", query.EntityName, ct);
                return new EntityCollection([.. Found(query)]);
            });
        _entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns(async (Entity row, CancellationToken ct) =>
            {
                await CallAsync("create", row.LogicalName, ct);
                if (_rows.ContainsKey((row.LogicalName, row.Id)))
                {
                    throw new InvalidOperationException("duplicate key");
                }

                row["createdon"] = Now;
                Add(row);
                Steps.Add($"create {row.LogicalName}");
                After?.Invoke("create", row.LogicalName);
                return row.Id;
            });
        _entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns(async (string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken ct) =>
            {
                await CallAsync("update", table, ct);
                if (Row(table, id).RowVersion != version)
                {
                    throw new DBConcurrencyException("row changed");
                }

                Change(table, id, [.. fields.Select(f => (f.Key, f.Value is DBNull ? null : (object?)f.Value))]);
                Steps.Add($"update {table}");
                After?.Invoke("update", table);
            });
    }

    private Task CallAsync(string call, string table, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Before?.Invoke(call, table);
        return Task.CompletedTask;
    }

    private static Entity Copy(Entity stored, IEnumerable<string> columns)
    {
        var row = new Entity(stored.LogicalName, stored.Id) { RowVersion = stored.RowVersion };
        foreach (var column in columns.Where(c => stored.GetAttributeValue<object>(c) is not null))
        {
            row[column] = stored[column];
        }

        return row;
    }

    private IEnumerable<Entity> Found(QueryExpression query)
    {
        HashSet<Guid> Asked(string column) => [.. query.Criteria.Conditions.Single(c => c.AttributeName == column).Values.Select(v => (Guid)v)];
        Entity Link(string column, Guid id) => new(query.EntityName, Guid.NewGuid()) { [column] = id };
        return query.EntityName switch
        {
            Runs => RunRows.Where(row => query.Criteria.Conditions.All(c => Meets(row, c))).Select(row => Copy(row, query.ColumnSet.Columns)),
            "systemuserroles" when Asked("systemuserid").Contains(Migration) => OwnRoles.Select(id => Link("roleid", id)),
            "teammembership" when Asked("systemuserid").Contains(Migration) => TeamRoles.Keys.Select(id => Link("teamid", id)),
            "teamroles" => Asked("teamid").SelectMany(team => TeamRoles[team]).Select(id => Link("roleid", id)),
            "role" => Asked("roleid").Where(id => !HiddenRoles.Contains(id)).Select(id => new Entity("role", id) { ["name"] = Roles[id] }),
            _ => throw new NotSupportedException(query.EntityName),
        };
    }

    private static bool Meets(Entity row, ConditionExpression condition) => condition.Values.Single().Equals(
        row.GetAttributeValue<object>(condition.AttributeName) switch
        {
            EntityReference lookup => lookup.Id,
            OptionSetValue option => option.Value,
            var value => value,
        });

    /// <summary>The job in Azure: it accepts every start, and has no execution but those a test names.</summary>
    internal sealed class FakeAzure : HttpMessageHandler
    {
        public List<string> Steps { get; set; } = [];
        public List<string> Bodies { get; } = [];
        public int ReplicaTimeout { get; set; } = 43200;
        public Func<HttpResponseMessage> Start { get; set; } = () => Json(HttpStatusCode.OK, $$"""{"name":"{{Execution}}"}""");
        public Func<HttpResponseMessage>? List { get; set; }
        public List<(Guid Run, string Status)> Executions { get; } = [];

        /// <summary>Runs when a start arrives, with the run it names.</summary>
        public Action<Guid>? OnStart { get; set; }

        public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Post)
            {
                Steps.Add("start");
                Bodies.Add(await request.Content!.ReadAsStringAsync(CancellationToken.None));
                using var body = System.Text.Json.JsonDocument.Parse(Bodies[^1]);
                OnStart?.Invoke(body.RootElement.GetProperty("containers")[0].GetProperty("args")[5].GetGuid());
                return Start();
            }

            if (!request.RequestUri!.AbsolutePath.EndsWith("/executions", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, $$$$"""{"properties":{"configuration":{"replicaTimeout":{{{{ReplicaTimeout}}}}},"template":{"containers":[{"name":"j","image":"i"}]}}}""");
            }

            return List?.Invoke() ?? Json(HttpStatusCode.OK, $$"""{"value":[{{string.Join(",", Executions.Select(One))}}]}""");
        }

        private static string One((Guid Run, string Status) e) =>
            $$$$"""{"name":"{{{{Execution}}}}","properties":{"status":"{{{{e.Status}}}}","template":{"containers":[{"name":"j","args":["--stage","map","--batch","{{{{Batch}}}}","--correlation-id","{{{{e.Run}}}}"]}]}}}""";
    }

    private sealed class Token : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct) => throw new NotSupportedException();

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct) => new(new AccessToken("made-up-token", DateTimeOffset.MaxValue));
    }

    /// <summary>The world's time; the waits between two looks at Azure pass at once and no limit runs out.</summary>
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state,
                dueTime == OnboardingJobStarter.LookUpInterval ? TimeSpan.FromMilliseconds(5) : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }
}
