// -----------------------------------------------------------------------------
// PolicyComparisonTests.cs
//
// #2300: PolicyComparison is the public, HTTP-free comparison of a live policy / version row against its definition entry (the port of the
// script's Get-PolicyDiffs, Get-VersionDiffs, Get-VersionEndAction). Shared by the H12b seeder and any read-only check; these tests
// use it with no Dataverse at all. The seeder's own tests (DataverseWebApiPolicySeederTests) cover it through the HTTP flow.
// Also the rule-domain allowlist both callers apply first (RuleDomains, the Web API port of the BFF's) and the refusal text they report,
// and the administrator's-change rule (AdministratorChangeOf, JudgesEnd) both callers apply next.
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class PolicyComparisonTests
{
    private static readonly Guid Owner = Guid.Parse("11111111-aaaa-4aaa-8aaa-111111111111");

    private static PolicyEntry Know => PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET");

    /// <summary>Every label of every column gets its own number (the lookup a caller builds from the live picklists).</summary>
    private static int? Option(string entity, string column, string? label)
        => label is null ? null : (entity + column + label).Select(ch => (int)ch).Sum();

    private static PolicyRowSnapshot InSyncPolicy(PolicyEntry p) => new(
        p.Name, p.Code, p.ShortName, Option("sprk_policy", "sprk_lane", p.Lane), Option("sprk_policy", "sprk_subjecttype", p.SubjectType),
        Option("sprk_policy", "sprk_worktype", p.WorkType), Option("sprk_policy", "sprk_severity", p.Severity), p.Priority, p.CountsTowardSuppression,
        Enabled: false, p.Current.VersionId, Owner);

    private static PolicyVersionRowSnapshot InSyncVersion(PolicyEntry p, PolicyVersionEntry v) => new(
        p.PolicyId, v.VersionNumber, Option("sprk_policyversion", "sprk_ruletype", v.RuleType), v.RuleBodyCompact, v.DecisionPlanCompact,
        v.MessageTemplate, v.ShortHeadline, v.ProposedAction, p.ExpectedInForceTo(v), StateCode: 0, Owner);

    private static JsonElement Row(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"sprk_domain\":null}", true)]
    [InlineData("{\"sprk_domain\":100000001}", true)]
    [InlineData("{\"sprk_domain\":100000000}", false)]
    [InlineData("{\"sprk_domain\":100000002}", false)]
    [InlineData("{\"sprk_domain\":7}", false)]
    [InlineData("{\"sprk_domain\":\"100000001\"}", false)]
    [InlineData("{\"sprk_domain\":100000001.5}", false)]
    [InlineData("{\"sprk_domain\":{\"Value\":100000001}}", false)]
    [InlineData("[]", false)]
    public void IsOntologyPolicy_EmptyOrOntologyIsOurs_AnythingElseFailsClosed(string row, bool ontology)
    {
        RuleDomains.IsOntologyPolicy(Row(row)).Should().Be(ontology, row);
        (PolicyLiveRead.ForeignDomain(Row(row)) is null).Should().Be(ontology, "the live read classifies a row by the same rule");
    }

    [Theory]
    [InlineData("{\"sprk_domain\":100000000}", "100000000 (Billing)")]
    [InlineData("{\"sprk_domain\":100000002}", "100000002 (Docketing, reserved)")]
    [InlineData("{\"sprk_domain\":42}", "42 (not a known sprk_policydomain value)")]
    [InlineData("{\"sprk_domain\":\"Billing\"}", "\"Billing\" (a JSON String, not a sprk_policydomain value)")]
    public void DomainRefusal_OfAnotherDomainsRow_NamesTheCodeTheIdAndTheLiveDomain(string row, string expectedDomain)
    {
        RuleDomains.IsOntologyPolicy(Row(row)).Should().BeFalse();

        var refusal = PolicyComparison.DomainRefusal(Know, Row(row));

        refusal.Should().Contain(Know.Code).And.Contain(Know.PolicyId.ToString("D")).And.Contain($"sprk_domain is {expectedDomain}")
            .And.Contain("not an Ontology policy").And.Contain("an administrator must resolve");
    }

    [Fact]
    public void DomainRefusal_OfAnOntologyRow_IsRefused_ThereIsNoCollision()
    {
        var act = () => PolicyComparison.DomainRefusal(Know, Row("{\"sprk_domain\":null}"));

        act.Should().Throw<ArgumentException>().WithMessage("*Ontology policy*");
    }

    [Fact]
    public void InSyncRows_HaveNoDifferences_AndEnabledIsNotCompared()
    {
        foreach (var p in PolicyDefinition.Embedded.SelectMany(d => d.Policies))
        {
            PolicyComparison.PolicyDiffs(p, InSyncPolicy(p), Option).Should().BeEmpty(p.Code);
            PolicyComparison.PolicyDiffs(p, InSyncPolicy(p) with { Enabled = true }, Option).Should().BeEmpty("sprk_enabled is the owner's switch");
            foreach (var v in p.Versions)
            {
                PolicyComparison.VersionDiffs(p, v, InSyncVersion(p, v), Option, includeEnd: true).Should().BeEmpty($"{p.Code} v{v.VersionNumber}");
            }
        }
    }

    [Fact]
    public void PolicyDiffs_NameEachDifferingColumn()
    {
        var p = Know;
        var live = InSyncPolicy(p) with { Priority = 1, Name = "x", CurrentVersionId = p.Versions[0].VersionId, Lane = 7 };

        PolicyComparison.PolicyDiffs(p, live, Option).Select(d => d.Column)
            .Should().BeEquivalentTo("sprk_priority", "sprk_name", "sprk_currentversion", "sprk_lane");
    }

    [Fact]
    public void PolicyDiffs_ALabelTheLiveColumnLacks_IsADifference_NotAnException()
    {
        PolicyComparison.PolicyDiffs(Know, InSyncPolicy(Know), (_, _, _) => null).Should().NotBeEmpty();
    }

    [Fact]
    public void VersionDiffs_AreImmutableDrifts_AndIgnoreFormattingAndKeyOrder()
    {
        var p = Know;
        var v = p.Versions[2];
        var reordered = new JsonObject();
        foreach (var property in JsonNode.Parse(v.RuleBodyCompact)!.AsObject().Reverse())
        {
            reordered[property.Key] = property.Value?.DeepClone();
        }

        var same = InSyncVersion(p, v) with { RuleBody = reordered.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) };
        PolicyComparison.VersionDiffs(p, v, same, Option, includeEnd: true).Should().BeEmpty();

        var drifted = InSyncVersion(p, v) with { MessageTemplate = "x", StateCode = 1, PolicyId = Owner, RuleBody = "{" };
        PolicyComparison.VersionDiffs(p, v, drifted, Option, includeEnd: false)
            .Should().BeEquivalentTo("sprk_messagetemplate", "statecode", "sprk_policy", "sprk_rulebody");
    }

    [Fact]
    public void EndAction_NoneStampOrDrift()
    {
        var p = Know;
        var v1 = p.Versions[0];
        var v3 = p.Versions[2];
        var v1Row = InSyncVersion(p, v1);

        PolicyComparison.EndAction(p, v1, v1Row).Should().Be(PolicyVersionEnd.None);
        PolicyComparison.EndAction(p, v1, v1Row with { InForceTo = "2026-10-22T00:00:00.000Z" }).Should().Be(PolicyVersionEnd.None);
        PolicyComparison.EndAction(p, v1, v1Row with { InForceTo = null }).Should().Be(PolicyVersionEnd.Stamp);
        PolicyComparison.EndAction(p, v1, v1Row with { InForceTo = "2026-12-31T00:00:00Z" }).Should().Be(PolicyVersionEnd.Drift);
        PolicyComparison.EndAction(p, v3, InSyncVersion(p, v3)).Should().Be(PolicyVersionEnd.None);
        PolicyComparison.EndAction(p, v3, InSyncVersion(p, v3) with { InForceTo = "2026-12-31T00:00:00Z" }).Should().Be(PolicyVersionEnd.Drift, "the current version has no end");
        PolicyComparison.EndDiff(p, v1, v1Row with { InForceTo = null }).Should().Contain("expected='2026-10-22T00:00:00Z'");
    }

    [Fact]
    public void AdministratorChangeOf_RetiredPublishedOrNone()
    {
        var p = Know;
        var adminVersion = Guid.NewGuid();
        var pointed = InSyncVersion(p, p.Current) with { InForceTo = null };

        PolicyComparison.AdministratorChangeOf(p, 1, p.Current.VersionId, null).Should().Be(PolicyAdministratorChange.Retired, "statecode not 0 is a retire");
        PolicyComparison.AdministratorChangeOf(p, 0, adminVersion, pointed).Should().Be(PolicyAdministratorChange.Published);

        // must not fire: a pointer inside the definition, or one naming an absent, foreign, inactive or ended version
        PolicyComparison.AdministratorChangeOf(p, 0, adminVersion, pointed with { InForceTo = "2026-12-15T00:00:00Z" })
            .Should().Be(PolicyAdministratorChange.None, "an ended current version is refused by the nightly job, so it is not an administrator's publish");
        PolicyComparison.AdministratorChangeOf(p, 0, p.Versions[0].VersionId, InSyncVersion(p, p.Versions[0])).Should().Be(PolicyAdministratorChange.None);
        PolicyComparison.AdministratorChangeOf(p, 0, null, null).Should().Be(PolicyAdministratorChange.None);
        PolicyComparison.AdministratorChangeOf(p, 0, adminVersion, null).Should().Be(PolicyAdministratorChange.None);
        PolicyComparison.AdministratorChangeOf(p, 0, adminVersion, pointed with { PolicyId = Owner }).Should().Be(PolicyAdministratorChange.None);
        PolicyComparison.AdministratorChangeOf(p, 0, adminVersion, pointed with { StateCode = 1 }).Should().Be(PolicyAdministratorChange.None);
    }

    [Fact]
    public void JudgesEnd_AfterAPublish_SkipsOnlyTheDefinitionsCurrentVersion()
    {
        var p = Know;

        p.Versions.Should().OnlyContain(v => PolicyComparison.JudgesEnd(PolicyAdministratorChange.None, p, v));
        p.Versions.Should().OnlyContain(v => !PolicyComparison.JudgesEnd(PolicyAdministratorChange.Retired, p, v));
        p.Versions.Where(v => PolicyComparison.JudgesEnd(PolicyAdministratorChange.Published, p, v))
            .Should().BeEquivalentTo(p.Versions.Where(v => v.VersionId != p.Current.VersionId));

        var endedByThePublish = InSyncVersion(p, p.Current) with { InForceTo = "2026-12-01T00:00:00Z" };
        PolicyComparison.VersionDiffs(p, p.Current, endedByThePublish, Option, PolicyAdministratorChange.Published).Should().BeEmpty();
        PolicyComparison.VersionDiffs(p, p.Current, endedByThePublish, Option, PolicyAdministratorChange.None).Should().ContainSingle(d => d.StartsWith("sprk_inforceto", StringComparison.Ordinal));
        PolicyComparison.JudgesPolicyColumns(PolicyAdministratorChange.Published).Should().BeFalse();
        PolicyComparison.JudgesVersions(PolicyAdministratorChange.Published).Should().BeTrue();
    }
}
