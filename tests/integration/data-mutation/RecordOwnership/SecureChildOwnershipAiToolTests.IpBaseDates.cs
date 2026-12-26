using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ip-module-r1 B4 (owner rule 2026-12-17; uac-r2 option (b)): a right's base dates (<c>sprk_filingdate</c>,
/// <c>sprk_nationalphaseentrydate</c>) are fixed after create, so the chat update tool, the child-record update core and the re-file core refuse
/// an item of a right that names either, set or cleared, on its shape alone, with nothing read or written. Another date of a right is not this
/// rule's. The registry pin, the Update Record node and the field-mapping push are in <c>IpBaseDateGenericPathTests</c>.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid BaseDateRight = Guid.Parse("0b400000-0000-4000-8000-00000000b402");

    public static TheoryData<string, string?> BaseDateItems() => new()
    {
        { "sprk_filingdate", "2026-01-02" },
        { "sprk_filingdate", null },
        { "sprk_nationalphaseentrydate", "2026-01-02" },
        { "sprk_nationalphaseentrydate", null },
        { "SPRK_FilingDate", "2026-01-02" },
    };

    private static JsonElement DateValue(string? value) => JsonSerializer.SerializeToElement(value);

    [Theory]
    [MemberData(nameof(BaseDateItems))]
    public async Task ChatUpdate_ARightsBaseDate_SetOrCleared_IsRefused_AndNothingIsWrittenOrRead(string column, string? value)
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var result = await ChatUpdateOf("sprk_ipright", BaseDateRight, ("sprk_name", Text("Renamed")), (column, DateValue(value)));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(FixedAfterCreateCode, result.ErrorMessage);
        result.ErrorMessage.Should().Contain("NOT written");
        _user.Patches.Should().BeEmpty("nothing of the item is written, not even its other columns");
        reads.Should().BeEmpty("the refusal is decided on the item's shape, before any read");
    }

    [Fact]
    public async Task ChatUpdate_ARightsPublicationDate_IsNotTheBaseDateRefusal()
    {
        var result = await ChatUpdateOf("sprk_ipright", BaseDateRight, ("sprk_publicationdate", DateValue("2026-01-02")));

        result.ErrorCode.Should().NotBe(FixedAfterCreateCode, result.ErrorMessage);
    }

    [Theory]
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    public async Task ChildRecordUpdateCore_ARightsBaseDate_IsRefused_AndNothingIsReadOrWritten(string column)
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var result = await Sprk.Bff.Api.Api.ChildRecordEndpoints.UpdateAsync(
            "sprk_ipright", BaseDateRight,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?> { [column] = null }),
            _user, _world.Resolver(),
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper, Children(),
            new Microsoft.AspNetCore.Http.DefaultHttpContext(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Program>.Instance, CancellationToken.None);

        var problem = result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden);
        problem.ProblemDetails.Detail.Should().Contain($"{column} of a sprk_ipright is set when the record is created");
        _user.Patches.Should().BeEmpty();
        reads.Should().BeEmpty("the refusal is decided on the body's shape, before any read");
    }

    [Fact]
    public async Task RefileCore_ARightsBaseDate_IsRefused_AndNothingIsReadOrWritten()
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var outcome = await Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.RefileAsync(
            _user, _world.Resolver(), "sprk_ipright", BaseDateRight, "sprk_iprights", "sprk_iprightid",
            new Sprk.Bff.Api.Services.Dataverse.DataverseWriteItemMapper.MappedItem(
                JsonSerializer.Serialize(new { sprk_filingdate = "2026-01-02" }), ["sprk_filingdate"]),
            callerObjectId: null, CancellationToken.None);

        outcome.Invalid.Should().Contain($"({FixedAfterCreateCode})")
            .And.Contain("sprk_filingdate of a sprk_ipright is set when the record is created");
        (outcome.Written, outcome.NotARefile).Should().Be((false, false));
        _user.Patches.Should().BeEmpty();
        reads.Should().BeEmpty("the refusal is decided on the item's shape, before any read");
    }
}
