// spaarke-rules-engine-r1 413a-2b (D6, uac-r2 ruling 2026-12-11): a recalculation change set — its sprk_rulesimulation row and its
// report Stored File — is owned by the CUSTOMER's restricted-content owner team: the named, memberless team in the customer's top
// business unit above the BFF APPLICATION USER's own business unit (read server-side: WhoAmI on the app-only connection, then its
// systemuser row). Only the change-set store's own question (RecordOwnershipContext.ForRulesChangeSet) gets that answer. Fail closed:
// no customer unit, a walk that reaches the Secure Record unit, a team missing, ambiguous or with a member, an application user with
// no business unit — never a default team, the application user, the requester or the requester's team. The REAL resolver over the
// shared ownership directory.

using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Xunit;
using FakeDirectory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

[Trait("status", "task-413a-2b-rules-engine-r1")]
public class RulesChangeSetOwnerTests
{
    private static readonly Guid RootBu = FakeDirectory.GeneralBu;
    private static readonly Guid CustomerBu = FakeDirectory.ChildBu;
    private static readonly Guid CustomerChildBu = FakeDirectory.CustomerChildBu;
    private static readonly Guid CustomerContentTeam = FakeDirectory.RestrictedContentTeam;
    private static readonly string TeamName = RestrictedContentOwnerTeam.DefaultOwnerTeamName;

    /// <summary>The BFF application user, homed BELOW the customer's top unit (the walk goes up to <see cref="CustomerBu"/>).</summary>
    internal static readonly Guid AppUser = Guid.Parse("413a2b00-0000-4000-8000-0000000000a1");

    /// <summary>A second customer top unit with its own restricted-content team, where the requester is homed.</summary>
    internal static readonly Guid OtherCustomerBu = Guid.Parse("413a2b00-0000-4000-8000-0000000000b1");
    internal static readonly Guid OtherCustomerDefaultTeam = Guid.Parse("413a2b00-0000-4000-8000-0000000000b2");
    internal static readonly Guid OtherCustomerContentTeam = Guid.Parse("413a2b00-0000-4000-8000-0000000000b3");

    /// <summary>The person who started the change set: homed in the OTHER customer unit.</summary>
    internal static readonly Guid Requester = Guid.Parse("413a2b00-0000-4000-8000-0000000000e1");
    private static readonly Guid RequesterOid = Guid.Parse("413a2b00-0000-4000-8000-0000000000e2");

    /// <summary>The standard directory, the application user under the customer's top unit, and a second customer unit (its own
    /// default and restricted-content teams) holding the requester.</summary>
    internal static FakeDirectory World(bool withRestrictedContentTeam = true, Guid? appUserUnit = null)
    {
        var directory = FakeDirectory.Standard(withRestrictedContentTeam: withRestrictedContentTeam)
            .WithBusinessUnit(OtherCustomerBu, "Other Customer", parent: FakeDirectory.GeneralBu)
            .WithTeam(OtherCustomerDefaultTeam, OtherCustomerBu, isDefault: true, teamType: 0, "Other Customer")
            .WithTeam(OtherCustomerContentTeam, OtherCustomerBu, isDefault: false, teamType: 0, RestrictedContentOwnerTeam.DefaultOwnerTeamName)
            .WithUser(AppUser, Guid.NewGuid(), appUserUnit ?? FakeDirectory.CustomerChildBu)
            .WithUser(Requester, RequesterOid, OtherCustomerBu);
        directory.ApplicationUserId = AppUser;
        return directory;
    }

    private static Task<RecordOwnerResolution> AskAsync(FakeDirectory directory, RecordOwnershipContext context) =>
        directory.Resolver().ResolveOwnerAsync(context, CancellationToken.None);

