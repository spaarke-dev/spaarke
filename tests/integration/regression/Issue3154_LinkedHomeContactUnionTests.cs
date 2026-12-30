using System.Net.Http;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Ai.Membership.Models;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Xunit;
using static Sprk.Bff.Api.Tests.AccessControl.IdentityBinding.IdentityBindingTestKit;
using static Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.AccessibleRecordSetTestFactory;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3154 (R4 D-40; owner ruling "Yes, union", 2026-12-03): a licensed user whose systemuser carries the ADR-028 A9 stored home
/// link still resolves as that systemuser, and the WorkforceHome contact bound to the same home (tid, oid) has its record
/// grants (<c>sprk_externalrecordaccess</c>) join the systemuser's composed rights — ADR-028 A5's "∪ contact grants" term.
/// <para>Bounds pinned here: every contact veto applies to that term as for the contact principal (Restricted drops it; the
/// deny list, the systemuser's and the contact's, removes it; on a Secure record only the contact's named direct grant
/// counts); the link is matched by the field-secured binding only — never the unsecured key mirror, never an email; an
/// unreadable link or term adds nothing and never throws; a user with no link is unchanged; and the record tabs follow
/// what the contact's grants open.</para>
/// <para>Real <see cref="WorkforcePrincipalResolver"/>, <see cref="ContactIdentityBinder"/>,
/// <see cref="AccessibleRecordSetService"/>, <see cref="WorkforcePrincipalStrategy.ComposeAsync"/> and
/// <see cref="ModuleEntitlementResolver.IsGrantedWorkforceContact"/>; doubles only at the module boundary (the identity
/// store, the participation reads, the membership walk, the deny-list reader).</para>
/// </summary>
public class Issue3154_LinkedHomeContactUnionTests
{
    private const string Matter = "sprk_matter";

    private static readonly Guid SystemUser = Guid.Parse("a3154000-0000-4000-8000-000000000001");
    private static readonly Guid DerivedContact = Guid.Parse("a3154000-0000-4000-8000-000000000002");
    private static readonly Guid LinkedContact = Guid.Parse("a3154000-0000-4000-8000-000000000003");
    private static readonly Guid HomeTenant = Guid.Parse("a3154000-0000-4000-8000-0000000000a1");
    private static readonly Guid HomeOid = Guid.Parse("a3154000-0000-4000-8000-0000000000a2");
    private const string TokenEmail = "pat.lawyer@customer.example";

    private static readonly Guid OwnMatter = Guid.Parse("a3154000-0000-4000-8000-0000000000b1");
    private static readonly Guid LinkedMatter = Guid.Parse("a3154000-0000-4000-8000-0000000000b2");
    private static readonly Guid LinkedOrgOnlyMatter = Guid.Parse("a3154000-0000-4000-8000-0000000000b3");
    private static readonly Guid UnknownMatter = Guid.Parse("a3154000-0000-4000-8000-0000000000bf");

    // ── (a) the union: a record only the linked contact's grant opens, at the granted level, and the record tabs ──────────

