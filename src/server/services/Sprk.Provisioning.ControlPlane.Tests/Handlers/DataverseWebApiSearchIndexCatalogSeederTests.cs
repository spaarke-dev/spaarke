// -----------------------------------------------------------------------------
// DataverseWebApiSearchIndexCatalogSeederTests.cs
//
// #3515: H12b scope "search-index-catalog" (DataverseWebApiSearchIndexCatalogSeeder). The five Semantic Search picker rows (files:
// Document, the default; records: Matter, Project, Invoice; discovery: Document, ISS-071), keyed by (index name, target entity type), owned on the create by the
// Customer Configuration Owners team (FR-39) and read back. Covered: a fresh stamp; a re-run (no writes); drift reported, never
// written; every matched row of a seeded key with another owner re-owned by an owner-only conditional PATCH and read back, before any
// create (a refused or unverified re-own fails and deletes nothing; an administrator's row of another key is never touched); another
// default keeps the files row non-default; every precondition fails closed
// with no request; a create that does not read back as written (another owner, another column value, a read-back GET that fails or
// throws) deletes the run's rows (and names them when the delete fails); a resume after a partial create creates only the missing
// keys.
//
// ADR-038: a real HttpClient over a hand-rolled stateful fake Dataverse (no Mock<HttpMessageHandler>), which applies the POSTs,
// PATCHes and DELETEs it receives so the seeder's read-back sees what it wrote.
// -----------------------------------------------------------------------------

