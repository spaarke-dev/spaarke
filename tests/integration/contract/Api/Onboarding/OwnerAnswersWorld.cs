using System.Net.Http.Json;
using System.ServiceModel;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Onboarding;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Sprk.Bff.Api.Tests.Api.Platform;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;

/// <summary>
/// One Dataverse for the owner-answers route (data-onboarding task 015 slice 4e-2): the owner directory, the stamp world, the import
/// batch and the calling application's user, read by the REAL filter, batch store, answers service, create and owner resolver. The
/// only doubles are the module boundaries: the Dataverse seam, the token and the app-only writer, which refuses every call but the
/// single create's.
/// </summary>
internal sealed class OwnerAnswersWorld
{
    /// <summary>The object id <see cref="KeylessProofFakeAuthHandler"/> puts in every token.</summary>
    public static readonly Guid CallerOid = Guid.Parse("230b0000-0000-0000-0000-000000000001");

    public static readonly Guid Loader = Guid.Parse("4e200000-0000-4000-8000-000000000001");
    public static readonly Guid OtherLoader = Guid.Parse("4e200000-0000-4000-8000-000000000002");
    public static readonly Guid Batch = Guid.Parse("4e200000-0000-4000-8000-000000000003");
    public static readonly Guid BffUser = Guid.Parse("4e200000-0000-4000-8000-000000000004");

    public static readonly Guid Person = Guid.Parse("4e200000-0000-4000-8000-000000000011");
    public static readonly Guid PersonOid = Guid.Parse("4e200000-0000-4000-8000-000000000012");
    public static readonly Guid DisabledPerson = Guid.Parse("4e200000-0000-4000-8000-000000000013");
    public static readonly Guid Application = Guid.Parse("4e200000-0000-4000-8000-000000000014");
    public static readonly Guid Outsider = Guid.Parse("4e200000-0000-4000-8000-000000000015");

    /// <summary>An Owner team of the customer's top unit, not its default team: one that may be a batch's fallback team.</summary>
    public static readonly Guid FallbackTeam = Guid.Parse("4e200000-0000-4000-8000-000000000016");
    public const string FallbackTeamName = "Quillfeather Intake";

    public static readonly Guid Matter = Guid.Parse("4e200000-0000-4000-8000-000000000021");
    public static readonly Guid MatterInSubUnit = Guid.Parse("4e200000-0000-4000-8000-000000000022");
    public static readonly Guid SecureMatter = Guid.Parse("4e200000-0000-4000-8000-000000000023");
    public static readonly Guid TeamlessMatter = Guid.Parse("4e200000-0000-4000-8000-000000000024");
    public static readonly Guid Project = Guid.Parse("4e200000-0000-4000-8000-000000000025");
    public static readonly Guid SecureProject = Guid.Parse("4e200000-0000-4000-8000-000000000026");
    public static readonly Guid Invoice = Guid.Parse("4e200000-0000-4000-8000-000000000027");
    public static readonly Guid SecureInvoice = Guid.Parse("4e200000-0000-4000-8000-000000000028");
    public static readonly Guid CanonicalDocument = Guid.Parse("4e200000-0000-4000-8000-000000000029");
    public static readonly Guid Contact = Guid.Parse("4e200000-0000-4000-8000-00000000002a");
    public static readonly Guid ServiceRequest = Guid.Parse("4e200000-0000-4000-8000-00000000002b");
    public static readonly Guid SecureDocument = Guid.Parse("4e200000-0000-4000-8000-00000000002c");

    public static readonly Guid MatterType = Guid.Parse("4e200000-0000-4000-8000-000000000031");
    public static readonly Guid ContactType = Guid.Parse("4e200000-0000-4000-8000-000000000032");
    public static readonly Guid ProjectType = Guid.Parse("4e200000-0000-4000-8000-000000000033");
    public static readonly Guid TodoType = Guid.Parse("4e200000-0000-4000-8000-000000000034");
    public static readonly Guid UnknownType = Guid.Parse("4e200000-0000-4000-8000-000000000035");

    public static readonly Dictionary<Guid, string> Types = new()
    {
        [MatterType] = "sprk_matter",
        [ContactType] = "contact",
        [ProjectType] = "sprk_project",
        [TodoType] = "sprk_todo",
    };

    private readonly InMemoryContactIdentityStore _contacts = new();

