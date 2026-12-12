// -----------------------------------------------------------------------------
// DataverseWebApiPolicySeederTests.cs
//
// #2300: H12b scope "policies" (DataverseWebApiPolicySeeder), the C# port of scripts/Apply-DoLanePolicies.ps1 with
// -CustomerBusinessUnit. Every rule has a must-fire and a must-not-fire case.
//
//   - Gates before any write: lint failure (no credential, no Dataverse call), missing / malformed owner team id, option label the live
//     column lacks, owner team re-check (absent, wrong type, default, member, unreadable -> Failed with zero writes; valid -> proceeds).
//   - Create path: request bodies (fixed ids, owner bind, sprk_enabled = PoliciesEnabledOnCreate, authored-by from WhoAmI), order (policy,
//     versions, end old versions, move the pointer), read-back (a created row must carry the owner and sprk_enabled = PoliciesEnabledOnCreate).
//   - Judge before write: every row of a policy is judged before its first write; every PATCH carries If-Match: * (never an upsert).
//   - An administrator's change wins: a retired policy, or one running a version an administrator published, gets no write and is
//     named in the result; a pointer to an absent, foreign or inactive version is Failed, never re-pointed.
//   - Re-run: in sync -> zero writes; descriptive drift -> PATCH of the differing fields only, never sprk_enabled; an existing row
//     with a foreign owner is not re-owned and is named in the result; a superseded version still open is ended.
//   - Immutable versions: every drift is Failed, and nothing is written after it.
//   - Rule domain: an existing policy row of another rule domain (Billing, Docketing, an unknown value, a value of the wrong type) is
//     Failed before any write for it; an empty, null or Ontology domain is ours (RuleDomains, the port of the BFF allowlist).
//   - Read-back mismatch, HTTP errors, token failure -> Failed.
//   - ISS-065, unevaluable rules: a NEW policy whose rule reads a table or column the stamp lacks is created DISABLED and named in the
//     result; with every column present it is created enabled; an attribute-metadata read failure other than 404 is Failed; an existing row
//     is neither read against the metadata nor written.
//   - DI: registered in H12b right after the worklist seeder.
//
// ADR-038: a real HttpClient over a hand-rolled, stateful HttpMessageHandler (an in-memory Dataverse; no Mock<HttpMessageHandler>) and a
// fake TokenCredential.
// -----------------------------------------------------------------------------

using System.Net;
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

public sealed partial class DataverseWebApiPolicySeederTests
{
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";
    private static readonly Guid TeamId = Guid.Parse("11111111-aaaa-4aaa-8aaa-111111111111");
    private static readonly Guid OtherTeamId = Guid.Parse("22222222-bbbb-4bbb-8bbb-222222222222");
    private static readonly Guid UserId = Guid.Parse("33333333-cccc-4ccc-8ccc-333333333333");

    // Policy ids of the embedded definitions.
    private static readonly Guid TaskOverdue = Guid.Parse("00000000-0000-4000-8000-000000006101");
    private static readonly Guid MatterNoBudget = PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET").PolicyId;
    private static readonly Guid CommitBudget = PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-COMMIT-BUDGET").PolicyId;

    // The two triage categories POL-COMMIT-BUDGET's rule names by id (fixed-id rows of the reference-data seed, ISS-039).
    private static readonly Guid CommitBudgetFeeChange = Guid.Parse("8b62dd84-1fbc-f111-aaaf-3833c5e9614d");
    private static readonly Guid CommitBudgetScopeChange = Guid.Parse("8d62dd84-1fbc-f111-aaaf-3833c5e9614d");

    // ======================= create path =======================

    [Fact]
    public async Task EmptyEnvironment_CreatesEveryPolicyAndVersionInOrder_ThenReadsBack()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("policies 8 created, 0 updated, 0 unchanged").And.Contain("versions 10 created, 0 updated, 0 unchanged")
            .And.Contain("ENABLED").And.Contain("never written");
        fake.Policies.Should().HaveCount(8);
        fake.Versions.Should().HaveCount(10);

        // The order of writes for the policy with three versions: policy, v1, v2, v3, end v1, end v2, then the pointer.
        var know = PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET");
        int Post(Guid id, string idColumn) => fake.Writes.FindIndex(w => w.Method == "POST" && JsonOf(w).TryGetProperty(idColumn, out var v) && v.GetString() == id.ToString("D"));
        int Patch(string table, Guid id) => fake.Writes.FindIndex(w => w.Method == "PATCH" && w.Path.EndsWith($"{table}({id:D})", StringComparison.Ordinal));
        var policyPost = Post(know.PolicyId, "sprk_policyid");
        var versionPosts = know.Versions.Select(v => Post(v.VersionId, "sprk_policyversionid")).ToList();
        var ends = know.Versions.Take(2).Select(v => Patch("sprk_policyversions", v.VersionId)).ToList();
        var pointer = Patch("sprk_policies", know.PolicyId);

        policyPost.Should().BeGreaterThanOrEqualTo(0);
        versionPosts.Should().OnlyContain(i => i > policyPost, "the policy exists before its versions").And.BeInAscendingOrder();
        ends.Should().OnlyContain(i => i > versionPosts.Max(), "an old version is ended after the new one exists");
        pointer.Should().BeGreaterThan(ends.Max(), "the pointer moves last (create version -> end old -> move pointer)");
        fake.Writes.Should().HaveCount(8 + 10 + 2 + 8, "8 policies, 10 versions, 2 ends, 8 pointers");
        fake.Writes.Count(w => w.Method == "PATCH" && w.Path.EndsWith($"sprk_policies({MatterNoBudget:D})", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task CreateBodies_CarryTheFixedIds_TheOwnerBind_EnabledOnCreate_AndTheAuthor()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);

        (await seeder.SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);

        var policyPost = fake.Writes.Single(w => w.Method == "POST" && JsonOf(w).TryGetProperty("sprk_policyid", out var id) && id.GetString() == TaskOverdue.ToString("D"));
        policyPost.Path.Should().Be("/api/data/v9.2/sprk_policies");
        var policy = JsonOf(policyPost);
        policy.GetProperty("sprk_name").GetString().Should().Be("Open task past its due date");
        policy.GetProperty("sprk_policycode").GetString().Should().Be("POL-TASK-OVERDUE");
        policy.GetProperty("sprk_shortname").GetString().Should().Be("Overdue task");
        policy.GetProperty("sprk_priority").GetInt32().Should().Be(500);
        policy.GetProperty("sprk_countstowardsuppression").GetBoolean().Should().BeTrue();
        policy.GetProperty("sprk_enabled").GetBoolean().Should().BeTrue("a new stamp's policies are created enabled so the Worklist works without a manual step");
        DataverseWebApiPolicySeeder.PoliciesEnabledOnCreate.Should().BeTrue("the single constant carries the default (owner decision 2026-11-30: on by default)");
        policy.GetProperty("ownerid@odata.bind").GetString().Should().Be($"/teams({TeamId:D})");
        policy.GetProperty("sprk_lane").GetInt32().Should().Be(fake.Options["sprk_policy.sprk_lane"]["Do"]);
        policy.GetProperty("sprk_worktype").GetInt32().Should().Be(fake.Options["sprk_policy.sprk_worktype"]["Finish or reschedule"]);
        policy.EnumerateObject().Select(p => p.Name).Should().NotContain("sprk_currentversion").And.NotContain("sprk_CurrentVersion@odata.bind");

        var version = PolicyDefinition.Embedded[0].Policies[0].Versions[0];
        var versionPost = fake.Writes.Single(w => w.Method == "POST" && JsonOf(w).TryGetProperty("sprk_policyversionid", out var id) && id.GetString() == version.VersionId.ToString("D"));
        versionPost.Path.Should().Be("/api/data/v9.2/sprk_policyversions");
        var body = JsonOf(versionPost);
        body.GetProperty("sprk_name").GetString().Should().Be("POL-TASK-OVERDUE v1");
        body.GetProperty("sprk_Policy@odata.bind").GetString().Should().Be($"/sprk_policies({TaskOverdue:D})");
        body.GetProperty("sprk_versionnumber").GetInt32().Should().Be(1);
        body.GetProperty("sprk_ruletype").GetInt32().Should().Be(fake.Options["sprk_policyversion.sprk_ruletype"]["Existence"]);
        body.GetProperty("sprk_rulebody").GetString().Should().Be(version.RuleBodyCompact).And.NotContain("\n");
        body.GetProperty("sprk_decisionplan").GetString().Should().Be(version.DecisionPlanCompact);
        body.GetProperty("sprk_shortheadline").GetString().Should().Be(version.ShortHeadline);
        body.GetProperty("sprk_messagetemplate").GetString().Should().Be(version.MessageTemplate);
        body.GetProperty("sprk_proposedaction").GetString().Should().Be(version.ProposedAction);
        body.GetProperty("sprk_inforcefrom").GetString().Should().Be("2026-10-14T00:00:00Z");
        body.GetProperty("ownerid@odata.bind").GetString().Should().Be($"/teams({TeamId:D})");
        body.GetProperty("sprk_AuthoredBy@odata.bind").GetString().Should().Be($"/systemusers({UserId:D})");
        fake.Requests.Count(r => r.Path.EndsWith("/WhoAmI", StringComparison.Ordinal)).Should().Be(1, "WhoAmI is read once");
        fake.Requests.Should().OnlyContain(r => r.Authorization == "Bearer fake-token");
    }

