// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: #2625 — the world the inbound-mail resume tests run in. The REAL IncomingCommunicationJobHandler,
//     IncomingCommunicationProcessor, association engine, create-time filing helper, container resolver, notification service and
//     idempotency service, over in-memory module boundaries (ADR-038 §4): Dataverse, SharePoint Embedded, Graph, the cache, the queue.

using System.Data;
using System.Net;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Entity = Microsoft.Xrm.Sdk.Entity;
using PointerWorld = TestRecordContainerResolver.DocumentPointerWorld;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>How a run is ended after one of its effects.</summary>
public enum RunEnd
{
    /// <summary>The host stops: its token is cancelled. What runs without the token still runs.</summary>
    HostStops,

    /// <summary>The process dies: nothing happens any more, not even the release of the lock.</summary>
    ProcessDies,

    /// <summary>The call that did the work answers with an unknown error.</summary>
    UnknownError,
}

/// <summary>One mail environment that outlives its runs: deliver, stop, change something, deliver again.</summary>
internal sealed class InboundMailWorld
{
    public const string Mailbox = "intake@contoso.com";
    public const string OtherMailbox = "claims@contoso.com";
    public static readonly Guid MailboxId = Guid.Parse("26250000-0000-4000-8000-000000000071");
    public static readonly Guid OtherMailboxId = Guid.Parse("26250000-0000-4000-8000-000000000072");
    public const string GraphId = "graph-msg-2625";
    public const string InternetId = "<inbound-2625@firm.example>";
    public const string Subject = "Kestrel exhibits";
    public const string Sender = "counsel@firm.example";
    public const string MatterName = "Kestrel v Harrier";

    public const string ArchiveDrive = "b!archive";
    public const string SecureDrive = "b!secure";

    public static readonly Guid Matter = Guid.Parse("26250000-0000-4000-8000-0000000000a1");
    public static readonly Guid SecureMatter = Guid.Parse("26250000-0000-4000-8000-0000000000a2");
    public static readonly Guid OtherMatter = Guid.Parse("26250000-0000-4000-8000-0000000000a4");
    public static readonly Guid SecureMatterWithoutContainer = Guid.Parse("26250000-0000-4000-8000-0000000000a3");
    public static readonly Guid MatterOwner = Guid.Parse("26250000-0000-4000-8000-0000000000b1");
    public static readonly Guid SecureTeam = Guid.Parse("26250000-0000-4000-8000-0000000000b2");
    public static readonly Guid Reader = Guid.Parse("26250000-0000-4000-8000-0000000000d1");
    public static readonly Guid NonReader = Guid.Parse("26250000-0000-4000-8000-0000000000d2");
    public static readonly Guid Thread = Guid.Parse("26250000-0000-4000-8000-0000000000e1");
    /// <summary>The default team of the matters' business unit, which owns what is filed to them (a mirrored world).</summary>
    public static readonly Guid UnitTeam = Guid.Parse("26250000-0000-4000-8000-0000000000b3");
    private static readonly Guid BusinessUnit = Guid.Parse("26250000-0000-4000-8000-0000000000f1");

    private readonly Dictionary<Guid, long> _versions = new();
    private CancellationTokenSource _host = new();
    private int _stopAt = -1;
    private RunEnd _end;
    private long _version = 100;
    private int _deletedCommunications;

    /// <param name="mirrored">The association engine writes as in production: around its write runs the real email-document mirror, and
    /// a move of the regarding pair goes through the real owner step (<see cref="MirrorScopes"/>).</param>
    /// <param name="services">What a test adds to the processor's scopes (task 040: the email door).</param>
    public InboundMailWorld(bool mirrored = false, Action<IServiceCollection>? services = null)
    {
        _mirrored = mirrored;
        _services = services;
        Pointers = new PointerWorld { ArchiveContainerId = ArchiveDrive };
        Pointers.BusinessUnits[BusinessUnit] = (TestRecordContainerResolver.PointerWorldRootBusinessUnit, "b!bu");
        Pointers.SecureClaims[SecureDrive] = ("sprk_matter", SecureMatter);
        AddMatter(Matter, secure: false, container: null);
        AddMatter(OtherMatter, secure: false, container: null);
        AddMatter(SecureMatter, secure: true, container: SecureDrive);
        AddMatter(SecureMatterWithoutContainer, secure: true, container: null);
        Seed(new Entity(CommunicationInternalOnlyFloor.ThreadEntity, Thread)
        {
            [CommunicationInternalOnlyFloor.ThreadPrivacyField] = new OptionSetValue((int)ThreadPrivacyState.Open),
        });
        Attachments =
        [
            new("att-1", "report.pdf", Bytes(1)),
            new("att-2", "report.pdf", Bytes(2)),
            new("att-3", "brief.docx", Bytes(3)),
            new("att-4", "logo.png", Bytes(4, 900)),
        ];
        Cache = new WorldCache(this);
        Locks = new LockRedis(Clock) { BeforeCommand = LocksAnswerAsync };
        Provider = BuildProvider();
        Processor = BuildProcessor();
        Handler = new IncomingCommunicationJobHandler(Processor, Notifications, Options, new WorldLogger<IncomingCommunicationJobHandler>(Log));
    }

    // ── What a test sets ───────────────────────────────────────────────────────────────────────────────────────────

    public sealed record MailFile(string Id, string Name, byte[] Content)
    {
        /// <summary>The message lists the file without its content; it is read on its own.</summary>
        public bool ListedWithoutContent { get; init; }

