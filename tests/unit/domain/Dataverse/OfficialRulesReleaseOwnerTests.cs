// spaarke-rules-engine-r1 Q-700-1 (owner 2026-12-10, uac-r2 conditions 2026-12-10): an OFFICIAL rules release — the sprk_ruleset
// release row and its sprk_storedfile bundle — is Spaarke product content, owned by the named, memberless "Spaarke Product Content
// Owners" team in the ROOT business unit. Only the release importer's own question (RecordOwnershipContext.ForOfficialRulesRelease)
// gets that answer; every other question about a hard-deny row, ebilling's RuleSetService included, keeps the restricted-content
// rule, so an answer in the root still refuses. Fail closed: a team that is missing, ambiguous, outside the root, a default or
// non-Owner team, or has a member refuses — never the root's default team. The REAL resolver over the shared ownership directory.

using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Xunit;
using FakeDirectory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

[Trait("status", "task-700-rules-engine-r1")]
public class OfficialRulesReleaseOwnerTests
{
    private static readonly Guid RootBu = FakeDirectory.GeneralBu;
    private static readonly Guid RootDefaultTeam = FakeDirectory.GeneralTeam;
    private static readonly Guid CustomerBu = FakeDirectory.ChildBu;
    private static readonly Guid CustomerContentTeam = FakeDirectory.RestrictedContentTeam;
    private static readonly Guid ProductTeam = Guid.Parse("70070070-0001-4000-8000-000000000001");
    private static readonly Guid CustomerUser = Guid.Parse("70070070-0001-4000-8000-0000000000e1");
    private static readonly Guid CustomerUserOid = Guid.Parse("70070070-0001-4000-8000-0000000000e2");
    private static readonly string TeamName = ProductContentOwnerTeam.DefaultOwnerTeamName;

    /// <summary>The standard directory plus the product team in the root, decoys of the name that must never match (an Access team
    /// and a default team, in the root, inserted first), and a user homed in the customer's top unit.</summary>
    private static FakeDirectory World(bool withProductTeam = true)
    {
        var directory = FakeDirectory.Standard()
            .WithUser(CustomerUser, CustomerUserOid, CustomerBu)
            .WithTeam(Guid.NewGuid(), RootBu, isDefault: false, teamType: 1, TeamName);
        return withProductTeam ? directory.WithTeam(ProductTeam, RootBu, isDefault: false, teamType: 0, TeamName) : directory;
    }

    private static Task<RecordOwnerResolution> AskAsync(FakeDirectory directory, RecordOwnershipContext context) =>
        directory.Resolver().ResolveOwnerAsync(context, CancellationToken.None);

    // ── The answer ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Q-700-1 must fire: an Official release row is owned by the product content team in the root, never the root's default team")]
    [InlineData("sprk_ruleset")]
    [InlineData("sprk_storedfile")]
    public async Task AnOfficialReleaseRow_IsOwnedByTheProductContentTeamInTheRoot(string table)
    {
        var resolution = await AskAsync(World(), RecordOwnershipContext.ForOfficialRulesRelease(table));

        resolution.IsOwned.Should().BeTrue();
        resolution.OwningTeamId.Should().Be(ProductTeam);
        resolution.OwningTeamId.Should().NotBe(RootDefaultTeam);
        resolution.IsSecureOwner.Should().BeFalse();
    }

    [Fact(DisplayName = "Q-700-1: the person who asked is recorded and decides nothing about the owner")]
    public async Task TheRequester_IsRecorded_AndDecidesNothing()
    {
        var context = RecordOwnershipContext.ForOfficialRulesRelease("sprk_storedfile") with { RequestedBy = RecordRequester.Of(systemUserId: CustomerUser) };

        var resolution = await AskAsync(World(), context);

        resolution.OwningTeamId.Should().Be(ProductTeam);
        resolution.CreatedByPerson.Should().Be(CustomerUser);
    }