    public OwnerAnswersWorld()
    {
        Directory = Directory.Standard();
        Directory.CustomerBusinessUnitSetting = Directory.ChildBu.ToString("D");
        var teamlessUnit = Guid.Parse("4e200000-0000-4000-8000-000000000041");
        Directory
            .WithBusinessUnit(teamlessUnit, "No default team", parent: Directory.ChildBu)
            .WithUser(Person, PersonOid, Directory.CustomerChildBu)
            .WithDisabledUser(DisabledPerson, Guid.NewGuid(), Directory.CustomerChildBu)
            .WithUser(Application, Guid.NewGuid(), Directory.CustomerChildBu)
            .WithPrincipalKind(Application, Guid.NewGuid(), accessMode: 4)
            .WithUser(Outsider, Guid.NewGuid(), Directory.GeneralBu)
            .WithTeam(FallbackTeam, Directory.ChildBu, isDefault: false, teamType: 0, FallbackTeamName)
            .WithTeamMember(FallbackTeam, Person)
            .WithTeamMember(FallbackTeam, Outsider)
            .WithTeamMember(FallbackTeam, DisabledPerson)
            .WithTeamMember(FallbackTeam, Application)
            .WithOrdinaryRoot("sprk_matter", Matter)
            .WithRecord("sprk_matter", MatterInSubUnit, Directory.CustomerChildBu, owningTeam: Directory.CustomerChildTeam)
            .WithSecureRoot("sprk_matter", SecureMatter)
            .WithRecord("sprk_matter", TeamlessMatter, teamlessUnit)
            .WithOrdinaryRoot("sprk_project", Project)
            .WithSecureRoot("sprk_project", SecureProject)
            .WithRecord("sprk_servicerequest", ServiceRequest, Directory.CustomerChildBu, owningTeam: Directory.CustomerChildTeam)
            .WithRecord("sprk_document", CanonicalDocument, Directory.ChildBu, owningTeam: Directory.ChildTeam)
            .WithRecord("sprk_document", SecureDocument, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam);
        InvoiceUnder(Invoice, MatterInSubUnit);
        Directory.WithRecord("sprk_invoice", SecureInvoice, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam);
        Stamps.Row("sprk_invoice", SecureInvoice, [("sprk_matter", "sprk_matter", SecureMatter)]);
        foreach (var (type, table) in Types)
        {
            Directory.WithRecord("sprk_recordtype_ref", type, owningBusinessUnit: null,
                extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = table });
        }