        /// <summary>The file cannot be read on its own either.</summary>
        public bool ContentUnreadable { get; set; }

        /// <summary>The Graph type of the attachment: a file, an attached email (item) or a link (reference).</summary>
        public string Kind { get; init; } = "fileAttachment";
    }

    public List<MailFile> Attachments { get; set; }

    public string? InternetMessageId { get; set; } = InternetId;

    /// <summary>The message's own headers.</summary>
    public List<(string Name, string Value)> Headers { get; } = [];

    /// <summary>The address in From; null: the message has none.</summary>
    public string? From { get; set; } = Sender;

    public string ReceivedAt { get; set; } = "2026-12-20T09:00:00Z";

    /// <summary>The mailbox accounts cannot be read.</summary>
    public bool AccountsDown { get; set; }

    /// <summary>The thread the resolver puts the message on; null when threading fails.</summary>
    public Guid? GivenThread { get; set; } = Thread;

    /// <summary>What the association engine finds; <see langword="null"/>: nothing.</summary>
    public EntityReference? Match { get; set; } = new("sprk_matter", Matter);

    /// <summary>How sure it is: at 0.6 the filing is Suggested, from the auto-file threshold (0.85) it is Resolved.</summary>
    public double MatchConfidence { get; set; } = 0.6;

    /// <summary>What the association engine finds besides <see cref="Match"/>, as sure as that.</summary>
    public List<EntityReference> FurtherMatches { get; } = [];

    /// <summary>The message is no longer in the mailbox.</summary>
    public bool MessageGone { get; set; }

    /// <summary>The 404 code Graph answers to the read of the message, when the mailbox itself cannot be read.</summary>
    public string? MailboxNotFound { get; set; }

    /// <summary>How many attachments the message itself lists; the rest is only in its attachment collection. A list that is cut names a
    /// next page, except an empty one.</summary>
    public int ListedWithTheMessage { get; set; } = int.MaxValue;

    /// <summary>What the message says about having attachments; <see langword="null"/>: the truth.</summary>
    public bool? SaysItHasAttachments { get; set; }

    /// <summary>How many attachments one page of the attachment collection holds.</summary>
    public int AttachmentPageSize { get; set; } = int.MaxValue;

    /// <summary>A fault for an operation by its name, before it does anything ("read sprk_document", "upload …_brief.docx").</summary>
    public Func<string, Exception?>? Fault { get; set; }

    /// <summary>Runs inside an operation, before it does anything: what another run or a person does at that moment.</summary>
    public Func<string, Task>? During { get; set; }

    /// <summary>The attachment text the rung saw, per evaluation.</summary>
    public List<string?> MatchedText { get; } = [];

    public WorldClock Clock { get; } = new();

    public PointerWorld Pointers { get; }

    public CallerRecordAccessProbeDouble Access { get; } = new();

    public CommunicationOptions Settings { get; } = new()
    {
        ArchiveContainerId = ArchiveDrive,
        OwnershipHoldAlertUserIds = [Reader, NonReader],
    };

    private IOptions<CommunicationOptions> Options => Microsoft.Extensions.Options.Options.Create(Settings);

    // ── What a run leaves ──────────────────────────────────────────────────────────────────────────────────────────

    public Dictionary<(string Table, Guid Id), Entity> Rows { get; } = new();

    public Drive Files { get; } = new();

    public WorldCache Cache { get; }

    /// <summary>The Redis that holds the runs' processing locks (#4300). It is unreachable whenever <see cref="Cache"/> is for a lock's key.</summary>
    public LockRedis Locks { get; }

    private Task LocksAnswerAsync(string command)
    {
        const string key = "idempotency:processing-lock:";
        if (Dead) return Task.FromException(new OperationCanceledException("the process is gone"));
        return Cache.Down?.Invoke(key) == true || (command == LockRedis.Read && Cache.ReadsDown?.Invoke(key) == true)
            ? Task.FromException(new TimeoutException("cache unavailable"))
            : Task.CompletedTask;
    }

    /// <summary>Every effect of every run, in order.</summary>
    public List<string> Effects { get; } = [];

    public List<Guid> AnalysisJobs { get; } = [];
    public List<PostUploadIndexingRequest> IndexJobs { get; } = [];
    public List<Guid> Arrived { get; } = [];
    public List<ThreadResolutionRequest> ThreadRequests { get; } = [];
    public List<NormalizedMessage> Enrichments { get; } = [];
    public int ReadMarks { get; private set; }

    public sealed record LogLine(LogLevel Level, string Text, Exception? Exception);

    public List<LogLine> Log { get; } = [];

    public IncomingCommunicationProcessor Processor { get; }
    public IncomingCommunicationJobHandler Handler { get; }
    public ServiceProvider Provider { get; }
    private NotificationService Notifications { get; set; } = null!;

    public IReadOnlyList<Entity> All(string table) => Rows.Where(r => r.Key.Table == table).Select(r => r.Value).ToList();

    public Entity Communication => All("sprk_communication").Single();

    public IReadOnlyList<Entity> Documents => All("sprk_document");

    public IReadOnlyList<Entity> Archives => Documents.Where(d => d.GetAttributeValue<bool?>("sprk_isemailarchive") == true).ToList();

    public Entity Document(string name) => Documents.Single(d => d.GetAttributeValue<string>("sprk_documentname") == name);

    public IReadOnlyList<Entity> AttachmentRows => All("sprk_communicationattachment");

