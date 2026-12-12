using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-rules-engine-r1 task 418, uac-r2 pass 1 item 2: the columns of <c>sprk_policy</c> and <c>sprk_policyversion</c> that decide which
/// rule is in force are writer-only (<see cref="RecordTableRule.WriterOnlyColumns"/>). The writers that write AS the person ask the column
/// check (<see cref="RecordTableRules.RefuseWriterOnlyColumns"/>): the chat update tool (<c>ValidateChat</c> and <c>ExecuteChatAsync</c>) and
/// the child-records update core refuse a payload naming one, with the writer-only column code, before any read or write. Must not fire: an
/// ordinary column of the same table (<c>sprk_name</c>), and the same names on another table. The app-only writers are pinned in
/// <c>PolicyRuleColumnsWriterOnlyTests</c>.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly string PolicyColumnCode = RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode;

    /// <summary>Each writer-only column of the two tables, with a value of its own shape.</summary>
    public static TheoryData<string, string> PolicyRuleColumns => new()
    {
        { "sprk_policy", "sprk_currentversion" },
        { "sprk_policy", "sprk_policycode" },
        { "sprk_policy", "sprk_domain" },
        { "sprk_policyversion", "sprk_rulebody" },
        { "sprk_policyversion", "sprk_inforcefrom" },
        { "sprk_policyversion", "sprk_inforceto" },
        { "sprk_policyversion", "sprk_versionnumber" },
        { "sprk_policyversion", "sprk_ruletype" },
        { "sprk_policyversion", "sprk_policy" },
        // uac-r2 ruling A.2: state and status (deactivation) and the rest of what decides which rule is in force.
        { "sprk_policy", "statecode" },
        { "sprk_policy", "statuscode" },
        { "sprk_policy", "sprk_enabled" },
        { "sprk_policyversion", "statecode" },
        { "sprk_policyversion", "statuscode" },
        { "sprk_policyversion", "sprk_publishstate" },
        // uac-r2 pass 2 F4-1.
        { "sprk_policyversion", "sprk_authoredby" },
    };

    [Theory(DisplayName = "418 uac-r2 item 2 (must fire): the chat update tool refuses a policy item naming a rule column, at validation and on execute, with nothing read or written")]
    [MemberData(nameof(PolicyRuleColumns))]
    public async Task ChatUpdate_APolicyRuleColumn_IsRefused_AtValidationAndOnExecute(string table, string column)
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var validation = ChatValidateOf(table, PairRow, ("sprk_name", Text("x")), (column, Text("x")));
        var result = await ChatUpdateOf(table, PairRow, ("sprk_name", Text("x")), (column, Text("x")));

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Contain(column).And.Contain(PolicyColumnCode);
        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(PolicyColumnCode);
        result.ErrorMessage.Should().Be(validation.Errors.Single(), "the same words in both legs");
        _user.Patches.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
        reads.Should().BeEmpty("the refusal is decided on the item's shape alone, before any read");
    }

    [Fact(DisplayName = "418 uac-r2 item 2 (must not fire): the chat update tool still validates an ordinary policy column, and the rule columns' names on another table")]
    public void ChatUpdate_AnOrdinaryPolicyColumn_StillValidates()
    {
        ChatValidateOf("sprk_policy", PairRow, ("sprk_name", Text("x"))).IsValid.Should().BeTrue();
        ChatValidateOf("sprk_policyversion", PairRow, ("sprk_name", Text("x"))).IsValid.Should().BeTrue();
        ChatValidateOf("sprk_todo", PairRow, ("sprk_rulebody", Text("x"))).IsValid.Should().BeTrue("only the policy version carries the rule body");
    }

    [Theory(DisplayName = "418 uac-r2 item 2 (must fire): the child-records update core refuses a body naming a policy rule column, before any read or write")]
    [MemberData(nameof(PolicyRuleColumns))]
    public async Task ChildRecordUpdateCore_APolicyRuleColumn_IsRefused_BeforeAnyReadOrWrite(string table, string column)
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var result = await Sprk.Bff.Api.Api.ChildRecordEndpoints.UpdateAsync(
            table, PairRow,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["sprk_name"] = "x", [column] = "x" }),
            _user, _world.Resolver(),
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper, Children(),
            new DefaultHttpContext(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Program>.Instance, CancellationToken.None);

        var problem = result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(PolicyColumnCode);
        problem.ProblemDetails.Detail.Should().Contain(column);
        _user.Patches.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
        reads.Should().BeEmpty("the refusal is decided on the body's shape alone, before any read");
    }
}
