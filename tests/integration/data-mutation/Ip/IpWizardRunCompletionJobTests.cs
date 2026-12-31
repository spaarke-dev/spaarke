using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b slice b3a: the family wizard run's completion job (<see cref="IpWizardRunCompletionJobHandler"/>) and its
/// fixed-body link writer (<see cref="IpWizardLinkWriter"/>) over the REAL run writer and an in-memory application Dataverse (the module
/// boundary ADR-038 allows to mock: <see cref="InMemoryEntityWorld"/>, plus the create, the row-version update and the application's own
/// identity). Conditions: uac-r2 037b background job (1)-(4), b3a rulings 1 and 2, DEF-26 item 1. Slice b3b: the run's Decision Record, through
/// the REAL <see cref="DecisionRecordWriter"/> over its own harness (<see cref="DecisionRecordWriterIpFamilyWizardTests.World"/>) and the REAL
/// <see cref="SecureChildShareSynchronizer"/> over a Dataverse double that counts its reads (uac-r2 037a-accepted conditions, b3b Q1 ruling (a)
/// and Q2). KEEP path: tests/integration/data-mutation (write paths, retries and idempotency).
/// </summary>
public sealed class IpWizardRunCompletionJobTests
{
    private static readonly Guid RunId = Guid.Parse("037b3a00-0000-4000-8000-0000000000a1");
    private static readonly Guid OtherRunId = Guid.Parse("037b3a00-0000-4000-8000-0000000000a2");
    private static readonly Guid Family = Guid.Parse("037b3a00-0000-4000-8000-0000000000f1");
    private static readonly Guid OtherFamily = Guid.Parse("037b3a00-0000-4000-8000-0000000000f2");
    private static readonly Guid Basis = Guid.Parse("037b3a00-0000-4000-8000-0000000000b0");
    private static readonly Guid M0 = Guid.Parse("037b3a00-0000-4000-8000-0000000000c0");
    private static readonly Guid M1 = Guid.Parse("037b3a00-0000-4000-8000-0000000000c1");
    private static readonly Guid Carried = Guid.Parse("037b3a00-0000-4000-8000-0000000000d0");
    private static readonly Guid OfficeXa = Guid.Parse("037b3a00-0000-4000-8000-0000000000e0");
    private static readonly Guid OfficeXb = Guid.Parse("037b3a00-0000-4000-8000-0000000000e1");
    private static readonly Guid OutsideOffice = Guid.Parse("037b3a00-0000-4000-8000-0000000000e9");
    private static readonly Guid FilingType = Guid.Parse("037b3a00-0000-4000-8000-0000000000d1");
    private static readonly Guid OtherFilingType = Guid.Parse("037b3a00-0000-4000-8000-0000000000d2");
    private static readonly Guid PriorityType = Guid.Parse("037b3a00-0000-4000-8000-0000000000d9");
    private static readonly Guid AppUser = Guid.Parse("037b3a00-0000-4000-8000-0000000000aa");
    private static readonly Guid PersonA = Guid.Parse("037b3a00-0000-4000-8000-00000000000a");
    private static readonly Guid PersonB = Guid.Parse("037b3a00-0000-4000-8000-00000000000b");
    private const string OutsideNumber = "US 62/123,456";

    private readonly InMemoryEntityWorld _world = new();
    private readonly RecordOwnershipResolverDouble _resolver = new();
    private readonly ListLogger _log = new();
    private readonly List<Entity> _created = [];
    private readonly (DecisionRecordWriterTests.Harness H, DecisionRecordWriter Writer) _records = DecisionRecordWriterIpFamilyWizardTests.World();
    private readonly Mock<IGenericEntityService> _shareReads = new();
    private readonly List<JobContract> _submitted = [];
    private int _version = 10;
    private int _failProgress;
    private bool _failCreate;

    /// <summary>#4948: the step after each link's create; by default one over an empty world, which writes nothing.</summary>
    private CoreAncestorAfterWriteRestamp _step = new StampWorld().AfterWriteRestamp;

    /// <summary>Runs with each row directly after its create.</summary>
    private Action<Entity>? _afterCreate;

    /// <summary>Runs once inside the next progress write, after the run writer checked the row version and before the write: another delivery.</summary>
    private Func<Task>? Interleave { get; set; }

    /// <summary>Task 037b b3b pass 1 (F2): runs once after the next run-progress write lands (the host begins to stop then).</summary>
    private Action? AfterProgress { get; set; }

