// -----------------------------------------------------------------------------
// DataverseWebApiFieldMappingSeederTests.cs
//
// L2 CONTROL-PLANE unit tests for DataverseWebApiFieldMappingSeeder (task
// 152, Wave G-5 Batch G-5B — H12b GREENFIELD seeder, FieldMapping scope).
//
// ADR-038 alignment: pure C# unit tests over a real HttpClient wrapping a
// hand-rolled stateful fake Dataverse (NOT Mock&lt;HttpMessageHandler&gt;,
// banned per testing.md) — it applies the POSTs it receives, so the seeder's
// owner read-back sees what it wrote.
//
// COVERAGE (maps to POML acceptance criteria):
//   T1  SeedProfiles static data shape matches
//       SPAARKE-FIELD-MAPPING-FRAMEWORK.md's documented schema (6 profiles,
//       8/4/8/8/8/8 rule counts, Invoice has no law-firm/external/internal rules;
//       ISS-071 added Matter→Project, Project→Matter, Matter→Work Assignment from dev).
//   T2  All profiles + rules not-yet-existing -> POSTs 6 profiles + 44 rules
//       with the correct @odata.bind shapes + mapping_type/field-type
//       integers (Copy=0, Lookup=1) per FIELD-MAPPING-ADMIN-GUIDE.md.
//   T3  All profiles + rules already-existing -> IDEMPOTENT — zero POST
//       calls, every outcome "skipped (exists...)".
//   T4  Missing sprk_recordtype_ref row for the source entity -> Failed,
//       diagnostic names the exact FIELD-MAPPING-ADMIN-GUIDE.md remediation.
//   T5  Fail-fast on first recordtype_ref lookup HTTP failure.
//   T6  Token acquisition failure -> Failed, zero HTTP calls made.
//   T3b Rule existence GET filters on `_sprk_fieldmappingprofile_value` (#1318),
//       never the bare lookup name.
//   T7  Active DI registration (AppConfigSeedModule.cs) contains zero
//       `new DeferredAppConfigSeeder(` call sites (acceptance criterion #1).
//   FR-39 (#2429, design §13.3a): every created profile and rule is owned ON THE CREATE by the Customer Configuration Owners
//       team and read back; a missing team id fails closed with no request; an existing row owned by anyone else is re-owned
//       to the team by a conditional (If-Match: *) PATCH whose body is the owner bind alone, then read back; a refused re-own or a
//       wrong owner after it fails the scope and deletes nothing (every matching row is checked, not only the first); a read-back that does not verify the row
//       (an owner that is not the team, a GET that fails or throws) fails the scope after deleting the rows the run created, so a
//       resume re-creates them under the team and no "retry is safe" claim is made (when a delete fails, the failure names the
//       rows an operator must remove).
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed partial class DataverseWebApiFieldMappingSeederTests
{
    private const string CustomerId = "acme";
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";

    /// <summary>The Customer Configuration Owners team H7c recorded.</summary>
    private static readonly Guid TeamId = Guid.Parse("c0c0c0c0-1111-4111-8111-000000000039");

    /// <summary>Another owner (the provisioning identity, or a root-owned dev row).</summary>
    private static readonly Guid OtherOwnerId = Guid.Parse("0a0a0a0a-2222-4222-8222-000000000001");

    private const int ProfileCount = 6;
    private const int RuleCount = 44;

    private static readonly IReadOnlyDictionary<string, string> RecordTypeIds = new Dictionary<string, string>
    {
        ["sprk_matter"] = "10000000-0000-0000-0000-000000000001",
        ["sprk_event"] = "10000000-0000-0000-0000-000000000002",
        ["sprk_invoice"] = "10000000-0000-0000-0000-000000000003",
        ["sprk_reportcard"] = "10000000-0000-0000-0000-000000000004",
        ["sprk_project"] = "10000000-0000-0000-0000-000000000005",
        ["sprk_workassignment"] = "10000000-0000-0000-0000-000000000006",
    };

    /// <summary>The eight attorney-matrix columns, under Matter's names, in dev's execution order (ISS-071).</summary>
    private static readonly string[] SameNameColumns =
    [
        "sprk_assignedattorney1", "sprk_assignedattorney2", "sprk_assignedparalegal1", "sprk_assignedparalegal2",
        "sprk_assignedlawfirm1", "sprk_assignedlawfirm2", "sprk_assignedtoexternal", "sprk_assignedtointernal",
    ];

    // ---------- T1 SeedProfiles static data shape ----------

    [Fact]
    public void SeedProfiles_MatchesDocumentedSchema_6ProfilesWith8_4_8_8_8_8RuleCounts()
    {
        DataverseWebApiFieldMappingSeeder.SeedProfiles.Should().HaveCount(ProfileCount);
        DataverseWebApiFieldMappingSeeder.SeedProfiles.Sum(p => p.Rules.Count).Should().Be(RuleCount);
        DataverseWebApiFieldMappingSeeder.SeedProfiles.Select(p => p.ProfileName).Should().OnlyHaveUniqueItems();

        var eventProfile = DataverseWebApiFieldMappingSeeder.SeedProfiles
            .Should().ContainSingle(p => p.TargetEntityLogicalName == "sprk_event").Which;
        eventProfile.ProfileName.Should().Be("Matter to Event (Attorney Matrix)");
        eventProfile.Rules.Should().HaveCount(8);

        var invoiceProfile = DataverseWebApiFieldMappingSeeder.SeedProfiles
            .Should().ContainSingle(p => p.TargetEntityLogicalName == "sprk_invoice").Which;
        invoiceProfile.ProfileName.Should().Be("Matter to Invoice (Attorney Matrix)");
        invoiceProfile.Rules.Should().HaveCount(4);
        invoiceProfile.Rules.Should().OnlyContain(r =>
            !r.TargetField.Contains("lawfirm", StringComparison.OrdinalIgnoreCase) &&
            r.TargetField != "sprk_assignedtoexternal" &&
            r.TargetField != "sprk_assignedtointernal",
            "Invoice has no law-firm field and no external/internal field at all (verified via MCP describe)");

        var reportCardProfile = DataverseWebApiFieldMappingSeeder.SeedProfiles
            .Should().ContainSingle(p => p.TargetEntityLogicalName == "sprk_reportcard").Which;
        reportCardProfile.ProfileName.Should().Be("Matter to Report Card (Attorney Matrix)");
        reportCardProfile.Rules.Should().HaveCount(8);
        reportCardProfile.Rules.Should().ContainSingle(r => r.SourceField == "sprk_assignedlawfirm1")
            .Which.TargetField.Should().Be("sprk_assignedtolawfirm1", "Report Card renames law-firm 1 specifically");
        reportCardProfile.Rules.Should().ContainSingle(r => r.SourceField == "sprk_assignedlawfirm2")
            .Which.TargetField.Should().Be("sprk_assignedlawfirm2", "law-firm 2 keeps the same name on Report Card");
    }

    // ---------- ISS-071 (#3755): Matter→Project, Project→Matter, Matter→Work Assignment ----------

    [Theory]
    [InlineData("Matter to Project (Attorney Matrix)", "sprk_matter", "sprk_project")]
    [InlineData("Project to Matter (Attorney Matrix)", "sprk_project", "sprk_matter")]
    [InlineData("Matter to Work Assignment (Attorney Matrix)", "sprk_matter", "sprk_workassignment")]
    public void ISS071_TheAttorneyMatrixProfile_IsDevsProfile_EightSameNameRules_OneTime(string name, string source, string target)
    {
        var profile = DataverseWebApiFieldMappingSeeder.SeedProfiles.Should().ContainSingle(p => p.ProfileName == name).Which;

        profile.SourceEntityLogicalName.Should().Be(source);
        profile.TargetEntityLogicalName.Should().Be(target);
        // Every target is an Assigned-To column of the target table (the ArchTest FieldMappingSeederSyncModeClassTests asks the BFF).
        profile.RuleSyncMode.Should().Be(DataverseWebApiFieldMappingSeeder.SyncModeOneTime);
        profile.Rules.Select(r => (r.SourceField, r.TargetField, r.ExecutionOrder))
            .Should().Equal(SameNameColumns.Select((c, i) => (c, c, i + 1)), "dev's 8 rules, re-read 2026-12-05");
    }

    [Fact]
    public async Task ISS071_OnAStamp_ProjectToMatter_IsBoundFromTheProjectRecordType_ToTheMatterRecordType()
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        var binds = fake.Posts("sprk_fieldmappingprofiles")
            .Select(post => JsonNode.Parse(post.Body!)!.AsObject())
            .ToDictionary(
                body => body["sprk_name"]!.GetValue<string>(),
                body => (Source: body["sprk_SourceRecordType@odata.bind"]!.GetValue<string>(),
                         Target: body["sprk_TargetRecordType@odata.bind"]!.GetValue<string>()));

        binds["Project to Matter (Attorney Matrix)"].Should().Be(
            ($"/sprk_recordtype_refs({RecordTypeIds["sprk_project"]})", $"/sprk_recordtype_refs({RecordTypeIds["sprk_matter"]})"));
        binds["Matter to Project (Attorney Matrix)"].Should().Be(
            ($"/sprk_recordtype_refs({RecordTypeIds["sprk_matter"]})", $"/sprk_recordtype_refs({RecordTypeIds["sprk_project"]})"));
        binds["Matter to Work Assignment (Attorney Matrix)"].Should().Be(
            ($"/sprk_recordtype_refs({RecordTypeIds["sprk_matter"]})", $"/sprk_recordtype_refs({RecordTypeIds["sprk_workassignment"]})"));
        fake.Posts("sprk_fieldmappingrules")
            .Select(post => JsonNode.Parse(post.Body!)!["sprk_name"]!.GetValue<string>())
            .Count(n => n.EndsWith("(Project to Matter (Attorney Matrix))", StringComparison.Ordinal))
            .Should().Be(8);
    }

    [Fact]
    public async Task ISS071_AStampWithoutAProjectRecordType_FailsAtTheFirstProjectProfile_NamingIt_AfterTheMatterProfiles()
    {
        var fake = new FakeDataverse();
        fake.RecordTypes.Remove("sprk_project");

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("profile 'Matter to Project (Attorney Matrix)'").And.Contain("'sprk_project'");
        fake.Posts("sprk_fieldmappingprofiles").Should().HaveCount(3, "the three earlier profiles were created; nothing is invented");
    }

    // ---------- T2 all not-yet-existing -> creates everything ----------

    [Fact]
    public async Task SeedAsync_NothingExistsYet_Creates6ProfilesAnd44RulesWithCorrectShape()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok);

        var profilePosts = fake.Posts("sprk_fieldmappingprofiles");
        var rulePosts = fake.Posts("sprk_fieldmappingrules");
        profilePosts.Should().HaveCount(ProfileCount);
        rulePosts.Should().HaveCount(RuleCount,
            "8 (Event) + 4 (Invoice) + 8 (Report Card) + 8 (Project) + 8 (Project to Matter) + 8 (Work Assignment) = 44 total rules");

        using var firstProfileBody = JsonDocument.Parse(profilePosts[0].Body!);
        firstProfileBody.RootElement.GetProperty("sprk_name").GetString().Should().NotBeNullOrEmpty();
        // T186 L40: the bind names are $metadata's navigation properties, case and all (a lowercase bind is a 400).
        firstProfileBody.RootElement.GetProperty("sprk_SourceRecordType@odata.bind").GetString()
            .Should().Be($"/sprk_recordtype_refs({RecordTypeIds["sprk_matter"]})");
        firstProfileBody.RootElement.TryGetProperty("sprk_TargetRecordType@odata.bind", out _).Should().BeTrue();
        firstProfileBody.RootElement.EnumerateObject().Select(p => p.Name)
            .Should().NotContain(["sprk_sourcerecordtype@odata.bind", "sprk_targetrecordtype@odata.bind"]);

        using var firstRuleBody = JsonDocument.Parse(rulePosts[0].Body!);
        firstRuleBody.RootElement.GetProperty("sprk_mapping_type").GetInt32().Should().Be(0, "Copy");
        firstRuleBody.RootElement.GetProperty("sprk_sourcefieldtype").GetInt32().Should().Be(1, "Lookup");
        // T186 L57: the target type's option set is 100000000-based (Lookup = 100000001); 1 is refused by Dataverse.
        firstRuleBody.RootElement.GetProperty("sprk_targetfieldtype").GetInt32().Should().Be(100000001, "Lookup in the target-type option set");

        // T186 L57: a lookup is filtered by _<name>_value; filtering by the logical name is a 400.
        var ruleGet = fake.Requests.First(r => r.Method == HttpMethod.Get && r.Uri.AbsolutePath.Contains("sprk_fieldmappingrules"));
        var ruleFilter = Uri.UnescapeDataString(ruleGet.Uri.Query);
        ruleFilter.Should().Contain("_sprk_fieldmappingprofile_value eq ");
        ruleFilter.Replace("_sprk_fieldmappingprofile_value", string.Empty).Should().NotContain("sprk_fieldmappingprofile eq");
        firstRuleBody.RootElement.GetProperty("sprk_isactive").GetBoolean().Should().BeTrue();
        firstRuleBody.RootElement.TryGetProperty("sprk_FieldMappingProfile@odata.bind", out var bindEl).Should().BeTrue();
        bindEl.GetString().Should().StartWith("/sprk_fieldmappingprofiles(");
    }

    // ---------- sync mode: written explicitly, class-aware (task 040, DI-003 / #2181) ----------

    [Fact]
    public async Task SeedAsync_EveryRuleCarriesItsProfilesExplicitSyncMode_OneTimeForAssignedTo_ManualRefreshForPlainData()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake);

        await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        var rulePosts = fake.Posts("sprk_fieldmappingrules");
        rulePosts.Should().HaveCount(RuleCount);
        var byProfile = rulePosts
            .Select(post => JsonDocument.Parse(post.Body!).RootElement)
            .GroupBy(body => ProfileOf(body.GetProperty("sprk_name").GetString()!))
            .ToDictionary(g => g.Key, g => g.Select(body =>
            {
                body.TryGetProperty("sprk_syncmode", out var syncMode).Should().BeTrue("a seeded rule never leaves the sync mode to the column's default");
                return syncMode.GetInt32();
            }).Distinct().ToArray());

        // The class of each profile's targets is the BFF registry's (pinned by the ArchTest FieldMappingSeederSyncModeClassTests).
        byProfile["Matter to Event (Attorney Matrix)"].Should().Equal(DataverseWebApiFieldMappingSeeder.SyncModeOneTime);
        byProfile["Matter to Invoice (Attorney Matrix)"].Should().Equal(DataverseWebApiFieldMappingSeeder.SyncModeOneTime);
        byProfile["Matter to Report Card (Attorney Matrix)"].Should().Equal(DataverseWebApiFieldMappingSeeder.SyncModeManualRefresh);
        byProfile["Matter to Project (Attorney Matrix)"].Should().Equal(DataverseWebApiFieldMappingSeeder.SyncModeOneTime);
        byProfile["Project to Matter (Attorney Matrix)"].Should().Equal(DataverseWebApiFieldMappingSeeder.SyncModeOneTime);
        byProfile["Matter to Work Assignment (Attorney Matrix)"].Should().Equal(DataverseWebApiFieldMappingSeeder.SyncModeOneTime);
        byProfile.Should().HaveCount(ProfileCount);
    }

    /// <summary>"a -> b (Matter to Event (Attorney Matrix))" names the profile after its first " (".</summary>
    private static string ProfileOf(string ruleName) => ruleName[(ruleName.IndexOf(" (", StringComparison.Ordinal) + 2)..^1];

    // ---------- FR-39: owned by the Customer Configuration Owners team ----------

    [Fact]
    public async Task SeedAsync_NothingExistsYet_EveryProfileAndRuleIsOwnedOnTheCreateByTheConfigurationTeam()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        var creates = fake.Posts("sprk_fieldmappingprofiles").Concat(fake.Posts("sprk_fieldmappingrules")).ToList();
        creates.Should().HaveCount(ProfileCount + RuleCount);
        creates.Should().OnlyContain(post => OwnerBindOf(post.Body!) == $"/teams({TeamId:D})",
            "FR-39: the owner is set ON THE CREATE, never create-then-assign");
        fake.Requests.Should().NotContain(r => r.Method != HttpMethod.Get && r.Method != HttpMethod.Post,
            "no PATCH or Assign follows a create");
        fake.Profiles.Concat(fake.Rules).Should().OnlyContain(row => row["_ownerid_value"]!.GetValue<string>() == TeamId.ToString("D"));
        result.Diagnostic.Should().Contain(TeamId.ToString("D")).And.NotContain("re-owned to it");

        // Each created row's owner is read back by its id.
        fake.Requests.Count(r => r.Method == HttpMethod.Get && Uri.UnescapeDataString(r.Uri.Query).Contains("sprk_fieldmappingprofileid eq "))
            .Should().Be(ProfileCount);
        fake.Requests.Count(r => r.Method == HttpMethod.Get && Uri.UnescapeDataString(r.Uri.Query).Contains("sprk_fieldmappingruleid eq "))
            .Should().Be(RuleCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task SeedAsync_ConfigurationTeamIdMissingOrNotAGuid_FailsClosed_NothingReadOrWritten(string? teamId)
    {
        var fake = new FakeDataverse();
        var credential = new FakeCredential();
        var seeder = BuildSeeder(fake, credential);

        var result = await seeder.SeedAsync(WithTeam(teamId), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("CustomerConfigurationOwnerTeamId").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty("the scope fails closed before any read or write");
        credential.Calls.Should().Be(0, "not even a token is requested");
    }

    [Fact]
    public async Task SeedAsync_ExistingRowsOwnedByAnotherOwner_AreReownedToTheTeam_ByAnOwnerOnlyConditionalPatch_AndReadBack()
    {
        var fake = new FakeDataverse();
        // Rows seeded before FR-39 (no owner bind) are owned by the provisioning identity, not the team (ACME: 3 profiles, 20 rules; ISS-071 adds 3 and 24).
        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);
        foreach (var row in fake.Profiles.Concat(fake.Rules))
        {
            row["_ownerid_value"] = OtherOwnerId.ToString("D");
        }

        var before = fake.Profiles.Concat(fake.Rules).Select(r => r.ToJsonString()).ToList();
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Profiles.Concat(fake.Rules).Should().OnlyContain(row => row["_ownerid_value"]!.GetValue<string>() == TeamId.ToString("D"));
        fake.Patches().Should().HaveCount(ProfileCount + RuleCount, "each foreign-owned row is re-owned once");
        fake.Patches().Should().OnlyContain(p => p.Body == $"{{\"ownerid@odata.bind\":\"/teams({TeamId:D})\"}}",
            "the re-own body is the owner bind alone: no other column of an existing row is written");
        fake.PatchIfMatch.Should().OnlyContain(h => h == "*", "a conditional PATCH never creates a row deleted since the lookup");
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Post || r.Method == HttpMethod.Delete);
        // Apart from the owner, every column is unchanged.
        fake.Profiles.Concat(fake.Rules).Select(r =>
        {
            var copy = (JsonObject)r.DeepClone();
            copy["_ownerid_value"] = OtherOwnerId.ToString("D");
            return copy.ToJsonString();
        }).Should().Equal(before);
        result.Diagnostic.Should().Contain($"{ProfileCount + RuleCount} existing row(s) owned by someone other than the Customer Configuration Owners team were re-owned to it")
            .And.Contain("profile 'Matter to Event (Attorney Matrix)'")
            .And.Contain(OtherOwnerId.ToString("D"));

        // A second run finds every row team-owned: nothing more is written.
        fake.Requests.Clear();
        var again = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);
        again.Status.Should().Be(AppConfigSeederStatus.Ok);
        again.Diagnostic.Should().NotContain("re-owned");
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task SeedAsync_ReownPatchIsRefused_FailsNamingTheRow_DeletesNothing_AndAResumeReownsIt()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);
        fake.Profiles[0]["_ownerid_value"] = OtherOwnerId.ToString("D");
        var profileId = fake.Profiles[0]["sprk_fieldmappingprofileid"]!.GetValue<string>();
        fake.FailPatch = HttpStatusCode.Forbidden;
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("re-owning the existing profile 'Matter to Event (Attorney Matrix)'")
            .And.Contain(profileId).And.Contain(OtherOwnerId.ToString("D")).And.Contain("403")
            .And.Contain("No other column of the row was written");
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Delete || r.Method == HttpMethod.Post, "an existing row is never deleted");
        fake.Profiles.Should().HaveCount(ProfileCount);
        fake.Profiles[0]["_ownerid_value"]!.GetValue<string>().Should().Be(OtherOwnerId.ToString("D"));

        fake.FailPatch = null;
        var resumed = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);
        resumed.Status.Should().Be(AppConfigSeederStatus.Ok, resumed.Diagnostic);
        fake.Profiles[0]["_ownerid_value"]!.GetValue<string>().Should().Be(TeamId.ToString("D"));
    }

    [Fact]
    public async Task SeedAsync_ReownedRowReadsBackWithAnotherOwner_Fails()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);
        fake.Rules[0]["_ownerid_value"] = OtherOwnerId.ToString("D");
        fake.PatchIgnoresOwner = true;   // Dataverse answered 204 but kept the owner

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("re-owning the existing rule")
            .And.Contain("just re-owned is owned by").And.Contain("not the Customer Configuration Owners team");
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task SeedAsync_ExistingRowWithNoReadableOwner_IsReowned()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);
        fake.Profiles[1].Remove("_ownerid_value");

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("1 existing row(s)").And.Contain("was '(unreadable)'");
        fake.Profiles[1]["_ownerid_value"]!.GetValue<string>().Should().Be(TeamId.ToString("D"));
    }

    [Fact]
    public async Task SeedAsync_CreatedProfileReadsBackWithAnotherOwner_Fails_AndCreatesNoRule()
    {
        var fake = new FakeDataverse { OwnerOnCreate = OtherOwnerId };   // Dataverse ignored the bind
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("sprk_fieldmappingprofiles").And.Contain(OtherOwnerId.ToString("D"))
            .And.Contain("not the Customer Configuration Owners team").And.Contain("does not retry under another owner");
        fake.Posts("sprk_fieldmappingprofiles").Should().HaveCount(1, "the first create's read-back stops the scope");
        fake.Posts("sprk_fieldmappingrules").Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_CreatedRuleReadsBackWithAnotherOwner_Fails()
    {
        var fake = new FakeDataverse { OwnerOnCreateOf = "sprk_fieldmappingrules", OwnerOnCreate = OtherOwnerId };
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("sprk_fieldmappingrules").And.Contain("not the Customer Configuration Owners team");
        fake.Posts("sprk_fieldmappingrules").Should().HaveCount(1);
    }

    [Fact]
    public async Task SeedAsync_CreatedRowReadsBackWithAnotherOwner_DeletesTheRowsThisRunCreated_AndAResumeCreatesThemOwnedByTheTeam()
    {
        // First run: the profile is created owned by the team, its first rule reads back owned by someone else.
        var fake = new FakeDataverse { OwnerOnCreateOf = "sprk_fieldmappingrules", OwnerOnCreate = OtherOwnerId };

        var first = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        first.Status.Should().Be(AppConfigSeederStatus.Failed);
        first.Diagnostic.Should().Contain("not the Customer Configuration Owners team")
            .And.Contain("2 row(s) this run created were deleted")
            .And.Contain("a resume re-creates them");
        fake.Profiles.Should().BeEmpty("the profile this run created is removed with the mis-owned rule");
        fake.Rules.Should().BeEmpty("the mis-owned rule is removed, so a resume cannot see it as an existing row");
        var deletes = fake.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Uri.AbsolutePath).ToList();
        deletes.Should().HaveCount(2);
        deletes[0].Should().Contain("/sprk_fieldmappingrules(", "rules are removed before the profile they are bound to");
        deletes[1].Should().Contain("/sprk_fieldmappingprofiles(");

        // Resume, now that Dataverse honours the owner bind: every row is created again, owned by the team, and the scope is OK.
        fake.OwnerOnCreate = null;
        fake.Requests.Clear();

        var resumed = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        resumed.Status.Should().Be(AppConfigSeederStatus.Ok, resumed.Diagnostic);
        resumed.Diagnostic.Should().NotContain("re-owned to it");
        fake.Profiles.Should().HaveCount(ProfileCount);
        fake.Rules.Should().HaveCount(RuleCount);
        fake.Profiles.Concat(fake.Rules).Should().OnlyContain(row => row["_ownerid_value"]!.GetValue<string>() == TeamId.ToString("D"));
    }

    [Fact]
    public async Task SeedAsync_CreatedRowReadsBackWithAnotherOwner_AndTheDeleteFails_FailsNamingTheRowsLeftForAnOperator()
    {
        var fake = new FakeDataverse { OwnerOnCreateOf = "sprk_fieldmappingrules", OwnerOnCreate = OtherOwnerId, FailDelete = HttpStatusCode.Forbidden };

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        var ruleId = fake.Rules.Should().ContainSingle().Which["sprk_fieldmappingruleid"]!.GetValue<string>();
        var profileId = fake.Profiles.Should().ContainSingle().Which["sprk_fieldmappingprofileid"]!.GetValue<string>();
        result.Diagnostic.Should().Contain("could not be removed")
            .And.Contain($"sprk_fieldmappingrules {ruleId}")
            .And.Contain($"sprk_fieldmappingprofiles {profileId}")
            .And.Contain("an operator must delete them or re-own them")
            .And.NotContain("a full retry is safe", "a resume would accept the left rows as existing ones");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeedAsync_CreatedRowReadBackFailsOrThrows_DeletesTheRowsThisRunCreated_AndClaimsNoSafeRetry(bool throws)
    {
        // The profile reads back owned by the team; the read-back of its first rule answers 503 (or throws), so that rule is unverified.
        var fake = new FakeDataverse { FailReadBackOf = "sprk_fieldmappingrules", ReadBackThrows = throws };

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain(throws ? "HttpRequestException" : "503")
            .And.Contain("2 row(s) this run created were deleted")
            .And.Contain("a resume re-creates them")
            .And.NotContain("safe");
        fake.Profiles.Should().BeEmpty("the profile this run created is removed with the unverified rule");
        fake.Rules.Should().BeEmpty("an unverified rule left behind would pass a resume as an existing row");
        var deletes = fake.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Uri.AbsolutePath).ToList();
        deletes.Should().HaveCount(2);
        deletes[0].Should().Contain("/sprk_fieldmappingrules(", "rules are removed before the profile they are bound to");
        deletes[1].Should().Contain("/sprk_fieldmappingprofiles(");
        fake.Posts("sprk_fieldmappingrules").Should().HaveCount(1, "the scope stops at the first unverified row");
    }

    [Fact]
    public async Task SeedAsync_CreatedRowReadBackFails_AndTheDeleteFails_FailsNamingTheRowsLeftForAnOperator()
    {
        var fake = new FakeDataverse { FailReadBackOf = "sprk_fieldmappingrules", FailDelete = HttpStatusCode.Forbidden };

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        var ruleId = fake.Rules.Should().ContainSingle().Which["sprk_fieldmappingruleid"]!.GetValue<string>();
        var profileId = fake.Profiles.Should().ContainSingle().Which["sprk_fieldmappingprofileid"]!.GetValue<string>();
        result.Diagnostic.Should().Contain("503")
            .And.Contain("could not be removed")
            .And.Contain($"sprk_fieldmappingrules {ruleId}")
            .And.Contain($"sprk_fieldmappingprofiles {profileId}")
            .And.Contain("an operator must delete them or re-own them")
            .And.NotContain("safe");
    }

    [Fact]
    public async Task SeedAsync_SeveralExistingRowsMatchOneSeedRow_EveryForeignOwnedMatchIsReowned()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        // A second profile row with the same name and a second copy of one rule, both owned by someone else, listed after the team-owned
        // originals: the lookup's first row is the team's, so only a check of every match finds them.
        var profileCopy = (JsonObject)fake.Profiles[0].DeepClone();
        var profileCopyId = Guid.NewGuid().ToString("D");
        profileCopy["sprk_fieldmappingprofileid"] = profileCopyId;
        profileCopy["_ownerid_value"] = OtherOwnerId.ToString("D");
        fake.Profiles.Add(profileCopy);
        var ruleCopy = (JsonObject)fake.Rules[0].DeepClone();
        var ruleCopyId = Guid.NewGuid().ToString("D");
        ruleCopy["sprk_fieldmappingruleid"] = ruleCopyId;
        ruleCopy["_ownerid_value"] = OtherOwnerId.ToString("D");
        fake.Rules.Add(ruleCopy);
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("2 existing row(s) owned by someone other than the Customer Configuration Owners team were re-owned")
            .And.Contain(profileCopyId).And.Contain(ruleCopyId);
        fake.Patches().Select(p => p.Uri.AbsolutePath).Should().BeEquivalentTo(
            new[] { $"/api/data/v9.2/sprk_fieldmappingprofiles({profileCopyId})", $"/api/data/v9.2/sprk_fieldmappingrules({ruleCopyId})" },
            "only the foreign-owned matches are written, never the team-owned originals");
        profileCopy["_ownerid_value"]!.GetValue<string>().Should().Be(TeamId.ToString("D"));
        ruleCopy["_ownerid_value"]!.GetValue<string>().Should().Be(TeamId.ToString("D"));
    }

    // ---------- T3 idempotency: everything already exists ----------

    [Fact]
    public async Task SeedAsync_EverythingAlreadyExists_IsIdempotent_NoPostCallsMade()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);
        fake.Requests.Clear();
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok);
        result.Diagnostic.Should().Contain("skipped").And.NotContain("re-owned to it");
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Post,
            "a re-run against fully-seeded data must be a pure no-op — find-then-skip, never a duplicate insert");

        // Re-run (idempotency retry) — same result, still zero POSTs.
        var secondResult = await seeder.SeedAsync(BuildInput(), CancellationToken.None);
        secondResult.Status.Should().Be(AppConfigSeederStatus.Ok);
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
        fake.Profiles.Should().HaveCount(ProfileCount);
        fake.Rules.Should().HaveCount(RuleCount);
    }

    // ---------- #4683: the pair already has a profile under another name ----------

    /// <summary>A renamed seed profile, or the customer's own: nothing is created, changed or read for that pair beyond the lookup,
    /// the result names the profile (and its owner when it is not the team), and the other five profiles are still seeded.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SeedAsync_ThePairHasAnActiveProfileUnderAnotherName_IsLeftAlone_AndNamedInTheResult(bool ownedByTheTeam)
    {
        var fake = new FakeDataverse();
        var owner = ownedByTheTeam ? TeamId : OtherOwnerId;
        var renamed = PairProfile("Our own event mapping", owner);
        fake.Profiles.Add(renamed);
        var before = renamed.ToJsonString();

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        var id = renamed["sprk_fieldmappingprofileid"]!.GetValue<string>();
        result.Diagnostic.Should().Contain($"Matter to Event (Attorney Matrix) (skipped (the pair has another profile: {id}");
        result.Diagnostic!.Contains($"owned by '{OtherOwnerId:D}'", StringComparison.Ordinal).Should().Be(!ownedByTheTeam);
        renamed.ToJsonString().Should().Be(before);
        fake.Patches().Should().BeEmpty();
        fake.Profiles.Should().HaveCount(ProfileCount, "the renamed one and the five other seeded ones");
        fake.Rules.Should().HaveCount(RuleCount - 8).And.NotContain(r => r["_sprk_fieldmappingprofile_value"]!.GetValue<string>() == id);
        fake.Requests.Should().NotContain(r => r.Uri.AbsolutePath.EndsWith("/sprk_fieldmappingrules", StringComparison.Ordinal)
            && r.Uri.Query.Contains(id, StringComparison.Ordinal), "the rules of that profile are not read");
    }

    /// <summary>Several: all are named, the one the BFF applies (the oldest) first.</summary>
    [Fact]
    public async Task SeedAsync_ThePairHasSeveralActiveProfiles_NamesThemOldestFirst()
    {
        var fake = new FakeDataverse();
        var newer = PairProfile("newer", TeamId, createdOn: "2026-06-01T00:00:00Z");
        var older = PairProfile("older", TeamId, createdOn: "2026-01-01T00:00:00Z");
        fake.Profiles.AddRange([newer, older]);

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Diagnostic.Should().Contain(
            $"the pair has another profile: {older["sprk_fieldmappingprofileid"]!.GetValue<string>()}, {newer["sprk_fieldmappingprofileid"]!.GetValue<string>()})");
    }

    /// <summary>Must not fire: an inactive profile of the pair, an active one of the opposite pair, and one with a Purpose Key do not count.</summary>
    [Theory]
    [InlineData("sprk_matter", "sprk_event", 1, null)]
    [InlineData("sprk_event", "sprk_matter", 0, null)]
    [InlineData("sprk_matter", "sprk_event", 0, "a-purpose")]
    public async Task SeedAsync_AProfileThatDoesNotApplyToThePair_TheSeedProfileIsCreated(
        string source, string target, int stateCode, string? purposeKey)
    {
        var fake = new FakeDataverse();
        fake.Profiles.Add(PairProfile("another", TeamId, source, target, stateCode, purposeKey: purposeKey));

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Posts("sprk_fieldmappingprofiles").Should().HaveCount(ProfileCount);
        fake.Rules.Should().HaveCount(RuleCount);
    }

    /// <summary>A pair lookup that fails, throws or cannot be read never reads as "none": the scope fails and nothing is created.</summary>
    [Theory]
    [InlineData("status")]
    [InlineData("throws")]
    [InlineData("timeout")]
    [InlineData("not json")]
    [InlineData("{}")]
    public async Task SeedAsync_ThePairLookupFails_FailsTheScope_NothingCreated(string how)
    {
        var fake = new FakeDataverse { PairLookupFault = how };

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("profile lookup by source and target");
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    /// <summary>Found by name: the pair is not looked up, so the path by name is as it was.</summary>
    [Fact]
    public async Task SeedAsync_EveryProfileFoundByName_LooksUpNoPair()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);
        fake.Requests.Clear();

        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        fake.Requests.Should().NotContain(r => r.Uri.Query.Contains("_sprk_sourcerecordtype_value", StringComparison.Ordinal));
    }

    private static JsonObject PairProfile(
        string name, Guid owner, string source = "sprk_matter", string target = "sprk_event", int stateCode = 0,
        string createdOn = "2026-01-01T00:00:00Z", string? purposeKey = null) => new()
        {
            ["sprk_fieldmappingprofileid"] = Guid.NewGuid().ToString("D"),
            ["sprk_name"] = name,
            ["_ownerid_value"] = owner.ToString("D"),
            ["_sprk_sourcerecordtype_value"] = RecordTypeIds[source],
            ["_sprk_targetrecordtype_value"] = RecordTypeIds[target],
            ["statecode"] = stateCode,
            ["createdon"] = createdOn,
            ["sprk_purposekey"] = purposeKey,
        };

    // ---------- T3b rule existence lookup filters on the lookup's _value form (#1318, FR-05c) ----------

    [Fact]
    public async Task SeedAsync_RuleExistenceLookup_FiltersOnTheLookupValueForm_NeverTheBareLookupName()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);
        fake.Requests.Clear();
        var profileIds = fake.Profiles.Select(p => p["sprk_fieldmappingprofileid"]!.GetValue<string>()).ToList();

        var result = await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok);
        var ruleLookups = fake.Requests
            .Where(r => r.Method == HttpMethod.Get && r.Uri.AbsolutePath.Contains("sprk_fieldmappingrules", StringComparison.Ordinal))
            .Select(r => Uri.UnescapeDataString(r.Uri.Query))
            .ToList();
        ruleLookups.Should().NotBeEmpty();
        ruleLookups.Should().OnlyContain(q => profileIds.Any(id => q.Contains($"_sprk_fieldmappingprofile_value eq {id} and ", StringComparison.Ordinal)),
            "a lookup column filters as _<name>_value eq <guid>");
        ruleLookups.Should().OnlyContain(q => !q.Contains("$filter=sprk_fieldmappingprofile eq", StringComparison.Ordinal),
            "the bare lookup name is a Dataverse 400 (#1318)");
    }

    // ---------- T4 missing recordtype_ref row -> Failed, fail-loud diagnostic ----------

    [Fact]
    public async Task SeedAsync_MissingRecordTypeRefForSource_ReturnsFailed_WithRemediationDiagnostic()
    {
        var fake = new FakeDataverse();
        fake.RecordTypes.Remove("sprk_matter");
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("sprk_recordtype_ref");
        result.Diagnostic.Should().Contain("FIELD-MAPPING-ADMIN-GUIDE.md");
        fake.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    /// <summary>#4682: a table listed twice. The seeder asks for the rows in the BFF's order, so it binds a profile to the row
    /// the BFF reads it by.</summary>
    [Fact]
    public async Task SeedAsync_ReadsTheRecordTypeRowsInTheOrderTheBffUses()
    {
        var fake = new FakeDataverse();

        await BuildSeeder(fake).SeedAsync(BuildInput(), CancellationToken.None);

        var reads = fake.Requests.Where(r => r.Uri.AbsolutePath.EndsWith("/sprk_recordtype_refs", StringComparison.Ordinal)).ToList();
        reads.Should().NotBeEmpty();
        reads.Should().OnlyContain(r => Uri.UnescapeDataString(r.Uri.Query).Contains("&$orderby=statecode asc,sprk_recordtype_refid asc"));
    }

    // ---------- T5 fail-fast on first HTTP failure ----------

    [Fact]
    public async Task SeedAsync_FirstRecordTypeLookupFails_ReturnsFailed_OnlyOneHttpCallMade()
    {
        var fake = new FakeDataverse { FailRecordTypeGet = HttpStatusCode.InternalServerError };
        var seeder = BuildSeeder(fake);

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        fake.Requests.Should().HaveCount(1, "fail-fast — the very first lookup failure aborts the invocation");
    }

    // ---------- T6 token acquisition failure ----------

    [Fact]
    public async Task SeedAsync_TokenAcquisitionFails_ReturnsFailed_NoHttpCallsMade()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, new FakeCredential(throws: true));

        var result = await seeder.SeedAsync(BuildInput(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("token acquisition");
        fake.Requests.Should().BeEmpty();
    }

    // ---------- T7 acceptance criterion: 0 active DI call sites for DeferredAppConfigSeeder ----------

    [Fact]
    public void AppConfigSeedModule_ContainsNoActiveDeferredAppConfigSeederRegistration()
    {
        var path = LocateSourceFile("AppConfigSeedModule.cs");
        var content = File.ReadAllText(path);
        content.Should().NotContain("new DeferredAppConfigSeeder(",
            "FR-16's 4-scope delivery is complete — field-mapping and chart-def now route through real seeders");
    }

    // ---------- helpers ----------

    private static AppConfigSeedInput BuildInput() => WithTeam(TeamId.ToString("D"));

    private static AppConfigSeedInput WithTeam(string? teamId) => new(CustomerId, TenantId, EnvUrl, CustomerConfigurationOwnerTeamId: teamId);

    private static DataverseWebApiFieldMappingSeeder BuildSeeder(FakeDataverse handler, FakeCredential? credential = null)
    {
        var used = credential ?? new FakeCredential();
        return new DataverseWebApiFieldMappingSeeder(
            new HttpClient(handler),
            Options.Create(new AppConfigSeedOptions { DataverseRequestTimeout = TimeSpan.FromSeconds(5) }),
            NullLogger<DataverseWebApiFieldMappingSeeder>.Instance,
            _ => used);
    }

    private static string? OwnerBindOf(string body)
        => JsonNode.Parse(body)!.AsObject().TryGetPropertyValue("ownerid@odata.bind", out var bind) ? bind?.GetValue<string>() : null;

    private static string LocateSourceFile(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName,
                "src", "server", "services", "Sprk.Provisioning.ControlPlane.Core",
                "Handlers", "AppConfigSeed", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"Could not locate {fileName} by walking up from {AppContext.BaseDirectory}.");
    }

    private sealed class FakeCredential(bool throws = false) : TokenCredential
    {
        public int Calls { get; private set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Calls++;
            return throws
                ? throw new InvalidOperationException("simulated credential chain failure")
                : new AccessToken("fake-dataverse-test-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// A small stateful Dataverse for this seeder's three tables: <c>sprk_recordtype_refs</c> (seeded from <see cref="RecordTypeIds"/>),
    /// <c>sprk_fieldmappingprofiles</c> and <c>sprk_fieldmappingrules</c>, which apply the POSTs they receive (owner from the
    /// <c>ownerid@odata.bind</c>, else the caller — the provisioning identity — as Dataverse does) and answer the seeder's
    /// find-by-name, find-by-(profile, source, target) and read-back-by-id queries.
    /// </summary>
    private sealed partial class FakeDataverse : HttpMessageHandler
    {
        /// <summary>The caller Dataverse makes the owner of a row created without an owner bind.</summary>
        public static readonly Guid ProvisioningIdentityId = Guid.Parse("0b0b0b0b-3333-4333-8333-000000000001");

        public Dictionary<string, string> RecordTypes { get; } = new(RecordTypeIds, StringComparer.Ordinal);

        public List<JsonObject> Profiles { get; } = new();

        public List<JsonObject> Rules { get; } = new();

        /// <summary>When set, a created row (of <see cref="OwnerOnCreateOf"/>, or any table) is stored with this owner whatever the POST bound.</summary>
        public Guid? OwnerOnCreate { get; set; }

        public string? OwnerOnCreateOf { get; set; }

        public HttpStatusCode? FailRecordTypeGet { get; set; }

        /// <summary>How the profile lookup by source and target goes wrong: "status", "throws", "timeout", or the body it answers.</summary>
        public string? PairLookupFault { get; set; }

        /// <summary>When set, every read-back by id of this table answers 503 (or throws, see <see cref="ReadBackThrows"/>).</summary>
        public string? FailReadBackOf { get; set; }

        public bool ReadBackThrows { get; set; }

        public List<(HttpMethod Method, Uri Uri, string? Body)> Requests { get; } = new();

        public List<(HttpMethod Method, Uri Uri, string? Body)> Posts(string entitySet)
            => Requests.Where(r => r.Method == HttpMethod.Post && r.Uri.AbsolutePath.EndsWith("/" + entitySet, StringComparison.Ordinal)).ToList();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add((request.Method, request.RequestUri!, body));

            var path = request.RequestUri!.AbsolutePath;
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            if (request.Method == HttpMethod.Get)
            {
                return Get(path, query);
            }

            if (request.Method == HttpMethod.Post)
            {
                return Post(path, body!);
            }

            if (request.Method == HttpMethod.Delete)
            {
                return Delete(path);
            }

            if (request.Method == HttpMethod.Patch)
            {
                var ifMatch = request.Headers.TryGetValues("If-Match", out var values) ? string.Join(",", values) : null;
                PatchIfMatch.Add(ifMatch);
                return Patch(path, body!, ifMatch);
            }

            throw new InvalidOperationException($"unexpected request: {request.Method} {request.RequestUri}");
        }

        /// <summary>The If-Match header of each PATCH, in order (null when absent).</summary>
        public List<string?> PatchIfMatch { get; } = new();

        /// <summary>When set, every PATCH is answered with this status and changes nothing.</summary>
        public HttpStatusCode? FailPatch { get; set; }

        /// <summary>When true, a PATCH answers 204 but the owner stays as it was (Dataverse ignored the bind).</summary>
        public bool PatchIgnoresOwner { get; set; }

        public List<(HttpMethod Method, Uri Uri, string? Body)> Patches()
            => Requests.Where(r => r.Method == HttpMethod.Patch).ToList();

        private HttpResponseMessage Patch(string path, string body, string? ifMatch)
        {
            if (FailPatch is { } status)
            {
                return Json(status, "{\"error\":{\"message\":\"patch refused\"}}");
            }

            var id = GuidInParentheses().Match(path).Groups[1].Value;
            var (rows, idColumn) = path.Contains("/sprk_fieldmappingprofiles(", StringComparison.Ordinal) ? (Profiles, "sprk_fieldmappingprofileid")
                : path.Contains("/sprk_fieldmappingrules(", StringComparison.Ordinal) ? (Rules, "sprk_fieldmappingruleid")
                : throw new InvalidOperationException($"unexpected PATCH {path}");
            var row = rows.FirstOrDefault(r => r[idColumn]!.GetValue<string>() == id);
            if (row is null)
            {
                // Without If-Match a PATCH of a missing id is an upsert that creates it; the seeder must never send one.
                return ifMatch == "*"
                    ? Json(HttpStatusCode.PreconditionFailed, "{\"error\":{\"message\":\"no row\"}}")
                    : throw new InvalidOperationException($"a PATCH without If-Match: * would create {path}");
            }

            foreach (var property in JsonNode.Parse(body)!.AsObject())
            {
                if (property.Key == "ownerid@odata.bind")
                {
                    if (!PatchIgnoresOwner)
                    {
                        row["_ownerid_value"] = GuidInParentheses().Match(property.Value!.GetValue<string>()).Groups[1].Value;
                    }
                }
                else
                {
                    row[property.Key] = property.Value?.DeepClone();
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        /// <summary>When set, every DELETE is answered with this status and removes nothing.</summary>
        public HttpStatusCode? FailDelete { get; set; }

        private HttpResponseMessage Delete(string path)
        {
            if (FailDelete is { } status)
            {
                return Json(status, "{\"error\":{\"message\":\"delete refused\"}}");
            }

            var id = GuidInParentheses().Match(path).Groups[1].Value;
            var (rows, idColumn) = path.Contains("/sprk_fieldmappingprofiles(", StringComparison.Ordinal) ? (Profiles, "sprk_fieldmappingprofileid")
                : path.Contains("/sprk_fieldmappingrules(", StringComparison.Ordinal) ? (Rules, "sprk_fieldmappingruleid")
                : throw new InvalidOperationException($"unexpected DELETE {path}");
            return rows.RemoveAll(r => r[idColumn]!.GetValue<string>() == id) > 0
                ? new HttpResponseMessage(HttpStatusCode.NoContent)
                : Json(HttpStatusCode.NotFound, "{\"error\":{\"message\":\"not found\"}}");
        }

        private HttpResponseMessage Get(string path, string query)
        {
            if (FailReadBackOf is { } failTable && path.EndsWith("/" + failTable, StringComparison.Ordinal)
                && IdFilter(failTable == "sprk_fieldmappingrules" ? "sprk_fieldmappingruleid" : "sprk_fieldmappingprofileid", query) is not null)
            {
                return ReadBackThrows
                    ? throw new HttpRequestException("connection reset")
                    : Json(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"unavailable\"}}");
            }

            if (path.EndsWith("/sprk_recordtype_refs", StringComparison.Ordinal))
            {
                if (FailRecordTypeGet is { } status)
                {
                    return Json(status, "{\"error\":{\"message\":\"boom\"}}");
                }

                var logicalName = Quoted("sprk_recordlogicalname", query);
                return Rows(RecordTypes.TryGetValue(logicalName!, out var id)
                    ? [new JsonObject { ["sprk_recordtype_refid"] = id, ["sprk_recordlogicalname"] = logicalName }]
                    : []);
            }

            if (path.EndsWith("/sprk_fieldmappingprofiles", StringComparison.Ordinal)
                && IdFilter("_sprk_sourcerecordtype_value", query) is { } pairSource)
            {
                return OfPair(pairSource, IdFilter("_sprk_targetrecordtype_value", query)!, query);
            }

            if (path.EndsWith("/sprk_fieldmappingprofiles", StringComparison.Ordinal))
            {
                return Rows(IdFilter("sprk_fieldmappingprofileid", query) is { } id
                    ? Profiles.Where(p => p["sprk_fieldmappingprofileid"]!.GetValue<string>() == id).ToList()
                    : Profiles.Where(p => p["sprk_name"]!.GetValue<string>() == Quoted("sprk_name", query)).ToList());
            }

            if (path.EndsWith("/sprk_fieldmappingrules", StringComparison.Ordinal))
            {
                if (IdFilter("sprk_fieldmappingruleid", query) is { } id)
                {
                    return Rows(Rules.Where(r => r["sprk_fieldmappingruleid"]!.GetValue<string>() == id).ToList());
                }

                var profile = IdFilter("_sprk_fieldmappingprofile_value", query);
                return Rows(Rules.Where(r =>
                    r["_sprk_fieldmappingprofile_value"]!.GetValue<string>() == profile
                    && r["sprk_sourcefield"]!.GetValue<string>() == Quoted("sprk_sourcefield", query)
                    && r["sprk_targetfield"]!.GetValue<string>() == Quoted("sprk_targetfield", query)).ToList());
            }

            throw new InvalidOperationException($"unexpected GET {path}{query}");
        }

        private HttpResponseMessage OfPair(string source, string target, string query)
        {
            switch (PairLookupFault)
            {
                case null:
                    break;
                case "status":
                    return Json(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"unavailable\"}}");
                case "throws":
                    throw new HttpRequestException("connection reset");
                case "timeout":
                    throw new TaskCanceledException("timed out");
                default:
                    return Json(HttpStatusCode.OK, PairLookupFault);
            }

            query.Should().Contain("statecode eq 0").And.EndWith("$orderby=createdon asc,sprk_fieldmappingprofileid asc", "the BFF's own order");
            return Rows(Profiles
                .Where(p => p["_sprk_sourcerecordtype_value"]!.GetValue<string>() == source
                    && p["_sprk_targetrecordtype_value"]!.GetValue<string>() == target
                    && p["statecode"]!.GetValue<int>() == 0
                    && (!query.Contains("sprk_purposekey eq null", StringComparison.Ordinal) || p["sprk_purposekey"] is null))
                .OrderBy(p => p["createdon"]!.GetValue<string>(), StringComparer.Ordinal)
                .ToList());
        }

        private HttpResponseMessage Post(string path, string body)
        {
            var source = JsonNode.Parse(body)!.AsObject();
            var table = path.EndsWith("/sprk_fieldmappingprofiles", StringComparison.Ordinal) ? "sprk_fieldmappingprofiles"
                : path.EndsWith("/sprk_fieldmappingrules", StringComparison.Ordinal) ? "sprk_fieldmappingrules"
                : throw new InvalidOperationException($"unexpected POST {path}");
            var id = Guid.NewGuid().ToString("D");
            var row = new JsonObject();
            foreach (var property in source.Where(p => !p.Key.EndsWith("@odata.bind", StringComparison.Ordinal)))
            {
                row[property.Key] = property.Value?.DeepClone();
            }

            var owner = source.TryGetPropertyValue("ownerid@odata.bind", out var bind)
                ? GuidInParentheses().Match(bind!.GetValue<string>()).Groups[1].Value
                : ProvisioningIdentityId.ToString("D");
            if (OwnerOnCreate is { } forced && (OwnerOnCreateOf is null || OwnerOnCreateOf == table))
            {
                owner = forced.ToString("D");
            }

            row["_ownerid_value"] = owner;
            if (table == "sprk_fieldmappingprofiles")
            {
                row["sprk_fieldmappingprofileid"] = id;
                row["_sprk_sourcerecordtype_value"] =
                    GuidInParentheses().Match(source["sprk_SourceRecordType@odata.bind"]!.GetValue<string>()).Groups[1].Value;
                row["_sprk_targetrecordtype_value"] =
                    GuidInParentheses().Match(source["sprk_TargetRecordType@odata.bind"]!.GetValue<string>()).Groups[1].Value;
                row["statecode"] = 0;
                row["createdon"] = "2026-12-25T00:00:00Z";
                Profiles.Add(row);
            }
            else
            {
                row["sprk_fieldmappingruleid"] = id;
                row["_sprk_fieldmappingprofile_value"] =
                    GuidInParentheses().Match(source["sprk_FieldMappingProfile@odata.bind"]!.GetValue<string>()).Groups[1].Value;
                Rules.Add(row);
            }

            return Json(HttpStatusCode.Created, row.ToJsonString());
        }

        private static string? IdFilter(string column, string query)
        {
            var match = Regex.Match(query, Regex.Escape(column) + @" eq ([0-9a-fA-F-]{36})");
            return match.Success ? match.Groups[1].Value : null;
        }

        private static string? Quoted(string column, string query)
        {
            var match = Regex.Match(query, Regex.Escape(column) + @" eq '((?:[^']|'')*)'");
            return match.Success ? match.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal) : null;
        }

        private static HttpResponseMessage Rows(IReadOnlyList<JsonObject> rows)
            => Json(HttpStatusCode.OK, new JsonObject { ["value"] = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray()) }.ToJsonString());

        private static HttpResponseMessage Json(HttpStatusCode status, string json)
            => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        [GeneratedRegex(@"\(([0-9a-fA-F-]{36})\)")]
        private static partial Regex GuidInParentheses();
    }
}
