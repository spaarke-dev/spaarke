using System.Net.Http;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Ai.Membership.Models;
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

    // ── (b) Restricted: every contact term goes, the linked contact's included; the own term only for an external user ──────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestrictedRecord_DropsTheLinkedContactsGrant_AndTheOwnTermOnlyForAnExternalUser(bool userIsExternal)
    {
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
        var world = new World().GrantLinked(LinkedMatter, ExternalAccessLevel.FullAccess, direct: ExternalAccessLevel.FullAccess);
        world.Participations.Flags[LinkedMatter] = new RootRecordFlags(IsSecure: true, IsRestricted: false);
        world.DeniedForSystemUser.Add(LinkedMatter);

        var set = await world.Sut().ComposeAsync(LinkedPrincipal(), Matter, CancellationToken.None);

        set.Contains(LinkedMatter).Should().BeFalse("the systemuser's wall on a secure record removes it whole, whatever term opened it");
        set.LinkedContactRecordIds.Should().BeEmpty();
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
        public Guid[] ExternalUsers { get; set; } = Array.Empty<Guid>();

        /// <summary>A grant of the linked contact's own (direct level = <paramref name="level"/>).</summary>
        public World GrantLinked(Guid matter, ExternalAccessLevel level) => Grant(LinkedContact, matter, level, level);

        /// <summary>A linked-contact grant whose direct level differs (<c>null</c>: organization-inherited only).</summary>
        public World GrantLinked(Guid matter, ExternalAccessLevel level, ExternalAccessLevel? direct)
            => Grant(LinkedContact, matter, level, direct);

        public World GrantDerived(Guid matter) => Grant(DerivedContact, matter, ExternalAccessLevel.ViewOnly, ExternalAccessLevel.ViewOnly);

        private World Grant(Guid contact, Guid matter, ExternalAccessLevel level, ExternalAccessLevel? direct)
        {
            Participations.MatterGrants.TryAdd(contact, new List<ExternalRootGrant>());
            Participations.MatterGrants[contact].Add(new ExternalRootGrant { RecordId = matter, AccessLevel = level, DirectAccessLevel = direct });
            return this;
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
                DenyReader(), UnlinkedIdentityStore(), InternalSystemUsers(ExternalUsers), NoFilingEntities(),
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

            var reader = new Mock<INoAccessListReader>(MockBehavior.Strict);
            reader.Setup(r => r.GetDeniedRecordsAsync(
                    It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<IReadOnlyCollection<NoAccessCandidateRecord>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid? contact, IReadOnlyCollection<Guid> _, IReadOnlyCollection<NoAccessCandidateRecord> candidates, CancellationToken _) =>
                    Result(candidates.Select(c => c.RecordId)
                        .Where(id => contact is { } c && DeniedForContact.TryGetValue(c, out var d) && d.Contains(id)),
                        NoAccessSubjectKinds.Contact));
            reader.Setup(r => r.GetDeniedRecordsAsync(
                    It.IsAny<NoAccessSubjects>(), It.IsAny<IReadOnlyCollection<NoAccessCandidateRecord>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((NoAccessSubjects subjects, IReadOnlyCollection<NoAccessCandidateRecord> candidates, CancellationToken _) =>
                    Result(candidates.Select(c => c.RecordId).Where(id =>
                            (subjects.SystemUserId == SystemUser && DeniedForSystemUser.Contains(id))
                            || subjects.ContactIds.Any(c => DeniedForContact.TryGetValue(c, out var d) && d.Contains(id))),
                        subjects.SystemUserId == SystemUser ? NoAccessSubjectKinds.SystemUser : NoAccessSubjectKinds.Contact));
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
        public Dictionary<Guid, int> GrantReads { get; } = new();
        public HashSet<Guid> ThrowOnGrantsFor { get; } = new();
        public Dictionary<Guid, RootRecordFlags> Flags { get; } = new();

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
                WorkAssignmentGrants = Array.Empty<ExternalRootGrant>(),
            });
        }

        public override Task<IReadOnlyDictionary<Guid, RootRecordFlags>> GetRootRecordFlagsAsync(
            string entityType, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, RootRecordFlags>>(recordIds.Distinct().ToDictionary(
                id => id, id => Flags.TryGetValue(id, out var f) ? f : RootRecordFlags.None));

        internal override Task<ContactRecordState> QueryContactStateAsync(Guid contactId, CancellationToken ct)
            => Task.FromResult(ContactRecordState.Active);

        internal override Task<ActiveOrgMemberships> ReadOrganizationMembershipsAsync(Guid contactId, CancellationToken ct = default)
            => Task.FromResult(ActiveOrgMemberships.None);

        public override Task<IReadOnlyDictionary<Guid, ReferencedOrganizations>> GetReferencedOrganizationIdsAsync(
            string entityType, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, ReferencedOrganizations>>(
                recordIds.Distinct().ToDictionary(id => id, _ => ReferencedOrganizations.None));
    }
}