    [Fact]
    public async Task LinkedSystemUser_GetsARecordOnlyTheLinkedContactsGrantOpens_AtTheGrantedLevel()
    {
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.ViewOnly);

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.PrincipalKind.Should().Be(WorkforcePrincipalKind.SystemUser, "the caller still resolves as the systemuser");
        set.RightsFor(LinkedMatter).Should().Be(AccessRights.Read,
            "the linked contact's ViewOnly grant opens the record at exactly its level, not the membership constant");
        set.RightsFor(OwnMatter).Should().Be(MembershipRights, "the systemuser's own term is unchanged");
        set.Sources.LinkedContactGrants.Should().BeTrue();
        set.LinkedContactRecordIds.Should().BeEquivalentTo(new[] { LinkedMatter });
    }

    [Fact]
    public async Task LinkedSystemUser_FullAccessGrant_ComposesAboveTheOwnTerm_HighestWins()
    {
        // The same record in both terms: the max of membership (R|W|C) and the grant's FullAccess (R|W|C|D).
        var world = new World().GrantLinked(OwnMatter, ExternalAccessLevel.FullAccess);

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.RightsFor(OwnMatter).Should().Be(ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.FullAccess));
    }

    [Fact]
    public async Task LinkedSystemUser_WhoseLinkedContactOpensARecord_GetsTheRecordTabs_AndTheUnlinkedUserDoesNot()
    {
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.ViewOnly);

        var linked = (await WorkforcePrincipalStrategy.ComposeAsync(world.Sut(), LinkedPrincipal(), TokenEmail, CancellationToken.None))
            .Principal;
        var unlinked = (await WorkforcePrincipalStrategy.ComposeAsync(world.Sut(), UnlinkedPrincipal(), TokenEmail, CancellationToken.None))
            .Principal;

        linked.LinkedContactGrantsOpenRecords.Should().BeTrue();
        linked.MatterAccess.Should().ContainKey(LinkedMatter).WhoseValue.Should().Be(AccessRights.Read);
        ModuleEntitlementResolver.IsGrantedWorkforceContact(linked).Should().BeTrue(
            "the linked person sees the record tabs the contact's grants open");

        unlinked.MatterAccess.Should().ContainKey(OwnMatter, "control: the unlinked systemuser can read its own record");
        unlinked.LinkedContactGrantsOpenRecords.Should().BeFalse();
        ModuleEntitlementResolver.IsGrantedWorkforceContact(unlinked).Should().BeFalse(
            "a licensed user's own access never opens the record tabs (R4 task 040 unchanged)");
    }

    [Fact]
    public async Task LinkedSystemUser_DataverseDecides_TheGrantStillOpensTheRecordAtItsLevel()
    {
        // FR-20 on: the own term is Dataverse's impersonated answer at Read; the linked contact's grant still composes.
        var source = new Mock<IImpersonatedRootSetSource>();
        source.Setup(s => s.GetAsync(SystemUser, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, string entity, CancellationToken _) =>
                entity == Matter ? new RootIdSet(new HashSet<Guid> { OwnMatter }, false) : RootIdSet.Empty);
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate);

        var principal = (await WorkforcePrincipalStrategy.ComposeAsync(
            world.Sut(source.Object), LinkedPrincipal(), TokenEmail, CancellationToken.None)).Principal;

        principal.DataverseConfirmsWrites.Should().BeTrue();
        principal.MatterAccess[OwnMatter].Should().Be(AccessRights.Read);
        principal.MatterAccess[LinkedMatter].Should().Be(ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate));
        ModuleEntitlementResolver.IsGrantedWorkforceContact(principal).Should().BeTrue();
    }

    /// <summary>
    /// #4817 rule 8: <see cref="WorkforcePrincipal.HasSeparateLinkedHomeContact"/>, which decides whether
    /// <c>/me/entitlements</c> composes, answers exactly as the evaluator does when it composes the linked term.
    /// </summary>
    [Theory]
    [InlineData("none", false)]
    [InlineData("the empty id", false)]
    [InlineData("the user's own contact", false)]
    [InlineData("a separate contact", true)]
    public async Task HasSeparateLinkedHomeContact_IsTheEvaluatorsOwnCondition(string link, bool separate)
    {
        var principal = new WorkforcePrincipal
        {
            Kind = WorkforcePrincipalKind.SystemUser,
            SystemUserId = SystemUser,
            ContactId = DerivedContact,
            LinkedHomeContactId = link switch
            {
                "none" => null,
                "the empty id" => Guid.Empty,
                "the user's own contact" => DerivedContact,
                _ => LinkedContact,
            },
            Oid = HomeOid.ToString("D"),
            TenantId = HomeTenant.ToString("D"),
        };
        var world = new World().GrantDerived(LinkedMatter).GrantLinked(LinkedMatter, ExternalAccessLevel.ViewOnly);

        var set = await world.Sut().ComposeAsync(principal, Matter, CancellationToken.None);

        principal.HasSeparateLinkedHomeContact.Should().Be(separate);
        set.Sources.LinkedContactGrants.Should().Be(separate);
    }

    // ── (b) Restricted: every contact term goes, the linked contact's included; the own term only for an external user ──────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestrictedRecord_DropsTheLinkedContactsGrant_AndTheOwnTermOnlyForAnExternalUser(bool userIsExternal)
    {
        // Positive control: the same world without Restricted opens both records.
        var open = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess);
        open.ExternalUsers = userIsExternal ? new[] { SystemUser } : Array.Empty<Guid>();
        var control = await open.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.Contains(LinkedMatter).Should().BeTrue("control: without Restricted the linked grant opens it");
        control.Contains(OwnMatter).Should().BeTrue("control: without Restricted the own term opens it");

        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess);
        world.Participations.Flags[LinkedMatter] = new RootRecordFlags(IsSecure: false, IsRestricted: true);
        world.Participations.Flags[OwnMatter] = new RootRecordFlags(IsSecure: false, IsRestricted: true);
        world.ExternalUsers = userIsExternal ? new[] { SystemUser } : Array.Empty<Guid>();
        var sut = world.Sut();

        var set = await sut.ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        var principal = (await WorkforcePrincipalStrategy.ComposeAsync(sut, LinkedPrincipal(), TokenEmail, CancellationToken.None))
            .Principal;

        set.Contains(LinkedMatter).Should().BeFalse("Restricted removes every contact-sourced contribution, a FullAccess grant included");
        set.LinkedContactRecordIds.Should().BeEmpty();
        set.Contains(OwnMatter).Should().Be(!userIsExternal,
            "the systemuser's own Dataverse answer survives Restricted unless the user is flagged external");
        ModuleEntitlementResolver.IsGrantedWorkforceContact(principal).Should().BeFalse(
            "a grant Restricted dropped opens no record, so no record tabs");

        // No existence oracle: an id the gate denies and an id it has never heard of get the same answer.
        (await sut.IsRecordAccessibleAsync(LinkedPrincipal(), Matter, LinkedMatter, CancellationToken.None)).Should().BeFalse();
        (await sut.IsRecordAccessibleAsync(LinkedPrincipal(), Matter, UnknownMatter, CancellationToken.None)).Should().BeFalse();
    }

    // ── (c) the deny list: an entry naming the linked contact, or naming the systemuser on a secure record ──────────────────

    [Fact]
    public async Task DenyEntryNamingTheLinkedContact_RemovesTheRecordItsGrantOpened()
    {
        var control = await new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess).Sut()
            .ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.Contains(LinkedMatter).Should().BeTrue("control: with no deny entry the linked grant opens it");

        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess);
        world.DeniedForContact[LinkedContact] = new HashSet<Guid> { LinkedMatter };

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.Contains(LinkedMatter).Should().BeFalse("the linked contact's own wall binds its grant, as for that contact principal");
        set.LinkedContactRecordIds.Should().BeEmpty();
        set.Contains(OwnMatter).Should().BeTrue("control: the systemuser's own term is untouched");
    }

    [Fact]
    public async Task DenyEntryNamingTheSystemUser_OnASecureRecord_RemovesTheLinkedContactsDirectGrantToo()
    {
        World Build()
        {
            var w = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess, direct: ExternalAccessLevel.FullAccess);
            w.Participations.Flags[LinkedMatter] = new RootRecordFlags(IsSecure: true, IsRestricted: false);
            return w;
        }

        var control = await Build().Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.Contains(LinkedMatter).Should().BeTrue("control: with no deny entry the direct grant opens the secure record");

        var world = Build();
        world.DeniedForSystemUser.Add(LinkedMatter);

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.Contains(LinkedMatter).Should().BeFalse("the systemuser's wall on a secure record removes it whole, whatever term opened it");
        set.LinkedContactRecordIds.Should().BeEmpty();
    }

    // ── Review round 2 (item 5): the organization side of the linked wall — an entry naming an organization the LINKED
    //    contact is an active member of binds as one naming that contact; its memberships unreadable removes everything ─────

    private static readonly Guid LinkedOrg = Guid.Parse("a3154000-0000-4000-8000-0000000000d1");

    private static ActiveOrgMemberships MemberOf(Guid organization) => new(new[] { organization }, new[] { organization }, false);

    [Fact]
    public async Task DenyEntryNamingTheLinkedContactsOrganization_OnASecureRecord_RemovesTheRecordWhole_OwnTermIncluded()
    {
        World Build()
        {
            var w = new World().GrantLinked(OwnMatter, ExternalAccessLevel.FullAccess, direct: ExternalAccessLevel.FullAccess);
            w.Participations.Flags[OwnMatter] = new RootRecordFlags(IsSecure: true, IsRestricted: false);
            w.Participations.Memberships[LinkedContact] = MemberOf(LinkedOrg);
            return w;
        }

        var control = await Build().Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.Contains(OwnMatter).Should().BeTrue("control: with no deny entry the user reads its own secure record");

        var world = Build();
        world.DeniedForOrganization[LinkedOrg] = new HashSet<Guid> { OwnMatter };

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.Contains(OwnMatter).Should().BeFalse(
            "an entry naming the linked contact's organization on a secure record removes it whole, as one naming the contact does");
        set.LinkedContactRecordIds.Should().BeEmpty();
    }

    [Fact]
    public async Task DenyEntryNamingTheLinkedContactsOrganization_OnANonSecureRecord_CutsOnlyTheContactTerms_TheOwnTermStays()
    {
        World Build()
        {
            var w = new World().GrantLinked(OwnMatter, ExternalAccessLevel.FullAccess);
            w.Participations.Memberships[LinkedContact] = MemberOf(LinkedOrg);
            return w;
        }

        var control = await Build().Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.RightsFor(OwnMatter).Should().Be(ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.FullAccess),
            "control: with no deny entry the linked FullAccess grant composes above the own term");

        var world = Build();
        world.DeniedForOrganization[LinkedOrg] = new HashSet<Guid> { OwnMatter };

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.RightsFor(OwnMatter).Should().Be(MembershipRights,
            "on a non-secure record the organization wall removes the contact-sourced contribution only; the own term stays");
        set.LinkedContactRecordIds.Should().BeEmpty();
        set.LinkedContactOnlyRights.Should().BeEmpty();
    }

    [Fact]
    public async Task TheLinkedContactsOrganizationsUnreadable_RemovesEveryCandidate_OwnTermIncluded_FailClosed()
    {
        World Build(ActiveOrgMemberships memberships)
        {
            var w = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate);
            w.Participations.Memberships[LinkedContact] = memberships;
            return w;
        }

        var control = await Build(MemberOf(LinkedOrg)).Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.Contains(OwnMatter).Should().BeTrue("control: readable memberships, no entry");
        control.Contains(LinkedMatter).Should().BeTrue("control: readable memberships, no entry");

        var set = await Build(ActiveOrgMemberships.Failed).Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.Contains(OwnMatter).Should().BeFalse("which walls name the linked contact's organizations cannot be told: all removed");
        set.Contains(LinkedMatter).Should().BeFalse();
        set.LinkedContactRecordIds.Should().BeEmpty();
    }

    // ── Review round 1 (Q4): a wall naming the LINKED contact — whole on a secure record, the contact terms elsewhere ───────

    [Fact]
    public async Task DenyEntryNamingTheLinkedContact_OnASecureRecord_RemovesTheRecordWhole_OwnTermIncluded()
    {
        // The record is in the systemuser's own term AND the linked contact's direct grant.
        World Build()
        {
            var w = new World().GrantLinked(OwnMatter, ExternalAccessLevel.FullAccess, direct: ExternalAccessLevel.FullAccess);
            w.Participations.Flags[OwnMatter] = new RootRecordFlags(IsSecure: true, IsRestricted: false);
            return w;
        }

        var control = await Build().Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.Contains(OwnMatter).Should().BeTrue("control: with no deny entry the user reads its own secure record");

        var world = Build();
        world.DeniedForContact[LinkedContact] = new HashSet<Guid> { OwnMatter };

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.Contains(OwnMatter).Should().BeFalse(
            "the contact and the user are one person: a wall naming the linked contact on a secure record removes it whole, " +
            "as one naming the user does");
        set.LinkedContactRecordIds.Should().BeEmpty();
    }

    [Fact]
    public async Task DenyEntryNamingTheLinkedContact_OnANonSecureRecord_CutsOnlyTheContactTerms_TheOwnTermStays()
    {
        var control = await new World().GrantLinked(OwnMatter, ExternalAccessLevel.FullAccess).Sut()
            .ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.RightsFor(OwnMatter).Should().Be(ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.FullAccess),
            "control: with no deny entry the linked FullAccess grant composes above the own term");

        var world = new World().GrantLinked(OwnMatter, ExternalAccessLevel.FullAccess);
        world.DeniedForContact[LinkedContact] = new HashSet<Guid> { OwnMatter };

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.RightsFor(OwnMatter).Should().Be(MembershipRights,
            "on a non-secure record the wall removes the contact-sourced contribution only; the user's own term stays");
        set.LinkedContactRecordIds.Should().BeEmpty();
        set.LinkedContactOnlyRights.Should().BeEmpty();
    }

    [Fact]
    public async Task DenyEntryNamingTheDerivedContact_OnANonSecureRecord_CutsTheLinkedTermToo()
    {
        var control = await new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate).Sut()
            .ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.Contains(LinkedMatter).Should().BeTrue("control: with no deny entry the linked grant opens it");

        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate);
        world.DeniedForContact[DerivedContact] = new HashSet<Guid> { LinkedMatter };

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.Contains(LinkedMatter).Should().BeFalse(
            "a wall naming the derived contact removes every contact-sourced term on the record, the linked one included");
        set.LinkedContactRecordIds.Should().BeEmpty();
        set.Contains(OwnMatter).Should().BeTrue("the own term elsewhere is untouched");
    }

    // ── Review round 1 (F3): the linked contact's own state, marker and the record's state, each with its control ────────────

    [Theory]
    [InlineData("inactive contact")]
    [InlineData("removed marker")]
    [InlineData("unreadable marker")]
    [InlineData("inactive root")]
    public async Task ALinkedTermVeto_AddsNothing_WhileTheSameWorldWithoutItOpensTheRecord(string veto)
    {
        var control = await new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate).Sut()
            .ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        control.Contains(LinkedMatter).Should().BeTrue("control: without the veto the linked grant opens it");

        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate);
        switch (veto)
        {
            case "inactive contact": world.Participations.ContactStates[LinkedContact] = ContactRecordState.Inactive; break;
            case "removed marker": world.RemovedMarkers[LinkedContact] = RemovedMarkerRead.Removed; break;
            case "unreadable marker": world.RemovedMarkers[LinkedContact] = RemovedMarkerRead.Unreadable; break;
            default: world.Participations.Flags[LinkedMatter] = new RootRecordFlags(IsSecure: false, IsRestricted: false, IsInactive: true); break;
        }

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.Contains(LinkedMatter).Should().BeFalse(veto);
        set.LinkedContactRecordIds.Should().BeEmpty(veto);
        set.Contains(OwnMatter).Should().BeTrue("the systemuser's own term does not depend on the linked contact");
    }

    [Fact]
    public async Task ARecordFiledUnderASecureParent_TheLinkedContactsInheritedGrantOpensNothing_UnderAnOpenParentItDoes()
    {
        var secureMatter = Guid.Parse("a3154000-0000-4000-8000-0000000000c1");
        var openMatter = Guid.Parse("a3154000-0000-4000-8000-0000000000c2");
        var underSecure = Guid.Parse("a3154000-0000-4000-8000-0000000000d1");
        var underOpen = Guid.Parse("a3154000-0000-4000-8000-0000000000d2");
        var filings = Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.Standard()
            .SecureRoot(Matter, secureMatter)
            .Add(Matter, openMatter, ("sprk_issecure", false));
        foreach (var (wa, parent) in new[] { (underSecure, secureMatter), (underOpen, openMatter) })
        {
            filings.Add("sprk_workassignment", wa, ("sprk_issecure", false),
                ("sprk_regardingmatter", new Microsoft.Xrm.Sdk.EntityReference(Matter, parent)));
        }

        var world = new World()
            .GrantLinkedWorkAssignment(underSecure, ExternalAccessLevel.Collaborate, direct: null)
            .GrantLinkedWorkAssignment(underOpen, ExternalAccessLevel.Collaborate, direct: null);
        world.Entities = Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.EntitiesOver(() => filings).Object;

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), "sprk_workassignment", CancellationToken.None);

        set.Contains(underOpen).Should().BeTrue("control: under an open parent the organization-inherited grant counts");
        set.Contains(underSecure).Should().BeFalse(
            "filed under a secure matter the record is secure (the parent permissions control), so only a named direct grant counts");
    }

    // ── Review round 1 (F1): which rights only the linked contact gives ──────────────────────────────────────────────────

    [Fact]
    public async Task TheRightsOnlyTheLinkedContactGives_AreKnown_PerRecord()
    {
        var world = new World()
            .GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate)
            .GrantLinked(OwnMatter, ExternalAccessLevel.FullAccess);

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        var principal = (await WorkforcePrincipalStrategy.ComposeAsync(world.Sut(), LinkedPrincipal(), TokenEmail, CancellationToken.None))
            .Principal;

        set.LinkedContactOnlyRights[LinkedMatter].Should().Be(ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate),
            "the record is only in the linked term");
        set.LinkedContactOnlyRights[OwnMatter].Should().Be(
            ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.FullAccess) & ~MembershipRights,
            "what the own term already gives is not the linked contact's alone");
        principal.LinkedContactOnlyRights[(ExternalGrantRootType.Matter, LinkedMatter)].Should()
            .Be(set.LinkedContactOnlyRights[LinkedMatter]);
        principal.HoldsLinkedContactTerm.Should().BeTrue();

        var unlinked = (await WorkforcePrincipalStrategy.ComposeAsync(world.Sut(), UnlinkedPrincipal(), TokenEmail, CancellationToken.None))
            .Principal;
        unlinked.LinkedContactOnlyRights.Should().BeEmpty("control: no link, nothing is the linked contact's");
        unlinked.HoldsLinkedContactTerm.Should().BeFalse();
    }

    // ── (d) Secure: only the linked contact's NAMED DIRECT grant counts ──────────────────────────────────────────────────────

    [Fact]
    public async Task SecureRecords_OnlyTheLinkedContactsNamedDirectGrantsCount_AtTheDirectLevel()
    {
        var world = new World()
            .GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess, direct: ExternalAccessLevel.ViewOnly)
            .GrantLinked(LinkedOrgOnlyMatter, ExternalAccessLevel.Collaborate, direct: null);
        world.Participations.Flags[LinkedMatter] = new RootRecordFlags(IsSecure: true, IsRestricted: false);
        world.Participations.Flags[LinkedOrgOnlyMatter] = new RootRecordFlags(IsSecure: true, IsRestricted: false);

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.RightsFor(LinkedMatter).Should().Be(AccessRights.Read,
            "on a Secure record only the direct grant row counts (ViewOnly), not the org-inherited FullAccess");
        set.Contains(LinkedOrgOnlyMatter).Should().BeFalse("an organization-inherited grant opens no Secure record");
        set.LinkedContactRecordIds.Should().BeEquivalentTo(new[] { LinkedMatter });
    }

    // ── (e) an unreadable term adds nothing, never throws, and leaves other callers alone ────────────────────────────────────

    [Fact]
    public async Task LinkedContactsGrantReadThrows_AddsNothing_NoThrow_OwnTermIntact_OtherCallersUnchanged()
    {
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess).GrantDerived(OwnMatter);
        var sut = world.Sut();
        var before = await sut.ComposeAsync(UnlinkedPrincipal(), Matter, CancellationToken.None);
        world.Participations.ThrowOnGrantsFor.Add(LinkedContact);

        var act = () => sut.ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);
        var set = (await act.Should().NotThrowAsync()).Subject;
        var after = await sut.ComposeAsync(UnlinkedPrincipal(), Matter, CancellationToken.None);

        set.Contains(LinkedMatter).Should().BeFalse("a term that could not be composed adds nothing (fail closed)");
        set.LinkedContactRecordIds.Should().BeEmpty();
        set.RightsFor(OwnMatter).Should().Be(MembershipRights, "the systemuser's own access does not depend on the linked contact");
        after.Rights.Should().BeEquivalentTo(before.Rights, "another caller's answer is unchanged");
    }

    // ── (f) no link: unchanged, and the linked contact's grants are never read ──────────────────────────────────────────────

    [Fact]
    public async Task SystemUserWithNoLink_IsUnchanged_AndNoLinkedContactIsRead()
    {
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess).GrantDerived(OwnMatter);

        var set = await world.Sut().ComposeAsync(UnlinkedPrincipal(), Matter, CancellationToken.None);

        set.RecordIds.Should().BeEquivalentTo(new[] { OwnMatter });
        set.Sources.LinkedContactGrants.Should().BeFalse();
        set.LinkedContactRecordIds.Should().BeEmpty();
        world.Participations.GrantReads.Should().NotContainKey(LinkedContact);
    }

    [Fact]
    public async Task LinkedContactEqualToTheDerivedContact_IsNotComposedTwice()
    {
        var world = new World().GrantDerived(LinkedMatter);
        var principal = WorkforcePrincipalResolution.ForSystemUser(
            SystemUser, DerivedContact, HomeOid.ToString("D"), HomeTenant.ToString("D"), linkedHomeContactId: DerivedContact).Principal!;

        var set = await world.Sut().ComposeAsync(principal, Matter, CancellationToken.None);

        set.Contains(LinkedMatter).Should().BeTrue("the derived contact's grant term already carries it");
        set.Sources.LinkedContactGrants.Should().BeFalse();
        world.Participations.GrantReads[DerivedContact].Should().Be(1);
    }

    // ── Resolution (bounds 2, 4): the stored link, matched on the secured binding; fail closed; precedence unchanged ─────────

    [Fact]
    public async Task HomeCallerWithAStoredLink_StillResolvesAsTheSystemUser_CarryingTheLinkedWorkforceHomeContact()
    {
        var store = LinkedStore();
        AddWorkforceHomeContact(store, LinkedContact, oid: HomeOid.ToString("D"));

        var result = await Resolver(store).ResolveAsync(HomeUser(), CancellationToken.None);

        result.IsResolved.Should().BeTrue(result.DenyCode);
        result.Principal!.Kind.Should().Be(WorkforcePrincipalKind.SystemUser, "principal precedence is unchanged");
        result.Principal.SystemUserId.Should().Be(SystemUser);
        result.Principal.ContactId.Should().Be(DerivedContact, "the derived contact stays the principal's contact");
        result.Principal.LinkedHomeContactId.Should().Be(LinkedContact);
        store.Writes.Should().BeEmpty("resolution writes nothing");
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("column-missing")]
    [InlineData("throws")]
    public async Task LinkedContactReadUnavailable_AddsNothing_AndNeverDeniesOrThrows(string fault)
    {
        var store = LinkedStore();
        AddWorkforceHomeContact(store, LinkedContact, oid: HomeOid.ToString("D"));
        switch (fault)
        {
            case "failed": store.HomeContactLookupStatus = LookupStatus.Failed; break;
            case "column-missing": store.HomeContactLookupStatus = LookupStatus.ColumnMissing; break;
            default:
                store.AfterRead = read =>
                {
                    if (read == "home-contact") throw new HttpRequestException("injected home-contact fault");
                };
                break;
        }

        var result = await Resolver(store).ResolveAsync(HomeUser(), CancellationToken.None);

        result.IsResolved.Should().BeTrue("the systemuser's own access does not depend on the linked contact");
        result.Principal!.SystemUserId.Should().Be(SystemUser);
        result.Principal.ContactId.Should().Be(DerivedContact);
        result.Principal.LinkedHomeContactId.Should().BeNull("an unreadable link adds nothing (fail closed)");
        result.Principal.LinkedHomeContactUnreadable.Should().BeTrue("review round 2: unknown, never 'no link'");
    }

    // ── review round 2 (item 2): an unreadable linked-contact lookup fails SECURE records closed ─────────────────────────

    [Theory]
    [InlineData("failed", true)]
    [InlineData("column-missing", true)]
    [InlineData("throws", true)]
    [InlineData("ambiguous", true)]
    [InlineData("no contact", false)]
    [InlineData("removed contact", false)]
    public async Task ASecureRecordTheUserReachesItself_IsRemovedWhole_WhenTheLinkedLookupIsUnreadable_AndStaysOnACleanRead(
        string lookup, bool unreadable)
    {
        var store = LinkedStore();
        if (lookup != "no contact")
            AddWorkforceHomeContact(store, LinkedContact, oid: HomeOid.ToString("D"));
        switch (lookup)
        {
            case "failed": store.HomeContactLookupStatus = LookupStatus.Failed; break;
            case "column-missing": store.HomeContactLookupStatus = LookupStatus.ColumnMissing; break;
            case "throws":
                store.AfterRead = read =>
                {
                    if (read == "home-contact") throw new HttpRequestException("injected home-contact fault");
                };
                break;
            case "ambiguous":
                AddWorkforceHomeContact(store, Guid.Parse("a3154000-0000-4000-8000-000000000004"), oid: HomeOid.ToString("D"));
                break;
            case "removed contact": store.Contacts[LinkedContact].RemovedOn = Now; break;
        }

        var principal = (await Resolver(store).ResolveAsync(HomeUser(), CancellationToken.None)).Principal!;
        principal.LinkedHomeContactUnreadable.Should().Be(unreadable, lookup);
        principal.LinkedHomeContactId.Should().BeNull();

        var world = new World();
        world.Participations.Flags[OwnMatter] = new RootRecordFlags(IsSecure: true, IsRestricted: false);
        var set = await world.Sut().ComposeAsync(principal, Matter, CancellationToken.None);

        set.Contains(OwnMatter).Should().Be(!unreadable,
            unreadable
                ? "a wall naming the unknown linked contact cannot be ruled out on a secure record: removed whole"
                : "a clean read with no linked contact leaves the user's own secure record");

        // A non-secure record the user reaches itself is never touched by the unknown contact.
        var open = new World();
        (await open.Sut().ComposeAsync(principal, Matter, CancellationToken.None)).Contains(OwnMatter).Should().BeTrue();
    }

    [Fact]
    public async Task LinkedSystemUserWithNoWorkforceHomeContact_CarriesNone()
    {
        var store = LinkedStore();

        var result = await Resolver(store).ResolveAsync(HomeUser(), CancellationToken.None);

        result.Principal!.SystemUserId.Should().Be(SystemUser);
        result.Principal.LinkedHomeContactId.Should().BeNull();
    }

    [Fact]
    public async Task HomeCallerWithNoStoredLink_ResolvesToTheWorkforceHomeContactAsBefore_WithNoLinkedContact()
    {
        var store = new InMemoryContactIdentityStore();
        AddWorkforceHomeContact(store, LinkedContact, oid: HomeOid.ToString("D"));

        var result = await Resolver(store).ResolveAsync(HomeUser(), CancellationToken.None);

        result.Principal!.Kind.Should().Be(WorkforcePrincipalKind.ContactOnly);
        result.Principal.ContactId.Should().Be(LinkedContact);
        result.Principal.LinkedHomeContactId.Should().BeNull();
    }

    [Theory]
    [InlineData("mirror-only")]
    [InlineData("email-only")]
    [InlineData("binding")]
    public async Task TheLinkedContact_IsMatchedOnlyByItsSecuredBinding_NeverTheKeyMirrorOrTheEmail(string row)
    {
        // The store is a SUPERSET double: it returns the row whatever it carries, so only the production decision
        // (ContactBindingDecision.DecideHomeContact) stands between a mirror- or email-only row and the union.
        var store = new Mock<IContactIdentityStore>();
        store.Setup(s => s.FindHomeLinkedSystemUsersAsync(HomeTenant, HomeOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HomeLinkLookup.Of(new HomeLinkRow(SystemUser, false, HomeTenant.ToString("D"), HomeOid.ToString("D"))));
        var plane = ContactBindingDecision.WorkforceHomePlaneValue;
        var tenant = HomeTenant.ToString("D");
        var found = row switch
        {
            "mirror-only" => new ContactBindingRow(LinkedContact, 0, RawOid: null, plane,
                RawKeyMirror: HomeOid.ToString("D"), RawExternalTenantId: tenant),
            "email-only" => new ContactBindingRow(LinkedContact, 0, RawOid: Guid.NewGuid().ToString("D"), plane,
                Email: TokenEmail, RawExternalTenantId: tenant),
            _ => new ContactBindingRow(LinkedContact, 0, RawOid: HomeOid.ToString("D"), plane, RawExternalTenantId: tenant),
        };
        store.Setup(s => s.FindHomeContactsAsync(HomeTenant, HomeOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ContactLookup.Of(found));
        var binder = new ContactIdentityBinder(store.Object, Tenants(CustomerTenant), new FakeTimeProvider(Now),
            NullLogger<ContactIdentityBinder>.Instance, NoOwnerUnderTest);

        var result = await Resolver(binder).ResolveAsync(HomeUser(), CancellationToken.None);

        result.Principal!.SystemUserId.Should().Be(SystemUser);
        result.Principal.LinkedHomeContactId.Should().Be(row == "binding" ? LinkedContact : null,
            "only the field-secured binding (sprk_externalobjectid) links a contact; a key mirror or an email never does");
    }

    [Fact]
    public async Task TwoWorkforceHomeContactsOnTheLinkedPair_AreAmbiguous_AndAddNothing_WhileOneIsLinked()
    {
        var control = LinkedStore();
        AddWorkforceHomeContact(control, LinkedContact, oid: HomeOid.ToString("D"));
        (await Resolver(control).ResolveAsync(HomeUser(), CancellationToken.None)).Principal!.LinkedHomeContactId
            .Should().Be(LinkedContact, "control: one WorkforceHome contact on the pair is linked");

        var store = LinkedStore();
        AddWorkforceHomeContact(store, LinkedContact, oid: HomeOid.ToString("D"));
        AddWorkforceHomeContact(store, Guid.Parse("a3154000-0000-4000-8000-000000000004"), oid: HomeOid.ToString("D"));

        var result = await Resolver(store).ResolveAsync(HomeUser(), CancellationToken.None);

        result.Principal!.SystemUserId.Should().Be(SystemUser, "the systemuser still resolves");
        result.Principal.LinkedHomeContactId.Should().BeNull("an ambiguous match links nobody (fail closed)");
    }

    [Fact]
    public async Task ARemovedWorkforceHomeContact_DecidedDenyRemovedWithItsId_AddsNothing_WhileTheSameContactUnremovedIsLinked()
    {
        var control = LinkedStore();
        AddWorkforceHomeContact(control, LinkedContact, oid: HomeOid.ToString("D"));
        (await Resolver(control).ResolveAsync(HomeUser(), CancellationToken.None)).Principal!.LinkedHomeContactId
            .Should().Be(LinkedContact, "control: the same contact, not removed, is linked");

        var store = LinkedStore();
        AddWorkforceHomeContact(store, LinkedContact, oid: HomeOid.ToString("D"));
        store.Contacts[LinkedContact].RemovedOn = Now;
        var decision = ContactBindingDecision.DecideHomeContact(
            await store.FindHomeContactsAsync(HomeTenant, HomeOid, CancellationToken.None), HomeTenant, HomeOid);
        decision.Should().NotBeNull("the premise: the one match is decided, and refused");
        decision!.Action.Should().Be(BindingAction.Deny);
        decision.DenyCode.Should().Be(ContactBindingDecision.DenyContactRemoved);

        var result = await Resolver(store).ResolveAsync(HomeUser(), CancellationToken.None);

        result.Principal!.SystemUserId.Should().Be(SystemUser);
        result.Principal.LinkedHomeContactId.Should().BeNull("a refusal that names a contact still links nobody");
    }

    // ── review round 1 (F4): the assign-task gate decides a home-linked contact as the linked user, through the union ──────

    [Fact]
    public async Task AssignGate_AHomeLinkedContact_WhoseOwnGrantOpensTheRecord_IsEmailed_AsTheLinkedUsersPortalListsTheTask()
    {
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate);
        var data = new ExternalRootEventReadTests.FakeDataverse();
        var task = data.Add("matters", LinkedMatter, "Assigned task");

        var verdict = await AssignGate(world, data.NewService())
            .DecideAsync(LinkedContact, new DecisionCoreRecord(Matter, LinkedMatter), Guid.Parse(task), null, CancellationToken.None);

        verdict.Should().Be(AssignTaskRecipient.ForExternal(),
            "the home sign-in resolves as the licensed user, whose rights include this contact's grant (#3154)");
    }

    [Fact]
    public async Task AssignGate_AHomeLinkedContact_WithoutAGrantOnTheRecord_IsNotEmailed_MustNotFire()
    {
        var world = new World().GrantLinked(LinkedOrgOnlyMatter, ExternalAccessLevel.Collaborate);
        var data = new ExternalRootEventReadTests.FakeDataverse();
        var task = data.Add("matters", LinkedMatter, "Assigned task");

        var verdict = await AssignGate(world, data.NewService())
            .DecideAsync(LinkedContact, new DecisionCoreRecord(Matter, LinkedMatter), Guid.Parse(task), null, CancellationToken.None);

        verdict.Should().Be(AssignTaskRecipient.Refused(AssignTaskRefusal.NoAccess),
            "neither the user's own term nor either contact's grants open the record");
    }

    [Fact]
    public async Task AssignGate_AHomeLinkedContact_WhoseGrantIsWalledOff_IsNotEmailed_MustNotFire()
    {
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate);
        world.DeniedForContact[LinkedContact] = new HashSet<Guid> { LinkedMatter };
        var data = new ExternalRootEventReadTests.FakeDataverse();
        var task = data.Add("matters", LinkedMatter, "Assigned task");

        var verdict = await AssignGate(world, data.NewService())
            .DecideAsync(LinkedContact, new DecisionCoreRecord(Matter, LinkedMatter), Guid.Parse(task), null, CancellationToken.None);

        verdict.Should().Be(AssignTaskRecipient.Refused(AssignTaskRefusal.NoAccess), "a deny entry naming the contact cuts its grant");
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("ambiguous")]
    [InlineData("throws")]
    public async Task AssignGate_AHomeLinkedContact_WhoseLinkedLookupIsUnreadable_IsUnverified_MustNotFire(string lookup)
    {
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate);
        var data = new ExternalRootEventReadTests.FakeDataverse();
        var task = data.Add("matters", LinkedMatter, "Assigned task");

        var verdict = await AssignGate(world, data.NewService(), lookup)
            .DecideAsync(LinkedContact, new DecisionCoreRecord(Matter, LinkedMatter), Guid.Parse(task), null, CancellationToken.None);

        verdict.Should().Be(AssignTaskRecipient.Refused(AssignTaskRefusal.Unverified),
            "what that sign-in sees is unknown while the linked contact cannot be read (review round 2)");
    }

    /// <summary>The gate as DI builds it (the 9-argument constructor), over the world's REAL evaluator; the contact is the
    /// linked WorkforceHome contact, whose home pair the enabled licensed user carries.</summary>
    private static AssignTaskRecipientGate AssignGate(World world, ExternalDataService portalData, string lookup = "clean")
    {
        var tenant = HomeTenant.ToString("D");
        var row = new ContactBindingRow(LinkedContact, 0, HomeOid.ToString("D"), (int)IdentityPlaneMarker.WorkforceHome,
            Email: TokenEmail, RawExternalTenantId: tenant);
        var identities = new Mock<IContactIdentityStore>(MockBehavior.Strict);
        identities.Setup(i => i.GetContactAsync(LinkedContact, It.IsAny<CancellationToken>())).ReturnsAsync(ContactLookup.Of(row));
        identities.Setup(i => i.ReadHomeTenantAsync(LinkedContact, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HomeTenantLookup.FromStored(tenant));
        identities.Setup(i => i.FindHomeLinkedSystemUsersAsync(HomeTenant, HomeOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HomeLinkLookup.Of(new HomeLinkRow(SystemUser, false, tenant, HomeOid.ToString("D"))));
        var homeContacts = identities.Setup(i => i.FindHomeContactsAsync(HomeTenant, HomeOid, It.IsAny<CancellationToken>()));
        switch (lookup)
        {
            case "failed": homeContacts.ReturnsAsync(ContactLookup.Failed); break;
            case "ambiguous":
                homeContacts.ReturnsAsync(ContactLookup.Of(row, row with { ContactId = Guid.Parse("a3154000-0000-4000-8000-000000000004") }));
                break;
            case "throws": homeContacts.ThrowsAsync(new HttpRequestException("injected")); break;
            default: homeContacts.ReturnsAsync(ContactLookup.Of(row)); break;
        }

        var userIdentity = new Mock<IIdentityNormalizationService>(MockBehavior.Strict);
        userIdentity.Setup(i => i.ResolveAsync(SystemUser, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PersonIdentity(SystemUser, ContactId: DerivedContact));

        return new AssignTaskRecipientGate(
            identities.Object, new AssignedAccessTestDoubles.FakeAssignedAccessStore(),
            new GrantPolicyTestDoubles.FlagStubParticipationService(RootRecordFlags.None), null!, null!, world.Sut(), portalData,
            NullLogger<AssignTaskRecipientGate>.Instance, userIdentity.Object);
    }

    // ── round 3 (F5): the grant email follows the COMPOSED linked term — a wall that cuts it on a non-secure record means
    //    no email, because the read path will not open the record through that grant ─────────────────────────────────────

    private static readonly Guid UnrelatedContact = Guid.Parse("a3154000-0000-4000-8000-000000000005");
    private static readonly Guid UnrelatedOrg = Guid.Parse("a3154000-0000-4000-8000-0000000000d2");
    private static readonly RootRecordFlags SecureFlags = new(IsSecure: true, IsRestricted: false);

    [Theory]
    [InlineData("contact")]
    [InlineData("organization")]
    public async Task GrantEmail_AWallCuttingTheLinkedTermOnANonSecureRecord_SendsNoEmail_MustFire(string subject)
    {
        World Build()
        {
            var w = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate);
            w.Participations.Memberships[LinkedContact] = MemberOf(LinkedOrg);
            return w;
        }

        var (control, controlEmails) = GrantNotifier(Build());
        (await control.NotifyContactGrantAsync(
                ExternalGrantRootType.Matter, LinkedMatter, LinkedContact, ExternalAccessLevel.Collaborate, Granter()))
            .Should().Be(GrantNotificationOutcome.Sent, "control: with no wall the grant opens the record for the linked user");
        controlEmails.Sent.Should().ContainSingle();

        var world = Build();
        if (subject == "contact")
            world.DeniedForContact[LinkedContact] = new HashSet<Guid> { LinkedMatter };
        else
            world.DeniedForOrganization[LinkedOrg] = new HashSet<Guid> { LinkedMatter };
        var (notifier, emails) = GrantNotifier(world);

        var outcome = await notifier.NotifyContactGrantAsync(
            ExternalGrantRootType.Matter, LinkedMatter, LinkedContact, ExternalAccessLevel.Collaborate, Granter());

        outcome.Should().Be(GrantNotificationOutcome.NotApplicable,
            "the wall cuts the linked term on this non-secure record, so the read path will not open it through the grant");
        emails.Sent.Should().BeEmpty("the email would name a record the grant does not open");
    }

    [Fact]
    public async Task GrantEmail_AWallOnAnUnrelatedContactOrOrganization_StillEmails_MustNotFire()
    {
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.Collaborate);
        world.Participations.Memberships[LinkedContact] = MemberOf(LinkedOrg);
        world.DeniedForContact[UnrelatedContact] = new HashSet<Guid> { LinkedMatter };
        world.DeniedForOrganization[UnrelatedOrg] = new HashSet<Guid> { LinkedMatter };
        var (notifier, emails) = GrantNotifier(world);

        var outcome = await notifier.NotifyContactGrantAsync(
            ExternalGrantRootType.Matter, LinkedMatter, LinkedContact, ExternalAccessLevel.Collaborate, Granter());

        outcome.Should().Be(GrantNotificationOutcome.Sent, "a wall naming someone else cuts nothing of the linked term");
        emails.Sent.Should().ContainSingle().Which.To.Should().Be(TokenEmail);
    }

    // ── round 3 (K7): an inactive or removed linked contact adds NO grants but stays a VETO subject — a wall names a
    //    person, and dropping it because the row was deactivated would fail open on a secure record ─────────────────────

    [Theory]
    [InlineData("inactive")]
    [InlineData("removed")]
    public async Task AnInactiveOrRemovedLinkedContact_IsCarriedAsAVetoOnlySubject_NeverAsAGrantTerm(string state)
    {
        var principal = await ResolvedWithLinkedContact(state);

        principal.SystemUserId.Should().Be(SystemUser, "the systemuser still resolves");
        principal.LinkedHomeContactId.Should().BeNull("an inactive or removed contact adds no grants");
        principal.LinkedHomeVetoOnlyContactId.Should().Be(LinkedContact, "its walls still bind");
        principal.LinkedHomeContactUnreadable.Should().BeFalse("the lookup read cleanly");
    }

    [Theory]
    [InlineData("inactive", "contact")]
    [InlineData("inactive", "organization")]
    [InlineData("removed", "contact")]
    [InlineData("removed", "organization")]
    public async Task AWallNamingAnInactiveOrRemovedLinkedContact_OnASecureRecord_RemovesItWhole_AndItsGrantsAddNothing_MustFire(
        string state, string subject)
    {
        var principal = await ResolvedWithLinkedContact(state);
        World Build()
        {
            var w = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess);
            w.Participations.Flags[OwnMatter] = SecureFlags;
            w.Participations.Memberships[LinkedContact] = MemberOf(LinkedOrg);
            return w;
        }

        var control = await Build().Sut().ComposeAsync(principal, Matter, CancellationToken.None);
        control.Contains(OwnMatter).Should().BeTrue("control: with no wall the user reads its own secure record");

        var world = Build();
        if (subject == "contact")
            world.DeniedForContact[LinkedContact] = new HashSet<Guid> { OwnMatter };
        else
            world.DeniedForOrganization[LinkedOrg] = new HashSet<Guid> { OwnMatter };

        var set = await world.Sut().ComposeAsync(principal, Matter, CancellationToken.None);

        set.Contains(OwnMatter).Should().BeFalse(
            "a wall naming the linked contact (or its organization) binds after that contact is deactivated or removed");
        set.Contains(LinkedMatter).Should().BeFalse("an inactive or removed contact's grant opens nothing");
        set.Sources.LinkedContactGrants.Should().BeFalse();
        set.LinkedContactRecordIds.Should().BeEmpty();
        world.Participations.GrantReads.Should().NotContainKey(LinkedContact, "no grant of that contact is read");
    }

    [Fact]
    public async Task AWallNamingAnInactiveLinkedContact_OnANonSecureRecord_CutsTheContactTermsOnly_TheOwnTermStays()
    {
        var principal = await ResolvedWithLinkedContact("inactive");

        var control = await new World().GrantDerived(LinkedMatter).Sut().ComposeAsync(principal, Matter, CancellationToken.None);
        control.Contains(LinkedMatter).Should().BeTrue("control: the derived contact's grant opens it");

        var world = new World().GrantDerived(LinkedMatter);
        world.DeniedForContact[LinkedContact] = new HashSet<Guid> { LinkedMatter, OwnMatter };

        var set = await world.Sut().ComposeAsync(principal, Matter, CancellationToken.None);

        set.Contains(LinkedMatter).Should().BeFalse("on a non-secure record the wall cuts the contact terms");
        set.RightsFor(OwnMatter).Should().Be(MembershipRights, "and never the systemuser's own term there");
    }

    [Fact]
    public async Task ALinkedContactRemovedWithAnUnprovenMarker_IsAnUnknownSubject_SecureCandidatesAreRemovedWhole()
    {
        var store = new Mock<IContactIdentityStore>();
        store.Setup(s => s.FindHomeLinkedSystemUsersAsync(HomeTenant, HomeOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HomeLinkLookup.Of(new HomeLinkRow(SystemUser, false, HomeTenant.ToString("D"), HomeOid.ToString("D"))));
        store.Setup(s => s.FindHomeContactsAsync(HomeTenant, HomeOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ContactLookup.Of(new ContactBindingRow(
                LinkedContact, 0, HomeOid.ToString("D"), ContactBindingDecision.WorkforceHomePlaneValue,
                RawExternalTenantId: HomeTenant.ToString("D"))
            { RemovedMarkerUnproven = true }));
        var binder = new ContactIdentityBinder(store.Object, Tenants(CustomerTenant), new FakeTimeProvider(Now),
            NullLogger<ContactIdentityBinder>.Instance, NoOwnerUnderTest);

        var principal = (await Resolver(binder).ResolveAsync(HomeUser(), CancellationToken.None)).Principal!;

        principal.LinkedHomeContactUnreadable.Should().BeTrue("a removal whose marker is not proven is an unknown subject");
        principal.LinkedHomeContactId.Should().BeNull();
        principal.LinkedHomeVetoOnlyContactId.Should().BeNull();

        var secure = new World();
        secure.Participations.Flags[OwnMatter] = SecureFlags;
        (await secure.Sut().ComposeAsync(principal, Matter, CancellationToken.None)).Contains(OwnMatter)
            .Should().BeFalse("a wall naming the unknown contact cannot be ruled out: secure candidates removed whole");
        (await new World().Sut().ComposeAsync(principal, Matter, CancellationToken.None)).Contains(OwnMatter)
            .Should().BeTrue("a non-secure record the user reaches itself is untouched");
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("removed")]
    public async Task AnInactiveOrRemovedLinkedContact_WithNoWall_LeavesExactlyTheUsersOwnAnswer_MustNotFire(string state)
    {
        var principal = await ResolvedWithLinkedContact(state);
        World Build()
        {
            var w = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess);
            w.Participations.Flags[OwnMatter] = SecureFlags;
            w.Participations.Memberships[LinkedContact] = MemberOf(LinkedOrg);
            return w;
        }

        var own = await Build().Sut().ComposeAsync(UnlinkedPrincipal(), Matter, CancellationToken.None);
        var set = await Build().Sut().ComposeAsync(principal, Matter, CancellationToken.None);

        own.Contains(OwnMatter).Should().BeTrue("the premise: the user reads its own secure record");
        set.Rights.Should().BeEquivalentTo(own.Rights, "no contact grant is added and nothing extra is removed");
        set.LinkedContactRecordIds.Should().BeEmpty();
    }

    [Fact]
    public async Task APlainSystemUserWithNoLink_IsUnchanged_AWallNamingAContactItIsNotLinkedTo_DoesNotBindIt_Control()
    {
        var principal = UnlinkedPrincipal();
        principal.LinkedHomeVetoOnlyContactId.Should().BeNull();
        var world = new World();
        world.Participations.Flags[OwnMatter] = SecureFlags;
        world.Participations.Memberships[LinkedContact] = MemberOf(LinkedOrg);
        world.DeniedForContact[LinkedContact] = new HashSet<Guid> { OwnMatter };
        world.DeniedForOrganization[LinkedOrg] = new HashSet<Guid> { OwnMatter };

        var set = await world.Sut().ComposeAsync(principal, Matter, CancellationToken.None);

        set.Contains(OwnMatter).Should().BeTrue("a user with no link is not that contact: its walls do not bind them");
    }

    /// <summary>The systemuser the A9 home sign-in resolves to, whose linked WorkforceHome contact is
    /// <paramref name="state"/> ("inactive": statecode 1; "removed": a proven removed marker).</summary>
    private static async Task<WorkforcePrincipal> ResolvedWithLinkedContact(string state)
    {
        var store = LinkedStore();
        AddWorkforceHomeContact(store, LinkedContact, oid: HomeOid.ToString("D"));
        if (state == "inactive")
            store.Contacts[LinkedContact].StateCode = 1;
        else
            store.Contacts[LinkedContact].RemovedOn = Now;
        return (await Resolver(store).ResolveAsync(HomeUser(), CancellationToken.None)).Principal!;
    }

    private static ClaimsPrincipal Granter() => new(new ClaimsIdentity(
        new[] { new Claim("oid", Guid.Parse("a3154000-0000-4000-8000-0000000000e1").ToString()), new Claim("name", "Gina Granter") },
        "Test"));

    /// <summary>
    /// The PRODUCTION grant notifier over the world's REAL evaluator: the grantee is the linked WorkforceHome contact (an
    /// onboarded home binding with an email), whose home pair the enabled licensed user carries; the user's own No Access
    /// check reads no secure flag. Doubled are only the I/O boundaries (the identity store, the user-identity read, the record
    /// name read, the email send).
    /// </summary>
    private static (GrantAccessNotifier Notifier, GrantAccessNotifierExternalTests.RecordingEmails Emails) GrantNotifier(World world)
    {
        var tenant = HomeTenant.ToString("D");
        var row = new ContactBindingRow(LinkedContact, 0, HomeOid.ToString("D"), (int)IdentityPlaneMarker.WorkforceHome,
            Email: TokenEmail, RawExternalTenantId: tenant);
        var identities = new Mock<IContactIdentityStore>(MockBehavior.Strict);
        identities.Setup(i => i.GetContactAsync(LinkedContact, It.IsAny<CancellationToken>())).ReturnsAsync(ContactLookup.Of(row));
        identities.Setup(i => i.ReadHomeTenantAsync(LinkedContact, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HomeTenantLookup.FromStored(tenant));
        identities.Setup(i => i.FindHomeLinkedSystemUsersAsync(HomeTenant, HomeOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HomeLinkLookup.Of(new HomeLinkRow(SystemUser, false, tenant, HomeOid.ToString("D"))));
        identities.Setup(i => i.FindHomeContactsAsync(HomeTenant, HomeOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ContactLookup.Of(row));
        var userIdentity = new Mock<IIdentityNormalizationService>(MockBehavior.Strict);
        userIdentity.Setup(i => i.ResolveAsync(SystemUser, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PersonIdentity(SystemUser, ContactId: DerivedContact));

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ExternalAccess:PortalUrl"] = "https://external.spaarke.test" })
            .Build();
        var participations = new GrantPolicyTestDoubles.FlagStubParticipationService(RootRecordFlags.None);
        var wallIdentities = new InMemoryContactIdentityStore();
        wallIdentities.AddSystemUser(SystemUser, Guid.NewGuid(), "licensed@customer.example");
        var guard = new Sprk.Bff.Api.Infrastructure.ExternalAccess.SecureShareNoAccessGuard(
            participations, new GrantPolicyTestDoubles.SeamNoAccessListReader(), wallIdentities,
            AssignedAccessTestDoubles.NoFilingRows(),
            NullLogger<Sprk.Bff.Api.Infrastructure.ExternalAccess.SecureShareNoAccessGuard>.Instance);
        var emails = new GrantAccessNotifierExternalTests.RecordingEmails();

        var notifier = new GrantAccessNotifier(
            new Sprk.Bff.Api.Services.NotificationService(
                new Mock<IGenericEntityService>().Object, NullLogger<Sprk.Bff.Api.Services.NotificationService>.Instance),
            new GrantAccessNotifierExternalTests.FakeDataverse(), identities.Object,
            new AssignedAccessTestDoubles.FakeAssignedAccessStore(), guard, participations, emails,
            new Sprk.Bff.Api.Configuration.CustomerIdentity(
                Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.CustomerOptions { Id = "acme" }), config,
                NullLogger<Sprk.Bff.Api.Configuration.CustomerIdentity>.Instance),
            config, NullLogger<GrantAccessNotifier>.Instance, world.Sut(), userIdentity.Object);
        return (notifier, emails);
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static WorkforcePrincipal LinkedPrincipal() => WorkforcePrincipalResolution.ForSystemUser(
        SystemUser, DerivedContact, HomeOid.ToString("D"), HomeTenant.ToString("D"), TokenEmail,
        linkedHomeContactId: LinkedContact).Principal!;

    private static WorkforcePrincipal UnlinkedPrincipal() => WorkforcePrincipalResolution.ForSystemUser(
        SystemUser, DerivedContact, HomeOid.ToString("D"), HomeTenant.ToString("D"), TokenEmail).Principal!;

    /// <summary>The A9 home token: customer tid, acct = 0, a user token, authenticated by the WorkforceHome scheme.</summary>
    private static ClaimsPrincipal HomeUser() => new(new ClaimsIdentity(new[]
    {
        new Claim("scp", "user_impersonation"), new Claim("sub", "pairwise"), new Claim("acct", "0"),
        new Claim("oid", HomeOid.ToString("D")), new Claim("tid", HomeTenant.ToString("D")), new Claim("email", TokenEmail),
    }, authenticationType: AuthSchemes.WorkforceHome));

    /// <summary>A store whose enabled systemuser carries the stored home link on its SECURED pair (and its mirrors).</summary>
    private static InMemoryContactIdentityStore LinkedStore()
    {
        var store = new InMemoryContactIdentityStore();
        var u = store.AddSystemUser(SystemUser, Guid.NewGuid(), "licensed@customer.example");
        u.HomeTenantId = u.HomeTenantIdKey = HomeTenant.ToString("D");
        u.HomeObjectId = u.HomeObjectIdKey = HomeOid.ToString("D");
        return store;
    }

    private static void AddWorkforceHomeContact(InMemoryContactIdentityStore store, Guid id, string? oid)
    {
        var c = store.AddContact(id, email: TokenEmail, oid: oid);
        c.Plane = ContactBindingDecision.WorkforceHomePlaneValue;
        c.ExternalTenantId = HomeTenant.ToString("D");
    }

    private static WorkforcePrincipalResolver Resolver(InMemoryContactIdentityStore store) => Resolver(Binder(store));

    private static WorkforcePrincipalResolver Resolver(ContactIdentityBinder binder)
    {
        var identity = new Mock<IIdentityNormalizationService>();
        identity.Setup(i => i.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid suid, CancellationToken _) => new PersonIdentity(suid, ContactId: DerivedContact));
        return new WorkforcePrincipalResolver(
            identity.Object, new Mock<IDataverseService>(MockBehavior.Strict).Object, new Mock<ITenantCache>(MockBehavior.Strict).Object,
            binder, new ConfigurationBuilder().Build(), NullLogger<WorkforcePrincipalResolver>.Instance);
    }

    /// <summary>The gate's module-boundary state: grants per contact, flags, deny entries, the systemuser's own term.</summary>
    private sealed class World
    {
        public PerContactParticipations Participations { get; } = new();
        public Dictionary<Guid, HashSet<Guid>> DeniedForContact { get; } = new();
        public HashSet<Guid> DeniedForSystemUser { get; } = new();

        /// <summary>Deny entries naming an organization (the subject axis), by organization (review round 2, item 5).</summary>
        public Dictionary<Guid, HashSet<Guid>> DeniedForOrganization { get; } = new();
        public Guid[] ExternalUsers { get; set; } = Array.Empty<Guid>();

        /// <summary>The live removed-marker read per contact (none removed by default).</summary>
        public Dictionary<Guid, RemovedMarkerRead> RemovedMarkers { get; } = new();

        /// <summary>The filing walk's Dataverse (no record filed under anything by default).</summary>
        public IGenericEntityService? Entities { get; set; }

        /// <summary>A grant of the linked contact's own (direct level = <paramref name="level"/>).</summary>
        public World GrantLinked(Guid matter, ExternalAccessLevel level) => Grant(LinkedContact, matter, level, level);

        /// <summary>A linked-contact grant whose direct level differs (<c>null</c>: organization-inherited only).</summary>
        public World GrantLinked(Guid matter, ExternalAccessLevel level, ExternalAccessLevel? direct)
            => Grant(LinkedContact, matter, level, direct);

        public World GrantDerived(Guid matter) => Grant(DerivedContact, matter, ExternalAccessLevel.ViewOnly, ExternalAccessLevel.ViewOnly);

        /// <summary>A linked-contact WORK-ASSIGNMENT grant (<paramref name="direct"/> null: organization-inherited only).</summary>
        public World GrantLinkedWorkAssignment(Guid workAssignment, ExternalAccessLevel level, ExternalAccessLevel? direct)
        {
            Participations.WorkAssignmentGrants.TryAdd(LinkedContact, new List<ExternalRootGrant>());
            Participations.WorkAssignmentGrants[LinkedContact].Add(
                new ExternalRootGrant { RecordId = workAssignment, AccessLevel = level, DirectAccessLevel = direct });
            return this;
        }

        private World Grant(Guid contact, Guid matter, ExternalAccessLevel level, ExternalAccessLevel? direct)
        {
            Participations.MatterGrants.TryAdd(contact, new List<ExternalRootGrant>());
            Participations.MatterGrants[contact].Add(new ExternalRootGrant { RecordId = matter, AccessLevel = level, DirectAccessLevel = direct });
            return this;
        }

        private IContactIdentityStore Identities()
        {
            var store = new Mock<IContactIdentityStore>(MockBehavior.Strict);
            store.Setup(s => s.GetSystemUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid id, CancellationToken _) =>
                    new SystemUserLookup(LookupStatus.Read, new SystemUserIdentityRow(id, null, null, null, null, null)));
            store.Setup(s => s.ReadRemovedMarkerAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid contact, CancellationToken _) => RemovedMarkers.GetValueOrDefault(contact, RemovedMarkerRead.NotRemoved));
            return store.Object;
        }

        public AccessibleRecordSetService Sut(IImpersonatedRootSetSource? impersonated = null)
        {
            var membership = new Mock<IMembershipResolverService>();
            membership
                .Setup(m => m.ResolveAsync(SystemUser, It.IsAny<string>(), It.IsAny<MembershipResolveOptions?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid _, string entity, MembershipResolveOptions? _, CancellationToken _) =>
                {
                    var ids = entity == Matter ? new[] { OwnMatter } : Array.Empty<Guid>();
                    return new MembershipResponse(entity, new PersonIdentity(SystemUser, ContactId: DerivedContact), ids,
                        new Dictionary<string, IReadOnlyList<Guid>>(), ids.Length, DateTimeOffset.UtcNow.AddMinutes(5));
                });

            return new AccessibleRecordSetService(
                membership.Object, Participations, new Mock<ISubjectStandingGrantReader>(MockBehavior.Strict).Object,
                DenyReader(), Identities(), InternalSystemUsers(ExternalUsers), Entities ?? NoFilingEntities(),
                NullLogger<AccessibleRecordSetService>.Instance,
                impersonatedRootSets: impersonated,
                externalAccessOptions: Microsoft.Extensions.Options.Options.Create(new ExternalAccessOptions
                {
                    ImpersonatedRootSets = new ImpersonatedRootSetsOptions { Enabled = impersonated is not null },
                }));
        }

        private INoAccessListReader DenyReader()
        {
            NoAccessListResult Result(IEnumerable<Guid> denied, NoAccessSubjectKinds kind)
            {
                var ids = denied.ToHashSet();
                return new NoAccessListResult
                {
                    DeniedRecordIds = ids,
                    DenyingEntryIds = ids.ToDictionary(id => id, _ => (IReadOnlyList<Guid>)new[] { Guid.NewGuid() }),
                    DenyingSubjectKinds = ids.ToDictionary(id => id, _ => kind),
                    FailedClosed = false,
                };
            }

            // Review round 2 (item 5): the organization axis — an entry naming an organization a subject contact is an
            // active member of (the subjects' OrganizationIds) — reported with its own kind, as the real reader does.
            NoAccessListResult Decide(
                Guid? systemUser, IEnumerable<Guid> contacts, IEnumerable<Guid> organizations,
                IReadOnlyCollection<NoAccessCandidateRecord> candidates)
            {
                var kinds = new Dictionary<Guid, NoAccessSubjectKinds>();
                foreach (var id in candidates.Select(c => c.RecordId).Distinct())
                {
                    var kind = NoAccessSubjectKinds.None;
                    if (systemUser == SystemUser && DeniedForSystemUser.Contains(id))
                        kind |= NoAccessSubjectKinds.SystemUser;
                    if (contacts.Any(c => DeniedForContact.TryGetValue(c, out var d) && d.Contains(id)))
                        kind |= NoAccessSubjectKinds.Contact;
                    if (organizations.Any(o => DeniedForOrganization.TryGetValue(o, out var d) && d.Contains(id)))
                        kind |= NoAccessSubjectKinds.Organization;
                    if (kind != NoAccessSubjectKinds.None)
                        kinds[id] = kind;
                }

                var result = Result(kinds.Keys, NoAccessSubjectKinds.None);
                return new NoAccessListResult
                {
                    DeniedRecordIds = result.DeniedRecordIds,
                    DenyingEntryIds = result.DenyingEntryIds,
                    DenyingSubjectKinds = kinds,
                    FailedClosed = false,
                };
            }

            var reader = new Mock<INoAccessListReader>(MockBehavior.Strict);
            reader.Setup(r => r.GetDeniedRecordsAsync(
                    It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<IReadOnlyCollection<NoAccessCandidateRecord>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid? contact, IReadOnlyCollection<Guid> organizations, IReadOnlyCollection<NoAccessCandidateRecord> candidates, CancellationToken _) =>
                    Decide(null, contact is { } c ? new[] { c } : Array.Empty<Guid>(), organizations ?? Array.Empty<Guid>(), candidates));
            reader.Setup(r => r.GetDeniedRecordsAsync(
                    It.IsAny<NoAccessSubjects>(), It.IsAny<IReadOnlyCollection<NoAccessCandidateRecord>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((NoAccessSubjects subjects, IReadOnlyCollection<NoAccessCandidateRecord> candidates, CancellationToken _) =>
                    Decide(subjects.SystemUserId, subjects.ContactIds, subjects.OrganizationIds, candidates));
            return reader.Object;
        }
    }

    /// <summary>
    /// Participation reads per contact (the systemuser plane now reads two contacts). Every read the composition makes is
    /// overridden: the base implementation needs a credential and fails closed without one.
    /// </summary>
    private sealed class PerContactParticipations : ExternalParticipationService
    {
        public PerContactParticipations()
            : base(new HttpClient(), cache: null!, configuration: null!, credential: null!, httpContextAccessor: null!,
                   logger: NullLogger<ExternalParticipationService>.Instance, filing: NoFilingEntities())
        {
        }

        public Dictionary<Guid, List<ExternalRootGrant>> MatterGrants { get; } = new();
        public Dictionary<Guid, List<ExternalRootGrant>> WorkAssignmentGrants { get; } = new();
        public Dictionary<Guid, int> GrantReads { get; } = new();
        public HashSet<Guid> ThrowOnGrantsFor { get; } = new();
        public Dictionary<Guid, RootRecordFlags> Flags { get; } = new();

        /// <summary>The live contact state per contact (Active by default).</summary>
        public Dictionary<Guid, ContactRecordState> ContactStates { get; } = new();

        public override Task<ExternalGrantSet> GetGrantSetAsync(Guid contactId, CancellationToken ct = default)
        {
            GrantReads[contactId] = GrantReads.GetValueOrDefault(contactId) + 1;
            if (ThrowOnGrantsFor.Contains(contactId))
            {
                throw new InvalidOperationException("injected grant-read fault");
            }

            return Task.FromResult(new ExternalGrantSet
            {
                Projects = Array.Empty<ExternalParticipation>(),
                MatterGrants = MatterGrants.TryGetValue(contactId, out var grants) ? grants : new List<ExternalRootGrant>(),
                WorkAssignmentGrants = WorkAssignmentGrants.TryGetValue(contactId, out var waGrants)
                    ? waGrants
                    : new List<ExternalRootGrant>(),
            });
        }

        public override Task<IReadOnlyDictionary<Guid, RootRecordFlags>> GetRootRecordFlagsAsync(
            string entityType, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, RootRecordFlags>>(recordIds.Distinct().ToDictionary(
                id => id, id => Flags.TryGetValue(id, out var f) ? f : RootRecordFlags.None));

        internal override Task<ContactRecordState> QueryContactStateAsync(Guid contactId, CancellationToken ct)
            => Task.FromResult(ContactStates.GetValueOrDefault(contactId, ContactRecordState.Active));

        /// <summary>Each contact's active organization memberships (none by default; review round 2, item 5).</summary>
        internal Dictionary<Guid, ActiveOrgMemberships> Memberships { get; } = new();

        internal override Task<ActiveOrgMemberships> ReadOrganizationMembershipsAsync(Guid contactId, CancellationToken ct = default)
            => Task.FromResult(Memberships.GetValueOrDefault(contactId, ActiveOrgMemberships.None));

        public override Task<IReadOnlyDictionary<Guid, ReferencedOrganizations>> GetReferencedOrganizationIdsAsync(
            string entityType, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, ReferencedOrganizations>>(
                recordIds.Distinct().ToDictionary(id => id, _ => ReferencedOrganizations.None));
    }
}
