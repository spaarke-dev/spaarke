using System.Net.Http.Json;
using System.ServiceModel;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Onboarding;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Api.Platform;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;

/// <summary>
/// The users and contacts of one Dataverse for the person-answers route (data-onboarding task 035), read by the REAL filter, gate, batch
/// store and service. The caller, the batch, the business units and the reads of the column proof are <see cref="OwnerAnswersWorld"/>'s;
/// only the Dataverse seam is a double.
/// </summary>
/// <remarks>As Dataverse does: text is compared without regard to case, a secured column the BFF may not read is left out of the row and
/// matches no condition, and a long answer comes in pages.</remarks>
internal sealed class PersonAnswersWorld
{
    public const string Path = "/api/onboarding/batches/{0}/person-answers";
    public const string SourceSystem = "legacy-ipms";

    // The planes of a contact's binding.
    public const int ExternalPlane = 100000000;
    public const int WorkforcePlane = 100000001;
    public const int HomePlane = 100000002;

    private static readonly (string Table, string Column)[] Secured =
    [
        ("systemuser", "sprk_primarycontact"), ("contact", "sprk_externalobjectid"), ("contact", "sprk_identityplane"),
        ("systemuser", "sprk_hometenantid"), ("systemuser", "sprk_homeobjectid"), ("contact", "sprk_externaltenantid"),
        ("contact", "sprk_externalaccessremovedon"),
    ];

    private readonly List<Entity> _rows = [];

    public PersonAnswersWorld()
    {
        Base.BatchRow![ImportBatchStore.SourceSystemColumn] = SourceSystem;
        Base.ReadGrants.AddRange(Secured);
    }

    public OwnerAnswersWorld Base { get; } = new();

    /// <summary>The rows of one page of a read.</summary>
    public int RowsPerPage { get; set; } = int.MaxValue;

    /// <summary>Thrown by the read it names, by table, condition column and page.</summary>
    public Func<string, string, int, Exception?>? Fault { get; set; }

    /// <summary>Secured columns the BFF reads on the rows shared with it, though no profile grants it the column.</summary>
    public HashSet<(string Table, string Column)> SharedWithTheBff { get; } = [];

    /// <summary>The columns this environment does not have: a read that names one faults as Dataverse does.</summary>
    public HashSet<string> MissingColumns { get; } = [];

    /// <summary>Thrown by the read of the business unit it is given.</summary>
    public Func<Guid, Exception?>? UnitFault { get; set; }

    /// <summary>The reads of users and contacts, in order.</summary>
    public List<(string Table, string Column, int Page)> Reads { get; } = [];

    public CapturingLog<PersonAnswersService> ServiceLog { get; } = new();

    /// <summary>The answers about matches, which are <c>MatchConfirmationServiceTests</c>' subject: these pairs are confirmed.</summary>
    public HashSet<Guid> ConfirmedPairs { get; } = [];

    private sealed class FixedMatches(PersonAnswersWorld world)
        : MatchConfirmationService(null!, null!, null!, null!, null!, null!, null!, null!, null!, NullLogger<MatchConfirmationService>.Instance)
    {
        internal override Task<IReadOnlyList<PersonAnswerItem>> AnswerAsync(
            ImportBatchSnapshot batch, IReadOnlyList<PersonAnswersEntry> asked, CancellationToken ct) =>
            !batch.Extra.ContainsKey(ImportBatchStore.CreatedByPersonColumn) ? throw new InvalidOperationException("the batch's creator was not read") :
            Task.FromResult<IReadOnlyList<PersonAnswerItem>>([.. asked.Select(entry =>
                new PersonAnswerItem(entry.Id, "resolved", MatchConfirmed: world.ConfirmedPairs.Contains(entry.Match!.PairId)))]);
    }

    /// <summary>An enabled person of the customer's child unit, unless told otherwise.</summary>
    public Entity User(
        string upn, Guid? contact = null, bool? disabled = false, bool application = false, Guid? unit = null, Guid? oid = null,
        int? accessMode = 0, (Guid Directory, Guid Object)? home = null)
    {
        var user = new Entity("systemuser", Guid.NewGuid())
        {
            ["domainname"] = upn,
            ["businessunitid"] = new EntityReference("businessunit", unit ?? Directory.CustomerChildBu),
            ["azureactivedirectoryobjectid"] = oid ?? Guid.NewGuid(),
        };
        if (disabled is { } off)
            user["isdisabled"] = off;
        if (accessMode is { } mode)
            user["accessmode"] = new OptionSetValue(mode);
        if (home is { } pair)
            (user["sprk_hometenantid"], user["sprk_homeobjectid"]) = (pair.Directory.ToString("D"), pair.Object.ToString("D"));
        if (application)
            user["applicationid"] = Guid.NewGuid();
        if (contact is { } id)
            user["sprk_primarycontact"] = new EntityReference("contact", id);
        _rows.Add(user);
        return user;
    }