using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AiSearchIndex;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed partial class DataverseWebApiSearchIndexCatalogSeederTests
{
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";
    private const string SearchEndpoint = "https://srch-acme-prod.search.windows.net";
    private const string FilesIndex = DataverseWebApiSearchIndexCatalogSeeder.FilesIndexName;
    private const string RecordsIndex = DataverseWebApiSearchIndexCatalogSeeder.RecordsIndexName;
    private const int Document = 100000004;
    private const int Matter = 100000001;
    private const int Project = 100000002;
    private const int Invoice = 100000003;
    private const int All = 100000000;

    private static readonly Guid TeamId = Guid.Parse("c0c0c0c0-1111-4111-8111-000000000039");
    private static readonly Guid OtherOwnerId = Guid.Parse("0a0a0a0a-2222-4222-8222-000000000001");

    /// <summary>What H2b records in InterStepState.AiSearchIndexNames: the canonical catalog, in order.</summary>
    private static readonly IReadOnlyList<string> H2bIndexNames = new CanonicalIndexCatalog().CanonicalIndexNames.ToList();

    [Fact]
    public async Task SeedAsync_FreshStamp_CreatesTheFivePickerRows_OwnedOnTheCreate_FilesTheDefault()
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        var posts = fake.Posts.Select(p => JsonNode.Parse(p.Body!)!.AsObject()).ToList();
        posts.Select(p => (p["sprk_searchindexname"]!.GetValue<string>(), p["sprk_displayname"]!.GetValue<string>(),
                p["sprk_targetentitytype"]!.GetValue<int>(), p["sprk_displayorder"]!.GetValue<int>(), p["sprk_isdefault"]!.GetValue<bool>()))
            .Should().Equal(
                (FilesIndex, "Files", Document, 10, true),
                (RecordsIndex, "Matters", Matter, 20, false),
                (RecordsIndex, "Projects", Project, 30, false),
                (RecordsIndex, "Invoices", Invoice, 40, false),
                // ISS-071: dev's discovery-tier document row (same files schema, 1024-token chunks). The retired knowledge-index-v2 is not seeded.
                ("spaarke-discovery-index", "Discovery", Document, 50, false));
        posts.Should().NotContain(p => p["sprk_searchindexname"]!.GetValue<string>() == "spaarke-knowledge-index-v2", "a retired index H2b never builds");
        posts.Should().OnlyContain(p => p["ownerid@odata.bind"]!.GetValue<string>() == $"/teams({TeamId:D})", "FR-39: the owner is set on the create");
        posts.Should().OnlyContain(p => p["sprk_endpoint"]!.GetValue<string>() == SearchEndpoint);
        posts.Should().NotContain(p => p["sprk_targetentitytype"]!.GetValue<int>() == All, "an All row searches documents on a records index");

        fake.Rows.Should().HaveCount(5).And.OnlyContain(r => r["_ownerid_value"]!.GetValue<string>() == TeamId.ToString("D"));
        fake.Requests[0].Method.Should().Be(HttpMethod.Get, "the table is read and judged before any write");
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get || r.Method == HttpMethod.Post, "no PATCH, no Assign, no DELETE");
        fake.Requests.Should().NotContain(r => r.Uri.AbsolutePath.Contains("businessunit"), "no business unit gets sprk_ai_search_index");
        result.Diagnostic.Should().Contain("5 created").And.Contain(TeamId.ToString("D")).And.Contain("Default: spaarke-files-index");
    }

    [Fact]
    public async Task SeedAsync_AllPresent_WritesNothing_AndReportsEveryRowUnchanged()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Requests.Should().ContainSingle().Which.Method.Should().Be(HttpMethod.Get, "one read of the table, no write");
        fake.Rows.Should().HaveCount(5);
        result.Diagnostic.Should().Contain("0 created").And.Contain("5 unchanged").And.NotContain("DRIFTED").And.NotContain("re-owned");
    }

    [Fact]
    public async Task SeedAsync_ExistingRowsDrifted_AreReported_NeverWritten_MissingKeyStillCreated()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        var matters = fake.Row(RecordsIndex, Matter);
        matters["sprk_displayname"] = "Matters and Projects";          // an administrator renamed it
        var projects = fake.Row(RecordsIndex, Project);
        projects["statecode"] = 1;                                     // deactivated another
        var invoicesCopy = (JsonObject)fake.Row(RecordsIndex, Invoice).DeepClone();
        invoicesCopy["sprk_aisearchindexid"] = Guid.NewGuid().ToString("D");
        fake.Rows.Add(invoicesCopy);                                   // added a second row for one key
        fake.Rows.Remove(fake.Row(FilesIndex, Document));              // and deleted the files row
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Posts.Should().ContainSingle().Which.Body.Should().Contain(FilesIndex);
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get || r.Method == HttpMethod.Post, "no PATCH: drift is never overwritten");
        matters["sprk_displayname"]!.GetValue<string>().Should().Be("Matters and Projects");
        projects["statecode"]!.GetValue<int>().Should().Be(1);
        result.Diagnostic.Should().Contain("3 key(s) DRIFTED")
            .And.Contain("sprk_displayname live='Matters and Projects' seed='Matters'")
            .And.Contain("statecode live='1'")
            .And.Contain("2 rows have this key")
            .And.Contain("1 created").And.Contain("1 unchanged");
    }

    [Fact]
    public async Task SeedAsync_ForeignOwnersOnMatchedRows_EveryOneIsReowned_OwnerOnly_ReadBack()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        var matters = fake.Row(RecordsIndex, Matter);
        matters["_ownerid_value"] = OtherOwnerId.ToString("D");
        // A second files row owned by someone else, after the team's: only a check of every matched row finds it.
        var filesCopy = (JsonObject)fake.Row(FilesIndex, Document).DeepClone();
        var filesCopyId = Guid.NewGuid().ToString("D");
        filesCopy["sprk_aisearchindexid"] = filesCopyId;
        filesCopy["_ownerid_value"] = OtherOwnerId.ToString("D");
        fake.Rows.Add(filesCopy);
        fake.Requests.Clear();

        // An administrator's own row of another key, owned by someone else, is never touched.
        var adminRow = (JsonObject)fake.Row(RecordsIndex, Matter).DeepClone();
        var adminRowId = Guid.NewGuid().ToString("D");
        adminRow["sprk_aisearchindexid"] = adminRowId;
        adminRow["sprk_targetentitytype"] = All;
        adminRow["_ownerid_value"] = OtherOwnerId.ToString("D");
        fake.Rows.Add(adminRow);
        var before = fake.Rows.Select(r => r.ToJsonString()).ToList();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Patches.Select(p => p.Uri.AbsolutePath).Should().BeEquivalentTo(
            new[] { $"/api/data/v9.2/sprk_aisearchindexes({matters["sprk_aisearchindexid"]!.GetValue<string>()})", $"/api/data/v9.2/sprk_aisearchindexes({filesCopyId})" },
            "only the foreign-owned rows of seeded keys are re-owned");
        fake.Patches.Should().OnlyContain(p => p.Body == $"{{\"ownerid@odata.bind\":\"/teams({TeamId:D})\"}}", "the re-own body is the owner bind alone");
        fake.PatchIfMatch.Should().OnlyContain(h => h == "*", "a conditional PATCH never creates a row deleted since the read");
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Post || r.Method == HttpMethod.Delete);
        matters["_ownerid_value"]!.GetValue<string>().Should().Be(TeamId.ToString("D"));
        filesCopy["_ownerid_value"]!.GetValue<string>().Should().Be(TeamId.ToString("D"));
        adminRow["_ownerid_value"]!.GetValue<string>().Should().Be(OtherOwnerId.ToString("D"), "a row of another key is the administrator's");
        // Apart from the two owners, every row is unchanged.
        fake.Rows.Select(r => r.ToJsonString()).Should().Equal(before.Select((json, i) =>
        {
            var node = JsonNode.Parse(json)!.AsObject();
            var id = node["sprk_aisearchindexid"]!.GetValue<string>();
            if (id == matters["sprk_aisearchindexid"]!.GetValue<string>() || id == filesCopyId)
            {
                node["_ownerid_value"] = TeamId.ToString("D");
            }

            return node.ToJsonString();
        }));
        result.Diagnostic.Should().Contain("2 existing row(s) owned by someone other than the Customer Configuration Owners team were re-owned")
            .And.Contain(matters["sprk_aisearchindexid"]!.GetValue<string>()).And.Contain(filesCopyId)
            .And.Contain(OtherOwnerId.ToString("D"));
    }

    [Fact]
    public async Task SeedAsync_ReownPatchIsRefused_FailsBeforeAnyCreate_DeletesNothing_AndAResumeReownsIt()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        var matters = fake.Row(RecordsIndex, Matter);
        matters["_ownerid_value"] = OtherOwnerId.ToString("D");
        fake.Rows.Remove(fake.Row(RecordsIndex, Invoice));            // a missing key too: the re-own runs before any create
        fake.FailPatch = HttpStatusCode.Forbidden;
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("re-owning the existing").And.Contain(matters["sprk_aisearchindexid"]!.GetValue<string>())
            .And.Contain("403").And.Contain("No other column of the row was written");
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Post || r.Method == HttpMethod.Delete);
        matters["_ownerid_value"]!.GetValue<string>().Should().Be(OtherOwnerId.ToString("D"));

        fake.FailPatch = null;
        var resumed = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        resumed.Status.Should().Be(AppConfigSeederStatus.Ok, resumed.Diagnostic);
        matters["_ownerid_value"]!.GetValue<string>().Should().Be(TeamId.ToString("D"));
        fake.Posts.Should().ContainSingle("the missing key is created on the resume");
    }

    [Fact]
    public async Task SeedAsync_ReownPatchThrowsOrItsReadBackFails_FailsNamingTheReown_AndClaimsItUnverified()
    {
        foreach (var patchThrows in new[] { true, false })
        {
            var fake = new FakeDataverse();
            await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
            var matters = fake.Row(RecordsIndex, Matter);
            matters["_ownerid_value"] = OtherOwnerId.ToString("D");
            fake.PatchThrows = patchThrows;
            fake.FailReadBackFrom = patchThrows ? null : 1;   // the re-own's read-back is the run's first GET by id
            fake.Requests.Clear();

            var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

            result.Status.Should().Be(AppConfigSeederStatus.Failed);
            result.Diagnostic.Should().Contain("re-owning the existing").And.Contain(matters["sprk_aisearchindexid"]!.GetValue<string>())
                .And.Contain(patchThrows ? "PATCH infrastructure error" : "owner read-back failed")
                .And.Contain("a resume reads the row again and re-owns it if needed");
            fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Post || r.Method == HttpMethod.Delete);
        }
    }

    [Fact]
    public async Task SeedAsync_ReownedRowReadsBackWithAnotherOwner_Fails()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        fake.Row(FilesIndex, Document)["_ownerid_value"] = OtherOwnerId.ToString("D");
        fake.PatchIgnoresOwner = true;

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("re-owning the existing").And.Contain("reads back owned by").And.Contain(OtherOwnerId.ToString("D"));
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task SeedAsync_AnotherActiveRowIsTheDefault_CreatesTheFilesRowNotDefault_AndLeavesThatRowAlone()
    {
        var fake = new FakeDataverse();
        var adminId = Guid.NewGuid().ToString("D");
        var adminDefault = AdminRow(adminId, "spaarke-rag-references", All, isDefault: true, statecode: 0);
        fake.Rows.Add(adminDefault);

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Posts.Should().HaveCount(5);
        fake.Posts.Select(p => JsonNode.Parse(p.Body!)!["sprk_isdefault"]!.GetValue<bool>()).Should().OnlyContain(d => !d, "never two defaults");
        fake.Requests.Should().NotContain(r => r.Uri.AbsolutePath.Contains(adminId), "the administrator's row is never written");
        adminDefault["sprk_isdefault"]!.GetValue<bool>().Should().BeTrue();
        result.Diagnostic.Should().Contain("Another active row is already the default").And.Contain(adminId).And.Contain("sprk_isdefault=false");
    }

    [Fact]
    public async Task SeedAsync_AnInactiveRowIsTheDefault_FilesRowIsStillTheDefault()
    {
        var fake = new FakeDataverse();
        fake.Rows.Add(AdminRow(Guid.NewGuid().ToString("D"), "spaarke-rag-references", All, isDefault: true, statecode: 1));

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        JsonNode.Parse(fake.Posts[0].Body!)!["sprk_isdefault"]!.GetValue<bool>().Should().BeTrue("an inactive row is no default");
    }

    [Theory]
    [InlineData("team:null")]
    [InlineData("team:")]
    [InlineData("team:not-a-guid")]
    [InlineData("team:00000000-0000-0000-0000-000000000000")]
    [InlineData("endpoint:null")]
    [InlineData("endpoint:")]
    [InlineData("endpoint:srch-acme.search.windows.net")]
    [InlineData("endpoint:http://srch-acme.search.windows.net")]
    [InlineData("endpoint:too-long")]
    [InlineData("names:null")]
    [InlineData("names:empty")]
    [InlineData("names:no-files")]
    [InlineData("names:no-records")]
    [InlineData("names:no-discovery")]
    [InlineData("catalog:records-retired")]
    [InlineData("catalog:files-not-canonical")]
    public async Task SeedAsync_PreconditionNotMet_FailsClosed_NoTokenNoRequest(string precondition)
    {
        var (kind, value) = (precondition.Split(':')[0], precondition.Split(':', 2)[1]);
        string? teamId = kind == "team" ? (value == "null" ? null : value) : TeamId.ToString("D");
        string? endpoint = kind != "endpoint" ? SearchEndpoint
            : value == "null" ? null
            : value == "too-long" ? "https://" + new string('a', 120) + ".search.windows.net"
            : value;
        IReadOnlyList<string>? names = kind != "names" ? H2bIndexNames : value switch
        {
            "null" => null,
            "empty" => [],
            "no-files" => H2bIndexNames.Where(n => n != FilesIndex).ToList(),
            "no-records" => H2bIndexNames.Where(n => n != RecordsIndex).ToList(),
            "no-discovery" => H2bIndexNames.Where(n => n != "spaarke-discovery-index").ToList(),
            _ => throw new ArgumentOutOfRangeException(nameof(precondition)),
        };
        ICanonicalIndexCatalog catalog = kind != "catalog" ? new CanonicalIndexCatalog() : value switch
        {
            "records-retired" => new FakeCatalog(H2bIndexNames, retired: [RecordsIndex]),
            "files-not-canonical" => new FakeCatalog(H2bIndexNames.Where(n => n != FilesIndex).ToList(), retired: []),
            _ => throw new ArgumentOutOfRangeException(nameof(precondition)),
        };
        var fake = new FakeDataverse();
        var credential = new FakeCredential();

        var result = await BuildSeeder(fake, credential, catalog)
            .SeedAsync(new AppConfigSeedInput("acme", TenantId, EnvUrl,
                CustomerConfigurationOwnerTeamId: teamId, AiSearchEndpoint: endpoint, AiSearchIndexNames: names), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
        credential.Calls.Should().Be(0);
    }

    [Fact]
    public async Task SeedAsync_EndpointWithPath_IsStoredAsSchemeAndHost()
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(Input(endpoint: SearchEndpoint + "/indexes/"), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Rows.Should().OnlyContain(r => r["sprk_endpoint"]!.GetValue<string>() == SearchEndpoint);
    }

    [Fact]
    public async Task SeedAsync_CreatedRowReadsBackWithAnotherOwner_DeletesTheRowsThisRunCreated_AndAResumeCreatesThemOwnedByTheTeam()
    {
        // The first create reads back owned by the team, the second by someone else (Dataverse ignored the bind).
        var fake = new FakeDataverse { OtherOwnerFromCreate = 2 };

        var first = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        first.Status.Should().Be(AppConfigSeederStatus.Failed);
        first.Diagnostic.Should().Contain("not the Customer Configuration Owners team")
            .And.Contain("2 row(s) this run created were deleted").And.Contain("a resume re-creates them");
        fake.Rows.Should().BeEmpty("a mis-owned row left behind would pass a resume as an existing row");
        var deletes = fake.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Uri.AbsolutePath).ToList();
        deletes.Should().HaveCount(2);
        deletes[0].Should().Contain(fake.CreatedIds[1].ToString("D"), "newest first");
        deletes[1].Should().Contain(fake.CreatedIds[0].ToString("D"));
        fake.Posts.Should().HaveCount(2, "the scope stops at the first mis-owned row");

        fake.OtherOwnerFromCreate = null;
        fake.Requests.Clear();

        var resumed = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        resumed.Status.Should().Be(AppConfigSeederStatus.Ok, resumed.Diagnostic);
        fake.Rows.Should().HaveCount(5).And.OnlyContain(r => r["_ownerid_value"]!.GetValue<string>() == TeamId.ToString("D"));
    }

    [Fact]
    public async Task SeedAsync_CreatedRowReadsBackWithAnotherOwner_AndTheDeleteFails_FailsNamingTheRowsLeftForAnOperator()
    {
        var fake = new FakeDataverse { OtherOwnerFromCreate = 1, FailDelete = HttpStatusCode.Forbidden };

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        var leftId = fake.Rows.Should().ContainSingle().Which["sprk_aisearchindexid"]!.GetValue<string>();
        result.Diagnostic.Should().Contain("could not be removed").And.Contain($"sprk_aisearchindexes {leftId}")
            .And.Contain("an operator must delete them or re-own them").And.NotContain("a resume is safe");
    }

    [Fact]
    public async Task SeedAsync_ResumeAfterAPartialCreate_CreatesOnlyTheMissingKeys()
    {
        var fake = new FakeDataverse { FailPostFrom = 3, FailPostStatus = HttpStatusCode.ServiceUnavailable };

        var first = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        first.Status.Should().Be(AppConfigSeederStatus.Failed);
        first.Diagnostic.Should().Contain("503").And.Contain("a resume creates only the missing keys");
        fake.Rows.Should().HaveCount(2, "the two rows created before the refusal are the team's and stay");

        fake.FailPostFrom = null;
        fake.Requests.Clear();

        var resumed = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        resumed.Status.Should().Be(AppConfigSeederStatus.Ok, resumed.Diagnostic);
        fake.Posts.Select(p => JsonNode.Parse(p.Body!)!["sprk_displayname"]!.GetValue<string>()).Should().Equal("Projects", "Invoices", "Discovery");
        fake.Rows.Should().HaveCount(5);
        resumed.Diagnostic.Should().Contain("3 created").And.Contain("2 unchanged");
    }

    [Fact]
    public async Task SeedAsync_CreatedRowReadsBackWithAnotherColumnValue_DeletesTheRow_AndFails()
    {
        var fake = new FakeDataverse { DisplayNameOnCreate = "Something else" };

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("reads back differently").And.Contain("sprk_displayname live='Something else' seed='Files'")
            .And.Contain("1 row(s) this run created were deleted").And.NotContain("safe");
        fake.Posts.Should().HaveCount(1);
        fake.Rows.Should().BeEmpty("an unverified row left behind would pass a resume as an existing row");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeedAsync_ReadBackFailsOrThrows_DeletesTheRowsThisRunCreated_AndClaimsNoSafeResume(bool throws)
    {
        // The first read-back succeeds; the second answers 503 (or throws), so the second row is unverified.
        var fake = new FakeDataverse { FailReadBackFrom = 2, ReadBackThrows = throws };

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain(throws ? "HttpRequestException" : "503")
            .And.Contain("2 row(s) this run created were deleted").And.Contain("a resume re-creates them")
            .And.Contain(fake.CreatedIds[0].ToString("D")).And.Contain(fake.CreatedIds[1].ToString("D"))
            .And.NotContain("safe");
        fake.Rows.Should().BeEmpty("an unverified row left behind would pass a resume as an existing row");
        var deletes = fake.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Uri.AbsolutePath).ToList();
        deletes.Should().HaveCount(2);
        deletes[0].Should().Contain(fake.CreatedIds[1].ToString("D"), "newest first");
        fake.Posts.Should().HaveCount(2, "the scope stops at the first unverified row");
    }

    [Fact]
    public async Task SeedAsync_ReadBackFails_AndTheDeleteFails_FailsNamingTheRowsLeftForAnOperator()
    {
        var fake = new FakeDataverse { FailReadBackFrom = 1, FailDelete = HttpStatusCode.Forbidden };

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        var leftId = fake.Rows.Should().ContainSingle().Which["sprk_aisearchindexid"]!.GetValue<string>();
        result.Diagnostic.Should().Contain("503").And.Contain("could not be removed").And.Contain($"sprk_aisearchindexes {leftId}")
            .And.Contain("an operator must delete them or re-own them").And.NotContain("safe");
    }

    [Fact]
    public async Task SeedAsync_NextPageLinkOutsideTheEnvironment_FailsBeforeAnyWrite()
    {
        var fake = new FakeDataverse { NextLink = "https://elsewhere.example.com/api/data/v9.2/sprk_aisearchindexes?$skiptoken=1" };

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("outside the environment");
        fake.Requests.Should().ContainSingle("the bearer token is never sent to the other host");
    }

    [Fact]
    public void Seeder_IsRegisteredInH12b_RightAfterTheFieldMappingSeeder()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddH12bAppConfigSeedHandler(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var order = scope.ServiceProvider.GetServices<IAppConfigSeeder>().Select(s => s.ScopeName).ToList();

        order.Should().ContainSingle(s => s == AppConfigSeedScopes.SearchIndexCatalog);
        AppConfigSeedScopes.SearchIndexCatalog.Should().Be("search-index-catalog");
        order.IndexOf(AppConfigSeedScopes.SearchIndexCatalog).Should().Be(order.IndexOf(AppConfigSeedScopes.FieldMapping) + 1);
        order.Should().HaveCount(14, "#2960 added the external-record-invoices, -events and external-invoice-files scopes; rules-engine task 304 added docketing-settings");
    }

    // ======================= helpers =======================

    private static AppConfigSeedInput Input(string? endpoint = null)
        => new("acme", TenantId, EnvUrl,
            CustomerConfigurationOwnerTeamId: TeamId.ToString("D"),
            AiSearchEndpoint: endpoint ?? SearchEndpoint,
            AiSearchIndexNames: H2bIndexNames);

    private static DataverseWebApiSearchIndexCatalogSeeder BuildSeeder(
        FakeDataverse fake, FakeCredential? credential = null, ICanonicalIndexCatalog? catalog = null)
    {
        var used = credential ?? new FakeCredential();
        return new DataverseWebApiSearchIndexCatalogSeeder(
            new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), catalog ?? new CanonicalIndexCatalog(),
            NullLogger<DataverseWebApiSearchIndexCatalogSeeder>.Instance, _ => used);
    }

    private static JsonObject AdminRow(string id, string indexName, int targetType, bool isDefault, int statecode) => new()
    {
        ["sprk_aisearchindexid"] = id,
        ["sprk_searchindexname"] = indexName,
        ["sprk_displayname"] = "Knowledge",
        ["sprk_endpoint"] = SearchEndpoint,
        ["sprk_targetentitytype"] = targetType,
        ["sprk_displayorder"] = 5,
        ["sprk_isdefault"] = isDefault,
        ["statecode"] = statecode,
        ["_ownerid_value"] = OtherOwnerId.ToString("D"),
    };

    private sealed class FakeCatalog(IReadOnlyList<string> canonical, IReadOnlyList<string> retired) : ICanonicalIndexCatalog
    {
        public ImmutableArray<string> CanonicalIndexNames { get; } = [.. canonical];

        public ImmutableHashSet<string> RetiredIndexNames { get; } = retired.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);

        public bool IsRetired(string indexName) => RetiredIndexNames.Contains(indexName);
    }

    private sealed class FakeCredential : TokenCredential
    {
        public int Calls { get; private set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Calls++;
            return new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// A small stateful <c>sprk_aisearchindexes</c> table: answers the whole-table read and the read-back by id, stores each POST
    /// (owner from the <c>ownerid@odata.bind</c>, as Dataverse does, unless <see cref="OtherOwnerFromCreate"/> forces another) and
    /// applies each DELETE.
    /// </summary>
    private sealed partial class FakeDataverse : HttpMessageHandler
    {
        public List<JsonObject> Rows { get; } = new();

        public List<Guid> CreatedIds { get; } = new();

        /// <summary>From this create on (1-based), the created row is owned by <see cref="OtherOwnerId"/>.</summary>
        public int? OtherOwnerFromCreate { get; set; }

        /// <summary>From this create on (1-based), the POST is refused with <see cref="FailPostStatus"/>.</summary>
        public int? FailPostFrom { get; set; }

        public HttpStatusCode FailPostStatus { get; set; } = HttpStatusCode.Forbidden;

        public HttpStatusCode? FailDelete { get; set; }

        public string? DisplayNameOnCreate { get; set; }

        public string? NextLink { get; set; }

        /// <summary>From this read-back by id on (1-based), the GET answers 503 (or throws, see <see cref="ReadBackThrows"/>).</summary>
        public int? FailReadBackFrom { get; set; }

        public bool ReadBackThrows { get; set; }

        private int _readBacks;

        public List<(HttpMethod Method, Uri Uri, string? Body)> Requests { get; } = new();

        public List<(HttpMethod Method, Uri Uri, string? Body)> Posts => Requests.Where(r => r.Method == HttpMethod.Post).ToList();

        public List<(HttpMethod Method, Uri Uri, string? Body)> Patches => Requests.Where(r => r.Method == HttpMethod.Patch).ToList();

        /// <summary>The If-Match header of each PATCH, in order (null when absent).</summary>
        public List<string?> PatchIfMatch { get; } = new();

        /// <summary>When set, every PATCH is answered with this status and changes nothing.</summary>
        public HttpStatusCode? FailPatch { get; set; }

        /// <summary>When true, a PATCH answers 204 but the owner stays as it was.</summary>
        public bool PatchIgnoresOwner { get; set; }

        /// <summary>When true, every PATCH throws (a transport failure).</summary>
        public bool PatchThrows { get; set; }

        public JsonObject Row(string name, int targetType) => Rows.First(r =>
            r["sprk_searchindexname"]!.GetValue<string>() == name && r["sprk_targetentitytype"]!.GetValue<int>() == targetType);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add((request.Method, request.RequestUri!, body));
            request.Headers.Authorization!.Parameter.Should().Be("fake-token");
            var path = request.RequestUri!.AbsolutePath;

            if (request.Method == HttpMethod.Delete)
            {
                if (FailDelete is { } failDelete)
                {
                    return Json(failDelete, "{\"error\":{\"message\":\"delete refused\"}}");
                }

                var id = GuidInParentheses().Match(path).Groups[1].Value;
                return Rows.RemoveAll(r => r["sprk_aisearchindexid"]!.GetValue<string>() == id) > 0
                    ? new HttpResponseMessage(HttpStatusCode.NoContent)
                    : Json(HttpStatusCode.NotFound, "{\"error\":{\"message\":\"not found\"}}");
            }

            if (request.Method == HttpMethod.Patch)
            {
                var ifMatch = request.Headers.TryGetValues("If-Match", out var values) ? string.Join(",", values) : null;
                PatchIfMatch.Add(ifMatch);
                if (PatchThrows)
                {
                    throw new HttpRequestException("connection reset");
                }

                if (FailPatch is { } failPatch)
                {
                    return Json(failPatch, "{\"error\":{\"message\":\"patch refused\"}}");
                }

                var id = GuidInParentheses().Match(path).Groups[1].Value;
                var target = Rows.FirstOrDefault(r => r["sprk_aisearchindexid"]!.GetValue<string>() == id);
                if (target is null)
                {
                    // Without If-Match a PATCH of a missing id is an upsert that creates it; the seeder must never send one.
                    return ifMatch == "*"
                        ? Json(HttpStatusCode.PreconditionFailed, "{\"error\":{\"message\":\"no row\"}}")
                        : throw new InvalidOperationException($"a PATCH without If-Match: * would create {path}");
                }

                foreach (var property in JsonNode.Parse(body!)!.AsObject())
                {
                    if (property.Key == "ownerid@odata.bind")
                    {
                        if (!PatchIgnoresOwner)
                        {
                            target["_ownerid_value"] = GuidInParentheses().Match(property.Value!.GetValue<string>()).Groups[1].Value;
                        }
                    }
                    else
                    {
                        target[property.Key] = property.Value?.DeepClone();
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (!path.EndsWith("/sprk_aisearchindexes", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"unexpected {request.Method} {request.RequestUri}");
            }

            if (request.Method == HttpMethod.Get)
            {
                var idFilter = IdFilter().Match(Uri.UnescapeDataString(request.RequestUri.Query));
                if (idFilter.Success && FailReadBackFrom is { } failReadBackFrom && ++_readBacks >= failReadBackFrom)
                {
                    return ReadBackThrows
                        ? throw new HttpRequestException("connection reset")
                        : Json(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"unavailable\"}}");
                }

                var rows = Rows.Where(r => !idFilter.Success || r["sprk_aisearchindexid"]!.GetValue<string>() == idFilter.Groups[1].Value)
                    .Select(r => (JsonNode)r.DeepClone()).ToArray();
                var page = new JsonObject { ["value"] = new JsonArray(rows) };
                if (!idFilter.Success && NextLink is not null)
                {
                    page["@odata.nextLink"] = NextLink;
                }

                return Json(HttpStatusCode.OK, page.ToJsonString());
            }

            if (request.Method != HttpMethod.Post)
            {
                throw new InvalidOperationException($"unexpected {request.Method} {request.RequestUri}");
            }

            var createNumber = Posts.Count;
            if (FailPostFrom is { } failFrom && createNumber >= failFrom)
            {
                return Json(FailPostStatus, "{\"error\":{\"message\":\"refused\"}}");
            }

            var source = JsonNode.Parse(body!)!.AsObject();
            var newId = Guid.NewGuid();
            CreatedIds.Add(newId);
            var row = new JsonObject { ["sprk_aisearchindexid"] = newId.ToString("D"), ["statecode"] = 0 };
            foreach (var property in source.Where(p => !p.Key.EndsWith("@odata.bind", StringComparison.Ordinal)))
            {
                row[property.Key] = property.Value?.DeepClone();
            }

            if (DisplayNameOnCreate is not null)
            {
                row["sprk_displayname"] = DisplayNameOnCreate;
            }

            var owner = GuidInParentheses().Match(source["ownerid@odata.bind"]!.GetValue<string>()).Groups[1].Value;
            row["_ownerid_value"] = OtherOwnerFromCreate is { } from && createNumber >= from ? OtherOwnerId.ToString("D") : owner;
            Rows.Add(row);
            return Json(HttpStatusCode.Created, row.ToJsonString());
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json)
            => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        [GeneratedRegex(@"sprk_aisearchindexid eq ([0-9a-fA-F-]{36})")]
        private static partial Regex IdFilter();

        [GeneratedRegex(@"\(([0-9a-fA-F-]{36})\)")]
        private static partial Regex GuidInParentheses();
    }
}
