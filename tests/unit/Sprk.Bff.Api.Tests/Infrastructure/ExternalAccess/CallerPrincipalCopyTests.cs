using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Moq;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess;

/// <summary>
/// #3154 review round 1 (F1): <see cref="CallerPrincipal.WithoutLinkedContactOnlyRights()"/> copies the principal by hand,
/// so a property added to <see cref="CallerPrincipal"/> and not copied would silently fall to its default on every request a
/// linked user's ceiling narrows. The first test pins the set of settable properties (it fails on an addition until the copy
/// and this list are updated together); the second proves the copy keeps every one of them except the narrowed rights.
/// </summary>
public sealed class CallerPrincipalCopyTests
{
    private static readonly Guid Project = Guid.Parse("a3154200-0000-4000-8000-000000000001");
    private static readonly Guid Matter = Guid.Parse("a3154200-0000-4000-8000-000000000002");
    private static readonly Guid OtherMatter = Guid.Parse("a3154200-0000-4000-8000-000000000003");
    private static readonly Guid WorkAssignment = Guid.Parse("a3154200-0000-4000-8000-000000000004");

    private static readonly AccessRights Collaborate = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate);

    [Fact]
    public void TheSettablePropertiesOfCallerPrincipal_AreExactlyTheOnesTheCopyCopies()
    {
        typeof(CallerPrincipal).GetProperties()
            .Where(p => p.SetMethod is { IsPublic: true })
            .Select(p => p.Name)
            .Should().BeEquivalentTo(
                "Plane", "ContactId", "SystemUserId", "ContactUnreadable", "Email", "Oid", "ProjectAccess", "MatterAccess",
                "WorkAssignmentAccess", "UndatedAccessTermEntityTypes", "DataverseConfirmsWrites",
                "LinkedContactGrantsOpenRecords", "LinkedContactOnlyRights", "TruncatedRootEntityTypes",
                "ComposedRootTypes", "HasSeparateLinkedHomeContact");
    }

    private static readonly Guid OtherProject = Guid.Parse("a3154200-0000-4000-8000-000000000005");
    private static readonly Guid OtherWorkAssignment = Guid.Parse("a3154200-0000-4000-8000-000000000006");

    /// <summary>A linked user: on Project, Matter and WorkAssignment the linked contact gives <paramref name="linkedOnly"/>
    /// alone, on top of what the user holds itself (Collaborate minus <paramref name="linkedOnly"/>); the Other* records
    /// are the user's own.</summary>
    private static CallerPrincipal Linked(AccessRights linkedOnly, bool tabs = true) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = Guid.Parse("a3154200-0000-4000-8000-0000000000c1"),
        SystemUserId = Guid.Parse("a3154200-0000-4000-8000-000000000051"),
        ContactUnreadable = true,
        Email = "pat@customer.test",
        Oid = "oid-1",
        ProjectAccess = new[]
        {
            new CallerProjectAccess { ProjectId = Project, Rights = Collaborate },
            new CallerProjectAccess { ProjectId = OtherProject, Rights = Collaborate },
        },
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = Collaborate, [OtherMatter] = Collaborate },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights> { [WorkAssignment] = Collaborate, [OtherWorkAssignment] = AccessRights.Read },
        UndatedAccessTermEntityTypes = new HashSet<string> { "sprk_matter" },
        DataverseConfirmsWrites = true,
        HasSeparateLinkedHomeContact = true,
        LinkedContactGrantsOpenRecords = tabs,
        LinkedContactOnlyRights = new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
        {
            [(ExternalGrantRootType.Project, Project)] = linkedOnly,
            [(ExternalGrantRootType.Matter, Matter)] = linkedOnly,
            [(ExternalGrantRootType.WorkAssignment, WorkAssignment)] = linkedOnly,
        },
        TruncatedRootEntityTypes = new HashSet<string> { "sprk_project" },
    };

    [Fact]
    public void TheCopy_RemovesEveryLinkedOnlyRight_ReadIncluded_OnAllThreeMaps_AndKeepsEveryOtherProperty()
    {
        var original = Linked(Collaborate);

        var copy = original.WithoutLinkedContactOnlyRights();

        copy.Should().NotBeSameAs(original);
        copy.ProjectAccess.Select(p => p.ProjectId).Should().Equal(new[] { OtherProject }, "a record only the linked contact opens is gone");
        copy.MatterAccess.Keys.Should().Equal(new[] { OtherMatter });
        copy.WorkAssignmentAccess.Keys.Should().Equal(new[] { OtherWorkAssignment });
        copy.MatterAccess[OtherMatter].Should().Be(Collaborate, "the user's own record is untouched");
        copy.LinkedContactOnlyRights.Should().BeEmpty();
        copy.LinkedContactGrantsOpenRecords.Should().BeFalse("the record tabs the linked grants open go with them");
        copy.HoldsLinkedContactTerm.Should().BeFalse();

        // Every other settable property (the stored state; computed views follow from it) is carried over unchanged.
        foreach (var property in typeof(CallerPrincipal).GetProperties()
                     .Where(p => p.SetMethod is { IsPublic: true })
                     .Where(p => p.Name is not (nameof(CallerPrincipal.MatterAccess)
                         or nameof(CallerPrincipal.WorkAssignmentAccess)
                         or nameof(CallerPrincipal.ProjectAccess)
                         or nameof(CallerPrincipal.LinkedContactOnlyRights)
                         or nameof(CallerPrincipal.LinkedContactGrantsOpenRecords))))
        {
            property.GetValue(copy).Should().BeEquivalentTo(property.GetValue(original), property.Name);
        }
    }

    /// <summary>#4817 rule 1: the copy keeps the list of composed root types, and copying reads no refused view.</summary>
    [Fact]
    public void TheCopyOfAPrincipalThatComposedProjectsOnly_StillRefusesTheOtherRootTypes()
    {
        var original = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = Guid.Parse("a3154200-0000-4000-8000-0000000000c1"),
            SystemUserId = Guid.Parse("a3154200-0000-4000-8000-000000000051"),
            ComposedRootTypes = ExternalRootTypes.Of(ExternalGrantRootType.Project),
            ProjectAccess = new[]
            {
                new CallerProjectAccess { ProjectId = Project, Rights = Collaborate },
                new CallerProjectAccess { ProjectId = OtherProject, Rights = Collaborate },
            },
            LinkedContactGrantsOpenRecords = true,
            LinkedContactOnlyRights = new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
            {
                [(ExternalGrantRootType.Project, Project)] = Collaborate,
            },
        };
        original.HoldsLinkedContactTerm.Should().BeTrue();

        var copy = original.WithoutLinkedContactOnlyRights();

        copy.Should().NotBeSameAs(original);
        copy.ComposedRootTypes.Should().BeEquivalentTo(new[] { ExternalGrantRootType.Project });
        copy.ProjectAccess.Select(p => p.ProjectId).Should().Equal(OtherProject);
        ((Func<object>)(() => copy.MatterAccess)).Should().Throw<RootTypeNotComposedException>();
        ((Func<object>)(() => copy.WorkAssignmentAccess)).Should().Throw<RootTypeNotComposedException>();
        ((Func<object>)(() => copy.LinkedContactGrantsOpenRecords)).Should().Throw<RootTypeNotComposedException>();
    }

    [Fact]
    public void APartlyLinkedOnlyRecord_KeepsWhatTheUserHoldsItself()
    {
        var copy = Linked(AccessRights.Write | AccessRights.Create).WithoutLinkedContactOnlyRights();

        var own = Collaborate & ~(AccessRights.Write | AccessRights.Create);
        copy.ProjectAccess.Single(p => p.ProjectId == Project).Rights.Should().Be(own);
        copy.MatterAccess[Matter].Should().Be(own);
        copy.WorkAssignmentAccess[WorkAssignment].Should().Be(own);
    }

    [Fact]
    public void ReadOnlyLinkedRights_AreStillBound()
    {
        var original = Linked(AccessRights.Read, tabs: false);

        original.HoldsLinkedContactTerm.Should().BeTrue("Read only the linked contact gives is the contact's access too");
        original.WithoutLinkedContactOnlyRights().MatterAccess[Matter].Should().Be(Collaborate & ~AccessRights.Read);
    }

    [Fact]
    public void NothingLinked_TheSameInstanceComesBack()
    {
        var original = Linked(AccessRights.None, tabs: false);

        original.HoldsLinkedContactTerm.Should().BeFalse();
        original.WithoutLinkedContactOnlyRights().Should().BeSameAs(original);
    }

    [Fact]
    public void PerTable_KeepsTheLinkedOnlyRightsOfTheKeptRootTypes_AndTheTabsOnlyWhenKept()
    {
        var original = Linked(Collaborate);

        var copy = original.WithoutLinkedContactOnlyRights(
            new HashSet<ExternalGrantRootType> { ExternalGrantRootType.Matter }, keepRecordTabs: false);

        copy.MatterAccess[Matter].Should().Be(Collaborate, "the role can Read sprk_matter: kept");
        copy.ProjectAccess.Select(p => p.ProjectId).Should().Equal(new[] { OtherProject });
        copy.WorkAssignmentAccess.Keys.Should().Equal(new[] { OtherWorkAssignment });
        copy.LinkedContactOnlyRights.Keys.Should().Equal(new[] { (ExternalGrantRootType.Matter, Matter) });
        copy.LinkedContactGrantsOpenRecords.Should().BeFalse();

        original.WithoutLinkedContactOnlyRights(
                new HashSet<ExternalGrantRootType> { ExternalGrantRootType.Project, ExternalGrantRootType.Matter, ExternalGrantRootType.WorkAssignment },
                keepRecordTabs: true)
            .Should().BeSameAs(original, "control: everything kept, nothing to copy");
    }

    // ── the binding decision itself (WorkforceRoleCeilingGate.BindLinkedContactTermAsync) ─────────────────────────────

    private static IDataversePrivilegeChecker Answering(WorkforceRoleCeiling ceiling)
    {
        var checker = new Mock<IDataversePrivilegeChecker>(MockBehavior.Strict);
        checker.Setup(c => c.GetWorkforceRoleCeilingAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ceiling);
        return checker.Object;
    }

    private static WorkforceRoleCeiling OwnerRoleWithout(string? table, AccessRights removed)
    {
        var map = WorkforceCeilingDouble.OwnerPrerequisite.ToDictionary(kv => kv.Key, kv => kv.Value);
        if (table is not null) map[table] &= ~removed;
        return WorkforceRoleCeiling.Available(map);
    }

    private static readonly WorkforceCeilingRequirement[] EventCreate =
    {
        new(WorkforceRoleCeilingGate.EventTable, AccessRights.Create),
        new(WorkforceRoleCeilingGate.MatterTable, AccessRights.AppendTo),
    };

    [Fact]
    public async Task Bind_RoleLacksARequirement_RemovesTheLinkedOnlyWriteRights_MustFire()
    {
        var principal = Linked(Collaborate);

        var bound = await WorkforceRoleCeilingGate.BindLinkedContactTermAsync(
            principal, Answering(OwnerRoleWithout(WorkforceRoleCeilingGate.EventTable, AccessRights.Create)), EventCreate,
            NullLogger.Instance, CancellationToken.None);

        bound.MatterAccess.Should().NotContainKey(Matter, "Read included: the contact itself would be refused here");
        bound.MatterAccess[OtherMatter].Should().Be(Collaborate);
    }

    [Fact]
    public async Task Bind_RoleHoldsEveryRequirement_KeepsThePrincipal_MustNotFire()
    {
        var principal = Linked(Collaborate);

        (await WorkforceRoleCeilingGate.BindLinkedContactTermAsync(
            principal, Answering(OwnerRoleWithout(null, AccessRights.None)), EventCreate, NullLogger.Instance, CancellationToken.None))
            .Should().BeSameAs(principal);
    }

    [Theory]
    [InlineData("unavailable role")]
    [InlineData("empty requirement set")]
    public async Task Bind_FailsClosed_WhenTheRoleCannotBeRead_OrTheRouteDeclaresNothing(string because)
    {
        var principal = Linked(Collaborate);
        var ceiling = because == "unavailable role"
            ? WorkforceRoleCeiling.Unavailable("read_failed")
            : OwnerRoleWithout(null, AccessRights.None);
        var required = because == "empty requirement set" ? Array.Empty<WorkforceCeilingRequirement>() : EventCreate;

        var bound = await WorkforceRoleCeilingGate.BindLinkedContactTermAsync(
            principal, Answering(ceiling), required, NullLogger.Instance, CancellationToken.None);

        bound.MatterAccess.Should().NotContainKey(Matter, because);
    }

    // ── the per-table binding (owner decision A: the in-handler, exempt and set-less routes) ────────────────────────────

    [Fact]
    public async Task PerTable_RoleCannotReadTheMatterTable_DropsTheLinkedOnlyMatter_KeepsTheOthers_MustFire()
    {
        var principal = Linked(Collaborate);

        var bound = await WorkforceRoleCeilingGate.BindLinkedContactTermPerTableAsync(
            principal, Answering(OwnerRoleWithout(WorkforceRoleCeilingGate.MatterTable, AccessRights.Read)),
            NullLogger.Instance, CancellationToken.None);

        bound.MatterAccess.Should().NotContainKey(Matter);
        bound.MatterAccess.Should().ContainKey(OtherMatter);
        bound.ProjectAccess.Should().Contain(p => p.ProjectId == Project, "the role can Read sprk_project");
        bound.WorkAssignmentAccess.Should().ContainKey(WorkAssignment);
        bound.LinkedContactGrantsOpenRecords.Should().BeTrue("the role can Read sprk_workassignment, the record tabs' table");
    }

    [Fact]
    public async Task PerTable_RoleCannotReadTheTabTable_DropsTheTabs_AndThoseRecords()
    {
        var bound = await WorkforceRoleCeilingGate.BindLinkedContactTermPerTableAsync(
            Linked(Collaborate), Answering(OwnerRoleWithout(WorkforceRoleCeilingGate.WorkAssignmentTable, AccessRights.Read)),
            NullLogger.Instance, CancellationToken.None);

        bound.LinkedContactGrantsOpenRecords.Should().BeFalse();
        bound.WorkAssignmentAccess.Should().NotContainKey(WorkAssignment);
    }

    [Fact]
    public async Task PerTable_RoleReadsEveryTable_KeepsThePrincipal_MustNotFire()
    {
        var principal = Linked(Collaborate);

        (await WorkforceRoleCeilingGate.BindLinkedContactTermPerTableAsync(
                principal, Answering(OwnerRoleWithout(null, AccessRights.None)), NullLogger.Instance, CancellationToken.None))
            .Should().BeSameAs(principal);
    }

    [Fact]
    public async Task PerTable_UnavailableRole_KeepsNothing()
    {
        var bound = await WorkforceRoleCeilingGate.BindLinkedContactTermPerTableAsync(
            Linked(Collaborate), Answering(WorkforceRoleCeiling.Unavailable("read_failed")), NullLogger.Instance, CancellationToken.None);

        bound.HoldsLinkedContactTerm.Should().BeFalse();
    }
}
