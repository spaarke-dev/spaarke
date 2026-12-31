using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ip-module-r1: a right's priority claim is a key detail, fixed after create, so the chat update tool, the child-record update core and
/// the re-file core refuse an item of a right that names it, set or cleared, with nothing read or written. The registry pin, the Update Record node
/// and the field-mapping push are in <c>IpPriorityClaimColumnTests</c>.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid PriorityClaimRight = Guid.Parse("0b400000-0000-4000-8000-00000000b403");

    [Theory]
    [InlineData("sprk_priorityclaim", 100000000)]
    [InlineData("sprk_priorityclaim", null)]
    [InlineData("SPRK_PriorityClaim", 100000001)]
    public async Task ChatUpdate_ARightsPriorityClaim_SetOrCleared_IsRefused_AndNothingIsWrittenOrRead(string column, int? option)
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var result = await ChatUpdateOf("sprk_ipright", PriorityClaimRight,
            ("sprk_name", Text("Renamed")), (column, JsonSerializer.SerializeToElement(option)));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(FixedAfterCreateCode, result.ErrorMessage);
        _user.Patches.Should().BeEmpty("nothing of the item is written, not even its other columns");
        reads.Should().BeEmpty("the refusal is decided on the item's shape, before any read");
    }

    [Fact]
    public async Task ChildRecordUpdateCore_ARightsPriorityClaim_IsRefused_AndNothingIsReadOrWritten()
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var result = await Sprk.Bff.Api.Api.ChildRecordEndpoints.UpdateAsync(
            "sprk_ipright", PriorityClaimRight,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["sprk_priorityclaim"] = 100000000 }),
            _user, _world.Resolver(),
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper, Children(),
            new Microsoft.AspNetCore.Http.DefaultHttpContext(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Program>.Instance, CancellationToken.None);

        var problem = result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden);
        problem.ProblemDetails.Detail.Should().Contain("sprk_priorityclaim of a sprk_ipright is set when the record is created");
        _user.Patches.Should().BeEmpty();
        reads.Should().BeEmpty();
    }

    [Fact]
    public async Task RefileCore_ARightsPriorityClaim_IsRefused_AndNothingIsReadOrWritten()
    {
        var outcome = await Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.RefileAsync(
            _user, _world.Resolver(), "sprk_ipright", PriorityClaimRight, "sprk_iprights", "sprk_iprightid",
            new Sprk.Bff.Api.Services.Dataverse.DataverseWriteItemMapper.MappedItem(
                JsonSerializer.Serialize(new { sprk_priorityclaim = 100000000 }), ["sprk_priorityclaim"]),
            callerObjectId: null, CancellationToken.None);

        outcome.Invalid.Should().Contain($"({FixedAfterCreateCode})")
            .And.Contain("sprk_priorityclaim of a sprk_ipright is set when the record is created");
        (outcome.Written, outcome.NotARefile).Should().Be((false, false));
        _user.Patches.Should().BeEmpty();
    }
}