    /// <summary>The in-app notifications to <paramref name="user"/>.</summary>
    public IReadOnlyList<Entity> Notices(Guid user) =>
        All("appnotification").Where(n => n.GetAttributeValue<EntityReference>("ownerid").Id == user).ToList();

    public bool Has(string marker) => Cache.Has($"{InboundRun.KeyFor(GraphId)}:{marker}");

    // ── Deliveries ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One delivery of the message's job through the real handler.</summary>
    /// <param name="createdAt">When the job was made: now, or for a job sent again its first day.</param>
    public async Task<JobOutcome> DeliverAsync(
        int delivery = 1, Guid? jobId = null, string graphId = GraphId, string mailbox = Mailbox, DateTimeOffset? createdAt = null)
    {
        var job = new JobContract
        {
            JobId = jobId ?? Guid.Parse("26250000-0000-4000-8000-0000000000c1"),
            JobType = IncomingCommunicationJobHandler.JobTypeName,
            Attempt = delivery,
            MaxAttempts = 5,
            DeliveryCount = delivery,
            CreatedAt = createdAt ?? Clock.Now,
            Payload = JsonSerializer.SerializeToDocument(new { Resource = $"users/{mailbox}/messages/{graphId}", MessageId = graphId }),
        };
        return await Handler.ProcessAsync(job, _host.Token);
    }

    /// <summary>The next run ends after its effect number <paramref name="effect"/> (from 0).</summary>
    public void EndAfter(int effect, RunEnd end)
    {
        _stopAt = Effects.Count + effect;
        _end = end;
    }

    /// <summary>The next run ends after the first effect that starts with <paramref name="effect"/>.</summary>
    public void EndAfter(string effect, RunEnd end)
    {
        _stopName = effect;
        _end = end;
    }

    private string? _stopName;

    /// <summary>The host is back and the locks of a dead run have expired.</summary>
    public void Restart(TimeSpan? after = null)
    {
        Dead = false;
        _stopAt = -1;
        _stopName = null;
        _host = new CancellationTokenSource();
        Clock.Now += after ?? InboundRun.LockDuration + TimeSpan.FromMinutes(1);
    }

    public bool Dead { get; private set; }

    /// <summary>Before an operation: a dead process does nothing, a stopped host's calls are cancelled, a scripted fault throws.</summary>
    public async Task GateAsync(string operation, CancellationToken ct)
    {
        if (Dead)
            throw new OperationCanceledException("the process is gone");
        ct.ThrowIfCancellationRequested();
        if (During is { } during)
            await during(operation);
        if (Fault?.Invoke(operation) is { } fault)
            throw fault;
    }

    public void Effect(string effect)
    {
        Effects.Add(effect);
        if (Effects.Count - 1 != _stopAt && (_stopName is null || !effect.StartsWith(_stopName, StringComparison.Ordinal)))
            return;

        (_stopAt, _stopName) = (-1, null);
        switch (_end)
        {
            case RunEnd.HostStops:
                _host.Cancel();
                break;
            case RunEnd.ProcessDies:
                Dead = true;
                throw new OperationCanceledException("the process is gone");
            default:
                throw new InvalidOperationException($"unknown error over {Subject} and report.pdf");
        }
    }

    // ── Rows ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A row as if it had been there.</summary>
    public Entity Seed(Entity row)
    {
        Rows[(row.LogicalName, row.Id)] = row;
        _versions[row.Id] = ++_version;
        if (row.LogicalName is "sprk_matter" or "sprk_communication" or CommunicationInternalOnlyFloor.ThreadEntity)
            Pointers.Rows[(row.LogicalName, row.Id)] = row; // one Dataverse: the container resolver reads the same row
        return row;
    }

    /// <summary>What a person changes on a row.</summary>
    public void Change(Entity row, params (string Column, object? Value)[] values)
    {
        foreach (var (column, value) in values)
        {
            if (value is null) row.Attributes.Remove(column);
            else row[column] = value;
            if (column == "ownerid" && value is EntityReference { LogicalName: "team" }) row["owningteam"] = value; // Dataverse keeps the two alike
        }

        _versions[row.Id] = ++_version;
    }

    /// <summary>The record the index job files a document's chunks under when it runs now: the real rule, over this world's rows.</summary>
    public async Task<string?> IndexParentAsync(PostUploadIndexingRequest job)
    {
        if (job.ParentEntity is not null)
            return $"sent with the job: {job.ParentEntity.EntityId}";
        var decision = await TestDocumentIndexParentResolver.Over(_dataverse).DecideAsync(job.DocumentId, CancellationToken.None);
        return decision.RowUnreadable ? "row unreadable" : decision.Parent?.EntityId;
    }

    /// <summary>A person files the email to <paramref name="matter"/>, whose records <paramref name="team"/> owns.</summary>
    public void Refile(Guid matter, Guid team) => Change(Communication,
        ("sprk_regardingmatter", new EntityReference("sprk_matter", matter)), ("sprk_regardingrecordid", matter.ToString("D")),
        ("ownerid", new EntityReference("team", team)));