        _contacts.DefaultTeams[Directory.ChildBu] = [Directory.ChildTeam];
        BatchRow = LoadingBatch();
        Users = [ApplicationUser(Loader)];
    }

    public Directory Directory { get; }

    public StampWorld Stamps { get; } = new();

    /// <summary>What Dataverse holds for the token's object id.</summary>
    public List<Entity> Users { get; set; }

    public Exception? UserReadFault { get; set; }

    /// <summary>The batch row; null: Dataverse answers that it does not exist.</summary>
    public Entity? BatchRow { get; set; }

    public Exception? BatchReadFault { get; set; }

    /// <summary>False: the environment has no <c>sprk_loadedby</c>, so a read naming it faults.</summary>
    public bool LoadedByExists { get; set; } = true;

    /// <summary>False: the environment has none of the three fallback team columns, so a read naming one faults.</summary>
    public bool FallbackTeamsExist { get; set; } = true;

    /// <summary>True: the BFF may not read <c>sprk_loadedby</c>, so Dataverse leaves it out of the row whatever it holds.</summary>
    public bool LoadedByIsMasked { get; set; }

    /// <summary>The columns a field security profile of the BFF's user grants Read on.</summary>
    public List<(string Table, string Column)> ReadGrants { get; } =
    [
        (ImportBatchStore.EntityName, ImportBatchStore.LoadedByColumn),
        .. ImportBatchSecuredColumns.FallbackTeam.Select(column => (ImportBatchStore.EntityName, column)),
    ];

    /// <summary>The Direct message owner team's lookup; the environment names no such team unless a test does.</summary>
    public DirectMessageOwnerTeam DirectTeam { get; set; } = DirectMessageOwnerTeamDouble.Unconfigured();

    /// <summary>Settings beside those of <see cref="Configuration"/>.</summary>
    public Dictionary<string, string?> Settings { get; } = [];

    /// <summary>The fallback team the questions of <see cref="AskAsync"/> and <see cref="AnswerAsync"/> are asked with.</summary>
    public Guid? AskedWithTeam { get; set; }

    /// <summary>Thrown by the first read of the secured-column proof, when set.</summary>
    public Exception? ProofFault { get; set; }

    /// <summary>The resolver's answer, when a test replaces the real one.</summary>
    public RecordOwnerResolution? ResolverAnswer { get; set; }

    /// <summary>The access-conferring columns the environment is set up with, per table; null: the BFF has no such setting.</summary>
    public Dictionary<string, string?[]>? BoundConferringColumns { get; set; }

    /// <summary>True: the environment's setting does not bind, so reading it faults.</summary>
    public bool BoundConferringColumnsFault { get; set; }

    /// <summary>The batch route's reads, in order: "caller", "batch", "proof".</summary>
    public List<string> Reads { get; } = [];

    /// <summary>What the answers service logged.</summary>
    public CapturingLog<OwnerAnswersService> AnswersLog { get; } = new();

    public CapturingLog<OwnerAnswersEndpointsLog> Log { get; } = new();

    internal sealed class OwnerAnswersEndpointsLog;

    /// <summary>An ordinary invoice, owned in the customer's top unit, filed under <paramref name="matter"/>.</summary>
    public void InvoiceUnder(Guid invoice, Guid matter)
    {
        Directory.WithRecord("sprk_invoice", invoice, Directory.ChildBu, owningTeam: Directory.ChildTeam,
            extra: new Dictionary<string, object> { ["sprk_matter"] = new EntityReference("sprk_matter", matter) });
        Stamps.Row("sprk_invoice", invoice, [("sprk_matter", "sprk_matter", matter)]);
    }

    public static Entity ApplicationUser(Guid id, bool disabled = false) =>
        new("systemuser", id) { ["isdisabled"] = disabled, ["applicationid"] = Guid.NewGuid() };

    public static Entity BatchIn(ImportBatchStatus status, EntityReference? loadedBy)
    {
        const string policy = "{}";
        var row = new Entity(ImportBatchStore.EntityName, Batch)
        {
            [ImportBatchStore.StatusColumn] = new OptionSetValue((int)status),
            [ImportBatchStore.MappingVersionColumn] = 3,
            [ImportBatchStore.ApprovedMappingVersionColumn] = 3,
            [ImportBatchStore.ReportHashColumn] = "ab12",
            [ImportBatchStore.ApprovedReportHashColumn] = "ab12",
            [ImportBatchStore.TriggerPolicyColumn] = policy,
            [ImportBatchStore.TriggerPolicyHashColumn] = ImportBatchStateMachine.PolicyHashOf(policy),
            [ImportBatchStore.ApprovalColumn] = new EntityReference("sprk_decisionrecord", Guid.NewGuid()),
        };
        // Dataverse leaves an empty column out of the row it returns.
        if (loadedBy is not null)
            row[ImportBatchStore.LoadedByColumn] = loadedBy;
        return row;
    }

    /// <summary>The batch holds this team as chosen, and as approved.</summary>
    public void HoldTeam(Guid? chosen, Guid? approved)
    {
        foreach (var (column, team) in new[] { (ImportBatchStore.FallbackTeamColumn, chosen), (ImportBatchStore.ApprovedFallbackTeamColumn, approved) })
        {
            if (team is { } id)
                BatchRow![column] = new EntityReference("team", id);
            else
                BatchRow!.Attributes.Remove(column);
        }
    }

    public static Entity LoadingBatch() => BatchIn(ImportBatchStatus.Loading, new EntityReference("systemuser", Loader));

    public IConfiguration Configuration => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["AzureAd:TenantId"] = "test-tenant-id",
        ["AzureAd:ClientId"] = "test-app-id",
        ["ExternalAccess:CustomerBusinessUnitId"] = Directory.CustomerBusinessUnitSetting,
    }.Concat(Settings)).Build();

    // ── The services ──────────────────────────────────────────────────────────────────────────────────────────────

    public RecordCreationService Creation(bool writes = false)
    {
        var appOnly = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
        if (writes)
        {
            appOnly
                .Setup(a => a.UpdateRecordFieldsAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>(), null))
                .Callback<string, Guid, Dictionary<string, object?>, CancellationToken, Guid?>((table, id, _, _, _) => Stamps.Row(table, id))
                .Returns(Task.CompletedTask);
        }

        IRecordOwnershipResolver resolver = Directory.Resolver(
            customerContactOwner: IdentityBindingTestKit.OwnerAwareBinder(_contacts, Directory.ChildBu));
        if (ResolverAnswer is { } answer)
        {
            var fixedAnswer = new Mock<IRecordOwnershipResolver>(MockBehavior.Strict);
            fixedAnswer.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(answer);
            resolver = fixedAnswer.Object;
        }

        return RouteRecordCreation.Over(
            resolver, appOnly.Object, Stamps.Restamper, SecureChildShareWorld.Standard().Synchronizer(new FakeRecordShareTable()),
            SecureRootFilingGateFixtures.Over(Entities()), MembershipScopes(), entities: Entities());
    }

    private IServiceScopeFactory MembershipScopes()
    {
        var services = new ServiceCollection();
        if (BoundConferringColumnsFault)
            services.AddOptions<MembershipOptions>().Validate(_ => false);
        else if (BoundConferringColumns is { } bound)
        {
            services.AddSingleton(Options.Create(new MembershipOptions
            {
                AccessConferringRoles = new AccessConferringRegistry
                {
                    Entities = bound.ToDictionary(
                        t => t.Key, t => t.Value.Select(c => new AccessConferringColumn { Field = c!, IdentityType = "Contact" }).ToList()),
                },
            }));
        }

        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }

    public OwnerAnswersService Answers() =>
        new(Creation(), Entities(), Configuration, DirectTeam, AnswersLog);

    /// <summary>The answer to one question, as the loader reads it from the route's response.</summary>
    public async Task<OwnerAnswer> AskAsync(OwnerQuestion question)
    {
        var id = Guid.NewGuid();
        var answers = await Answers().AnswerAsync([new AskedOwnerQuestion(id, question)], AskedWithTeam, CancellationToken.None);
        return OwnerAnswersContract.Read(new OwnerAnswersResponse(OwnerAnswersContract.LoadingStatus, answers), [id], OwnerAnswerUse.Write)[id];
    }

    /// <summary>The answer to one question as the route sends it, its code included.</summary>
    public async Task<OwnerAnswerItem> AnswerAsync(OwnerQuestion question) =>
        (await Answers().AnswerAsync([new AskedOwnerQuestion(Guid.NewGuid(), question)], AskedWithTeam, CancellationToken.None)).Single();

    public IGenericEntityService Entities()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (ReadPermissionAnswer(query) is { } permissions)
                    return permissions;
                if (query.EntityName != "systemuser" || query.Criteria.Conditions.All(c => c.AttributeName != "azureactivedirectoryobjectid"))
                    return Task.FromResult(Directory.Answer(query));

                Reads.Add("caller");
                if (UserReadFault is { } fault)
                    return Task.FromException<EntityCollection>(fault);
                var oid = query.Criteria.Conditions.Single().Values.Single();
                return Task.FromResult(new EntityCollection(
                    CallerOid.Equals(oid) ? Users.Take(query.TopCount ?? int.MaxValue).ToList() : []));
            });
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<FetchExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
                table == ImportBatchStore.EntityName ? ReadBatch(id, columns) : Task.FromResult(RowOf(table, id)));
        return entities.Object;
    }

    /// <summary>The reads of the secured-column proof: the BFF's own user, his System Administrator role (he holds none), his grants.</summary>
    private Task<EntityCollection>? ReadPermissionAnswer(QueryExpression query)
    {
        switch (query.EntityName)
        {
            case "systemuser" when query.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.EqualUserId):
                Reads.Add("proof");
                return ProofFault is { } fault
                    ? Task.FromException<EntityCollection>(fault)
                    : Task.FromResult(new EntityCollection([new Entity("systemuser", BffUser) { ["systemuserid"] = BffUser }]));
            case "role":
                return Task.FromResult(new EntityCollection());
            case "fieldpermission":
                var asked = query.Criteria.Conditions.Single(c => c.AttributeName == "attributelogicalname").Values;
                return Task.FromResult(new EntityCollection(ReadGrants.Where(g => asked.Contains(g.Column))
                    .Select(g => new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = g.Table, ["attributelogicalname"] = g.Column })
                    .ToList()));
            default:
                return null;
        }
    }

    /// <summary>A row the single create reads back by id after it decided: a user's, a team's or a business unit's.</summary>
    private Entity RowOf(string table, Guid id)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet("businessunitid") };
        query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, id);
        var row = Directory.Answer(query).Entities.SingleOrDefault() ?? new Entity(table, id);
        row["sprk_matternumber"] = row["sprk_projectnumber"] = row["sprk_eventnumber"] = "N-1";
        return row;
    }

    private Task<Entity> ReadBatch(Guid id, string[] columns)
    {
        Reads.Add("batch");
        if (BatchReadFault is { } fault)
            return Task.FromException<Entity>(fault);
        if ((!LoadedByExists && columns.Contains(ImportBatchStore.LoadedByColumn))
            || (!FallbackTeamsExist && columns.Intersect(ImportBatchSecuredColumns.FallbackTeam).Any()))
            return Task.FromException<Entity>(Fault(unchecked((int)0x80041103)));
        if (BatchRow is not { } row || row.Id != id)
            return Task.FromException<Entity>(Fault(-2147220969));

        var read = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        foreach (var column in columns.Where(c => row.Contains(c) && !(LoadedByIsMasked && c == ImportBatchStore.LoadedByColumn)))
            read[column] = row[column];
        return Task.FromResult(read);
    }

    public static FaultException<OrganizationServiceFault> Fault(int code, string reason = "fault") =>
        new(new OrganizationServiceFault { ErrorCode = code, Message = reason }, new FaultReason(reason));

    /// <summary>Dataverse's refusal of a read, which names the privilege that is missing.</summary>
    public static FaultException<OrganizationServiceFault> Denied(string privilege) =>
        Fault(unchecked((int)0x80040220), $"Principal user (Id={Loader}, type=8, roleCount=1) is missing {privilege} privilege (Id={Batch}) on OTC=1.");

    // ── The route ─────────────────────────────────────────────────────────────────────────────────────────────────

    public const string Path = "/api/onboarding/batches/{0}/owner-answers";

    /// <summary>The real route over this world, in a host of its own.</summary>
    public async Task<OwnerAnswersHost> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddConfiguration(Configuration);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new Capture(Log));
        builder.Services.AddAuthentication(KeylessProofFakeAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, KeylessProofFakeAuthHandler>(KeylessProofFakeAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(o => o.AddPolicy("job-submission",
            _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("test")));
        builder.Services.AddSingleton(Entities());
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddTransient<ImportBatchStore>();
        builder.Services.AddScoped(_ => Answers());
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapOwnerAnswersEndpoints();
        await app.StartAsync();
        return new OwnerAnswersHost(app);
    }

    private sealed class Capture(CapturingLog<OwnerAnswersEndpointsLog> log) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) =>
            categoryName.StartsWith("Sprk.", StringComparison.Ordinal) || categoryName.StartsWith("Spaarke.", StringComparison.Ordinal)
                ? log
                : NullLogger.Instance;

        public void Dispose()
        {
        }
    }
}

