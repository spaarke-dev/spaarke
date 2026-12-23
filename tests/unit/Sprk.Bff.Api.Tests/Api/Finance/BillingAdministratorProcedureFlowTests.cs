using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Finance;

/// <summary>
/// ISS-082 (#4452): one run of the Procedure page's work (create, add a version, upload its file, draft, publish) by a caller who holds exactly
/// what <c>config/billing-admin-role-grants.json</c> ships. The routes, the filters, the Procedure and rule set services and the file store are
/// the real ones over ONE in-memory store; the caller's rights and privileges are answered from the role file, never granted by the test. Every
/// earlier test granted Write on the version, which no role gives, so the refusal a billing administrator met was not seen.
/// </summary>
/// <remarks>Maintain-class (ADR-038): the authorization the page depends on, stated from the shipped role.</remarks>
public sealed class BillingAdministratorProcedureFlowTests
{
    private const string Base = "/api/finance/procedures";

    [Fact(DisplayName = "ISS-082: with only the shipped Billing Administrator and Core User grants, a Procedure can be created, versioned, given its file, drafted and published")]
    public async Task TheShippedRole_CarriesTheWholeFlow()
    {
        await using var host = await Host.StartAsync();

        var created = await host.SendAsync("POST", Base, JsonContent.Create(new { name = "Acme OCG", type = "Guideline" }), HttpStatusCode.Created);
        var procedure = created["id"]!.GetValue<Guid>();
        var added = await host.SendAsync("POST", $"{Base}/{procedure}/versions", JsonContent.Create(new { }), HttpStatusCode.Created);
        var version = added["version"]!["id"]!.GetValue<Guid>();
        var versionUrl = $"{Base}/{procedure}/versions/{version}";

        (await host.RightsAsync(ProcedureEntity.VersionEntitySet, version)).Should().Be(AccessRights.Read, "the shipped roles give no Write on a version");

        var stored = await host.SendAsync("PUT", $"{versionUrl}/file", File(), HttpStatusCode.OK);
        await host.SendAsync("POST", $"{versionUrl}/draft", JsonContent.Create(new { }), HttpStatusCode.Accepted);
        await host.RunTheDraftingJobAsync(version, stored["fileId"]!.GetValue<Guid>());
        await host.SendAsync("POST", $"{versionUrl}/publish", JsonContent.Create(new { effectiveFrom = "2027-03-01" }), HttpStatusCode.OK);

        host.Store.Row(ProcedureEntity.VersionEntity, version).GetAttributeValue<OptionSetValue>(ProcedureEntity.VersionStatusColumn).Value
            .Should().Be(ProcedureEntity.VersionStatusActive);
    }

    [Fact(DisplayName = "ISS-082 must-fire: a caller who reads both and holds Write on neither (the shipped Core User) can neither upload nor draft; nothing is stored or queued")]
    public async Task ReadOnBoth_WriteOnNeither_IsRefused()
    {
        await using var host = await Host.StartAsync();
        var target = host.Store.DraftVersion();
        host.Role.WithoutBillingAdministratorRecordRights = true;
        var versionUrl = $"{Base}/{target.Procedure}/versions/{target.Version}";
        var filesBefore = host.Store.Rows[StoredFileSchema.Entity].Count;

        (await host.RightsAsync(ProcedureEntity.EntitySet, target.Procedure)).Should().Be(AccessRights.Read);
        await host.SendAsync("PUT", $"{versionUrl}/file", File(), HttpStatusCode.Forbidden);
        await host.SendAsync("POST", $"{versionUrl}/draft", JsonContent.Create(new { }), HttpStatusCode.Forbidden);

        host.Store.Rows[StoredFileSchema.Entity].Should().HaveCount(filesBefore);
        host.Queued.Should().BeEmpty();
    }

    [Fact(DisplayName = "ISS-084: with only the shipped grants, a rate card can be imported onto a rate card Procedure's version and published")]
    public async Task TheShippedRole_ImportsAndPublishesARateCard()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();

