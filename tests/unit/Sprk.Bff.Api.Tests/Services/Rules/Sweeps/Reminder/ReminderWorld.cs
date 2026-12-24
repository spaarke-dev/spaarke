using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Reminder;

/// <summary>
/// spaarke-rules-engine-r1 task 412: the miss sweep's in-memory store (<see cref="MissWorld"/>: Tasks, recipients, access checks, outbox, job
/// queue) with the reminder table beside it: its unique key, its rows, and the committed release with one reminder set added to US-DES-CPA.
/// </summary>
internal sealed class ReminderWorld
{
    internal const string Rule = MissWorld.DeadlineRule;
    internal const string RecommendedMember = "ext1";
    internal const string MandatoryMember = "bar";

    public ReminderWorld()
    {
        Base.Paralegal = MissWorld.ParalegalContact;
        Base.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == ReminderStore.Table), It.IsAny<CancellationToken>()))
            .Returns<QueryExpression, CancellationToken>((q, _) =>
            {
                RowReads++;
                OnRowRead?.Invoke();
                if (TableMissing)
                    return Task.FromException<EntityCollection>(Fault(0x80041102, "The entity was not found."));
                if (q.Criteria.Conditions.All(c => c.AttributeName != "statecode"))
                    return Task.FromResult(ByKey(q));
                var tasks = q.Criteria.Conditions.Single(c => c.AttributeName == ReminderStore.EventColumn).Values.Cast<Guid>().ToHashSet();
                var state = (int)q.Criteria.Conditions.Single(c => c.AttributeName == "statecode").Values.Single();
                var app = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "createdby").Values.Single();
                return Task.FromResult(new EntityCollection(Rows
                    .Where(r => tasks.Contains(r.GetAttributeValue<EntityReference>(ReminderStore.EventColumn).Id)
                                && r.GetAttributeValue<EntityReference>("createdby").Id == app && r.GetAttributeValue<OptionSetValue>("statecode").Value == state)
                    .Take(q.TopCount!.Value).Select(r => Project(r, q.ColumnSet)).ToList()));
            });
        Base.Dataverse.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == ReminderStore.Table), It.IsAny<CancellationToken>()))
            .Returns<Entity, CancellationToken>((row, _) =>
            {
                if (Rows.Any(r => KeyOf(r) == KeyOf(row)))
                {
                    // An alternate key's clash, not a duplicate primary id's (0x80040237); an inactive row still holds its key.
                    KeyClashes++;
                    return Task.FromException<Guid>(new InvalidOperationException("Dataverse create failed", Fault(0x80060892, "key clash")));
                }

                return Task.FromResult(Add(row).Id);
            });
        Base.Dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(
                ReminderStore.Table, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, id, version, fields, _) =>
            {
                BeforeRowUpdate?.Invoke();
                var row = Rows.Single(r => r.Id == id);
                if (row.GetAttributeValue<long>(ReminderStore.VersionColumn).ToString() != version)
                    return Task.FromException(new System.Data.DBConcurrencyException("Simulated version mismatch"));
                foreach (var (column, value) in fields)
                {
                    if (value is DBNull)
                        row.Attributes.Remove(column);
                    else
                        row[column] = value;
                }

                Touch(row);
                return Task.CompletedTask;
            });
        Owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => Owner);
        Base.ContactStore.Setup(s => s.GetContactAsync(It.Is<Guid>(id => id == FailContactRead), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Simulated contact read fault"));
        SetReminders(("P7D", ParametersDelivery.InApp, "assignedParalegal1"));
    }

    public MissWorld Base { get; } = new();

    /// <summary>The stored reminder rows.</summary>
    public List<Entity> Rows { get; } = [];

    /// <summary>How often the reminder table was read.</summary>
    public int RowReads { get; private set; }

    /// <summary>The contact whose read faults.</summary>
    public Guid? FailContactRead { get; set; }

    /// <summary>How often a create was refused by the unique key.</summary>
    public int KeyClashes { get; private set; }

    /// <summary>The table is not in this environment.</summary>
    public bool TableMissing { get; set; }

    /// <summary>Runs when the reminder table is read (something changes while a delivery is running).</summary>
    public Action? OnRowRead { get; set; }

    /// <summary>Runs right before a stored reminder row is changed (another request comes between the read and the write).</summary>
    public Action? BeforeRowUpdate { get; set; }

    public Mock<IRecordOwnershipResolver> Owners { get; } = new();

    public RecordOwnerResolution Owner { get; set; } = RecordOwnerResolution.Owned(Guid.Parse("41200000-0000-4000-8000-0000000000aa"));

    public bool Enabled { get; set; } = true;

    public ReminderSweepOptions Limits { get; } = new();

    public string SettingsBody { get; set; } = Body();

    public ReleaseContentRead Release { get; set; } = null!;

    /// <summary>The applied release, when it is not the one the Tasks were made from.</summary>
    public ReleaseContentRead? CurrentRelease { get; set; }

    public IReadOnlyList<Guid> Told => Base.Outbox.Select(o => o.GetAttributeValue<EntityReference>("ownerid").Id).ToList();

    public static string Body(bool sweep = true, string suppressed = "") => """
        {"killSwitches":{"engine":true,"reminderSweep":SWEEP},
         "reminders":{"dispatchHorizon":"P90D","digestLowUrgency":true,"defaultDelivery":"inApp","suppressedReminderSets":[SETS]}}
        """.Replace("SWEEP", sweep ? "true" : "false").Replace("SETS", suppressed);

    /// <summary>The committed release with set STD on every member of US-DES-CPA.</summary>
    public void SetReminders(params (string Before, ParametersDelivery Delivery, string Role)[] reminders)
    {
        var real = MissWorld.Release.Value;
        var set = new ParametersReminderSet("STD", reminders.Select(r => new ParametersReminder(ParametersPeriod.Parse(r.Before), r.Delivery, r.Role)).ToList());
        var rules = real.Rules.Select(r => r.Document.RuleKey != Rule ? r
            : CompiledRule.Compile(r.Document with { Members = r.Document.Members!.Select(m => m with { Reminders = "STD" }).ToList() })).ToList();
        Release = new ReleaseContentRead(ReleaseContentState.Found, new ReleaseBundleContent
        {
            ReleaseId = real.ReleaseId,
            VersionLabel = real.VersionLabel,
            Rules = rules,
            Calendars = real.Calendars,
            Catalog = real.Catalog,
            SignalMaps = real.SignalMaps,
            Parameters = [real.Parameters[0] with { ReminderSets = [set] }, .. real.Parameters.Skip(1)],
        });
    }

    /// <summary>The matter names a second person beside the paralegal: Assigned Attorney 1, who is <see cref="MissWorld.UserA"/>.</summary>
    public void AssignAttorney() =>
        Base.Dataverse.Setup(d => d.RetrieveAsync("sprk_matter", MissWorld.Matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Entity("sprk_matter", MissWorld.Matter)
            {
                ["sprk_assignedparalegal1"] = new EntityReference("contact", MissWorld.ParalegalContact),
                ["sprk_assignedattorney1"] = new EntityReference("contact", MissWorld.ContactA),
            });

    /// <summary>Maps DOCKETING_TEAM to a notice group with these members.</summary>
    public void SetGroup(params (Guid User, bool Disabled)[] members)
    {
        var team = Guid.Parse("41200000-0000-4000-8000-0000000000d1");
        SettingsBody = SettingsBody.TrimEnd()[..^1] + ",\"noticeGroups\":{\"groups\":[{\"role\":\"DOCKETING_TEAM\",\"teamId\":\"" + team + "\"}]}}";
        Base.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "team"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection([new Entity("team", team)
            {
                ["name"] = "Docketing notices", ["teamtype"] = new OptionSetValue(1), ["isdefault"] = false, ["systemmanaged"] = false,
            }]));
        Base.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "systemuser"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(members.Select(m => new Entity("systemuser", m.User)
            {
                ["isdisabled"] = m.Disabled,
                ["accessmode"] = new OptionSetValue(0),
            }).ToList()));
    }

    public Entity AddTask(DateOnly due, string member = RecommendedMember, Guid? creator = null) =>
        Base.AddTask(due, member: member, ruleKey: Rule, version: 1, creator: creator);

    public Entity AddRow(Entity task, int kind, string offset, string key, DateOnly due, DateTimeOffset? until = null, Guid? creator = null)
    {
        var row = new Entity(ReminderStore.Table)
        {
            [ReminderStore.EventColumn] = task.ToEntityReference(),
            [ReminderStore.OffsetColumn] = offset,
            [ReminderStore.DueDateColumn] = due.ToDateTime(TimeOnly.MinValue),
            [ReminderStore.RecipientKeyColumn] = key,
            [ReminderStore.KindColumn] = new OptionSetValue(kind),
        };
        if (until is { } at)
            row[ReminderStore.SnoozeUntilColumn] = at.UtcDateTime;
        Add(row);
        if (creator is { } other)
            row["createdby"] = new EntityReference("systemuser", other);
        return row;
    }

    /// <summary>Makes one lookup of a delivery fault until the answer's <c>On</c> is cleared; <c>Hits</c> counts how often it was reached.</summary>
    public LookupFault FailLookup(string lookup)
    {
        var fault = new LookupFault();
        var store = Base.Dataverse;
        var id = $"{EngineEventColumns.Table}id";
        Func<QueryExpression, bool, bool> reached = (_, matches) => matches && fault.Reached();
        void FailQuery(Func<QueryExpression, bool> which) =>
            store.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => reached(q, which(q))), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("Simulated read fault"));
        // The Task by id asks for its status; the origin check asks for the source Action's existence only.
        bool IsTask(QueryExpression q) => q.EntityName == EngineEventColumns.Table && q.ColumnSet.Columns.Contains(EventStateColumns.StatusCode);
        void FailContact(ContactLookup? answer)
        {
            var contact = Base.ContactStore.Setup(s => s.GetContactAsync(It.Is<Guid>(_ => fault.Reached()), It.IsAny<CancellationToken>()));
            if (answer is null)
                contact.ThrowsAsync(new TimeoutException("Simulated contact read fault"));
            else
                contact.ReturnsAsync(answer);
        }

        switch (lookup)
        {
            case "settings":
                SettingsBody = "{}";
                fault.Reached();
                break;
            case "identity":
                store.Setup(d => d.GetCurrentIdentityIdAsync(It.Is<CancellationToken>(_ => fault.Reached()))).ThrowsAsync(new TimeoutException("Simulated"));
                break;
            case "task":
                FailQuery(IsTask);
                break;
            case "second task read":
                var reads = 0;
                FailQuery(q => IsTask(q) && ++reads % 2 == 0);
                break;
            case "rows":
                FailQuery(q => q.EntityName == ReminderStore.Table);
                break;
            case "origin":
                FailQuery(q => q.EntityName == EngineEventColumns.Table && q.ColumnSet.Columns.SequenceEqual([id]));
                break;
            case "source action":
                store.Setup(d => d.RetrieveAsync(It.Is<string>(_ => fault.Reached()), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("Simulated role read fault"));
                break;
            case "contact" or "fallback contact":
                FailContact(null);
                break;
            case "binding column":
                FailContact(ContactLookup.ColumnMissing);
                break;
            case "group":
                FailQuery(q => q.EntityName == "team");
                break;
            case "external":
                Base.Identities.Setup(i => i.IsExternalAsync(It.Is<Guid>(_ => fault.Reached()), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("Simulated identity read fault"));
                break;
            case "access":
                Base.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Unverified;
                fault.Reached();
                fault.Cleared = () => Base.AccessOf.Remove(MissWorld.UserP);
                break;
            case "outbox":
                Base.OutboxFaults.Add(MissWorld.UserP);
                fault.Reached();
                fault.Cleared = () => Base.OutboxFaults.Clear();
                break;
            case "log":
                store.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == ReminderStore.Table && fault.Reached()), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("Simulated write fault"));
                store.Setup(d => d.UpdateIfRowVersionMatchesAsync(It.Is<string>(t => t == ReminderStore.Table && fault.Reached()), It.IsAny<Guid>(), It.IsAny<string>(),
                    It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("Simulated write fault"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(lookup), lookup, "no such lookup");
        }

        return fault;
    }

    /// <summary>One sweep run at <paramref name="now"/>; the jobs it queued are in <see cref="MissWorld.Submitted"/>.</summary>
    public async Task<ReminderSweepRun> SweepAsync(DateTimeOffset now)
    {
        using var scope = Services(new FakeTimeProvider(now)).CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ReminderSweepService>().RunAsync("corr-412", CancellationToken.None);
    }

    /// <summary>Runs one queued job, as the processor does (a new scope).</summary>
    public async Task<JobOutcome> RunAsync(JobContract job, DateTimeOffset now)
    {
        using var scope = Services(new FakeTimeProvider(now)).CreateScope();
        return await new ReminderDeliveryJobHandler(scope.ServiceProvider, new FakeTimeProvider(now), NullLogger<ReminderDeliveryJobHandler>.Instance)
            .ProcessAsync(job, CancellationToken.None);
    }

    /// <summary>One person's request at <paramref name="now"/>, in its own scope as a route call has.</summary>
    public async Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)> AskAsync(
        DateTimeOffset now, Func<ReminderRequestService, Task<(ReminderRequestResponse?, ReminderRequestRefusal?)>> ask)
    {
        using var scope = Services(new FakeTimeProvider(now)).CreateScope();
        return await ask(scope.ServiceProvider.GetRequiredService<ReminderRequestService>());
    }

    /// <summary>One sweep run and every job it queued.</summary>
    public async Task<IReadOnlyList<JobOutcome>> TickAsync(DateTimeOffset now)
    {
        var before = Base.Submitted.Count;
        await SweepAsync(now);
        var outcomes = new List<JobOutcome>();
        foreach (var job in Base.Submitted.Skip(before).ToList())
            outcomes.Add(await RunAsync(job, now));
        return outcomes;
    }

    internal sealed class LookupFault
    {
        private bool _on = true;

        public int Hits { get; private set; }

        public Action? Cleared { get; set; }

        public bool On
        {
            set
            {
                _on = value;
                if (!value)
                    Cleared?.Invoke();
            }
        }

        public bool Reached()
        {
            if (_on)
                Hits++;
            return _on;
        }
    }

    /// <summary>The scopes the scheduled job runs in.</summary>
    public IServiceScopeFactory Scopes(TimeProvider time) => Services(time).GetRequiredService<IServiceScopeFactory>();

    internal ServiceProvider Services(TimeProvider time)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(time);
        services.AddSingleton(Base.Dataverse.Object);
        services.AddSingleton(Owners.Object);
        services.AddSingleton(Base.Cursor);
        services.AddSingleton(Base.Jobs.Object);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(Options.Create(new ReminderSweepOptions { Enabled = Enabled, PageSize = Limits.PageSize, MaxPagesPerRun = Limits.MaxPagesPerRun }));
        services.AddSingleton(new ReminderSettingsSource(_ => Task.FromResult(MissWorld.SettingsWith(SettingsBody))));
        services.AddSingleton(AssignedAccessTestDoubles.Representation(Base.Links, Base.ContactStore.Object));
        services.AddSingleton(Base.Identities.Object);
        services.AddScoped<NotificationRecipientAccess>(_ => Base.Access());
        services.AddSingleton(new OutboxService(Base.Dataverse.Object, NullLogger<OutboxService>.Instance));
        services.AddSingleton(Base.Delivery());
        services.AddScoped<ReminderStore>();
        services.AddScoped(sp => new ReminderPlanner(
            sp.GetRequiredService<ReminderStore>(), new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance))
        {
            ReleaseSource = (_, _) => Task.FromResult(Release),
            CurrentSource = _ => Task.FromResult(CurrentRelease ?? Release),
        });
        services.AddScoped<ReminderNotifier>();
        services.AddScoped<ReminderSweepService>();
        services.AddScoped<ReminderRequestService>();
        return services.BuildServiceProvider();
    }

    private Entity Add(Entity row)
    {
        row.Id = Guid.NewGuid();
        row["createdby"] = new EntityReference("systemuser", MissWorld.App);
        row["statecode"] = new OptionSetValue(0);
        row["statuscode"] = new OptionSetValue(1);
        Touch(row);
        Rows.Add(row);
        return row;
    }

    /// <summary>A write moves the row's version and its modified time.</summary>
    public void Touch(Entity row)
    {
        row[ReminderStore.VersionColumn] = ++_version;
        row["modifiedon"] = new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(_version);
    }

    private long _version;

    /// <summary>The read by the whole key: an inactive row is found too, another writer's is not.</summary>
    private EntityCollection ByKey(QueryExpression q)
    {
        object Of(string column) => q.Criteria.Conditions.Single(c => c.AttributeName == column).Values.Single();
        var key = ((Guid)Of(ReminderStore.EventColumn), (string)Of(ReminderStore.OffsetColumn), (DateTime)Of(ReminderStore.DueDateColumn), (string)Of(ReminderStore.RecipientKeyColumn));
        return new EntityCollection(Rows.Where(r => KeyOf(r) == key && r.GetAttributeValue<EntityReference>("createdby").Id == (Guid)Of("createdby"))
            .Select(r => Project(r, q.ColumnSet)).ToList());
    }

    private static System.ServiceModel.FaultException<OrganizationServiceFault> Fault(uint code, string text) =>
        new(new OrganizationServiceFault { ErrorCode = unchecked((int)code) }, new System.ServiceModel.FaultReason(text));

    /// <summary>Only the requested columns, as Dataverse answers: a column the read leaves out is absent.</summary>
    private static Entity Project(Entity row, ColumnSet columns)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var (column, value) in row.Attributes.Where(a => columns.Columns.Contains(a.Key)))
            copy[column] = value;
        return copy;
    }

    private static (Guid, string, DateTime, string) KeyOf(Entity row) => (
        row.GetAttributeValue<EntityReference>(ReminderStore.EventColumn).Id, row.GetAttributeValue<string>(ReminderStore.OffsetColumn),
        row.GetAttributeValue<DateTime>(ReminderStore.DueDateColumn), row.GetAttributeValue<string>(ReminderStore.RecipientKeyColumn));
}
