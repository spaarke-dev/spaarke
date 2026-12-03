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
/// #3154 review round 1 (F1): <see cref="CallerPrincipal.WithoutLinkedContactOnlyWriteRights"/> copies the principal by hand,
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
                "LinkedContactGrantsOpenRecords", "LinkedContactOnlyRights", "TruncatedRootEntityTypes");
    }

    private static CallerPrincipal Linked(AccessRights linkedOnlyOnMatter) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = Guid.Parse("a3154200-0000-4000-8000-0000000000c1"),
        SystemUserId = Guid.Parse("a3154200-0000-4000-8000-000000000051"),
        ContactUnreadable = true,
        Email = "pat@customer.test",
        Oid = "oid-1",
        ProjectAccess = new[] { new CallerProjectAccess { ProjectId = Project, Rights = Collaborate } },
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = Collaborate, [OtherMatter] = Collaborate },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights> { [WorkAssignment] = AccessRights.Read },
        UndatedAccessTermEntityTypes = new HashSet<string> { "sprk_matter" },
        DataverseConfirmsWrites = true,
        LinkedContactGrantsOpenRecords = true,
        LinkedContactOnlyRights = new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
        {
            [(ExternalGrantRootType.Matter, Matter)] = linkedOnlyOnMatter,
        },
        TruncatedRootEntityTypes = new HashSet<string> { "sprk_project" },
    };

    [Fact]
    public void TheCopy_NarrowsOnlyTheLinkedOnlyWriteRights_AndKeepsEveryOtherProperty()
    {
        var original = Linked(Collaborate);

        var copy = original.WithoutLinkedContactOnlyWriteRights();

        copy.Should().NotBeSameAs(original);
        copy.MatterAccess[Matter].Should().Be(AccessRights.Read, "only Read survives of the rights only the linked contact gives");
        copy.MatterAccess[OtherMatter].Should().Be(Collaborate, "a record the linked term does not alone open is untouched");
        copy.ProjectAccess.Should().ContainSingle().Which.Rights.Should().Be(Collaborate);
        copy.WorkAssignmentAccess.Should().BeEquivalentTo(original.WorkAssignmentAccess);
        copy.LinkedContactOnlyRights[(ExternalGrantRootType.Matter, Matter)].Should().Be(AccessRights.Read);
        copy.HoldsLinkedContactOnlyWriteRights.Should().BeFalse();

        // Every other settable property (the stored state; computed views follow from it) is carried over unchanged.
        foreach (var property in typeof(CallerPrincipal).GetProperties()
                     .Where(p => p.SetMethod is { IsPublic: true })
                     .Where(p => p.Name is not (nameof(CallerPrincipal.MatterAccess)
                         or nameof(CallerPrincipal.LinkedContactOnlyRights)
                         or nameof(CallerPrincipal.ProjectAccess))))
        {
            property.GetValue(copy).Should().BeEquivalentTo(property.GetValue(original), property.Name);
        }
    }

    [Fact]
    public void ReadOnlyLinkedRights_AreNothingToRemove_TheSameInstanceComesBack()
    {
        var original = Linked(AccessRights.Read);

        original.HoldsLinkedContactOnlyWriteRights.Should().BeFalse();
        original.WithoutLinkedContactOnlyWriteRights().Should().BeSameAs(original);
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

        bound.MatterAccess[Matter].Should().Be(AccessRights.Read);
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

        bound.MatterAccess[Matter].Should().Be(AccessRights.Read, because);
    }
}
