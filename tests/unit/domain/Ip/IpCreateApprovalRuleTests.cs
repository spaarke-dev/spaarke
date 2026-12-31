using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>spaarke-ip-module-r1 DEF-40 (uac-r2, 2026-12-22): what <see cref="IpCreateApprovalRule"/> refuses when it cannot decide, and which day it
/// stamps. The approval on the real create path is pinned by the create seam tests.</summary>
public class IpCreateApprovalRuleTests
{
    private static readonly Guid Stage = Guid.Parse("0a400000-0000-4000-8000-000000000001");
    private static readonly Guid Me = Guid.Parse("0a400000-0000-4000-8000-000000000002");

    private readonly Mock<IDataverseUserClient> _caller = new();

    private Task<PreWriteResult> Check(Guid? actingUser, string stageCode = "APPROVED_TO_FILE", string table = "sprk_ipright", CancellationToken ct = default)
    {
        var item = new DataverseWriteItemMapper.MappedItem("""{"sprk_name":"Widget","sprk_iptype":659490000}""",
            ["sprk_name", "sprk_iptype", "sprk_stageid"])
        {
            Lookups = [new DataverseWriteItemMapper.MappedLookup("sprk_stageid", "sprk_ipstage_ref", "sprk_ipstage_refs", Stage)],
        };
        Task<Entity?> Read(string entity, Guid id, string[] columns, CancellationToken _) => Task.FromResult<Entity?>(new Entity(entity, id)
        {
            ["sprk_code"] = stageCode,
            ["sprk_iptype"] = new OptionSetValue(659490000),
            ["sprk_lifecycle"] = new OptionSetValue(659490000),
            ["sprk_st27state"] = new OptionSetValue(659490000),
            ["sprk_st27stage"] = new OptionSetValue(659490000),
        });
        return IpCreateApprovalRule.CheckAsync(new PreWriteRow(_caller.Object, table, item, Read, null, actingUser),
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 23, 30, 0, TimeSpan.Zero)), ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithNoActingUser_AnUnnamedApprover_IsCheckFailed_AndNothingIsAsked(bool empty)
    {
        var refusal = (await Check(empty ? Guid.Empty : null)).Refusal;

        refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        refusal.LogCode.Should().Be(IpCreateApprovalRule.NoActingUserCode);
        _caller.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnAppendToQuestionThatTimesOut_IsCheckFailed()
    {
        _caller.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException("scripted"));

        var refusal = (await Check(Me)).Refusal;

        refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        refusal.LogCode.Should().Be(IpCreateApprovalRule.AppendToFaultedCode);
    }

