using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Chat.Gate;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles.AgentProfileTestData;

namespace Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;

/// <summary>
/// The caller's profile resolution (specialist-legal-agents-contracts-r2 task 011; spec FR-09, NFR-01). The REAL
/// <c>CallerSystemUserResolver</c>, <see cref="AgentProfileStore"/>, <see cref="AgentProfileCompiler"/> and
/// <see cref="AgentProfileResolver"/> run over a hand-written identity map and an in-memory Dataverse that APPLIES each query's
/// criteria and column set (so a store that forgot the caller filter, or read a column it never asked for, fails here). Data is
/// synthetic.
///
/// In scope: a resolved caller gets the compiled profile of the firm layer plus their own person layer, with the versions compiled;
/// two callers in the same firm get no bleed (also when they resolve at once); an unresolved caller (no principal, no oid, no active
/// user) gets CALLER_UNRESOLVED and nothing is read; no firm layer (none, inactive, never activated, a person layer alone) is
/// NO_PROFILE and never a default; unusable data (a row that is not the caller's even when the data layer hands it back, an unparsable
/// body, a body that claims another layer, a repeated or incomplete firm layer, a version that is missing or another profile's) is
/// PROFILE_INVALID; a failed read is PROFILE_UNAVAILABLE and never NO_PROFILE; the caller's own cancellation propagates; the matter
/// layer applies only for the matter asked for; a Role layer applies only through the caller's own Person row's link, and a link that
/// cannot be followed refuses (owner decision 2026-12-07); the tool list a person layer states can narrow the
/// firm's and never add to it.
/// </summary>
public class AgentProfileResolverTests
{
    // =========================================================================================
    // A resolved caller gets their compiled profile
    // =========================================================================================