    private void AddMatter(Guid id, bool secure, string? container)
    {
        var matter = new Entity("sprk_matter", id)
        {
            ["sprk_issecure"] = secure,
            ["sprk_mattername"] = MatterName,
            ["ownerid"] = new EntityReference("systemuser", MatterOwner),
            ["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnit),
        };
        if (container is not null)
            matter["sprk_containerid"] = container;
        Seed(matter);
    }

    private static Entity Copy(Entity row, IEnumerable<string>? columns = null)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var (column, value) in row.Attributes)
            if (columns is null || columns.Contains(column))
                copy[column] = value;
        return copy;
    }

    /// <summary>The row as a read answers it, with its version.</summary>
    private Entity Read(Entity row, IEnumerable<string>? columns = null)
    {
        var copy = Copy(row, columns);
        copy.RowVersion = _versions[row.Id].ToString(System.Globalization.CultureInfo.InvariantCulture);
        return copy;
    }

    private static FaultException<OrganizationServiceFault> DataverseFault(int code, string message) =>
        new(new OrganizationServiceFault { ErrorCode = code, Message = message }, message);

    private async Task<Entity> RetrieveAsync(string table, Guid id, string[] columns, CancellationToken ct)
    {
        await GateAsync($"read {table}", ct);
        if (!Rows.TryGetValue((table, id), out var row))
            throw DataverseFault(-2147220969, $"{table} With Id = {id} Does Not Exist");
        var copy = Read(row, columns);
        if (columns.Contains("versionnumber"))
            copy["versionnumber"] = _versions[id];
        return copy;
    }

    private async Task<Guid> CreateAsync(Entity row, CancellationToken ct)
    {
        await GateAsync($"create {row.LogicalName}", ct);
        var id = row.Id == Guid.Empty ? Guid.NewGuid() : row.Id;
        if (Rows.ContainsKey((row.LogicalName, id)))
            throw DataverseFault(-2147220937, "Cannot insert duplicate key.");
        var stored = Copy(row);
        stored.Id = id;
        if (!stored.Contains("createdon")) stored["createdon"] = Clock.Now.UtcDateTime;
        if (!stored.Contains("statecode")) stored["statecode"] = new OptionSetValue(0);
        if (!stored.Contains("ownerid")) stored["ownerid"] = new EntityReference("systemuser", TestRecordContainerResolver.PointerWorldBffUser);
        if (!stored.Contains("owningbusinessunit")) stored["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnit);
        Seed(stored);
        Effect($"create {row.LogicalName}");
        return id;
    }

    private async Task UpdateAsync(string table, Guid id, Dictionary<string, object> fields, CancellationToken ct)
    {
        await GateAsync($"update {table}", ct);
        if (!Rows.TryGetValue((table, id), out var row))
            throw DataverseFault(-2147220969, $"{table} With Id = {id} Does Not Exist");
        Change(row, fields.Select(f => (f.Key, f.Value is DBNull ? null : (object?)f.Value)).ToArray());
        Effect($"update {table} {string.Join(",", fields.Keys.Order(StringComparer.Ordinal))}");
    }

    private async Task<EntityCollection> QueryAsync(QueryExpression query, CancellationToken ct)
    {
        await GateAsync($"query {query.EntityName}", ct);
        var matches = All(query.EntityName).Where(row => Holds(row, query.Criteria));
        return new EntityCollection(matches.Take(query.TopCount ?? int.MaxValue).Select(r => Read(r)).ToList());
    }

    private static bool Holds(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(c => Holds(row, c)).Concat(filter.Filters.Select(f => Holds(row, f))).ToList();
        return parts.Count == 0 || (filter.FilterOperator == LogicalOperator.And ? parts.All(p => p) : parts.Any(p => p));
    }

    private static bool Holds(Entity row, ConditionExpression condition)
    {
        var held = row.Attributes.TryGetValue(condition.AttributeName, out var value) ? Plain(value) : null;
        if (condition.AttributeName == row.LogicalName + "id") held = row.Id;
        return condition.Operator switch
        {
            ConditionOperator.Equal => held is not null && held.Equals(Plain(condition.Values[0])),
            ConditionOperator.NotEqual => !Equals(held, Plain(condition.Values[0])),
            ConditionOperator.In => condition.Values.Any(v => Equals(held, Plain(v))),
            ConditionOperator.Null => held is null,
            ConditionOperator.NotNull => held is not null,
            _ => throw new NotSupportedException($"The mail world does not model {condition.Operator}."),
        };

        static object? Plain(object? v) => v switch { EntityReference r => r.Id, OptionSetValue o => o.Value, _ => v };
    }

    private Mock<IDataverseService> Dataverse()
    {
        var dv = new Mock<IDataverseService>();
        dv.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken ct) => RetrieveAsync(table, id, columns, ct));
        dv.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken ct) => CreateAsync(row, ct));
        dv.Setup(d => d.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken ct) => UpdateAsync(table, id, fields, ct));
        dv.Setup(d => d.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken ct) =>
                version == _versions[id].ToString(System.Globalization.CultureInfo.InvariantCulture)
                    ? UpdateAsync(table, id, fields, ct)
                    : Task.FromException(new DBConcurrencyException("the row version does not match")));
        dv.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) => QueryAsync(query, ct));
        dv.WithUnsecuredFilingColumns();
        dv.Setup(d => d.GetColumnMetadataAsync("sprk_communication", It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnsecuredFilingColumns.With(PrivateContextColumns.All.ToDictionary(
                c => c, c => new ColumnMetadata(c, "Lookup", true, true, null), StringComparer.OrdinalIgnoreCase)));

        dv.Setup(d => d.ExistsCommunicationByGraphMessageIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string id, CancellationToken ct) =>
            {
                await GateAsync("exists sprk_communication", ct);
                return ByGraphId(id) is not null;
            });
        dv.Setup(d => d.GetCommunicationByGraphMessageIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string id, CancellationToken ct) =>
            {
                await GateAsync("find sprk_communication", ct);
                return ByGraphId(id) is { } row ? new Entity("sprk_communication", row.Id) : null;
            });
        dv.Setup(d => d.GetCommunicationByInternetMessageIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string id, CancellationToken ct) =>
            {
                await GateAsync("find sprk_communication by internet id", ct);
                return ByInternetId(id) is { } row ? new Entity("sprk_communication", row.Id) : null;
            });
        dv.Setup(d => d.CreateCommunicationRaceProofAsync(It.IsAny<Entity>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(async (Entity row, string? internetId, CancellationToken ct) =>
            {
                if (!string.IsNullOrWhiteSpace(internetId) && ByInternetId(internetId) is { } canonical)
                    return (canonical.Id, true);
                row.Id = Guid.Parse($"26250000-0000-4000-8000-{All("sprk_communication").Count + _deletedCommunications + 1:x12}");
                return (await CreateAsync(row, ct), false);
            });
        dv.Setup(d => d.QueryCommunicationAccountsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => AccountsDown
                ? throw new TimeoutException("accounts unavailable")
                : [Account(MailboxId, Mailbox), Account(OtherMailboxId, OtherMailbox)]);
        return dv;

        Entity? ByGraphId(string id) =>
            All("sprk_communication").FirstOrDefault(r => r.GetAttributeValue<string>("sprk_graphmessageid") == id);
        Entity? ByInternetId(string id) =>
            All("sprk_communication").FirstOrDefault(r => r.GetAttributeValue<string>("sprk_internetmessageid") == id);

        static Entity Account(Guid id, string mailbox) => new("sprk_communicationaccount", id)
        {
            ["sprk_emailaddress"] = mailbox,
            ["sprk_name"] = mailbox,
            ["sprk_receiveenabled"] = true,
            ["sprk_autocreaterecords"] = true,
            ["sprk_accounttype"] = new OptionSetValue(100000000),
        };
    }

    /// <summary>Markers an earlier run over this message left.</summary>
    public async Task MarkAsync(params string[] markers)
    {
        using var scope = Provider.CreateScope();
        var run = new InboundRun(scope.ServiceProvider.GetRequiredService<IIdempotencyService>(), GraphId, Guid.NewGuid(), NullLogger.Instance);
        foreach (var marker in markers)
            await run.MarkAsync(marker);
    }

    /// <summary>A row is deleted.</summary>
    public void Delete(Entity row)
    {
        Rows.Remove((row.LogicalName, row.Id));
        if (row.LogicalName == "sprk_communication")
            _deletedCommunications++; // the next row gets an id of its own
        Pointers.Rows.Remove((row.LogicalName, row.Id));
    }

    // ── Composition ────────────────────────────────────────────────────────────────────────────────────────────────

    private IDataverseService _dataverse = null!;

    private ServiceProvider BuildProvider()
    {
        _dataverse = Dataverse().Object;
        Notifications = new NotificationService(_dataverse, NullLogger<NotificationService>.Instance);

        var filter = new Mock<IEmailAttachmentProcessor>();
        filter.Setup(f => f.ShouldFilterAttachment(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>()))
            .Returns((string name, long size, string? _) => name == "image001.png" || (name == "logo.png" && size < 5_000));

        var indexing = new Mock<IPostUploadIndexingEnqueuer>();
        indexing.Setup(i => i.EnqueueAppOnlyIfApplicableAsync(It.IsAny<PostUploadIndexingRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (PostUploadIndexingRequest request, CancellationToken ct) =>
            {
                await GateAsync("enqueue index", ct);
                IndexJobs.Add(request);
                Effect("enqueue index");
                return null!;
            });

        var registry = new Mock<ISecurableEntityRegistry>();
        IReadOnlySet<string> roots = new HashSet<string>(StringComparer.Ordinal) { "sprk_project", "sprk_matter", "sprk_workassignment" };
        registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
        registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddScoped<IIdempotencyService>(_ => new IdempotencyService(Cache, Locks.NewStore(), NullLogger<IdempotencyService>.Instance, Clock));
        services.AddScoped(_ => Spe());
        services.AddScoped(_ => filter.Object);
        services.AddScoped(_ => indexing.Object);
        services.AddScoped(_ => Pointers.Build());
        services.AddScoped(sp => new CommunicationContainerResolver(
            sp.GetRequiredService<RecordContainerResolver>(), registry.Object, NullLogger<CommunicationContainerResolver>.Instance));
        services.AddSingleton(CoreAncestorResolverFixtures.Inert());
        services.AddScoped<CallerRecordAccessProbe>(_ => Access);
        services.AddScoped(_ => new Sprk.Bff.Api.Services.Signals.Actions.InquiryReplyTodoCreator(
            _dataverse, CoreAncestorResolverFixtures.Inert(), new RecordOwnershipResolverDouble(), _dataverse, Clock,
            NullLogger<Sprk.Bff.Api.Services.Signals.Actions.InquiryReplyTodoCreator>.Instance));
        _services?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private IncomingCommunicationProcessor BuildProcessor()
    {
        var graph = new Mock<IGraphClientFactory>();
        graph.Setup(g => g.ForApp()).Returns(() => new GraphServiceClient(new HttpClient(new MailboxHandler(this))));

        var jobs = new Mock<JobSubmissionService>(
            MockBehavior.Loose, Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions()),
            Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns(async (JobContract job, CancellationToken ct) =>
            {
                await GateAsync("enqueue analysis", ct);
                AnalysisJobs.Add(Guid.Parse(job.SubjectId));
                Effect("enqueue analysis");
            });

        var enrichment = new Mock<ICommunicationEnrichmentService>();
        enrichment.Setup(e => e.EnrichAsync(
                It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid _, CommunicationDirection _, NormalizedMessage message, Guid? _, CancellationToken ct) =>
            {
                await GateAsync("enrich", ct);
                Enrichments.Add(message);
                Effect("enrich");
            });

        var threads = new Mock<IThreadResolver>();
        threads.Setup(t => t.ResolveAndAssignThreadAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (ThreadResolutionRequest request, CancellationToken ct) =>
            {
                await GateAsync("thread", ct);
                ThreadRequests.Add(request);
                if (GivenThread is not { } thread)
                    return (Guid?)null;
                Change(Rows[("sprk_communication", request.CommunicationId)],
                    ("sprk_communicationthread", new EntityReference(CommunicationInternalOnlyFloor.ThreadEntity, thread)));
                Effect("thread");
                return thread;
            });

        var rung = new Mock<IAssociationRung>();
        rung.SetupGet(r => r.Kind).Returns(RungKind.ExplicitReference);
        rung.Setup(r => r.EvaluateAsync(It.IsAny<NormalizedMessage>(), It.IsAny<AssociationContext>(), It.IsAny<CancellationToken>()))
            .Returns(async (NormalizedMessage message, AssociationContext _, CancellationToken ct) =>
            {
                await GateAsync("associate", ct);
                MatchedText.Add(message.AttachmentText);
                return [.. new[] { Match }.Concat(FurtherMatches).OfType<EntityReference>().Select(match => new RungMatch
                {
                    RegardingFieldName = $"sprk_regarding{match.LogicalName["sprk_".Length..]}", Target = match,
                    Confidence = MatchConfidence, Provenance = "test", Rung = RungKind.ExplicitReference,
                })];
            });

        var text = new Mock<ITextExtractor>();
        text.Setup(t => t.IsSupported(It.IsAny<string>())).Returns(true);
        text.Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream _, string name, CancellationToken _) =>
                TextExtractionResult.Succeeded($"text of {name}", TextExtractionMethod.Native));

        return new IncomingCommunicationProcessor(
            graph.Object,
            _dataverse,
            _dataverse,
            new CommunicationAccountService(_dataverse, _dataverse, Mock.Of<IDistributedCache>(), Mock.Of<ILogger<CommunicationAccountService>>()),
            new IncomingAssociationResolver(
                [rung.Object], _dataverse, _dataverse, AssociationTestSupport.Mapper(), CoreAncestorResolverFixtures.Inert(),
                new RecordOwnershipResolverDouble(), new WorldLogger<IncomingAssociationResolver>(Log),
                scopes: _mirrored ? MirrorScopes() : null),
            new GraphMessageNormalizer(),
            new GraphMessageToEmlConverter(),
            Provider.GetRequiredService<IServiceScopeFactory>(),
            jobs.Object,
            Notifications,
            enrichment.Object,
            Options,
            text.Object,
            Microsoft.Extensions.Options.Options.Create(new AttachmentMatchOptions { Enabled = true }),
            new ConfigurationBuilder().Build(),
            new RecordOwnershipResolverDouble(),
            new WorldLogger<IncomingCommunicationProcessor>(Log),
            threadResolver: threads.Object,
            arrivedProducer: Producer());
    }

    /// <summary>The real producer: an emit is its read of the communication (it stops there, without a thread to signal).</summary>
    private CommunicationArrivedProducer Producer()
    {
        var reads = new Mock<IGenericEntityService>();
        reads.Setup(r => r.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, Guid id, string[] _, CancellationToken ct) =>
            {
                await GateAsync("arrived", ct);
                Arrived.Add(id);
                Effect("arrived");
                return new Entity("sprk_communication", id);
            });
        static T Unused<T>() => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));
        return new CommunicationArrivedProducer(
            reads.Object, Unused<CommunicationFanOutTargetingService>(), Unused<Sprk.Bff.Api.Services.Notifications.OutboxService>(),
            Unused<Sprk.Bff.Api.Services.Notifications.SignalRDeliveryService>(),
            Mock.Of<Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam>(), Mock.Of<IServiceScopeFactory>(),
            NullLogger<CommunicationArrivedProducer>.Instance);
    }

    private readonly bool _mirrored;
    private readonly Action<IServiceCollection>? _services;

    /// <summary>The scope the mirror is resolved from, as the host composes it: the real mirror and the real owner resolver over this
    /// world's rows. What runs after a re-file (shares, stamps) keeps to a world of its own.</summary>
    private IServiceScopeFactory MirrorScopes()
    {
        Seed(new Entity("businessunit", BusinessUnit) { ["businessunitid"] = BusinessUnit, ["name"] = "Unit of the matter" });
        Seed(new Entity("team", UnitTeam)
        {
            ["teamid"] = UnitTeam,
            ["name"] = "Unit of the matter",
            ["businessunitid"] = new EntityReference("businessunit", BusinessUnit),
            ["isdefault"] = true,
            ["teamtype"] = new OptionSetValue(0),
        });
        var after = SecureChildShareWorld.Standard();
        var children = SecureChildShareWorld.ReconcilerOver(
            () => after, new FakeRecordShareTable(), null!);
        var services = new ServiceCollection();
        Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver? owners = null;
        services.AddScoped(_ => new EmailDocumentFilingMirror(
            owners!, SecureChildShareWorld.RestamperOver(() => after), children,
            _dataverse, new WorldLogger<EmailDocumentFilingMirror>(Log)));
        var scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        owners = new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver(
            _dataverse, new ConfigurationBuilder().Build(),
            new WorldLogger<Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver>(Log), scopes: scopes);
        return scopes;
    }

    private SpeFileStore Spe()
    {
        var gcf = Mock.Of<IGraphClientFactory>();
        var spe = new Mock<SpeFileStore>(
            MockBehavior.Strict,
            new ContainerOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<ContainerOperations>>()),
            new DriveItemOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<DriveItemOperations>>()),
            new UploadSessionManager(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
            new UserOperations(gcf, Mock.Of<ILogger<UserOperations>>()),
            null!);
        // Only the upload that never replaces is set up: any other upload is a call on a strict double and fails the test.
        spe.Setup(s => s.UploadSmallAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), ConflictBehavior.Fail, It.IsAny<CancellationToken>()))
            .Returns(async (string drive, string path, Stream content, ConflictBehavior _, CancellationToken ct) =>
            {
                await GateAsync($"upload {path}", ct);
                if (Files.At(drive, path) is not null)
                    throw new SpaarkeStorageException("conflict", statusCode: 409);
                using var bytes = new MemoryStream();
                await content.CopyToAsync(bytes, CancellationToken.None);
                var item = Put(drive, path, bytes.ToArray());
                Effect($"upload {path}");
                return (FileHandleDto?)new FileHandleDto(
                    item.Id, path, null, bytes.Length, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, false, null);
            });
        spe.Setup(s => s.GetDriveItemByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string drive, string path, CancellationToken ct) =>
            {
                await GateAsync($"find {path}", ct);
                return Files.At(drive, path) is { } item
                    ? new SpeDriveItemSummary(item.Id, item.Name, item.Bytes.Length, null, null, null, null, null, null)
                    : null;
            });
        spe.Setup(s => s.GetItemCreatorAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string drive, string item, CancellationToken ct) =>
            {
                await GateAsync("read item", ct);
                return Files.Item(drive, item) is { } found ? new SpeItemCreator(found.Name, null, null) : null;
            });
        return spe.Object;
    }

    /// <summary>A file in a container, written by the server.</summary>
    public DriveFile Put(string drive, string name, byte[] bytes)
    {
        var item = Files.Add(drive, name, bytes);
        Pointers.Items[(drive, item.Id)] =
            new SpeItemCreator(name, null, TestRecordContainerResolver.PointerWorldBffApplicationId.ToString("D"), bytes.Length);
        return item;
    }

    internal sealed class DriveFile(string id, string drive, string name, byte[] bytes)
    {
        public string Id { get; } = id;
        public string Drive { get; set; } = drive;
        public string Name { get; set; } = name;
        public byte[] Bytes { get; set; } = bytes;
    }

    /// <summary>The containers' files, by drive and name (every stored path is flat).</summary>
    internal sealed class Drive
    {
        public List<DriveFile> Items { get; } = [];
        private int _next;

        public DriveFile? At(string drive, string name) =>
            Items.FirstOrDefault(i => i.Drive == drive && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));

        public DriveFile? Item(string drive, string id) => Items.FirstOrDefault(i => i.Drive == drive && i.Id == id);

        public IReadOnlyList<string> Names => Items.Select(i => i.Name).ToList();

        public byte[]? BytesOf(string itemId) => Items.FirstOrDefault(i => i.Id == itemId)?.Bytes;

        public DriveFile Add(string drive, string name, byte[] bytes)
        {
            var item = new DriveFile($"item-{++_next}", drive, name, bytes);
            Items.Add(item);
            return item;
        }
    }

    public static byte[] Bytes(byte seed, int length = 30_000) =>
        Enumerable.Range(0, length).Select(i => (byte)((i * 7 + seed) % 251)).ToArray();

    /// <summary>Graph, as far as the inbound path asks it.</summary>
    private sealed class MailboxHandler(InboundMailWorld world) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Patch)
            {
                await world.GateAsync("mark read", cancellationToken);
                world.ReadMarks++;
                world.Effect("mark read");
                return Json(HttpStatusCode.OK, new { id = "patched" });
            }

            var ofTheList = path.EndsWith("/attachments", StringComparison.Ordinal);
            await world.GateAsync(
                ofTheList ? "list attachments" : path.Contains("/attachments/", StringComparison.Ordinal) ? "fetch attachment" : "fetch message",
                cancellationToken);
            if (world.MailboxNotFound is { } code)
                return Json(HttpStatusCode.NotFound, new { error = new { code, message = "no such mailbox" } });
            if (world.MessageGone)
                return Json(HttpStatusCode.NotFound, new { error = new { code = "ErrorItemNotFound", message = "gone" } });

            var segments = path.Split('/');
            if (ofTheList)
            {
                var query = request.RequestUri.Query;
                var skip = query.Contains("page=", StringComparison.Ordinal) ? int.Parse(query[(query.IndexOf("page=", StringComparison.Ordinal) + 5)..]) : 0;
                var page = world.Attachments.Skip(skip).Take(world.AttachmentPageSize).ToList();
                var body = new Dictionary<string, object?>
                {
                    ["value"] = page.Select(a => Attachment(a, withContent: !a.ListedWithoutContent)).ToArray(),
                };
                if (skip + page.Count < world.Attachments.Count)
                    body["@odata.nextLink"] = $"https://graph.microsoft.com/v1.0{path["/v1.0".Length..]}?page={skip + page.Count}";
                return Json(HttpStatusCode.OK, body);
            }

            if (path.Contains("/attachments/", StringComparison.Ordinal))
            {
                var file = world.Attachments.Single(a => a.Id == Uri.UnescapeDataString(segments[^1]));
                return file.ContentUnreadable
                    ? Json(HttpStatusCode.ServiceUnavailable, new { error = new { code = "ServiceUnavailable", message = file.Name } })
                    : Json(HttpStatusCode.OK, Attachment(file, withContent: true));
            }

            var message = new Dictionary<string, object?>
            {
                ["id"] = Uri.UnescapeDataString(segments[^1]),
                ["internetMessageId"] = world.InternetMessageId,
                ["from"] = new { emailAddress = new { name = "Counsel", address = world.From } },
                ["toRecipients"] = new[] { new { emailAddress = new { name = "Intake", address = Mailbox } } },
                ["ccRecipients"] = Array.Empty<object>(),
                ["subject"] = Subject,
                ["internetMessageHeaders"] = world.Headers.Select(h => new { name = h.Name, value = h.Value }).ToArray(),
                ["body"] = new { contentType = "text", content = "Please see the exhibits." },
                ["receivedDateTime"] = world.ReceivedAt,
                ["hasAttachments"] = world.SaysItHasAttachments ?? world.Attachments.Count > 0,
                ["attachments"] = world.Attachments.Take(world.ListedWithTheMessage)
                    .Select(a => Attachment(a, withContent: !a.ListedWithoutContent)).ToArray(),
            };
            if (world.ListedWithTheMessage > 0 && world.ListedWithTheMessage < world.Attachments.Count)
                message["attachments@odata.nextLink"] = "https://graph.microsoft.com/v1.0/next";
            return Json(HttpStatusCode.OK, message);
        }

        private static Dictionary<string, object?> Attachment(MailFile file, bool withContent)
        {
            var body = new Dictionary<string, object?>
            {
                ["@odata.type"] = $"#microsoft.graph.{file.Kind}",
                ["id"] = file.Id,
                ["name"] = file.Name,
                ["contentType"] = "application/octet-stream",
                ["size"] = file.Content.Length,
            };
            if (withContent)
                body["contentBytes"] = Convert.ToBase64String(file.Content);
            return body;
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }

    internal sealed class WorldClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The distributed cache behind the real <see cref="IdempotencyService"/>, on the world's clock.</summary>
    internal sealed class WorldCache(InboundMailWorld world) : IDistributedCache
    {
        private readonly Dictionary<string, (byte[] Value, DateTimeOffset Until)> _entries = new(StringComparer.Ordinal);

        /// <summary>The cache cannot be reached for a key this answers true for.</summary>
        public Func<string, bool>? Down { get; set; }

        /// <summary>A read of a key this answers true for fails; a write goes through.</summary>
        public Func<string, bool>? ReadsDown { get; set; }

        /// <summary>A write of a key this answers true for fails; a read goes through.</summary>
        public Func<string, bool>? WritesDown { get; set; }

        /// <summary>The keys present now.</summary>
        public IReadOnlyList<string> Keys => _entries.Where(e => e.Value.Until > world.Clock.Now).Select(e => e.Key).ToList();

        public bool Has(string eventId) => Keys.Any(k => k.EndsWith(eventId, StringComparison.Ordinal));

        /// <summary>The entries whose key contains one of <paramref name="parts"/> are lost.</summary>
        public void Lose(params string[] parts)
        {
            foreach (var key in _entries.Keys.Where(k => parts.Any(p => k.Contains(p, StringComparison.Ordinal))).ToList())
                _entries.Remove(key);
        }

        private void Check(string key, CancellationToken token)
        {
            if (world.Dead) throw new OperationCanceledException("the process is gone");
            token.ThrowIfCancellationRequested();
            if (Down?.Invoke(key) == true) throw new TimeoutException("cache unavailable");
        }

        public byte[]? Get(string key)
        {
            Check(key, CancellationToken.None);
            if (ReadsDown?.Invoke(key) == true) throw new TimeoutException("cache read timed out");
            return _entries.TryGetValue(key, out var entry) && entry.Until > world.Clock.Now ? entry.Value : null;
        }

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Get(key));
        }

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            Check(key, CancellationToken.None);
            if (WritesDown?.Invoke(key) == true) throw new TimeoutException("cache write timed out");
            _entries[key] = (value, world.Clock.Now + (options.AbsoluteExpirationRelativeToNow ?? TimeSpan.FromDays(1)));
            if (Encoding.UTF8.GetString(value) == "processed")
                world.Effect($"mark {key}");
        }

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            Check(key, token);
            Set(key, value, options);
            return Task.CompletedTask;
        }

        public void Remove(string key)
        {
            Check(key, CancellationToken.None);
            _entries.Remove(key);
        }

        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            Remove(key);
            return Task.CompletedTask;
        }

        public void Refresh(string key) { }

        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
    }

    private sealed class WorldLogger<T>(List<LogLine> lines) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(new LogLine(logLevel, formatter(state, exception), exception));
    }
}