    public Guid Contact(string? key = null, int? state = 0, Guid? boundTo = null, int? plane = WorkforcePlane, string system = SourceSystem)
    {
        var contact = new Entity("contact", Guid.NewGuid());
        if (state is { } code)
            contact["statecode"] = new OptionSetValue(code);
        if (key is not null)
            (contact["sprk_sourceid"], contact["sprk_sourcesystem"]) = (key, system);
        if (boundTo is { } oid)
        {
            contact["sprk_externalobjectid"] = oid.ToString("D");
            if (plane is { } marker)
                contact["sprk_identityplane"] = new OptionSetValue(marker);
        }

        _rows.Add(contact);
        return contact.Id;
    }

    /// <summary>A contact bound on the home directory's plane; without a directory when that is null.</summary>
    public Guid HomeContact(Guid? directory, Guid boundTo, string? key = null, int state = 0)
    {
        var id = Contact(key, state, boundTo, HomePlane);
        if (directory is { } tenant)
            Row(id)["sprk_externaltenantid"] = tenant.ToString("D");
        return id;
    }

    /// <summary>A stored user or contact, to change it.</summary>
    public Entity Row(Guid id) => _rows.Single(row => row.Id == id);

    public Entity UserNamed(string upn) => _rows.Single(row => row.GetAttributeValue<string>("domainname") == upn);

    public Guid ContactWithKey(string key) => _rows.Single(row => row.GetAttributeValue<string>("sprk_sourceid") == key).Id;

    public void Remove(Guid id) => _rows.RemoveAll(row => row.Id == id);

    public PersonAnswersService Service() => new(Entities(), Base.Configuration, ServiceLog);

    /// <summary>The answers as the job reads them from the route's response, by name or key.</summary>
    public async Task<IReadOnlyDictionary<string, PersonAnswer>> AskAsync(
        IEnumerable<string>? upns = null, IEnumerable<string>? keys = null, string? system = SourceSystem, CancellationToken ct = default)
    {
        var asked = (upns ?? []).Select(upn => new PersonAnswersEntry { Id = Guid.NewGuid(), Upn = upn })
            .Concat((keys ?? []).Select(key => new PersonAnswersEntry { Id = Guid.NewGuid(), SourceKey = key })).ToList();
        var items = await Service().AnswerAsync(system, asked, ct);
        if (!items.Select(item => item.Id).SequenceEqual(asked.Select(entry => entry.Id)))
            throw new InvalidOperationException("The answers do not stand in the order asked.");
        var read = PersonAnswersContract.Read(new PersonAnswersResponse(OwnerAnswersContract.LoadingStatus, items), asked, OwnerAnswerUse.Write);
        for (var i = 0; i < asked.Count; i++)
        {
            // What the reading makes undecided was sent as undecided, with one of the causes: no answer is one the job cannot read.
            if (read[asked[i].Id] is { State: PersonAnswerState.Undecided } told
                && (told.Cause is null || items[i] != new PersonAnswerItem(asked[i].Id, "undecided", Cause: told.Cause)))
                throw new InvalidOperationException($"The job cannot read the answer {items[i]}.");
        }

        return asked.ToDictionary(entry => entry.Upn ?? entry.SourceKey!, entry => read[entry.Id]);
    }

    public async Task<PersonAnswer> AskUserAsync(string upn) => (await AskAsync([upn]))[upn];

    public async Task<PersonAnswer> AskKeyAsync(string key) => (await AskAsync(keys: [key]))[key];

