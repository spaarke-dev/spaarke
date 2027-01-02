using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-data-onboarding-r1 task 041: the Don't Monitor flag (<c>sprk_dontmonitor</c>) is a writer-only column
/// (<see cref="RecordTableRule.WriterOnlyColumns"/>) of its ten tables, so the writers that write AS the person refuse an update naming it, set,
/// cleared or null, before any read or write: the chat update tool (<c>RecordUpdateService.CheckColumns</c> and <c>ApplyAsync</c>), the
/// child-records update core and the re-file core (<c>OwnedChildWrite.RefileAsync</c>). A budget revision is refused whole by the table check,
/// which is asked first; it is refused and nothing is written there too. Must not fire: an ordinary column, and the name on another table.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private const string MonitoringFlag = "sprk_dontmonitor";

    /// <summary>The ten tables, written out, each with the flag set, cleared and null, plain and in another case.</summary>
    public static TheoryData<string, string, string> MonitoringFlagWrites()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var table in new[]
                 {
                     "sprk_matter", "sprk_project", "sprk_communication", "sprk_event", "sprk_todo", "sprk_workassignment", "sprk_invoice",
                     "sprk_servicerequest", "sprk_budget", "sprk_budgetrevision",
                 })
        {
            data.Add(table, MonitoringFlag, "true");
            data.Add(table, MonitoringFlag, "false");
            data.Add(table, "SPRK_DontMonitor", "null");
        }

        return data;
    }

    /// <summary>The code each path answers with: the column check's, except on a table only its writer changes at all.</summary>
    private static string MonitoringFlagCode(string table) => table == "sprk_budgetrevision"
        ? RecordTableRules.ChangedOnlyByItsWriterReasonCode
        : RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode;

    private List<string> RecordedReads()
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };
        return reads;
    }

    private void NothingWasReadOrWritten(List<string> reads)
    {
        _user.Patches.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
        reads.Should().BeEmpty("the refusal is decided on the item's shape alone, before any read");
    }

    [Theory(DisplayName = "041 must fire: the chat update tool refuses an item naming the Don't Monitor flag, at validation and on execute, with nothing read or written")]
    [MemberData(nameof(MonitoringFlagWrites))]
    public async Task ChatUpdate_TheMonitoringFlag_IsRefused_AtValidationAndOnExecute(string table, string key, string value)
    {
        var reads = RecordedReads();
        var flag = JsonDocument.Parse(value).RootElement;

        var validation = ChatValidateOf(table, PairRow, ("sprk_description", Text("x")), (key, flag));
        var result = await ChatUpdateOf(table, PairRow, ("sprk_description", Text("x")), (key, flag));

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Contain(MonitoringFlagCode(table));
        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(MonitoringFlagCode(table));
        result.ErrorMessage.Should().Be(validation.Errors.Single(), "the same words in both legs");
        NothingWasReadOrWritten(reads);
    }

    [Theory(DisplayName = "041 must fire: the child-records update core refuses a body naming the Don't Monitor flag, before any read or write")]
    [MemberData(nameof(MonitoringFlagWrites))]
    public async Task ChildRecordUpdateCore_TheMonitoringFlag_IsRefused_BeforeAnyReadOrWrite(string table, string key, string value)
    {
        var reads = RecordedReads();

        var result = await UpdateChildAsync(table, $$"""{"sprk_description":"x","{{key}}":{{value}}}""");

        var problem = result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        if (table != "sprk_budgetrevision")
        {
            problem.ProblemDetails.Extensions["reasonCode"].Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
            problem.ProblemDetails.Detail.Should().Contain(MonitoringFlag).And.Contain("changed only by Spaarke itself");
        }

        NothingWasReadOrWritten(reads);
    }

    [Theory(DisplayName = "041 must fire: the re-file core refuses an item naming the Don't Monitor flag, before any read or write")]
    [MemberData(nameof(MonitoringFlagWrites))]
    public async Task RefileCore_TheMonitoringFlag_IsRefused_AndNothingIsReadOrWritten(string table, string key, string value)
    {
        var reads = RecordedReads();

        var outcome = await OwnedChildWrite.RefileAsync(
            _user, _world.Resolver(), table, PairRow, table + "s", table + "id",
            new DataverseWriteItemMapper.MappedItem($$"""{"sprk_description":"x","{{key}}":{{value}}}""", ["sprk_description", key]),
            callerObjectId: null, CancellationToken.None);

        outcome.Invalid.Should().NotBeNull();
        if (table != "sprk_budgetrevision")
            outcome.Invalid.Should().Contain(MonitoringFlag).And.Contain(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        (outcome.Written, outcome.NotARefile).Should().Be((false, false));
        NothingWasReadOrWritten(reads);
    }

    [Fact(DisplayName = "041 must not fire: an ordinary column of a To Do is still written, and the flag's name on a table without it passes the column check")]
    public async Task AnOrdinaryColumn_AndTheFlagsNameElsewhere_AreNotRefusedByTheColumnCheck()
    {
        var result = await UpdateChildAsync("sprk_todo", """{"sprk_name":"Renamed"}""");
        var memo = await RefileOf("sprk_memo", "sprk_name", MonitoringFlag);

        result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.NoContent>();
        PatchedKeys().Should().BeEquivalentTo("sprk_name");
        memo.Invalid.Should().BeNull();
        ChatValidateOf("sprk_memo", PairRow, (MonitoringFlag, Text("x"))).IsValid.Should().BeTrue("a memo has no flag");
    }

    private Task<IResult> UpdateChildAsync(string table, string body) =>
        Sprk.Bff.Api.Api.ChildRecordEndpoints.UpdateAsync(
            table, PairRow, JsonDocument.Parse(body).RootElement,
            _user, _world.Resolver(),
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper, Children(),
            new DefaultHttpContext(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Program>.Instance, CancellationToken.None);
}