    public IpWizardRunCompletionJobTests()
    {
        _world.Add(IpLinks.LinkTypeTable, PriorityType, (IpLinks.LinkTypeCodeColumn, "PRIORITY"));
        _world.Add(IpFamilyInvariant.RightTable, Basis, (IpFamilyInvariant.FamilyColumn, InMemoryEntityWorld.Ref("sprk_ipfamily", Family)));
        _world.Add(IpFamilyInvariant.RightTable, Carried, (IpFamilyInvariant.FamilyColumn, InMemoryEntityWorld.Ref("sprk_ipfamily", OtherFamily)));
        _world.Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(AppUser);
        _world.Entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) =>
            {
                if (_failCreate)
                    throw new HttpRequestException("Dataverse did not answer.");
                if (TryRow(row.LogicalName, row.Id) is not null)
                    throw new InvalidOperationException("Cannot insert duplicate key (0x80040237).");
                var stored = _world.Add(row.LogicalName, row.Id, [.. row.Attributes.Select(a => (a.Key, (object?)a.Value))]);
                stored["createdby"] = new EntityReference("systemuser", AppUser);
                _created.Add(stored);
                _afterCreate?.Invoke(stored);
                return row.Id;
            });
        _world.Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(IpWizardRunWriter.Table, It.IsAny<Guid>(), It.IsAny<string>(),
                It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns(async (string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (Interleave is { } other)
                {
                    Interleave = null;
                    await other();
                }

                if (_failProgress > 0)
                {
                    _failProgress--;
                    throw new HttpRequestException("The progress write timed out.");
                }

                var row = _world.Row(table, id);
                if (row["versionnumber"]!.ToString() != version)
                    throw new DBConcurrencyException("ConcurrencyVersionMismatch (0x80060882)");
                foreach (var (k, v) in fields)
                    row[k] = v is DBNull ? null : v;
                row["versionnumber"] = (long)++_version;
                if (AfterProgress is { } after)
                {
                    AfterProgress = null;
                    after();
                }
            });
    }

    // =====================================================================================
    // Harness
    // =====================================================================================

    private Entity? TryRow(string table, Guid id)
    {
        try
        {
            return _world.Row(table, id);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private IServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_world.Entities.Object);
        services.AddSingleton(new IpWizardRunWriter(_world.Entities.Object, _resolver, new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero)), _log.For<IpWizardRunWriter>()));
        services.AddSingleton(new IpWizardLinkWriter(_world.Entities.Object, _resolver, _step, _log.For<IpWizardLinkWriter>()));
        services.AddSingleton(_records.Writer);
        // Task 037b b4 (owner 2026-12-15): the queue, as production's does, records every job any code path hands it. The job submits none today.
        var queue = new Mock<JobSubmissionService>(MockBehavior.Loose,
            Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.ServiceBusOptions { QueueName = "sdap-jobs" }),
            NullLogger<JobSubmissionService>.Instance, new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
        queue.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, CancellationToken _) => _submitted.Add(job)).Returns(Task.CompletedTask);
        queue.Setup(j => j.SubmitCommunicationJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, CancellationToken _) => _submitted.Add(job)).Returns(Task.CompletedTask);
        queue.Setup(j => j.SubmitToNamedQueueAsync(It.IsAny<JobContract>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, string _, CancellationToken _) => _submitted.Add(job)).Returns(Task.CompletedTask);
        queue.Setup(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, DateTimeOffset _, CancellationToken _) => _submitted.Add(job)).Returns(Task.CompletedTask);
        services.AddSingleton(queue.Object);
        // uac-r2's real per-child mirror; its reads are counted. No Secure Record business unit is found, so each call answers NotApplicable.
        _shareReads.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection());
        services.AddScoped(_ => new SecureChildShareSynchronizer(_shareReads.Object, null!, null!, new ConfigurationBuilder().Build(),
            NullLogger<SecureChildShareSynchronizer>.Instance));
        return services.BuildServiceProvider();
    }

    /// <summary>The Decision Records the job wrote (the writer's harness).</summary>
    private List<Entity> Records => _records.H.Created;

    /// <summary>How many times the job ran <see cref="SecureChildShareSynchronizer.SyncChildAsync(string, Guid, CancellationToken)"/>: each call
    /// reads the Secure Record business unit first.</summary>
    private int ShareCalls => _shareReads.Invocations.Count(i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync)
                                                                 && i.Arguments[0] is QueryExpression { EntityName: "businessunit" });

    private static JsonElement Facts(Entity record) =>
        JsonDocument.Parse(record.GetAttributeValue<string>("sprk_factsnapshot")).RootElement.GetProperty("facts");

    private static JsonElement RecordStep(Entity record) =>
        JsonDocument.Parse(record.GetAttributeValue<string>("sprk_steps")).RootElement.GetProperty("steps").EnumerateArray().Single();

    private static Guid RecordIdOf(IpWizardRunStatus status) => DecisionRecordWriter.DecisionRecordIdOf(IpFamilyWizardDecisionKey.IdOf(RunId, status));

    private IpWizardRunCompletionJobHandler Handler() => new(Services(), _log.For<IpWizardRunCompletionJobHandler>());

    private static JobContract Job(Guid? runId = null, int delivery = 1) =>
        IpWizardRunCompletionJobHandler.CreateJob(runId ?? RunId, "t-job") is var job ? WithDelivery(job, delivery) : null!;

    private static JobContract WithDelivery(JobContract job, int delivery)
    {
        job.DeliveryCount = delivery;
        return job;
    }

    private static string Key(int index) => $"{Basis:N}|ip-member|X{(char)('A' + index)}";

    /// <summary>A member right of the run: its family, run key, member key, parent, office and filing type.</summary>
    private void AddMemberRight(Guid id, int index, Guid? family = null, Guid? office = null, Guid? filingType = null, Guid? parent = null, Guid? run = null)
    {
        _world.Add(IpFamilyInvariant.RightTable, id,
            (IpFamilyInvariant.FamilyColumn, InMemoryEntityWorld.Ref("sprk_ipfamily", family ?? Family)),
            ("sprk_filingbatchid", (run ?? RunId).ToString("D")),
            ("sprk_wizardmemberkey", Key(index)),
            (IpClassification.ParentColumn, InMemoryEntityWorld.Ref("sprk_ipright", parent ?? Basis)),
            (IpIdentity.OfficeColumn, InMemoryEntityWorld.Ref("sprk_countryregion_ref", office ?? (index == 0 ? OfficeXa : OfficeXb))),
            (IpIdentity.FilingTypeColumn, InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", filingType ?? FilingType)));
    }

    /// <summary>The run's canonical inputs as the commit records them (version 2 by default): two members XA and XB with the basis as parent.</summary>
    private static string Inputs(string action, bool carried = true, int version = 2)
    {
        string Member(int i, Guid office) => version >= 2
            ? $$"""{"index":{{i}},"office":"X{{(char)('A' + i)}}","officeId":"{{office:D}}","filingType":"{{FilingType:D}}","parent":"{{Basis:D}}","memberKey":"{{Key(i)}}","facts":{},"approvedByUser":null,"approvedByContact":null,"approvedOn":null,"targetFilingDate":null,"confirmPossibleDuplicate":false}"""
            : $$"""{"index":{{i}},"office":"X{{(char)('A' + i)}}","filingType":"{{FilingType:D}}","memberKey":"{{Key(i)}}","facts":{},"approvedByUser":null,"approvedByContact":null,"approvedOn":null,"targetFilingDate":null,"confirmPossibleDuplicate":false}""";
        var claims = carried && action != "paris-filing"
            ? $$"""[{"to":"{{Carried:D}}","outsideOffice":null,"outsideNumber":null,"outsideDate":null},{"to":null,"outsideOffice":"{{OutsideOffice:D}}","outsideNumber":"{{OutsideNumber}}","outsideDate":"2025-03-14"}]"""
            : "[]";
        var head = version >= 2 ? "\"v\":2," : string.Empty;
        var tail = version >= 2 ? $",\"carried\":{claims}" : string.Empty;
        return $$"""{{{head}}"family":"{{Family:D}}","basis":"{{Basis:D}}","action":"{{action}}","matter":null,"members":[{{Member(0, OfficeXa)}},{{Member(1, OfficeXb)}}]{{tail}}}""";
    }

    private static string MemberList(Guid? right0, Guid? right1) => JsonSerializer.Serialize(new[]
    {
        Entry(0, right0), Entry(1, right1),
    });

    private static object Entry(int index, Guid? right) => new
    {
        index,
        memberKey = Key(index),
        rightId = right,
        status = right is null ? IpWizardCommitMemberStatus.Refused : IpWizardCommitMemberStatus.Created,
        code = right is null ? IpErrorCodes.MemberDuplicateOpen : null,
        linksPending = right is not null,
    };

    /// <summary>The run row as the commit leaves it.</summary>
    private Entity AddRun(
        string action = "pct-national-phase", IpWizardRunStatus status = IpWizardRunStatus.Completing, string? inputs = null, string? members = null,
        Guid? pendingCompleter = null)
    {
        inputs ??= Inputs(action);
        members ??= MemberList(M0, M1);
        var row = _world.Add(IpWizardRunWriter.Table, Guid.Parse("037b3a00-0000-4000-8000-0000000000ff"),
            (IpWizardRunWriter.RunIdColumn, RunId.ToString("D")),
            (IpWizardRunWriter.FamilyColumn, InMemoryEntityWorld.Ref("sprk_ipfamily", Family)),
            (IpWizardRunWriter.BasisRightColumn, InMemoryEntityWorld.Ref("sprk_ipright", Basis)),
            (IpWizardRunWriter.ActionColumn, action),
            (IpWizardRunWriter.RequestedByColumn, InMemoryEntityWorld.Ref("systemuser", PersonA)),
            (IpWizardRunWriter.CompletedByColumn, pendingCompleter is { } b ? InMemoryEntityWorld.Ref("systemuser", b) : null),
            (IpWizardRunWriter.InputsColumn, inputs),
            (IpWizardRunWriter.InputsHashColumn, IpWizardRunWriter.InputsHashOf(inputs)),
            (IpWizardRunWriter.MembersColumn, members),
            (IpWizardRunWriter.MemberCountColumn, 2),
            (IpWizardRunWriter.CreatedCountColumn, 2),
            (IpWizardRunWriter.StatusColumn, InMemoryEntityWorld.Opt((int)status)),
            (IpWizardRunWriter.LinksPendingColumn, true),
            (IpWizardRunWriter.AttemptsColumn, 1),
            (IpWizardRunWriter.RedriveCountColumn, 0),
            ("versionnumber", (long)++_version));
        return row;
    }

    private Entity Run => _world.Row(IpWizardRunWriter.Table, Guid.Parse("037b3a00-0000-4000-8000-0000000000ff"));

    private IpWizardRunStatus Status => (IpWizardRunStatus)((OptionSetValue)Run[IpWizardRunWriter.StatusColumn]).Value;

    private List<Entity> Links => _created.Where(e => e.LogicalName == IpLinks.LinkTable).ToList();

    private static (Guid From, Guid? To, Guid? Office) Shape(Entity link) =>
        (link.GetAttributeValue<EntityReference>(IpLinks.FromRightColumn).Id, link.GetAttributeValue<EntityReference>(IpLinks.ToRightColumn)?.Id,
            link.GetAttributeValue<EntityReference>(IpLinks.OutsideOfficeColumn)?.Id);

    private List<JsonElement> RowMembers => JsonDocument.Parse((string)Run[IpWizardRunWriter.MembersColumn]!).RootElement.EnumerateArray().ToList();

    // =====================================================================================
    // Must not fire: the normal path end to end
    // =====================================================================================

    [Fact]
    public async Task AParisRun_LinksEachMemberToTheBasis_AsPriority_MarksEveryMembersLinksComplete_AndIsCompleted()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));

        var outcome = await Handler().ProcessAsync(Job(), default);

        IpWizardLinkWriter.Table.Should().Be(IpLinks.LinkTable, "the writer names the link table as a literal for the create censuses");
        outcome.Status.Should().Be(JobStatus.Completed);
        Links.Select(Shape).Should().BeEquivalentTo([(M0, (Guid?)Basis, (Guid?)null), (M1, (Guid?)Basis, (Guid?)null)]);
        Links.Should().OnlyContain(l => l.GetAttributeValue<EntityReference>(IpLinks.LinkTypeColumn).Id == PriorityType
                                        && l.GetAttributeValue<bool>(IpWizardLinkWriter.ClaimedColumn)
                                        && l.GetAttributeValue<EntityReference>(IpFamilyInvariant.StampColumn).Id == Family
                                        && l.GetAttributeValue<string>(IpWizardLinkWriter.NameColumn) == IpWizardLinkWriter.LinkName);
        Status.Should().Be(IpWizardRunStatus.Completed);
        Run[IpWizardRunWriter.LinksPendingColumn].Should().Be(false);
        Run.Contains(IpWizardRunWriter.StatusReasonColumn).Should().BeTrue();
        Run[IpWizardRunWriter.StatusReasonColumn].Should().BeNull("nothing was dropped");
        RowMembers.Should().OnlyContain(m => !m.GetProperty("linksPending").GetBoolean(), "the fact read's linksPending goes false");
    }

    [Fact]
    public async Task ACarriedRun_WritesOnlyTheClaimsTheInputsRecord_ARightAndAnOutsideFiling_WithNoLookupOfTheOutsideFiling()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        Links.Select(Shape).Should().BeEquivalentTo([
            (M0, (Guid?)Carried, (Guid?)null), (M0, (Guid?)null, (Guid?)OutsideOffice),
            (M1, (Guid?)Carried, (Guid?)null), (M1, (Guid?)null, (Guid?)OutsideOffice)]);
        var outside = Links.First(l => l.Contains(IpLinks.OutsideOfficeColumn));
        outside[IpLinks.OutsideNumberColumn].Should().Be(OutsideNumber, "an outside filing is stored as the committer composed it");
        outside[IpLinks.OutsideNumberNormColumn].Should().Be(Spaarke.Dataverse.Ip.IpNumberNormalizer.Normalise(OutsideNumber));
        outside[IpLinks.OutsideDateColumn].Should().Be(new DateTime(2025, 3, 14));
        _world.Queried.Should().NotContain("sprk_countryregion_ref", "no app-only lookup of an outside filing (ruling 2b)");
        Links.Should().NotContain(l => l.GetAttributeValue<EntityReference>(IpLinks.ToRightColumn) != null
                                       && l.GetAttributeValue<EntityReference>(IpLinks.ToRightColumn).Id == Basis,
            "a national phase entry carries the basis's claims; it does not claim the basis");
        Status.Should().Be(IpWizardRunStatus.Completed);
    }

    [Fact]
    public async Task EveryLink_IsOwnedThroughTheResolver_AsAChildOfItsRows_AndASecureFamilysLinkIsTheSecureOwners()
    {
        var secureTeam = Guid.Parse("037b3a00-0000-4000-8000-0000000005ec");
        _resolver.AnswerFor = c => c.ChildEntityLogicalName == IpLinks.LinkTable ? RecordOwnerResolution.Owned(secureTeam) with { IsSecureOwner = true } : null;
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));

        await Handler().ProcessAsync(Job(), default);

        Links.Should().HaveCount(2).And.OnlyContain(l => l.GetAttributeValue<EntityReference>("ownerid").Id == secureTeam);
        _resolver.Requests.Where(r => r.ChildEntityLogicalName == IpLinks.LinkTable).Should().HaveCount(2)
            .And.OnlyContain(r => r.Parents.Contains(new RecordOwnershipParent("sprk_ipfamily", Family)));
    }

    // =====================================================================================
    // #4948: a link created directly runs the same after-create step
    // =====================================================================================

    [Theory]
    [InlineData(false, 2, 0)] // the row and its right
    [InlineData(true, 3, 1)] // and one write, after which the right is read once more
    public async Task EveryLink_EndsWithTheFamilyItsRightIsInAfterTheCreate_ForAFixedNumberOfCalls(bool moved, int reads, int writes)
    {
        // The run is read while M0 is in its family; `moved`: M0 is in another family once its links are created.
        var present = moved ? OtherFamily : Family;
        var calls = new RouteCallProfile();
        var stamps = IpFamilyStampTests.World(e => calls.Wrap(e, "after-create step"))
            .Row("sprk_ipright", M0, [("sprk_familyid", "sprk_ipfamily", present), ("sprk_regardingipfamily", "sprk_ipfamily", present)]);
        _step = stamps.AfterWriteRestamp;
        _afterCreate = link => stamps.Store(link, link.Id);
        AddMemberRight(M0, 0);
        AddRun();
        var run = await Services().GetRequiredService<IpWizardRunWriter>().FindAsync(RunId, default);

        var result = await Services().GetRequiredService<IpWizardLinkWriter>().WriteAsync(run!, [M0], default);

        result.Written.Should().Be(2);
        Links.Should().HaveCount(2);
        Links.Select(l => stamps.Lookup(IpLinks.LinkTable, l.Id, IpFamilyInvariant.StampColumn)).Should().AllBeEquivalentTo(present);
        calls.Calls.Count(c => !c.IsWrite).Should().Be(reads * 2, calls.Table());
        calls.Calls.Count(c => c.IsWrite && c.Operation != nameof(IGenericEntityService.CreateAsync)).Should().Be(writes * 2, calls.Table());
    }

    [Fact]
    public async Task ALinkWhoseAfterCreateStepFails_IsStillWritten_AndTheRunCompletes()
    {
        _step = AfterCreateSteps.Of(AfterCreateSteps.Throws);
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        Links.Should().HaveCount(2);
        _log.Messages.Count(m => m.Contains("core-ancestor stamp")).Should().Be(2);
        _log.Messages.Should().NotContain(m => m.Contains(AfterCreateSteps.FaultText));
    }

    // =====================================================================================
    // Who each link was made for: the run row's requester (owner-approved column; uac-r2 ruling (a)-(c))
    // =====================================================================================

    [Fact]
    public async Task EveryLink_RecordsTheRunRowsRequester_NeverTheCompleterOrTheBffIdentity()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun(pendingCompleter: PersonB);

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        Links.Should().HaveCount(4).And.OnlyContain(l =>
            l.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column).LogicalName == "systemuser"
            && l.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column).Id == PersonA,
            "the run's requester (A), read from the run row the job re-read; never B (the completer) or the BFF identity");
        _resolver.Requests.Where(r => r.ChildEntityLogicalName == IpLinks.LinkTable).Should().HaveCount(4)
            .And.OnlyContain(r => r.RequestedBy == RecordRequester.Of(PersonA, null), "the owner question carries the requester; it decides nothing about the owner");
        RecordCreatorPerson.IsTrustedForAccess(IpLinks.LinkTable).Should().BeFalse("the column on a link is provenance only (uac-r2 condition c)");
    }

    [Theory(DisplayName = "037b b3a (b) must-fire: a run row with no requester, or one that is not a systemuser, is refused coded; nothing is written")]
    [InlineData("none")]
    [InlineData("contact")]
    public async Task ARunRowWithNoSystemUserRequester_IsRefusedCoded_AndNothingIsWritten(string requester)
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun(pendingCompleter: PersonB);
        Run[IpWizardRunWriter.RequestedByColumn] = requester == "contact" ? InMemoryEntityWorld.Ref("contact", PersonA) : null;
        var before = Snapshot();

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(IpWizardLinkWriter.NoRequesterCode);
        _created.Should().BeEmpty("no link is written with another person, or with nobody");
        Snapshot().Should().Be(before, "the run is not touched");
        _world.Queried.Should().NotContain([IpFamilyInvariant.RightTable, IpLinks.LinkTypeTable],
            "refused after reading the run row and before any other read or write: the requester check comes before the run key rights and the link types are read");
    }

    [Fact]
    public async Task TheLinkWriter_HandedARunWithNoRequester_Throws_AndWritesNothing()
    {
        AddMemberRight(M0, 0);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        Run[IpWizardRunWriter.RequestedByColumn] = null;
        var run = await Services().GetRequiredService<IpWizardRunWriter>().FindAsync(RunId, default);

        var act = () => Services().GetRequiredService<IpWizardLinkWriter>().WriteAsync(run!, [M0], default);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain(IpWizardLinkWriter.NoRequesterCode);
        _created.Should().BeEmpty();
    }

    [Fact]
    public async Task TheJob_NamesNoCompleter_ThePendingCompleterIsStampedByTheRunWriter_AndAStartersRunHasNone()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), pendingCompleter: PersonB);

        await Handler().ProcessAsync(Job(), default);

        Status.Should().Be(IpWizardRunStatus.Completed);
        ((EntityReference)Run[IpWizardRunWriter.CompletedByColumn]!).Id.Should().Be(PersonB, "B completed the run; the writer stamps the pending completer");
        Run[IpWizardRunWriter.CompletedOnColumn].Should().NotBeNull();
        ((EntityReference)Run[IpWizardRunWriter.RequestedByColumn]!).Id.Should().Be(PersonA, "the starter stays the requester");
    }

    [Fact]
    public async Task AStarterCompletedRun_HasNoCompleter()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));

        await Handler().ProcessAsync(Job(), default);

        Status.Should().Be(IpWizardRunStatus.Completed);
        Run.GetAttributeValue<EntityReference>(IpWizardRunWriter.CompletedByColumn).Should().BeNull();
    }

    // =====================================================================================
    // Idempotent per run key
    // =====================================================================================

    [Fact]
    public async Task ARedeliveredJob_AfterItsLinksWereWritten_WritesNoSecondLink_AndCompletesTheRunOnce()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();
        _failProgress = 1;

        var first = await Handler().ProcessAsync(Job(delivery: 1), default);

        first.Status.Should().Be(JobStatus.Failed, "the progress write faulted: a retryable failure");
        Links.Should().HaveCount(4);
        Status.Should().Be(IpWizardRunStatus.Completing);

        var second = await Handler().ProcessAsync(Job(delivery: 2), default);
        var third = await Handler().ProcessAsync(Job(delivery: 3), default);

        second.Status.Should().Be(JobStatus.Completed);
        third.Status.Should().Be(JobStatus.Completed, "a Completed run is done");
        Links.Should().HaveCount(4, "every link id is derived from the run, so a redelivery finds its own rows");
        Status.Should().Be(IpWizardRunStatus.Completed);
        Run[IpWizardRunWriter.StatusReasonColumn].Should().BeNull("the links found are this writer's own: done, not dropped");
    }

    [Fact]
    public async Task TwoDeliveriesInterleaved_WriteEachLinkOnce_TheLoserOfTheRowVersionRetries_AndItsRetryFindsTheRunCompleted()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        JobOutcome? inner = null;
        Interleave = async () => inner = await Handler().ProcessAsync(Job(), default);

        var outer = await Handler().ProcessAsync(Job(), default);
        var retry = await Handler().ProcessAsync(Job(delivery: 2), default);

        inner!.Status.Should().Be(JobStatus.Completed, "the second delivery found the first one's links (its own rows) and completed the run");
        outer.Status.Should().Be(JobStatus.Failed, "the first delivery lost the row-version check: a retryable failure, nothing overwritten");
        outer.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.RunMovedCode);
        retry.Status.Should().Be(JobStatus.Completed);
        Links.Should().HaveCount(2);
        Status.Should().Be(IpWizardRunStatus.Completed);
        Run[IpWizardRunWriter.StatusReasonColumn].Should().BeNull();
    }

    // =====================================================================================
    // Failure: retried, then Failed after the final delivery
    // =====================================================================================

    [Fact]
    public async Task AFault_IsRetried_LeavingTheRunCompleting_AndTheFinalDeliveryRecordsFailed_WithItsReason()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();
        _failCreate = true;

        var early = await Handler().ProcessAsync(Job(delivery: 4), default);

        early.Status.Should().Be(JobStatus.Failed);
        early.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.FaultCode);
        Status.Should().Be(IpWizardRunStatus.Completing, "a retry is still to come");

        var final = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        final.Status.Should().Be(JobStatus.Failed);
        final.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.LinksFailedReason);
        Status.Should().Be(IpWizardRunStatus.Failed, "no silent partial state: the run records Failed with a code");
        Run[IpWizardRunWriter.StatusReasonColumn].Should().Be(IpWizardRunCompletionJobHandler.LinksFailedReason);
        Run[IpWizardRunWriter.LinksPendingColumn].Should().Be(true);
        Links.Should().BeEmpty();
    }

    [Theory]
    [InlineData((int)IpWizardRunStatus.Failed)]
    [InlineData((int)IpWizardRunStatus.Started)]
    public async Task ARunThatIsNotCompleting_IsRefusedCoded_AndNothingIsWritten(int status)
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun(status: (IpWizardRunStatus)status);
        var before = Snapshot();

        var outcome = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.RunNotCompletingCode);
        _created.Should().BeEmpty();
        Snapshot().Should().Be(before, "a Failed run stays Failed (its starter re-drives it); nothing is written");
    }

    // =====================================================================================
    // The run's members: DEF-26 item 1, and the commit's checks
    // =====================================================================================

    [Fact]
    public async Task ARunKeyRightTheRowDoesNotList_ARefusedCompletionsCreate_IsAdopted_Listed_AndLinked()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), members: MemberList(M0, null));

        await Handler().ProcessAsync(Job(), default);

        Links.Select(l => Shape(l).From).Should().BeEquivalentTo([M0, M1]);
        var adopted = RowMembers.Single(m => m.GetProperty("index").GetInt32() == 1);
        adopted.GetProperty("rightId").GetString().Should().Be(M1.ToString("D"));
        adopted.GetProperty("status").GetString().Should().Be(IpWizardCommitMemberStatus.AlreadyCreated);
        adopted.GetProperty("code").ValueKind.Should().Be(JsonValueKind.Null);
        adopted.GetProperty("linksPending").GetBoolean().Should().BeFalse();
        Run[IpWizardRunWriter.CreatedCountColumn].Should().Be(2);
        Status.Should().Be(IpWizardRunStatus.Completed);
    }

    [Theory]
    [InlineData("another office")]
    [InlineData("another filing type")]
    [InlineData("another parent")]
    public async Task ARunKeyRightThatFailsTheCommitsChecks_IsNotAdopted_NotLinked_AndIsACodedDrop(string because)
    {
        AddMemberRight(M0, 0);
        switch (because)
        {
            case "another office": AddMemberRight(M1, 1, office: OfficeXa); break;
            case "another filing type": AddMemberRight(M1, 1, filingType: OtherFilingType); break;
            default: AddMemberRight(M1, 1, parent: Carried); break;
        }

        AddRun("paris-filing", inputs: Inputs("paris-filing"), members: MemberList(M0, null));

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        Links.Select(l => Shape(l).From).Should().Equal([M0], because);
        var member = RowMembers.Single(m => m.GetProperty("index").GetInt32() == 1);
        member.GetProperty("rightId").ValueKind.Should().Be(JsonValueKind.Null, "the right is not adopted");
        Run[IpWizardRunWriter.StatusReasonColumn].Should().Be(IpWizardRunCompletionJobHandler.LinksDroppedReason, "nothing silent");
        _log.Messages.Should().Contain(m => m.Contains(IpWizardRunCompletionJobHandler.RunKeyRightMismatchCode, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARightOfAnotherFamilyUnderTheRunKey_IsNeverAMember()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1, family: OtherFamily);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), members: MemberList(M0, null));

        await Handler().ProcessAsync(Job(), default);

        Links.Select(l => Shape(l).From).Should().Equal([M0]);
    }

    [Fact]
    public async Task ARunRecordedBeforeVersion2_WritesNoCarriedClaim_AndAdoptsNoUnlistedRight_Coded()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun(inputs: Inputs("pct-national-phase", version: 1), members: MemberList(M0, null));

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        Links.Should().BeEmpty("old runs write no carried claim: coded, not guessed");
        RowMembers.Single(m => m.GetProperty("index").GetInt32() == 1).GetProperty("rightId").ValueKind.Should().Be(JsonValueKind.Null);
        Run[IpWizardRunWriter.StatusReasonColumn].Should().Be(IpWizardRunCompletionJobHandler.LinksDroppedReason);
        _log.Messages.Should().Contain(m => m.Contains(IpWizardLinkWriter.CarriedNotRecordedCode, StringComparison.Ordinal)
                                            && m.Contains(IpWizardRunCompletionJobHandler.UnlistedNotAdoptableCode, StringComparison.Ordinal));
    }

    // =====================================================================================
    // Ruling 1c (D3) and 2a: a taken link id and a carried target that is gone
    // =====================================================================================

    [Theory]
    [InlineData("a person created a row at the link's id")]
    [InlineData("the application's row at the id is another link")]
    public async Task ARowAtTheLinksIdThatIsNotThisWritersLink_IsLeftUntouched_AndIsACodedCountedDrop(string because)
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        var id = IpWizardLinkWriter.LinkIdOf(RunId, M0, new IpWizardRunInputs.RecordedClaim(Basis, null, null, null));
        var planted = _world.Add(IpLinks.LinkTable, id,
            ("createdby", InMemoryEntityWorld.Ref("systemuser", because.StartsWith("a person", StringComparison.Ordinal) ? PersonB : AppUser)),
            (IpLinks.FromRightColumn, InMemoryEntityWorld.Ref("sprk_ipright", M0)),
            (IpLinks.ToRightColumn, InMemoryEntityWorld.Ref("sprk_ipright", because.StartsWith("a person", StringComparison.Ordinal) ? Basis : Carried)),
            (IpLinks.LinkTypeColumn, InMemoryEntityWorld.Ref(IpLinks.LinkTypeTable, PriorityType)), ("sprk_name", "planted"));
        var plantedBefore = string.Join(";", planted.Attributes.Select(a => a.Key + "=" + a.Value));

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        string.Join(";", _world.Row(IpLinks.LinkTable, id).Attributes.Select(a => a.Key + "=" + a.Value)).Should().Be(plantedBefore, "the row is never written");
        Links.Select(l => Shape(l).From).Should().Equal([M1]);
        Run[IpWizardRunWriter.StatusReasonColumn].Should().Be(IpWizardRunCompletionJobHandler.LinksDroppedReason);
        _log.Messages.Should().Contain(m => m.Contains(IpWizardLinkWriter.IdTakenCode, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACarriedTargetRightThatNoLongerExists_IsSkippedCoded_NeverReResolved()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();
        _world.Remove(IpFamilyInvariant.RightTable, Carried);

        await Handler().ProcessAsync(Job(), default);

        Links.Select(Shape).Should().OnlyContain(l => l.To == null && l.Office == OutsideOffice, "only the outside filing is written");
        Links.Should().HaveCount(2);
        Run[IpWizardRunWriter.StatusReasonColumn].Should().Be(IpWizardRunCompletionJobHandler.LinksDroppedReason);
        _log.Messages.Should().Contain(m => m.Contains(IpWizardLinkWriter.TargetGoneCode, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheLinkWriter_HandedARightThatIsNotOfTheRun_WritesNothingFromIt()
    {
        AddMemberRight(M0, 0);
        var stranger = Guid.Parse("037b3a00-0000-4000-8000-0000000000c9");
        AddMemberRight(stranger, 1, run: OtherRunId);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        var run = await Services().GetRequiredService<IpWizardRunWriter>().FindAsync(RunId, default);

        var result = await Services().GetRequiredService<IpWizardLinkWriter>().WriteAsync(run!, [M0, stranger], default);

        Links.Select(l => Shape(l).From).Should().Equal([M0]);
        result.Dropped.Should().Equal(new IpWizardLinkDrop(stranger, IpWizardLinkWriter.NotARunMemberCode));
    }

    // =====================================================================================
    // The message: the run key only
    // =====================================================================================

    [Theory]
    [InlineData("""{"runId":"037b3a00-0000-4000-8000-0000000000a1","members":["037b3a00-0000-4000-8000-0000000000c9"]}""")]
    [InlineData("""{"runId":"037b3a00-0000-4000-8000-0000000000a1","rightId":"037b3a00-0000-4000-8000-0000000000c9"}""")]
    [InlineData("""{"RunId":"037b3a00-0000-4000-8000-0000000000a1"}""")]
    [InlineData("""{"runId":"not-a-guid"}""")]
    [InlineData("""["037b3a00-0000-4000-8000-0000000000a1"]""")]
    public async Task AMessageCarryingAnythingButTheRunKey_IsPoisoned_AndNothingIsWritten(string payload)
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();
        var before = Snapshot();
        var job = Job();
        job.Payload = JsonDocument.Parse(payload);

        var outcome = await Handler().ProcessAsync(job, default);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.PayloadInvalidCode);
        _created.Should().BeEmpty();
        Snapshot().Should().Be(before);
    }

    [Fact]
    public async Task TheJobTakesTheRunFromThePayloadOnly_ASubjectOrCorrelationNamingAnotherRunIsIgnored()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        var job = Job();
        job.SubjectId = OtherRunId.ToString("D");
        job.CorrelationId = OtherRunId.ToString("D");

        var outcome = await Handler().ProcessAsync(job, default);

        outcome.Status.Should().Be(JobStatus.Completed);
        Status.Should().Be(IpWizardRunStatus.Completed);
    }

    [Fact]
    public async Task AMessageNamingARunWithNoRow_OrARightInsteadOfARun_IsRefusedCoded_NothingWritten()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();
        var before = Snapshot();

        var noRun = await Handler().ProcessAsync(Job(OtherRunId), default);
        var aRight = await Handler().ProcessAsync(Job(M0), default);

        noRun.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.RunNotFoundCode);
        aRight.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.RunNotFoundCode);
        _created.Should().BeEmpty();
        Snapshot().Should().Be(before);
    }

    [Fact]
    public async Task ARunWhoseInputsAreNotTheInputsItsHashNames_IsRefusedCoded_NothingWritten()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();
        Run[IpWizardRunWriter.InputsColumn] = Inputs("pct-national-phase").Replace(Carried.ToString("D"), Basis.ToString("D"), StringComparison.Ordinal);
        var before = Snapshot();

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.RunNotBindableCode);
        _created.Should().BeEmpty();
        Snapshot().Should().Be(before);
    }

    [Fact]
    public async Task TheLogs_CarryIdsAndCodesOnly_NeverTheOutsideNumber()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();

        await Handler().ProcessAsync(Job(), default);

        _log.Messages.Should().NotBeEmpty();
        _log.Messages.Should().NotContain(m => m.Contains("62/123", StringComparison.Ordinal) || m.Contains("62123456", StringComparison.Ordinal)
                                               || m.Contains(RunId.ToString("D"), StringComparison.Ordinal));
    }

    // =====================================================================================
    // Slice b3b: the run's Decision Record (uac-r2 037a-accepted conditions; Q1 ruling (a); Q2)
    // =====================================================================================

    [Fact]
    public async Task ACompletedRun_IsRecorded_FromTheReReadRow_TheDeciderTheRequester_AndTheShareRuns()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        var record = Records.Should().ContainSingle().Subject;
        record.Id.Should().Be(RecordIdOf(IpWizardRunStatus.Completed), "keyed on the run and its final status");
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(PersonA, "the decider is the run's requester, from the row");
        record.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Id.Should().Be(Family);
        RecordStep(record).GetProperty("written").EnumerateArray().Select(w => w.GetProperty("id").GetGuid()).Should().Equal(M0, M1);
        RecordStep(record).GetProperty("values").GetProperty("basisRight").GetGuid().Should().Be(Basis);
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString().Should().Be("completed");
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardLinkDropsFact).GetInt32().Should().Be(0);
        ShareCalls.Should().Be(1, "SyncChildAsync follows the Written record");
    }

    [Fact]
    public async Task AFaultAfterTheCompletedWrite_ThenARedelivery_WritesExactlyOneRecord_AndNoLinkOrRunRowWrite()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        var recordFaults = 1;
        _records.H.BeforeCreate = _ =>
        {
            if (recordFaults-- > 0)
                throw new HttpRequestException("Dataverse did not answer.");
        };

        var first = await Handler().ProcessAsync(Job(delivery: 1), default);

        first.Status.Should().Be(JobStatus.Failed, "the record's create faulted after Completed was written: a retryable failure");
        Status.Should().Be(IpWizardRunStatus.Completed);
        Records.Should().BeEmpty();
        var links = Links.Count;
        var row = Snapshot();

        var second = await Handler().ProcessAsync(Job(delivery: 2), default);

        second.Status.Should().Be(JobStatus.Completed);
        Records.Should().ContainSingle().Which.Id.Should().Be(RecordIdOf(IpWizardRunStatus.Completed));
        Links.Should().HaveCount(links, "the record-only pass writes no link (Q1 ruling (a))");
        Snapshot().Should().Be(row, "the record-only pass writes no run-row column");
        _world.Entities.Verify(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Exactly(links));
    }

    [Theory(DisplayName = "037b b3b ruling 3 must-fire: a Completed run whose record write faults on the final delivery ends record_not_written, not links_failed")]
    [InlineData(false, "the delivery writes Completed, then its record faults")]
    [InlineData(true, "the record-only pass of a run already Completed faults")]
    public async Task ACompletedRunsRecordFaultOnTheFinalDelivery_EndsRecordNotWritten(bool alreadyCompleted, string because)
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), status: alreadyCompleted ? IpWizardRunStatus.Completed : IpWizardRunStatus.Completing);
        _records.H.BeforeCreate = _ => throw new HttpRequestException("Dataverse did not answer.");

        var final = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        final.Status.Should().Be(JobStatus.Failed, because);
        final.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.RecordNotWrittenCode, "the links are written; only the record failed (K2)");
        Status.Should().Be(IpWizardRunStatus.Completed, "a Completed run is final and is never written Failed");
        Run.GetAttributeValue<string>(IpWizardRunWriter.StatusReasonColumn).Should().NotBe(IpWizardRunCompletionJobHandler.LinksFailedReason);
        Records.Should().BeEmpty();
        _log.Messages.Should().ContainSingle(m => m.Contains(IpWizardRunCompletionJobHandler.RecordNotWrittenCode, StringComparison.Ordinal))
            .Which.Should().Contain(IpWizardRunTokenProtector.RunReference(RunId));
    }

    [Fact(DisplayName = "037b b3b pass 1 (F5) must-not-fire: a duplicate final delivery of a run already recorded Completed ends with the fault code, not record_not_written")]
    public async Task ADuplicateFinalDeliveryOfARunAlreadyRecorded_EndsWithTheFaultCode_NotRecordNotWritten()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        (await Handler().ProcessAsync(Job(delivery: 1), default)).Status.Should().Be(JobStatus.Completed);
        Records.Should().ContainSingle("the precondition: the run is Completed and recorded");
        // The duplicate's record-only pass faults (the writer's keyed lookup does not answer) on its final delivery; the existence read answers.
        _records.H.QueryFault = (q, _) => q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_steps") ? new HttpRequestException("Dataverse did not answer.") : null;

        var duplicate = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        duplicate.Status.Should().Be(JobStatus.Failed);
        duplicate.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.FaultCode, "the record exists: nothing is missing");
        Status.Should().Be(IpWizardRunStatus.Completed);
        Records.Should().ContainSingle();
        _log.Messages.Should().NotContain(m => m.Contains(IpWizardRunCompletionJobHandler.RecordNotWrittenCode, StringComparison.Ordinal));
        _log.Messages.Should().ContainSingle(m => m.Contains("its Decision Record exists", StringComparison.Ordinal))
            .Which.Should().Contain(IpWizardRunTokenProtector.RunReference(RunId)).And.Contain(IpWizardRunCompletionJobHandler.FaultCode);
    }

    [Theory(DisplayName = "037b b3b pass 2 (K8, F3) must-fire: a row at the Completed record's id that is not the writer's own wizard record is not the record: record_not_written")]
    [InlineData("the wizard code, created by a person")]
    [InlineData("created by the writer, another action code")]
    public async Task ARowAtTheCompletedRecordsIdThatIsNotTheWritersWizardRecord_EndsRecordNotWritten(string row)
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), status: IpWizardRunStatus.Completed);
        var person = row == "the wizard code, created by a person";
        _records.H.Seeded.Add(new Entity("sprk_decisionrecord", RecordIdOf(IpWizardRunStatus.Completed))
        {
            ["sprk_actioncode"] = person ? Sprk.Bff.Api.Services.Signals.Actions.DecisionActionCatalog.IpFamilyWizardCommitCode : "matter.close",
            ["createdby"] = new EntityReference("systemuser", person ? PersonA : DecisionRecordWriterTests.WriterUser),
        });

        var final = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        final.Status.Should().Be(JobStatus.Failed, row);
        final.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.RecordNotWrittenCode, "the writer's own wizard record does not exist: " + row);
        Records.Should().BeEmpty();
        _log.Messages.Should().NotContain(m => m.Contains("its Decision Record exists", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "037b b3b ruling 3 must-not-fire: a links fault on the final delivery keeps links_failed")]
    public async Task ALinksFaultOnTheFinalDelivery_KeepsLinksFailed_NotRecordNotWritten()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        _failCreate = true;

        var final = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        final.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.LinksFailedReason);
        Status.Should().Be(IpWizardRunStatus.Failed);
        _log.Messages.Should().NotContain(m => m.Contains(IpWizardRunCompletionJobHandler.RecordNotWrittenCode, StringComparison.Ordinal));
    }

    [Theory(DisplayName = "037b b3b must-fire: a redelivery whose hash or run key disagrees is refused; no record")]
    [InlineData("hash")]
    [InlineData("run key")]
    public async Task ARedeliveryWhoseHashOrRunKeyDisagrees_IsRefused_AndNoRecordIsWritten(string what)
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), status: IpWizardRunStatus.Completed);
        if (what == "hash")
            Run[IpWizardRunWriter.InputsColumn] = Inputs("paris-filing").Replace(OfficeXb.ToString("D"), OfficeXa.ToString("D"), StringComparison.Ordinal);
        var before = Snapshot();

        var outcome = await Handler().ProcessAsync(what == "hash" ? Job() : Job(OtherRunId), default);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(what == "hash" ? IpWizardRunCompletionJobHandler.RunNotBindableCode : IpWizardRunCompletionJobHandler.RunNotFoundCode);
        Records.Should().BeEmpty();
        _records.H.Lookups.Should().BeEmpty("refused before the writer is called");
        ShareCalls.Should().Be(0);
        _created.Should().BeEmpty();
        Snapshot().Should().Be(before);
    }

    [Fact]
    public async Task ACompletedRecord_NamesTheCompleterFromCompletedBy_ApartFromTheDecider()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), pendingCompleter: PersonB);

        await Handler().ProcessAsync(Job(), default);

        var record = Records.Should().ContainSingle().Subject;
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact).GetString().Should().Be(PersonB.ToString("D"),
            "B completed the run: the Completed row's completer");
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(PersonA, "the decider stays A");
        record.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(PersonA);
    }

    [Fact]
    public async Task AFailedRecord_NamesNoCompleter_AndAPendingCompletersIdNeverAppears()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun(pendingCompleter: PersonB);
        _failCreate = true;

        var final = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        final.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.LinksFailedReason);
        Status.Should().Be(IpWizardRunStatus.Failed);
        ((EntityReference)Run[IpWizardRunWriter.CompletedByColumn]!).Id.Should().Be(PersonB, "the precondition: the row stores a pending completer");
        var record = Records.Should().ContainSingle().Subject;
        record.Id.Should().Be(RecordIdOf(IpWizardRunStatus.Failed));
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString().Should().Be("failed");
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact).ValueKind.Should().Be(JsonValueKind.Null);
        record.Attributes.Where(a => (a.Value is EntityReference r && r.Id == PersonB)
                                     || (a.Value is string t && t.Contains(PersonB.ToString("D"), StringComparison.OrdinalIgnoreCase)))
            .Should().BeEmpty("a stored (pending) completer is never named: only a Completed row's CompletedBy is");
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(PersonA);
        ShareCalls.Should().Be(1);
    }

    [Fact]
    public async Task AFailedRecordWriteFault_LogsTheStableCode_WithTheRunReferenceOnly()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun(pendingCompleter: PersonB);
        _failCreate = true;
        _records.H.BeforeCreate = _ => throw new HttpRequestException("Dataverse did not answer.");

        var final = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        final.Status.Should().Be(JobStatus.Failed);
        Status.Should().Be(IpWizardRunStatus.Failed, "the Failed status stands; the record is best effort (Q2)");
        Records.Should().BeEmpty();
        var line = _log.Messages.Should().ContainSingle(m => m.Contains(IpWizardRunCompletionJobHandler.FailedRecordNotWrittenCode, StringComparison.Ordinal)).Subject;
        line.Should().Contain(IpWizardRunTokenProtector.RunReference(RunId));
        Regex.IsMatch(line, "[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}").Should().BeFalse("the run reference only: no id");
        foreach (var id in new[] { RunId, Family, Basis, M0, M1, PersonA, PersonB, RecordIdOf(IpWizardRunStatus.Failed) })
            line.Should().NotContainEquivalentOf(id.ToString("N"));
        ShareCalls.Should().Be(0, "no record, no share");
    }

    [Fact(DisplayName = "037b b3b pass 1 (F2): the host stopping after the job's Failed write still gets the Failed record")]
    public async Task TheHostStoppingAfterTheFailedWrite_StillWritesTheFailedRecord_AndTheOutcomeIsLinksFailed()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();
        _failCreate = true;
        using var stopping = new CancellationTokenSource();
        // The host begins to stop just after the Failed status is committed; the record writer's Dataverse honours a cancelled token.
        AfterProgress = stopping.Cancel;
        DecisionRecordWriterIpFamilyWizardTests.HonourCancellation(_records.H);

        var final = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), stopping.Token);

        stopping.IsCancellationRequested.Should().BeTrue("the precondition: the host stopped after the Failed write");
        final.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.LinksFailedReason);
        Status.Should().Be(IpWizardRunStatus.Failed);
        Records.Should().ContainSingle("the Failed status is committed, so its record is not under the host's token")
            .Which.Id.Should().Be(RecordIdOf(IpWizardRunStatus.Failed));
        _log.Messages.Should().NotContain(m => m.Contains(IpWizardRunCompletionJobHandler.FailedRecordNotWrittenCode, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACompletedRunWithNoPersonDecider_IsRefused_OnTheRecordOnlyPass_NoRecord()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), status: IpWizardRunStatus.Completed);
        Run[IpWizardRunWriter.RequestedByColumn] = null;

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(IpWizardLinkWriter.NoRequesterCode, "a run with no person decider is refused from this kind (pin)");
        Records.Should().BeEmpty();
        _records.H.Lookups.Should().BeEmpty();
    }

    [Theory(DisplayName = "037b b3b: a refusal code on the row is stored only from the allow-list; anything else is ip_check_failed")]
    [InlineData("ip_member_duplicate_walled", "ip_check_failed")]
    [InlineData("Office refused the Smith filing", "ip_check_failed")]
    [InlineData(null, "ip_check_failed")]
    [InlineData("ip_member_duplicate_open", "ip_member_duplicate_open")]
    public async Task ARefusalCodeOnTheRow_IsStoredOnlyFromTheAllowList(string? code, string stored)
    {
        AddMemberRight(M0, 0);
        var members = JsonSerializer.Serialize(new object[]
        {
            Entry(0, M0),
            new { index = 1, memberKey = Key(1), rightId = (Guid?)null, status = IpWizardCommitMemberStatus.Refused, code, linksPending = false },
        });
        AddRun("paris-filing", inputs: Inputs("paris-filing"), members: members);

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        var refused = RecordStep(Records.Should().ContainSingle().Subject).GetProperty("values").GetProperty("refusedMembers").EnumerateArray().Single();
        refused.GetProperty("index").GetInt32().Should().Be(1);
        refused.GetProperty("memberKey").GetString().Should().Be(Key(1));
        refused.GetProperty("code").GetString().Should().Be(stored);
        refused.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["index", "memberKey", "code"], "never another row's id");
    }

    [Fact]
    public async Task TheRecordCarriesTheCodedDropsAsACount_ReDerivedFromTheRow_NoIds()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();
        _world.Remove(IpFamilyInvariant.RightTable, Carried);

        await Handler().ProcessAsync(Job(), default);

        RowMembers.Select(m => m.GetProperty(IpWizardRunCompletionJobHandler.MemberLinkDropsProperty).GetInt32()).Should().Equal(new[] { 1, 1 },
            "each member's carried target is gone: one coded drop each, counted on its entry");
        var record = Records.Should().ContainSingle().Subject;
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardLinkDropsFact).GetInt32().Should().Be(2);
        record.GetAttributeValue<string>("sprk_factsnapshot").Should().NotContain(Carried.ToString("D"), "counts only, never the dropped target's id");
        record.GetAttributeValue<string>("sprk_steps").Should().NotContain(Carried.ToString("D"));
    }

    [Theory(DisplayName = "037b b3b pass 1 (F4): a member dropped with its listed right is never in the record's created rights; it is a drop count only")]
    [InlineData("listed_right_missing")]
    [InlineData("run_key_right_mismatch")]
    public async Task AMemberDroppedWithItsListedRight_IsNeverListedAsCreated_OnlyCountedAsADrop(string drop)
    {
        AddMemberRight(M0, 0);
        if (drop == "run_key_right_mismatch")
            AddMemberRight(M1, 1, office: OutsideOffice);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), members: MemberList(M0, M1));

        var first = await Handler().ProcessAsync(Job(delivery: 1), default);
        var again = await Handler().ProcessAsync(Job(delivery: 2), default);

        first.Status.Should().Be(JobStatus.Completed);
        again.Status.Should().Be(JobStatus.Completed, "the record-only pass re-derives the same lists from the row");
        _log.Messages.Should().Contain(m => m.Contains("ip_wizard_job." + drop, StringComparison.Ordinal), "the precondition: the member was dropped as " + drop);
        var dropped = RowMembers.Single(m => m.GetProperty("index").GetInt32() == 1);
        dropped.GetProperty("rightId").GetString().Should().Be(M1.ToString("D"), "the row keeps the listed right id");
        dropped.GetProperty(IpWizardRunCompletionJobHandler.MemberDroppedProperty).GetBoolean().Should().BeTrue();
        var record = Records.Should().ContainSingle().Subject;
        RecordStep(record).GetProperty("written").EnumerateArray().Select(w => w.GetProperty("id").GetGuid()).Should().Equal([M0], "only the linked member is created");
        RecordStep(record).GetProperty("values").GetProperty("refusedMembers").EnumerateArray().Should().BeEmpty("a drop is not a refusal");
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardLinkDropsFact).GetInt32().Should().Be(1, "it appears in the drop count");
        record.Attributes.Where(a => (a.Value is EntityReference r && r.Id == M1)
                                     || (a.Value is string t && t.Contains(M1.ToString("D"), StringComparison.OrdinalIgnoreCase)))
            .Should().BeEmpty("the dropped member's right id appears nowhere in the record");
    }

    [Fact(DisplayName = "037b b3b pass 2 (F4): a listed right the link writer drops as not a run member is never listed as created")]
    public async Task AListedRightTheLinkWriterDropsAsNotARunMember_IsNeverListedAsCreated()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), members: MemberList(M0, M1));
        // M1 leaves the run key between the job's member read and the link writer's own read of the run's rights.
        _world.Entities.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == IpFamilyInvariant.RightTable && q.ColumnSet.Columns.Count == 1
                                            && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_filingbatchid")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([new Entity(IpFamilyInvariant.RightTable, M0)]));

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        _log.Messages.Should().Contain(m => m.Contains(IpWizardLinkWriter.NotARunMemberCode, StringComparison.Ordinal), "the precondition: the link writer dropped M1");
        var dropped = RowMembers.Single(m => m.GetProperty("index").GetInt32() == 1);
        dropped.GetProperty("rightId").GetString().Should().Be(M1.ToString("D"));
        dropped.GetProperty(IpWizardRunCompletionJobHandler.MemberDroppedProperty).GetBoolean().Should().BeTrue();
        var record = Records.Should().ContainSingle().Subject;
        RecordStep(record).GetProperty("written").EnumerateArray().Select(w => w.GetProperty("id").GetGuid()).Should().Equal([M0], "only the linked member is created");
        RecordStep(record).GetProperty("values").GetProperty("refusedMembers").EnumerateArray().Should().BeEmpty("a drop is not a refusal");
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardLinkDropsFact).GetInt32().Should().BeGreaterThan(0);
        record.GetAttributeValue<string>("sprk_steps").Should().NotContain(M1.ToString("D"));
    }

    [Fact(DisplayName = "037b b3b K7 ruling: a run whose every member was dropped gets exactly one Completed record, nothing created, the drops counted")]
    public async Task ARunWhoseEveryMemberWasDropped_GetsOneCompletedRecord_NothingCreated_TheDropsCounted()
    {
        // Neither listed right is under the run key any more: both members are listed_right_missing drops.
        AddRun("paris-filing", inputs: Inputs("paris-filing"), members: MemberList(M0, M1));

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed, "every final run gets a record: never record_refused or Poisoned");
        outcome.ErrorMessage.Should().NotBe(IpWizardRunCompletionJobHandler.RecordRefusedCode);
        Status.Should().Be(IpWizardRunStatus.Completed);
        RowMembers.Should().OnlyContain(m => m.GetProperty(IpWizardRunCompletionJobHandler.MemberDroppedProperty).GetBoolean(), "the precondition: every member dropped");
        var record = Records.Should().ContainSingle().Subject;
        record.Id.Should().Be(RecordIdOf(IpWizardRunStatus.Completed));
        RecordStep(record).GetProperty("written").EnumerateArray().Should().BeEmpty("nothing was created");
        RecordStep(record).GetProperty("values").GetProperty("refusedMembers").EnumerateArray().Should().BeEmpty("dropped members are not refused");
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardLinkDropsFact).GetInt32().Should().Be(2);
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString().Should().Be("completed");
        ShareCalls.Should().Be(1);
    }

    [Fact(DisplayName = "037b b3b pass 2 (K7 on the re-derive path): the record-only pass of an all-dropped Completed run writes one record, nothing created, the drops counted")]
    public async Task TheRecordOnlyPassOfAnAllDroppedCompletedRun_WritesOneRecord_NothingCreated_TheDropsCountedFromTheRow()
    {
        // No stalled-run sweep exists in this branch (DEF-26 #4278 item 2); the path that re-derives a record from a Completed row is the
        // record-only pass of a redelivery, through the same recorder.
        AddRun("paris-filing", inputs: Inputs("paris-filing"), members: MemberList(M0, M1));
        var recordFaults = 1;
        _records.H.BeforeCreate = _ =>
        {
            if (recordFaults-- > 0)
                throw new HttpRequestException("Dataverse did not answer.");
        };

        var first = await Handler().ProcessAsync(Job(delivery: 1), default);
        first.Status.Should().Be(JobStatus.Failed, "the precondition: Completed was written, its record faulted");
        Status.Should().Be(IpWizardRunStatus.Completed);
        Records.Should().BeEmpty();

        var redelivery = await Handler().ProcessAsync(Job(delivery: 2), default);

        redelivery.Status.Should().Be(JobStatus.Completed, "never record_refused or Poisoned");
        var record = Records.Should().ContainSingle().Subject;
        record.Id.Should().Be(RecordIdOf(IpWizardRunStatus.Completed));
        RecordStep(record).GetProperty("written").EnumerateArray().Should().BeEmpty("nothing was created");
        RecordStep(record).GetProperty("values").GetProperty("refusedMembers").EnumerateArray().Should().BeEmpty("dropped members are not refused");
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardLinkDropsFact).GetInt32().Should().Be(2, "the drop count re-derived from the row");
    }

    // uac-r2 b3b pass 1 (F3): the recorder's own refusals --------------------------------------------------------------

    /// <summary>The shared recorder called directly with the run row as the run writer reads it, as the application.</summary>
    private async Task<string?> RecordDirectlyAsync(Guid runId)
    {
        var services = Services();
        var row = await services.GetRequiredService<IpWizardRunWriter>().FindAsync(RunId, default);
        return await IpWizardDecisionRecorder.RecordAsync(runId, row, _records.Writer, services.GetRequiredService<SecureChildShareSynchronizer>(),
            _log.For<IpWizardRunCompletionJobHandler>(), default);
    }

    [Fact(DisplayName = "037b b3b pass 1 (F3) recorder must-fire: a row whose run key is not the run asked for is run_not_bindable; nothing written")]
    public async Task TheRecorder_RefusesARowWhoseRunKeyIsNotTheRunAskedFor_RunNotBindable()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), status: IpWizardRunStatus.Completed);

        var refused = await RecordDirectlyAsync(OtherRunId);

        refused.Should().Be(IpWizardRunCompletionJobHandler.RunNotBindableCode);
        Records.Should().BeEmpty();
        _records.H.Lookups.Should().BeEmpty("refused before the writer is called");
        ShareCalls.Should().Be(0);
        (await RecordDirectlyAsync(RunId)).Should().BeNull("the control: the same row asked for its own run is recorded");
        Records.Should().ContainSingle();
    }

    [Fact(DisplayName = "037b b3b pass 1 (F3) recorder must-fire: a row that is not final is run_not_final, before the writer")]
    public async Task TheRecorder_RefusesARunThatIsNotFinal_RunNotFinal_BeforeTheWriter()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), status: IpWizardRunStatus.Completing);

        var refused = await RecordDirectlyAsync(RunId);

        refused.Should().Be(IpWizardRunCompletionJobHandler.RunNotFinalCode, "the recorder's own refusal, not the writer's record_refused");
        Records.Should().BeEmpty();
        ShareCalls.Should().Be(0);
    }

    [Fact(DisplayName = "037b b3b pass 2 (F4) must-fire: a re-drive to Completing just after the job's Failed write still leaves exactly one Failed record")]
    public async Task AReDriveToCompletingAfterTheJobsFailedWrite_StillWritesExactlyOneFailedRecord_FromTheRowAsWritten()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun();
        _failCreate = true;
        // The starter re-drives the run to Completing just after the job's Failed write lands.
        AfterProgress = () =>
        {
            Run[IpWizardRunWriter.StatusColumn] = InMemoryEntityWorld.Opt((int)IpWizardRunStatus.Completing);
            Run["versionnumber"] = (long)++_version;
        };

        var final = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        final.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.LinksFailedReason);
        Status.Should().Be(IpWizardRunStatus.Completing, "the precondition: the run was re-driven after the Failed write");
        var record = Records.Should().ContainSingle("the run was written Failed: its Failed record is written from the row as written, not a second read").Subject;
        record.Id.Should().Be(RecordIdOf(IpWizardRunStatus.Failed));
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString().Should().Be("failed");
        _log.Messages.Should().NotContain(m => m.Contains(IpWizardRunCompletionJobHandler.FailedRecordNotWrittenCode, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "037b b3b pass 1 (F3) must-fire: the writer's ReviewInvalid refusal is record_refused and the job is Poisoned, not retried")]
    public async Task TheWritersReviewInvalidRefusal_IsRecordRefused_AndTheJobIsPoisoned()
    {
        AddMemberRight(M0, 0);
        var members = JsonSerializer.Serialize(new object[]
        {
            Entry(0, M0),
            new { index = 1, memberKey = "not a wizard member key", rightId = (Guid?)null, status = IpWizardCommitMemberStatus.Refused, code = IpErrorCodes.MemberDuplicateOpen, linksPending = false },
        });
        AddRun("paris-filing", inputs: Inputs("paris-filing"), members: members, status: IpWizardRunStatus.Completed);

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Poisoned, "a permanent refusal is never retried");
        outcome.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.RecordRefusedCode);
        Records.Should().BeEmpty();
        ShareCalls.Should().Be(0);
    }

    // Must not fire -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASecondRedeliveryAfterTheRecordExists_WritesNothing_AndTheShareRunsOnWrittenAndAlreadyRecorded()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));

        var first = await Handler().ProcessAsync(Job(delivery: 1), default);
        var links = Links.Count;
        var row = Snapshot();
        ShareCalls.Should().Be(1, "after Written");

        var second = await Handler().ProcessAsync(Job(delivery: 2), default);
        var third = await Handler().ProcessAsync(Job(delivery: 3), default);

        first.Status.Should().Be(JobStatus.Completed);
        second.Status.Should().Be(JobStatus.Completed);
        third.Status.Should().Be(JobStatus.Completed);
        Records.Should().ContainSingle("each later pass finds AlreadyRecorded and writes nothing");
        Links.Should().HaveCount(links);
        Snapshot().Should().Be(row);
        ShareCalls.Should().Be(3, "SyncChildAsync follows AlreadyRecorded too");
    }

    [Fact]
    public async Task AFailedRunReDrivenToCompleted_HoldsTwoRecords_TheFailedOneAndTheCompletedOne()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        _failCreate = true;
        await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);
        Status.Should().Be(IpWizardRunStatus.Failed);

        // The starter's re-drive (a commit of the same run) sets the run back to Completing and submits the job again.
        Run[IpWizardRunWriter.StatusColumn] = InMemoryEntityWorld.Opt((int)IpWizardRunStatus.Completing);
        Run["versionnumber"] = (long)++_version;
        _failCreate = false;
        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        Status.Should().Be(IpWizardRunStatus.Completed);
        Records.Select(r => r.Id).Should().Equal(RecordIdOf(IpWizardRunStatus.Failed), RecordIdOf(IpWizardRunStatus.Completed));
        Records.Select(r => Facts(r).GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString()).Should().Equal("failed", "completed");
    }

    [Fact(DisplayName = "037b b3b pass 1 ruling pin: B completes, the final delivery fails, A re-drives: the record's completer is B, A decides")]
    public async Task BCompletes_TheFinalDeliveryFails_ARedrives_TheCompletedRecordNamesBAsCompleter_AndAAsDecider()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"), status: IpWizardRunStatus.Started);
        var runs = Services().GetRequiredService<IpWizardRunWriter>();
        // B completes A's run: the commit's completion progress names B (the server-resolved caller), so the row keeps B as pending completer.
        await runs.UpdateProgressAsync((await runs.FindAsync(RunId, default))!,
            new IpWizardRunProgress(IpWizardRunStatus.Completing, 2, null, LinksPending: true, 2, CompletedBy: PersonB), default);
        // The job's final delivery fails: the run is Failed, with its Failed record.
        _failCreate = true;
        await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);
        Status.Should().Be(IpWizardRunStatus.Failed);
        // A re-drives: the starter's commit progress names no completer (a retry, not a completion).
        await runs.UpdateProgressAsync((await runs.FindAsync(RunId, default))!,
            new IpWizardRunProgress(IpWizardRunStatus.Completing, 2, null, LinksPending: true, 3, CompletedBy: null), default);
        _failCreate = false;

        var outcome = await Handler().ProcessAsync(Job(), default);

        outcome.Status.Should().Be(JobStatus.Completed);
        Records.Select(r => r.Id).Should().Equal(RecordIdOf(IpWizardRunStatus.Failed), RecordIdOf(IpWizardRunStatus.Completed));
        var completed = Records[1];
        Facts(completed).GetProperty(DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact).GetString().Should().Be(PersonB.ToString("D"),
            "the completer is the person whose Complete action was stamped (B); A's re-drive is a retry");
        completed.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(PersonA, "A decides");
        completed.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(PersonA);
        Facts(Records[0]).GetProperty(DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact).ValueKind.Should().Be(JsonValueKind.Null, "a Failed record names no completer");
    }

    [Fact]
    public async Task TheStarterCompletingTheirOwnRun_GivesARecordWithNoSeparateCompleter()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));

        await Handler().ProcessAsync(Job(), default);

        var record = Records.Should().ContainSingle().Subject;
        Facts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact).ValueKind.Should().Be(JsonValueKind.Null);
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(PersonA);
    }

    // =====================================================================================
    // Task 037b b4 (owner 2026-12-15): a completed run raises no creating Action and no rules trigger in R1
    // =====================================================================================

    /// <summary>What the job (and the writers it calls) created, by table: the run's links and its Decision Records, nothing else.</summary>
    private IEnumerable<string> CreatedTables() => _created.Concat(Records).Select(e => e.LogicalName).Distinct(StringComparer.Ordinal);

    [Fact(DisplayName = "037b b4 control (must fire): the harness sees a rules.evaluate submission and a sprk_event create made through the services the job holds")]
    public async Task TheHarness_SeesARulesEvaluateSubmission_AndASprkEventCreate_IfTheJobsServicesAreUsedThatWay()
    {
        var services = Services();

        await services.GetRequiredService<JobSubmissionService>().SubmitJobAsync(
            EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(Guid.NewGuid(), M0, Family, "ipmember"), "t-control"), default);
        await services.GetRequiredService<IGenericEntityService>().CreateAsync(new Entity("sprk_event", Guid.NewGuid()), default);

        _submitted.Should().ContainSingle().Which.JobType.Should().Be(EvaluateActionJobHandler.JobTypeName);
        EvaluateActionJobHandler.JobTypeName.Should().Be("rules.evaluate");
        CreatedTables().Should().Contain("sprk_event");
    }

    [Theory(DisplayName = "037b b4 (owner 2026-12-15): a Completed run writes no sprk_event row and submits no job at all (no rules.evaluate), on the first delivery and on a record-only redelivery")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACompletedRun_WritesNoSprkEvent_AndSubmitsNoRulesEvaluate_OnTheFirstDeliveryAndOnARecordOnlyRedelivery(bool recordOnlyRedelivery)
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));

        var first = await Handler().ProcessAsync(Job(delivery: 1), default);
        first.Status.Should().Be(JobStatus.Completed);
        if (recordOnlyRedelivery)
        {
            // The run is Completed, so the next delivery is the record-only pass (b3b Q1 ruling (a)); it must raise nothing either.
            Status.Should().Be(IpWizardRunStatus.Completed);
            (await Handler().ProcessAsync(Job(delivery: 2), default)).Status.Should().Be(JobStatus.Completed);
        }

        Status.Should().Be(IpWizardRunStatus.Completed);
        CreatedTables().Should().BeEquivalentTo([IpLinks.LinkTable, "sprk_decisionrecord"], "the job creates links and its Decision Record, never an Action (sprk_event)");
        _submitted.Where(j => j.JobType == EvaluateActionJobHandler.JobTypeName).Should().BeEmpty("no rules.evaluate trigger at completion: wizard members are Planned, and 062 triggers them when their base date is set");
        _submitted.Should().BeEmpty("the completion job submits no job of any type");
    }

    [Fact(DisplayName = "037b b4 (owner 2026-12-15): a Failed run writes no sprk_event row and submits no job (no rules.evaluate)")]
    public async Task AFailedRun_WritesNoSprkEvent_AndSubmitsNoRulesEvaluate()
    {
        AddMemberRight(M0, 0);
        AddMemberRight(M1, 1);
        AddRun("paris-filing", inputs: Inputs("paris-filing"));
        _failCreate = true;

        var outcome = await Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), default);

        outcome.ErrorMessage.Should().Be(IpWizardRunCompletionJobHandler.LinksFailedReason);
        Status.Should().Be(IpWizardRunStatus.Failed);
        CreatedTables().Should().BeEquivalentTo(["sprk_decisionrecord"], "a Failed run leaves only its Failed Decision Record: no link, no Action");
        _submitted.Should().BeEmpty("a Failed run triggers nothing");
    }

    private string Snapshot() => string.Join("|", Run.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + Text(a.Value)));

    private static string Text(object? v) => v switch
    {
        EntityReference r => r.Id.ToString(),
        OptionSetValue o => o.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        null => "null",
        _ => v.ToString() ?? string.Empty,
    };

    /// <summary>One sink for every logger of the job, the run writer and the link writer.</summary>
    private sealed class ListLogger
    {
        public List<string> Messages { get; } = [];

        public ILogger<T> For<T>() => new Sink<T>(this);

        private sealed class Sink<T>(ListLogger owner) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner.Messages)
                    owner.Messages.Add(formatter(state, exception));
            }
        }
    }
}