    // ── Fail closed ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Q-700-1 fail closed: no product content team refuses (not the root's default team)")]
    public async Task TeamMissing_Refuses()
    {
        var resolution = await AskAsync(World(withProductTeam: false), RecordOwnershipContext.ForOfficialRulesRelease("sprk_ruleset"));

        resolution.IsRefused.Should().BeTrue();
        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.ProductContentOwnerTeamUnresolved);
        resolution.Reason.Should().Contain(nameof(ProductContentOwnerTeamStatus.OwnerTeamNotFound));
    }

    [Fact(DisplayName = "Q-700-1 fail closed: a default team carrying the name is not the team (refuses)")]
    public async Task OnlyADefaultTeamOfTheName_Refuses()
    {
        var directory = World(withProductTeam: false).WithTeam(Guid.NewGuid(), RootBu, isDefault: true, teamType: 0, TeamName);

        var resolution = await AskAsync(directory, RecordOwnershipContext.ForOfficialRulesRelease("sprk_ruleset"));

        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.ProductContentOwnerTeamUnresolved);
    }

    [Fact(DisplayName = "Q-700-1 fail closed: two product content teams in the root refuse rather than choosing one")]
    public async Task TwoTeams_Refuses()
    {
        var directory = World().WithTeam(Guid.NewGuid(), RootBu, isDefault: false, teamType: 0, TeamName);

        var resolution = await AskAsync(directory, RecordOwnershipContext.ForOfficialRulesRelease("sprk_ruleset"));

        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.ProductContentOwnerTeamUnresolved);
        resolution.Reason.Should().Contain(nameof(ProductContentOwnerTeamStatus.OwnerTeamAmbiguous));
    }

    [Fact(DisplayName = "Q-700-1 fail closed: a team with a member refuses")]
    public async Task TeamWithAMember_Refuses()
    {
        var directory = World().WithTeamMember(ProductTeam, CustomerUser);

        var resolution = await AskAsync(directory, RecordOwnershipContext.ForOfficialRulesRelease("sprk_storedfile"));

        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.ProductContentOwnerTeamUnresolved);
        resolution.Reason.Should().Contain(nameof(ProductContentOwnerTeamStatus.OwnerTeamHasMembers));
    }

    [Fact(DisplayName = "Q-700-1 fail closed: the team in a non-root unit refuses, alone or beside one in the root")]
    public async Task TeamOutsideTheRoot_Refuses()
    {
        var alone = World(withProductTeam: false).WithTeam(Guid.NewGuid(), CustomerBu, isDefault: false, teamType: 0, TeamName);
        var beside = World().WithTeam(Guid.NewGuid(), CustomerBu, isDefault: false, teamType: 0, TeamName);

        foreach (var directory in new[] { alone, beside })
        {
            var resolution = await AskAsync(directory, RecordOwnershipContext.ForOfficialRulesRelease("sprk_ruleset"));
            resolution.RefusalCode.Should().Be(RecordOwnerRefusal.ProductContentOwnerTeamUnresolved);
            resolution.Reason.Should().Contain(nameof(ProductContentOwnerTeamStatus.OwnerTeamOutsideRootBusinessUnit));
        }
    }

    [Fact(DisplayName = "Q-700-1 fail closed: a question that has gained a parent or a caller is not the importer's and refuses")]
    public async Task AWidenedQuestion_Refuses()
    {
        var official = RecordOwnershipContext.ForOfficialRulesRelease("sprk_ruleset");
        var widened = new[]
        {
            official with { CallerObjectId = CustomerUserOid },
            official with { CallerSystemUserId = CustomerUser },
            official with { Parents = new[] { new RecordOwnershipParent("sprk_matter", Guid.NewGuid()) } },
            official with { TargetEntityLogicalName = "sprk_matter", TargetRecordId = Guid.NewGuid() },
            official with { ChildEntityLogicalName = "sprk_policy" },
            official with { WhenUnfiled = UnfiledOwnership.KeepCreator },
        };

        foreach (var context in widened)
        {
            var resolution = await AskAsync(World(), context);
            resolution.RefusalCode.Should().Be(RecordOwnerRefusal.ProductContentOwnerTeamUnresolved);
        }
    }

    [Theory(DisplayName = "Q-700-1: only the two release tables can be asked the Official question")]
    [InlineData("sprk_policy")]
    [InlineData("sprk_policyversion")]
    [InlineData("sprk_procedureassignment")]
    [InlineData("sprk_document")]
    public void TheFactory_RefusesEveryOtherTable(string table)
    {
        var act = () => RecordOwnershipContext.ForOfficialRulesRelease(table);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TheReleaseTables_AreExactlyTheRuleSetAndTheStoredFile()
    {
        RecordOwnershipResolver.ProductContentTables.Should().BeEquivalentTo("sprk_ruleset", "sprk_storedfile");
        RecordOwnershipResolver.ProductContentTables.Should().OnlyContain(t => RecordOwnershipResolver.IsRestrictedContentTable(t));
    }

    // ── Must not fire: every other question keeps the restricted-content rule ────────────────────────────────────────

    [Theory(DisplayName = "Q-700-1 must not fire: another hard-deny row answered at the root still refuses, with the product team present")]
    [InlineData("sprk_policy")]
    [InlineData("sprk_storedfile")]
    [InlineData("sprk_ruleset")]
    public async Task AnOrdinaryHardDenyQuestionAnsweredAtTheRoot_StillRefuses(string table)
    {
        // The standard caller is homed in the ROOT business unit, as the importing administrator is on DEV.
        var resolution = await AskAsync(World(), RuleSetService.ContentOwnerContext(table, FakeDirectory.CallerOid));

        resolution.IsRefused.Should().BeTrue();
        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved);
        resolution.Reason.Should().Contain(nameof(RestrictedContentOwnerTeamStatus.AnswerIsRootBusinessUnit));
    }

    [Theory(DisplayName = "Q-700-1 must not fire: ebilling's rule set, policy and version questions keep the customer's restricted-content team")]
    [InlineData(RuleSetService.RuleSetEntity)]
    [InlineData(RuleSetService.PolicyEntity)]
    [InlineData(RuleSetService.VersionEntity)]
    public async Task EbillingQuestions_KeepTheCustomerTeam(string table)
    {
        var context = RuleSetService.ContentOwnerContext(table, CustomerUserOid);

        var resolution = await AskAsync(World(), context);

        context.OfficialRulesRelease.Should().BeFalse();
        resolution.OwningTeamId.Should().Be(CustomerContentTeam);
        resolution.OwningTeamId.Should().NotBe(ProductTeam);
    }

    [Fact(DisplayName = "Q-700-1: the importer asks the Official question only for Official scope; any other scope takes the customer path")]
    public async Task TheImportersQuestion_IsOfficialOnlyForOfficialScope()
    {
        var official = ReleaseImporter.OwnerQuestionOf(ReleaseManifestRow.ScopeOfficial, FakeDirectory.CallerOid);
        official.OfficialRulesRelease.Should().BeTrue();
        official.ChildEntityLogicalName.Should().Be("sprk_ruleset");
        official.CallerObjectId.Should().BeNull("the caller's business unit decides nothing for product content");
        official.RequestedBy!.ObjectId.Should().Be(FakeDirectory.CallerOid, "the approving administrator is recorded (sprk_createdbyperson) and decides nothing");

        var other = ReleaseImporter.OwnerQuestionOf(ReleaseManifestRow.ScopeOfficial + 1, CustomerUserOid);
        other.OfficialRulesRelease.Should().BeFalse();
        other.ChildEntityLogicalName.Should().Be("sprk_ruleset");
        other.CallerObjectId.Should().Be(CustomerUserOid, "a non-Official release keeps the hard-deny row's own question (RuleSetService.ContentOwnerContext)");
        (await AskAsync(World(), other)).OwningTeamId.Should().Be(CustomerContentTeam);

        var rootCaller = await AskAsync(World(), ReleaseImporter.OwnerQuestionOf(ReleaseManifestRow.ScopeOfficial + 1, FakeDirectory.CallerOid));
        rootCaller.RefusalCode.Should().Be(RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved);
    }
}