    [Fact]
    public async Task AnAppendToQuestionTheCallerCancelled_IsRethrown()
    {
        using var request = new CancellationTokenSource();
        _caller.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(() =>
        {
            request.Cancel();
            throw new TaskCanceledException("scripted");
        });

        var act = () => Check(Me, ct: request.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private const string Privilege = "prvAppendTosystemuser";

    /// <summary>The questions about the approving user, the acting person, whose table has no rights on its records: each is answered with what it asks for
    /// but <paramref name="which"/>, which gets <paramref name="status"/> (200 with <paramref name="body"/>).</summary>
    private void ApproverQuestions(string ownership, string? which = null, int status = 200, string? body = null, string depth = "Global") =>
        _caller.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((string path, CancellationToken _) =>
        {
            var (name, answer) = path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal) ? ("the rights", null)
                : path.StartsWith("EntityDefinitions(", StringComparison.Ordinal) ? ("the table",
                    $$"""{"OwnershipType":"{{ownership}}","PrimaryIdAttribute":"systemuserid","Privileges":[{"PrivilegeType":"AppendTo","Name":"{{Privilege}}"}]}""")
                : path.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal) ? ("the privilege",
                    $$"""{"RolePrivileges":[{"Depth":"{{depth}}","BusinessUnitId":"{{(depth == "Deep" ? UnitAbove : Me):D}}","PrivilegeName":"{{Privilege}}"}]}""")
                : path.StartsWith("businessunits?", StringComparison.Ordinal) ? ("the units", $$"""{"value":[{"businessunitid":"{{Me:D}}"}]}""")
                : ((string, string?))("the row", $$"""{"systemuserid":"{{Me:D}}","_businessunitid_value":"{{Me:D}}"}""");
            if (name == which)
                return status == 200 ? Ok(body!) : DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.ServiceError, "Scripted.");
            return answer is null ? DataverseUserResponse.Fail(400, DataverseUserClientErrorCodes.BadRequest, "Scripted.") : Ok(answer);
        });

    /// <summary>The unit a Deep privilege is anchored at, above the approving user's: the list of units under it is then asked.</summary>
    private static readonly Guid UnitAbove = Guid.Parse("a0640000-0000-4000-8000-0000000000bd");

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"value":null}""")]
    public async Task AListAnsweredWithoutItsList_IsCheckFailed_NeverNotFound(string list)
    {
        ApproverQuestions("BusinessOwned", "the units", body: list, depth: "Deep");

        var refusal = (await Check(Me)).Refusal;

        refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        refusal.LogCode.Should().Be(IpCreateApprovalRule.AppendToFaultedCode);
    }

    [Fact]
    public async Task AListOfUnits_IsAnAnswer_EmptyOrNot()
    {
        ApproverQuestions("BusinessOwned", depth: "Deep");
        (await Check(Me)).Refusal.Should().BeNull();

        ApproverQuestions("BusinessOwned", "the units", body: """{"value":[]}""", depth: "Deep");
        (await Check(Me)).Refusal.Should().Be(PreWriteRefusal.NotFound() with { LogCode = IpCreateApprovalRule.AppendToRefusedCode });
    }

    [Fact]
    public async Task ADefinitionWithAnEmptyListOfPrivileges_IsAnAnswer_NotFound()
    {
        ApproverQuestions("BusinessOwned", "the table", body: """{"OwnershipType":"BusinessOwned","Privileges":[]}""");

        (await Check(Me)).Refusal.Should().Be(PreWriteRefusal.NotFound() with { LogCode = IpCreateApprovalRule.AppendToRefusedCode });
    }

    private static DataverseUserResponse Ok(string body) => DataverseUserResponse.Ok(200, JsonDocument.Parse(body).RootElement.Clone());

    [Theory]
    [InlineData("OrganizationOwned")]
    [InlineData("BusinessOwned")]
    public async Task AnApproverWhoseTableHasNoRightsOnItsRecords_IsAnsweredByThePrivilege(string ownership)
    {
        ApproverQuestions(ownership);

        var result = await Check(Me);

        result.Refusal.Should().BeNull();
        result.AdditionalColumns.Keys.Should().Contain(IpStageChange.UserApproverColumn);
    }

    [Theory]
    [InlineData("the table", 503, null)]
    [InlineData("the table", 403, null)] // the rights question's 400 is an answer only once the definition says how the table is owned
    [InlineData("the table", 200, "{}")]
    [InlineData("the table", 200, """{"OwnershipType":"BusinessOwned"}""")] // the privileges the question selects are not in it
    [InlineData("the privilege", 503, null)]
    [InlineData("the privilege", 200, "{}")]
    [InlineData("the row", 503, null)]
    [InlineData("the row", 200, "{}")]
    public async Task AnAppendToQuestionWithoutAnAnswer_IsCheckFailed_NeverNotFound(string which, int status, string? body)
    {
        ApproverQuestions("BusinessOwned", which, status, body);

        var refusal = (await Check(Me)).Refusal;

        refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        refusal.LogCode.Should().Be(IpCreateApprovalRule.AppendToFaultedCode);
    }

    /// <summary>A table with rights on its records: the rights question is the answer, so without one the approver is not confirmed.</summary>
    [Theory]
    [InlineData(503, null)]
    [InlineData(429, null)]
    [InlineData(401, null)]
    [InlineData(400, null)]
    [InlineData(200, "{}")]
    public async Task ARightsQuestionWithoutAnAnswer_IsCheckFailed_NeverNotFound(int status, string? body)
    {
        ApproverQuestions("UserOwned", "the rights", status, body);

        var refusal = (await Check(Me)).Refusal;

        refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        refusal.LogCode.Should().Be(IpCreateApprovalRule.AppendToFaultedCode);
    }

    [Theory]
    [InlineData(403, null)]
    [InlineData(404, null)]
    [InlineData(200, """{"AccessRights":"ReadAccess"}""")]
    public async Task ARightsAnswerWithoutAppendTo_IsNotFound(int status, string? body)
    {
        ApproverQuestions("UserOwned", "the rights", status, body);

        (await Check(Me)).Refusal.Should().Be(PreWriteRefusal.NotFound() with { LogCode = IpCreateApprovalRule.AppendToRefusedCode });
    }

    [Theory]
    [InlineData("the privilege", 403)]
    [InlineData("the privilege", 404)]
    [InlineData("the row", 403)]
    [InlineData("the row", 404)]
    public async Task AnAppendToQuestionThatIsRefused_IsNotFound(string which, int status)
    {
        ApproverQuestions("BusinessOwned", which, status);

        var refusal = (await Check(Me)).Refusal;

        refusal.Should().Be(PreWriteRefusal.NotFound() with { LogCode = IpCreateApprovalRule.AppendToRefusedCode });
    }

    [Theory]
    [InlineData("DRAFT", "sprk_ipright")]
    [InlineData("APPROVED_TO_FILE", "sprk_ipfamily")]
    public async Task AnotherStageOrTable_IsAdmittedUnchanged(string code, string table)
    {
        var result = await Check(Me, code, table);

        result.Refusal.Should().BeNull();
        result.AdditionalColumns.Should().BeEmpty();
        _caller.VerifyNoOtherCalls();
    }
}