/// <summary>The route's test host and the calls a test makes of it.</summary>
internal sealed class OwnerAnswersHost(WebApplication app) : IAsyncDisposable
{
    /// <summary>One valid question: an event filed under an ordinary matter.</summary>
    public static object ValidBody => new
    {
        questions = new[]
        {
            new
            {
                id = Guid.NewGuid(),
                table = "sprk_event",
                parents = new[] { new { column = "sprk_regardingmatter", id = OwnerAnswersWorld.Matter } },
            },
        },
    };

    public HttpClient Client(
        string? roles = OwnerAnswersAuthorizationFilter.AppRoleValue, string? scope = null, string? idtyp = "app", string? audience = null,
        string? tenantId = null, bool authenticated = true)
    {
        var client = app.GetTestClient();
        if (authenticated)
            client.DefaultRequestHeaders.Authorization = new("Bearer", "test");
        if (roles is not null) client.DefaultRequestHeaders.Add(KeylessProofFakeAuthHandler.RolesHeader, roles);
        if (scope is not null) client.DefaultRequestHeaders.Add(KeylessProofFakeAuthHandler.ScopeHeader, scope);
        if (idtyp is not null) client.DefaultRequestHeaders.Add(KeylessProofFakeAuthHandler.IdtypHeader, idtyp);
        if (audience is not null) client.DefaultRequestHeaders.Add(KeylessProofFakeAuthHandler.AudienceHeader, audience);
        if (tenantId is not null) client.DefaultRequestHeaders.Add(KeylessProofFakeAuthHandler.TenantHeader, tenantId);
        return client;
    }

    public Task<HttpResponseMessage> AskAsync(object? body = null, HttpClient? client = null, Guid? batch = null) =>
        (client ?? Client()).PostAsync(string.Format(OwnerAnswersWorld.Path, batch ?? OwnerAnswersWorld.Batch), JsonContent.Create(body ?? ValidBody));

    /// <summary>A ProblemDetails body without its correlation id, which every request has its own of.</summary>
    public static async Task<string> BodyWithoutCorrelationAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return string.Join("|", json.RootElement.EnumerateObject().Where(p => p.Name != "correlationId").Select(p => $"{p.Name}={p.Value}"));
    }

    public static async Task<string?> CodeAsync(HttpResponseMessage response, string property = "errorCode")
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty(property, out var code) ? code.GetString() : null;
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}
