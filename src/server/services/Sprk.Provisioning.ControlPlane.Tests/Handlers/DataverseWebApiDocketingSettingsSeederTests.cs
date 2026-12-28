// -----------------------------------------------------------------------------
// DataverseWebApiDocketingSettingsSeederTests.cs
//
// spaarke-rules-engine-r1 task 304 (FR-15): H12b scope "docketing-settings" (DataverseWebApiDocketingSettingsSeeder). The DK-SETTINGS policy
// (sprk_domain Docketing) and its version 1 (rule type DocketingSettings), whose body is content/docketing/settings/default-settings.json.
// Covered: a fresh stamp (policy, version, pointer, in that order; owner, domain, rule type, body; the six domain-conditional columns
// and every other column the contract says "never set" are not sent); a re-run and a second seeder instance (no write, one policy and
// one version: no duplicate rows); a tenant that already has a version (an administrator's newer version, a retired policy) is never
// touched; an interrupted seed is completed, not duplicated; another domain's row, two matching rows and a row that is not ours fail
// closed with no write; the preconditions (default settings lint, owner team, live options) fail with no write; a read-back that does
// not match fails; the embedded file is the repository file; the two ids are the version-5 UUIDs of the rules engine's namespace; the
// scope is the LAST of the eleven in H12b, so no existing scope's order or result moves; other domains' rows are never read as ours.
//
// ADR-038: a real HttpClient over a hand-rolled stateful fake Dataverse (no Mock<HttpMessageHandler>), which applies the POSTs and
// PATCHes it receives so the seeder's read-back sees what it wrote.
// -----------------------------------------------------------------------------

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed partial class DataverseWebApiDocketingSettingsSeederTests
{
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";
    private const string Code = "DK-SETTINGS";
    private const int DomainBilling = 100000000;
    private const int DomainOntology = 100000001;
    private const int DomainDocketing = 100000002;
    private const int RuleTypeDocketingSettings = 100000022;

    private static readonly Guid TeamId = Guid.Parse("c0c0c0c0-1111-4111-8111-000000000304");
    private static readonly Guid OtherId = Guid.Parse("0a0a0a0a-2222-4222-8222-000000000304");

    // ======================= seeded, and idempotent =======================

    [Fact]
    public async Task SeedAsync_FreshStamp_CreatesThePolicyVersionOneAndThePointer_InThatOrder()
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Select(w => (w.Method.Method, w.Path)).Should().Equal(
            ("POST", "/api/data/v9.2/sprk_policies"),
            ("POST", "/api/data/v9.2/sprk_policyversions"),
            ("PATCH", $"/api/data/v9.2/sprk_policies({DataverseWebApiDocketingSettingsSeeder.PolicyId:D})"));
        fake.Requests.First().Method.Should().Be(HttpMethod.Get, "every check is a read, before the first write");

        var policy = JsonNode.Parse(fake.Writes[0].Body!)!.AsObject();
        policy["sprk_policyid"]!.GetValue<string>().Should().Be(DataverseWebApiDocketingSettingsSeeder.PolicyId.ToString("D"));
        policy["sprk_policycode"]!.GetValue<string>().Should().Be(Code);
        policy["sprk_domain"]!.GetValue<int>().Should().Be(DomainDocketing);
        policy["ownerid@odata.bind"]!.GetValue<string>().Should().Be($"/teams({TeamId:D})");
        policy["sprk_enabled"]!.GetValue<bool>().Should().BeTrue();

        var version = JsonNode.Parse(fake.Writes[1].Body!)!.AsObject();
        version["sprk_policyversionid"]!.GetValue<string>().Should().Be(DataverseWebApiDocketingSettingsSeeder.VersionOneId.ToString("D"));
        version["sprk_Policy@odata.bind"]!.GetValue<string>().Should().Be($"/sprk_policies({DataverseWebApiDocketingSettingsSeeder.PolicyId:D})");
        version["sprk_versionnumber"]!.GetValue<int>().Should().Be(1);
        version["sprk_ruletype"]!.GetValue<int>().Should().Be(RuleTypeDocketingSettings);
        version["sprk_inforcefrom"]!.GetValue<string>().Should().Be(DataverseWebApiDocketingSettingsSeeder.VersionOneInForceFrom);
        version["ownerid@odata.bind"]!.GetValue<string>().Should().Be($"/teams({TeamId:D})");
        version["sprk_AuthoredBy@odata.bind"]!.GetValue<string>().Should().Be($"/systemusers({FakeDataverse.AppUserId:D})");
        JsonNode.DeepEquals(JsonNode.Parse(version["sprk_rulebody"]!.GetValue<string>()), JsonNode.Parse(File.ReadAllText(RepoSettingsFile())))
            .Should().BeTrue("the rule body is the default settings file, unchanged");

        // docs/data-model/sprk_rulesimulation.md: the six domain-conditional columns stay empty; these are never set.
        string[] neverSet =
        [
            "sprk_lane", "sprk_subjecttype", "sprk_priority", "sprk_messagetemplate", "sprk_proposedaction", "sprk_shortheadline",
            "sprk_ruleset", "sprk_matter", "sprk_tenant", "sprk_severity", "sprk_worktype", "sprk_shortname", "sprk_countstowardsuppression",
            "sprk_procedureversion", "sprk_decisionplan", "sprk_inforceto",
        ];
        foreach (var column in neverSet)
        {
            policy.ContainsKey(column).Should().BeFalse($"{column} is never set on the settings policy");
            version.ContainsKey(column).Should().BeFalse($"{column} is never set on the settings version");
        }

        fake.Requests.Should().NotContain(r => r.Path.Contains("procedureassignment", StringComparison.OrdinalIgnoreCase), "no sprk_procedureassignment row is ever written (L-1)");
        fake.Policies.Should().ContainSingle();
        fake.Versions.Should().ContainSingle();
        fake.Policies[0]["_sprk_currentversion_value"]!.GetValue<string>().Should().Be(DataverseWebApiDocketingSettingsSeeder.VersionOneId.ToString("D"));
        result.Diagnostic.Should().Contain("created").And.Contain(Code).And.Contain(TeamId.ToString("D"));
    }

    [Fact]
    public async Task SeedAsync_SecondRun_WritesNothing_AndKeepsOnePolicyAndOneVersion()
    {
        var fake = new FakeDataverse();
        (await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);
        var before = fake.Snapshot();
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().BeEmpty("a policy with a current version is never written");
        fake.Policies.Should().ContainSingle();
        fake.Versions.Should().ContainSingle();
        fake.Snapshot().Should().Be(before);
        result.Diagnostic.Should().Contain("already has a current version").And.Contain("nothing was written");
    }

    [Fact]
    public async Task SeedAsync_ThreeRunsOnOneSeeder_LeaveExactlyOneRowEach()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake);

        for (var run = 0; run < 3; run++)
        {
            (await seeder.SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);
        }

        fake.Policies.Should().ContainSingle();
        fake.Versions.Should().ContainSingle();
        fake.Writes.Should().HaveCount(3, "one create of each row and one pointer, on the first run only");
    }

    [Fact]
    public async Task SeedAsync_OtherDomainsPolicies_AreNeverTouched_AndNeverTakenForTheSettings()
    {
        var fake = new FakeDataverse();
        fake.Policies.Add(PolicyRow(Guid.NewGuid(), "POL-DO-OVERDUE", domain: null, pointer: Guid.NewGuid()));        // Ontology: empty domain
        fake.Policies.Add(PolicyRow(Guid.NewGuid(), "BILL-APPROVED-RATE", DomainBilling, Guid.NewGuid()));
        fake.Policies.Add(PolicyRow(Guid.NewGuid(), "POL-KNOW-BUDGET", DomainOntology, Guid.NewGuid()));
        // The fixtures are what the Ontology reader's allowlist says they are: the empty-domain and Ontology rows are Ontology's, Billing's is not.
        fake.Policies.Take(3).Select(p => RuleDomains.IsOntologyPolicy(ElementOf(p))).Should().Equal(true, false, true);
        var others = fake.Policies.Select(p => p.ToJsonString()).ToList();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Policies.Should().HaveCount(4);
        fake.Policies.Take(3).Select(p => p.ToJsonString()).Should().Equal(others, "an Ontology or Billing policy is another domain's, never written");
        fake.Writes.Should().OnlyContain(w => !w.Path.Contains("sprk_policies(") || w.Path.Contains(DataverseWebApiDocketingSettingsSeeder.PolicyId.ToString("D")));
    }

    // ======================= a tenant that already has settings =======================

    [Fact]
    public async Task SeedAsync_AnAdministratorsNewerVersion_IsNeverOverwritten()
    {
        var fake = new FakeDataverse();
        var newer = Guid.NewGuid();
        fake.Policies.Add(PolicyRow(DataverseWebApiDocketingSettingsSeeder.PolicyId, Code, DomainDocketing, newer));
        fake.Versions.Add(VersionRow(newer, 2, "{\"schemaVersion\":\"1.0\",\"profile\":\"Comprehensive\",\"manualValuesWin\":true}"));
        var before = fake.Snapshot();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().BeEmpty();
        fake.Snapshot().Should().Be(before);
        result.Diagnostic.Should().Contain(newer.ToString("D"));
    }

    [Fact]
    public async Task SeedAsync_APolicyUnderAnotherIdWithAVersion_IsLeftAsIs()
    {
        // The settings service (task 418) may have created DK-SETTINGS first under its own id: the code is the identity.
        var fake = new FakeDataverse();
        var foreignId = Guid.NewGuid();
        fake.Policies.Add(PolicyRow(foreignId, Code, DomainDocketing, Guid.NewGuid()));

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().BeEmpty();
        fake.Policies.Should().ContainSingle();
    }

    [Fact]
    public async Task SeedAsync_ARetiredPolicyWithAVersion_IsNeverTouched()
    {
        var fake = new FakeDataverse();
        var row = PolicyRow(DataverseWebApiDocketingSettingsSeeder.PolicyId, Code, DomainDocketing, Guid.NewGuid());
        row["statecode"] = 1;
        row["sprk_enabled"] = false;
        fake.Policies.Add(row);

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().BeEmpty("an administrator's retirement wins over the seed");
    }

    // ======================= an interrupted seed =======================

    [Fact]
    public async Task SeedAsync_AnInterruptedSeed_PolicyOnly_IsCompleted_WithoutASecondPolicy()
    {
        var fake = new FakeDataverse { FailVersionPostOnce = true };
        var first = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        first.Status.Should().Be(AppConfigSeederStatus.Failed);
        first.Diagnostic.Should().Contain("POST").And.Contain("sprk_policyversions");
        fake.Policies.Should().ContainSingle("the policy was written before the version was refused");
        fake.Versions.Should().BeEmpty();
        fake.Requests.Clear();

        var resume = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        resume.Status.Should().Be(AppConfigSeederStatus.Ok, resume.Diagnostic);
        fake.Writes.Select(w => (w.Method.Method, w.Path)).Should().Equal(
            ("POST", "/api/data/v9.2/sprk_policyversions"),
            ("PATCH", $"/api/data/v9.2/sprk_policies({DataverseWebApiDocketingSettingsSeeder.PolicyId:D})"));
        fake.Policies.Should().ContainSingle();
        fake.Versions.Should().ContainSingle();
        resume.Diagnostic.Should().Contain("completed an interrupted seed").And.Contain("version 1 created");
    }

    [Fact]
    public async Task SeedAsync_AnInterruptedSeed_VersionWithoutPointer_OnlyTheirPointerIsSet()
    {
        var fake = new FakeDataverse();
        fake.Policies.Add(PolicyRow(DataverseWebApiDocketingSettingsSeeder.PolicyId, Code, DomainDocketing, pointer: null));
        fake.Versions.Add(VersionRow(DataverseWebApiDocketingSettingsSeeder.VersionOneId, 1, File.ReadAllText(RepoSettingsFile()), DataverseWebApiDocketingSettingsSeeder.PolicyId));

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().ContainSingle().Which.Method.Should().Be(HttpMethod.Patch);
        fake.Versions.Should().ContainSingle();
        result.Diagnostic.Should().Contain("version 1 already existed");
    }

    [Fact]
    public async Task SeedAsync_VersionRowOfAnotherPolicy_FailsClosed_NothingWritten()
    {
        var fake = new FakeDataverse();
        fake.Policies.Add(PolicyRow(DataverseWebApiDocketingSettingsSeeder.PolicyId, Code, DomainDocketing, pointer: null));
        fake.Versions.Add(VersionRow(DataverseWebApiDocketingSettingsSeeder.VersionOneId, 1, "{}", OtherId));

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("belongs to another policy");
        fake.Writes.Should().BeEmpty();
    }

    // ======================= refusals: nothing written =======================

    [Theory]
    [InlineData(null, "empty (reads as Ontology) or unreadable")]
    [InlineData(DomainOntology, "(Ontology)")]
    [InlineData(DomainBilling, "(Billing)")]
    public async Task SeedAsync_TheCodeHeldByAnotherDomain_FailsClosed_NothingWritten(int? domain, string named)
    {
        var fake = new FakeDataverse();
        fake.Policies.Add(PolicyRow(Guid.NewGuid(), Code, domain, Guid.NewGuid()));
        var before = fake.Snapshot();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("another rule domain").And.Contain(named);
        fake.Writes.Should().BeEmpty();
        fake.Snapshot().Should().Be(before);
    }

    [Fact]
    public async Task SeedAsync_TheReservedIdWithAnotherCode_FailsClosed_NothingWritten()
    {
        var fake = new FakeDataverse();
        fake.Policies.Add(PolicyRow(DataverseWebApiDocketingSettingsSeeder.PolicyId, "DK-OTHER", DomainDocketing, Guid.NewGuid()));

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("DK-OTHER").And.Contain("never rewritten");
        fake.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_TwoMatchingRows_FailsClosed_NothingWritten()
    {
        var fake = new FakeDataverse();
        fake.Policies.Add(PolicyRow(DataverseWebApiDocketingSettingsSeeder.PolicyId, "DK-OTHER", DomainDocketing, Guid.NewGuid()));
        fake.Policies.Add(PolicyRow(Guid.NewGuid(), Code, DomainDocketing, Guid.NewGuid()));

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("2 sprk_policy rows match");
        fake.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_ANotOursPolicyWithNoVersion_FailsClosed_NothingWritten()
    {
        var fake = new FakeDataverse();
        fake.Policies.Add(PolicyRow(Guid.NewGuid(), Code, DomainDocketing, pointer: null));

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("has no current version and is not this seed's active row");
        fake.Writes.Should().BeEmpty();
    }

    // ======================= preconditions: nothing read or written =======================

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task SeedAsync_OwnerTeamMissingOrNotAGuid_FailsClosed_WithNoRequest(string? teamId)
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(Input(teamId), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("RestrictedContentOwnerTeamId").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"profile\":\"Standard\",\"manualValuesWin\":true}")]                    // no schemaVersion
    [InlineData("{\"schemaVersion\":\"1.0\",\"manualValuesWin\":false}")]                  // manual values must win (FR-17)
    [InlineData("{\"schemaVersion\":\"1.0\"}")]                                            // manualValuesWin absent
    public async Task SeedAsync_DefaultSettingsThatFailTheLint_FailBeforeAnyRequest(string settings)
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake, settings).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("default-settings.json").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_DefaultSettingsOverTheColumnLimit_FailBeforeAnyRequest()
    {
        var fake = new FakeDataverse();
        var oversize = "{\"schemaVersion\":\"1.0\",\"manualValuesWin\":true,\"description\":\"" + new string('x', DataverseWebApiDocketingSettingsSeeder.RuleBodyMaxLength) + "\"}";

        var result = await BuildSeeder(fake, oversize).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("over the 100000 of sprk_rulebody");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_AMissingEmbeddedResource_FailsBeforeAnyRequest()
    {
        var fake = new FakeDataverse();
        var seeder = new DataverseWebApiDocketingSettingsSeeder(
            new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), NullLogger<DataverseWebApiDocketingSettingsSeeder>.Instance,
            _ => new FakeCredential(), () => throw new InvalidOperationException("Embedded resource 'x' is missing."));

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("Embedded resource 'x' is missing");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_InvalidDataverseUrl_FailsBeforeAnyRequest()
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(Input() with { TargetDataverseUrl = "acme.crm" }, CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("not a valid absolute URI");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_TokenAcquisitionFails_IsFailed_WithNoRequest()
    {
        var fake = new FakeDataverse();
        var seeder = new DataverseWebApiDocketingSettingsSeeder(
            new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), NullLogger<DataverseWebApiDocketingSettingsSeeder>.Instance,
            _ => new FakeCredential(throws: true), DataverseWebApiDocketingSettingsSeeder.ReadEmbeddedDefaultSettings);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("token acquisition error");
        fake.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("missing", "does not exist")]
    [InlineData("notowner", "is not an Owner team")]
    [InlineData("default", "default team")]
    [InlineData("member", "has a member")]
    public async Task SeedAsync_OwnerTeamNotAValidRestrictedContentTeam_FailsClosed_NothingWritten(string fault, string text)
    {
        var fake = new FakeDataverse();
        switch (fault)
        {
            case "missing": fake.TeamMissing = true; break;
            case "notowner": fake.TeamType = 1; break;
            case "default": fake.TeamIsDefault = true; break;
            case "member": fake.MemberCount = 1; break;
        }

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain(text);
        fake.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_BothDocketingOptionsAbsent_IsSkipped_NotFailed_NothingWritten_NamingTheSchemaScript()
    {
        var fake = new FakeDataverse();
        fake.RemoveOption("sprk_domain", DomainDocketing);
        fake.RemoveOption("sprk_ruletype", RuleTypeDocketingSettings);

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Deferred, result.Diagnostic);
        result.Diagnostic.Should().Contain("SKIPPED (not failed)").And.Contain("Deploy-RulesPolicyStoreSchema.ps1")
            .And.Contain("sprk_domain has no Docketing option (100000002)").And.Contain("DocketingSettings option (100000022)");
        fake.Writes.Should().BeEmpty();
        fake.Policies.Should().BeEmpty();
        fake.Versions.Should().BeEmpty();
        fake.Requests.Should().NotContain(r => r.Path.EndsWith("/teams", StringComparison.Ordinal), "a skipped scope does not judge the owner team");
    }

    [Fact]
    public async Task SeedAsync_BothOptionsAbsent_AndTheSchemaArrivesLater_SeedsOnTheNextRun()
    {
        var fake = new FakeDataverse();
        fake.RemoveOption("sprk_domain", DomainDocketing);
        fake.RemoveOption("sprk_ruletype", RuleTypeDocketingSettings);
        (await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Deferred);

        fake.AddOption("sprk_domain", DomainDocketing);
        fake.AddOption("sprk_ruletype", RuleTypeDocketingSettings);
        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Policies.Should().ContainSingle();
        fake.Versions.Should().ContainSingle();
    }

    [Theory]
    [InlineData("sprk_domain", DomainDocketing, "sprk_policy.sprk_domain has no Docketing option (100000002), sprk_policyversion.sprk_ruletype has DocketingSettings (100000022)")]
    [InlineData("sprk_ruletype", RuleTypeDocketingSettings, "sprk_policy.sprk_domain has Docketing (100000002), sprk_policyversion.sprk_ruletype has no DocketingSettings option (100000022)")]
    public async Task SeedAsync_OnlyOneOptionAbsent_IsAHalfAppliedSchema_FailsClosed_NamingTheSchemaScript(string column, int value, string text)
    {
        var fake = new FakeDataverse();
        fake.RemoveOption(column, value);

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("half applied").And.Contain(text).And.Contain("Deploy-RulesPolicyStoreSchema.ps1").And.Contain("Nothing was written");
        fake.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_BothOptionsAbsent_ButADkSettingsRowExists_FailsClosed_NotSkipped()
    {
        var fake = new FakeDataverse();
        fake.RemoveOption("sprk_domain", DomainDocketing);
        fake.RemoveOption("sprk_ruletype", RuleTypeDocketingSettings);
        fake.Policies.Add(PolicyRow(Guid.NewGuid(), Code, DomainBilling, Guid.NewGuid()));
        var before = fake.Snapshot();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("no Docketing options").And.Contain("cannot be judged");
        fake.Writes.Should().BeEmpty();
        fake.Snapshot().Should().Be(before);
    }

    // ======================= write and read-back failures =======================

    [Fact]
    public async Task SeedAsync_APostIsRefused_IsFailed_NamingTheRequest()
    {
        var fake = new FakeDataverse { FailPolicyPost = HttpStatusCode.Forbidden };

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("POST /api/data/v9.2/sprk_policies returned 403");
        fake.Policies.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_ARowThatDoesNotReadBackAsWritten_IsFailed()
    {
        var fake = new FakeDataverse { IgnoreOwner = true };

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("the read-back does not match").And.Contain("ownerid live='(empty)'");
    }

    [Fact]
    public async Task SeedAsync_AMetadataReadThatFails_IsFailed_NothingWritten()
    {
        var fake = new FakeDataverse { FailMetadata = true };

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("returned 503");
        fake.Writes.Should().BeEmpty();
    }

    // ======================= content, ids and wiring =======================

    [Fact]
    public void TheEmbeddedDefaultSettings_AreTheRepositoryFile_AndLintClean()
    {
        var embedded = DataverseWebApiDocketingSettingsSeeder.ReadEmbeddedDefaultSettings();

        JsonNode.DeepEquals(JsonNode.Parse(embedded), JsonNode.Parse(File.ReadAllText(RepoSettingsFile()))).Should().BeTrue();
        DataverseWebApiDocketingSettingsSeeder.LintDefaultSettings(embedded, out var body).Should().BeEmpty();
        body.Should().NotBeNull();
    }

    [Fact]
    public void TheTwoRowIds_AreTheVersionFiveUuidsOfTheRulesEnginesNamespace()
    {
        var ns = new Guid("6f1d3b2a-8c4e-4a97-b5d0-2e7c9a41f638");   // ReleaseManifestRow.RowIdNamespace, never the procedure-assignment one

        DerivedId(ns, "docketing-settings-policy").Should().Be(DataverseWebApiDocketingSettingsSeeder.PolicyId);
        DerivedId(ns, "docketing-settings-policy-v1").Should().Be(DataverseWebApiDocketingSettingsSeeder.VersionOneId);
        DataverseWebApiDocketingSettingsSeeder.PolicyId.Should().NotBe(DataverseWebApiDocketingSettingsSeeder.VersionOneId);
    }

    [Fact]
    public void TheConstants_AreTheContractValues()
    {
        DataverseWebApiDocketingSettingsSeeder.PolicyCode.Should().Be(Code);
        DataverseWebApiDocketingSettingsSeeder.RuleTypeDocketingSettings.Should().Be(RuleTypeDocketingSettings);
        AppConfigSeedScopes.DocketingSettings.Should().Be("docketing-settings");
        // The Docketing domain is the one the Ontology reader's allowlist excludes (task 302): the settings policy is never read as Ontology.
        DomainDocketing.Should().Be(100000002);
    }

    [Fact]
    public void Seeder_IsRegisteredInH12b_Last_SoNoExistingScopeMoves()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddH12bAppConfigSeedHandler(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var seeders = scope.ServiceProvider.GetServices<IAppConfigSeeder>().ToList();
        var order = seeders.Select(s => s.ScopeName).ToList();

        seeders.Should().ContainSingle(s => s is DataverseWebApiDocketingSettingsSeeder);
        order.Should().HaveCount(14).And.OnlyHaveUniqueItems();
        order.Last().Should().Be(AppConfigSeedScopes.DocketingSettings);
        // Every other H12b scope, in its order: the ten that existed before task 304, plus the three external grid rows
        // #2960 / D-25 added after ExternalRecordDocuments (merged after task 304). A new scope updates this list.
        order.Take(13).Should().Equal(
            AppConfigSeedScopes.RecordType, AppConfigSeedScopes.ReferenceData, AppConfigSeedScopes.DataGrid, AppConfigSeedScopes.Worklist,
            AppConfigSeedScopes.Policies, AppConfigSeedScopes.ExternalRecordDocuments, AppConfigSeedScopes.ExternalRecordInvoices,
            AppConfigSeedScopes.ExternalRecordEvents, AppConfigSeedScopes.ExternalInvoiceFiles, AppConfigSeedScopes.WorkspaceLayout,
            AppConfigSeedScopes.FieldMapping, AppConfigSeedScopes.SearchIndexCatalog, AppConfigSeedScopes.ChartDefinition);
    }

    // ======================= helpers =======================

    private static AppConfigSeedInput Input(string? teamId = "c0c0c0c0-1111-4111-8111-000000000304")
        => new("acme", TenantId, EnvUrl, RestrictedContentOwnerTeamId: teamId);

    private static DataverseWebApiDocketingSettingsSeeder BuildSeeder(FakeDataverse fake, string? settings = null)
        => new(new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), NullLogger<DataverseWebApiDocketingSettingsSeeder>.Instance,
            _ => new FakeCredential(), settings is null ? () => File.ReadAllText(RepoSettingsFile()) : () => settings);

    private static JsonObject PolicyRow(Guid id, string code, int? domain, Guid? pointer) => new()
    {
        ["sprk_policyid"] = id.ToString("D"),
        ["sprk_policycode"] = code,
        ["sprk_domain"] = domain,
        ["statecode"] = 0,
        ["sprk_enabled"] = true,
        ["_sprk_currentversion_value"] = pointer?.ToString("D"),
        ["_ownerid_value"] = TeamId.ToString("D"),
    };

    private static JsonObject VersionRow(Guid id, int number, string body, Guid? policyId = null) => new()
    {
        ["sprk_policyversionid"] = id.ToString("D"),
        ["_sprk_policy_value"] = (policyId ?? DataverseWebApiDocketingSettingsSeeder.PolicyId).ToString("D"),
        ["sprk_versionnumber"] = number,
        ["sprk_ruletype"] = RuleTypeDocketingSettings,
        ["sprk_rulebody"] = body,
        ["_ownerid_value"] = TeamId.ToString("D"),
    };

    private static JsonElement ElementOf(JsonObject row)
    {
        using var document = JsonDocument.Parse(row.ToJsonString());
        return document.RootElement.Clone();
    }

    private static Guid DerivedId(Guid ns, string name)
    {
        var text = Encoding.UTF8.GetBytes(name);
        var input = new byte[16 + text.Length];
        ns.ToByteArray(bigEndian: true).CopyTo(input, 0);
        text.CopyTo(input, 16);
        var bytes = SHA1.HashData(input)[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    private static string RepoSettingsFile() => Path.Combine(RepoRoot(), "content", "docketing", "settings", "default-settings.json");

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "content", "docketing", "settings", "default-settings.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found above " + AppContext.BaseDirectory);
    }

    private sealed class FakeCredential(bool throws = false) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throws ? throw new InvalidOperationException("no credential") : new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// A small stateful Dataverse: the owner team and its members, the two option sets, WhoAmI, and the <c>sprk_policies</c> and
    /// <c>sprk_policyversions</c> tables (the by-code-or-id read, the by-id read-back, each POST and each If-Match PATCH applied).
    /// </summary>
    private sealed partial class FakeDataverse : HttpMessageHandler
    {
        public static readonly Guid AppUserId = Guid.Parse("aaaaaaaa-3333-4333-8333-000000000304");

        private readonly Dictionary<string, List<int>> _options = new()
        {
            ["sprk_domain"] = [DomainBilling, DomainOntology, DomainDocketing],
            ["sprk_ruletype"] = [100000000, 100000001, 100000002, 100000014, RuleTypeDocketingSettings],
        };

        private bool _versionPostFailed;

        public List<JsonObject> Policies { get; } = new();

        public List<JsonObject> Versions { get; } = new();

        public List<(HttpMethod Method, string Path, string? Body)> Requests { get; } = new();

        public List<(HttpMethod Method, string Path, string? Body)> Writes
            => Requests.Where(r => r.Method != HttpMethod.Get).ToList();

        public bool TeamMissing { get; set; }

        public int TeamType { get; set; }

        public bool TeamIsDefault { get; set; }

        public int MemberCount { get; set; }

        public bool IgnoreOwner { get; set; }

        public bool FailMetadata { get; set; }

        public bool FailVersionPostOnce { get; set; }

        public HttpStatusCode? FailPolicyPost { get; set; }

        public void RemoveOption(string column, int value) => _options[column].Remove(value);

        public void AddOption(string column, int value) => _options[column].Add(value);

        /// <summary>Every row of both tables, as text: equal before and after means nothing changed.</summary>
        public string Snapshot() => string.Join("|", Policies.Select(p => p.ToJsonString())) + "##" + string.Join("|", Versions.Select(v => v.ToJsonString()));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add((request.Method, path, body));
            request.Headers.Authorization!.Parameter.Should().Be("fake-token");
            var url = Uri.UnescapeDataString(request.RequestUri.PathAndQuery);

            if (request.Method == HttpMethod.Get)
            {
                return Get(url, path);
            }

            if (request.Method == HttpMethod.Patch)
            {
                request.Headers.TryGetValues("If-Match", out var ifMatch).Should().BeTrue("a PATCH is an update only, never an upsert");
                string.Join(",", ifMatch!).Should().Be("*");
                var id = GuidInParentheses().Match(path).Groups[1].Value;
                var row = Policies.FirstOrDefault(p => p["sprk_policyid"]!.GetValue<string>() == id);
                if (row is null)
                {
                    return Json(HttpStatusCode.PreconditionFailed, "{\"error\":{\"message\":\"no row\"}}");
                }

                foreach (var property in JsonNode.Parse(body!)!.AsObject())
                {
                    if (property.Key == "sprk_CurrentVersion@odata.bind")
                    {
                        row["_sprk_currentversion_value"] = GuidInParentheses().Match(property.Value!.GetValue<string>()).Groups[1].Value;
                    }
                    else
                    {
                        row[property.Key] = property.Value?.DeepClone();
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            request.Method.Should().Be(HttpMethod.Post);
            var source = JsonNode.Parse(body!)!.AsObject();
            if (path.EndsWith("/sprk_policies", StringComparison.Ordinal))
            {
                if (FailPolicyPost is { } status)
                {
                    return Json(status, "{\"error\":{\"message\":\"refused\"}}");
                }

                Policies.Add(NewRow(source, "sprk_Policy@odata.bind", null));
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (path.EndsWith("/sprk_policyversions", StringComparison.Ordinal))
            {
                if (FailVersionPostOnce && !_versionPostFailed)
                {
                    _versionPostFailed = true;
                    return Json(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"unavailable\"}}");
                }

                Versions.Add(NewRow(source, "sprk_Policy@odata.bind", "_sprk_policy_value"));
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"unexpected POST {request.RequestUri}");
        }

        private HttpResponseMessage Get(string url, string path)
        {
            if (path.EndsWith("/WhoAmI", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, $"{{\"UserId\":\"{AppUserId:D}\"}}");
            }

            if (url.Contains("EntityDefinitions(", StringComparison.Ordinal))
            {
                if (FailMetadata)
                {
                    return Json(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"unavailable\"}}");
                }

                var column = _options.Keys.Single(c => url.Contains($"LogicalName='{c}'", StringComparison.Ordinal));
                var options = _options[column].Select(v => $"{{\"Value\":{v},\"Label\":{{\"UserLocalizedLabel\":{{\"Label\":\"Option{v}\"}}}}}}");
                return Json(HttpStatusCode.OK, $"{{\"LogicalName\":\"{column}\",\"OptionSet\":{{\"Options\":[{string.Join(",", options)}]}}}}");
            }

            if (path.EndsWith("/teams", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, TeamMissing
                    ? "{\"value\":[]}"
                    : $"{{\"value\":[{{\"teamid\":\"{TeamId:D}\",\"teamtype\":{TeamType},\"isdefault\":{(TeamIsDefault ? "true" : "false")}}}]}}");
            }

            if (path.EndsWith("/teammemberships", StringComparison.Ordinal))
            {
                var members = Enumerable.Range(0, MemberCount).Select(_ => $"{{\"systemuserid\":\"{Guid.NewGuid():D}\"}}");
                return Json(HttpStatusCode.OK, $"{{\"value\":[{string.Join(",", members)}]}}");
            }

            if (path.EndsWith("/sprk_policies", StringComparison.Ordinal))
            {
                var id = IdFilter("sprk_policyid", url);
                var byCode = url.Contains("sprk_policycode eq 'DK-SETTINGS'", StringComparison.Ordinal);
                var rows = Policies.Where(p => p["sprk_policyid"]!.GetValue<string>() == id || (byCode && p["sprk_policycode"]?.GetValue<string>() == Code));
                return Json(HttpStatusCode.OK, new JsonObject { ["value"] = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray()) }.ToJsonString());
            }

            if (path.EndsWith("/sprk_policyversions", StringComparison.Ordinal))
            {
                var id = IdFilter("sprk_policyversionid", url);
                var rows = Versions.Where(v => v["sprk_policyversionid"]!.GetValue<string>() == id);
                return Json(HttpStatusCode.OK, new JsonObject { ["value"] = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray()) }.ToJsonString());
            }

            throw new InvalidOperationException($"unexpected GET {url}");
        }

        /// <summary>A created row as Dataverse reads it back: columns as sent, the binds as <c>_x_value</c> columns, state active.</summary>
        private JsonObject NewRow(JsonObject source, string parentBind, string? parentColumn)
        {
            var row = new JsonObject { ["statecode"] = 0 };
            foreach (var property in source)
            {
                if (property.Key == "ownerid@odata.bind")
                {
                    row["_ownerid_value"] = IgnoreOwner ? null : GuidInParentheses().Match(property.Value!.GetValue<string>()).Groups[1].Value;
                }
                else if (property.Key == parentBind && parentColumn is not null)
                {
                    row[parentColumn] = GuidInParentheses().Match(property.Value!.GetValue<string>()).Groups[1].Value;
                }
                else if (!property.Key.EndsWith("@odata.bind", StringComparison.Ordinal))
                {
                    row[property.Key] = property.Value?.DeepClone();
                }
            }

            return row;
        }

        private static string IdFilter(string column, string url)
            => Regex.Match(url, column + @" eq ([0-9a-fA-F-]{36})").Groups[1].Value.ToLowerInvariant();

        private static HttpResponseMessage Json(HttpStatusCode status, string json)
            => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        [GeneratedRegex(@"\(([0-9a-fA-F-]{36})\)")]
        private static partial Regex GuidInParentheses();
    }
}
