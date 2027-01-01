using System.ServiceModel;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary><see cref="DataverseSchemaFaults.IsMissingTableFault"/>: which faults say that one named table is not in the environment.</summary>
public class DataverseSchemaFaultsTests
{
    private const string Table = "sprk_memo";
    private const int ObjectDoesNotExist = -2147220969;

    private static string MetadataRead(string table) =>
        $"Could not find an entity with name {table} and id 00000000-0000-0000-0000-000000000000 (36934440).";

    private static FaultException<OrganizationServiceFault> Fault(int code, string message) =>
        new(new OrganizationServiceFault { ErrorCode = code, Message = message }, new FaultReason(message));

    [Fact]
    public void TheMetadataReadOfAMissingTable_IsThatTablesFault_WrappedOrNot()
    {
        var fault = Fault(ObjectDoesNotExist, MetadataRead(Table));

        DataverseSchemaFaults.IsMissingTableFault(fault, Table).Should().BeTrue();
        DataverseSchemaFaults.IsMissingTableFault(new InvalidOperationException("Entity not found in Dataverse metadata.", fault), Table)
            .Should().BeTrue();
    }

    [Theory]
    [InlineData("The entity with a name = 'sprk_memo' with namemapping = 'Logical' was not found in the MetadataCache.")]
    [InlineData("Resource not found for the segment 'sprk_memo'.")]
    public void TheQuotedForms_AreThatTablesFault(string message) =>
        DataverseSchemaFaults.IsMissingTableFault(new InvalidOperationException(message), Table).Should().BeTrue();

    [Fact]
    public void AMissingRecord_WithTheSameCode_IsNot() =>
        DataverseSchemaFaults.IsMissingTableFault(
            Fault(ObjectDoesNotExist, "Entity 'sprk_memo' With Id = 00000000-0000-0000-0000-000000000001 Does Not Exist"), Table)
            .Should().BeFalse();

    [Theory]
    [InlineData("sprk_todo")]
    [InlineData("sprk_memoextra")]
    [InlineData("sprk_mem")]
    public void TheMetadataReadOfAnotherTable_IsNot(string other) =>
        DataverseSchemaFaults.IsMissingTableFault(Fault(ObjectDoesNotExist, MetadataRead(other)), Table).Should().BeFalse();

    [Fact]
    public void TheSameMessage_WithAnotherCode_OrNoTypedFault_IsNot()
    {
        DataverseSchemaFaults.IsMissingTableFault(Fault(-2147204784, MetadataRead(Table)), Table).Should().BeFalse();
        DataverseSchemaFaults.IsMissingTableFault(new InvalidOperationException(MetadataRead(Table)), Table).Should().BeFalse();
    }
}
