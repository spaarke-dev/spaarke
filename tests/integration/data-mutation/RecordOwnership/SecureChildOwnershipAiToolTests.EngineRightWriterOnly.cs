using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3, uac-r2 condition 3: <c>sprk_event.sprk_engineright</c> (the right an engine row is about, set
/// once by the engine creator) is a writer-only column (<see cref="RecordTableRule.WriterOnlyColumns"/>, registered from
/// <c>EngineEventColumns.WriterOnly</c>), the mechanism the AP export claim and the communication access record use. A person's create or
/// update naming it, plain or as its bind, is refused with the writer-only column code, a clean 403 on the routes, before anything is read
/// or written. Must not fire: the same writers onto another column, and the name on another table.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly string EngineRightCode = RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode;
    private static readonly Guid SomeEngineRight = Guid.Parse("e411c000-0000-4000-8000-0000000e0e11");

    /// <summary>The engine right as a person-token writer receives it: the plain column, and its bind. Task 405h: and the seal, the engine's too.</summary>
    public static TheoryData<string> EngineRightKeys => new() { "sprk_engineright", "sprk_EngineRight@odata.bind", "sprk_engineseal", "sprk_EngineSeal" };

    private static string ColumnOf(string key) => key.Split('@')[0].ToLowerInvariant();

    [Theory(DisplayName = "411c condition 3 must-fire: PATCH through the child-records update core naming an event's engine right is 403 with the writer-only code, nothing read or written")]
    [MemberData(nameof(EngineRightKeys))]
    public async Task ChildRecordUpdateCore_TheEngineRight_Is403_BeforeAnyReadOrWrite(string key)
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var result = await Sprk.Bff.Api.Api.ChildRecordEndpoints.UpdateAsync(
            "sprk_event", PairRow,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["sprk_description"] = "x",
                [key] = $"/sprk_iprights({SomeEngineRight:D})",
            }),
            _user, _world.Resolver(),
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper, Children(),
            new DefaultHttpContext(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Program>.Instance, CancellationToken.None);

        var problem = result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(EngineRightCode);
        problem.ProblemDetails.Detail.Should().Contain(ColumnOf(key)).And.Contain("changed only by Spaarke itself");
        _user.Patches.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
        reads.Should().BeEmpty("the refusal is decided on the body's shape alone, before any read");
    }

    [Theory(DisplayName = "411c condition 3 must-fire: the chat update tool refuses an event item naming the engine right, at validation and on execute, nothing read or written")]
    [MemberData(nameof(EngineRightKeys))]
    public async Task ChatUpdate_TheEngineRight_IsRefused_AtValidationAndOnExecute(string key)
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };
        var right = Text($"/sprk_iprights({SomeEngineRight:D})");

        var validation = ChatValidateOf("sprk_event", PairRow, ("sprk_description", Text("x")), (key, right));
        var result = await ChatUpdateOf("sprk_event", PairRow, ("sprk_description", Text("x")), (key, right));

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Contain(ColumnOf(key)).And.Contain(EngineRightCode);
        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(EngineRightCode);
        _user.Patches.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
        reads.Should().BeEmpty("the refusal is decided on the item's shape alone, before any read");
    }

    [Theory(DisplayName = "411c condition 3 must-fire: POST /api/v1/child-records/sprk_event naming the engine right, or the seal (task 405h), is 403 with the writer-only code, nothing created")]
    [InlineData("sprk_EngineRight@odata.bind")]
    [InlineData("sprk_engineseal")]
    public async Task ChildCreate_AnEventNamingTheEngineRight_Is403_AndNothingIsCreated(string key)
    {
        var result = await CreateChild("sprk_event", new Dictionary<string, object?>
        {
            ["sprk_eventname"] = "Respond",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
            [key] = $"/sprk_iprights({SomeEngineRight:D})",
        });

        // The create route answers every blocked column with its one 403 code (ChildRecordEndpoints: BlockedColumn -> DeniedCode), naming the column.
        Status(result).Should().Be(StatusCodes.Status403Forbidden, Detail(result));
        ReasonCode(result).Should().Be(Sprk.Bff.Api.Api.ChildRecordEndpoints.DeniedCode);
        Detail(result).Should().Contain(ColumnOf(key));
        _appCreates.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c condition 3 must-not-fire: an event item naming another column, and the engine right's name on another table, pass the column check")]
    public void ChatValidate_AnotherColumn_OrAnotherTable_StillValidates()
    {
        ChatValidateOf("sprk_event", PairRow, ("sprk_description", Text("x"))).IsValid.Should().BeTrue();
        ChatValidateOf("sprk_todo", PairRow, ("sprk_engineright", Text("x"))).IsValid.Should().BeTrue("only the event carries the engine right");
    }
}
