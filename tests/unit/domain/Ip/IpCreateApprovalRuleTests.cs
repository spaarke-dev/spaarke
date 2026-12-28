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