    private static void ShouldRefuse(RecordOwnerResolution resolution, string? status = null)
    {
        resolution.IsRefused.Should().BeTrue();
        resolution.OwningTeamId.Should().BeNull("a refusal never falls back to a default team, the application user or the requester");
        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved);
        if (status is not null)
            resolution.Reason.Should().Contain(status);
    }

    // ── The answer ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "D6 must fire: a change set's row and report are owned by the restricted-content team above the application user's own unit")]
    [InlineData("sprk_rulesimulation")]
    [InlineData("sprk_storedfile")]
    public async Task AChangeSetRow_IsOwnedByTheCustomersRestrictedContentTeam(string table)
    {
        var directory = World();

        var resolution = await AskAsync(directory, RecordOwnershipContext.ForRulesChangeSet(table));

        resolution.IsOwned.Should().BeTrue();
        resolution.OwningTeamId.Should().Be(CustomerContentTeam);
        resolution.OwningTeamId.Should().NotBe(FakeDirectory.CustomerChildTeam, "never the application user's unit's default team");
        resolution.OwningTeamId.Should().NotBe(FakeDirectory.ChildTeam, "never the customer top unit's default team");
        resolution.IsSecureOwner.Should().BeFalse();
        directory.UserKeyColumns.Should().Equal(new[] { "systemuserid" }, "the application user's own row is read by its id, once");
    }

    [Fact(DisplayName = "D6 must fire: the owner is never the requester's team — the requester is recorded and decides nothing")]
    public async Task TheRequester_IsRecorded_AndDecidesNothing()
    {
        var context = ChangeSetStore.OwnerQuestionOf(Requester);

        var resolution = await AskAsync(World(), context);

        resolution.OwningTeamId.Should().Be(CustomerContentTeam);
        resolution.OwningTeamId.Should().NotBe(OtherCustomerContentTeam, "the requester's customer unit decides nothing");
        resolution.OwningTeamId.Should().NotBe(OtherCustomerDefaultTeam, "never the requester's business-unit team");
        resolution.CreatedByPerson.Should().Be(Requester);
    }

    [Fact(DisplayName = "D6 must fire: a job-started change set (no requester) gets the same team")]
    public async Task AJobStartedChangeSet_GetsTheSameTeam()
    {
        var resolution = await AskAsync(World(), ChangeSetStore.OwnerQuestionOf(requestedBy: null));

        resolution.OwningTeamId.Should().Be(CustomerContentTeam);
        resolution.CreatedByPerson.Should().BeNull();
    }

    [Fact(DisplayName = "D6: the change-set store's row question is the change-set one, with no caller")]
    public void TheStoresQuestion_IsTheChangeSetOne()
    {
        var question = ChangeSetStore.OwnerQuestionOf(Requester);

        question.RulesChangeSet.Should().BeTrue();
        question.OfficialRulesRelease.Should().BeFalse();
        question.ChildEntityLogicalName.Should().Be("sprk_rulesimulation");
        question.Parents.Should().BeEmpty();
        question.CallerSystemUserId.Should().BeNull("the requester's business unit decides nothing");
        question.CallerObjectId.Should().BeNull();
        question.RequestedBy!.SystemUserId.Should().Be(Requester);
    }

    [Fact(DisplayName = "D6 must not fire: the old row question (ForRow with the acting user) is the requester's, which is why the store no longer asks it")]
    public async Task TheOrdinaryRowQuestion_FollowsTheRequester()
    {
        var resolution = await AskAsync(World(), RecordOwnershipContext.ForRow("sprk_rulesimulation", [], callerSystemUserId: Requester));

        resolution.IsOwned.Should().BeTrue();
        resolution.OwningTeamId.Should().Be(OtherCustomerDefaultTeam);
        resolution.OwningTeamId.Should().NotBe(CustomerContentTeam);
    }

    // ── Fail closed ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "D6 fail closed: an application user homed in the root (no customer unit) refuses")]
    public async Task AppUserInTheRoot_Refuses()
    {
        var resolution = await AskAsync(World(appUserUnit: RootBu), RecordOwnershipContext.ForRulesChangeSet("sprk_rulesimulation"));

        ShouldRefuse(resolution, nameof(RestrictedContentOwnerTeamStatus.AnswerIsRootBusinessUnit));
    }

    [Fact(DisplayName = "D6 fail closed: an application user under the Secure Record unit refuses")]
    public async Task AppUserUnderSecureRecord_Refuses()
    {
        var resolution = await AskAsync(World(appUserUnit: FakeDirectory.SecureBu), RecordOwnershipContext.ForRulesChangeSet("sprk_rulesimulation"));

        ShouldRefuse(resolution, nameof(RestrictedContentOwnerTeamStatus.CustomerBusinessUnitIsSecureRecord));
    }

    [Fact(DisplayName = "D6 fail closed: two Secure Record units (the top unit cannot be classified) refuse")]
    public async Task SecureRecordUnitAmbiguous_Refuses()
    {
        var directory = World().WithBusinessUnit(Guid.NewGuid(), FakeDirectory.SecureBuName, parent: RootBu);

        var resolution = await AskAsync(directory, RecordOwnershipContext.ForRulesChangeSet("sprk_storedfile"));

        ShouldRefuse(resolution, nameof(RestrictedContentOwnerTeamStatus.SecureBusinessUnitAmbiguous));
    }

    [Fact(DisplayName = "D6 fail closed: no restricted-content team in the customer unit refuses (not the default team, not the other customer's team)")]
    public async Task TeamMissing_Refuses()
    {
        var resolution = await AskAsync(World(withRestrictedContentTeam: false), RecordOwnershipContext.ForRulesChangeSet("sprk_rulesimulation"));

        ShouldRefuse(resolution, nameof(RestrictedContentOwnerTeamStatus.OwnerTeamNotFound));
    }

    [Fact(DisplayName = "D6 fail closed: two restricted-content teams in the customer unit refuse rather than choosing one")]
    public async Task TeamAmbiguous_Refuses()
    {
        var directory = World().WithTeam(Guid.NewGuid(), CustomerBu, isDefault: false, teamType: 0, TeamName);

        var resolution = await AskAsync(directory, RecordOwnershipContext.ForRulesChangeSet("sprk_rulesimulation"));

        ShouldRefuse(resolution, nameof(RestrictedContentOwnerTeamStatus.OwnerTeamAmbiguous));
    }

    [Fact(DisplayName = "D6 fail closed: a restricted-content team with a member refuses")]
    public async Task TeamWithAMember_Refuses()
    {
        var directory = World().WithTeamMember(CustomerContentTeam, Requester);

        var resolution = await AskAsync(directory, RecordOwnershipContext.ForRulesChangeSet("sprk_storedfile"));

        ShouldRefuse(resolution, nameof(RestrictedContentOwnerTeamStatus.OwnerTeamHasMembers));
    }

    [Fact(DisplayName = "D6 fail closed: an application user's unit that cannot be read refuses")]
    public async Task AppUserUnitUnreadable_Refuses()
    {
        var resolution = await AskAsync(World(appUserUnit: Guid.NewGuid()), RecordOwnershipContext.ForRulesChangeSet("sprk_rulesimulation"));

        ShouldRefuse(resolution, nameof(RestrictedContentOwnerTeamStatus.ParentChainUnreadable));
    }

    [Fact(DisplayName = "D6 fail closed: an application user with no enabled systemuser row refuses (unknown, disabled or duplicated)")]
    public async Task AppUserWithoutOneEnabledRow_Refuses()
    {
        var unknown = World();
        unknown.ApplicationUserId = Guid.NewGuid();

        var disabledId = Guid.NewGuid();
        var disabled = World().WithDisabledUser(disabledId, Guid.NewGuid(), CustomerChildBu);
        disabled.ApplicationUserId = disabledId;

        var duplicated = World().WithUser(AppUser, Guid.NewGuid(), CustomerChildBu);

        foreach (var directory in new[] { unknown, disabled, duplicated })
        {
            var resolution = await AskAsync(directory, RecordOwnershipContext.ForRulesChangeSet("sprk_rulesimulation"));
            ShouldRefuse(resolution);
            resolution.Reason.Should().Contain("application user");
        }
    }

    [Fact(DisplayName = "D6 fail closed: a WhoAmI fault propagates (never a refusal that names a team, never a fallback)")]
    public async Task WhoAmIFault_Propagates()
    {
        var directory = World();
        directory.ApplicationUserId = null;

        var act = () => AskAsync(directory, RecordOwnershipContext.ForRulesChangeSet("sprk_rulesimulation"));

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName = "D6 fail closed: a question that has gained a parent or a caller is not the store's and refuses before any read")]
    public async Task AWidenedQuestion_Refuses()
    {
        var changeSet = RecordOwnershipContext.ForRulesChangeSet("sprk_rulesimulation");
        var widened = new[]
        {
            changeSet with { CallerObjectId = RequesterOid },
            changeSet with { CallerSystemUserId = Requester },
            changeSet with { Parents = new[] { new RecordOwnershipParent("sprk_matter", Guid.NewGuid()) } },
            changeSet with { SecureOnlyParents = new[] { new RecordOwnershipParent("sprk_matter", Guid.NewGuid()) } },
            changeSet with { TargetEntityLogicalName = "sprk_matter", TargetRecordId = Guid.NewGuid() },
            changeSet with { ChildEntityLogicalName = "sprk_policy" },
            changeSet with { WhenUnfiled = UnfiledOwnership.KeepCreator },
            changeSet with { KeepCreatorUnlessTargetIsTeamOwned = true },
        };

        foreach (var context in widened)
        {
            var directory = World();
            var resolution = await AskAsync(directory, context);
            ShouldRefuse(resolution);
            directory.UserKeyColumns.Should().BeEmpty("the shape is checked before the application user is read");
        }
    }

    [Theory(DisplayName = "D6: only the two change-set tables can be asked the change-set question")]
    [InlineData("sprk_ruleset")]
    [InlineData("sprk_policy")]
    [InlineData("sprk_event")]
    [InlineData("sprk_document")]
    public void TheFactory_RefusesEveryOtherTable(string table)
    {
        var act = () => RecordOwnershipContext.ForRulesChangeSet(table);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TheChangeSetTables_AreExactlyTheSimulationAndTheStoredFile()
    {
        RecordOwnershipResolver.RulesChangeSetTables.Should().BeEquivalentTo("sprk_rulesimulation", "sprk_storedfile");
    }
}
