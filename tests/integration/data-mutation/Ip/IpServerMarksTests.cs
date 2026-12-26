using System.Text.Json;
using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 035, uac-r2 review F1: the ONE mechanism that lets the server add its own marks (a party row's inherited flag
/// cleared) to a caller's update without the re-file core's column refusals meeting them. The core refuses on the caller's item alone; the
/// marks join the write after, and ONLY the exact marks <see cref="IpFieldOwnership.IsServerMark"/> lists can join it — a caller's own value
/// is refused as before, whether or not the server also has a mark for it. A right's record of its family's values is never one of them: it
/// is the application's own write (<see cref="IpFamilyValueWriter"/>).
/// </summary>
public class IpServerMarksTests
{
    private static readonly Guid Row = Guid.Parse("a0350000-0000-4000-8000-0000000000c1");

    private static DataverseWriteItemMapper.MappedItem Item(string json, params string[] columns) => new(json, columns);

    private static JsonElement Body(DataverseWriteItemMapper.MappedItem item) => JsonDocument.Parse(item.JsonBody).RootElement;

    private static IReadOnlyDictionary<string, object?> FlagCleared() =>
        new Dictionary<string, object?> { ["sprk_inheritedfromfamily"] = false };

    // ── The closed list ────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    // A right's record is never in a person's write.
    [InlineData("sprk_ipright", "sprk_familyvalues", "sprk_name", false)]
    [InlineData("SPRK_IPRIGHT", " SPRK_FamilyValues ", "sprk_a,sprk_b", false)]
    [InlineData("sprk_ipinventorlink", "sprk_inheritedfromfamily", false, true)]
    [InlineData("sprk_ipownership", "sprk_inheritedfromfamily", false, true)]
    // The flag is only ever cleared by an edit: a row never becomes inherited again here.
    [InlineData("sprk_ipinventorlink", "sprk_inheritedfromfamily", true, false)]
    [InlineData("sprk_ipownership", "sprk_inheritedfromfamily", true, false)]
    [InlineData("sprk_ipinventorlink", "sprk_inheritedfromfamily", null, false)]
    [InlineData("sprk_ipownership", "sprk_inheritedfromfamily", "false", false)]
    // The flag belongs to a party row, and the record is no table's mark.
    [InlineData("sprk_ipinventorlink", "sprk_familyvalues", "sprk_name", false)]
    [InlineData("sprk_ipownership", "sprk_familyvalues", "sprk_name", false)]
    [InlineData("sprk_ipright", "sprk_inheritedfromfamily", false, false)]
    [InlineData("sprk_ipright", "sprk_familyvalues", "", false)]
    [InlineData("sprk_ipright", "sprk_familyvalues", null, false)]
    // No other column, on any table, is ever a mark.
    [InlineData("sprk_ipright", "sprk_name", "x", false)]
    [InlineData("sprk_ipright", "sprk_familyid", "x", false)]
    [InlineData("sprk_ipright", "sprk_referencenumber", "x", false)]
    [InlineData("sprk_ipinventorlink", "sprk_sortorder", 1L, false)]
    [InlineData("sprk_ipinventorlink", "sprk_sharepercent", 5L, false)]
    [InlineData("sprk_iprightlink", "sprk_inheritedfromfamily", false, false)]
    [InlineData("sprk_matter", "sprk_familyvalues", "sprk_name", false)]
    [InlineData(null, "sprk_familyvalues", "sprk_name", false)]
    [InlineData("sprk_ipright", null, "sprk_name", false)]
    public void IsServerMark_IsTheClosedListOfWhatTheServerAdds(string? table, string? column, object? value, bool expected)
    {
        IpFieldOwnership.IsServerMark(table, column, value).Should().Be(expected);
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", new[] { "sprk_asfiledname", "sprk_sortorder" })]
    [InlineData("sprk_ipownership", new[] { "sprk_recordedatofficedate" })]
    public void EveryMarkTheServerComputes_IsOneTheCoreWillAccept(string table, string[] edited)
    {
        var marks = IpFieldOwnership.LocalMarksFor(table, edited);

        marks.Should().NotBeEmpty();
        marks.Should().OnlyContain(m => IpFieldOwnership.IsServerMark(table, m.Key, m.Value));
    }

    // ── Adding them ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_ipinventorlink")]
    [InlineData("sprk_ipownership")]
    public void WithServerMarks_AddsTheInheritedFlagCleared(string table)
    {
        var item = OwnedChildWrite.WithServerMarks(table, Item("""{"sprk_remunerationnotes":"x"}""", "sprk_remunerationnotes"), FlagCleared());

        Body(item).GetProperty("sprk_inheritedfromfamily").GetBoolean().Should().BeFalse();
        item.Columns.Should().BeEquivalentTo("sprk_remunerationnotes", "sprk_inheritedfromfamily");
    }

    [Fact]
    public void WithServerMarks_NothingToAdd_ReturnsTheCallersItemAsItIs()
    {
        var item = Item("""{"sprk_name":"New"}""", "sprk_name");

        OwnedChildWrite.WithServerMarks("sprk_ipright", item, null).Should().BeSameAs(item);
        OwnedChildWrite.WithServerMarks("sprk_ipright", item, new Dictionary<string, object?>()).Should().BeSameAs(item);
    }

    [Theory]
    [InlineData("sprk_ipright", "sprk_familyvalues", "sprk_name")]
    [InlineData("sprk_ipright", "sprk_name", "x")]
    [InlineData("sprk_ipright", "sprk_familyid", "x")]
    [InlineData("sprk_ipinventorlink", "sprk_inheritedfromfamily", true)]
    [InlineData("sprk_ipinventorlink", "sprk_sortorder", 1L)]
    [InlineData("sprk_ipinventorlink", "sprk_familyvalues", "sprk_name")]
    [InlineData("sprk_matter", "sprk_familyvalues", "sprk_name")]
    public void WithServerMarks_AnythingThatIsNotOneOfTheServersMarks_IsRefused_NeverWritten(string table, string column, object value)
    {
        var marks = new Dictionary<string, object?> { [column] = value };

        var add = () => OwnedChildWrite.WithServerMarks(table, Item("""{"sprk_name":"New"}""", "sprk_name"), marks);

        add.Should().Throw<ArgumentException>("the mechanism adds the server's marks and nothing else, on any table");
    }

    // ── The core's refusals run on the caller's columns, with or without marks ────────────────────────────────────────

    [Fact]
    public async Task RefileCore_AnOrdinaryEdit_WithTheServersMarks_IsNotRefused_AndWritesNothingItself()
    {
        var user = new ThrowingCaller();

        var outcome = await Refile(user, "sprk_ipinventorlink", Item("""{"sprk_asfiledname":"New"}""", "sprk_asfiledname"), FlagCleared());

        outcome.Invalid.Should().BeNull("the marks are the server's, not the caller's");
        outcome.NotARefile.Should().BeTrue("a plain edit: the caller's route writes the PATCH, with the marks added the same way");
    }

    [Fact]
    public async Task RefileCore_ACallerWhoNamesTheRecord_IsRefused()
    {
        var user = new ThrowingCaller();

        var outcome = await Refile(user, "sprk_ipright", Item("""{"sprk_familyvalues":"sprk_name"}""", "sprk_familyvalues"), null);

        outcome.Invalid.Should().Contain(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        (outcome.Written, outcome.NotARefile).Should().Be((false, false));
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", false)]
    [InlineData("sprk_ipinventorlink", true)]
    [InlineData("sprk_ipownership", false)]
    [InlineData("sprk_ipownership", true)]
    public async Task RefileCore_ACallerWhoNamesTheInheritedFlag_IsRefused_EvenWhenTheServerHasAMarkForIt(string table, bool serverHasAMark)
    {
        var user = new ThrowingCaller();

        var outcome = await Refile(
            user, table, Item("""{"sprk_inheritedfromfamily":false}""", "sprk_inheritedfromfamily"), serverHasAMark ? FlagCleared() : null);

        outcome.Invalid.Should().Contain("record_update.fixed_after_create");
        (outcome.Written, outcome.NotARefile).Should().Be((false, false));
    }

    [Fact]
    public async Task RefileCore_AMarkThatIsNotOneOfTheServers_IsAProgrammingError_NotAWrite()
    {
        var user = new ThrowingCaller();

        var refile = () => Refile(user, "sprk_ipright", Item("""{"sprk_name":"New"}""", "sprk_name"),
            new Dictionary<string, object?> { ["sprk_familyid"] = "x" });

        await refile.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task RefileCore_WhenTheEditIsAReFile_ACallerWhoNamesTheRecord_IsStillRefusedBeforeAnyRead()
    {
        var user = new ReFileCaller();
        var clear = Item("""{"sprk_familyvalues":"x","sprk_AgentId@odata.bind":null}""", "sprk_familyvalues") with { ClearedColumns = ["sprk_agentid"] };

        var outcome = await OwnedChildWrite.RefileAsync(
            user, ownership: null!, "sprk_ipright", Row, "sprk_iprights", "sprk_iprightid", clear, callerObjectId: null, CancellationToken.None);

        outcome.Invalid.Should().Contain(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        user.Patches.Should().BeEmpty();
        user.Reads.Should().BeEmpty();
    }

    private static Task<OwnedChildWrite.RefileOutcome> Refile(
        IDataverseUserClient user, string table, DataverseWriteItemMapper.MappedItem item, IReadOnlyDictionary<string, object?>? marks) =>
        OwnedChildWrite.RefileAsync(
            user, ownership: null!, table, Row, table + "s", table + "id", item, callerObjectId: null, CancellationToken.None,
            serverMarks: marks);

    /// <summary>A caller's Dataverse that answers nothing: the checks under test decide before any read or write.</summary>
    private sealed class ThrowingCaller : IDataverseUserClient
    {
        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new InvalidOperationException($"unexpected read: {relativePath}");

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>A caller's Dataverse for a re-file: who am I, the row, and a recorded PATCH.</summary>
    private sealed class ReFileCaller : IDataverseUserClient
    {
        public List<string> Reads { get; } = new();
        public List<(string Path, string Body)> Patches { get; } = new();

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Reads.Add(relativePath);
            var body = relativePath.StartsWith("WhoAmI", StringComparison.Ordinal)
                ? new Dictionary<string, object?> { ["UserId"] = Guid.Parse("a0350000-0000-4000-8000-0000000000ee") }
                : new Dictionary<string, object?> { ["sprk_iprightid"] = Row };
            return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body)));
        }

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken)
        {
            Patches.Add((relativePath, jsonBody));
            return Task.FromResult(DataverseUserResponse.Ok(204, null));
        }

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
