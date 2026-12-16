using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// #4311: a communication's access record (<c>sprk_accessinheritance</c>) is field-secured to the BFF's writer profile, and the
/// writers that write AS the person ask the writer-only column check (<see cref="RecordTableRules.RefuseWriterOnlyColumns"/>). So a
/// caller's update naming it is refused by the BFF, before any read or write, with the writer-only column code (before #4311 it
/// reached Dataverse, which refused it there). Its Access Permission stays the person's to set by hand (must not fire).
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly string AccessRecordCode = RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode;

    public static TheoryData<string> AccessRecordKeys => new() { AccessInheritance.Column, "SPRK_AccessInheritance" };

    [Theory(DisplayName = "#4311 must fire: the child-records update core refuses a communication body naming its access record, before any read or write")]
    [MemberData(nameof(AccessRecordKeys))]
    public async Task ChildRecordUpdateCore_ACommunicationsAccessRecord_IsRefused_BeforeAnyReadOrWrite(string key)
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var result = await UpdateCommunicationAsync(new Dictionary<string, object?>
        {
            ["sprk_subject"] = "x",
            [key] = "{\"v\":1,\"parents\":[],\"floorPermission\":100000000}",
        });

        var problem = result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(AccessRecordCode);
        problem.ProblemDetails.Detail.Should().Contain(AccessInheritance.Column).And.Contain("changed only by Spaarke itself");
        _user.Patches.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
        reads.Should().BeEmpty("the refusal is decided on the body's shape alone, before any read");
    }

    [Theory(DisplayName = "#4311 must fire: the re-file core and the chat update tool refuse a communication item naming its access record")]
    [MemberData(nameof(AccessRecordKeys))]
    public async Task RefileCoreAndChatUpdate_ACommunicationsAccessRecord_AreRefused(string key)
    {
        var outcome = await RefileOf("sprk_communication", "sprk_subject", key);
        var validation = ChatValidateOf("sprk_communication", PairRow, ("sprk_subject", Text("x")), (key, Text("{}")));

        outcome.Invalid.Should().Contain(AccessInheritance.Column).And.Contain(AccessRecordCode);
        (outcome.Written, outcome.NotARefile).Should().Be((false, false));
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Contain(AccessRecordCode);
        _user.Patches.Should().BeEmpty();
    }

    [Fact(DisplayName = "#4311 must not fire: a person's update of a communication's Access Permission, and the record's name on a To Do, pass the column check")]
    public async Task ACommunicationsAccessPermission_AndTheRecordNameOnAToDo_AreNotRefusedByTheColumnCheck()
    {
        var communication = await RefileOf("sprk_communication", "sprk_subject", InheritedAccessPermission.Column);
        var todo = await RefileOf("sprk_todo", "sprk_name", AccessInheritance.Column);

        communication.Invalid.Should().BeNull("a person sets a communication's Access Permission by hand");
        todo.Invalid.Should().BeNull("only the record tables' rules name it");
        ChatValidateOf("sprk_communication", PairRow, (InheritedAccessPermission.Column, Text("100000002"))).Errors
            .Should().NotContain(e => e.Contains(AccessRecordCode));
    }

    private Task<IResult> UpdateCommunicationAsync(Dictionary<string, object?> body) =>
        Sprk.Bff.Api.Api.ChildRecordEndpoints.UpdateAsync(
            "sprk_communication", PairRow, JsonSerializer.SerializeToElement(body),
            _user, _world.Resolver(),
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper, Children(),
            new DefaultHttpContext(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Program>.Instance, CancellationToken.None);
}
