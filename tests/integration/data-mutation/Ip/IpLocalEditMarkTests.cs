using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 035 (FR-13, FR-20): the edit hook of the child-records update (<see cref="ChildRecordEndpoints.MarkIpEditLocalAsync"/>).
/// An edit of a right adds the edited columns to its list of local fields in the same write; an edit of an inventor link or ownership
/// row clears its inherited flag; any other table is left alone; a list that cannot be read, or would not fit, fails closed.
/// </summary>
public class IpLocalEditMarkTests
{
    private static readonly Guid RightId = Guid.Parse("a0350000-0000-4000-8000-0000000000aa");

    private static DataverseWriteItemMapper.MappedItem Item(string json, params string[] columns) => new(json, columns);

    private static JsonElement Body(DataverseWriteItemMapper.MappedItem item) => JsonDocument.Parse(item.JsonBody).RootElement;

    private static Task<(DataverseWriteItemMapper.MappedItem? Item, IResult? Failure)> Mark(
        FakeCaller user, string table, string set, DataverseWriteItemMapper.MappedItem item) =>
        ChildRecordEndpoints.MarkIpEditLocalAsync(user, table, set, RightId, item, CancellationToken.None);

    [Fact]
    public async Task ARightsEdit_AddsTheEditedColumnToTheList_InTheSameWrite_ReadingTheListAsTheCaller()
    {
        var user = new FakeCaller { List = null };

        var (item, failure) = await Mark(user, "sprk_ipright", "sprk_iprights", Item("""{"sprk_title":"New"}""", "sprk_title"));

        failure.Should().BeNull();
        var body = Body(item!);
        body.GetProperty("sprk_title").GetString().Should().Be("New", "the edit itself is kept");
        body.GetProperty("sprk_localfields").GetString().Should().Be("sprk_title");
        user.Reads.Should().ContainSingle().Which.Should().Be($"sprk_iprights({RightId:D})?$select=sprk_localfields");
    }

    [Fact]
    public async Task ARightsEdit_KeepsTheNamesAlreadyOnTheList_AndCountsALookupAsEdited()
    {
        var user = new FakeCaller { List = "sprk_a" };
        var withLookup = Item("""{"sprk_title":"New"}""", "sprk_title") with
        {
            Lookups = [new DataverseWriteItemMapper.MappedLookup("sprk_applicantid", "account", "accounts", Guid.NewGuid())],
        };

        var (item, _) = await Mark(user, "sprk_ipright", "sprk_iprights", withLookup);

        Body(item!).GetProperty("sprk_localfields").GetString().Should().Be("sprk_a,sprk_applicantid,sprk_title");
    }

    [Fact]
    public async Task ARightsEdit_OfAFieldAlreadyLocal_AddsNothing()
    {
        var user = new FakeCaller { List = "sprk_title" };

        var (item, _) = await Mark(user, "sprk_ipright", "sprk_iprights", Item("""{"sprk_title":"Again"}""", "sprk_title"));

        Body(item!).TryGetProperty("sprk_localfields", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(404)]
    [InlineData(403)]
    public async Task ARightTheCallerCannotRead_IsTheUniform404_AndNothingIsMarked(int status)
    {
        var user = new FakeCaller { ReadStatus = status };

        var (item, failure) = await Mark(user, "sprk_ipright", "sprk_iprights", Item("""{"sprk_title":"x"}""", "sprk_title"));

        item.Should().BeNull();
        failure.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status404NotFound);
    }

    [Fact]
    public async Task AListThatCannotBeRead_FailsClosed_NeverTreatedAsEmpty()
    {
        var user = new FakeCaller { ReadStatus = 503 };

        var (item, failure) = await Mark(user, "sprk_ipright", "sprk_iprights", Item("""{"sprk_title":"x"}""", "sprk_title"));

        item.Should().BeNull();
        failure.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().BeGreaterThanOrEqualTo(400);
    }

    [Fact]
    public async Task AListThatWouldNotFit_RefusesTheEdit_InsteadOfTruncatingTheList()
    {
        var user = new FakeCaller { List = string.Join(',', Enumerable.Range(0, 190).Select(i => $"sprk_field_number_{i:D4}")) };

        var (item, failure) = await Mark(user, "sprk_ipright", "sprk_iprights", Item("""{"sprk_extra_field_name_x":"x"}""", "sprk_extra_field_name_x"));

        item.Should().BeNull();
        failure.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_ipinventorlinks", "sprk_asfiledname")]
    [InlineData("sprk_ipownership", "sprk_ipownerships", "sprk_recordedatofficedate")]
    public async Task APartyRowsEdit_ClearsTheInheritedFlag_WithoutAnyRead(string table, string set, string column)
    {
        var user = new FakeCaller();

        var (item, failure) = await Mark(user, table, set, Item($$"""{"{{column}}":"x"}""", column));

        failure.Should().BeNull();
        Body(item!).GetProperty("sprk_inheritedfromfamily").GetBoolean().Should().BeFalse();
        user.Reads.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_iprightlink", "sprk_iprightlinks")]
    [InlineData("sprk_ipfamily", "sprk_ipfamilies")]
    [InlineData("sprk_matter", "sprk_matters")]
    public async Task AnotherTable_IsLeftAsItWas_AndNothingIsRead(string table, string set)
    {
        var user = new FakeCaller();
        var original = Item("""{"sprk_title":"x"}""", "sprk_title");

        IpFieldOwnership.TracksEdits(table).Should().BeFalse("the update path never calls the hook for it");
        var (item, _) = await Mark(user, table, set, original);

        item.Should().BeSameAs(original);
        user.Reads.Should().BeEmpty();
    }

    private sealed class FakeCaller : IDataverseUserClient
    {
        public string? List { get; set; }
        public int ReadStatus { get; set; } = 200;
        public List<string> Reads { get; } = new();

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Reads.Add(relativePath);
            return Task.FromResult(ReadStatus >= 400
                ? DataverseUserResponse.Fail(ReadStatus, DataverseUserClientErrorCodes.BadRequest, "Scripted.")
                : DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["sprk_localfields"] = List })));
        }

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