        (await host.RightsAsync(ProcedureEntity.VersionEntitySet, version)).Should().Be(AccessRights.Read, "the shipped roles give no Write on a version");
        await host.SendGetAsync("/api/finance/ratecards/import-template", HttpStatusCode.OK);
        var imported = await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created);
        var card = imported["rateCardId"]!.GetValue<Guid>();
        await host.SendAsync("POST", $"/api/finance/ratecards/{card}/publish", JsonContent.Create(new { }), HttpStatusCode.OK);

        host.Store.Row("sprk_ratecard", card).GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RateCardImportService.CardPublished);
    }

    [Fact(DisplayName = "ISS-084 must-fire: the same caller without Write on the Procedure can neither import nor publish a rate card; no row is written")]
    public async Task RateCard_WithoutWriteOnTheProcedure_IsRefused()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var imported = await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created);
        var card = imported["rateCardId"]!.GetValue<Guid>();
        host.Role.WithoutBillingAdministratorRecordRights = true;

        var refused = await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Forbidden);
        await host.SendAsync("POST", $"/api/finance/ratecards/{card}/publish", JsonContent.Create(new { }), HttpStatusCode.Forbidden);

        refused["detail"]!.GetValue<string>().Should().Be("You need Write on this version's Procedure.");
        host.Store.Rows["sprk_ratecard"].Should().ContainSingle()
            .Which.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RateCardImportService.CardDraft);
    }

    private static string ImportUrl(Guid version) => $"/api/finance/ratecards/import?procedureVersionId={version}&name=2027%20rates";

    private static MultipartFormDataContent Workbook() => new() { { new ByteArrayContent(RateCardImportServiceTests.ValidWorkbook()), "file", "rates.xlsx" } };

    private static MultipartFormDataContent File() => new() { { new ByteArrayContent("%PDF-1.7 guideline"u8.ToArray()), "file", "ocg.pdf" } };

    /// <summary>The caller's rights and privileges, answered from the shipped role file.</summary>
    internal sealed class ShippedRole : CallerRecordAccessProbe, IAccessDataSource
    {
        private readonly Dictionary<string, AccessRights> _administrator = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AccessRights> _coreUser = new(StringComparer.Ordinal);
        private readonly HashSet<string> _privileges = new(StringComparer.Ordinal);

        public ShippedRole()
            : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
        {
            using var file = JsonDocument.Parse(System.IO.File.ReadAllText(RoleFile()));
            var root = file.RootElement;
            foreach (var table in root.GetProperty("adminTables").EnumerateArray())
            {
                foreach (var verb in root.GetProperty("adminVerbs").EnumerateArray())
                {
                    Add(_administrator, table.GetProperty("logicalName").GetString()!, table.GetProperty("schemaName").GetString()!, verb);
                }
            }

            foreach (var grant in root.GetProperty("procedureGrants").EnumerateArray())
            {
                Add(_administrator, grant.GetProperty("table").GetString()!, grant.GetProperty("table").GetString()!, grant);
            }

            foreach (var grant in root.GetProperty("rateCardGrants").EnumerateArray())
            {
                Add(_administrator, grant.GetProperty("table").GetString()!, grant.GetProperty("schemaName").GetString()!, grant);
            }

            foreach (var grant in root.GetProperty("coreUser").GetProperty("grants").EnumerateArray())
            {
                Add(_coreUser, grant.GetProperty("table").GetString()!, grant.GetProperty("table").GetString()!, grant);
            }
        }

        /// <summary>The caller keeps the table privileges and Core User's record rights only.</summary>
        public bool WithoutBillingAdministratorRecordRights { get; set; }

        private void Add(Dictionary<string, AccessRights> role, string table, string schemaName, JsonElement grant)
        {
            var verb = grant.GetProperty("verb").GetString()!;
            _privileges.Add($"prv{verb}{schemaName}");

            // Every row here is owned by the customer's restricted-content owner team, so a Basic (own rows) grant gives no right on it.
            if (grant.GetProperty("depth").GetString() != "Basic" && Enum.TryParse<AccessRights>(verb, out var right))
            {
                role[table] = role.GetValueOrDefault(table) | right;
            }
        }

        private AccessRights On(string entitySet)
        {
            var table = entitySet switch
            {
                ProcedureEntity.EntitySet => ProcedureEntity.Entity,
                ProcedureEntity.VersionEntitySet => ProcedureEntity.VersionEntity,
                "sprk_rulesets" => "sprk_ruleset",
                _ => throw new InvalidOperationException($"No shipped grant is mapped for {entitySet}."),
            };
            return _coreUser.GetValueOrDefault(table)
                | (WithoutBillingAdministratorRecordRights ? AccessRights.None : _administrator.GetValueOrDefault(table));
        }

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default) =>
            Task.FromResult(callerBearerToken is null ? AccessRights.None : On(entitySet));

        public override async Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default) =>
            callerBearerToken is null ? null : await GetCallerRightsAsync(callerBearerToken, entitySet, recordId, ct);

        public override Task<bool> CallerHoldsPrivilegeAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default) =>
            Task.FromResult(callerBearerToken is not null && _privileges.Contains(privilegeName));

        public override Task<CallerPrivilegeAnswer> CallerPrivilegeAnswerAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default) =>
            Task.FromResult(callerBearerToken is not null && _privileges.Contains(privilegeName) ? CallerPrivilegeAnswer.Held : CallerPrivilegeAnswer.NotHeld);

        public Task<AccessSnapshot> GetUserAccessAsync(string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default) =>
            throw new InvalidOperationException("No document is asked about here.");

        public Task<AccessSnapshot> GetRecordAccessAsync(string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default) =>
            Task.FromResult(new AccessSnapshot { UserId = userId, ResourceId = recordId.ToString(), AccessRights = On(entitySetName) });

        private static string RoleFile()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var path = Path.Combine(dir.FullName, "config", "billing-admin-role-grants.json");
                if (System.IO.File.Exists(path))
                {
                    return path;
                }
            }

            throw new FileNotFoundException("config/billing-admin-role-grants.json was not found above the test output folder.");
        }
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly IdempotencyService _locks = ProcedureEndpointsTests.Host.NewLocks();
        private readonly Mock<JobSubmissionService> _jobs = ProcedureEndpointsTests.Host.NewJobs();
        private WebApplication _app = null!;
        private HttpClient _client = null!;

        public RuleSetServiceTests.Harness Store { get; } = new();
        public ShippedRole Role { get; } = new();
        public List<JobContract> Queued { get; } = [];

        public static async Task<Host> StartAsync()
        {
            var host = new Host();
            host.TheStoreAnswersReadsAndConditionalUpdatesByIdToo();
            host._jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
                .Callback((JobContract job, CancellationToken _) => host.Queued.Add(job))
                .Returns(Task.CompletedTask);
            var entities = host.Store.Entities.Object;
            var rig = new StoredFileRig();
            var ruleSets = host.Store.Service();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = FinanceAuthzTestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = FinanceAuthzTestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, FinanceAuthzTestAuthHandler>(FinanceAuthzTestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            StatedCaller.Register(builder.Services);
            builder.Services.AddOptions<EbillingOptions>().Configure(o =>
            {
                o.Enabled = true;
                o.MaxSubmissionFileSizeMb = 25;
            });
            builder.Services.AddSingleton<IIdempotencyService>(host._locks);
            builder.Services.AddSingleton(ruleSets);
            builder.Services.AddSingleton(host._jobs.Object);
            var files = new StoredFileService(
                entities, rig.Blobs, host.Role, rig.Owners.Object, rig.Provider, NullLogger<StoredFileService>.Instance);
            builder.Services.AddSingleton(files);
            builder.Services.AddSingleton(new RateCardImportService(
                entities, files, host.Store.Ownership.Object, NullLogger<RateCardImportService>.Instance));
            builder.Services.AddSingleton(new ProcedureService(
                entities, ruleSets,
                (SignalClosureService)RuntimeHelpers.GetUninitializedObject(typeof(SignalClosureService)), // retire only
                (AffectedInvoiceCounter)RuntimeHelpers.GetUninitializedObject(typeof(AffectedInvoiceCounter)), // retire only
                host.Store.Ownership.Object, NullLogger<ProcedureService>.Instance));
            builder.Services.AddSingleton<IAccessDataSource>(host.Role);
            builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
            builder.Services.AddScoped<AuthorizationService>();
            builder.Services.AddSingleton<CallerRecordAccessProbe>(host.Role);
            builder.Services.AddSingleton(entities);
            builder.WebHost.UseTestServer();
            host._app = builder.Build();
            host._app.UseRouting();
            host._app.UseAuthentication();
            host._app.UseAuthorization();
            host._app.MapProcedureEndpoints();
            host._app.MapRateCardImportEndpoints();
            await host._app.StartAsync();
            host._client = host._app.GetTestClient();
            return host;
        }

        /// <summary>The two by-id members of the store the file store uses and the shared harness does not have.</summary>
        private void TheStoreAnswersReadsAndConditionalUpdatesByIdToo()
        {
            Store.Entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
                {
                    if (Store.Rows.GetValueOrDefault(table)?.SingleOrDefault(r => r.Id == id) is not { } row)
                    {
                        return Task.FromException<Entity>(StoredFileDataverse.NotFound());
                    }

                    var answer = new Entity(table, id) { RowVersion = Store.RowVersions[id].ToString(System.Globalization.CultureInfo.InvariantCulture) };
                    foreach (var column in columns.Where(row.Contains))
                    {
                        answer[column] = row[column];
                    }

                    return Task.FromResult(answer);
                });
            Store.Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    version.Should().Be(Store.RowVersions[id].ToString(System.Globalization.CultureInfo.InvariantCulture));
                    Store.ConcurrentWrite(table, id, fields);
                    return Task.CompletedTask;
                });
        }

        public Task<AccessRights> RightsAsync(string entitySet, Guid id) => Role.GetCallerRightsAsync("caller-token", entitySet, id);

        /// <summary>A rate card Procedure of the seeded firm and its Draft version, both through the routes.</summary>
        public async Task<Guid> RateCardVersionAsync()
        {
            Store.Seed(new Entity("transactioncurrency", Guid.NewGuid()) { ["isocurrencycode"] = "USD" });
            var created = await SendAsync("POST", Base,
                JsonContent.Create(new { name = "Acme rates", type = "RateCard", firmId = Store.Rows["sprk_organization"].Single().Id }), HttpStatusCode.Created);
            var added = await SendAsync("POST", $"{Base}/{created["id"]!.GetValue<Guid>()}/versions", JsonContent.Create(new { }), HttpStatusCode.Created);
            return added["version"]!["id"]!.GetValue<Guid>();
        }

        public async Task SendGetAsync(string url, HttpStatusCode expected) =>
            (await _client.SendAsync(RateCardImportEndpointsTests.Req("GET", url))).StatusCode.Should().Be(expected);

        public async Task<JsonObject> SendAsync(string method, string url, HttpContent content, HttpStatusCode expected)
        {
            var response = await _client.SendAsync(RateCardImportEndpointsTests.Req(method, url, content: content));
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(expected, $"{method} {url} answered {body}");
            return JsonNode.Parse(body)!.AsObject();
        }

        /// <summary>What the queued drafting job does with the file, a reviewer's Accept, and the job's release of its pending key.</summary>
        public async Task RunTheDraftingJobAsync(Guid version, Guid file)
        {
            var job = Queued.Should().ContainSingle().Subject;
            var (headline, template) = BillingRuleDraftTranslator.Wording(RuleType.TimeIncrement);
            var rule = new DraftedRule(
                nameof(RuleType.TimeIncrement), """{"type":"TimeIncrement","incrementHours":0.1}""", template, headline, "Flag",
                "Time must be billed in tenth-hour increments.", "Section 4");
            var added = await Store.Service().AddDraftsAsync(version, file, [rule], [], Guid.NewGuid(), CancellationToken.None);
            added.Kind.Should().Be(RuleSetOutcomeKind.Done, added.Detail);
            foreach (var draft in Store.Rows["sprk_policyversion"].Select(r => r.Id).ToList())
            {
                Store.ConcurrentWrite("sprk_policyversion", draft, new Dictionary<string, object>
                {
                    ["sprk_proposalstatus"] = new OptionSetValue((int)ProposalState.Accepted),
                });
            }

            await _locks.ReleaseProcessingLockAsync(
                BillingRuleDraftJobHandler.PendingKeyFor(version), BillingRuleDraftJobHandler.PendingOwnerFor(job.JobId), CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