    [Fact]
    public async Task IntakePolicies_AreCreatedWithTheReviewIntakeRequestsWorkType()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);

        (await seeder.SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);

        // spaarke-intake-pipeline-r1 task 019 gave both intake policies this work type (config/intake-approval.policies.json).
        var intake = EmbeddedDefinition("intake-approval.policies.json").Policies;
        intake.Should().HaveCount(2).And.OnlyContain(p => p.WorkType == "Review intake requests");
        var expected = fake.Options["sprk_policy.sprk_worktype"]["Review intake requests"];
        foreach (var policy in intake)
        {
            var post = PolicyPost(fake, policy.PolicyId);
            post.GetProperty("sprk_worktype").GetInt32().Should().Be(expected, policy.Code);
        }
    }

    [Fact]
    public async Task APolicyWithNoWorkType_IsCreatedWithANullWorkType()
    {
        // The intake kind still allows a policy with no work type (it shows under Other); no embedded policy has one now,
        // so the intake definition is copied without its work types.
        var json = JsonNode.Parse(EmbeddedJson("intake-approval.policies.json"))!.AsObject();
        foreach (var policy in json["policies"]!.AsArray())
        {
            policy!["workType"] = null;
        }

        var definition = PolicyDefinition.FromJson("intake-approval.policies.json", json.ToJsonString());
        definition.Policies.Should().NotBeEmpty().And.OnlyContain(p => p.WorkType == null);
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _, definitions: () => [definition]);

        (await seeder.SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);

        foreach (var policy in definition.Policies)
        {
            PolicyPost(fake, policy.PolicyId).GetProperty("sprk_worktype").ValueKind.Should().Be(JsonValueKind.Null, policy.Code);
            fake.Policies[policy.PolicyId]["sprk_worktype"].Should().BeNull(policy.Code);
        }
    }

    private static PolicyDefinition EmbeddedDefinition(string fileName)
        => PolicyDefinition.Embedded[PolicyDefinition.EmbeddedFiles.ToList().FindIndex(f => f.FileName == fileName)];

    private static string EmbeddedJson(string fileName)
    {
        var resource = PolicyDefinition.EmbeddedFiles.Single(f => f.FileName == fileName).ResourceName;
        using var stream = typeof(PolicyDefinition).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static JsonElement PolicyPost(FakeDataverse fake, Guid policyId)
        => JsonOf(fake.Writes.Single(w => w.Method == "POST" && JsonOf(w).TryGetProperty("sprk_policyid", out var id) && id.GetString() == policyId.ToString("D")));

    // ======================= re-run: in sync, drift, ownership =======================

    [Fact]
    public async Task SecondRun_InSync_WritesNothing_AnExistingDisabledRowStaysDisabled()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        (await seeder.SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);
        foreach (var row in fake.Policies.Values)
        {
            row["sprk_enabled"] = false;   // an administrator turned them off
        }

        fake.Requests.Clear();
        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("policies 0 created, 0 updated, 8 unchanged").And.Contain("versions 0 created, 0 updated, 10 unchanged");
        fake.Writes.Should().BeEmpty();
        fake.Policies.Values.Should().OnlyContain(r => !r["sprk_enabled"]!.GetValue<bool>(), "the seed never writes sprk_enabled on an existing row");
        fake.Requests.Should().NotContain(r => r.Body != null && r.Body.Contains("sprk_enabled"));
    }

    [Fact]
    public async Task DescriptiveDrift_PatchesOnlyTheDifferingFields_NeverEnabled_NeverTheOwner()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        fake.Policies[TaskOverdue]["sprk_priority"] = 100;
        fake.Policies[TaskOverdue]["sprk_name"] = "Renamed by hand";
        fake.Policies[TaskOverdue]["sprk_enabled"] = false;
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("policies 0 created, 1 updated, 7 unchanged");
        var patch = fake.Writes.Should().ContainSingle().Which;
        patch.Method.Should().Be("PATCH");
        patch.Path.Should().Be($"/api/data/v9.2/sprk_policies({TaskOverdue:D})");
        JsonOf(patch).EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("sprk_name", "sprk_priority");
        JsonOf(patch).GetProperty("sprk_priority").GetInt32().Should().Be(500);
        fake.Policies[TaskOverdue]["sprk_enabled"]!.GetValue<bool>().Should().BeFalse("an administrator's off switch is never flipped back on");
    }

    [Theory]
    [InlineData("sprk_shortname", "x")]
    [InlineData("sprk_lane", 12345)]
    [InlineData("sprk_subjecttype", 12345)]
    [InlineData("sprk_worktype", 12345)]
    [InlineData("sprk_severity", 12345)]
    [InlineData("sprk_countstowardsuppression", false)]
    public async Task EachManagedDescriptiveField_DriftIsPatchedBack(string column, object live)
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        fake.Policies[TaskOverdue][column] = JsonSerializer.SerializeToNode(live);
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        JsonOf(fake.Writes.Should().ContainSingle().Which).EnumerateObject().Select(p => p.Name).Should().Equal(column);
    }

    [Fact]
    public async Task PolicyCodeDrift_FailsBeforeWriting_TheCodeIsNeverRewritten()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        fake.Policies[TaskOverdue]["sprk_policycode"] = "POL-OTHER";
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("sprk_policycode").And.Contain("never rewritten");
        fake.Writes.Should().BeEmpty();
    }

    // ======================= rule domain (sprk_policy is shared by the rule domains) =======================

    [Theory]
    [InlineData(100000000, "100000000 (Billing)")]
    [InlineData(100000002, "100000002 (Docketing)")]
    [InlineData(7, "7 (not a known sprk_policydomain value)")]
    [InlineData("100000001", "\"100000001\" (a JSON String")]
    public async Task ExistingRowOfAnotherRuleDomain_FailsBeforeAnyWrite_NamingTheCodeAndTheDomain(object domain, string expectedDomain)
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var policy = PolicyDefinition.Embedded[0].Policies[0];
        fake.Policies[TaskOverdue][RuleDomains.PolicyDomainColumn] = JsonSerializer.SerializeToNode(domain);
        // Work an Ontology row would get: a descriptive drift (PATCH), a missing version (POST) and a pointer behind (PATCH).
        fake.Policies[TaskOverdue]["sprk_priority"] = 100;
        fake.Policies[TaskOverdue]["_sprk_currentversion_value"] = null;
        fake.Versions.Remove(policy.Versions[0].VersionId);
        RuleDomains.IsOntologyPolicy(ElementOf(fake.Policies[TaskOverdue])).Should().BeFalse("the fixture row belongs to another rule domain");
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("POL-TASK-OVERDUE").And.Contain(TaskOverdue.ToString("D")).And.Contain(expectedDomain)
            .And.Contain("not an Ontology policy").And.Contain("an administrator must resolve").And.Contain("Nothing was written for this policy");
        fake.Writes.Should().BeEmpty("another domain's row is never patched, given versions, ended or re-pointed");
        fake.Policies[TaskOverdue]["sprk_priority"]!.GetValue<int>().Should().Be(100);
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("null")]
    [InlineData("ontology")]
    public async Task ExistingRowWithAnEmptyOrOntologyDomain_IsAnOntologyPolicy_AndIsSeeded(string domain)
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var row = fake.Policies[TaskOverdue];
        switch (domain)
        {
            case "absent": row.Remove(RuleDomains.PolicyDomainColumn); break;
            case "null": row[RuleDomains.PolicyDomainColumn] = null; break;
            default: row[RuleDomains.PolicyDomainColumn] = RuleDomains.PolicyDomainOntology; break;
        }

        row["sprk_priority"] = 100;
        RuleDomains.IsOntologyPolicy(ElementOf(row)).Should().BeTrue("an empty domain reads as Ontology");
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        var patch = fake.Writes.Should().ContainSingle().Which;
        patch.Path.Should().Be($"/api/data/v9.2/sprk_policies({TaskOverdue:D})");
        JsonOf(patch).EnumerateObject().Select(p => p.Name).Should().Equal("sprk_priority");
    }

    [Fact]
    public async Task PolicyRead_SelectsTheRuleDomain()
    {
        var fake = new FakeDataverse();

        (await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);

        fake.Requests.Where(r => r.Method == "GET" && r.Path.EndsWith("/sprk_policies", StringComparison.Ordinal))
            .Should().NotBeEmpty().And.OnlyContain(r => r.Query.Contains("$select=") && r.Query.Contains(RuleDomains.PolicyDomainColumn));
    }

    [Fact]
    public async Task ExistingRowsWithAForeignOwner_AreNotReOwned_AndAreNamedInTheResult()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        fake.Policies[TaskOverdue]["_ownerid_value"] = OtherTeamId.ToString("D");
        var versionId = PolicyDefinition.Embedded[0].Policies[0].Versions[0].VersionId;
        fake.Versions[versionId]["_ownerid_value"] = OtherTeamId.ToString("D");
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, "a different owner is reported, not a failure");
        result.Diagnostic.Should().Contain("not re-owned").And.Contain("policy POL-TASK-OVERDUE").And.Contain("POL-TASK-OVERDUE v1");
        fake.Writes.Should().BeEmpty();
        fake.Policies[TaskOverdue]["_ownerid_value"]!.GetValue<string>().Should().Be(OtherTeamId.ToString("D"));
    }

    [Fact]
    public async Task CreatedRowThatDoesNotCarryTheOwner_FailsTheReadBack()
    {
        var fake = new FakeDataverse { DropOwnerBind = true };
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("read-back does not match").And.Contain("ownerid");
    }

    [Fact]
    public async Task SupersededVersionStillOpen_IsEnded_WithTheNextVersionsInForceFrom_ThenNothingElse()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var know = PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET");
        fake.Versions[know.Versions[0].VersionId]["sprk_inforceto"] = null;
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("versions 0 created, 1 updated, 9 unchanged");
        var patch = fake.Writes.Should().ContainSingle().Which;
        patch.Path.Should().Be($"/api/data/v9.2/sprk_policyversions({know.Versions[0].VersionId:D})");
        JsonOf(patch).EnumerateObject().Select(p => p.Name).Should().Equal("sprk_inforceto");
        JsonOf(patch).GetProperty("sprk_inforceto").GetString().Should().Be(know.Versions[1].InForceFrom);
    }

    [Fact]
    public async Task PointerBehindTheCurrentVersion_IsMovedLast_AfterTheNewVersionAndTheEnds()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var know = PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET");
        // The environment is at v2: v3 does not exist yet, v2 is open, the pointer is on v2.
        fake.Versions.Remove(know.Versions[2].VersionId);
        fake.Versions[know.Versions[1].VersionId]["sprk_inforceto"] = null;
        fake.Policies[MatterNoBudget]["_sprk_currentversion_value"] = know.Versions[1].VersionId.ToString("D");
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Select(w => $"{w.Method} {w.Path.Replace("/api/data/v9.2/", string.Empty, StringComparison.Ordinal)}").Should().Equal(
            "POST sprk_policyversions",
            $"PATCH sprk_policyversions({know.Versions[1].VersionId:D})",
            $"PATCH sprk_policies({MatterNoBudget:D})");
        JsonOf(fake.Writes[2]).GetProperty("sprk_CurrentVersion@odata.bind").GetString().Should().Be($"/sprk_policyversions({know.Versions[2].VersionId:D})");
        result.Diagnostic.Should().Contain("policies 0 created, 1 updated, 7 unchanged").And.Contain("versions 1 created, 1 updated, 8 unchanged");
    }

    [Theory]
    [InlineData("otherEnd")]
    [InlineData("endOnCurrent")]
    public async Task AnEndThatIsNotTheExpectedOne_FailsAndNothingIsWritten(string kind)
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var know = PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET");
        if (kind == "otherEnd")
        {
            fake.Versions[know.Versions[0].VersionId]["sprk_inforceto"] = "2026-12-31T00:00:00Z";
        }
        else
        {
            fake.Versions[know.Versions[2].VersionId]["sprk_inforceto"] = "2026-12-31T00:00:00Z";
        }

        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("sprk_inforceto");
        fake.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEndWrittenAsAnotherFormatOfTheSameInstant_IsNotDrift()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var know = PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET");
        fake.Versions[know.Versions[0].VersionId]["sprk_inforceto"] = "2026-10-22T00:00:00.0000000Z";
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().BeEmpty();
    }

    // ======================= immutable versions =======================

    public static TheoryData<string> ImmutableDrift() => new()
    {
        "sprk_rulebody", "sprk_decisionplan", "sprk_messagetemplate", "sprk_shortheadline", "sprk_proposedaction",
        "sprk_ruletype", "sprk_versionnumber", "_sprk_policy_value", "statecode",
    };

    [Theory]
    [MemberData(nameof(ImmutableDrift))]
    public async Task VersionDrift_FailsAsImmutable_AndNothingIsWrittenAfterIt(string column)
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var versions = PolicyDefinition.Embedded[0].Policies.Select(p => p.Versions[0]).ToList();
        // The second do-lane policy's version drifts; the third policy and its version were never created.
        object changed = column switch
        {
            "sprk_rulebody" => "{\"type\":\"Existence\",\"subject\":\"sprk_event\",\"all\":[]}",
            "sprk_decisionplan" => "{\"actions\":[\"mark-complete\"],\"nextSteps\":[]}",
            "sprk_ruletype" => 12345,
            "sprk_versionnumber" => 7,
            "_sprk_policy_value" => OtherTeamId.ToString("D"),
            "statecode" => 1,
            _ => "changed by hand",
        };
        fake.Versions[versions[1].VersionId][column] = JsonSerializer.SerializeToNode(changed);
        fake.Versions.Remove(versions[2].VersionId);
        fake.Policies.Remove(PolicyDefinition.Embedded[0].Policies[2].PolicyId);
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("immutable").And.Contain("POL-TASK-DUESOON v1").And.Contain(column.TrimStart('_').Replace("_value", string.Empty, StringComparison.Ordinal));
        fake.Writes.Should().BeEmpty("the failing version is reached before the absent third policy, which is never created");
    }

    [Fact]
    public async Task VersionRuleBody_WithADifferentFormatAndKeyOrder_IsNotDrift()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var version = PolicyDefinition.Embedded[0].Policies[0].Versions[0];
        var parsed = JsonNode.Parse(version.RuleBodyCompact)!.AsObject();
        var reordered = new JsonObject();
        foreach (var property in parsed.Reverse())
        {
            reordered[property.Key] = property.Value?.DeepClone();
        }

        fake.Versions[version.VersionId]["sprk_rulebody"] = reordered.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        fake.Versions[version.VersionId]["sprk_decisionplan"] = "  " + version.DecisionPlanCompact + "\r\n";
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().BeEmpty();
    }

    // ======================= gates before any write =======================

    [Fact]
    public async Task DefinitionFailsLint_CallsNeitherTheCredentialNorDataverse()
    {
        var fake = new FakeDataverse();
        var broken = PolicyDefinition.FromJson("do-lane.policies.json", "{\"_version\":\"1.0\",\"kind\":\"do-lane-policies\"}");
        var seeder = BuildSeeder(fake, out var credential, definitions: () => [broken]);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("failed their lint").And.Contain("config/do-lane.policies.json").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
        credential.Calls.Should().Be(0);
    }

    [Fact]
    public async Task OneBadDefinitionOfThree_FailsTheWholeSeed_BeforeAnythingIsRead()
    {
        var fake = new FakeDataverse();
        var bad = PolicyDefinition.FromJson("know-promotion.policies.json", "[]");
        var seeder = BuildSeeder(fake, out _, definitions: () => [PolicyDefinition.Embedded[0], bad, PolicyDefinition.Embedded[2]]);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        fake.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task OwnerTeamIdMissingOrMalformed_FailsWithoutCallingAnything(string? teamId)
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out var credential);

        var result = await seeder.SeedAsync(Input(teamId), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("RestrictedContentOwnerTeamId").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
        credential.Calls.Should().Be(0);
    }

    public static TheoryData<string, string> OwnerTeamRejections() => new()
    {
        { "absent", "does not exist" },
        { "userOwnedType", "not an Owner team (teamtype 1)" },
        { "accessType", "not an Owner team (teamtype 2)" },
        { "teamtypeUnreadable", "not an Owner team (teamtype unreadable)" },
        { "defaultTeam", "default team" },
        { "isdefaultUnreadable", "isdefault could not be read" },
        { "member", "has a member" },
        { "teamReadFails", "GET /api/data/v9.2/teams returned 500" },
        { "membersReadFails", "GET /api/data/v9.2/teammemberships returned 503" },
        { "teamResponseWithoutValue", "returned no value array" },
    };

    [Theory]
    [MemberData(nameof(OwnerTeamRejections))]
    public async Task OwnerTeamRecheck_RejectsAnythingButAMemberlessNonDefaultOwnerTeam_WithZeroWrites(string scenario, string expected)
    {
        var fake = new FakeDataverse();
        switch (scenario)
        {
            case "absent": fake.Team = null; break;
            case "userOwnedType": fake.Team!["teamtype"] = 1; break;
            case "accessType": fake.Team!["teamtype"] = 2; break;
            case "teamtypeUnreadable": fake.Team!.Remove("teamtype"); break;
            case "defaultTeam": fake.Team!["isdefault"] = true; break;
            case "isdefaultUnreadable": fake.Team!.Remove("isdefault"); break;
            case "member": fake.Members = 1; break;
            case "teamReadFails": fake.FailGets["/teams"] = HttpStatusCode.InternalServerError; break;
            case "membersReadFails": fake.FailGets["/teammemberships"] = HttpStatusCode.ServiceUnavailable; break;
            case "teamResponseWithoutValue": fake.RawGets["/teams"] = "{\"@odata.context\":\"x\"}"; break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain(expected);
        fake.Writes.Should().BeEmpty();
        fake.Requests.Should().NotContain(r => r.Path.Contains("sprk_policies") || r.Path.Contains("sprk_policyversions"), "the team is judged before any policy row is read");
    }

    [Fact]
    public async Task OwnerTeamRecheck_ValidTeam_ProceedsAndIsQueriedByIdWithAMemberReadLimit()
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Requests.Should().Contain(r => r.Path.EndsWith("/teams", StringComparison.Ordinal) && r.Query.Contains($"teamid eq {TeamId:D}"));
        fake.Requests.Should().Contain(r => r.Path.EndsWith("/teammemberships", StringComparison.Ordinal) && r.Query.Contains($"teamid eq {TeamId:D}") && r.Query.Contains("$top=5"));
    }

    [Theory]
    [InlineData("sprk_policy.sprk_lane", "Decide")]
    [InlineData("sprk_policy.sprk_subjecttype", "Event")]
    [InlineData("sprk_policy.sprk_worktype", "Coming due")]
    [InlineData("sprk_policy.sprk_severity", "Warning")]
    [InlineData("sprk_policyversion.sprk_ruletype", "Existence")]
    public async Task OptionLabelTheLiveColumnLacks_FailsClosedBeforeAnyWrite(string column, string label)
    {
        var fake = new FakeDataverse();
        fake.Options[column].Remove(label);

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain($"'{label}' is not on the live column").And.Contain(column.Split('.')[1]).And.Contain("Nothing was written");
        fake.Writes.Should().BeEmpty();
        fake.Requests.Should().NotContain(r => r.Path.Contains("/teams"), "labels are judged before the team is read");
    }

    [Fact]
    public async Task OptionLabels_AreMatchedIgnoringCase_LikeTheScriptsHashtable()
    {
        var fake = new FakeDataverse();
        var lane = fake.Options["sprk_policy.sprk_lane"];
        var value = lane["Do"];
        lane.Remove("Do");
        lane["DO"] = value;

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
    }

    [Fact]
    public async Task OptionMetadataReadFails_FailsBeforeAnyWrite()
    {
        var fake = new FakeDataverse();
        fake.FailGets["PicklistAttributeMetadata"] = HttpStatusCode.Forbidden;

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("403");
        fake.Writes.Should().BeEmpty();
    }

    // ======================= HTTP and token failures =======================

    [Fact]
    public async Task TokenFails_FailsWithoutCallingDataverse()
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake, out _, throwingCredential: true).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("token acquisition");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task PolicyPostRefused_FailsAndWritesNothingMore()
    {
        var fake = new FakeDataverse { FailWriteStatus = HttpStatusCode.Forbidden };

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("POST").And.Contain("sprk_policies").And.Contain("403");
        fake.Writes.Should().ContainSingle("the first refused write stops the run");
    }

    [Fact]
    public async Task PolicyRowReadFails_FailsWithoutWriting()
    {
        var fake = new FakeDataverse();
        fake.FailGets["/sprk_policies"] = HttpStatusCode.InternalServerError;

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("500");
        fake.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task WhoAmIWithoutAUserId_FailsBeforeAnyWrite()
    {
        var fake = new FakeDataverse();
        fake.RawGets["/WhoAmI"] = "{}";

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("WhoAmI");
        fake.Writes.Should().BeEmpty("the versions' author is read before the policy's first write, so not even the policy row is written");
    }

    [Fact]
    public async Task ReadBackDoesNotMatch_Fails_WhenThePointerWriteWasAcceptedButIgnored()
    {
        var fake = new FakeDataverse { SwallowPatchesContaining = "sprk_CurrentVersion@odata.bind" };

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("read-back does not match").And.Contain("sprk_currentversion").And.Contain("A resume writes it again");
    }

    [Fact]
    public async Task ResumeAfterAFailure_FinishesTheWork_WithoutRewritingWhatExists()
    {
        var fake = new FakeDataverse { SwallowPatchesContaining = "sprk_CurrentVersion@odata.bind" };
        var seeder = BuildSeeder(fake, out _);
        (await seeder.SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Failed);
        fake.SwallowPatchesContaining = null;
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().OnlyContain(w => w.Method == "PATCH" && w.Body!.Contains("sprk_CurrentVersion@odata.bind"));
        fake.Writes.Should().HaveCount(8, "one pointer per policy, no creates");
    }

    // ======================= judge before write; If-Match; created rows =======================

    [Fact]
    public async Task CurrentVersionEnded_PointerEmpty_PriorityDrifted_FailsWithZeroWrites()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var version = PolicyDefinition.Embedded[0].Policies[0].Versions[0];
        fake.Versions[version.VersionId]["sprk_inforceto"] = "2026-12-01T00:00:00Z";   // the current version ended
        fake.Policies[TaskOverdue]["_sprk_currentversion_value"] = null;
        fake.Policies[TaskOverdue]["sprk_priority"] = 100;
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("POL-TASK-OVERDUE v1").And.Contain("sprk_inforceto").And.Contain("Nothing was written for this policy");
        fake.Writes.Should().BeEmpty("every row of the policy is judged before its first write, so the priority PATCH never goes out");
        fake.Policies[TaskOverdue]["sprk_priority"]!.GetValue<int>().Should().Be(100);
    }

    [Fact]
    public async Task EveryPatch_CarriesIfMatchStar_AndNoPostDoes()
    {
        var fake = new FakeDataverse();

        (await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);

        fake.Writes.Where(w => w.Method == "PATCH").Should().NotBeEmpty().And.OnlyContain(w => w.IfMatch == "*", "a PATCH is an update only, never an upsert");
        fake.Writes.Where(w => w.Method == "POST").Should().NotBeEmpty().And.OnlyContain(w => w.IfMatch == null);
    }

    [Fact]
    public async Task ARowDeletedAfterTheRead_IsNotRecreatedByThePatch_AndTheSeedFails()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        fake.Policies[TaskOverdue]["sprk_priority"] = 100;
        fake.DeleteBeforePatch = TaskOverdue;
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("PATCH").And.Contain("412");
        fake.Policies.Should().NotContainKey(TaskOverdue, "If-Match: * makes the PATCH an update only, so the deleted row is not re-created");
    }

    [Fact]
    public async Task ACreatedPolicyThatDoesNotReadBackEnabled_FailsTheReadBack()
    {
        var fake = new FakeDataverse { EnabledOnCreateOverride = !DataverseWebApiPolicySeeder.PoliciesEnabledOnCreate };

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("read-back does not match").And.Contain("sprk_enabled").And.Contain("a row this run created");
    }

    [Fact]
    public async Task AnExistingDisabledPolicy_IsNotHeldToTheCreateDefault_OnReadBack()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        fake.Policies[TaskOverdue]["sprk_enabled"] = false;
        fake.Versions.Remove(PolicyDefinition.Embedded[0].Policies[0].Versions[0].VersionId);   // a write happens for this policy, so it is read back

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Policies[TaskOverdue]["sprk_enabled"]!.GetValue<bool>().Should().BeFalse();
    }

    // ======================= an administrator's change wins over the seed =======================

    [Fact]
    public async Task AdministratorPublishedVersion_SeedWritesNothing_NamesIt_AndAResumeIsOk()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var adminVersion = PublishAsAdministrator(fake, PolicyDefinition.Embedded[0].Policies[0], "2026-12-01T00:00:00Z");
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().BeEmpty("no pointer move, no end, no column patch for a policy an administrator published");
        result.Diagnostic.Should().Contain($"policy POL-TASK-OVERDUE runs version {adminVersion:D}, published by an administrator; left as is")
            .And.Contain("1 left as an administrator changed them");
        fake.Policies[TaskOverdue]["_sprk_currentversion_value"]!.GetValue<string>().Should().Be(adminVersion.ToString("D"));

        fake.Requests.Clear();
        var resume = await seeder.SeedAsync(Input(), CancellationToken.None);
        resume.Status.Should().Be(AppConfigSeederStatus.Ok, resume.Diagnostic);
        fake.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AdministratorPublishedVersion_ManagedColumnsAreNotPatchedBack()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        PublishAsAdministrator(fake, PolicyDefinition.Embedded[0].Policies[0], "2026-12-01T00:00:00Z");
        fake.Policies[TaskOverdue]["sprk_priority"] = 100;
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("immutable")]
    [InlineData("earlierEnd")]
    [InlineData("absentVersion")]
    public async Task AdministratorPublishedVersion_StillJudgesTheDefinitionsVersions_WithZeroWrites(string broken)
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var know = PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET");
        PublishAsAdministrator(fake, know, "2026-12-01T00:00:00Z");
        switch (broken)
        {
            case "immutable": fake.Versions[know.Versions[1].VersionId]["sprk_messagetemplate"] = "edited"; break;
            case "earlierEnd": fake.Versions[know.Versions[0].VersionId]["sprk_inforceto"] = null; break;
            default: fake.Versions.Remove(know.Versions[0].VersionId); break;
        }

        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("POL-MATTER-NOBUDGET").And.Contain("Nothing was written for this policy");
        fake.Writes.Should().BeEmpty("a policy an administrator published is never written, so a broken definition version is a failure, not a repair");
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("anotherPolicy")]
    [InlineData("inactive")]
    [InlineData("ended")]
    public async Task APointerToAVersionThatIsNotAnAdministratorsPublish_FailsWithZeroWrites(string kind)
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        var adminVersion = PublishAsAdministrator(fake, PolicyDefinition.Embedded[0].Policies[0], "2026-12-01T00:00:00Z");
        switch (kind)
        {
            case "absent": fake.Versions.Remove(adminVersion); break;
            case "anotherPolicy": fake.Versions[adminVersion]["_sprk_policy_value"] = MatterNoBudget.ToString("D"); break;
            case "ended": fake.Versions[adminVersion]["sprk_inforceto"] = "2026-12-15T00:00:00Z"; break;   // the nightly job refuses an ended current version
            default: fake.Versions[adminVersion]["statecode"] = 1; break;
        }

        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("POL-TASK-OVERDUE").And.Contain(adminVersion.ToString("D")).And.Contain("not a version of the definition");
        fake.Writes.Should().BeEmpty("a broken pointer is never re-pointed over");
    }

    [Fact]
    public async Task RetiredPolicy_SeedWritesNothing_NamesIt_AndAResumeIsOk()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        fake.Policies[TaskOverdue]["statecode"] = 1;
        fake.Policies[TaskOverdue]["sprk_priority"] = 100;
        fake.Policies[TaskOverdue]["_sprk_currentversion_value"] = null;
        fake.Versions.Remove(PolicyDefinition.Embedded[0].Policies[0].Versions[0].VersionId);
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("policy POL-TASK-OVERDUE was retired by an administrator; left as is")
            .And.Contain("policies 0 created, 0 updated, 7 unchanged, 1 left as an administrator changed them");
        fake.Writes.Should().BeEmpty("a retired policy gets no write: no PATCH, no version, no end, no pointer");
        fake.Requests.Should().NotContain(r => r.Path.EndsWith("/sprk_policyversions", StringComparison.Ordinal)
            && r.Query.Contains(PolicyDefinition.Embedded[0].Policies[0].Versions[0].VersionId.ToString("D")), "a retired policy's versions are not judged");

        fake.Requests.Clear();
        (await seeder.SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);
        fake.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task PolicyRowWithoutItsStatecode_FailsWithZeroWrites()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);
        await seeder.SeedAsync(Input(), CancellationToken.None);
        fake.Policies[TaskOverdue].Remove("statecode");
        fake.Policies[TaskOverdue]["sprk_priority"] = 100;
        fake.Requests.Clear();

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("statecode");
        fake.Writes.Should().BeEmpty();
    }

    /// <summary>
    /// What the product's publish route does to a policy (OntologyAdminAuthoringService.PublishVersionAsync): a new active version bound to
    /// the policy, the current version ended at its inForceFrom, the pointer moved. Returns the new version's id.
    /// </summary>
    private static Guid PublishAsAdministrator(FakeDataverse fake, PolicyEntry policy, string inForceFrom)
    {
        var id = Guid.NewGuid();
        fake.Versions[id] = new JsonObject
        {
            ["sprk_policyversionid"] = id.ToString("D"),
            ["sprk_name"] = $"{policy.Code} v{policy.Current.VersionNumber + 1}",
            ["_sprk_policy_value"] = policy.PolicyId.ToString("D"),
            ["sprk_versionnumber"] = policy.Current.VersionNumber + 1,
            ["sprk_rulebody"] = "{\"type\":\"Existence\"}",
            ["sprk_inforcefrom"] = inForceFrom,
            ["sprk_inforceto"] = null,
            ["statecode"] = 0,
            ["_ownerid_value"] = UserId.ToString("D"),
        };
        fake.Versions[policy.Current.VersionId]["sprk_inforceto"] = inForceFrom;
        fake.Policies[policy.PolicyId]["_sprk_currentversion_value"] = id.ToString("D");
        return id;
    }

    // ======================= ISS-065: a rule the stamp cannot evaluate is created disabled =======================

    private static readonly Guid IntakeTriage = EmbeddedDefinition("intake-approval.policies.json").Policies.Single(p => p.Code == "POL-INTAKE-TRIAGE").PolicyId;
    private static readonly Guid IntakeApproval = EmbeddedDefinition("intake-approval.policies.json").Policies.Single(p => p.Code == "POL-INTAKE-APPROVAL").PolicyId;

    [Fact]
    public async Task AMissingColumn_CreatesThePolicyDisabled_AndNamesIt()
    {
        var fake = new FakeDataverse();
        fake.MissingColumns.Add("sprk_servicerequest.sprk_intakestage");
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("POL-INTAKE-TRIAGE created disabled: sprk_servicerequest.sprk_intakestage missing")
            .And.Contain("POL-INTAKE-APPROVAL created disabled: sprk_servicerequest.sprk_intakestage missing")
            .And.Contain("DISABLED");
        PolicyPost(fake, IntakeTriage).GetProperty("sprk_enabled").GetBoolean().Should().BeFalse();
        PolicyPost(fake, IntakeApproval).GetProperty("sprk_enabled").GetBoolean().Should().BeFalse();
        fake.Policies[IntakeTriage]["sprk_enabled"]!.GetValue<bool>().Should().BeFalse();
        // Only the unevaluable policies are disabled; the rest stay on by default.
        PolicyPost(fake, TaskOverdue).GetProperty("sprk_enabled").GetBoolean().Should().BeTrue();
        PolicyPost(fake, MatterNoBudget).GetProperty("sprk_enabled").GetBoolean().Should().BeTrue();
        // The policy and its versions are still created (an administrator enables it once the column exists).
        fake.Policies.Should().HaveCount(8);
        fake.Versions.Should().HaveCount(10);
    }

    [Fact]
    public async Task AMissingTable_OrAMissingJoinOrFilterColumn_OfAClause_CreatesThePolicyDisabled()
    {
        var fake = new FakeDataverse();
        fake.MissingTables.Add("sprk_servicerequest");        // the subject table: 404
        fake.MissingColumns.Add("sprk_budget.sprk_matter");   // the notExists clause's join path
        fake.MissingColumns.Add("sprk_event.sprk_duedate");   // a `when` column of the subject
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain("POL-INTAKE-TRIAGE created disabled: sprk_servicerequest missing")
            .And.Contain("POL-MATTER-NOBUDGET created disabled: sprk_budget.sprk_matter missing")
            .And.Contain("POL-TASK-OVERDUE created disabled: sprk_event.sprk_duedate missing")
            .And.Contain("POL-TASK-DUESOON created disabled: sprk_event.sprk_duedate missing");
        var disabled = new[] { IntakeTriage, IntakeApproval, MatterNoBudget, TaskOverdue }.Concat(
            EmbeddedDefinition("do-lane.policies.json").Policies.Where(p => p.Code == "POL-TASK-DUESOON").Select(p => p.PolicyId));
        foreach (var id in disabled)
        {
            fake.Policies[id]["sprk_enabled"]!.GetValue<bool>().Should().BeFalse(id.ToString());
        }

        // The other two do-lane policies and POL-COMMIT-BUDGET (sprk_budgetrevision, not sprk_budget) read nothing that is missing.
        fake.Policies.Values.Count(p => p["sprk_enabled"]!.GetValue<bool>()).Should().Be(3);
    }

    [Fact]
    public async Task EveryColumnPresent_CreatesEveryPolicyEnabled_AndReadsEachTableOnce()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().NotContain("DISABLED").And.NotContain("created disabled");
        fake.Policies.Values.Should().OnlyContain(p => p["sprk_enabled"]!.GetValue<bool>());
        var reads = fake.Requests.Where(r => r.Method == "GET" && r.Path.EndsWith("/Attributes", StringComparison.Ordinal)).Select(r => r.Path).ToList();
        reads.Should().OnlyHaveUniqueItems("each table's attributes are read once per run, whatever number of policies read it")
            .And.HaveCount(8, "sprk_event, sprk_workassignment, sprk_todo, sprk_servicerequest, sprk_matter, sprk_budget, sprk_communication, sprk_budgetrevision");
    }

    // ISS-071 (#3755): a row the rule names by id must exist on the stamp.

    [Theory]
    [InlineData("8b62dd84-1fbc-f111-aaaf-3833c5e9614d")]
    [InlineData("8d62dd84-1fbc-f111-aaaf-3833c5e9614d")]
    public async Task ISS071_ATriageCategoryTheCommitBudgetRuleNames_IsMissing_ThePolicyIsCreatedDisabled_NamingTheRow(string missingId)
    {
        var fake = new FakeDataverse();
        fake.TriageCategories.Remove(Guid.Parse(missingId));
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        result.Diagnostic.Should().Contain(
            $"POL-COMMIT-BUDGET created disabled: sprk_communication.sprk_triagecategory names sprk_triagecategory row {missingId}, which is missing");
        PolicyPost(fake, CommitBudget).GetProperty("sprk_enabled").GetBoolean().Should().BeFalse();
        fake.Policies[CommitBudget]["sprk_enabled"]!.GetValue<bool>().Should().BeFalse();
        // Only that policy: every other one reads nothing missing.
        fake.Policies.Values.Count(p => p["sprk_enabled"]!.GetValue<bool>()).Should().Be(7);
        fake.Policies.Should().HaveCount(8);
    }

    [Fact]
    public async Task ISS071_BothTriageCategoriesPresent_TheCommitBudgetPolicyIsCreatedEnabled_AndTheRowsAreAskedForByTheirIds()
    {
        var fake = new FakeDataverse();
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        PolicyPost(fake, CommitBudget).GetProperty("sprk_enabled").GetBoolean().Should().BeTrue();
        result.Diagnostic.Should().NotContain("POL-COMMIT-BUDGET created disabled");
        var rowRead = fake.Requests.Should().ContainSingle(r => r.Method == "GET" && r.Path.EndsWith("/sprk_triagecategories", StringComparison.Ordinal)).Which;
        rowRead.Query.Should().Contain($"sprk_triagecategoryid eq {CommitBudgetFeeChange:D}").And.Contain($"sprk_triagecategoryid eq {CommitBudgetScopeChange:D}");
    }

    [Fact]
    public async Task ISS071_ATriageCategoryRowReadFailure_FailsTheSeed_NeverASilentDisable()
    {
        var fake = new FakeDataverse();
        fake.FailGets["/sprk_triagecategories"] = HttpStatusCode.Forbidden;
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("sprk_triagecategories").And.Contain("403");
        fake.Policies.Should().NotContainKey(CommitBudget);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task AnAttributeMetadataReadFailure_OtherThan404_FailsTheSeed_NeverASilentDisable(HttpStatusCode status)
    {
        var fake = new FakeDataverse();
        fake.FailGets["EntityDefinitions(LogicalName='sprk_servicerequest')"] = status;
        var seeder = BuildSeeder(fake, out _);

        var result = await seeder.SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain(((int)status).ToString()).And.Contain("EntityDefinitions(LogicalName='sprk_servicerequest')/Attributes");
        fake.Policies.Should().NotContainKey(IntakeTriage, "no intake policy is written when its metadata cannot be read")
            .And.NotContainKey(IntakeApproval);
    }

    [Fact]
    public async Task AnAttributeListThatIsEmptyOrAbsent_FailsTheSeed_NeverEveryColumnMissing()
    {
        foreach (var raw in new[] { "{\"value\":[]}", "{}" })
        {
            var fake = new FakeDataverse();
            fake.RawGets["EntityDefinitions(LogicalName='sprk_servicerequest')/Attributes"] = raw;
            var seeder = BuildSeeder(fake, out _);

            var result = await seeder.SeedAsync(Input(), CancellationToken.None);

            result.Status.Should().Be(AppConfigSeederStatus.Failed, raw);
            result.Diagnostic.Should().Contain("sprk_servicerequest").And.Contain("unknown");
            fake.Policies.Should().NotContainKey(IntakeTriage, raw);
        }
    }

    [Fact]
    public async Task AnExistingRow_IsNeverJudgedAgainstTheMetadata_AndItsEnabledIsNeverWritten()
    {
        var fake = new FakeDataverse();
        (await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None)).Status.Should().Be(AppConfigSeederStatus.Ok);
        fake.Policies[IntakeTriage]["sprk_enabled"].Should().NotBeNull();
        fake.Policies[IntakeTriage]["sprk_enabled"]!.GetValue<bool>().Should().BeTrue();
        fake.MissingColumns.Add("sprk_servicerequest.sprk_intakestage");   // the column is gone from the stamp on the second run
        fake.Requests.Clear();

        var result = await BuildSeeder(fake, out _).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Writes.Should().BeEmpty("an existing row's sprk_enabled is never written");
        fake.Requests.Should().NotContain(r => r.Path.EndsWith("/Attributes", StringComparison.Ordinal), "an existing row is not judged against the metadata");
        result.Diagnostic.Should().NotContain("created disabled");
        fake.Policies[IntakeTriage]["sprk_enabled"]!.GetValue<bool>().Should().BeTrue();
    }

    // ======================= DI =======================

    [Fact]
    public void Seeder_IsRegisteredInH12b_RightAfterTheWorklistSeeder()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddH12bAppConfigSeedHandler(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var seeders = scope.ServiceProvider.GetServices<IAppConfigSeeder>().ToList();
        var order = seeders.Select(s => s.ScopeName).ToList();

        seeders.Should().ContainSingle(s => s is DataverseWebApiPolicySeeder);
        order.Should().ContainSingle(s => s == AppConfigSeedScopes.Policies);
        AppConfigSeedScopes.Policies.Should().Be("policies");
        order.IndexOf(AppConfigSeedScopes.Policies).Should().Be(order.IndexOf(AppConfigSeedScopes.Worklist) + 1);
        order.Should().HaveCount(14, "#2960 added the external-record-invoices, -events and external-invoice-files scopes; rules-engine task 304 added docketing-settings");
        order.Should().OnlyHaveUniqueItems();
    }

    // ======================= helpers =======================

    private static AppConfigSeedInput Input(string? teamId = "11111111-aaaa-4aaa-8aaa-111111111111")
        => new("acme", TenantId, EnvUrl, RestrictedContentOwnerTeamId: teamId);

    private static JsonElement JsonOf((string Method, string Path, string Query, string? Body, string? Authorization, string? IfMatch) request)
    {
        using var document = JsonDocument.Parse(request.Body!);
        return document.RootElement.Clone();
    }

    private static JsonElement ElementOf(JsonObject row)
    {
        using var document = JsonDocument.Parse(row.ToJsonString());
        return document.RootElement.Clone();
    }

    private static DataverseWebApiPolicySeeder BuildSeeder(
        FakeDataverse fake, out FakeCredential credential, bool throwingCredential = false, Func<IReadOnlyList<PolicyDefinition>>? definitions = null)
    {
        var created = new FakeCredential(throwingCredential);
        credential = created;
        return new DataverseWebApiPolicySeeder(
            new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), NullLogger<DataverseWebApiPolicySeeder>.Instance,
            _ => created, definitions ?? (() => PolicyDefinition.Embedded));
    }

    private sealed class FakeCredential(bool throws) : TokenCredential
    {
        public int Calls { get; private set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Calls++;
            return throws ? throw new InvalidOperationException("no identity") : new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// A small stateful Dataverse: picklist metadata (every label of the embedded definitions), the owner team, WhoAmI, and the two policy
    /// tables, which apply the POSTs and PATCHes they receive so the seeder's read-back sees what it wrote.
    /// </summary>
    private sealed partial class FakeDataverse : HttpMessageHandler
    {
        public FakeDataverse()
        {
            Options = BuildOptions();
            Team = new JsonObject { ["teamid"] = TeamId.ToString("D"), ["teamtype"] = 0, ["isdefault"] = false };
        }

        /// <summary>"entity.column" -> label -> value.</summary>
        public Dictionary<string, Dictionary<string, int>> Options { get; }

        public JsonObject? Team { get; set; }

        public int Members { get; set; }

        public Dictionary<Guid, JsonObject> Policies { get; } = new();

        public Dictionary<Guid, JsonObject> Versions { get; } = new();

        public bool DropOwnerBind { get; set; }

        /// <summary>"table.column" the stamp's solution lacks (removed from that table's attribute list).</summary>
        public HashSet<string> MissingColumns { get; } = new(StringComparer.Ordinal);

        /// <summary>Tables the stamp lacks: their attribute metadata answers 404.</summary>
        public HashSet<string> MissingTables { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// ISS-071: the triage-category rows the stamp holds (the reference-data seed's fixed ids). POL-COMMIT-BUDGET's rule names two
        /// of them through sprk_communication.sprk_triagecategory, the only lookup a rule filters by id.
        /// </summary>
        public HashSet<Guid> TriageCategories { get; } = [CommitBudgetFeeChange, CommitBudgetScopeChange];

        /// <summary>When set, a created sprk_policy row stores this sprk_enabled whatever the POST said (a service default overriding it).</summary>
        public bool? EnabledOnCreateOverride { get; set; }

        /// <summary>A row with this id is deleted just before a PATCH to it is applied (a concurrent delete after the seeder's read).</summary>
        public Guid? DeleteBeforePatch { get; set; }

        public HttpStatusCode? FailWriteStatus { get; set; }

        public string? SwallowPatchesContaining { get; set; }

        /// <summary>A GET whose path and query contain the key answers this status.</summary>
        public Dictionary<string, HttpStatusCode> FailGets { get; } = new();

        /// <summary>A GET whose path contains the key answers this raw JSON (200).</summary>
        public Dictionary<string, string> RawGets { get; } = new();

        public List<(string Method, string Path, string Query, string? Body, string? Authorization, string? IfMatch)> Requests { get; } = new();

        public List<(string Method, string Path, string Query, string? Body, string? Authorization, string? IfMatch)> Writes
            => Requests.Where(r => r.Method != "GET").ToList();

        private static Dictionary<string, Dictionary<string, int>> BuildOptions()
        {
            var options = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);

            void Add(string key, string? label)
            {
                if (label is null)
                {
                    return;
                }

                if (!options.TryGetValue(key, out var map))
                {
                    options[key] = map = new Dictionary<string, int>(StringComparer.Ordinal);
                }

                map.TryAdd(label, 100000000 + map.Count);
            }

            foreach (var policy in PolicyDefinition.Embedded.SelectMany(d => d.Policies))
            {
                Add("sprk_policy.sprk_lane", policy.Lane);
                Add("sprk_policy.sprk_subjecttype", policy.SubjectType);
                Add("sprk_policy.sprk_worktype", policy.WorkType);
                Add("sprk_policy.sprk_severity", policy.Severity);
                foreach (var version in policy.Versions)
                {
                    Add("sprk_policyversion.sprk_ruletype", version.RuleType);
                }
            }

            return options;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var path = request.RequestUri!.AbsolutePath;
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            var method = request.Method.Method;
            Requests.Add((method, path, query, body, request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("If-Match", out var ifMatch) ? string.Join(",", ifMatch) : null));

            return method switch
            {
                "GET" => Get(path, query),
                "POST" => Post(path, body!),
                "PATCH" => Patch(path, body!, Requests[^1].IfMatch),
                _ => throw new InvalidOperationException($"unexpected {method} {path}"),
            };
        }

        private HttpResponseMessage Get(string path, string query)
        {
            var key = FailGets.Keys.FirstOrDefault(k => (path + query).Contains(k, StringComparison.Ordinal));
            if (key is not null)
            {
                return new HttpResponseMessage(FailGets[key]) { Content = new StringContent("{\"error\":\"denied\"}") };
            }

            var raw = RawGets.Keys.FirstOrDefault(k => path.Contains(k, StringComparison.Ordinal));
            if (raw is not null)
            {
                return Ok(RawGets[raw]);
            }

            if (path.EndsWith("/WhoAmI", StringComparison.Ordinal))
            {
                return Ok(new JsonObject { ["UserId"] = UserId.ToString("D") }.ToJsonString());
            }

            var attributes = AttributesPath().Match(path);
            if (attributes.Success)
            {
                var table = attributes.Groups[1].Value;
                if (MissingTables.Contains(table))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":{\"message\":\"Could not find an entity\"}}") };
                }

                var present = RuleReads().GetValueOrDefault(table, []).Concat([table + "id"]).Where(c => !MissingColumns.Contains($"{table}.{c}"));
                return Ok(new JsonObject { ["value"] = new JsonArray(present.Select(c => (JsonNode)new JsonObject { ["LogicalName"] = c }).ToArray()) }.ToJsonString());
            }

            var relationships = RelationshipsPath().Match(path);
            if (relationships.Success)
            {
                var referencing = ReferencingAttribute().Match(query).Groups[1].Value;
                var lookups = relationships.Groups[1].Value == "sprk_communication" && referencing == "sprk_triagecategory"
                    ? new JsonArray(new JsonObject { ["ReferencedEntity"] = "sprk_triagecategory", ["ReferencedAttribute"] = "sprk_triagecategoryid" })
                    : [];
                return Ok(new JsonObject { ["value"] = lookups }.ToJsonString());
            }

            if (path.EndsWith("EntityDefinitions(LogicalName='sprk_triagecategory')", StringComparison.Ordinal))
            {
                return Ok(new JsonObject { ["EntitySetName"] = "sprk_triagecategories" }.ToJsonString());
            }

            if (path.EndsWith("/sprk_triagecategories", StringComparison.Ordinal))
            {
                var asked = FilterId().Matches(query).Select(m => Guid.Parse(m.Groups[1].Value));
                return Rows(asked.Where(TriageCategories.Contains)
                    .Select(id => new JsonObject { ["sprk_triagecategoryid"] = id.ToString("D") }).ToList());
            }

            var metadata = MetadataPath().Match(path);
            if (metadata.Success)
            {
                var map = Options[$"{metadata.Groups[1].Value}.{metadata.Groups[2].Value}"];
                var list = new JsonArray(map.Select(o => (JsonNode)new JsonObject
                {
                    ["Value"] = o.Value,
                    ["Label"] = new JsonObject { ["UserLocalizedLabel"] = new JsonObject { ["Label"] = o.Key } },
                }).ToArray());
                return Ok(new JsonObject { ["LogicalName"] = metadata.Groups[2].Value, ["OptionSet"] = new JsonObject { ["Options"] = list } }.ToJsonString());
            }

            if (path.EndsWith("/teams", StringComparison.Ordinal))
            {
                return Rows(Team is null ? [] : [Team]);
            }

            if (path.EndsWith("/teammemberships", StringComparison.Ordinal))
            {
                return Rows(Enumerable.Range(0, Members).Select(_ => new JsonObject { ["systemuserid"] = Guid.NewGuid().ToString("D") }).ToList());
            }

            var id = Guid.Parse(FilterId().Match(query).Groups[1].Value);
            if (path.EndsWith("/sprk_policies", StringComparison.Ordinal))
            {
                return Rows(Policies.TryGetValue(id, out var policy) ? [policy] : []);
            }

            if (path.EndsWith("/sprk_policyversions", StringComparison.Ordinal))
            {
                return Rows(Versions.TryGetValue(id, out var version) ? [version] : []);
            }

            throw new InvalidOperationException($"unexpected GET {path}{query}");
        }

        private HttpResponseMessage Post(string path, string body)
        {
            if (FailWriteStatus is { } status)
            {
                return new HttpResponseMessage(status) { Content = new StringContent("{\"error\":\"refused\"}") };
            }

            var source = JsonNode.Parse(body)!.AsObject();
            var row = new JsonObject { ["statecode"] = 0 };
            foreach (var property in source)
            {
                if (!property.Key.EndsWith("@odata.bind", StringComparison.Ordinal))
                {
                    row[property.Key] = property.Value?.DeepClone();
                }
            }

            ApplyBinds(source, row);
            if (path.EndsWith("/sprk_policies", StringComparison.Ordinal))
            {
                if (EnabledOnCreateOverride is { } enabled)
                {
                    row["sprk_enabled"] = enabled;
                }

                Policies[Guid.Parse(source["sprk_policyid"]!.GetValue<string>())] = row;
            }
            else if (path.EndsWith("/sprk_policyversions", StringComparison.Ordinal))
            {
                row["sprk_inforceto"] = null;
                Versions[Guid.Parse(source["sprk_policyversionid"]!.GetValue<string>())] = row;
            }
            else
            {
                throw new InvalidOperationException($"unexpected POST {path}");
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        /// <summary>
        /// A PATCH as the Web API applies it: with If-Match: * an absent row answers 412; without it the PATCH is an upsert and creates the
        /// row from the body (what the seeder must never cause).
        /// </summary>
        private HttpResponseMessage Patch(string path, string body, string? ifMatch)
        {
            if (FailWriteStatus is { } status)
            {
                return new HttpResponseMessage(status) { Content = new StringContent("{\"error\":\"refused\"}") };
            }

            if (SwallowPatchesContaining is { } swallow && body.Contains(swallow, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            var match = PatchTarget().Match(path);
            var id = Guid.Parse(match.Groups["id"].Value);
            var table = match.Groups["table"].Value == "sprk_policies" ? Policies : Versions;
            if (DeleteBeforePatch == id)
            {
                table.Remove(id);
            }

            if (!table.TryGetValue(id, out var row))
            {
                if (ifMatch == "*")
                {
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed) { Content = new StringContent("{\"error\":\"precondition failed\"}") };
                }

                table[id] = row = new JsonObject { ["statecode"] = 0 };   // an upsert: the PATCH created the row
            }

            var source = JsonNode.Parse(body)!.AsObject();
            foreach (var property in source)
            {
                if (!property.Key.EndsWith("@odata.bind", StringComparison.Ordinal))
                {
                    row[property.Key] = property.Value?.DeepClone();
                }
            }

            ApplyBinds(source, row);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private void ApplyBinds(JsonObject source, JsonObject row)
        {
            foreach (var property in source.Where(p => p.Key.EndsWith("@odata.bind", StringComparison.Ordinal)))
            {
                var target = Guid.Parse(GuidInParentheses().Match(property.Value!.GetValue<string>()).Groups[1].Value).ToString("D");
                switch (property.Key)
                {
                    case "ownerid@odata.bind":
                        if (!DropOwnerBind)
                        {
                            row["_ownerid_value"] = target;
                        }

                        break;
                    case "sprk_Policy@odata.bind": row["_sprk_policy_value"] = target; break;
                    case "sprk_AuthoredBy@odata.bind": row["_sprk_authoredby_value"] = target; break;
                    case "sprk_CurrentVersion@odata.bind": row["_sprk_currentversion_value"] = target; break;
                    default: throw new InvalidOperationException($"unexpected bind {property.Key}");
                }
            }
        }

        private static HttpResponseMessage Rows(IReadOnlyList<JsonObject> rows)
            => Ok(new JsonObject { ["value"] = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray()) }.ToJsonString());

        private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        [GeneratedRegex(@"EntityDefinitions\(LogicalName='(\w+)'\)/Attributes\(LogicalName='(\w+)'\)")]
        private static partial Regex MetadataPath();

        [GeneratedRegex(@"EntityDefinitions\(LogicalName='(\w+)'\)/Attributes$")]
        private static partial Regex AttributesPath();

        /// <summary>table -> every column the embedded rule bodies read of it (the stamp that carries the whole solution).</summary>
        private static Dictionary<string, HashSet<string>> RuleReads()
        {
            var reads = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            void Add(string table, string column)
            {
                if (!reads.TryGetValue(table, out var set))
                {
                    reads[table] = set = new HashSet<string>(StringComparer.Ordinal);
                }

                set.Add(column);
            }

            foreach (var version in PolicyDefinition.Embedded.SelectMany(d => d.Policies).SelectMany(p => p.Versions))
            {
                var body = version.RuleBody.AsObject();
                var subject = body["subject"]!.GetValue<string>();
                Add(subject, subject + "id");
                foreach (var field in body["when"]!.AsObject())
                {
                    Add(subject, field.Key);
                }

                foreach (var clause in body["all"]!.AsArray().Select(c => c!.AsObject()))
                {
                    var related = (clause["exists"] ?? clause["notExists"])!.GetValue<string>();
                    Add(related, clause["path"]!.GetValue<string>());
                    foreach (var field in clause["filter"]!.AsObject())
                    {
                        Add(related, field.Key);
                    }
                }
            }

            return reads;
        }

        [GeneratedRegex(@"eq ([0-9a-fA-F-]{36})")]
        private static partial Regex FilterId();

        [GeneratedRegex(@"EntityDefinitions\(LogicalName='(\w+)'\)/ManyToOneRelationships$")]
        private static partial Regex RelationshipsPath();

        [GeneratedRegex(@"ReferencingAttribute eq '(\w+)'")]
        private static partial Regex ReferencingAttribute();

        [GeneratedRegex(@"/(?<table>sprk_policies|sprk_policyversions)\((?<id>[0-9a-fA-F-]{36})\)$")]
        private static partial Regex PatchTarget();

        [GeneratedRegex(@"\(([0-9a-fA-F-]{36})\)")]
        private static partial Regex GuidInParentheses();
    }
}