    public IGenericEntityService Entities()
    {
        var inner = Base.Entities();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) =>
                query.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.In) && query.EntityName is "systemuser" or "contact"
                    ? AnswerAsync(query, ct)
                    : query.EntityName == "businessunit" && query.Criteria.Conditions is [{ Values: [Guid unit] }] && UnitFault?.Invoke(unit) is { } fault
                    ? Task.FromException<EntityCollection>(fault)
                    : inner.RetrieveMultipleAsync(query, ct));
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken ct) => inner.RetrieveAsync(table, id, columns, ct));
        return entities.Object;
    }

    private Task<EntityCollection> AnswerAsync(QueryExpression query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var column = query.Criteria.Conditions.Single(c => c.Operator == ConditionOperator.In).AttributeName;
        var page = query.PageInfo?.PageNumber ?? 1;
        Reads.Add((query.EntityName, column, page));
        if (Fault?.Invoke(query.EntityName, column, page) is { } fault)
            return Task.FromException<EntityCollection>(fault);
        if (query.ColumnSet.Columns.Append(column).FirstOrDefault(MissingColumns.Contains) is { } missing)
        {
            var text = $"'{query.EntityName}' entity doesn't contain attribute with Name = '{missing}' and NameMapping = 'Logical'.";
            return Task.FromException<EntityCollection>(new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80041103), Message = text }, new FaultReason(text)));
        }

        var found = _rows.Where(row => row.LogicalName == query.EntityName && query.Criteria.Conditions.All(c => Matches(row, c))).ToList();
        var size = Math.Min(RowsPerPage, query.PageInfo?.Count is > 0 and var count ? count : int.MaxValue);
        var rows = found.Skip((page - 1) * size).Take(size).Select(row => Projected(row, query.ColumnSet.Columns)).ToList();
        return Task.FromResult(new EntityCollection(rows)
        {
            MoreRecords = found.Count > (long)page * size,
            PagingCookie = $"page {page}",
        });
    }

    private bool Matches(Entity row, ConditionExpression condition) =>
        ValueOf(row, condition.AttributeName) is { } value && condition.Values.Any(asked => string.Equals(
            value is EntityReference reference ? reference.Id.ToString() : value.ToString(), asked.ToString(), StringComparison.OrdinalIgnoreCase));

    private object? ValueOf(Entity row, string column) =>
        column == row.LogicalName + "id" ? row.Id : IsReadable(row.LogicalName, column) && row.Contains(column) ? row[column] : null;

    private bool IsReadable(string table, string column) => !Secured.Contains((table, column))
        || Base.ReadGrants.Contains((table, column)) || SharedWithTheBff.Contains((table, column));

    private Entity Projected(Entity row, IEnumerable<string> columns)
    {
        var read = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns)
        {
            if (ValueOf(row, column) is { } value)
                read[column] = value;
        }

        return read;
    }

    // ---- The route --------------------------------------------------------------------------------------------------------------------

    /// <summary>A route under the same rate policy that is no answer route; only with the module's policies.</summary>
    public const string OtherRoute = "/other";

    /// <summary>The real route over this world, beside the owner-answers route, in a host of its own, with no rate limit or with the module's own
    /// policies.</summary>
    public async Task<PersonAnswersHost> StartAsync(bool withRatePolicies = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddConfiguration(Base.Configuration);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new Capture(Base.Log));
        builder.Services.AddAuthentication(KeylessProofFakeAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, KeylessProofFakeAuthHandler>(KeylessProofFakeAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        if (withRatePolicies)
            builder.Services.AddRateLimitingModule();
        else
            builder.Services.AddRateLimiter(o => o.AddPolicy("job-submission",
                _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("test")));
        builder.Services.AddSingleton(Entities());
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddTransient<ImportBatchStore>();
        builder.Services.AddScoped<PersonAnswersService>();
        builder.Services.AddScoped<MatchConfirmationService>(_ => new FixedMatches(this));
        builder.Services.AddScoped(_ => Base.Answers());
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapPersonAnswersEndpoints();
        app.MapOwnerAnswersEndpoints();
        if (withRatePolicies)
            app.MapGet(OtherRoute, () => "ok").RequireAuthorization().RequireRateLimiting("job-submission");
        await app.StartAsync();
        return new PersonAnswersHost(app);
    }

    private sealed class Capture(CapturingLog<OwnerAnswersWorld.OwnerAnswersEndpointsLog> log) : ILoggerProvider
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

/// <summary>The route's test host and the calls a test makes of it. The tokens are <see cref="OwnerAnswersHost.Client"/>'s.</summary>
internal sealed class PersonAnswersHost(WebApplication app) : IAsyncDisposable
{
    public OwnerAnswersHost Owner { get; } = new(app);

    /// <summary>One valid entry: a source key.</summary>
    public static object ValidBody => new { entries = new[] { new { id = Guid.NewGuid(), sourceKey = "P-1" } } };

    public Task<HttpResponseMessage> AskAsync(object? body = null, HttpClient? client = null) =>
        (client ?? Owner.Client()).PostAsync(string.Format(PersonAnswersWorld.Path, OwnerAnswersWorld.Batch), JsonContent.Create(body ?? ValidBody));

    public ValueTask DisposeAsync() => Owner.DisposeAsync();
}