    [Fact]
    public async Task ResolveAsync_ResolvedCallerWithFirmAndPersonLayers_ReturnsThatCallersCompiledProfile()
    {
        var rig = new AgentProfileTestRig();
        var firm = rig.AddFirm();
        var person = rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeTrue();
        result.RefusalCode.Should().BeNull();
        result.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm, ProfileLayerKind.Person);
        result.Profile.Positions.Select(p => p.Text).Should().Contain(["Two years from disclosure.", "Alpha person position."]);
        result.Profile.AllowedTools.Should().Equal("export_playbook", "review_contract", "review_nda");
        result.Profile.VersionHash.Should().StartWith("sha256:");
        result.Versions.Should().Equal(
            new AgentProfileLayerVersion(ProfileLayerKind.Firm, firm.ProfileId, firm.VersionId, 1),
            new AgentProfileLayerVersion(ProfileLayerKind.Person, person.ProfileId, person.VersionId, 1));
    }

    [Fact]
    public async Task ResolveAsync_CallerWithNoPersonLayer_GetsTheFirmProfileOnly()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerBUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Bravo person position.", "person")));

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeTrue("the firm baseline is every caller's profile");
        result.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm);
        result.Profile.Positions.Select(p => p.Text).Should().NotContain("Bravo person position.");
    }

    [Fact]
    public async Task ResolveAsync_TwoCallersWithDifferentPersonLayers_EachGetsOnlyTheirOwn()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var a = rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));
        var b = rig.AddPerson(CallerBUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Bravo person position.", "person")));

        // Several rounds, both callers at once: a store or resolver that kept the first caller's answer would show here.
        for (var round = 0; round < 5; round++)
        {
            var results = await Task.WhenAll(
                rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None),
                rig.Resolver.ResolveAsync(Principal(CallerBOid), null, CancellationToken.None));

            var forA = results[0];
            var forB = results[1];
            forA.Profile!.Positions.Select(p => p.Text).Should().Contain("Alpha person position.").And.NotContain("Bravo person position.");
            forB.Profile!.Positions.Select(p => p.Text).Should().Contain("Bravo person position.").And.NotContain("Alpha person position.");
            forA.Versions.Select(v => v.ProfileId).Should().Contain(a.ProfileId).And.NotContain(b.ProfileId);
            forB.Versions.Select(v => v.ProfileId).Should().Contain(b.ProfileId).And.NotContain(a.ProfileId);
            forA.Profile.VersionHash.Should().NotBe(forB.Profile.VersionHash);
        }
    }

    // =========================================================================================
    // CALLER_UNRESOLVED
    // =========================================================================================

    [Theory]
    [InlineData("no-principal")]
    [InlineData("no-oid-claim")]
    [InlineData("oid-with-no-active-user")]
    public async Task ResolveAsync_CallerNotResolvedToAUser_RefusesCallerUnresolvedAndReadsNothing(string scenario)
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));
        var caller = scenario switch
        {
            "no-principal" => null,
            "no-oid-claim" => new ClaimsPrincipal(new ClaimsIdentity([new Claim("name", "nobody")], "test")),
            _ => Principal(Guid.Parse("11000000-0000-4000-8000-0000000000ff")),
        };

        var result = await rig.Resolver.ResolveAsync(caller, matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeFalse();
        result.Profile.Should().BeNull("an unknown caller is never given a profile, a default or anyone else's");
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.CallerUnresolved).And.Be("CALLER_UNRESOLVED");
        rig.Data.Queries.Should().Be(0, "no identity, no read: nothing is looked up by a guess");
    }

    // =========================================================================================
    // NO_PROFILE
    // =========================================================================================

    [Fact]
    public async Task ResolveAsync_NoFirmLayerButTheCallerHasAPersonLayer_RefusesNoProfile()
    {
        var rig = new AgentProfileTestRig();
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.IsResolved.Should().BeFalse();
        result.Profile.Should().BeNull("a person layer alone is not a profile and no default is supplied");
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.NoProfile).And.Be("NO_PROFILE");
    }

    [Fact]
    public async Task ResolveAsync_NoProfileRowsAtAll_RefusesNoProfile()
    {
        var rig = new AgentProfileTestRig();

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.NoProfile);
        result.Profile.Should().BeNull();
    }

    [Fact]
    public async Task ResolveAsync_FirmProfileNeverActivated_RefusesNoProfile()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm(activated: false);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.NoProfile, "a row with no current version has nothing in force");
    }

    [Fact]
    public async Task ResolveAsync_FirmProfileDeactivated_RefusesNoProfile()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm(state: 1);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.NoProfile, "a retired profile is not in force");
    }

    // =========================================================================================
    // PROFILE_INVALID: data that exists and cannot be used
    // =========================================================================================

    [Fact]
    public async Task ResolveAsync_DataLayerReturnsAnotherCallersPersonRow_RefusesProfileInvalidAndNeverCompilesIt()
    {
        var rig = new AgentProfileTestRig { IgnoreCriteria = true };
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));
        var other = rig.AddPerson(CallerBUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Bravo person position.", "person")));

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.Profile.Should().BeNull("a row that is not the caller's fails the second check even when the first was bypassed");
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        result.Detail.Should().Contain(other.ProfileId.ToString(), "the fault names the row by id")
            .And.NotContain("Bravo person position.", "never the content");
    }

    [Fact]
    public async Task ResolveAsync_DataLayerReturnsAnotherMattersLayer_RefusesProfileInvalid()
    {
        var rig = new AgentProfileTestRig { IgnoreCriteria = true };
        rig.AddFirm();
        rig.AddMatter(MatterTwo, Layer(ProfileLayerKind.Matter, Position("nda.residuals", "Matter two position.", "matter")));

        var forMatterOne = await rig.Resolver.ResolveAsync(Principal(CallerAOid), MatterOne, CancellationToken.None);
        var withNoMatter = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        forMatterOne.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        withNoMatter.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid, "a matter layer nobody asked for is never applied");
    }

    [Fact]
    public async Task ResolveAsync_LayerBodyThatDoesNotParse_RefusesProfileInvalid()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddRaw(ProfileLayerKind.Person, owner: CallerAUser, json: """{"layer":"person","positions":""");

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        result.Profile.Should().BeNull("the firm alone is not substituted for a person layer that cannot be read");
    }

    [Fact]
    public async Task ResolveAsync_PersonRowWhoseBodyClaimsToBeTheFirmLayer_RefusesProfileInvalid()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddRaw(ProfileLayerKind.Person, owner: CallerAUser, json: JsonSerializer.Serialize(FirmBody()));

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid, "a layer is what its row says it is, never what its body claims");
    }

    [Fact]
    public async Task ResolveAsync_TwoActiveFirmRows_RefusesProfileInvalidRatherThanPickingOne()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddFirm();

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        result.Profile.Should().BeNull();
    }

    [Fact]
    public async Task ResolveAsync_FirmLayerThatStatesNoAuthority_RefusesProfileInvalid()
    {
        var rig = new AgentProfileTestRig();
        rig.AddRaw(ProfileLayerKind.Firm, owner: null, json: """{"layer":"firm","positions":[]}""");

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid, "the compiler refuses an incomplete firm layer and the resolver supplies no default");
    }

    [Fact]
    public async Task ResolveAsync_VersionThatBelongsToAnotherProfile_RefusesProfileInvalid()
    {
        var rig = new AgentProfileTestRig();
        var firm = rig.AddFirm();
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));
        rig.Data.Replace(firm.VersionId, e => e["sprk_agentprofile"] = new EntityReference("sprk_agentprofile", Guid.NewGuid()));

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
    }

    [Fact]
    public async Task ResolveAsync_CurrentVersionRowMissing_RefusesProfileInvalidNotNoProfile()
    {
        var rig = new AgentProfileTestRig();
        var firm = rig.AddFirm();
        rig.Data.Remove(firm.VersionId);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid, "a profile that names a version that is gone is a data fault, not an absent profile");
    }

    [Fact]
    public async Task ResolveAsync_CurrentVersionDeactivated_RefusesProfileInvalid()
    {
        var rig = new AgentProfileTestRig();
        var firm = rig.AddFirm();
        rig.Data.Replace(firm.VersionId, e => e["statecode"] = new OptionSetValue(1));

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
    }

    // =========================================================================================
    // PROFILE_UNAVAILABLE and cancellation
    // =========================================================================================

    [Fact]
    public async Task ResolveAsync_ProfileStoreFails_RefusesProfileUnavailableNotNoProfile()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Data.Fault = new InvalidOperationException("simulated Dataverse fault");

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
        result.Profile.Should().BeNull();
        result.Detail.Should().NotContain("simulated Dataverse fault", "the exception text is not surfaced");
    }

    [Fact]
    public async Task ResolveAsync_CallerCancelsDuringTheRead_PropagatesCancellationInsteadOfRefusing()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        rig.Data.Fault = new OperationCanceledException(cts.Token);

        var act = () => rig.Resolver.ResolveAsync(Principal(CallerAOid), null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ResolveAsync_StoreCancelsWithoutTheCallerCancelling_RefusesAsUnavailable()
    {
        // Negative control for the 2026-12-06 review finding: a cancellation the caller did not ask for (a store-side
        // timeout) is a store failure, so the caller gets PROFILE_UNAVAILABLE, never an unhandled exception.
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Data.Fault = new TaskCanceledException("store timeout");

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.IsResolved.Should().BeFalse();
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
    }

    // =========================================================================================
    // The matter layer, and the Role layer through the Person row's link
    // =========================================================================================

    [Fact]
    public async Task ResolveAsync_WithAMatter_AppliesThatMattersLayerAndNoOther()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddMatter(MatterOne, Layer(ProfileLayerKind.Matter, Position("nda.residuals", "Matter one position.", "matter")));
        rig.AddMatter(MatterTwo, Layer(ProfileLayerKind.Matter, Position("nda.residuals", "Matter two position.", "matter")));

        var forOne = await rig.Resolver.ResolveAsync(Principal(CallerAOid), MatterOne, CancellationToken.None);
        var forNone = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        forOne.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm, ProfileLayerKind.Matter);
        forOne.Profile.Positions.Select(p => p.Text).Should().Contain("Matter one position.").And.NotContain("Matter two position.");
        forNone.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm);
    }

    // Role layer (owner decision 2026-12-07): a Person row names its Role row in sprk_roleprofile; nothing else selects a role.

    private static ProfileLayer RoleBody() => new()
    {
        Kind = ProfileLayerKind.Role,
        GateFloor = GateRiskTier.Tier3,
        AllowedTools = ["review_nda"],
        Positions = [Position("nda.residuals", "Role position.", "role")],
    };

    [Fact]
    public async Task ResolveAsync_PersonRowNamingARole_AppliesThatRoleBetweenFirmAndPerson()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var role = rig.AddRole(RoleBody());
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.term", "Person term.", "person")), roleProfile: role.ProfileId);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.IsResolved.Should().BeTrue();
        result.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm, ProfileLayerKind.Role, ProfileLayerKind.Person);
        result.Profile.Positions.Select(p => p.Text).Should().Contain("Role position.");
        result.Profile.GateFloor.Should().Be(GateRiskTier.Tier3, "the role's floor raises the firm's Tier2a");
        result.Profile.AllowedTools.Should().Equal("review_nda");
    }

    [Fact]
    public async Task ResolveAsync_PersonRowWithNoActiveVersionOfItsOwn_StillAppliesItsRole()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var role = rig.AddRole(RoleBody());
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person), roleProfile: role.ProfileId, activated: false);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm, ProfileLayerKind.Role);
    }

    [Fact]
    public async Task ResolveAsync_ARoleRowNoPersonRowOfTheCallerNames_IsNeverApplied()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var role = rig.AddRole(RoleBody());
        rig.AddPerson(CallerBUser, Layer(ProfileLayerKind.Person), roleProfile: role.ProfileId);
        rig.AddPerson(CallerCUser, Layer(ProfileLayerKind.Person));

        var forA = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);
        var forC = await rig.Resolver.ResolveAsync(Principal(CallerCOid), null, CancellationToken.None);
        var forB = await rig.Resolver.ResolveAsync(Principal(CallerBOid), null, CancellationToken.None);

        forA.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm);
        forA.Profile.Positions.Select(p => p.Text).Should().NotContain("Role position.");
        forA.Profile.AllowedTools.Should().HaveCount(3, "B's role is not applied to A, who has no Person row");
        forC.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm, ProfileLayerKind.Person);
        forC.Profile.AllowedTools.Should().HaveCount(3, "B's role is not applied to C, whose Person row names none");
        forB.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm, ProfileLayerKind.Role, ProfileLayerKind.Person);
    }

    [Fact]
    public async Task ResolveAsync_RoleLinkToAMissingRow_RefusesAsInvalid()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person), roleProfile: Guid.NewGuid());

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.IsResolved.Should().BeFalse("skipping a linked role could drop its locks or its floor");
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
    }

    [Fact]
    public async Task ResolveAsync_RoleLinkToAnInactiveRole_RefusesAsInvalid()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var role = rig.AddRole(RoleBody(), state: 1);
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person), roleProfile: role.ProfileId);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
    }

    [Fact]
    public async Task ResolveAsync_RoleLinkToAnotherAttorneysPersonRow_RefusesAndNeverAppliesTheirPositions()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var bPerson = rig.AddPerson(CallerBUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Bravo private position.", "person")));
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person), roleProfile: bPerson.ProfileId);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.IsResolved.Should().BeFalse();
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        result.Profile.Should().BeNull("a link to a row that is not a Role row never pulls that row's positions in");
    }

    [Fact]
    public async Task ResolveAsync_RoleLinkToAFirmRow_RefusesAsInvalid()
    {
        var rig = new AgentProfileTestRig();
        var firm = rig.AddFirm();
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person), roleProfile: firm.ProfileId);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
    }

    [Fact]
    public async Task ResolveAsync_LinkedRoleNeverActivated_ContributesNothing()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var role = rig.AddRole(RoleBody(), activated: false);
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person), roleProfile: role.ProfileId);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm, ProfileLayerKind.Person);
    }

    [Fact]
    public async Task ResolveAsync_RoleLinkOnAFirmRow_IsIgnored()
    {
        var rig = new AgentProfileTestRig();
        var firm = rig.AddFirm();
        var role = rig.AddRole(RoleBody());
        rig.Data.Replace(firm.ProfileId, row => row["sprk_roleprofile"] = new EntityReference(AgentProfileStore.ProfileEntity, role.ProfileId));

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.Profile!.Layers.Should().Equal(ProfileLayerKind.Firm);
        result.Profile.AllowedTools.Should().HaveCount(3);
    }

    [Fact]
    public async Task ResolveAsync_DataLayerIgnoresFilters_WithARoleLink_StillRefuses()
    {
        var rig = new AgentProfileTestRig { IgnoreCriteria = true };
        rig.AddFirm();
        var role = rig.AddRole(RoleBody());
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person), roleProfile: role.ProfileId);

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
    }

    [Fact]
    public async Task ResolveAsync_LinkedRoleWhoseActiveVersionIsAnotherProfiles_RefusesAsInvalid()
    {
        // The version checks reach the Role layer too (review 2026-12-07): a role row pointing at the caller's own Person version
        // must not borrow it.
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var role = rig.AddRole(RoleBody());
        var person = rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person), roleProfile: role.ProfileId);
        rig.Data.Replace(role.ProfileId, row => row["sprk_activeversion"] = new EntityReference(AgentProfileStore.VersionEntity, person.VersionId));

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
    }
    [Fact]
    public async Task ResolveAsync_NoRoleLink_RunsNoRoleQuery()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddRole(RoleBody());
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person));

        await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);

        rig.Data.Queries.Should().Be(2, "profile rows and versions only; the role read runs only when a Person row names a role");
    }

    // =========================================================================================
    // The tool list: a lower layer narrows, never adds
    // =========================================================================================

    [Fact]
    public async Task ResolveToolAccessAsync_PersonLayerListingAToolOutsideTheFirmsList_NeverAddsIt()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, new ProfileLayer { Kind = ProfileLayerKind.Person, AllowedTools = ["review_nda", "not_a_firm_tool"] });

        var forA = await rig.Resolver.ResolveToolAccessAsync(Principal(CallerAOid), CancellationToken.None);
        var forB = await rig.Resolver.ResolveToolAccessAsync(Principal(CallerBOid), CancellationToken.None);

        forA.IsResolved.Should().BeTrue();
        forA.AllowedTools.Should().Equal("review_nda");
        forB.AllowedTools.Should().Equal("export_playbook", "review_contract", "review_nda");
    }

    [Theory]
    [InlineData(false, "CALLER_UNRESOLVED")]
    [InlineData(true, "NO_PROFILE")]
    public async Task ResolveToolAccessAsync_Refusal_CarriesTheCodeAndListsNoTool(bool callerKnown, string expectedCode)
    {
        var rig = new AgentProfileTestRig();
        var caller = callerKnown ? Principal(CallerAOid) : null;

        var result = await rig.Resolver.ResolveToolAccessAsync(caller, CancellationToken.None);

        result.IsResolved.Should().BeFalse();
        result.RefusalCode.Should().Be(expectedCode);
        result.AllowedTools.Should().BeEmpty();
    }

    // =========================================================================================
    // CALLER_EXTERNAL (uac-r2 F1): agent profiles are internal-only
    // =========================================================================================

    /// <summary>A principal with an oid and, when given, a B2B-guest style UPN (<c>#EXT#</c>).</summary>
    private static ClaimsPrincipal GuestPrincipal(Guid oid, string upn) =>
        new(new ClaimsIdentity([new Claim("oid", oid.ToString("D")), new Claim("upn", upn), new Claim("tid", TenantId)], "test"));

    [Fact]
    public async Task ResolveAsync_ACallerFlaggedExternal_RefusesCallerExternal_AndReadsNoProfileRow()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));
        rig.Identity.External.Add(CallerAUser);

        var result = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: MatterOne, CancellationToken.None);
        var uncached = await rig.Resolver.ResolveUncachedAsync(Principal(CallerAOid), matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeFalse();
        result.Profile.Should().BeNull("a flagged external caller is never given the firm's, a role's or an attorney's positions");
        result.Versions.Should().BeEmpty();
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.CallerExternal).And.Be("CALLER_EXTERNAL");
        uncached.RefusalCode.Should().Be(AgentProfileResolutionCodes.CallerExternal);
        rig.Data.Queries.Should().Be(0, "the caller is refused before any profile row is read");
    }

    [Fact]
    public async Task ResolveToolAccessAsync_ACallerFlaggedExternal_ListsNoTool()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Identity.External.Add(CallerAUser);

        var result = await rig.Resolver.ResolveToolAccessAsync(Principal(CallerAOid), CancellationToken.None);

        result.IsResolved.Should().BeFalse();
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.CallerExternal);
        result.AllowedTools.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_ACallerFlaggedExternal_IsRefusedEvenWithACachedEntryFromBeforeTheFlag()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        (await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None)).IsResolved.Should().BeTrue();

        rig.Identity.External.Add(CallerAUser);
        var result = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.CallerExternal, "the externality check runs before the cache is read");
    }

    [Theory]
    [InlineData("externality-read")]
    [InlineData("systemuser-lookup")]
    public async Task ResolveAsync_WhenTheCallersExternalityCannotBeRead_IsProfileUnavailable_NeverAdmitted(string fault)
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        if (fault == "externality-read")
        {
            rig.Identity.ExternalityFault = new InvalidOperationException("Dataverse unavailable (test).");
        }
        else
        {
            rig.Identity.LookupFault = new InvalidOperationException("Dataverse unavailable (test).");
        }

        var result = await rig.Resolver.ResolveAsync(Principal(CallerAOid), matterId: null, CancellationToken.None);
        var tools = await rig.Resolver.ResolveToolAccessAsync(Principal(CallerAOid), CancellationToken.None);

        result.IsResolved.Should().BeFalse();
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable, "could not tell is never internal, and never CALLER_UNRESOLVED");
        tools.IsResolved.Should().BeFalse();
        tools.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
        rig.Data.Queries.Should().Be(0);
    }

    [Fact]
    public async Task ResolveAsync_TheCallersOwnCancellationDuringTheExternalityRead_Propagates()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        rig.Identity.ExternalityFault = new OperationCanceledException(cts.Token);

        var act = async () => await rig.Resolver.ResolveAsync(Principal(CallerAOid), matterId: null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("flagged-false")]
    [InlineData("guest-upn-not-flagged")]
    public async Task ResolveAsync_ACallerNotFlaggedExternal_IsAdmittedAsBefore(string scenario)
    {
        // Only a stored true is external: a Model-1 B2B guest (#EXT# in the UPN) whose flag is not set is an internal user.
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Identity.External.Add(CallerBUser); // someone else's flag never reaches A
        var caller = scenario == "flagged-false"
            ? Principal(CallerAOid)
            : GuestPrincipal(CallerAOid, "alpha_partner.example#EXT#@firm.onmicrosoft.example");

        var result = await rig.Resolver.ResolveAsync(caller, matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeTrue(result.Detail);
        result.SystemUserId.Should().Be(CallerAUser);
        rig.Identity.ExternalityReads.Should().BeGreaterThan(0, "the caller was classified, then admitted");
    }
}
