// -----------------------------------------------------------------------------
// PolicyConfigurationVerifierTests.cs
//
// #2300: H13 step 7f, the check that the ontology policies H12b seeded are present and in sync.
//
//   - PolicyConfigurationVerifier: every policy and version row equal to its embedded definition -> Passed; a row ABSENT, a managed
//     column or the current-version pointer differing, an immutable version column differing, a wrong sprk_inforceto, an inactive
//     version, a policy row of another rule domain, or an option label the live column lacks -> Failed, carrying the kinds of its
//     findings. sprk_enabled = false and a foreign owner are NOT drift; a null or Ontology sprk_domain is ours (a row without the
//     sprk_domain column is Inconclusive).
//   - An administrator's change wins: a RETIRED policy is judged for presence and domain only; a policy running a version an
//     administrator PUBLISHED is not judged for its columns, pointer or the end of the definition's current version, but its
//     definition versions still are. Both pass and are listed. A pointer to an absent, foreign or inactive version still fails.
//     A missing input, a token or read failure, an unreadable option set or definition, or a row without a column the compare needs
//     -> Inconclusive (never a pass). Never writes.
//   - PolicyLiveRead: the two $select lists equal the seeder's (reflection), so the read cannot drift from H12b's.
//
// ADR-038: a real HttpClient over a hand-rolled HttpMessageHandler (no Mock<HttpMessageHandler>), a fake TokenCredential. The
// comparison itself is covered by PolicyComparisonTests; these tests cover the reads and the verdict mapping.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed partial class PolicyConfigurationVerifierTests
{
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";
    private static readonly Guid Owner = Guid.Parse("11111111-aaaa-4aaa-8aaa-111111111111");
    private static readonly Guid OtherOwner = Guid.Parse("22222222-bbbb-4bbb-8bbb-222222222222");

    // The one policy with three versions (v1 and v2 superseded, v3 current) and a work type.
    private static PolicyEntry Know => PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET");

    // An intake policy: Decide lane, work type "Review intake requests" (intake-pipeline task 019).
    private static PolicyEntry Intake => PolicyDefinition.Embedded[2].Policies[0];

    // ======================= Passed =======================

    [Fact]
    public async Task AllRowsInSync_Passes_ReadsEveryRow_AndOnlyReads()
    {
        var fake = new FakeDataverse();

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        var passed = outcome.Should().BeOfType<PolicyConfigurationOutcome.Passed>().Subject;
        passed.Summary.Should().Contain("8 policies").And.Contain("10 versions").And.Contain("IN SYNC");
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
        fake.Requests.Should().OnlyContain(r => r.Authorization == "Bearer fake-token");
        fake.Requests.Count(r => r.Path.Contains("/sprk_policies", StringComparison.Ordinal)).Should().Be(8);
        fake.Requests.Count(r => r.Path.Contains("/sprk_policyversions", StringComparison.Ordinal)).Should().Be(10);
        fake.Requests.Count(r => r.Path.Contains("EntityDefinitions", StringComparison.Ordinal)).Should().Be(5);
    }

    [Fact]
    public async Task APolicyTurnedOff_IsNotDrift()
    {
        var fake = new FakeDataverse();
        fake.Policy(Know)["sprk_enabled"] = false;

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Passed>("sprk_enabled is the owner's switch");
    }

    [Fact]
    public async Task ARowOwnedBySomeoneElse_IsNotDrift()
    {
        var fake = new FakeDataverse();
        fake.Policy(Know)["_ownerid_value"] = OtherOwner.ToString("D");
        fake.Version(Know, 3)["_ownerid_value"] = OtherOwner.ToString("D");
        fake.Policy(Intake).Remove("_ownerid_value");
        fake.Policy(Intake).Remove("sprk_enabled");

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Passed>("H12b never re-owns an existing row, and neither column is read for a verdict");
    }

    // ======================= Failed =======================

    public static IEnumerable<object[]> FailedCases()
    {
        yield return Case("a policy row absent", f => f.Policies.Remove(Know.PolicyId), "policy POL-MATTER-NOBUDGET", "ABSENT");
        yield return Case("a version row absent", f => f.Versions.Remove(Know.Versions[1].VersionId), "version POL-MATTER-NOBUDGET v2", "ABSENT");
        yield return Case("a managed policy column differs", f => f.Policy(Know)["sprk_name"] = "renamed", "policy POL-MATTER-NOBUDGET", "sprk_name");
        yield return Case("the priority differs", f => f.Policy(Know)["sprk_priority"] = Know.Priority + 1, "sprk_priority");
        yield return Case("the current-version pointer differs",
            f => f.Policy(Know)["_sprk_currentversion_value"] = Know.Versions[0].VersionId.ToString("D"), "sprk_currentversion");
        yield return Case("the current-version pointer is empty", f => f.Policy(Know)["_sprk_currentversion_value"] = null, "sprk_currentversion");
        yield return Case("an option column holds another option", f => f.Policy(Know)["sprk_lane"] = 7, "sprk_lane");
        yield return Case("a definition version is inactive under an active policy", f => f.Version(Know, 1)["statecode"] = 1, "v1", "INACTIVE (statecode 1)");
        yield return Case("a version rule body differs", f => f.Version(Know, 3)["sprk_rulebody"] = "{\"type\":\"other\"}", "sprk_rulebody");
        yield return Case("a version rule body is not JSON", f => f.Version(Know, 3)["sprk_rulebody"] = "not json", "sprk_rulebody");
        yield return Case("a version decision plan differs", f => f.Version(Know, 3)["sprk_decisionplan"] = "{}", "sprk_decisionplan");
        yield return Case("a version message template differs", f => f.Version(Know, 2)["sprk_messagetemplate"] = "edited", "v2", "sprk_messagetemplate");
        yield return Case("a version headline differs", f => f.Version(Know, 3)["sprk_shortheadline"] = "edited", "sprk_shortheadline");
        yield return Case("a version proposed action differs", f => f.Version(Know, 3)["sprk_proposedaction"] = "edited", "sprk_proposedaction");
        yield return Case("a version is bound to another policy",
            f => f.Version(Know, 3)["_sprk_policy_value"] = Guid.NewGuid().ToString("D"), "sprk_policy");
        yield return Case("a version number differs", f => f.Version(Know, 3)["sprk_versionnumber"] = 9, "sprk_versionnumber");
        yield return Case("a version rule type differs", f => f.Version(Know, 3)["sprk_ruletype"] = 7, "sprk_ruletype");
        yield return Case("a version is inactive", f => f.Version(Know, 3)["statecode"] = 1, "v3", "INACTIVE (statecode 1)");
        yield return Case("a superseded version is still open", f => f.Version(Know, 1)["sprk_inforceto"] = null, "v1", "sprk_inforceto");
        yield return Case("a superseded version ends at another time",
            f => f.Version(Know, 2)["sprk_inforceto"] = "2031-01-01T00:00:00Z", "v2", "sprk_inforceto");
        yield return Case("the current version has an end",
            f => f.Version(Know, 3)["sprk_inforceto"] = "2031-01-01T00:00:00Z", "v3", "sprk_inforceto");
        yield return Case("an intake policy names another work type",
            f => f.Policy(Intake)["sprk_worktype"] = f.Options["sprk_policy.sprk_worktype"][Know.WorkType!], "sprk_worktype");
        yield return Case("an option label of a definition is not on the live column",
            f => f.Options["sprk_policy.sprk_lane"].Remove(Know.Lane), "option label", Know.Lane);
    }

    private static object[] Case(string name, Action<FakeDataverse> change, params object[] expected)
        => [name, change, expected.Select(e => e.ToString()!).ToArray()];

    [Theory]
    [MemberData(nameof(FailedCases))]
    public async Task ARowAbsentInactiveOrDrifting_Fails_NamingIt(string name, Action<FakeDataverse> change, string[] expected)
    {
        var fake = new FakeDataverse();
        change(fake);

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        var failed = outcome.Should().BeOfType<PolicyConfigurationOutcome.Failed>(name).Subject;
        foreach (var text in expected)
        {
            failed.Problem.Should().Contain(text, name);
        }

        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get, name);
    }

    [Theory]
    [InlineData(100000000, "100000000 (Billing)")]
    [InlineData(100000002, "100000002 (Docketing, reserved)")]
    [InlineData(7, "7 (not a known sprk_policydomain value)")]
    [InlineData("100000001", "(a JSON String")]
    public async Task APolicyRowOfAnotherRuleDomain_Fails_NamingTheCodeAndTheDomain_WithoutJudgingItsColumns(object domain, string expectedDomain)
    {
        var fake = new FakeDataverse();
        fake.Policy(Know)[RuleDomains.PolicyDomainColumn] = JsonSerializer.SerializeToNode(domain);
        fake.Policy(Know)["sprk_name"] = "another domain's name";
        RuleDomains.IsOntologyPolicy(ElementOf(fake.Policy(Know))).Should().BeFalse("the fixture row belongs to another rule domain");

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        var problem = outcome.Should().BeOfType<PolicyConfigurationOutcome.Failed>().Subject.Problem;
        problem.Should().Contain("1 finding(s)").And.Contain("policy POL-MATTER-NOBUDGET").And.Contain(Know.PolicyId.ToString("D"))
            .And.Contain(expectedDomain).And.Contain("not an Ontology policy");
        problem.Should().NotContain("sprk_name", "another domain's row is not judged as an ontology policy");
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("ontology")]
    public async Task APolicyRowWithAnEmptyOrOntologyDomain_IsOurs_AndPasses(string domain)
    {
        var fake = new FakeDataverse();
        fake.Policy(Know)[RuleDomains.PolicyDomainColumn] = domain == "null" ? null : RuleDomains.PolicyDomainOntology;
        RuleDomains.IsOntologyPolicy(ElementOf(fake.Policy(Know))).Should().BeTrue("an empty domain reads as Ontology");

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Passed>();
        fake.Requests.Where(r => r.Path.EndsWith("/sprk_policies", StringComparison.Ordinal))
            .Should().OnlyContain(r => r.Query.Contains(RuleDomains.PolicyDomainColumn), "the read selects the rule domain");
    }

    [Fact]
    public async Task EveryFindingIsListed_NotJustTheFirst()
    {
        var fake = new FakeDataverse();
        fake.Policies.Remove(Know.PolicyId);
        fake.Version(Intake, 1)["statecode"] = 1;

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Failed>().Which.Problem
            .Should().Contain("2 finding(s)").And.Contain("POL-MATTER-NOBUDGET").And.Contain(Intake.Code);
    }

    [Fact]
    public async Task AFindingOutranksARowThatCannotBeRead()
    {
        var fake = new FakeDataverse();
        fake.Policies.Remove(Know.PolicyId);
        fake.Policy(Intake).Remove("sprk_name");

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Failed>("a confirmed defect is never downgraded to no-verdict");
    }

    [Theory]
    [InlineData("absent", PolicyFindingKinds.Absent)]
    [InlineData("drift", PolicyFindingKinds.Drift)]
    [InlineData("inactiveVersion", PolicyFindingKinds.Drift)]
    [InlineData("domain", PolicyFindingKinds.DomainCollision)]
    [InlineData("label", PolicyFindingKinds.MissingOptionLabel)]
    [InlineData("absentAndDomain", PolicyFindingKinds.Absent | PolicyFindingKinds.DomainCollision)]
    public async Task AFailedCheck_CarriesTheKindsOfItsFindings(string scenario, PolicyFindingKinds expected)
    {
        var fake = new FakeDataverse();
        switch (scenario)
        {
            case "absent": fake.Versions.Remove(Know.Versions[0].VersionId); break;
            case "drift": fake.Policy(Know)["sprk_priority"] = Know.Priority + 1; break;
            case "inactiveVersion": fake.Version(Know, 3)["statecode"] = 1; break;
            case "domain": fake.Policy(Know)[RuleDomains.PolicyDomainColumn] = RuleDomains.PolicyDomainBilling; break;
            case "label": fake.Options["sprk_policy.sprk_lane"].Remove(Know.Lane); break;
            default:
                fake.Policies.Remove(Intake.PolicyId);
                fake.Policy(Know)[RuleDomains.PolicyDomainColumn] = RuleDomains.PolicyDomainBilling;
                break;
        }

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Failed>().Which.Kinds.Should().Be(expected);
    }

    // ======================= an administrator's change wins over the seed =======================

    [Fact]
    public async Task ARetiredPolicy_IsJudgedForPresenceAndDomainOnly_AndListedInThePass()
    {
        var fake = new FakeDataverse();
        fake.Policy(Know)["statecode"] = 1;
        fake.Policy(Know)["sprk_priority"] = Know.Priority + 1;
        fake.Policy(Know)["_sprk_currentversion_value"] = null;
        fake.Versions.Remove(Know.Versions[0].VersionId);
        fake.Version(Know, 3)["statecode"] = 1;

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        var passed = outcome.Should().BeOfType<PolicyConfigurationOutcome.Passed>("an administrator's retire through the product wins over the seed").Subject;
        passed.Summary.Should().Contain("policy POL-MATTER-NOBUDGET was retired by an administrator; left as is").And.Contain("7 versions");
        fake.Requests.Should().NotContain(r => r.Path.EndsWith("/sprk_policyversions", StringComparison.Ordinal) && r.Query.Contains(Know.Versions[1].VersionId.ToString("D")),
            "a retired policy's versions are not read");
    }

    [Fact]
    public async Task ARetiredPolicyOfAnotherRuleDomain_IsStillACollision()
    {
        var fake = new FakeDataverse();
        fake.Policy(Know)["statecode"] = 1;
        fake.Policy(Know)[RuleDomains.PolicyDomainColumn] = RuleDomains.PolicyDomainBilling;

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Failed>().Which.Kinds.Should().Be(PolicyFindingKinds.DomainCollision);
    }

    [Fact]
    public async Task APolicyOfAnotherRuleDomain_HasItsVersionsLeftUnjudged_AsTheSeederDoes()
    {
        var fake = new FakeDataverse();
        fake.Policy(Know)[RuleDomains.PolicyDomainColumn] = RuleDomains.PolicyDomainBilling;
        foreach (var version in Know.Versions)
        {
            fake.Versions.Remove(version.VersionId);
        }

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        var failed = outcome.Should().BeOfType<PolicyConfigurationOutcome.Failed>().Subject;
        failed.Kinds.Should().Be(PolicyFindingKinds.DomainCollision, "a colliding policy's versions are not judged, so they are not reported ABSENT");
        failed.Problem.Should().NotContain("ABSENT");
        var remedy = H13E2EAcceptanceGateHandler.PolicyRemedy(failed.Kinds);
        remedy.Should().Contain("do NOT run the policy scripts");
        remedy.Should().NotContain("Apply-DoLanePolicies.ps1", "the remedy must not tell the operator both not to run the scripts and to run them");
    }

    [Fact]
    public async Task AnAdministratorsPublishedVersion_IsNotJudged_AndListedInThePass()
    {
        var fake = new FakeDataverse();
        var adminVersion = fake.PublishAsAdministrator(Know, "2026-12-01T00:00:00Z");
        fake.Policy(Know)["sprk_priority"] = Know.Priority + 1;   // managed columns of a published policy are not judged either

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        var passed = outcome.Should().BeOfType<PolicyConfigurationOutcome.Passed>("an administrator's publish through the product wins over the seed").Subject;
        passed.Summary.Should().Contain($"policy POL-MATTER-NOBUDGET runs version {adminVersion:D}, published by an administrator; left as is")
            .And.Contain("10 versions");
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Theory]
    [InlineData("immutable", "sprk_messagetemplate")]
    [InlineData("earlierEnd", "sprk_inforceto")]
    [InlineData("absentVersion", "ABSENT")]
    [InlineData("inactiveVersion", "INACTIVE")]
    public async Task AnAdministratorsPublishedVersion_StillJudgesTheDefinitionsVersions(string broken, string expected)
    {
        var fake = new FakeDataverse();
        fake.PublishAsAdministrator(Know, "2026-12-01T00:00:00Z");
        switch (broken)
        {
            case "immutable": fake.Version(Know, 2)["sprk_messagetemplate"] = "edited"; break;
            case "earlierEnd": fake.Version(Know, 1)["sprk_inforceto"] = null; break;
            case "absentVersion": fake.Versions.Remove(Know.Versions[0].VersionId); break;
            default: fake.Version(Know, 2)["statecode"] = 1; break;
        }

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Failed>().Which.Problem.Should().Contain("POL-MATTER-NOBUDGET").And.Contain(expected);
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("anotherPolicy")]
    [InlineData("inactive")]
    [InlineData("ended")]
    public async Task APointerToAVersionThatIsNotAnAdministratorsPublish_StillFails(string kind)
    {
        var fake = new FakeDataverse();
        var adminVersion = fake.PublishAsAdministrator(Know, "2026-12-01T00:00:00Z");
        switch (kind)
        {
            case "absent": fake.Versions.Remove(adminVersion); break;
            case "anotherPolicy": fake.Versions[adminVersion]["_sprk_policy_value"] = Intake.PolicyId.ToString("D"); break;
            case "ended": fake.Versions[adminVersion]["sprk_inforceto"] = "2026-12-15T00:00:00Z"; break;   // the nightly job refuses an ended current version
            default: fake.Versions[adminVersion]["statecode"] = 1; break;
        }

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        var failed = outcome.Should().BeOfType<PolicyConfigurationOutcome.Failed>().Subject;
        failed.Problem.Should().Contain("sprk_currentversion").And.Contain(adminVersion.ToString("D"));
        failed.Kinds.Should().HaveFlag(PolicyFindingKinds.Drift);
    }

    // ======================= Inconclusive =======================

    [Theory]
    [InlineData("", EnvUrl)]
    [InlineData(TenantId, "")]
    [InlineData(TenantId, "not a url")]
    public async Task MissingInput_IsInconclusive_WithoutCallingDataverse(string tenantId, string dataverseUrl)
    {
        var fake = new FakeDataverse();

        var outcome = await BuildVerifier(fake).VerifyAsync(new PolicyConfigurationRequest("acme", "run-1", tenantId, dataverseUrl), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>();
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TokenFails_IsInconclusive_WithoutCallingDataverse()
    {
        var fake = new FakeDataverse();

        var outcome = await BuildVerifier(fake, throwingCredential: true).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("no identity");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DefinitionsThatCannotBeLoaded_AreInconclusive()
    {
        var fake = new FakeDataverse();

        var outcome = await BuildVerifier(fake, definitions: () => throw new InvalidOperationException("resource missing")).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("resource missing");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DefinitionsThatFailTheirLint_AreInconclusive_NotAFalsePass()
    {
        var fake = new FakeDataverse();

        var outcome = await BuildVerifier(fake, definitions: () => [PolicyDefinition.FromJson("broken.json", "[]")]).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("broken.json");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task APolicyReadFails_IsInconclusive()
    {
        var fake = new FakeDataverse();
        fake.FailGets["/sprk_policies"] = HttpStatusCode.ServiceUnavailable;

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("503");
    }

    [Fact]
    public async Task AVersionReadFails_IsInconclusive()
    {
        var fake = new FakeDataverse();
        fake.FailGets["/sprk_policyversions"] = HttpStatusCode.Forbidden;

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("403");
    }

    [Fact]
    public async Task TheOptionMetadataReadFails_IsInconclusive_BeforeAnyRowIsRead()
    {
        var fake = new FakeDataverse();
        fake.FailGets["PicklistAttributeMetadata"] = HttpStatusCode.Forbidden;

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("403");
        fake.Requests.Should().NotContain(r => r.Path.Contains("/sprk_polic", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{\"LogicalName\":\"sprk_lane\"}")]
    [InlineData("{\"OptionSet\":{\"Options\":[]}}")]
    [InlineData("{\"OptionSet\":null}")]
    public async Task AnOptionSetWithNoOptions_IsInconclusive_NotEveryLabelMissing(string metadata)
    {
        var fake = new FakeDataverse();
        fake.RawGets["sprk_lane"] = metadata;

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("sprk_lane");
    }

    [Theory]
    [InlineData("{\"error\":\"no value\"}")]
    [InlineData("{\"value\":\"x\"}")]
    [InlineData("[]")]
    public async Task AResponseWithoutAValueArray_IsInconclusive_NotNoRows(string body)
    {
        var fake = new FakeDataverse();
        fake.RawGets["/sprk_policies"] = body;

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>().Which.Diagnostic.Should().Contain("no value array");
    }

    [Fact]
    public async Task AMalformedResponse_IsInconclusive()
    {
        var fake = new FakeDataverse();
        fake.RawGets["/sprk_policyversions"] = "<html>gateway</html>";

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>();
    }

    public static IEnumerable<object[]> UnreadableRowCases()
    {
        yield return Unreadable("a policy row without its rule domain column", f => f.Policy(Know).Remove(RuleDomains.PolicyDomainColumn),
            "policy POL-MATTER-NOBUDGET", "sprk_domain");
        yield return Unreadable("a policy row without its name", f => f.Policy(Know).Remove("sprk_name"), "policy POL-MATTER-NOBUDGET", "sprk_name");
        yield return Unreadable("a policy row without its pointer column", f => f.Policy(Know).Remove("_sprk_currentversion_value"), "_sprk_currentversion_value");
        yield return Unreadable("a policy row without its priority", f => f.Policy(Know).Remove("sprk_priority"), "sprk_priority");
        yield return Unreadable("a policy row without its work type column", f => f.Policy(Know).Remove("sprk_worktype"), "sprk_worktype");
        yield return Unreadable("a policy row without its state", f => f.Policy(Know).Remove("statecode"), "statecode");
        yield return Unreadable("a policy row with a null state", f => f.Policy(Know)["statecode"] = null, "statecode");
        yield return Unreadable("a policy priority that is text", f => f.Policy(Know)["sprk_priority"] = "high", "sprk_priority");
        yield return Unreadable("a pointer that is not a GUID", f => f.Policy(Know)["_sprk_currentversion_value"] = "nope", "_sprk_currentversion_value");
        yield return Unreadable("a version row without its end column", f => f.Version(Know, 3).Remove("sprk_inforceto"), "version POL-MATTER-NOBUDGET v3", "sprk_inforceto");
        yield return Unreadable("a version row without its state", f => f.Version(Know, 3).Remove("statecode"), "statecode");
        yield return Unreadable("a version row with a null state", f => f.Version(Know, 3)["statecode"] = null, "statecode");
        yield return Unreadable("a version row without its rule body", f => f.Version(Know, 3).Remove("sprk_rulebody"), "sprk_rulebody");
        yield return Unreadable("a version row without its policy bind", f => f.Version(Know, 3).Remove("_sprk_policy_value"), "_sprk_policy_value");
        yield return Unreadable("a version number that is text", f => f.Version(Know, 3)["sprk_versionnumber"] = "three", "sprk_versionnumber");
    }

    private static object[] Unreadable(string name, Action<FakeDataverse> change, params string[] expected) => [name, change, expected];

    [Theory]
    [MemberData(nameof(UnreadableRowCases))]
    public async Task ARowWithoutAColumnTheCompareNeeds_IsInconclusive_NeverAPass(string name, Action<FakeDataverse> change, string[] expected)
    {
        var fake = new FakeDataverse();
        change(fake);

        var outcome = await BuildVerifier(fake).VerifyAsync(Request(), CancellationToken.None);

        var inconclusive = outcome.Should().BeOfType<PolicyConfigurationOutcome.Inconclusive>(name).Subject;
        foreach (var text in expected)
        {
            inconclusive.Diagnostic.Should().Contain(text, name);
        }
    }

    [Fact]
    public async Task ACancelledCheck_Throws_NotAVerdict()
    {
        var fake = new FakeDataverse();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => BuildVerifier(fake).VerifyAsync(Request(), cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ======================= helpers =======================

    private static PolicyConfigurationRequest Request() => new("acme", "run-1", TenantId, EnvUrl);

    private static JsonElement ElementOf(JsonObject row)
    {
        using var document = JsonDocument.Parse(row.ToJsonString());
        return document.RootElement.Clone();
    }

    private static PolicyConfigurationVerifier BuildVerifier(
        FakeDataverse fake, bool throwingCredential = false, Func<IReadOnlyList<PolicyDefinition>>? definitions = null)
        => new(new HttpClient(fake), Options.Create(new AppConfigSeedOptions()),
            _ => new FakeCredential(throwingCredential), definitions ?? (() => PolicyDefinition.Embedded));

    private sealed class FakeCredential(bool throws) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throws ? throw new InvalidOperationException("no identity") : new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// A read-only Dataverse in the state H12b leaves: the five picklists (every label of the embedded definitions) and every policy and
    /// version row equal to its definition. A test edits the rows it wants to break; any write is refused.
    /// </summary>
    public sealed partial class FakeDataverse : HttpMessageHandler
    {
        public FakeDataverse()
        {
            foreach (var policy in PolicyDefinition.Embedded.SelectMany(d => d.Policies))
            {
                AddOption("sprk_policy.sprk_lane", policy.Lane);
                AddOption("sprk_policy.sprk_subjecttype", policy.SubjectType);
                AddOption("sprk_policy.sprk_worktype", policy.WorkType);
                AddOption("sprk_policy.sprk_severity", policy.Severity);
                foreach (var version in policy.Versions)
                {
                    AddOption("sprk_policyversion.sprk_ruletype", version.RuleType);
                }
            }

            foreach (var policy in PolicyDefinition.Embedded.SelectMany(d => d.Policies))
            {
                Policies[policy.PolicyId] = PolicyRow(policy);
                foreach (var version in policy.Versions)
                {
                    Versions[version.VersionId] = VersionRow(policy, version);
                }
            }
        }

        /// <summary>"entity.column" -> label -> value.</summary>
        public Dictionary<string, Dictionary<string, int>> Options { get; } = new(StringComparer.Ordinal);

        public Dictionary<Guid, JsonObject> Policies { get; } = new();

        public Dictionary<Guid, JsonObject> Versions { get; } = new();

        /// <summary>A GET whose path contains the key answers this status.</summary>
        public Dictionary<string, HttpStatusCode> FailGets { get; } = new();

        /// <summary>A GET whose path contains the key answers this raw body (200).</summary>
        public Dictionary<string, string> RawGets { get; } = new();

        public List<(HttpMethod Method, string Path, string Query, string? Authorization)> Requests { get; } = new();

        public JsonObject Policy(PolicyEntry policy) => Policies[policy.PolicyId];

        public JsonObject Version(PolicyEntry policy, int number) => Versions[policy.Versions.Single(v => v.VersionNumber == number).VersionId];

        /// <summary>
        /// What the product's publish route does (OntologyAdminAuthoringService.PublishVersionAsync): a new active version bound to the
        /// policy, the current version ended at its inForceFrom, the pointer moved. Returns the new version's id.
        /// </summary>
        public Guid PublishAsAdministrator(PolicyEntry policy, string inForceFrom)
        {
            var id = Guid.NewGuid();
            var row = VersionRow(policy, policy.Current);
            row["sprk_policyversionid"] = id.ToString("D");
            row["sprk_versionnumber"] = policy.Current.VersionNumber + 1;
            row["sprk_messagetemplate"] = "authored by an administrator";
            row["sprk_inforcefrom"] = inForceFrom;
            row["sprk_inforceto"] = null;
            Versions[id] = row;
            Versions[policy.Current.VersionId]["sprk_inforceto"] = inForceFrom;
            Policies[policy.PolicyId]["_sprk_currentversion_value"] = id.ToString("D");
            return id;
        }

        private void AddOption(string key, string? label)
        {
            if (label is null)
            {
                return;
            }

            if (!Options.TryGetValue(key, out var map))
            {
                Options[key] = map = new Dictionary<string, int>(StringComparer.Ordinal);
            }

            map.TryAdd(label, 100000000 + map.Count);
        }

        private int? Value(string key, string? label) => label is null ? null : Options[key][label];

        private JsonObject PolicyRow(PolicyEntry p) => new()
        {
            ["sprk_policyid"] = p.PolicyId.ToString("D"),
            ["sprk_name"] = p.Name,
            ["sprk_policycode"] = p.Code,
            ["sprk_shortname"] = p.ShortName,
            ["sprk_lane"] = Value("sprk_policy.sprk_lane", p.Lane),
            ["sprk_subjecttype"] = Value("sprk_policy.sprk_subjecttype", p.SubjectType),
            ["sprk_worktype"] = Value("sprk_policy.sprk_worktype", p.WorkType),
            ["sprk_severity"] = Value("sprk_policy.sprk_severity", p.Severity),
            ["sprk_priority"] = p.Priority,
            ["sprk_countstowardsuppression"] = p.CountsTowardSuppression,
            ["sprk_enabled"] = true,
            ["statecode"] = 0,
            ["_sprk_currentversion_value"] = p.Current.VersionId.ToString("D"),
            ["_ownerid_value"] = Owner.ToString("D"),
            [RuleDomains.PolicyDomainColumn] = null,   // empty, as Dataverse returns a selected column with no value
        };

        private JsonObject VersionRow(PolicyEntry p, PolicyVersionEntry v) => new()
        {
            ["sprk_policyversionid"] = v.VersionId.ToString("D"),
            ["sprk_name"] = $"{p.Code} v{v.VersionNumber}",
            ["_sprk_policy_value"] = p.PolicyId.ToString("D"),
            ["sprk_versionnumber"] = v.VersionNumber,
            ["sprk_ruletype"] = Value("sprk_policyversion.sprk_ruletype", v.RuleType),
            ["sprk_rulebody"] = v.RuleBodyCompact,
            ["sprk_shortheadline"] = v.ShortHeadline,
            ["sprk_messagetemplate"] = v.MessageTemplate,
            ["sprk_proposedaction"] = v.ProposedAction,
            ["sprk_decisionplan"] = v.DecisionPlanCompact,
            ["sprk_inforcefrom"] = v.InForceFrom,
            ["sprk_inforceto"] = p.ExpectedInForceTo(v),
            ["statecode"] = 0,
            ["_ownerid_value"] = Owner.ToString("D"),
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = request.RequestUri!.AbsolutePath;
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            Requests.Add((request.Method, path, query, request.Headers.Authorization?.ToString()));
            if (request.Method != HttpMethod.Get)
            {
                throw new InvalidOperationException($"the check must only read: {request.Method} {path}");
            }

            return Task.FromResult(Get(path, query));
        }

        private HttpResponseMessage Get(string path, string query)
        {
            var failed = FailGets.Keys.FirstOrDefault(k => path.Contains(k, StringComparison.Ordinal));
            if (failed is not null)
            {
                return new HttpResponseMessage(FailGets[failed]) { Content = new StringContent("{\"error\":\"denied\"}") };
            }

            var raw = RawGets.Keys.FirstOrDefault(k => path.Contains(k, StringComparison.Ordinal));
            if (raw is not null)
            {
                return Ok(RawGets[raw]);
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

        private static HttpResponseMessage Rows(IReadOnlyList<JsonObject> rows)
            => Ok(new JsonObject { ["value"] = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray()) }.ToJsonString());

        private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        [GeneratedRegex(@"EntityDefinitions\(LogicalName='(\w+)'\)/Attributes\(LogicalName='(\w+)'\)")]
        private static partial Regex MetadataPath();

        [GeneratedRegex(@"eq ([0-9a-fA-F-]{36})")]
        private static partial Regex FilterId();
    }
}
