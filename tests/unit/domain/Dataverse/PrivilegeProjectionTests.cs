using FluentAssertions;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>What the client makes of Dataverse's answers about privileges. A missing answer is a fault, never "none".</summary>
public class PrivilegeProjectionTests
{
    private static readonly Guid Id = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Unit = new("00000000-0000-0000-0000-0000000000b1");

    [Fact]
    public void ATablesPrivileges_AreNamedByTheirRight()
    {
        var stated = (SecurityPrivilegeMetadata)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SecurityPrivilegeMetadata));
        foreach (var (name, value) in new (string, object)[] { ("PrivilegeId", Id), ("Name", "prvAssignsprk_Matter"), ("PrivilegeType", PrivilegeType.Assign) })
        {
            typeof(SecurityPrivilegeMetadata).GetProperty(name)!.SetValue(stated, value);
        }

        DataverseServiceClientImpl.TablePrivilegesOf([stated])
            .Should().Equal(new TablePrivilege(Id, "prvAssignsprk_Matter", "Assign"));
        FluentActions.Invoking(() => DataverseServiceClientImpl.TablePrivilegesOf(null)).Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(PrivilegeDepth.Basic, false, false)]
    [InlineData(PrivilegeDepth.Global, false, false)]
    [InlineData(PrivilegeDepth.Global, true, true)]
    [InlineData(PrivilegeDepth.RecordFilter, false, true)]
    public void AHeldPrivilege_ThatARecordFilterNarrows_IsMarked(PrivilegeDepth depth, bool hasFilter, bool isFiltered)
    {
        var held = new RolePrivilege { PrivilegeId = Id, Depth = depth, RecordFilterId = hasFilter ? Guid.NewGuid() : Guid.Empty, BusinessUnitId = Unit };

        DataverseServiceClientImpl.HeldPrivilegesOf([held]).Should().Equal(new HeldPrivilege(Id, depth, isFiltered, Unit));
    }

    [Fact]
    public void NoAnswerAboutHeldPrivileges_IsAFault_AndAnEmptyOneIsNone()
    {
        FluentActions.Invoking(() => DataverseServiceClientImpl.HeldPrivilegesOf(null)).Should().Throw<InvalidOperationException>();
        DataverseServiceClientImpl.HeldPrivilegesOf([]).Should().BeEmpty();
    }
}
