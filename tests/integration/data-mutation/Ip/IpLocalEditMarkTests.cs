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
/// spaarke-ip-module-r1 task 035 (FR-13, FR-20): the edit hook of the child-records update (<see cref="ChildRecordEndpoints.IpEditMarksAsync"/>).
/// An edit of a right yields its list of local fields with the edited columns added; an edit of an inventor link or ownership row
/// yields the inherited flag cleared; any other table yields nothing; a list that cannot be read, or would not fit, fails closed.
/// The marks are returned APART from the caller's item (uac-r2 review F1: the re-file core refuses these columns on the item it is
/// given); the end-to-end proof that an ordinary edit is answered 204 with the marks in its one PATCH is
/// <c>SecureChildOwnershipAiToolTests.IpEditMarks</c>, and the core's handling of them is <see cref="IpServerMarksTests"/>.
/// </summary>
public class IpLocalEditMarkTests
{
    private static readonly Guid RightId = Guid.Parse("a0350000-0000-4000-8000-0000000000aa");

    private static DataverseWriteItemMapper.MappedItem Item(string json, params string[] columns) => new(json, columns);

    private static Task<(IReadOnlyDictionary<string, object?>? Marks, IResult? Failure)> Mark(
        FakeCaller user, string table, string set, DataverseWriteItemMapper.MappedItem item) =>
        ChildRecordEndpoints.IpEditMarksAsync(user, table, set, RightId, item, CancellationToken.None);

    [Fact]
    public async Task ARightsEdit_YieldsTheEditedColumnOnTheList_ReadingTheListAsTheCaller()
    {
        var user = new FakeCaller { List = null };
        var edit = Item("""{"sprk_title":"New"}""", "sprk_title");

        var (marks, failure) = await Mark(user, "sprk_ipright", "sprk_iprights", edit);

        failure.Should().BeNull();
        marks.Should().BeEquivalentTo(new Dictionary<string, object?> { ["sprk_localfields"] = "sprk_title" });
        edit.JsonBody.Should().Be("""{"sprk_title":"New"}""", "the caller's item is only read: the marks are the server's, kept apart from it");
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

        var (marks, _) = await Mark(user, "sprk_ipright", "sprk_iprights", withLookup);

        marks!["sprk_localfields"].Should().Be("sprk_a,sprk_applicantid,sprk_title");
    }

    [Fact]
    public async Task ARightsEdit_OfAFieldAlreadyLocal_YieldsNothing()
    {
        var user = new FakeCaller { List = "sprk_title" };

        var (marks, _) = await Mark(user, "sprk_ipright", "sprk_iprights", Item("""{"sprk_title":"Again"}""", "sprk_title"));

        marks.Should().BeEmpty();
    }

    [Theory]
    [InlineData(404)]
    [InlineData(403)]
    public async Task ARightTheCallerCannotRead_IsTheUniform404_AndNothingIsMarked(int status)
    {
        var user = new FakeCaller { ReadStatus = status };

        var (marks, failure) = await Mark(user, "sprk_ipright", "sprk_iprights", Item("""{"sprk_title":"x"}""", "sprk_title"));

        marks.Should().BeNull();
        failure.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status404NotFound);
    }

    [Fact]
    public async Task AListThatCannotBeRead_FailsClosed_NeverTreatedAsEmpty()
    {
        var user = new FakeCaller { ReadStatus = 503 };

        var (marks, failure) = await Mark(user, "sprk_ipright", "sprk_iprights", Item("""{"sprk_title":"x"}""", "sprk_title"));

        marks.Should().BeNull();
        failure.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().BeGreaterThanOrEqualTo(400);
    }

    [Fact]
    public async Task AListThatWouldNotFit_RefusesTheEdit_InsteadOfTruncatingTheList()
    {
        var user = new FakeCaller { List = string.Join(',', Enumerable.Range(0, 190).Select(i => $"sprk_field_number_{i:D4}")) };

        var (marks, failure) = await Mark(user, "sprk_ipright", "sprk_iprights", Item("""{"sprk_extra_field_name_x":"x"}""", "sprk_extra_field_name_x"));

        marks.Should().BeNull();
        failure.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_ipinventorlinks", "sprk_asfiledname")]
    [InlineData("sprk_ipownership", "sprk_ipownerships", "sprk_recordedatofficedate")]
    public async Task APartyRowsEdit_YieldsTheInheritedFlagCleared_WithoutAnyRead(string table, string set, string column)
    {
        var user = new FakeCaller();

        var (marks, failure) = await Mark(user, table, set, Item($$"""{"{{column}}":"x"}""", column));

        failure.Should().BeNull();
        marks.Should().BeEquivalentTo(new Dictionary<string, object?> { ["sprk_inheritedfromfamily"] = false });
        user.Reads.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_iprightlink", "sprk_iprightlinks")]
    [InlineData("sprk_ipfamily", "sprk_ipfamilies")]
    [InlineData("sprk_matter", "sprk_matters")]
    public async Task AnotherTable_YieldsNothing_AndNothingIsRead(string table, string set)
    {
        var user = new FakeCaller();

        IpFieldOwnership.TracksEdits(table).Should().BeFalse("the update path never calls the hook for it");
        var (marks, _) = await Mark(user, table, set, Item("""{"sprk_title":"x"}""", "sprk_title"));

        marks.Should().BeEmpty();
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
